using System.Security.Cryptography;
using PasswordTool.Core.Models;

namespace PasswordTool.Core.Services;

// The platform owns only the hardware keys. Every call must require a fresh Hello gesture.
// The caller owns and clears the returned 32-byte wrapping key.
public interface IWindowsHelloSession : IDisposable
{
    byte[] Unseal(CancellationToken cancellationToken);
}

public interface IWindowsHelloProvider
{
    IWindowsHelloSession CreateSession(CancellationToken cancellationToken);
}

public sealed partial class VaultService
{
    private const string HelloContext = "YourSafe/session/hello/v1";
    private sealed record HelloBinding(IWindowsHelloSession Device, string WrappedKey, AppConfig Config);
    private volatile HelloBinding? hello;

    internal bool HelloEnabled => hello is not null && IsSignInSessionActive;

    internal sealed record HelloAuthorization(AppConfig Config, DateTimeOffset Deadline);

    internal HelloAuthorization? AuthorizeHello(string password, string otp)
    {
        EnsureOpen();
        var config = storageService.LoadConfig();
        if (hello is not null || config.Version is not (4 or 5) || config.RecoveryKeySlot is null ||
            !TryVerifyCurrentMasterPassword(password, config, out var verification)) return null;
        try
        {
            if (!VerifyCurrentAuthenticatorCode(otp)) return null;
            EnsureOpen();
            return new HelloAuthorization(config, deadlineNow().AddMinutes(1));
        }
        finally { CryptographicOperations.ZeroMemory(verification); }
    }

    private static bool SameCredentials(AppConfig previous, AppConfig current) =>
        current.Version is 4 or 5 && Identity(previous) == Identity(current) && previous.CredentialRevision == current.CredentialRevision &&
        previous.MasterKeySlot is { } a && current.MasterKeySlot is { } b &&
        a.Version == b.Version && a.WrapAlgorithm == b.WrapAlgorithm && a.SaltBase64 == b.SaltBase64 &&
        a.KdfAlgorithm == b.KdfAlgorithm && a.KdfIterations == b.KdfIterations &&
        a.KdfMemorySizeKb == b.KdfMemorySizeKb && a.KdfParallelism == b.KdfParallelism &&
        a.KeySizeBytes == b.KeySizeBytes && a.WrappedVaultKey == b.WrappedVaultKey &&
        previous.RecoveryKeySlot is { } r && current.RecoveryKeySlot is { } s &&
        r.Version == s.Version && r.WrapAlgorithm == s.WrapAlgorithm && r.WrappedVaultKey == s.WrappedVaultKey &&
        previous.EncryptedTotpSecret == current.EncryptedTotpSecret;

    internal bool EnableHello(HelloAuthorization authorized, IWindowsHelloSession device, byte[] wrappingKey)
    {
        EnsureOpen();
        if (hello is not null || wrappingKey.Length != 32 || deadlineNow() >= authorized.Deadline ||
            !SameCredentials(authorized.Config, storageService.LoadConfig())) return false;
        var wrapped = encryptionService.EncryptKey(encryptionKey!, wrappingKey, HelloContext);
        EnsureOpen();
        hello = new HelloBinding(device, wrapped, authorized.Config);
        return true;
    }

    internal void DisableHello()
    {
        var old = hello;
        hello = null;
        old?.Device.Dispose();
    }

    internal IWindowsHelloSession? GetLockedHelloDevice()
    {
        CheckExpiration();
        return IsSignInSessionActive && !isVaultOpen && pendingLogin is null ? hello?.Device : null;
    }

    internal bool ReopenWithHello(IWindowsHelloSession device, byte[] wrappingKey)
    {
        if (!ReferenceEquals(GetLockedHelloDevice(), device) || hello is not { } binding) return false;
        var config = storageService.LoadConfig();
        if (!MatchesSession(config) || !SameCredentials(binding.Config, config))
        {
            DisableHello();
            return false;
        }

        byte[]? key = null;
        try
        {
            key = encryptionService.DecryptKey(binding.WrappedKey, wrappingKey, HelloContext);
            var secret = encryptionService.DecryptString(config.EncryptedTotpSecret, key, MasterPasswordService.TotpSecretContext);
            if (string.IsNullOrWhiteSpace(secret) || !IsSignInSessionActive) return false;
            OpenAuthenticatedVault(config, key, secret, UnlockMethod.WindowsHello, newLogin: false);
            key = null; // Vault owns the key until the next lock.
            return true;
        }
        finally
        {
            if (key is not null)
            {
                CryptographicOperations.ZeroMemory(key);
                LockVault();
            }
        }
    }
}
