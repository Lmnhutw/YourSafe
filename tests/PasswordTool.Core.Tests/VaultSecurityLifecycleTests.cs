using System.Security.Cryptography;
using System.Text.Json;
using OtpNet;
using PasswordTool.Core.Models;
using PasswordTool.Core.Services;

namespace PasswordTool.Core.Tests;

public sealed class VaultSecurityLifecycleTests : IDisposable
{
    private readonly string tempDirectory = Path.Combine(Path.GetTempPath(), "PasswordTool.Security.Tests", Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Upgrade_cleans_legacy_file_without_changing_vault_or_bypassing_login(bool locked)
    {
        if (locked && !OperatingSystem.IsWindows()) return;
        const string password = "correct horse battery staple";
        var storage = new VaultStorageService(tempDirectory);
        var totp = new TotpService();
        var secret = totp.GenerateSecret();
        var path = Path.Combine(tempDirectory, ".trusted-unlock");
        using (var original = new VaultService(storage, new EncryptionService(), totp))
        {
            original.InitializeNewVault(password, secret, ComputeTotp(secret), RecoveryKeyService.Generate(), true);
            original.AddItem(new VaultItem { Title = "Preserved", Password = "test password" });
        }
        Assert.False(File.Exists(path));
        var config = File.ReadAllBytes(storage.ConfigPath);
        var payload = File.ReadAllBytes(storage.VaultPath);
        File.WriteAllText(path, "invalid legacy content");
        if (OperatingSystem.IsWindows() && !locked)
            File.SetAttributes(path, FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReadOnly);

        using (var blocker = locked ? File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None) : null)
        using (var upgraded = new VaultService(new VaultStorageService(tempDirectory), new EncryptionService(), totp))
        {
            Assert.Equal(locked, File.Exists(path));
            Assert.False(upgraded.IsSignInSessionActive);
            Assert.Throws<InvalidOperationException>(() => upgraded.VerifyTotpForSession(ComputeTotp(secret)));
            Assert.True(upgraded.UnlockWithMasterPassword(password).Success);
            Assert.False(upgraded.VerifyTotpForSession("invalid"));
            Assert.True(upgraded.UnlockWithMasterPassword(password).Success);
            Assert.Throws<InvalidOperationException>(() => upgraded.GetItems());
            Assert.True(upgraded.VerifyTotpForSession(ComputeTotp(secret)));
            Assert.Equal("Preserved", Assert.Single(upgraded.GetItems()).Title);
            Assert.Equal(locked, File.Exists(path));
        }

        _ = new VaultStorageService(tempDirectory);
        Assert.False(File.Exists(path));
        Assert.Equal(config, File.ReadAllBytes(storage.ConfigPath));
        Assert.Equal(payload, File.ReadAllBytes(storage.VaultPath));
    }

    [Fact]
    public void Vault_lock_and_reunlock_preserve_the_original_sign_in_deadline()
    {
        var now = DateTimeOffset.UtcNow;
        var totp = new TotpService();
        var secret = totp.GenerateSecret();
        using var vault = new VaultService(new VaultStorageService(tempDirectory), new EncryptionService(), totp, utcNow: () => now);
        const string password = "correct horse battery staple";
        vault.InitializeNewVault(password, secret, ComputeTotp(secret), RecoveryKeyService.Generate(), true);
        vault.AddItem(new VaultItem { Title = "Email", Password = "secret" });
        vault.LockVault();
        Assert.True(vault.IsSignInSessionActive);
        Assert.Throws<InvalidOperationException>(() => vault.GetItems());
        Assert.False(vault.UnlockWithMasterPassword("wrong password").Success);
        Assert.True(vault.IsSignInSessionActive);
        now = now.AddHours(4);
        Assert.True(vault.UnlockWithMasterPassword(password).Success);
        Assert.Single(vault.GetItems());
        Assert.True(vault.VerifyTotpForSession(ComputeTotp(secret)));
        now = now.AddHours(1);
        Assert.False(vault.IsSignInSessionActive);
        Assert.Throws<InvalidOperationException>(() => vault.GetItems());
        vault.ClearSession();
        Assert.False(vault.IsSignInSessionActive);
    }

