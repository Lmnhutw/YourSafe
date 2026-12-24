using PasswordTool.Core.Models;
using System.Security.Cryptography;

namespace PasswordTool.Core.Services;

public sealed partial class VaultService
{
    // Separate from both password and recovery slots. The local index is invalidated
    // whenever the credential identity (including the TPM binding) changes.
    private static string OfflineContext(AppConfig config, KeyEntry entry) =>
        $"YourSafe/offline/v1/{Identity(config)}/{entry.Id:N}";

    private byte[] OfflineWrappingKey(AppConfig config, KeyEntry entry, PasskeyAssertion response)
    {
        if (response.Prf is not { Length: 32 } output || entry.Salt is not { Length: 32 } salt ||
            config.Version is not (4 or 5) || config.RecoveryKeySlot == null)
            throw new CryptographicException();
        var key = HKDF.DeriveKey(HashAlgorithmName.SHA256, output, 32, salt, "YourSafe/passkey/wrap/1"u8.ToArray());
        try
        {
            masterPasswordService.BindDevice(config, key);
            return key;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(key);
            throw;
        }
    }

    private byte[] OpenOfflineKey(AppConfig config, KeyEntry entry, PasskeyAssertion response)
    {
        if (entry.Wrapped == null) throw new UnauthorizedAccessException();
        var kek = OfflineWrappingKey(config, entry, response);
        try { return encryptionService.DecryptKey(entry.Wrapped, kek, OfflineContext(config, entry)); }
        finally { CryptographicOperations.ZeroMemory(kek); }
    }

    private void VerifyOfflineKey(AppConfig config, KeyEntry entry, PasskeyAssertion response)
    {
        var check = OpenOfflineKey(config, entry, response);
        try
        {
            if (!CryptographicOperations.FixedTimeEquals(check, encryptionKey!)) throw new CryptographicException();
        }
        finally { CryptographicOperations.ZeroMemory(check); }
    }

    internal void EnableOffline(IPasskeyProvider provider, KeyAttempt attempt, Guid id, byte[] salt,
        PasskeyCeremony first, PasskeyAssertion a, PasskeyCeremony second, PasskeyAssertion b, CancellationToken token)
    {
        EnsureOpen();
        if (!provider.SupportsPrf) throw new PlatformNotSupportedException();
        var config = CheckAttempt(provider, attempt);
        var keys = attempt.Before;
        var entry = keys.Entries.Single(x => x.Id == id) with { Salt = salt };
        first.Verify(a, entry.Credential, entry.PublicKey);
        second.Verify(b, entry.Credential, entry.PublicKey);
        var kek = OfflineWrappingKey(config, entry, a);
        try { entry = entry with { Wrapped = encryptionService.EncryptKey(encryptionKey!, kek, OfflineContext(config, entry)) }; }
        finally { CryptographicOperations.ZeroMemory(kek); }
        VerifyOfflineKey(config, entry, b);

        var updated = keys.Entries.Select(k => k.Id == id ? entry : k).ToArray();
        CommitKeys(provider, attempt, keys with { Entries = updated }, token);
    }
}
