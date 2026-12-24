using System.Security.Cryptography;
using System.Text.Json;
using PasswordTool.Core.Models;

namespace PasswordTool.Core.Services;

public sealed record PasskeyInfo(Guid Id, string Name, bool External, bool ReplacesOtp, bool Offline, bool Preferred);
public enum PasskeyChange { Rename, Remove, Prefer, RequireOtp, ReplaceOtp, DisableOffline, UsePassword, EnableOffline }

public sealed partial class VaultService
{
    internal sealed record KeyEntry(Guid Id, string Name, bool External, byte[] Credential, byte[] PublicKey,
        bool ReplacesOtp, byte[]? Salt, string? Wrapped);
    internal sealed record LocalKeys(string Vault, Guid? Preferred, KeyEntry[] Entries, byte[] Mac);
    internal sealed record KeyAttempt(LocalKeys Before, DateTimeOffset Deadline, long Version);
    // A Settings trial cannot authorize an edit or a sign-in. Keep the challenge
    // with the selected credential and consume it even when verification fails.
    internal sealed record KeyTrial(Guid Id, byte[] Credential, bool External, byte[]? Salt,
        string Vault, byte[] IndexMac, DateTimeOffset Deadline, long Version)
    {
        internal PasskeyCeremony Proof { get; } = new(false);
    }
    private string KeyFile => Path.Combine(storageService.AppDirectory, ".passkeys");

