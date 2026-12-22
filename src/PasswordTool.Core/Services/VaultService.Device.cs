using System.Security.Cryptography;
using PasswordTool.Core.Models;

namespace PasswordTool.Core.Services;

public interface IDeviceKeyProvider
{
    string Seal(byte[] share);
    byte[] Unseal(string slot);
}

public sealed partial class VaultService
{
    private readonly IDeviceKeyProvider? device;
    public bool DeviceAvailable => device is not null;
    public bool DeviceProtected => storageService.HasConfig && storageService.LoadConfig().Version == 5;

    public void EnableDeviceProtection(string password, string otp, string recoveryKey, bool saved, Func<bool>? canCommit = null)
    {
        EnsureOpen();
        ArgumentException.ThrowIfNullOrWhiteSpace(otp);
        SaveRecoveryKeyCore(password, recoveryKey, saved, otp, canCommit);
    }

    private void AttachDevice(AppConfig config, string password, byte[] key)
    {
        if (device is null) throw new CryptographicException("Device protection requires a compatible TPM.");
        var share = RandomNumberGenerator.GetBytes(32);
        try
        {
            config.DeviceSlot = device.Seal(share);
            config.Version = 5;
            masterPasswordService.RewrapVaultKey(password, config, key);
        }
        finally { CryptographicOperations.ZeroMemory(share); }
    }
}
