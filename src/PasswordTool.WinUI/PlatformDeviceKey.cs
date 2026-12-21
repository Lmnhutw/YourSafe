using System.Security.Cryptography;
using PasswordTool.Core.Services;

namespace PasswordTool_WinUI;

internal sealed class PlatformDeviceKey : IDeviceKeyProvider
{
    private const string Name = "YourSafe.Device.v5";
    private static readonly CngProvider Provider = new("Microsoft Platform Crypto Provider");

    internal static PlatformDeviceKey? TryCreate()
    {
#if DEBUG || YOURSAFE_TPM_VERIFIED
        try
        {
            using var key = CngKey.Create(CngAlgorithm.Rsa, null, Parameters());
            Check(key);
            return new PlatformDeviceKey();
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
        if (key.Provider != Provider || key.ExportPolicy != CngExportPolicies.None || key.KeySize < 2048)
            throw new CryptographicException("Invalid TPM key.");
    }

    public string Seal(byte[] share)
    {
        using var key = CngKey.Exists(Name, Provider) ? CngKey.Open(Name, Provider) :
            CngKey.Create(CngAlgorithm.Rsa, Name, Parameters());
        Check(key);
        using var rsa = new RSACng(key);
        return Convert.ToBase64String(rsa.Encrypt(share, RSAEncryptionPadding.OaepSHA256));
    }

    public byte[] Unseal(string slot)
    {
        using var key = CngKey.Open(Name, Provider);
        Check(key);
        using var rsa = new RSACng(key);
        return rsa.Decrypt(Convert.FromBase64String(slot), RSAEncryptionPadding.OaepSHA256);
    }
}