    private static byte[] KeyFileMac(LocalKeys keys, byte[] dek)
    {
        var macKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, dek, 32, info: "YourSafe/passkeys/index/1"u8.ToArray());
        try { return HMACSHA256.HashData(macKey, JsonSerializer.SerializeToUtf8Bytes(new { keys.Vault, keys.Preferred, keys.Entries })); }
        finally { CryptographicOperations.ZeroMemory(macKey); }
    }

    private static void CheckMac(LocalKeys keys, byte[] dek)
    {
        if (!CryptographicOperations.FixedTimeEquals(KeyFileMac(keys, dek), keys.Mac))
            throw new CryptographicException();
    }

    private LocalKeys ReadKeys(IPasskeyProvider provider, AppConfig config)
    {
        var identity = Identity(config);
        if (File.Exists(KeyFile))
        {
            var bytes = Convert.FromBase64String(VaultStorageService.ReadBoundedTextFile(KeyFile, VaultStorageService.MaxMetadataFileBytes));
            var keys = JsonSerializer.Deserialize<LocalKeys>(provider.Unprotect(bytes)) ?? throw new CryptographicException();
            if (keys.Vault == identity) return keys;
        }
        return new(identity, null, [], []);
    }

    internal PasskeyInfo[] ListPasskeys(IPasskeyProvider provider)
    {
        if (!IsInitialized) return [];
        var keys = ReadKeys(provider, storageService.LoadConfig());
        if (IsVaultUnlocked && (keys.Entries.Length != 0 || keys.Mac.Length != 0)) CheckMac(keys, encryptionKey!);
        return keys.Entries.Select(k => new PasskeyInfo(k.Id, k.Name, k.External, k.ReplacesOtp,
            k.Wrapped != null, keys.Preferred == k.Id)).ToArray();
    }

    internal KeyTrial BeginKeyTrial(IPasskeyProvider provider, Guid id)
    {
        EnsureOpen();
        var config = storageService.LoadConfig();
        if (!MatchesSession(config)) throw new OperationCanceledException();
        var keys = ReadKeys(provider, config);
        CheckMac(keys, encryptionKey!);
        var entry = keys.Entries.Single(k => k.Id == id);
        return new(id, entry.Credential, entry.External, entry.Wrapped == null ? null : entry.Salt,
            keys.Vault, keys.Mac, deadlineNow().AddMinutes(1), MutationVersion);
    }

    internal void VerifyKeyTrial(IPasskeyProvider provider, KeyTrial trial, PasskeyAssertion response, CancellationToken token)
    {
        EnsureOpen();
        token.ThrowIfCancellationRequested();
        var config = storageService.LoadConfig();
        if (trial.Deadline <= deadlineNow() || trial.Version != MutationVersion ||
            trial.Vault != Identity(config)) throw new OperationCanceledException();
        var keys = ReadKeys(provider, config);
        CheckMac(keys, encryptionKey!);
        if (!CryptographicOperations.FixedTimeEquals(trial.IndexMac, keys.Mac)) throw new OperationCanceledException();
        var entry = keys.Entries.Single(k => k.Id == trial.Id);
        trial.Proof.Verify(response, entry.Credential, entry.PublicKey);
        if (entry.Wrapped != null) VerifyOfflineKey(config, entry, response);
        EnsureOpen();
        token.ThrowIfCancellationRequested();
    }

    internal KeyAttempt AuthorizeKeyChange(IPasskeyProvider provider, string password, string otp)
    {
        EnsureOpen();
        var config = storageService.LoadConfig();
        if (config.Version is not (4 or 5) || !MatchesSession(config) ||
            !TryVerifyCurrentMasterPassword(password, config, out var verified)) throw new UnauthorizedAccessException();
        try
        {
            if (!VerifyCurrentAuthenticatorCode(otp)) throw new UnauthorizedAccessException();
            var keys = ReadKeys(provider, config);
            if (keys.Entries.Length != 0 || keys.Mac.Length != 0) CheckMac(keys, verified);
            return new(keys, deadlineNow().AddMinutes(2), MutationVersion);
        }
        finally { CryptographicOperations.ZeroMemory(verified); }
    }

    private AppConfig CheckAttempt(IPasskeyProvider provider, KeyAttempt attempt)
    {
        var config = storageService.LoadConfig();
        if (attempt.Deadline <= deadlineNow() || attempt.Version != MutationVersion ||
            attempt.Before.Vault != Identity(config) ||
            !CryptographicOperations.FixedTimeEquals(attempt.Before.Mac, ReadKeys(provider, config).Mac))
            throw new OperationCanceledException();
        return config;
    }

    private void CommitKeys(IPasskeyProvider provider, KeyAttempt attempt, LocalKeys keys, CancellationToken token)
    {
        EnsureOpen();
        var signed = keys with { Mac = KeyFileMac(keys, encryptionKey!) };
        var file = Convert.ToBase64String(provider.Protect(JsonSerializer.SerializeToUtf8Bytes(signed)));
        CheckAttempt(provider, attempt);
        EnsureOpen();
        token.ThrowIfCancellationRequested();
        storageService.SavePasskeys(file);
        Interlocked.Increment(ref mutationVersion);
    }

    private static string KeyName(string name)
    {
        name = name.Trim();
        if (name.Length is < 1 or > 48 || name.Any(char.IsControl)) throw new ArgumentException("Invalid key name.");
        return name;
    }

    internal void ChangeKey(IPasskeyProvider provider, KeyAttempt attempt, Guid id, PasskeyChange change,
        string name, CancellationToken token)
    {
        var keys = attempt.Before;
        var current = keys.Entries.Single(k => k.Id == id);
        var replacement = change switch
        {
            PasskeyChange.Rename => current with { Name = KeyName(name) },
            PasskeyChange.RequireOtp => current with { ReplacesOtp = false },
            PasskeyChange.ReplaceOtp => current with { ReplacesOtp = true },
            PasskeyChange.DisableOffline => current with { Salt = null, Wrapped = null },
            PasskeyChange.Prefer or PasskeyChange.UsePassword or PasskeyChange.Remove => current,
            _ => throw new ArgumentOutOfRangeException(nameof(change))
        };
        // Every mutation has just proved the independent password + OTP fallback.
        var entries = change == PasskeyChange.Remove ? keys.Entries.Where(k => k.Id != id).ToArray()
            : keys.Entries.Select(k => k.Id == id ? replacement : k).ToArray();
        var preferred = change == PasskeyChange.Prefer ? id :
            change == PasskeyChange.UsePassword || (change == PasskeyChange.Remove && keys.Preferred == id) ? null : keys.Preferred;
        CommitKeys(provider, attempt, keys with { Entries = entries, Preferred = preferred }, token);
    }

    internal static KeyEntry NewKey(KeyAttempt attempt, string name, bool external, bool replaceOtp,
        PasskeyCeremony creation, PasskeyRegistration registration)
    {
        if (attempt.Before.Entries.Length >= 10 ||
            attempt.Before.Entries.Any(k => k.Credential.AsSpan().SequenceEqual(registration.CredentialId)))
            throw new InvalidOperationException("Duplicate key or registration limit reached.");
        return new(Guid.NewGuid(), KeyName(name), external, registration.CredentialId.ToArray(),
            creation.ReadPublicKey(registration), replaceOtp, null, null);
    }

    internal void RegisterKey(IPasskeyProvider provider, KeyAttempt attempt, KeyEntry entry,
        PasskeyCeremony proof, PasskeyAssertion assertion, CancellationToken token)
    {
        EnsureOpen();
        proof.Verify(assertion, entry.Credential, entry.PublicKey);
        var keys = attempt.Before;
        CommitKeys(provider, attempt, keys with { Entries = [.. keys.Entries, entry] }, token);
    }

    internal KeyAttempt BeginKeySignIn(IPasskeyProvider provider)
    {
        ThrowIfDisposed();
        CheckExpiration();
        if (IsSignInSessionActive || isVaultOpen) throw new InvalidOperationException();
        LockVault();
        var config = storageService.LoadConfig();
        if (config.Version is not (4 or 5) || config.RecoveryKeySlot is null) throw new UnauthorizedAccessException();
        return new(ReadKeys(provider, config), deadlineNow().AddMinutes(1), MutationVersion);
    }

    internal void CompleteKeySignIn(IPasskeyProvider provider, KeyAttempt attempt, Guid id, PasskeyCeremony proof,
        PasskeyAssertion assertion, string password, string otp, bool offline, CancellationToken token)
    {
        ThrowIfDisposed();
        var entry = attempt.Before.Entries.Single(k => k.Id == id);
        proof.Verify(assertion, entry.Credential, entry.PublicKey);
        var config = CheckAttempt(provider, attempt);
        byte[] key = [];
        try
        {
            string secret;
            if (offline)
            {
                key = OpenOfflineKey(config, entry, assertion);
                secret = encryptionService.DecryptString(config.EncryptedTotpSecret, key, MasterPasswordService.TotpSecretContext);
            }
            else if (!masterPasswordService.TryUnlockConfig(password, config, out key, out secret))
                throw new UnauthorizedAccessException();

            CheckMac(attempt.Before, key);
            if (string.IsNullOrWhiteSpace(secret) || (!entry.ReplacesOtp && !ConsumeCode(secret, otp)))
                throw new UnauthorizedAccessException();
            CheckAttempt(provider, attempt);
            token.ThrowIfCancellationRequested();
            OpenAuthenticatedVault(config, key, secret, offline ? UnlockMethod.Passkey : UnlockMethod.MasterPassword, newLogin: true);
            key = [];
        }
        catch
        {
            ClearSession();
            throw;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
}
