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

public sealed record HelloDescriptor(Guid Id, byte[] PlatformShare, byte[] PassportShare);

public interface IDeviceHelloProvider : IWindowsHelloProvider
{
    bool SupportsPersistence { get; }
    string Protect(string value);
    string Unprotect(string value);
    HelloDescriptor CreateDevice(CancellationToken token);
    byte[] UnsealDevice(HelloDescriptor descriptor, CancellationToken token);
    void RemoveDevice(Guid id);
}

public sealed partial class VaultService
{
    private const string HelloContext = "YourSafe/session/hello/v1";
    private sealed record HelloBinding(IWindowsHelloSession Device, string WrappedKey, AppConfig Config);
    private volatile HelloBinding? hello;

    internal bool HelloEnabled => hello is not null && IsSignInSessionActive || savedHello is { } item && ValidTime(item);

    private sealed record SavedHello(HelloDescriptor Device, string Identity, long Issued, int Days, string Wrapped)
    {
        public string Context() => FormattableString.Invariant($"YourSafe/device/hello/v1/{Device.Id:N}/{Identity}/{Issued}/{Days}");
    }

    private IDeviceHelloProvider? provider;
    private volatile SavedHello? savedHello;
    internal int? HelloDays => savedHello?.Days;

    private bool ValidTime(SavedHello item)
    {
        var elapsed = utcNow().ToUnixTimeSeconds() - item.Issued;
        return elapsed >= 0 && (item.Days == 0 || elapsed < item.Days * 86400L);
    }

    private SavedHello? ReadHello()
    {
        if (provider is null || !File.Exists(storageService.HelloPath)) return null;
        var data = VaultStorageService.ReadBoundedTextFile(storageService.HelloPath, 16384);
        return System.Text.Json.JsonSerializer.Deserialize<SavedHello>(provider.Unprotect(data));
    }

    internal void AttachHello(IDeviceHelloProvider device)
    {
        provider = device;
        try
        {
            var item = ReadHello();
            if (item is not { Device: { PlatformShare.Length: 256, PassportShare.Length: 256 }, Days: 0 or 1 or 7 or 30 }
                || item.Device.Id == Guid.Empty || item.Issued <= 0) return;
            savedHello = item;
            if (item.Identity != Identity(storageService.LoadConfig())) DisableHello();
        }
        catch (Exception) { savedHello = null; } // Bad local settings must not block password sign-in.
    }

    internal bool SaveDeviceHello(HelloAuthorization auth, HelloDescriptor device, byte[] key, int days)
    {
        EnsureOpen();
        if (provider is null || days is not (0 or 1 or 7 or 30) || key.Length != 32 ||
            deadlineNow() >= auth.Deadline || !SameCredentials(auth.Config, storageService.LoadConfig())) return false;
        masterPasswordService.BindDevice(auth.Config, key);
        var item = new SavedHello(device, Identity(auth.Config), utcNow().ToUnixTimeSeconds(), days, "");
        item = item with { Wrapped = encryptionService.EncryptKey(encryptionKey!, key, item.Context()) };
        EnsureOpen();
        storageService.SaveHello(provider.Protect(System.Text.Json.JsonSerializer.Serialize(item)));
        var previous = savedHello;
        savedHello = item;
        if (previous != null) provider.RemoveDevice(previous.Device.Id);
        return true;
    }

    internal HelloDescriptor? LockedDevice()
    {
        CheckExpiration();
        return !isVaultOpen && pendingLogin is null && savedHello is { } item && ValidTime(item) ? item.Device : null;
    }

    internal bool OpenDeviceHello(HelloDescriptor device, byte[] wrappingKey, string otp, bool fresh)
    {
        if (!ReferenceEquals(device, LockedDevice()) || fresh == IsSignInSessionActive ||
            savedHello is not { } item || ReadHello()?.Wrapped != item.Wrapped) return false;
        var config = storageService.LoadConfig();
        if (Identity(config) != item.Identity || (!fresh && !MatchesSession(config))) return false;
        masterPasswordService.BindDevice(config, wrappingKey);
        var key = encryptionService.DecryptKey(item.Wrapped, wrappingKey, item.Context());
        try
        {
            var secret = encryptionService.DecryptString(config.EncryptedTotpSecret, key, MasterPasswordService.TotpSecretContext);
            if (string.IsNullOrWhiteSpace(secret) || !ValidTime(item) || fresh && !ConsumeCode(secret, otp)) return false;
            OpenAuthenticatedVault(config, key, secret, UnlockMethod.WindowsHello, fresh);
            key = null;
            return true;
        }
        catch { LockVault(); throw; }
        finally { if (key != null) CryptographicOperations.ZeroMemory(key); }
    }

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
        if (savedHello != null) DisableHello();
        hello = new HelloBinding(device, wrapped, authorized.Config);
        return true;
    }

    internal void DisableHello()
    {
        ClearSessionHello();
        var item = savedHello;
        savedHello = null;
        if (item == null) return;
        provider!.RemoveDevice(item.Device.Id);
        storageService.SaveHello("");
    }

    private void ClearSessionHello()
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