    [Fact]
    public void New_configs_use_argon2id_and_legacy_pbkdf2_configs_remain_unlockable()
    {
        var encryption = new EncryptionService();
        var service = new MasterPasswordService(encryption);
        const string password = "correct horse battery staple";
        var current = service.CreateConfig(password, string.Empty);
        Assert.Equal(MasterPasswordService.Argon2idAlgorithm, current.KdfAlgorithm);
        Assert.False(MasterPasswordService.NeedsKdfUpgrade(current));

        var legacy = new AppConfig
        {
            Version = 1,
            KdfAlgorithm = MasterPasswordService.Pbkdf2Algorithm,
            KdfIterations = MasterPasswordService.DefaultPbkdf2Iterations,
            KeySizeBytes = MasterPasswordService.DefaultKeySizeBytes,
            SaltBase64 = Convert.ToBase64String(RandomNumberGenerator.GetBytes(MasterPasswordService.SaltSizeBytes))
        };
        var key = service.DeriveKey(password, legacy);
        try
        {
            legacy.EncryptedTotpSecret = encryption.EncryptString("JBSWY3DPEHPK3PXP", key);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }

        Assert.True(service.TryUnlockConfig(password, legacy, out var unlockedKey, out var secret));
        CryptographicOperations.ZeroMemory(unlockedKey);
        Assert.Equal("JBSWY3DPEHPK3PXP", secret);
        Assert.True(MasterPasswordService.NeedsKdfUpgrade(legacy));
    }

    [Fact]
    public void Expiry_during_master_password_unlock_does_not_restore_vault_keys()
    {
        var now = DateTimeOffset.UtcNow;
        var expireDuringUnlock = false;
        var clockReads = 0;
        var totp = new TotpService();
        var secret = totp.GenerateSecret();
        using var vault = new VaultService(new VaultStorageService(tempDirectory), new EncryptionService(), totp,
            utcNow: () => expireDuringUnlock && ++clockReads > 1 ? now.AddHours(5) : now);
        const string password = "correct horse battery staple";
        vault.InitializeNewVault(password, secret, ComputeTotp(secret), RecoveryKeyService.Generate(), true);
        vault.LockVault();
        expireDuringUnlock = true;
        Assert.False(vault.UnlockWithMasterPassword(password).Success);
        Assert.False(vault.IsSignInSessionActive);
        Assert.False(vault.IsVaultUnlocked);
        Assert.Throws<InvalidOperationException>(() => vault.GetItems());
    }

    [Fact]
    public void Changing_master_password_rewraps_the_vault_key_and_invalidates_the_old_password()
    {
        var storage = new VaultStorageService(tempDirectory);
        var totp = new TotpService();
        var secret = totp.GenerateSecret();
        using var vault = new VaultService(storage, new EncryptionService(), totp);
        vault.InitializeNewVault("correct horse battery staple", secret, ComputeTotp(secret), RecoveryKeyService.Generate(), true);
        vault.AddItem(new VaultItem { Title = "Email", Password = "account secret" });

        var vaultCiphertext = File.ReadAllText(storage.VaultPath);
        Assert.True(vault.TryChangeMasterPassword("correct horse battery staple", "a completely different master password", out var error), error);
        Assert.Equal(vaultCiphertext, File.ReadAllText(storage.VaultPath));
        vault.ClearSession();
        Assert.False(vault.TryUnlockMasterPassword("correct horse battery staple", out _));
        Assert.True(vault.TryUnlockMasterPassword("a completely different master password", out error), error);
        Assert.True(vault.VerifyTotpForSession(ComputeTotp(secret)));
        Assert.Single(vault.GetItems());
        Assert.DoesNotContain("account secret", File.ReadAllText(storage.VaultPath));
    }

