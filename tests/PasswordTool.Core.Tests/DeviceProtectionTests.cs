using System.Security.Cryptography;
using PasswordTool.Core.Models;
using PasswordTool.Core.Services;

namespace PasswordTool.Core.Tests;

public sealed class DeviceProtectionTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
    private const string Password = "Phase six test password!";
    private readonly TotpService totp = new();

    private sealed class Device : IDeviceKeyProvider
    {
        private readonly Dictionary<string, byte[]> shares = new();
        public string Seal(byte[] share)
        {
            var slot = Guid.NewGuid().ToString();
            shares.Add(slot, share.ToArray());
            return slot;
        }
        public byte[] Unseal(string slot) => shares.TryGetValue(slot, out var share) ? share.ToArray() : throw new CryptographicException();
    }

    [Fact]
    public void ProtectedPairRequiresDeviceOrSeparateRecoveryAndNeverChangesSource()
    {
        var source = new VaultStorageService(Path.Combine(root, "source"));
        var device = new Device();
        var key = RecoveryKeyService.Generate();
        var secret = totp.GenerateSecret();
        using var vault = new VaultService(source, new EncryptionService(), totp, device: device);
        vault.InitializeNewVault(Password, secret, totp.GetCurrentCode(secret).Code, key, true);
        vault.AddItem(new VaultItem { Title = "Account", Password = "sample" });
        Assert.True(vault.DeviceProtected);
        var config = File.ReadAllBytes(source.ConfigPath);
        var payload = File.ReadAllBytes(source.VaultPath);
        using var other = new VaultService(source, new EncryptionService(), totp, device: new Device());
        Assert.False(other.ValidateMasterPassword(Password));
        Assert.True(vault.ValidateMasterPassword(Password));
        var target = new VaultStorageService(Path.Combine(root, "target"));
        using var restored = new VaultService(target, new EncryptionService(), totp);
        Assert.ThrowsAny<Exception>(() => restored.InspectPair(source.ConfigPath, RecoveryKeyService.Generate()));
        var preview = restored.InspectPair(source.ConfigPath, key);
        Assert.Equal(1, preview.TotalItemCount);
        var next = totp.GenerateSecret();
        var request = new VaultRecoveryRequest
        {
            BackupJson = "", BackupPassphrase = key, NewMasterPassword = Password + "2",
            PreviewSourceId = preview.SourceId,
            NewTotpSecretBase32 = next, TotpConfirmationCode = totp.GetCurrentCode(next).Code,
            RecoveryKey = RecoveryKeyService.Generate(), RecoveryKeySaved = true
        };
        Assert.Throws<InvalidOperationException>(() => restored.RecoverPair(request, source.ConfigPath, false));
        Assert.Throws<OperationCanceledException>(() => restored.RecoverPair(request, source.ConfigPath, true, () => false));
        Assert.False(target.HasConfig || target.HasVault);
        restored.RecoverPair(request, source.ConfigPath, true);
        Assert.False(restored.DeviceProtected);
        Assert.Equal("Account", Assert.Single(restored.GetItems()).Title);
        Assert.Throws<InvalidOperationException>(() => restored.RecoverPair(request, source.ConfigPath, true));
        Assert.Equal(config, File.ReadAllBytes(source.ConfigPath));
        Assert.Equal(payload, File.ReadAllBytes(source.VaultPath));
    }

    [Fact]
    public void LegacyUpgradeRotatesDataAndCsvRequiresExplicitSecrets()
    {
        var storage = new VaultStorageService(root);
        var secret = totp.GenerateSecret();
        var website = totp.GenerateSecret();
        using (var initial = new VaultService(storage, new EncryptionService(), totp))
            initial.InitializeNewVault(Password, secret, totp.GetCurrentCode(secret).Code, RecoveryKeyService.Generate(), true);
        using var vault = new VaultService(storage, new EncryptionService(), totp, device: new Device());
        Assert.False(vault.DeviceProtected);
        vault.UnlockWithMasterPassword(Password);
        Assert.True(vault.VerifyTotpForSession(totp.GetCurrentCode(secret).Code));
        vault.AddItem(new VaultItem { Title = "Example, site", Password = "secret!", TotpSecretBase32 = website,
            TotpDigits = 8, TotpPeriod = 60, TotpAlgorithm = TotpAlgorithm.Sha256 });
        var before = File.ReadAllBytes(storage.VaultPath);
        vault.EnableDeviceProtection(Password, totp.GetCurrentCode(secret, DateTimeOffset.UtcNow.AddSeconds(30)).Code, RecoveryKeyService.Generate(), true);
        Assert.True(vault.DeviceProtected);
        Assert.NotEqual(before, File.ReadAllBytes(storage.VaultPath));
        var snapshot = vault.GetSnapshots().First();
        Assert.False(vault.TryRestoreSnapshot(snapshot.Id, Password, out _));
        Assert.True(vault.DeviceProtected);
        var csv = Path.Combine(root, "login.csv");
        Assert.Throws<OperationCanceledException>(() => vault.ExportCsv(csv, Password, true, () => false));
        Assert.False(File.Exists(csv));
        vault.AddItem(new VaultItem { Title = "Second", Password = "canary" });
        var checks = 0;
        Assert.Throws<OperationCanceledException>(() => vault.ExportCsv(csv, Password, true, () => ++checks < 4));
        Assert.False(File.Exists(csv));
        Assert.Empty(Directory.GetFiles(root, "login.csv.*.tmp"));
        vault.ExportCsv(csv, Password);
        Assert.DoesNotContain(website, File.ReadAllText(csv));
        Assert.Throws<IOException>(() => vault.ExportCsv(csv, Password, true));
        var full = Path.Combine(root, "full.csv");
        vault.ExportCsv(full, Password, true);
        var text = File.ReadAllText(full);
        Assert.DoesNotContain(secret, text);
        var login = Assert.Single(new VaultCsvImportService(totp).Parse(text), i => i.Title == "Example, site");
        Assert.Equal(website, login.TotpSecretBase32);
        Assert.Equal(60, login.TotpPeriod);
        Assert.Equal(8, login.TotpDigits);
        Assert.Equal(TotpAlgorithm.Sha256, login.TotpAlgorithm);
    }

    [Fact]
    public void FileAppearingAfterVerificationIsNeverRemovedOrReplaced()
    {
        var target = Path.Combine(root, ".storage");
        var storage = new VaultStorageService(root, step =>
        {
            if (step == "verified") File.WriteAllText(target, "existing");
        });
        using var vault = new VaultService(storage, new EncryptionService(), totp);
        var secret = totp.GenerateSecret();
        Assert.Throws<IOException>(() => vault.InitializeNewVault(Password, secret, totp.GetCurrentCode(secret).Code, RecoveryKeyService.Generate(), true));
        Assert.Equal("existing", File.ReadAllText(target));
        Assert.False(storage.HasConfig);
    }

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
}
