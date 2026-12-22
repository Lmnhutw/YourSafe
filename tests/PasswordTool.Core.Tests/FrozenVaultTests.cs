using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PasswordTool.Core.Services;

namespace PasswordTool.Core.Tests;

public sealed class FrozenVaultTests
{
    // Public synthetic data only. This fake device provides no hardware protection.
    private sealed class FixtureDevice : IDeviceKeyProvider
    {
        public string Seal(byte[] share) => throw new NotSupportedException();
        public byte[] Unseal(string slot) => Convert.FromBase64String(slot);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Frozen_pair_requires_otp_and_survives_reopen(int version)
    {
        const string password = "Phase seven synthetic fixture";
        const string secret = "JBSWY3DPEHPK3PXP";
        using var reader = new StreamReader(typeof(FrozenVaultTests).Assembly
            .GetManifestResourceStream("PasswordTool.Core.Tests.Phase7Pairs.json") ?? throw new FileNotFoundException());
        var json = reader.ReadToEnd().ReplaceLineEndings("\n");
        Assert.Equal("95D0C5C8B22B5F7440A3F1C6B63E2E90004B79DD0E10ABB4C39C56FE158A97E0",
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))));
        var pair = JsonSerializer.Deserialize<string[][]>(json)![version - 1];
        var root = Directory.CreateTempSubdirectory("YourSafe-Frozen-");
        try
        {
            var storage = new VaultStorageService(root.FullName);
            File.WriteAllText(storage.ConfigPath, pair[0]);
            File.WriteAllText(storage.VaultPath, pair[1]);
            Assert.Equal(version, storage.LoadConfig().Version);
            var totp = new TotpService();
            VaultService Open() => new(new VaultStorageService(root.FullName), new EncryptionService(), totp,
                device: version == 5 ? new FixtureDevice() : null);
            using (var rejected = Open())
            {
                Assert.True(rejected.UnlockWithMasterPassword(password).Success);
                Assert.False(rejected.VerifyTotpForSession("invalid"));
                Assert.False(rejected.IsVaultUnlocked);
            }
            Assert.Equal(pair[0], File.ReadAllText(storage.ConfigPath));
            Assert.Equal(pair[1], File.ReadAllText(storage.VaultPath));
            for (var attempt = 0; attempt < 2; attempt++)
            {
                using var vault = Open();
                Assert.True(vault.UnlockWithMasterPassword(password).Success);
                Assert.True(vault.VerifyTotpForSession(totp.GetCurrentCode(secret).Code));
                if (vault.NeedsRecoveryKey) vault.SaveRecoveryKey(password, RecoveryKeyService.Generate(), true);
                var item = Assert.Single(vault.GetItems());
                Assert.Equal($"Fixture {version}", item.Title);
                Assert.Equal("Synthetic entry", vault.GetPassword(item.Id, string.Empty));
                Assert.Equal(version == 5 ? 5 : 4, storage.LoadConfig().Version);
            }
        }
        finally { root.Delete(true); }
    }
}
