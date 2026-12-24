using System.Security.Cryptography;
using PasswordTool.Core.Services;

namespace PasswordTool_WinUI;

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed class PlatformDeviceKey : IDeviceKeyProvider
{
    private readonly string name;
    private PlatformDeviceKey(string name) => this.name = name;
    private static readonly CngProvider Provider = new("Microsoft Platform Crypto Provider");

    internal static PlatformDeviceKey? TryCreate()
    {
#if DEBUG || YOURSAFE_TPM_VERIFIED
        try
        {
            using var key = CngKey.Create(CngAlgorithm.Rsa, null, Parameters());
            Check(key);
            VerifyRoundTrip(key);
            return new PlatformDeviceKey("YourSafe.Device.v5");
        }
        catch (Exception ex) when (ex is CryptographicException or NotSupportedException) { }
#endif
        return null;
    }

    private static CngKeyCreationParameters Parameters() => new()
    {
        Provider = Provider, ExportPolicy = CngExportPolicies.None, KeyUsage = CngKeyUsages.Decryption,
        Parameters = { new CngProperty("Length", BitConverter.GetBytes(2048), CngPropertyOptions.None) }
    };

    private static void Check(CngKey key)
    {
        PasswordTool.Presentation.WindowsHelloProvider.VerifyPlatformKey(key);
        if (key.KeySize < 2048 || key.AlgorithmGroup != CngAlgorithmGroup.Rsa ||
            !key.KeyUsage.HasFlag(CngKeyUsages.Decryption))
            throw new CryptographicException("Invalid TPM key.");
    }

    private static void VerifyRoundTrip(CngKey key)
    {
        using var rsa = new RSACng(key);
        var challenge = RandomNumberGenerator.GetBytes(32);
        var padding = RSAEncryptionPadding.OaepSHA256;
        if (!CryptographicOperations.FixedTimeEquals(challenge, rsa.Decrypt(rsa.Encrypt(challenge, padding), padding)))
            throw new CryptographicException("TPM verification failed.");
    }

#if DEBUG
    internal static PlatformDeviceKey? PasskeyTestDevice()
    {
        var id = Environment.GetEnvironmentVariable("YOURSAFE_TEST_PASSKEY_TPM");
        if (!Guid.TryParseExact(id, "N", out var testId)) return null;
        return new PlatformDeviceKey($"YourSafe.Passkeys.Test.{testId:N}");
    }

    internal static void VerifyIsolatedDevice()
    {
        var probe = new PlatformDeviceKey($"YourSafe.Test.{Guid.NewGuid():N}");
        using var key = CngKey.Create(CngAlgorithm.Rsa, probe.name, Parameters());
        try
        {
            var challenge = RandomNumberGenerator.GetBytes(32);
            var slot = probe.Seal(challenge);
            if (!CryptographicOperations.FixedTimeEquals(challenge, probe.Unseal(slot)))
                throw new CryptographicException("Persistent key verification failed.");
        }
        finally { key.Delete(); }
    }
#endif

    public string Seal(byte[] share)
    {
        using var key = CngKey.Exists(name, Provider) ? CngKey.Open(name, Provider) :
            CngKey.Create(CngAlgorithm.Rsa, name, Parameters());
        Check(key);
        using var rsa = new RSACng(key);
        return Convert.ToBase64String(rsa.Encrypt(share, RSAEncryptionPadding.OaepSHA256));
    }

    public byte[] Unseal(string slot)
    {
        using var key = CngKey.Open(name, Provider);
        Check(key);
        using var rsa = new RSACng(key);
        return rsa.Decrypt(Convert.FromBase64String(slot), RSAEncryptionPadding.OaepSHA256);
    }
}