    [Fact]
    public void Kdf_upgrade_preserves_security_timers_and_backup_health_metadata()
    {
        var now = new DateTimeOffset(2026, 9, 17, 12, 0, 0, TimeSpan.Zero);
        var lastBackup = now.AddDays(-2);
        var lastVerified = now.AddDays(-1);
        var storage = new VaultStorageService(tempDirectory);
        var encryption = new EncryptionService();
        var masterPasswords = new MasterPasswordService(encryption);
        var totp = new TotpService();
        var secret = totp.GenerateSecret();
        const string password = "correct horse battery staple";
        var legacy = new AppConfig
        {
            Version = 1,
            KdfAlgorithm = MasterPasswordService.Pbkdf2Algorithm,
            KdfIterations = MasterPasswordService.DefaultPbkdf2Iterations,
            KeySizeBytes = MasterPasswordService.DefaultKeySizeBytes,
            SaltBase64 = Convert.ToBase64String(RandomNumberGenerator.GetBytes(MasterPasswordService.SaltSizeBytes)),
            InactivityLockTimeoutMinutes = 25,
            SensitiveActionTimeoutMinutes = 3,
            LastExternalBackupAt = lastBackup,
            LastVerifiedBackupAt = lastVerified
        };
        var key = masterPasswords.DeriveKey(password, legacy);
        try
        {
            legacy.EncryptedTotpSecret = encryption.EncryptString(secret, key);
            storage.SaveState(legacy, encryption.EncryptObject(new VaultData(), key));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }

        using var vault = new VaultService(storage, encryption, totp, utcNow: () => now);
        Assert.True(vault.TryUnlockMasterPassword(password, out var unlockError), unlockError);
        Assert.True(vault.VerifyTotpForSession(ComputeTotp(secret)));
        vault.SaveRecoveryKey(password, RecoveryKeyService.Generate(), true);
        Assert.False(vault.NeedsKdfUpgrade);
        Assert.True(vault.TryUpgradeKdf(password, out var upgradeError), upgradeError);

        var upgraded = storage.LoadConfig();
        Assert.Equal(MasterPasswordService.Argon2idAlgorithm, upgraded.KdfAlgorithm);
        Assert.Equal(1, upgraded.InactivityLockTimeoutMinutes);
        Assert.Equal(5, upgraded.SensitiveActionTimeoutMinutes);
        Assert.Equal(lastBackup, upgraded.LastExternalBackupAt);
        Assert.Equal(lastVerified, upgraded.LastVerifiedBackupAt);
    }

    [Fact]
    public void Password_history_trash_and_local_security_check_work_without_exposing_secrets()
    {
        var now = new DateTimeOffset(2026, 9, 16, 0, 0, 0, TimeSpan.Zero);
        var storage = new VaultStorageService(tempDirectory);
        var totp = new TotpService();
        var secret = totp.GenerateSecret();
        var code = ComputeTotp(secret);
        using var vault = new VaultService(storage, new EncryptionService(), totp, utcNow: () => now);
        vault.InitializeNewVault("correct horse battery staple", secret, code, RecoveryKeyService.Generate(), true);
        now = now.AddDays(-400);
        var first = vault.AddItem(new VaultItem { Title = "Old weak account", Password = "duplicate" });
        var second = vault.AddItem(new VaultItem { Title = "Second weak account", Password = "duplicate" });
        vault.AddItem(new VaultItem { Title = "Third weak account", Password = "duplicate" });
        now = now.AddDays(400);

        var editable = vault.GetItemForEditing(first.Id, code);
        for (var index = 0; index < 11; index++)
        {
            editable.Password = $"replacement-{index:D2}-password";
            vault.UpdateItem(editable);
        }
        Assert.Equal(10, vault.GetPasswordHistory(first.Id, string.Empty).Count);

        var findings = vault.GetSecurityFindings(string.Empty);
        Assert.Contains(findings, finding => finding.ItemId == second.Id && finding.Type == VaultSecurityFindingType.WeakPassword);
        Assert.Contains(findings, finding => finding.ItemId == second.Id && finding.Type == VaultSecurityFindingType.ReusedPassword);
        Assert.Contains(findings, finding => finding.ItemId == second.Id && finding.Type == VaultSecurityFindingType.OldPassword);
        Assert.DoesNotContain(findings, finding => finding.Description.Contains("duplicate", StringComparison.Ordinal));

        vault.DeleteItem(second.Id);
        Assert.DoesNotContain(vault.GetItems(), item => item.Id == second.Id);
        Assert.Contains(vault.GetDeletedItems(), item => item.Id == second.Id);
        vault.RestoreDeletedItem(second.Id);
        Assert.Contains(vault.GetItems(), item => item.Id == second.Id);
        Assert.DoesNotContain("duplicate", File.ReadAllText(storage.VaultPath));
    }

    [Fact]
    public void Restoring_a_snapshot_restores_config_and_vault_as_one_pair_then_requires_unlock()
    {
        var storage = new VaultStorageService(tempDirectory);
        var totp = new TotpService();
        var secret = totp.GenerateSecret();
        using var vault = new VaultService(storage, new EncryptionService(), totp);
        const string master = "correct horse battery staple";
        vault.InitializeNewVault(master, secret, ComputeTotp(secret), RecoveryKeyService.Generate(), true);
        vault.AddItem(new VaultItem { Title = "First", Password = "first secret" });
        vault.AddItem(new VaultItem { Title = "Second", Password = "second secret" });
        var snapshot = vault.GetSnapshots().First();

        Assert.True(vault.TryRestoreSnapshot(snapshot.Id, master, out var error), error);
        Assert.Throws<InvalidOperationException>(() => vault.GetItems());
        Assert.True(vault.TryUnlockMasterPassword(master, out error), error);
        Assert.True(vault.VerifyTotpForSession(ComputeTotp(secret)));
        var item = Assert.Single(vault.GetItems());
        Assert.Equal("First", item.Title);
    }

