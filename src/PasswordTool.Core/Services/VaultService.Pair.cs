using System.Security.Cryptography;
using PasswordTool.Core.Models;

namespace PasswordTool.Core.Services;

public sealed partial class VaultService
{
    public VaultBackupInspection InspectPair(string path, string recoveryKey)
    {
        var items = ReadPair(path, recoveryKey, null, null, out var sourceId).Items;
        return new("YourSafe vault", 1, null, items.Count, items.Count(i => i.Password.Length > 0),
            items.Count(i => i.RecoveryCodes.Count > 0), items.Count(i => !i.IsDeleted), items.Count(i => i.IsDeleted))
            { SourceId = sourceId };
    }

    private static string Fingerprint(string text) =>
        Convert.ToHexString(SHA256.HashData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(text.AsSpan())));

    private static void CheckPreview(string? expected, string actual)
    {
        if (expected != actual)
            throw new BackupOperationException("Recovery source changed. Verify it again before restoring.");
    }

    private VaultData ReadPair(string path, string recoveryKey, string? replacement, string? expected, out string sourceId)
    {
        ThrowIfDisposed();
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        if (!string.Equals(Path.GetFileName(path), ".config", StringComparison.OrdinalIgnoreCase) ||
            File.Exists(Path.Combine(directory, ".state-transaction")) ||
            string.Equals(directory, Path.GetFullPath(storageService.AppDirectory), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Select a separate, complete vault.");
        var configText = VaultStorageService.ReadBoundedTextFile(path, VaultStorageService.MaxMetadataFileBytes);
        var payload = VaultStorageService.ReadBoundedTextFile(Path.Combine(directory, ".storage"), VaultStorageService.MaxVaultFileBytes);
        sourceId = Fingerprint(configText) + Fingerprint(payload);
        if (replacement is not null) CheckPreview(expected, sourceId);
        var config = VaultStorageService.DeserializeConfig(configText);
        if (config.Version is not (4 or 5) || (config.Version == 5) != (config.DeviceSlot is not null) || config.RecoveryKeySlot is null) throw new InvalidDataException();
        var key = recoveryKeys.Unwrap(recoveryKey, config.RecoveryKeySlot);
        try
        {
            if (replacement is not null) RejectReusedRecoveryKey(replacement, config.RecoveryKeySlot);
            var data = encryptionService.DecryptObject<VaultData>(payload, key, MasterPasswordService.VaultContext);
            VaultBackupService.ValidateItems(data.Items, enforceItemLimit: false);
            return data;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
}
