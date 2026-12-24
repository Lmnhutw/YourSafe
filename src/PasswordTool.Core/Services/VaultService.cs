using System.Security.Cryptography;
using OtpNet;
using PasswordTool.Core.Models;

namespace PasswordTool.Core.Services;

public sealed partial class VaultService : IDisposable
{
    public const int TrashRetentionDays = 30;

    private readonly EncryptionService encryptionService;
    private readonly MasterPasswordService masterPasswordService;
    private readonly TotpService totpService;
    private readonly VaultBackupService backupService;
    private readonly VaultCsvImportService csvImportService;
    private readonly PasswordGeneratorService passwordGeneratorService;
    private readonly VaultStorageService storageService;
    private readonly Func<DateTimeOffset> utcNow;
    private readonly Func<DateTimeOffset> deadlineNow;

    private sealed record PendingLogin(byte[] Key, string Secret, AppConfig Config, DateTimeOffset ExpiresAt);
    private PendingLogin? pendingLogin;
    private byte[]? encryptionKey;
    private string? totpSecretBase32;
    private VaultData? vaultData;
    private bool isVaultOpen;
    private bool encryptionUsesEnvelope;
    private bool recoveryKeyRequired;
    private enum UnlockMethod { None, MasterPassword, WindowsHello, Passkey }
    private UnlockMethod unlockMethod;
    private DateTimeOffset? signInSessionExpiresAt;
    private DateTimeOffset? vaultExpiresAt;
    private int? applicationVaultDurationMinutes;
    private readonly RecoveryKeyService recoveryKeys = new();
    private bool disposed;
    private long mutationVersion;
    public long MutationVersion => Volatile.Read(ref mutationVersion);

    public VaultService()
        : this(new VaultStorageService(), new EncryptionService(), new TotpService())
    {
    }

    public VaultService(
        VaultStorageService storageService,
        EncryptionService encryptionService,
        TotpService totpService,
        Func<DateTimeOffset>? utcNow = null,
        VaultCsvImportService? csvImportService = null, IDeviceKeyProvider? device = null)
    {
        this.storageService = storageService;
        this.encryptionService = encryptionService;
        this.totpService = totpService;
        backupService = new VaultBackupService(encryptionService);
        this.csvImportService = csvImportService ?? new VaultCsvImportService(totpService);
        passwordGeneratorService = new PasswordGeneratorService();
        this.utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        deadlineNow = utcNow ?? CreateDeadlineClock();
        this.device = device;
        masterPasswordService = new MasterPasswordService(encryptionService, device);
    }

    public bool IsInitialized => storageService.IsInitialized;

    public bool HasPartialStorage => storageService.HasPartialStorage;

    public string StorageDirectory => storageService.AppDirectory;

    public string ConfigPath => storageService.ConfigPath;

    public string VaultPath => storageService.VaultPath;


    public bool IsSignInSessionActive => signInSessionExpiresAt is { } expiresAt && expiresAt > deadlineNow();
    public DateTimeOffset? LoginExpiresAt => signInSessionExpiresAt;
    public DateTimeOffset? VaultExpiresAt => vaultExpiresAt;
    public TimeSpan? VaultLockRemaining
    {
        get
        {
            if (vaultExpiresAt is not { } deadline) return null;
            var remaining = deadline - deadlineNow();
            return remaining > TimeSpan.Zero ? remaining : null;
        }
    }
    public bool HasActiveVaultSession => IsSignInSessionActive && isVaultOpen && encryptionKey is not null
        && vaultExpiresAt > deadlineNow();
    public bool IsVaultUnlocked => HasActiveVaultSession && !recoveryKeyRequired;
    public bool NeedsRecoveryKey => storageService.LoadConfig().RecoveryKeySlot is null;

    public void CheckExpiration()
    {
        var now = deadlineNow();
        if (signInSessionExpiresAt is { } login && now >= login) ClearSession();
        else if ((vaultExpiresAt is { } vault && now >= vault) ||
                 (pendingLogin is { } pending && now >= pending.ExpiresAt))
            LockVault();
    }

    private void BeginVaultDeadline()
    {
        applicationVaultDurationMinutes ??= SecuritySettings.VaultOpenDurationMinutes;
        var duration = applicationVaultDurationMinutes.Value;
        var deadline = deadlineNow().AddMinutes(duration);
        vaultExpiresAt = signInSessionExpiresAt is { } login && login < deadline ? login : deadline;
    }

    public void SaveRecoveryKey(string masterPassword, string recoveryKey, bool saved) =>
        SaveRecoveryKeyCore(masterPassword, recoveryKey, saved, null);

    private void SaveRecoveryKeyCore(string masterPassword, string recoveryKey, bool saved, string? deviceOtp, Func<bool>? canCommit = null)
    {
        EnsureOpen(allowRecoverySetup: true);
        if (recoveryKeyRequired && unlockMethod != UnlockMethod.MasterPassword)
            throw new UnauthorizedAccessException("Sign in with the Master Password before creating a Recovery Key.");
        if (!saved) throw new InvalidOperationException("Confirm that the Recovery Key has been saved.");
        var config = storageService.LoadConfig();
        byte[] verification = [];
        byte[] migratedKey = [];
        var data = vaultData!;
        var previousVersion = data.Version;
        var previousGroups = data.Groups.ToList();
        var previousMembership = data.Version < 3 ? data.Items.Select(item => (Item: item, item.GroupId)).ToList() : [];
        try
        {
            if (!TryVerifyCurrentMasterPassword(masterPassword, config, out verification))
                throw new UnauthorizedAccessException("The Master Password is incorrect.");
            var payload = storageService.LoadVaultPayload();
            var key = encryptionKey!;
            RejectReusedRecoveryKey(recoveryKey, config.RecoveryKeySlot);
            if (deviceOtp is not null && (config.Version != 4 || device is null || !MatchesSession(config) ||
                !VerifyCurrentAuthenticatorCode(deviceOtp))) throw new UnauthorizedAccessException();
            if (config.Version < 3 || deviceOtp is not null)
            {
                migratedKey = RandomNumberGenerator.GetBytes(32);
                var migrated = masterPasswordService.CreateEnvelopeConfig(masterPassword, totpSecretBase32!, migratedKey);
                migrated.CreatedAt = config.CreatedAt;
                if (deviceOtp is not null)
                {
                    migrated.VaultOpenDurationMinutes = config.VaultOpenDurationMinutes;
                    AttachDevice(migrated, masterPassword, migratedKey);
                }
                migrated.LastExternalBackupAt = config.LastExternalBackupAt;
                migrated.LastVerifiedBackupAt = config.LastVerifiedBackupAt;
                migrated.CredentialRevision = config.CredentialRevision;
                config = migrated;
                key = migratedKey;
                payload = encryptionService.EncryptObject(vaultData, key, MasterPasswordService.VaultContext);
            }
            if (data.Version < 3)
            {
                VaultBackupService.ValidateItems(data.Items, enforceItemLimit: false);
                MigrateGroupMembership(data);
                payload = encryptionService.EncryptObject(data, key, MasterPasswordService.VaultContext);
            }
            config.RecoveryKeySlot = recoveryKeys.Wrap(recoveryKey, key);
            if (config.Version < 4) config.VaultOpenDurationMinutes = 1;
            config.Version = Math.Max(4, config.Version);
            config.CredentialRevision++;
            config.UpdatedAt = utcNow();
            EnsureOpen(allowRecoverySetup: true);
            SaveRecoveryState(config, payload, masterPassword, recoveryKey, key, totpSecretBase32!, requireOpen: true, canCommit: canCommit);
            sessionIdentity = Identity(config);
            DisableHello();
            if (migratedKey.Length > 0)
            {
                CryptographicOperations.ZeroMemory(encryptionKey!);
                encryptionKey = migratedKey;
                migratedKey = [];
                encryptionUsesEnvelope = true;
            }
            recoveryKeyRequired = false;
        }
        catch
        {
            if (ReferenceEquals(data, vaultData))
            {
                data.Version = previousVersion;
                data.Groups = previousGroups;
                foreach (var (item, groupId) in previousMembership) item.GroupId = groupId;
            }
            throw;
        }
        finally { CryptographicOperations.ZeroMemory(verification); CryptographicOperations.ZeroMemory(migratedKey); }
    }

