using System.Security.Cryptography;
using PasswordTool.Core.Models;

namespace PasswordTool.Core.Services;

public sealed partial class VaultService
{
    public VaultBackupInspection InspectPair(string path, string recoveryKey)
    {
        var items = ReadPair(path, recoveryKey, null).Items;
        return new("YourSafe vault", 1, null, items.Count, items.Count(i => i.Password.Length > 0),
            items.Count(i => i.RecoveryCodes.Count > 0), items.Count(i => !i.IsDeleted), items.Count(i => i.IsDeleted));
    }

    private VaultData ReadPair(string path, string recoveryKey, string? replacement)
    {
        ThrowIfDisposed();
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        if (!string.Equals(Path.GetFileName(path), ".config", StringComparison.OrdinalIgnoreCase) ||
            File.Exists(Path.Combine(directory, ".state-transaction")) ||
            string.Equals(directory, Path.GetFullPath(storageService.AppDirectory), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Select a separate, complete vault.");
        var config = VaultStorageService.DeserializeConfig(VaultStorageService.ReadBoundedTextFile(path, VaultStorageService.MaxMetadataFileBytes));
        if (config.Version is not (4 or 5) || (config.Version == 5) != (config.DeviceSlot is not null) || config.RecoveryKeySlot is null) throw new InvalidDataException();
        var key = recoveryKeys.Unwrap(recoveryKey, config.RecoveryKeySlot);
        try
        {
            if (replacement is not null) RejectReusedRecoveryKey(replacement, config.RecoveryKeySlot);
            var payload = VaultStorageService.ReadBoundedTextFile(Path.Combine(directory, ".storage"), VaultStorageService.MaxVaultFileBytes);
            var data = encryptionService.DecryptObject<VaultData>(payload, key, MasterPasswordService.VaultContext);
            VaultBackupService.ValidateItems(data.Items, enforceItemLimit: false);
            return data;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
}
