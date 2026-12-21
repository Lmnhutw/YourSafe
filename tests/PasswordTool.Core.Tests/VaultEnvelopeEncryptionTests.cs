using System.Security.Cryptography;
using System.Text.Json;
using OtpNet;
using PasswordTool.Core.Models;
using PasswordTool.Core.Services;

namespace PasswordTool.Core.Tests;

public sealed class VaultEnvelopeEncryptionTests : IDisposable
{
    private readonly string tempDirectory = Path.Combine(Path.GetTempPath(), "PasswordTool.Envelope.Tests", Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Fresh_login_reads_payload_only_after_valid_otp_and_clears_failed_attempts(bool legacy)
    {
        const string password = "correct horse battery staple";
        var storage = new VaultStorageService(tempDirectory);
        var encryption = new EncryptionService();
        var master = new MasterPasswordService(encryption);
        var totp = new TotpService();
        var secret = totp.GenerateSecret();
        var now = DateTimeOffset.UtcNow;
        var key = RandomNumberGenerator.GetBytes(32);
        try
        {
            storage.SaveConfig(legacy ? master.CreateConfig(password, secret)
                : master.CreateEnvelopeConfig(password, secret, key));
        }
        finally { CryptographicOperations.ZeroMemory(key); }

        // Missing payload makes any early read observable, even if the attempt never opens the UI.
        using var vault = new VaultService(storage, encryption, totp, utcNow: () => now);
        Assert.False(storage.HasVault);
        Assert.True(vault.ValidateMasterPassword(password));
        Assert.False(vault.ValidateMasterPassword("wrong password"));
        Assert.True(vault.UnlockWithMasterPassword(password).Success);
        Assert.Null(vault.VaultExpiresAt);
        Assert.False(vault.VerifyTotpForSession("invalid"));
        Assert.Throws<InvalidOperationException>(() => vault.VerifyTotpForSession(ComputeTotp(secret)));

        Assert.True(vault.UnlockWithMasterPassword(password).Success);
        now = now.AddMinutes(1);
        Assert.Throws<InvalidOperationException>(() => vault.VerifyTotpForSession(ComputeTotp(secret)));

        Assert.True(vault.UnlockWithMasterPassword(password).Success);
        Assert.Throws<OperationCanceledException>(() =>
            vault.VerifyTotpForSession(ComputeTotp(secret), new CancellationToken(true)));
        Assert.Throws<InvalidOperationException>(() => vault.VerifyTotpForSession(ComputeTotp(secret)));

        Assert.True(vault.UnlockWithMasterPassword(password).Success);
        Assert.Throws<FileNotFoundException>(() => vault.VerifyTotpForSession(ComputeTotp(secret)));
        Assert.False(vault.IsSignInSessionActive);
        Assert.False(vault.IsVaultUnlocked);
        Assert.Throws<InvalidOperationException>(() => vault.VerifyTotpForSession(ComputeTotp(secret)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Object_decryption_reads_utf8_and_rejects_malformed_json(bool envelope)
    {
        var encryption = new EncryptionService();
        var key = RandomNumberGenerator.GetBytes(32);
        const string json = """{"items":[{"title":"Tài khoản 🔐"}]}""";
        VaultData Read(string text) => envelope
            ? encryption.DecryptObject<VaultData>(encryption.EncryptString(text, key, MasterPasswordService.VaultContext), key, MasterPasswordService.VaultContext)
            : encryption.DecryptObject<VaultData>(encryption.EncryptString(text, key), key);
        try
        {
            Assert.Equal("Tài khoản 🔐", Assert.Single(Read(json).Items).Title);
            Assert.Throws<JsonException>(() => Read("{"));
            Assert.Throws<InvalidOperationException>(() => Read("null"));
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    [Fact]
    public void New_vault_uses_v4_envelope_format_and_purpose_bound_ciphertexts()
    {
        var storage = new VaultStorageService(tempDirectory);
        var encryption = new EncryptionService();
        var totp = new TotpService();
        var secret = totp.GenerateSecret();
        using var vault = new VaultService(storage, encryption, totp);
        vault.InitializeNewVault("correct horse battery staple", secret, ComputeTotp(secret), RecoveryKeyService.Generate(), true);
        vault.AddItem(new VaultItem { Title = "Email", Password = "envelope-only-secret" });

        var config = storage.LoadConfig();
        Assert.Equal(4, config.Version);
        Assert.NotNull(config.MasterKeySlot);
        Assert.False(string.IsNullOrWhiteSpace(config.MasterKeySlot!.WrappedVaultKey));
        Assert.DoesNotContain(secret, File.ReadAllText(storage.ConfigPath));
        Assert.DoesNotContain("envelope-only-secret", File.ReadAllText(storage.VaultPath));

        Assert.True(new MasterPasswordService(encryption).TryUnlockConfig(
            "correct horse battery staple", config, out var vaultKey, out var decryptedSecret));
        try
        {
            Assert.Equal(secret, decryptedSecret);
            Assert.ThrowsAny<CryptographicException>(() =>
                encryption.DecryptString(config.EncryptedTotpSecret, vaultKey, MasterPasswordService.VaultContext));
        }
        finally { CryptographicOperations.ZeroMemory(vaultKey); }
    }

    [Fact]
    public void Legacy_master_unlock_migrates_atomically_and_preserves_a_v2_snapshot()
    {
        const string password = "correct horse battery staple";
        var encryption = new EncryptionService();
        var totp = new TotpService();
        var secret = totp.GenerateSecret();
        var storage = CreateLegacyVault(tempDirectory, password, secret, encryption);
        var oldConfig = File.ReadAllText(storage.ConfigPath);

        using var vault = new VaultService(storage, encryption, totp);
        var result = vault.UnlockWithMasterPassword(password);

        Assert.Equal(VaultUnlockStatus.UnlockedMigrationDeferred, result.Status);
        Assert.Equal(oldConfig, File.ReadAllText(storage.ConfigPath));
        Assert.True(vault.VerifyTotpForSession(ComputeTotp(secret)));
        vault.SaveRecoveryKey(password, RecoveryKeyService.Generate(), true);
        Assert.Equal(4, storage.LoadConfig().Version);
        Assert.Equal("legacy password", vault.GetPassword(vault.GetItems().Single().Id, ComputeTotp(secret)));
        var snapshot = Assert.Single(storage.GetSnapshots());
        Assert.Equal(oldConfig, File.ReadAllText(Path.Combine(storage.SnapshotsDirectory, snapshot.Id, ".config")));

        Assert.True(vault.TryRestoreSnapshot(snapshot.Id, password, out var restoreError), restoreError);
        var remigration = vault.UnlockWithMasterPassword(password);
        Assert.Equal(VaultUnlockStatus.UnlockedMigrationDeferred, remigration.Status);
        Assert.True(vault.VerifyTotpForSession(new TotpService().GetCurrentCode(secret, DateTimeOffset.UtcNow.AddSeconds(30)).Code));
        vault.SaveRecoveryKey(password, RecoveryKeyService.Generate(), true);
        Assert.Equal(4, storage.LoadConfig().Version);
    }

    [Theory]
    [InlineData("staged")]
    [InlineData("verified")]
    [InlineData("config-replaced")]
    [InlineData("vault-replaced")]
    public void Migration_failure_preserves_the_legacy_pair_and_opens_a_deferred_session(string failingCheckpoint)
    {
        const string password = "correct horse battery staple";
        var encryption = new EncryptionService();
        var totp = new TotpService();
        var secret = totp.GenerateSecret();
        var initial = CreateLegacyVault(tempDirectory, password, secret, encryption);
        var oldConfig = File.ReadAllText(initial.ConfigPath);
        var oldVault = File.ReadAllText(initial.VaultPath);
        var faultingStorage = new VaultStorageService(tempDirectory, checkpoint =>
        {
            if (checkpoint == failingCheckpoint) throw new IOException("Injected state-write failure.");
        });

        using var vault = new VaultService(faultingStorage, encryption, totp);
        var result = vault.UnlockWithMasterPassword(password);

        Assert.Equal(VaultUnlockStatus.UnlockedMigrationDeferred, result.Status);
        Assert.True(vault.VerifyTotpForSession(ComputeTotp(secret)));
        Assert.Throws<IOException>(() => vault.SaveRecoveryKey(password, RecoveryKeyService.Generate(), true));
        Assert.Equal(oldConfig, File.ReadAllText(initial.ConfigPath));
        Assert.Equal(oldVault, File.ReadAllText(initial.VaultPath));
        Assert.Throws<InvalidOperationException>(() => vault.GetItems());
    }

    [Fact]
    public void Kdf_upgrade_rewraps_the_dek_without_changing_vault_ciphertext()
    {
        const string password = "correct horse battery staple";
        var storage = new VaultStorageService(tempDirectory);
        var encryption = new EncryptionService();
        var master = new MasterPasswordService(encryption);
        var totp = new TotpService();
        var secret = totp.GenerateSecret();
        using var vault = new VaultService(storage, encryption, totp);
        vault.InitializeNewVault(password, secret, ComputeTotp(secret), RecoveryKeyService.Generate(), true);
        vault.AddItem(new VaultItem { Title = "KDF", Password = "kdf secret" });

        var config = storage.LoadConfig();
        Assert.True(master.TryUnlockConfig(password, config, out var vaultKey, out _));
        try
        {
            config.MasterKeySlot!.KdfIterations = 2;
            config.MasterKeySlot.SaltBase64 = Convert.ToBase64String(RandomNumberGenerator.GetBytes(MasterPasswordService.SaltSizeBytes));
            var weakKek = master.DeriveKey(password, config.MasterKeySlot);
            try
            {
                config.MasterKeySlot.WrappedVaultKey = encryption.EncryptKey(vaultKey, weakKek, MasterPasswordService.MasterKeyContext);
            }
            finally { CryptographicOperations.ZeroMemory(weakKek); }
            storage.SaveConfig(config);
        }
        finally { CryptographicOperations.ZeroMemory(vaultKey); }

        vault.ClearSession();
        Assert.True(vault.TryUnlockMasterPassword(password, out var unlockError), unlockError);
        Assert.True(vault.VerifyTotpForSession(ComputeTotp(secret)));
        Assert.True(vault.NeedsKdfUpgrade);
        var vaultCiphertext = File.ReadAllText(storage.VaultPath);
        Assert.True(vault.TryUpgradeKdf(password, out var upgradeError), upgradeError);
        Assert.Equal(vaultCiphertext, File.ReadAllText(storage.VaultPath));
        Assert.False(vault.NeedsKdfUpgrade);
    }
    private static VaultStorageService CreateLegacyVault(string directory, string password, string secret, EncryptionService encryption)
    {
        var storage = new VaultStorageService(directory);
        var master = new MasterPasswordService(encryption);
        var config = master.CreateConfig(password, secret);
        var key = master.DeriveKey(password, config);
        try
        {
            var data = new VaultData { Items = [new VaultItem { Title = "Legacy", Password = "legacy password" }] };
            storage.SaveState(config, encryption.EncryptObject(data, key));
        }
        finally { CryptographicOperations.ZeroMemory(key); }
        return storage;
    }

    private static string ComputeTotp(string secret) => new Totp(Base32Encoding.ToBytes(secret)).ComputeTotp();

    public void Dispose()
    {
        if (Directory.Exists(tempDirectory)) Directory.Delete(tempDirectory, recursive: true);
    }
}