    public void ValidateRecoveryKey(string recoveryKey)
    {
        ThrowIfDisposed();
        var config = storageService.LoadConfig();
        if (config.Version is not (4 or 5) || (config.Version == 5) != (config.DeviceSlot is not null)) throw new NotSupportedException("Unsupported Recovery Key configuration.");
        var key = recoveryKeys.Unwrap(recoveryKey, config.RecoveryKeySlot
            ?? throw new InvalidOperationException("This vault has no Recovery Key."));
        try { _ = encryptionService.DecryptObject<VaultData>(storageService.LoadVaultPayload(), key, MasterPasswordService.VaultContext); }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    public void ResetWithRecoveryKey(RecoveryKeyResetRequest request, Func<bool>? canCommit = null)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(request);
        if (!request.RecoveryKeySaved) throw new InvalidOperationException("Confirm that the new Recovery Key has been saved.");
        MasterPasswordService.ValidateNewMasterPassword(request.NewMasterPassword);
        if (!totpService.IsSecretValid(request.NewTotpSecretBase32)
            || !totpService.VerifyCode(request.NewTotpSecretBase32, request.TotpConfirmationCode))
            throw new AuthenticatorVerificationException();
        var config = storageService.LoadConfig();
        if (config.Version is not (4 or 5) || (config.Version == 5) != (config.DeviceSlot is not null)) throw new NotSupportedException("Unsupported Recovery Key configuration.");
        var key = recoveryKeys.Unwrap(request.RecoveryKey, config.RecoveryKeySlot
            ?? throw new InvalidOperationException("This vault has no Recovery Key."));
        try
        {
            RejectReusedRecoveryKey(request.NewRecoveryKey, config.RecoveryKeySlot);
            byte[] previousMasterKey = [], previousAuthenticator = [], replacementAuthenticator = [];
            try
            {
                if (masterPasswordService.TryUnlockConfig(request.NewMasterPassword, config, out previousMasterKey, out _))
                    throw new ArgumentException("Choose a different Master Password.", nameof(request));
                var previousSecret = encryptionService.DecryptString(config.EncryptedTotpSecret, key, MasterPasswordService.TotpSecretContext);
                if (!totpService.TryNormalizeWebsiteSecret(previousSecret, out var normalizedPrevious)
                    || !totpService.TryNormalizeWebsiteSecret(request.NewTotpSecretBase32, out var normalizedReplacement))
                    throw new CryptographicException("The Authenticator secret is invalid.");
                previousAuthenticator = Base32Encoding.ToBytes(normalizedPrevious);
                replacementAuthenticator = Base32Encoding.ToBytes(normalizedReplacement);
                if (CryptographicOperations.FixedTimeEquals(previousAuthenticator, replacementAuthenticator))
                    throw new ArgumentException("Set up a new Authenticator.", nameof(request));
            }
            finally
            {
                CryptographicOperations.ZeroMemory(previousMasterKey);
                CryptographicOperations.ZeroMemory(previousAuthenticator);
                CryptographicOperations.ZeroMemory(replacementAuthenticator);
            }
            var payload = storageService.LoadVaultPayload();
            _ = encryptionService.DecryptObject<VaultData>(payload, key, MasterPasswordService.VaultContext);
            if (config.Version == 5) AttachDevice(config, request.NewMasterPassword, key);
            else masterPasswordService.RewrapVaultKey(request.NewMasterPassword, config, key);
            config.RecoveryKeySlot = recoveryKeys.Wrap(request.NewRecoveryKey, key);
            config.EncryptedTotpSecret = encryptionService.EncryptString(request.NewTotpSecretBase32, key, MasterPasswordService.TotpSecretContext);

            config.CredentialRevision++;
            config.UpdatedAt = utcNow();
            SaveRecoveryState(config, payload, request.NewMasterPassword, request.NewRecoveryKey, key, request.NewTotpSecretBase32, canCommit: canCommit);
            ClearSession();
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private void SaveRecoveryState(AppConfig config, string payload, string password, string recoveryKey, byte[] key,
        string expectedTotpSecret, bool requireOpen = false, Func<bool>? canCommit = null, bool createOnly = false)
    {
        Interlocked.Increment(ref mutationVersion);
        storageService.SaveStateVerified(config, payload, (staged, ciphertext) =>
        {
            byte[] master = [], recovery = [];
            try
            {
                if (!masterPasswordService.TryUnlockConfig(password, staged, out master, out var stagedTotpSecret))
                    throw new CryptographicException("The staged Master wrapper is invalid.");
                recovery = recoveryKeys.Unwrap(recoveryKey, staged.RecoveryKeySlot!);
                if (!CryptographicOperations.FixedTimeEquals(key, master) || !CryptographicOperations.FixedTimeEquals(key, recovery))
                    throw new CryptographicException("The staged key wrappers do not match.");
                if (!string.Equals(expectedTotpSecret, stagedTotpSecret, StringComparison.Ordinal))
                    throw new CryptographicException("The staged Authenticator does not match.");
                _ = encryptionService.DecryptObject<VaultData>(ciphertext, master, MasterPasswordService.VaultContext);
            }
            finally { CryptographicOperations.ZeroMemory(master); CryptographicOperations.ZeroMemory(recovery); }
        }, () =>
        {
            if (canCommit is not null && !canCommit()) throw new OperationCanceledException();
            if (requireOpen) EnsureOpen(allowRecoverySetup: true);
        }, createOnly);
    }

    private void RejectReusedRecoveryKey(string candidate, RecoveryKeySlot? previous)
    {
        if (previous is null) return;
        byte[] key;
        try { key = recoveryKeys.Unwrap(candidate, previous); }
        catch (CryptographicException) { return; }
        CryptographicOperations.ZeroMemory(key);
        throw new ArgumentException("Generate a new Recovery Key.");
    }

    public bool IsGoogleAuthenticatorConfigured
    {
        get
        {
            ThrowIfDisposed();
            return pendingLogin is not null || !string.IsNullOrWhiteSpace(totpSecretBase32);
        }
    }

    public VaultLoginMode LoginMode
    {
        get
        {
            ThrowIfDisposed();
            return VaultLoginMode.Hybrid;
        }
    }

    public VaultSecuritySettings SecuritySettings
    {
        get
        {
            ThrowIfDisposed();
            var config = storageService.LoadConfig();
            if (config.Version < 4) config.VaultOpenDurationMinutes = 1;
            VaultSecuritySettings.Validate(
                config.InactivityLockTimeoutMinutes,
                config.SensitiveActionTimeoutMinutes,
                config.VaultOpenDurationMinutes);
            return new VaultSecuritySettings(
                config.InactivityLockTimeoutMinutes,
                config.SensitiveActionTimeoutMinutes,
                config.VaultOpenDurationMinutes);
        }
    }

    public bool NeedsKdfUpgrade
    {
        get
        {
            ThrowIfDisposed();
            return MasterPasswordService.NeedsKdfUpgrade(storageService.LoadConfig());
        }
    }

    public DateTimeOffset? LastExternalBackupAt
    {
        get
        {
            ThrowIfDisposed();
            return storageService.LoadConfig().LastExternalBackupAt;
        }
    }

    public DateTimeOffset? LastVerifiedBackupAt
    {
        get
        {
            ThrowIfDisposed();
            return storageService.LoadConfig().LastVerifiedBackupAt;
        }
    }

    public void InitializeNewVault(string masterPassword, string totpSecretBase32, string confirmationTotpCode,
        string recoveryKey, bool recoveryKeySaved)
    {
        ThrowIfDisposed();
        if (!recoveryKeySaved) throw new InvalidOperationException("Confirm that the Recovery Key has been saved.");
        if (storageService.HasConfig || storageService.HasVault)
            throw new InvalidOperationException("PasswordTool storage already exists.");
        if (!totpService.IsSecretValid(totpSecretBase32))
            throw new ArgumentException("The generated TOTP secret is invalid.", nameof(totpSecretBase32));
        if (!totpService.VerifyCode(totpSecretBase32, confirmationTotpCode))
            throw new AuthenticatorVerificationException();

        var vaultKey = RandomNumberGenerator.GetBytes(MasterPasswordService.DefaultKeySizeBytes);
        try
        {
            var config = masterPasswordService.CreateEnvelopeConfig(masterPassword, totpSecretBase32, vaultKey);
            config.Version = 4;
            if (device is not null) AttachDevice(config, masterPassword, vaultKey);
            config.CredentialRevision = 1;
            config.RecoveryKeySlot = recoveryKeys.Wrap(recoveryKey, vaultKey);
            var data = new VaultData();
            var payload = encryptionService.EncryptObject(data, vaultKey, MasterPasswordService.VaultContext);
            SaveRecoveryState(config, payload, masterPassword, recoveryKey, vaultKey, totpSecretBase32, createOnly: true);

            ClearSession();
            encryptionKey = vaultKey;
            vaultKey = [];
            encryptionUsesEnvelope = true;
            this.totpSecretBase32 = totpSecretBase32;
            vaultData = data;
            isVaultOpen = true;
            sessionIdentity = Identity(config);
            signInSessionExpiresAt = deadlineNow().AddMinutes(VaultSecuritySettings.MaximumSessionDurationMinutes);
            BeginVaultDeadline();
        }
        finally { if (vaultKey.Length > 0) CryptographicOperations.ZeroMemory(vaultKey); }
    }
    public VaultBackupInspection InspectBackupJson(string backupJson, string passphrase)
    {
        ThrowIfDisposed();
        return backupService.InspectBackup(backupJson, passphrase) with { SourceId = Fingerprint(backupJson) };
    }

    public VaultBackupInspection VerifyBackupJson(string backupJson, string passphrase)
    {
        ThrowIfDisposed();
        EnsureOpen();
        var inspection = backupService.InspectBackup(backupJson, passphrase);
        UpdateBackupHealth(lastVerifiedBackupAt: utcNow());
        return inspection;
    }

    public VaultBackupInspection VerifyExternalBackupFile(string backupPath, string passphrase)
    {
        return VerifyBackupJson(ReadBoundedBackupFile(backupPath), passphrase);
    }

    public void CreateExternalBackupFile(string destinationPath, string passphrase, string totpCode)
    {
        ThrowIfDisposed();
        EnsureOpen();
        RequireSensitiveTotp(totpCode);

        var backupJson = backupService.CreateBackup(vaultData!.Items, passphrase, utcNow(), vaultData.Groups);
        EnsureOpen();
        WriteExternalBackupFile(destinationPath, backupJson,
            path => backupService.InspectBackup(ReadBoundedBackupFile(path), passphrase));
        try
        {
            var now = utcNow();
            UpdateBackupHealth(lastExternalBackupAt: now, lastVerifiedBackupAt: now);
        }
        catch (Exception ex)
        {
            throw new BackupOperationException(
                "Backup created and verified, but the app's backup status could not be updated.", ex);
        }
    }

    public void RecoverFromBackup(VaultRecoveryRequest request, Func<bool>? canCommit = null) => Recover(request, null, false, canCommit);

    public void RecoverPair(VaultRecoveryRequest request, string path, bool allowStandard, Func<bool>? canCommit = null)
        => Recover(request, path, allowStandard, canCommit);

    private void Recover(VaultRecoveryRequest request, string? path, bool allowStandard, Func<bool>? canCommit)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(request);
        if (storageService.HasConfig || storageService.HasVault)
            throw new InvalidOperationException("Recovery is available only when no PasswordTool storage exists.");

        if (!request.RecoveryKeySaved) throw new InvalidOperationException("Confirm that the Recovery Key has been saved.");

        MasterPasswordService.ValidateNewMasterPassword(request.NewMasterPassword);
        if (!totpService.IsSecretValid(request.NewTotpSecretBase32))
            throw new ArgumentException("The generated TOTP secret is invalid.", nameof(request));
        if (!totpService.VerifyCode(request.NewTotpSecretBase32, request.TotpConfirmationCode))
            throw new AuthenticatorVerificationException();

        if (path is not null && device is null && !allowStandard)
            throw new InvalidOperationException("Confirm standard protection first.");
        if (path is null && request.PreviewSourceId is not null)
            CheckPreview(request.PreviewSourceId, Fingerprint(request.BackupJson));
        var recoveredVault = path is null
            ? backupService.ReadVault(request.BackupJson, request.BackupPassphrase)
            : ReadPair(path, request.BackupPassphrase, request.RecoveryKey, request.PreviewSourceId, out _);
        var now = utcNow();
        NormalizeItems(recoveredVault.Items, now);
        var vaultKey = RandomNumberGenerator.GetBytes(MasterPasswordService.DefaultKeySizeBytes);
        try
        {
            var config = masterPasswordService.CreateEnvelopeConfig(request.NewMasterPassword, request.NewTotpSecretBase32, vaultKey);
            config.Version = 4;
            if (device is not null) AttachDevice(config, request.NewMasterPassword, vaultKey);
            config.CredentialRevision = 1;
            config.RecoveryKeySlot = recoveryKeys.Wrap(request.RecoveryKey, vaultKey);
            config.CreatedAt = now;
            config.UpdatedAt = now;
            if (path is null) config.LastVerifiedBackupAt = now;
            NormalizeGroups(recoveredVault, now);
            var payload = encryptionService.EncryptObject(recoveredVault, vaultKey, MasterPasswordService.VaultContext);
            SaveRecoveryState(config, payload, request.NewMasterPassword, request.RecoveryKey, vaultKey,
                request.NewTotpSecretBase32, canCommit: canCommit, createOnly: true);

            ClearSession();
            encryptionKey = vaultKey;
            vaultKey = [];
            encryptionUsesEnvelope = true;
            totpSecretBase32 = request.NewTotpSecretBase32;
            vaultData = recoveredVault;
            isVaultOpen = true;
            sessionIdentity = Identity(config);
            signInSessionExpiresAt = deadlineNow().AddMinutes(VaultSecuritySettings.MaximumSessionDurationMinutes);
            BeginVaultDeadline();
        }
        finally { if (vaultKey.Length > 0) CryptographicOperations.ZeroMemory(vaultKey); }
    }
    public bool TryUnlockMasterPassword(string masterPassword, out string errorMessage)
    {
        var result = UnlockWithMasterPassword(masterPassword);
        errorMessage = result.Success ? string.Empty : result.Message;
        return result.Success;
    }

    public bool ValidateMasterPassword(string masterPassword)
    {
        ThrowIfDisposed();
        return masterPasswordService.VerifySignInPassword(masterPassword, storageService.LoadConfig());
    }

    public VaultUnlockResult UnlockWithMasterPassword(string masterPassword)
    {
        ThrowIfDisposed();
        CheckExpiration();
        var signedIn = signInSessionExpiresAt is not null;
        LockVault();
        byte[]? unlockedKey = null;
        try
        {
            var config = storageService.LoadConfig();
            if (signedIn && !MatchesSession(config))
                return new VaultUnlockResult(VaultUnlockStatus.Failed, "Vault credentials changed. Sign in again.");
            if (config.Version == 5 && device is null)
                return new VaultUnlockResult(VaultUnlockStatus.Failed, "TPM protection unavailable. Use a compatible build or recover on another device.");
            if (!masterPasswordService.TryUnlockConfig(masterPassword, config, out unlockedKey, out var decryptedTotpSecret))
                return new VaultUnlockResult(VaultUnlockStatus.Failed, "The Master Password is incorrect. Please try again.");

            if (string.IsNullOrWhiteSpace(decryptedTotpSecret))
                return new VaultUnlockResult(VaultUnlockStatus.Failed, "A sign-in Authenticator is required.");

            var status = VaultUnlockStatus.Unlocked;
            var message = string.Empty;
            if (config.Version < 3)
            {
                status = VaultUnlockStatus.UnlockedMigrationDeferred;
                message = "Save a Recovery Key after sign-in to finish the security upgrade.";
            }

            if (!signedIn)
            {
                // Desktop submits both factors in one serialized operation. Never cache vault data here.
                pendingLogin = new PendingLogin(unlockedKey, decryptedTotpSecret, config, deadlineNow().AddMinutes(1));
                unlockedKey = null;
            }
            else
            {
                if (!IsSignInSessionActive)
                {
                    ClearSession();
                    return new VaultUnlockResult(VaultUnlockStatus.Failed, "The sign-in session expired. Sign in again.");
                }
                OpenAuthenticatedVault(config, unlockedKey, decryptedTotpSecret, UnlockMethod.MasterPassword, newLogin: false);
                unlockedKey = null;
            }
            return new VaultUnlockResult(status, message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or CryptographicException or FormatException or PlatformNotSupportedException or System.Text.Json.JsonException)
        {
            LockVault();
            return new VaultUnlockResult(VaultUnlockStatus.Failed,
                "The Master Password is incorrect, or PasswordTool storage could not be opened.");
        }
        finally { if (unlockedKey is { Length: > 0 }) CryptographicOperations.ZeroMemory(unlockedKey); }
    }

    public bool VerifyTotpForSession(string code)
        => VerifyTotpForSession(code, CancellationToken.None);

    internal bool VerifyTotpForSession(string code, CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        CheckExpiration();
        if (pendingLogin is not { } pending)
        {
            EnsureOpen(allowRecoverySetup: true);
            if (!totpService.VerifyCode(totpSecretBase32!, code)) return false;
            CompleteVaultMaintenance();
            return true;
        }

        pendingLogin = null;
        var completed = false;
        try
        {
            if (deadlineNow() >= pending.ExpiresAt)
                return false;

            cancellationToken.ThrowIfCancellationRequested();
            var current = storageService.LoadConfig();
            if (Identity(current) != Identity(pending.Config))
                return false;

            cancellationToken.ThrowIfCancellationRequested();
            if (!ConsumeCode(pending.Secret, code, out var reservation)) return false;
            try { OpenAuthenticatedVault(current, pending.Key, pending.Secret, UnlockMethod.MasterPassword, newLogin: true); }
            catch
            {
                lock (usedCodes) usedCodes.Remove(reservation);
                throw;
            }
            completed = true;
            return true;
        }
        finally
        {
            if (!completed)
            {
                CryptographicOperations.ZeroMemory(pending.Key);
                ClearSession();
            }
        }
    }

    private void OpenAuthenticatedVault(AppConfig config, byte[] key, string secret, UnlockMethod method, bool newLogin)
    {
        if (newLogin) ClearSessionHello();
        var payload = storageService.LoadVaultPayload();
        var data = config.Version >= 3
            ? encryptionService.DecryptObject<VaultData>(payload, key, MasterPasswordService.VaultContext)
            : encryptionService.DecryptObject<VaultData>(payload, key);
        data.Items ??= [];
        NormalizeItems(data.Items, utcNow(), normalizePasswordDates: false);
        NormalizeGroups(data, utcNow());

        if (!newLogin && !IsSignInSessionActive)
        {
            ClearSession();
            throw new InvalidOperationException("The sign-in session expired. Sign in again.");
        }
        if (newLogin) sessionIdentity = Identity(config);
        encryptionKey = key;
        encryptionUsesEnvelope = config.Version >= 3;
        unlockMethod = method;
        recoveryKeyRequired = config.RecoveryKeySlot is null;
        totpSecretBase32 = secret;
        vaultData = data;
        isVaultOpen = true;
        if (newLogin)
            signInSessionExpiresAt = deadlineNow().AddMinutes(VaultSecuritySettings.MaximumSessionDurationMinutes);
        BeginVaultDeadline();
        CheckExpiration();
        EnsureMasterPasswordUnlocked();
        CompleteVaultMaintenance();
    }

    private void CompleteVaultMaintenance()
    {
        if (!recoveryKeyRequired)
        {
            EnsureOpen();
            if (vaultData!.Version < 3) SaveVault();
            PurgeExpiredTrash();
        }
    }

    public bool ValidateAuthenticatorSetup(string secret, string code) =>
        totpService.IsSecretValid(secret) && totpService.VerifyCode(secret, code);

    internal bool VerifyCurrentAuthenticatorCode(string code)
    {
        EnsureOpen();
        return totpSecretBase32 is not null && ConsumeCode(totpSecretBase32, code);
    }

    internal long ReadCredentialRevision()
    {
        EnsureOpen();
        return storageService.LoadConfig().CredentialRevision;
    }

    public bool VerifyTotpForSensitiveAction(string code)
    {
        ThrowIfDisposed();
        EnsureOpen();
        if (totpSecretBase32 is null)
        {
            return true;
        }

        return IsSignInSessionActive;
    }

    public bool TrySetLoginMode(string masterPassword, VaultLoginMode loginMode, out string errorMessage)
    {
        return TryUpdateSettings(masterPassword, loginMode, SecuritySettings, out errorMessage);
    }

    public bool TryUpdateSettings(
        string masterPassword,
        VaultLoginMode loginMode,
        VaultSecuritySettings securitySettings,
        out string errorMessage)
    {
        ThrowIfDisposed();
        EnsureOpen();
        errorMessage = string.Empty;
        ArgumentNullException.ThrowIfNull(securitySettings);

        try
        {
            VaultSecuritySettings.Validate(
                securitySettings.InactivityLockTimeoutMinutes,
                securitySettings.SensitiveActionTimeoutMinutes,
                securitySettings.VaultOpenDurationMinutes);
        }
        catch (ArgumentOutOfRangeException ex)
        {
            errorMessage = ex.Message;
            return false;
        }

        byte[]? verificationKey = null;
        try
        {
            var config = storageService.LoadConfig();
            if (!TryVerifyCurrentMasterPassword(masterPassword, config, out verificationKey))
            {
                errorMessage = "The Master Password is incorrect.";
                return false;
            }

            if (loginMode != VaultLoginMode.Hybrid)
            {
                errorMessage = "PasswordTool requires both the Master Password and Google Authenticator.";
                return false;
            }

            config.LoginMode = VaultLoginMode.Hybrid;
            config.InactivityLockTimeoutMinutes = securitySettings.InactivityLockTimeoutMinutes;
            config.SensitiveActionTimeoutMinutes = securitySettings.SensitiveActionTimeoutMinutes;
            config.VaultOpenDurationMinutes = securitySettings.VaultOpenDurationMinutes;
            config.UpdatedAt = utcNow();
            SaveSessionConfig(config);
            return true;
        }
        catch (Exception ex) when (ex is IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or CryptographicException
            or FormatException
            or System.Text.Json.JsonException)
        {
            errorMessage = "The security settings could not be saved.";
            return false;
        }
        finally
        {
            if (verificationKey is { Length: > 0 })
            {
                CryptographicOperations.ZeroMemory(verificationKey);
            }
        }
    }

    public bool TryChangeMasterPassword(string currentMasterPassword, string newMasterPassword, out string errorMessage)
    {
        ThrowIfDisposed();
        EnsureOpen();
        errorMessage = string.Empty;
        byte[]? verificationKey = null;
        try
        {
            var config = storageService.LoadConfig();
            if (config.Version < 3 || !TryVerifyCurrentMasterPassword(currentMasterPassword, config, out verificationKey))
            {
                errorMessage = "The current Master Password is incorrect.";
                return false;
            }

            masterPasswordService.RewrapVaultKey(newMasterPassword, config, encryptionKey!);
            config.CredentialRevision++;
            config.UpdatedAt = utcNow();
            SaveSessionConfig(config);
            DisableHello();
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException
            or InvalidOperationException or CryptographicException or FormatException or NotSupportedException)
        {
            errorMessage = ex is ArgumentException ? ex.Message : "The Master Password could not be changed.";
            return false;
        }
        finally { if (verificationKey is { Length: > 0 }) CryptographicOperations.ZeroMemory(verificationKey); }
    }
    public bool TryUpgradeKdf(string masterPassword, out string errorMessage)
    {
        ThrowIfDisposed();
        EnsureOpen();
        if (!NeedsKdfUpgrade)
        {
            errorMessage = string.Empty;
            return true;
        }

        return TryChangeMasterPassword(masterPassword, masterPassword, out errorMessage);
    }

    public bool TryResetAuthenticator(
        string masterPassword,
        string newTotpSecretBase32,
        string confirmationCode,
        out string errorMessage) =>
        TryResetAuthenticatorCore(masterPassword, null, newTotpSecretBase32, confirmationCode, out errorMessage);

    internal bool TryResetAuthorizedAuthenticator(
        long credentialRevision,
        string newTotpSecretBase32,
        string confirmationCode,
        out string errorMessage) =>
        TryResetAuthenticatorCore(null, credentialRevision, newTotpSecretBase32, confirmationCode, out errorMessage);

    private bool TryResetAuthenticatorCore(
        string? masterPassword,
        long? authorizedRevision,
        string newTotpSecretBase32,
        string confirmationCode,
        out string errorMessage)
    {
        ThrowIfDisposed();
        EnsureOpen();
        errorMessage = string.Empty;
        byte[]? verificationKey = null;

        try
        {
            var config = storageService.LoadConfig();
            if (authorizedRevision is { } revision)
            {
                if (config.CredentialRevision != revision)
                {
                    errorMessage = "Your vault credentials changed. Start the Authenticator change again.";
                    return false;
                }
            }
            else if (!TryVerifyCurrentMasterPassword(masterPassword!, config, out verificationKey))
            {
                errorMessage = "The Master Password is incorrect.";
                return false;
            }

            if (!totpService.IsSecretValid(newTotpSecretBase32)
                || !totpService.VerifyCode(newTotpSecretBase32, confirmationCode))
            {
                errorMessage = "The new Authenticator secret or confirmation code is invalid.";
                return false;
            }

            config.EncryptedTotpSecret = encryptionService.EncryptString(newTotpSecretBase32, encryptionKey!, MasterPasswordService.TotpSecretContext);
            config.CredentialRevision++;
            config.UpdatedAt = utcNow();
            SaveSessionConfig(config);
            DisableHello();
            totpSecretBase32 = newTotpSecretBase32;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException
            or InvalidOperationException or CryptographicException or FormatException or NotSupportedException)
        {
            errorMessage = "The PasswordTool Authenticator could not be reset.";
            return false;
        }
        finally
        {
            if (verificationKey is { Length: > 0 }) CryptographicOperations.ZeroMemory(verificationKey);
        }
    }

    public IReadOnlyList<VaultSnapshotInfo> GetSnapshots()
    {
        ThrowIfDisposed();
        EnsureOpen();
        return storageService.GetSnapshots();
    }

    public bool TryRestoreSnapshot(string snapshotId, string currentMasterPassword, out string errorMessage,
        string? snapshotMasterPassword = null)
    {
        ThrowIfDisposed();
        EnsureOpen();
        errorMessage = string.Empty;
        byte[]? verificationKey = null;
        try
        {
            var config = storageService.LoadConfig();
            if (!TryVerifyCurrentMasterPassword(currentMasterPassword, config, out verificationKey))
            {
                errorMessage = "The Master Password is incorrect.";
                return false;
            }

            storageService.RestoreSnapshot(snapshotId, (stagedConfig, stagedPayload) =>
            {
                if (config.Version == 5 && (stagedConfig.Version != 5 || stagedConfig.DeviceSlot != config.DeviceSlot))
                    throw new CryptographicException("Snapshot device protection differs.");
                byte[] snapshotKey = [];
                try
                {
                    var password = string.IsNullOrEmpty(snapshotMasterPassword) ? currentMasterPassword : snapshotMasterPassword;
                    if (!masterPasswordService.TryUnlockConfig(password, stagedConfig, out snapshotKey, out var snapshotSecret)
                        || !totpService.IsSecretValid(snapshotSecret))
                        throw new CryptographicException("The snapshot credentials or Authenticator could not be verified.");
                    var data = stagedConfig.Version >= 3
                        ? encryptionService.DecryptObject<VaultData>(stagedPayload, snapshotKey, MasterPasswordService.VaultContext)
                        : encryptionService.DecryptObject<VaultData>(stagedPayload, snapshotKey);
                    if (data.Items is null || data.Items.Any(item => item is null)
                        || data.Groups?.Any(group => group is null) == true)
                        throw new InvalidDataException("The snapshot item or group list is invalid.");
                    NormalizeItems(data.Items, utcNow());
                    NormalizeGroups(data, utcNow());
                    EnsureOpen();
                }
                finally { CryptographicOperations.ZeroMemory(snapshotKey); }
            }, () => EnsureOpen());
            ClearSession();
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or InvalidDataException or UnauthorizedAccessException
            or InvalidOperationException or CryptographicException or FormatException or NotSupportedException or System.Text.Json.JsonException)
        {
            errorMessage = "The selected snapshot could not be verified or restored. If it used a different Master Password, enter that snapshot's Master Password and try again.";
            return false;
        }
        finally
        {
            if (verificationKey is { Length: > 0 }) CryptographicOperations.ZeroMemory(verificationKey);
        }
    }

    public IReadOnlyList<VaultItem> GetItems()
    {
        ThrowIfDisposed();
        EnsureOpen();

        var items = vaultData!.Items
            .Where(item => !item.IsDeleted)
            .OrderBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase)
            .Select(CloneForList)
            .ToList();
        EnsureOpen();
        return items;
    }

    public IReadOnlyList<AutofillCredential> GetAutofillCredentials()
    {
        ThrowIfDisposed();
        EnsureOpen();
        var credentials = vaultData!.Items
            .Where(item => !item.IsDeleted && item.Type == VaultItemType.Password
                && (!string.IsNullOrEmpty(item.Password) || !string.IsNullOrWhiteSpace(item.TotpSecretBase32)))
            .Select(item => new AutofillCredential(item.Id, item.Title, item.Username ?? "", item.Url,
                !string.IsNullOrEmpty(item.Password), !string.IsNullOrWhiteSpace(item.TotpSecretBase32))).ToList();
        EnsureOpen();
        return credentials;
    }

    // Popup consent is authorized by the application; ordinary reveal/edit still requires TOTP.
    public AutofillSecret GetAutofillSecret(Guid id, string matchedUrl)
    {
        ThrowIfDisposed();
        EnsureOpen();
        var item = FindItem(id);
        if (item.Type != VaultItemType.Password || string.IsNullOrEmpty(item.Password)
            || !string.Equals(item.Url, matchedUrl, StringComparison.Ordinal))
            throw new UnauthorizedAccessException("The credential is unavailable for this origin.");
        var secret = new AutofillSecret(item.Username ?? "", item.Password);
        EnsureOpen();
        return secret;
    }

    public TotpCodeResult GetAutofillTotp(Guid id, string matchedUrl)
    {
        ThrowIfDisposed();
        EnsureOpen();
        var item = FindItem(id);
        if (item.Type != VaultItemType.Password || string.IsNullOrWhiteSpace(item.TotpSecretBase32)
            || !string.Equals(item.Url, matchedUrl, StringComparison.Ordinal))
            throw new UnauthorizedAccessException("The credential is unavailable for this origin.");
        return GetWebsiteTotpCode(id);
    }

    public IReadOnlyList<VaultGroup> GetGroups()
    {
        ThrowIfDisposed();
        EnsureOpen();
        var groups = vaultData!.Groups.OrderBy(group => group.SortOrder).ThenBy(group => group.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(CloneGroup).ToList();
        EnsureOpen();
        return groups;
    }

    public VaultGroup AddGroup(string name, string? accentColor = null)
    {
        ThrowIfDisposed();
        EnsureOpen();
        name = ValidateGroupName(name);
        if (vaultData!.Groups.Any(group => string.Equals(group.Name, name, StringComparison.CurrentCultureIgnoreCase)))
            throw new ArgumentException("A group with this name already exists.", nameof(name));
        var now = utcNow();
        var group = new VaultGroup { Name = name, AccentColor = NormalizeAccentColor(accentColor), SortOrder = vaultData.Groups.Count, CreatedAt = now, UpdatedAt = now };
        var data = vaultData;
        data.Groups.Add(group);
        try { SaveVault(); }
        catch
        {
            if (ReferenceEquals(data, vaultData)) data.Groups.Remove(group);
            throw;
        }
        return CloneGroup(group);
    }

    public void UpdateGroup(Guid id, string name, string? accentColor)
    {
        ThrowIfDisposed();
        EnsureOpen();
        name = ValidateGroupName(name);
        if (vaultData!.Groups.Any(group => group.Id != id && string.Equals(group.Name, name, StringComparison.CurrentCultureIgnoreCase)))
            throw new ArgumentException("A group with this name already exists.", nameof(name));
        var group = vaultData.Groups.FirstOrDefault(group => group.Id == id) ?? throw new KeyNotFoundException("Group not found.");
        accentColor = NormalizeAccentColor(accentColor);
        var data = vaultData;
        var previous = CloneGroup(group);
        group.Name = name;
        group.AccentColor = accentColor;
        group.UpdatedAt = utcNow();
        try { SaveVault(); }
        catch
        {
            if (ReferenceEquals(data, vaultData))
            {
                group.Name = previous.Name;
                group.AccentColor = previous.AccentColor;
                group.UpdatedAt = previous.UpdatedAt;
            }
            throw;
        }
    }

    public void DeleteGroup(Guid id, string confirmation, string totpCode)
    {
        ThrowIfDisposed();
        EnsureOpen();
        var group = vaultData!.Groups.FirstOrDefault(group => group.Id == id) ?? throw new KeyNotFoundException("Group not found.");
        if (!string.Equals(confirmation, $"delete {group.Name}", StringComparison.Ordinal))
            throw new ArgumentException("The confirmation text does not match the group name.", nameof(confirmation));
        RequireSensitiveTotp(totpCode);

        var data = vaultData;
        var previousItems = data.Items;
        var previousGroups = data.Groups;
        data.Items = previousItems.Where(item => item.GroupId != id).ToList();
        data.Groups = previousGroups.Where(candidate => candidate.Id != id).ToList();
        try { SaveVault(); }
        catch
        {
            if (ReferenceEquals(data, vaultData))
            {
                data.Items = previousItems;
                data.Groups = previousGroups;
            }
            throw;
        }
    }

    public VaultItem GetItemForEditing(Guid id, string totpCode)
    {
        ThrowIfDisposed();
        EnsureOpen();
        RequireSensitiveTotp(totpCode);
        var item = Clone(FindItem(id), includePassword: true);
        EnsureOpen();
        return item;
    }

    public IReadOnlyList<PasswordHistoryEntry> GetPasswordHistory(Guid id, string totpCode)
    {
        ThrowIfDisposed();
        EnsureOpen();
        RequireSensitiveTotp(totpCode);
        var item = FindItem(id);
        var history = item.PasswordHistory
            .OrderByDescending(entry => entry.ChangedAt)
            .Select(entry => new PasswordHistoryEntry { Password = entry.Password, ChangedAt = entry.ChangedAt })
            .ToList();
        EnsureOpen();
        return history;
    }

    public IReadOnlyList<VaultItem> GetDeletedItems()
    {
        ThrowIfDisposed();
        EnsureOpen();
        var items = vaultData!.Items.Where(item => item.IsDeleted)
            .OrderByDescending(item => item.DeletedAt)
            .Select(CloneForList)
            .ToList();
        EnsureOpen();
        return items;
    }

    public void RestoreDeletedItem(Guid id) => RestoreDeletedItems([id]);

    public void RestoreDeletedItems(IReadOnlyCollection<Guid> ids)
    {
        ThrowIfDisposed();
        EnsureOpen();
        if (ids.Count == 0) return;

        var items = FindDeletedItems(ids, "The selected item is not in Trash.");
        var data = vaultData!;
        var previousDates = items.Select(item => (Item: item, item.DeletedAt, item.UpdatedAt)).ToArray();
        var restoredAt = utcNow();
        foreach (var item in items)
        {
            item.IsDeleted = false;
            item.DeletedAt = null;
            item.UpdatedAt = restoredAt;
        }

        try { SaveVault(); }
        catch
        {
            if (ReferenceEquals(data, vaultData))
            {
                foreach (var entry in previousDates)
                {
                    entry.Item.IsDeleted = true;
                    entry.Item.DeletedAt = entry.DeletedAt;
                    entry.Item.UpdatedAt = entry.UpdatedAt;
                }
            }
            throw;
        }
    }

    public void PermanentlyDeleteItem(Guid id, string totpCode) => PermanentlyDeleteItems([id], totpCode);

    public void PermanentlyDeleteItems(IReadOnlyCollection<Guid> ids, string totpCode)
    {
        ThrowIfDisposed();
        EnsureOpen();
        RequireSensitiveTotp(totpCode);
        if (ids.Count == 0) return;

        var deletedIds = FindDeletedItems(ids, "Move the item to Trash before permanently deleting it.").Select(item => item.Id).ToHashSet();
        var data = vaultData!;
        var previousItems = data.Items;
        data.Items = previousItems.Where(item => !deletedIds.Contains(item.Id)).ToList();
        try { SaveVault(); }
        catch
        {
            if (ReferenceEquals(data, vaultData)) data.Items = previousItems;
            throw;
        }
    }

    private List<VaultItem> FindDeletedItems(IReadOnlyCollection<Guid> ids, string notDeletedMessage)
    {
        var requestedIds = ids.ToHashSet();
        var items = vaultData!.Items.Where(item => requestedIds.Contains(item.Id)).ToList();
        if (items.Count != requestedIds.Count) throw new InvalidOperationException("The selected vault item no longer exists.");
        if (items.Any(item => !item.IsDeleted)) throw new InvalidOperationException(notDeletedMessage);
        return items;
    }

    public IReadOnlyList<VaultSecurityFinding> GetSecurityFindings(string totpCode) =>
        GetSecurityReport(totpCode).Findings.Where(finding => finding.Type != VaultSecurityFindingType.MissingAuthenticator)
            .OrderBy(finding => finding.Type).ToList();

    public VaultSecurityReport GetSecurityReport(string totpCode)
    {
        ThrowIfDisposed();
        EnsureOpen();
        RequireSensitiveTotp(totpCode);
        var activePasswordItems = vaultData!.Items
            .Where(item => !item.IsDeleted && item.Type == VaultItemType.Password && !string.IsNullOrWhiteSpace(item.Password))
            .ToList();
        var reusedGroups = activePasswordItems
            .GroupBy(item => item.Password, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .ToArray();
        var relatedItems = reusedGroups.SelectMany(group =>
        {
            var relatedCount = group.Count() - 1;
            return group.Select(item => (item.Id, Count: relatedCount));
        }).ToDictionary(item => item.Id, item => item.Count);
        var now = utcNow().ToUniversalTime();
        var oldBefore = now.AddDays(-365);
        var findings = new List<VaultSecurityFinding>();

        foreach (var item in activePasswordItems)
        {
            var passwordChangedAt = PasswordLifecycle.GetEffectivePasswordChangedAt(item, now);
            var isWebsite = Uri.TryCreate(item.Url, UriKind.Absolute, out var url)
                && (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp) && url.Host.Length > 0;
            var domain = isWebsite && !item.HideUrl ? url!.IdnHost : string.Empty;
            void AddFinding(VaultSecurityFindingType type, string description, int relatedCount = 0) =>
                findings.Add(new(item.Id, item.Title, type, description)
                {
                    Username = item.Username,
                    Domain = domain,
                    PasswordChangedAt = passwordChangedAt,
                    RelatedItemCount = relatedCount
                });

            var strength = passwordGeneratorService.EstimatePasswordStrength(item.Password);
            if (item.Password.Length < 12 || strength.EstimatedEntropyBits < 60)
                AddFinding(VaultSecurityFindingType.WeakPassword, "Use a longer, randomly generated password.");
            if (relatedItems.TryGetValue(item.Id, out var relatedCount))
                AddFinding(VaultSecurityFindingType.ReusedPassword, "This password is also used by another active item.", relatedCount);
            if (passwordChangedAt <= oldBefore)
                AddFinding(VaultSecurityFindingType.OldPassword, "Change this password because it is at least one year old.");
            if (isWebsite && string.IsNullOrWhiteSpace(item.TotpSecretBase32))
                AddFinding(VaultSecurityFindingType.MissingAuthenticator,
                    "YourSafe has no authenticator key saved for this login. Two-factor authentication may be configured elsewhere.");
        }

        var result = findings
            .OrderBy(finding => finding.Type == VaultSecurityFindingType.ReusedPassword ? -1 : (int)finding.Type)
            .ThenBy(finding => finding.Title, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(finding => finding.ItemId)
            .ToList();
        EnsureOpen();
        return new VaultSecurityReport(now, activePasswordItems.Count, reusedGroups.Length, result);
    }

    public string GetUsername(Guid id)
    {
        ThrowIfDisposed();
        EnsureOpen();
        var username = FindItem(id).Username;
        EnsureOpen();
        return username;
    }

    public string GetPassword(Guid id, string totpCode)
    {
        ThrowIfDisposed();
        EnsureOpen();
        RequireSensitiveTotp(totpCode);
        var item = FindItem(id);
        if (item.Type != VaultItemType.Password)
        {
            throw new InvalidOperationException("This vault item stores recovery codes, not a password.");
        }

        EnsureOpen();
        return item.Password;
    }

    public IReadOnlyList<string> GetRecoveryCodes(Guid id, string totpCode)
    {
        ThrowIfDisposed();
        EnsureOpen();
        RequireSensitiveTotp(totpCode);

        var item = FindItem(id);
        var codes = item.RecoveryCodes.ToList();
        EnsureOpen();
        return codes;
    }

    public TotpCodeResult GetWebsiteTotpCode(Guid id, string totpCode)
    {
        ThrowIfDisposed();
        EnsureOpen();
        RequireSensitiveTotp(totpCode);
        return GetWebsiteTotpCode(id);
    }

    public TotpCodeResult GetWebsiteTotpCode(Guid id)
    {
        ThrowIfDisposed();
        EnsureOpen();
        var item = FindItem(id);
        if (item.Type != VaultItemType.Password || string.IsNullOrWhiteSpace(item.TotpSecretBase32))
        {
            throw new InvalidOperationException("This vault item does not contain a website TOTP secret.");
        }

        var code = totpService.GetCurrentCode(item.GetTotpConfiguration()!, utcNow());
        EnsureOpen();
        return code;
    }

    public string ExportBackupJson(string passphrase, string totpCode)
    {
        ThrowIfDisposed();
        EnsureOpen();
        RequireSensitiveTotp(totpCode);
        var backup = backupService.CreateBackup(vaultData!.Items, passphrase, utcNow(), vaultData.Groups);
        EnsureOpen();
        return backup;
    }

    public VaultBackupImportPlan PreviewBackupImport(string backupJson, string passphrase, string totpCode)
    {
        ThrowIfDisposed();
        EnsureOpen();
        RequireSensitiveTotp(totpCode);

        var importedItems = backupService.ReadBackup(backupJson, passphrase);
        var plan = backupService.CreateImportPlan(importedItems, vaultData!.Items);
        EnsureOpen();
        return plan;
    }

    public int ImportBackupJson(string backupJson, string passphrase, string totpCode)
    {
        ThrowIfDisposed();
        EnsureOpen();
        RequireSensitiveTotp(totpCode);

        var imported = backupService.ReadVault(backupJson, passphrase);
        var importedItems = imported.Items;
        NormalizeItems(importedItems, utcNow());
        var plan = backupService.CreateImportPlan(importedItems, vaultData!.Items);
        var newIds = plan.Items
            .Where(item => item.Status == VaultBackupImportStatus.New)
            .Select(item => item.Id)
            .ToHashSet();

        if (newIds.Count == 0)
        {
            return 0;
        }

        var newItems = importedItems
            .Where(item => newIds.Contains(item.Id))
            .Select(item => Clone(item, includePassword: true))
            .ToList();

        EnsureOpen();
        var data = vaultData!;
        var byName = data.Groups.ToDictionary(g => g.Name, StringComparer.CurrentCultureIgnoreCase);
        var ids = data.Groups.Select(g => g.Id).ToHashSet();
        var mapping = new Dictionary<Guid, Guid>();
        var additions = new List<VaultGroup>();
        var referenced = newItems.Select(i => i.GroupId).ToHashSet();
        foreach (var group in imported.Groups.Where(g => referenced.Contains(g.Id)))
        {
            var sourceId = group.Id;
            if (!byName.TryGetValue(group.Name, out var target))
            {
                if (!ids.Add(group.Id)) group.Id = Guid.NewGuid();
                target = group;
                additions.Add(group);
                byName.Add(group.Name, group);
            }
            mapping.Add(sourceId, target.Id);
        }
        foreach (var item in newItems)
            if (item.GroupId is Guid id)
                item.GroupId = mapping.TryGetValue(id, out var mapped) ? mapped : ids.Contains(id) ? id : null;

        data.Groups.AddRange(additions);
        data.Items.AddRange(newItems);
        try
        {
            SaveVault();
            return newItems.Count;
        }
        catch
        {
            if (ReferenceEquals(data, vaultData))
            {
                data.Groups.RemoveRange(data.Groups.Count - additions.Count, additions.Count);
                foreach (var newItem in newItems) data.Items.Remove(newItem);
            }

            throw;
        }
    }

    public VaultCsvImportPlan PreviewCsvImport(string csv, string totpCode)
    {
        ThrowIfDisposed();
        EnsureOpen();
        RequireSensitiveTotp(totpCode);
        var importedItems = csvImportService.Parse(csv);
        var plan = csvImportService.CreateImportPlan(importedItems, vaultData!.Items);
        EnsureOpen();
        return plan;
    }

    public int ImportCsv(string csv, string totpCode)
    {
        ThrowIfDisposed();
        EnsureOpen();
        RequireSensitiveTotp(totpCode);
        var importedItems = csvImportService.Parse(csv);
        var newItems = csvImportService.SelectNewItems(importedItems, vaultData!.Items)
            .Select(item => Clone(item, includePassword: true))
            .ToList();
        if (newItems.Count == 0)
        {
            return 0;
        }

        EnsureOpen();
        var data = vaultData!;
        var now = utcNow();
        var previousGroups = data.Groups.ToList();
        try
        {
            MigrateImportedFolders(newItems, now);
            foreach (var item in newItems)
            {
                item.Id = Guid.NewGuid();
                item.CreatedAt = now;
                item.UpdatedAt = now;
                item.PasswordChangedAt = string.IsNullOrWhiteSpace(item.Password) ? null : now;
                ValidateVaultItem(item);
            }
            data.Items.AddRange(newItems);
            SaveVault();
            return newItems.Count;
        }
        catch
        {
            if (ReferenceEquals(data, vaultData))
            {
                foreach (var item in newItems) data.Items.Remove(item);
                data.Groups = previousGroups;
            }
            throw;
        }
    }

    public VaultItem AddItem(VaultItem item)
    {
        ThrowIfDisposed();
        EnsureOpen();
        ValidateVaultItem(item);

        var now = utcNow();
        var newItem = Clone(item, includePassword: true);
        newItem.Id = Guid.NewGuid();
        newItem.CreatedAt = now;
        newItem.UpdatedAt = now;
        newItem.PasswordChangedAt = string.IsNullOrWhiteSpace(newItem.Password) ? null : now;

        var data = vaultData!;
        data.Items.Add(newItem);
        try { SaveVault(); }
        catch
        {
            if (ReferenceEquals(data, vaultData)) data.Items.Remove(newItem);
            throw;
        }
        return CloneForList(newItem);
    }

    public void UpdateItem(VaultItem item)
    {
        ThrowIfDisposed();
        EnsureOpen();
        if (item.Type == VaultItemType.RecoveryCodes)
        {
            item.Password = string.Empty;
            item.SetTotpConfiguration(null);
            item.PasswordHistory = [];
            item.PasswordChangedAt = null;
        }
        ValidateVaultItem(item);

        var previous = FindItem(item.Id);
        var existing = Clone(previous, includePassword: true);
        var now = utcNow();
        var hadPassword = !string.IsNullOrWhiteSpace(existing.Password);
        var hasPassword = !string.IsNullOrWhiteSpace(item.Password);
        if (hadPassword) existing.PasswordChangedAt = PasswordLifecycle.GetEffectivePasswordChangedAt(previous, now);
        var changesPassword = hadPassword && hasPassword
            && !string.Equals(existing.Password, item.Password, StringComparison.Ordinal);
        if (changesPassword)
        {
            existing.PasswordHistory.Insert(0, new PasswordHistoryEntry
            {
                Password = existing.Password,
                ChangedAt = now
            });
            existing.PasswordHistory = existing.PasswordHistory.Take(10).ToList();
        }
        existing.Title = item.Title.Trim();
        existing.Type = item.Type;
        existing.Username = item.Username.Trim();
        existing.Password = item.Password;
        existing.SetTotpConfiguration(item.GetTotpConfiguration());
        existing.RecoveryCodes = [.. item.RecoveryCodes];
        existing.Url = item.Url.Trim();
        existing.HideUrl = item.HideUrl;
        existing.Notes = item.Notes;
        existing.HideNotes = item.HideNotes;
        existing.IsFavorite = item.IsFavorite;
        existing.GroupId = item.GroupId;
        existing.UpdatedAt = now;
        if (!hasPassword)
        {
            existing.PasswordHistory = [];
            existing.PasswordChangedAt = null;
        }
        else if (!hadPassword || changesPassword)
        {
            existing.PasswordChangedAt = now;
        }

        var data = vaultData!;
        var index = data.Items.IndexOf(previous);
        data.Items[index] = existing;
        try { SaveVault(); }
        catch
        {
            if (ReferenceEquals(data, vaultData)) data.Items[index] = previous;
            throw;
        }
    }

    public void DeleteItem(Guid id)
    {
        ThrowIfDisposed();
        EnsureOpen();

        var item = FindItem(id);
        var data = vaultData!;
        var previousDeletedAt = item.DeletedAt;
        var previousUpdatedAt = item.UpdatedAt;
        item.IsDeleted = true;
        item.DeletedAt = utcNow();
        item.UpdatedAt = item.DeletedAt.Value;
        try { SaveVault(); }
        catch
        {
            if (ReferenceEquals(data, vaultData))
            {
                item.IsDeleted = false;
                item.DeletedAt = previousDeletedAt;
                item.UpdatedAt = previousUpdatedAt;
            }
            throw;
        }
    }

    public void ClearSession()
    {
        LockVault();
        signInSessionExpiresAt = null;
        sessionIdentity = null;
        ClearSessionHello();
    }

    public void LockVault()
    {
        Interlocked.Increment(ref mutationVersion);
        if (pendingLogin is { } pending)
        {
            CryptographicOperations.ZeroMemory(pending.Key);
            pendingLogin = null;
        }

        if (encryptionKey is { Length: > 0 })
        {
            CryptographicOperations.ZeroMemory(encryptionKey);
        }

        encryptionKey = null;
        totpSecretBase32 = null;
        vaultData = null;
        isVaultOpen = false;
        encryptionUsesEnvelope = false;
        unlockMethod = UnlockMethod.None;
        vaultExpiresAt = null;
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        ClearSession();
        disposed = true;
    }

    private void SaveVault()
    {
        Interlocked.Increment(ref mutationVersion);
        EnsureOpen();
        var data = vaultData!;
        var previousVersion = data.Version;
        var previousGroups = data.Groups.ToList();
        var previousMembership = data.Version < 3 ? data.Items.Select(item => (Item: item, item.GroupId)).ToList() : [];
        try
        {
            if (data.Version < 3)
            {
                VaultBackupService.ValidateItems(data.Items, enforceItemLimit: false);
                MigrateGroupMembership(data);
            }
            var payload = encryptionUsesEnvelope
                ? encryptionService.EncryptObject(data, encryptionKey!, MasterPasswordService.VaultContext)
                : encryptionService.EncryptObject(data, encryptionKey!);
            EnsureOpen();
            storageService.SaveStateVerified(storageService.LoadConfig(), payload, (_, _) => EnsureOpen(), () => EnsureOpen());
        }
        catch
        {
            if (ReferenceEquals(data, vaultData))
            {
                data.Version = previousVersion;
                data.Groups = previousGroups;
                foreach (var (item, groupId) in previousMembership) item.GroupId = groupId;
            }
            throw;
        }
    }

    private void UpdateBackupHealth(
        DateTimeOffset? lastExternalBackupAt = null,
        DateTimeOffset? lastVerifiedBackupAt = null)
    {
        var config = storageService.LoadConfig();
        if (lastExternalBackupAt.HasValue) config.LastExternalBackupAt = lastExternalBackupAt;
        if (lastVerifiedBackupAt.HasValue) config.LastVerifiedBackupAt = lastVerifiedBackupAt;
        config.UpdatedAt = utcNow();
        SaveSessionConfig(config);
    }

    private void SaveSessionConfig(AppConfig config)
    {
        Interlocked.Increment(ref mutationVersion);
        EnsureOpen();
        if (!MatchesSession(storageService.LoadConfig())) throw new OperationCanceledException();
        storageService.SaveStateVerified(config, storageService.LoadVaultPayload(), (_, _) => EnsureOpen(), () => EnsureOpen());
        sessionIdentity = Identity(config);
    }

    private static string ReadBoundedBackupFile(string backupPath)
    {
        if (string.IsNullOrWhiteSpace(backupPath))
        {
            throw new ArgumentException("A backup file is required.", nameof(backupPath));
        }

        var info = new FileInfo(backupPath);
        if (!info.Exists)
        {
            throw new FileNotFoundException("The selected backup file was not found.", backupPath);
        }
        return VaultStorageService.ReadBoundedTextFile(backupPath, VaultBackupService.MaxBackupJsonCharacters);
    }

    internal static void WriteExternalBackupFile(string destinationPath, string backupJson, Action<string> verify)
    {
        if (string.IsNullOrWhiteSpace(destinationPath))
        {
            throw new ArgumentException("A backup destination is required.", nameof(destinationPath));
        }

        var fullPath = Path.GetFullPath(destinationPath);
        var directory = Path.GetDirectoryName(fullPath)
            ?? throw new ArgumentException("The backup destination is invalid.", nameof(destinationPath));
        if (!Directory.Exists(directory))
        {
            throw new DirectoryNotFoundException("The backup destination folder does not exist.");
        }

        var tempPath = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(tempPath, backupJson);
            try { verify(tempPath); }
            catch (Exception ex)
            {
                throw new BackupOperationException(
                    "Backup verification failed before saving. Any previous backup was preserved.", ex);
            }
            File.Move(tempPath, fullPath, overwrite: true);
            try { verify(fullPath); }
            catch (Exception ex)
            {
                throw new BackupOperationException(
                    "The backup file was written, but verification failed. Do not rely on it for recovery; create and verify another backup.", ex);
            }
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    private VaultItem FindItem(Guid id)
    {
        return vaultData!.Items.FirstOrDefault(item => item.Id == id && !item.IsDeleted)
            ?? throw new InvalidOperationException("The selected vault item no longer exists.");
    }

    private VaultItem FindAnyItem(Guid id) => vaultData!.Items.FirstOrDefault(item => item.Id == id)
        ?? throw new InvalidOperationException("The selected vault item no longer exists.");

    private bool TryVerifyCurrentMasterPassword(string masterPassword, AppConfig config, out byte[] verificationKey)
    {
        verificationKey = [];
        if (!masterPasswordService.TryUnlockConfig(masterPassword, config, out verificationKey, out _)) return false;
        if (encryptionKey is not { Length: > 0 }
            || verificationKey.Length != encryptionKey.Length
            || !CryptographicOperations.FixedTimeEquals(verificationKey, encryptionKey))
        {
            CryptographicOperations.ZeroMemory(verificationKey);
            verificationKey = [];
            return false;
        }
        return true;
    }

    private void PurgeExpiredTrash()
    {
        var cutoff = utcNow().AddDays(-TrashRetentionDays);
        var data = vaultData!;
        var previousItems = data.Items;
        var retainedItems = previousItems.Where(item => !item.IsDeleted || item.DeletedAt is not { } deletedAt || deletedAt > cutoff).ToList();
        if (retainedItems.Count == previousItems.Count) return;
        data.Items = retainedItems;
        try { SaveVault(); }
        catch
        {
            if (ReferenceEquals(data, vaultData)) data.Items = previousItems;
            throw;
        }
    }

    private void RequireSensitiveTotp(string code)
    {
        if (!VerifyTotpForSensitiveAction(code))
        {
            throw new UnauthorizedAccessException("Authenticator verification failed.");
        }
    }

    private void EnsureMasterPasswordUnlocked()
    {
        if (encryptionKey is null || vaultData is null)
        {
            throw new InvalidOperationException("The vault is not unlocked with the Master Password.");
        }
    }

    private void EnsureOpen(bool allowRecoverySetup = false)
    {
        CheckExpiration();
        EnsureMasterPasswordUnlocked();

        if (!isVaultOpen)
        {
            throw new InvalidOperationException("The vault requires Authenticator verification before it can be opened.");
        }

        if (totpSecretBase32 is null)
            throw new UnauthorizedAccessException("A Google Authenticator secret is required to open the vault.");

        if (recoveryKeyRequired && !allowRecoverySetup)
            throw new InvalidOperationException("Save a Recovery Key before accessing the vault.");

        if (!IsSignInSessionActive)
        {
            if (signInSessionExpiresAt is not null) ClearSession();
            throw new InvalidOperationException("The sign-in session expired. Unlock the vault again to continue.");
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
    }

    private void ValidateVaultItem(VaultItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (string.IsNullOrWhiteSpace(item.Title))
        {
            throw new ArgumentException("Title is required.", nameof(item));
        }

        if (!Enum.IsDefined(item.Type))
        {
            throw new ArgumentException("The selected vault item type is not supported.", nameof(item));
        }

        item.RecoveryCodes ??= [];
        item.PasswordHistory ??= [];
        if (item.GroupId is { } groupId && !vaultData!.Groups.Any(group => group.Id == groupId))
            throw new ArgumentException("The selected group does not exist.", nameof(item));
        if (string.IsNullOrWhiteSpace(item.Password) && item.RecoveryCodes.Count == 0
            && string.IsNullOrWhiteSpace(item.TotpSecretBase32))
        {
            throw new ArgumentException("A password, TOTP configuration, or at least two recovery codes are required.", nameof(item));
        }

        if (string.IsNullOrWhiteSpace(item.Password) && item.PasswordHistory.Count != 0)
        {
            throw new ArgumentException("Password history requires a password.", nameof(item));
        }

        if (item.Type == VaultItemType.Password && !string.IsNullOrWhiteSpace(item.TotpSecretBase32))
        {
            item.SetTotpConfiguration(totpService.NormalizeConfiguration(item.GetTotpConfiguration()!));
        }
        else if (string.IsNullOrWhiteSpace(item.TotpSecretBase32))
        {
            item.SetTotpConfiguration(null);
        }

        if (item.Type == VaultItemType.RecoveryCodes
            && (!string.IsNullOrEmpty(item.Password)
                || !string.IsNullOrEmpty(item.TotpSecretBase32)
                || item.RecoveryCodes.Count < 2))
        {
            throw new ArgumentException("A recovery-code item requires at least two codes and cannot contain a password.", nameof(item));
        }

        VaultBackupService.ValidateItems([item]);
    }

    private static VaultItem Clone(VaultItem item, bool includePassword)
    {
        return new VaultItem
        {
            Id = item.Id,
            Title = item.Title,
            Type = item.Type,
            Username = item.Username,
            Password = includePassword ? item.Password : string.Empty,
            TotpSecretBase32 = includePassword ? item.TotpSecretBase32 : string.Empty,
            TotpIssuer = includePassword ? item.TotpIssuer : string.Empty,
            TotpAccountName = includePassword ? item.TotpAccountName : string.Empty,
            TotpAlgorithm = includePassword ? item.TotpAlgorithm : TotpAlgorithm.Sha1,
            TotpDigits = includePassword ? item.TotpDigits : 6,
            TotpPeriod = includePassword ? item.TotpPeriod : 30,
            RecoveryCodes = includePassword ? [.. item.RecoveryCodes] : [],
            Url = item.Url,
            HideUrl = item.HideUrl,
            Notes = item.Notes,
            HideNotes = item.HideNotes,
            IsFavorite = item.IsFavorite,
            GroupId = item.GroupId,
            LegacyFolder = item.LegacyFolder,
            PasswordHistory = includePassword
                ? item.PasswordHistory.Select(entry => new PasswordHistoryEntry
                {
                    Password = entry.Password,
                    ChangedAt = entry.ChangedAt
                }).ToList()
                : [],
            IsDeleted = item.IsDeleted,
            DeletedAt = item.DeletedAt,
            CreatedAt = item.CreatedAt,
            UpdatedAt = item.UpdatedAt,
            PasswordChangedAt = item.PasswordChangedAt
        };
    }

    private VaultItem CloneForList(VaultItem item)
    {
        var clone = Clone(item, includePassword: false);
        clone.RecoveryCodeCount = item.RecoveryCodes.Count;
        clone.HasPassword = !string.IsNullOrWhiteSpace(item.Password);
        clone.HasTotp = !string.IsNullOrWhiteSpace(item.TotpSecretBase32);
        clone.PasswordChangedAt = clone.HasPassword ? PasswordLifecycle.GetEffectivePasswordChangedAt(item, utcNow()) : null;
        if (clone.HideUrl)
        {
            clone.Url = string.Empty;
        }

        if (clone.HideNotes)
        {
            clone.Notes = string.Empty;
        }

        return clone;
    }

    private static void NormalizeItems(IEnumerable<VaultItem> items, DateTimeOffset utcNow, bool normalizePasswordDates = true)
    {
        foreach (var item in items)
        {
            item.RecoveryCodes ??= [];
            item.PasswordHistory ??= [];
            if (!normalizePasswordDates) continue;
            if (item.Type == VaultItemType.RecoveryCodes || string.IsNullOrWhiteSpace(item.Password))
            {
                item.PasswordChangedAt = null;
            }
            else if (item.PasswordChangedAt is not { } changedAt || changedAt.ToUniversalTime() > utcNow.ToUniversalTime())
            {
                item.PasswordChangedAt = PasswordLifecycle.GetEffectivePasswordChangedAt(item, utcNow);
            }
        }
    }

    private static void MigrateGroupMembership(VaultData data)
    {
        var removed = data.Groups.Where(group => string.Equals(group.Name, "Ungrouped", StringComparison.OrdinalIgnoreCase))
            .Select(group => group.Id).ToHashSet();
        foreach (var item in data.Items.Where(item => item.GroupId is { } id && removed.Contains(id))) item.GroupId = null;
        data.Groups.RemoveAll(group => removed.Contains(group.Id));
        data.Version = 3;
    }

    private static void NormalizeGroups(VaultData data, DateTimeOffset now)
    {
        data.Groups ??= [];
        foreach (var group in data.Groups)
        {
            group.Name = ValidateGroupName(group.Name);
            // Invalid cosmetic metadata from older builds must not prevent opening the vault.
            try { group.AccentColor = NormalizeAccentColor(group.AccentColor); }
            catch (ArgumentException) { group.AccentColor = null; }
        }
        foreach (var item in data.Items)
        {
            if (string.IsNullOrWhiteSpace(item.LegacyFolder)) continue;
            var name = item.LegacyFolder.Trim();
            var group = data.Groups.FirstOrDefault(group => string.Equals(group.Name, name, StringComparison.CurrentCultureIgnoreCase));
            if (group is null)
            {
                group = new VaultGroup { Name = name, SortOrder = data.Groups.Count, CreatedAt = now, UpdatedAt = now };
                data.Groups.Add(group);
            }
            item.GroupId = group.Id;
            item.LegacyFolder = null;
        }
        var validIds = data.Groups.Select(group => group.Id).ToHashSet();
        foreach (var item in data.Items.Where(item => item.GroupId is not null && !validIds.Contains(item.GroupId.Value))) item.GroupId = null;
    }

    private void MigrateImportedFolders(IEnumerable<VaultItem> items, DateTimeOffset now)
    {
        foreach (var item in items)
        {
            if (string.IsNullOrWhiteSpace(item.LegacyFolder)) continue;
            var name = item.LegacyFolder.Trim();
            var group = vaultData!.Groups.FirstOrDefault(group => string.Equals(group.Name, name, StringComparison.CurrentCultureIgnoreCase));
            if (group is null)
            {
                group = new VaultGroup { Name = name, SortOrder = vaultData.Groups.Count, CreatedAt = now, UpdatedAt = now };
                vaultData.Groups.Add(group);
            }
            item.GroupId = group.Id;
            item.LegacyFolder = null;
        }
    }

    private static VaultGroup CloneGroup(VaultGroup group) => new()
    {
        Id = group.Id,
        Name = group.Name,
        AccentColor = group.AccentColor,
        SortOrder = group.SortOrder,
        CreatedAt = group.CreatedAt,
        UpdatedAt = group.UpdatedAt
    };

    private static string ValidateGroupName(string name)
    {
        name = name?.Trim() ?? string.Empty;
        if (name.Length == 0) throw new ArgumentException("Group name is required.", nameof(name));
        if (name.Length > 100) throw new ArgumentException("Group name cannot exceed 100 characters.", nameof(name));
        return name;
    }

    private static string? NormalizeAccentColor(string? value)
    {
        value = value?.Trim();
        if (string.IsNullOrEmpty(value)) return null;
        if (value.Length != 7 || value[0] != '#' || !int.TryParse(value.AsSpan(1), System.Globalization.NumberStyles.AllowHexSpecifier, null, out _))
            throw new ArgumentException("Accent color must use #RRGGBB format.", nameof(value));
        return value.ToUpperInvariant();
    }
}