    [Fact]
    public void Resetting_authenticator_replaces_the_secret_without_persisting_login()
    {
        var storage = new VaultStorageService(tempDirectory);
        var totp = new TotpService();
        var oldSecret = totp.GenerateSecret();
        var oldCode = ComputeTotp(oldSecret);
        var newSecret = totp.GenerateSecret();
        while (ComputeTotp(newSecret) == oldCode) newSecret = totp.GenerateSecret();
        var newCode = ComputeTotp(newSecret);
        using var vault = new VaultService(storage, new EncryptionService(), totp);
        const string master = "correct horse battery staple";
        vault.InitializeNewVault(master, oldSecret, oldCode, RecoveryKeyService.Generate(), true);

        var vaultCiphertext = File.ReadAllText(storage.VaultPath);
        Assert.True(vault.TryResetAuthenticator(master, newSecret, newCode, out var error), error);
        Assert.Equal(vaultCiphertext, File.ReadAllText(storage.VaultPath));
        vault.ClearSession();
        Assert.True(vault.TryUnlockMasterPassword(master, out error), error);
        Assert.False(vault.VerifyTotpForSession(oldCode));
        Assert.True(vault.TryUnlockMasterPassword(master, out error), error);
        Assert.True(vault.VerifyTotpForSession(newCode));
        Assert.False(File.Exists(Path.Combine(tempDirectory, ".trusted-unlock")));
        Assert.DoesNotContain(newSecret, File.ReadAllText(storage.ConfigPath));
    }

    [Fact]
    public void Storage_keeps_only_the_five_most_recent_complete_snapshots()
    {
        var storage = new VaultStorageService(tempDirectory);
        var encryption = new EncryptionService();
        var master = new MasterPasswordService(encryption);
        var config = master.CreateConfig("correct horse battery staple", string.Empty);
        var key = master.DeriveKey("correct horse battery staple", config);
        try
        {
            storage.SaveConfig(config);
            for (var index = 0; index < 8; index++)
            {
                storage.SaveVaultPayload(encryption.EncryptObject(new VaultData
                {
                    Items = [new VaultItem { Title = $"Item {index}", Password = $"password {index}" }]
                }, key));
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }

        var snapshots = storage.GetSnapshots();
        Assert.Equal(5, snapshots.Count);
        Assert.All(snapshots, snapshot =>
        {
            var directory = Path.Combine(storage.SnapshotsDirectory, snapshot.Id);
            Assert.True(File.Exists(Path.Combine(directory, ".config")));
            Assert.True(File.Exists(Path.Combine(directory, ".storage")));
        });
    }

    [Fact]
    public void Interrupted_paired_state_transaction_is_completed_on_the_next_open()
    {
        var storage = new VaultStorageService(tempDirectory);
        var encryption = new EncryptionService();
        var master = new MasterPasswordService(encryption);
        var config = master.CreateConfig("correct horse battery staple", string.Empty);
        var key = master.DeriveKey("correct horse battery staple", config);
        try
        {
            storage.SaveConfig(config);
            storage.SaveVaultPayload(encryption.EncryptObject(new VaultData(), key));
            var intendedVault = encryption.EncryptObject(new VaultData
            {
                Items = [new VaultItem { Title = "Recovered", Password = "encrypted secret" }]
            }, key);
            File.WriteAllText(Path.Combine(tempDirectory, ".state-transaction"), JsonSerializer.Serialize(new
            {
                ConfigJson = File.ReadAllText(storage.ConfigPath),
                VaultJson = intendedVault
            }));

            var recoveredStorage = new VaultStorageService(tempDirectory);
            var recovered = encryption.DecryptObject<VaultData>(recoveredStorage.LoadVaultPayload(), key);
            Assert.Equal("Recovered", Assert.Single(recovered.Items).Title);
            Assert.False(File.Exists(Path.Combine(tempDirectory, ".state-transaction")));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public void Dispose()
    {
        if (!Directory.Exists(tempDirectory)) return;
        foreach (var path in Directory.EnumerateFileSystemEntries(tempDirectory, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }
        Directory.Delete(tempDirectory, recursive: true);
    }

    private static string ComputeTotp(string secretBase32) => new Totp(Base32Encoding.ToBytes(secretBase32)).ComputeTotp();
}
