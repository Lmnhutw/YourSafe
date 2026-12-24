using System.Security.Cryptography;
using PasswordTool.Core.Services;

namespace PasswordTool.Presentation;

public sealed partial class AppFlowCoordinator
{
    private readonly IWindowsHelloProvider? helloProvider;
    private CancellationTokenSource? pendingHello;
    public bool HelloEnabled => vaultService.HelloEnabled;
    public bool HelloAvailable => helloProvider is not null;

    public bool DeviceHelloAvailable => helloProvider is IDeviceHelloProvider { SupportsPersistence: true };
    public int? HelloDays => vaultService.HelloDays;

    private void CancelHello()
    {
        try { _ = Volatile.Read(ref pendingHello)?.CancelAsync(); }
        catch (ObjectDisposedException) { } // The attempt has already ended.
    }

    public Task DisableHelloAsync()
    {
        CancelHello();
        return operations.RunAsync(vaultService.DisableHello);
    }

    public async Task<bool> EnableHelloAsync(string password, string otp, CancellationToken token = default, int? days = null)
    {
        var version = LifecycleVersion;
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (helloProvider is null || !IsCurrentNormalUnlock(version) || HelloEnabled ||
            Interlocked.CompareExchange(ref pendingHello, attempt, null) is not null) return false;
        token = attempt.Token;
        IWindowsHelloSession? candidate = null;
        byte[]? key = null;
        var installed = false;
        HelloDescriptor? descriptor = null;
        var persistent = helloProvider as IDeviceHelloProvider;
        if (days != null && !DeviceHelloAvailable)
        {
            Interlocked.CompareExchange(ref pendingHello, null, attempt);
            return false;
        }
        try
        {
            var authorization = await operations.RunAsync(() => IsCurrentNormalUnlock(version)
                ? vaultService.AuthorizeHello(password, otp) : null, token).ConfigureAwait(false);
            password = otp = string.Empty;
            if (authorization is null || !IsCurrentNormalUnlock(version)) return false;

            // Never hold the vault runner or pass it to a blocking Windows prompt.
            if (days != null)
            {
                descriptor = await Task.Run(() => persistent!.CreateDevice(token), token).ConfigureAwait(false);
                if (!IsCurrentNormalUnlock(version)) return false;
                key = await Task.Run(() => persistent!.UnsealDevice(descriptor, token), token).ConfigureAwait(false);
            }
            else
            {
                candidate = await Task.Run(() => helloProvider.CreateSession(token), token).ConfigureAwait(false);
                if (!IsCurrentNormalUnlock(version)) return false;
                key = await Task.Run(() => candidate.Unseal(token), token).ConfigureAwait(false);
            }
            await operations.RunAsync(() =>
            {
                if (token.IsCancellationRequested || !IsCurrentNormalUnlock(version)) return;
                installed = descriptor != null
                    ? vaultService.SaveDeviceHello(authorization, descriptor, key, days!.Value)
                    : vaultService.EnableHello(authorization, candidate!, key);
            }).ConfigureAwait(false);
            if (!installed) return false;
            if (!token.IsCancellationRequested && IsCurrentNormalUnlock(version) && HelloEnabled) return true;
            // No other enrollment can start until this attempt releases pendingHello.
            await operations.RunAsync(vaultService.DisableHello).ConfigureAwait(false);
            return false;
        }
        finally
        {
            if (key is not null) CryptographicOperations.ZeroMemory(key);
            Interlocked.CompareExchange(ref pendingHello, null, attempt);
            if (!installed) candidate?.Dispose();
            if (!installed && descriptor != null) persistent!.RemoveDevice(descriptor.Id);
        }
    }

    public async Task<bool> UnlockWithHelloAsync(CancellationToken token = default, string otp = "")
    {
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (IsLocking || FlowState is not (AppFlowState.TableLocked or AppFlowState.Unlock) ||
            !HelloEnabled || Interlocked.CompareExchange(ref pendingHello, attempt, null) is not null) return false;
        token = attempt.Token;
        var fresh = !IsSignedIn;
        var previousState = FlowState;
        var version = Interlocked.Increment(ref lifecycleVersion);
        bool Current() => version == LifecycleVersion && !IsLocking && !token.IsCancellationRequested
            && fresh != IsSignedIn && FlowState is AppFlowState.TableLocked or AppFlowState.Unlock;
        byte[]? key = null;
        try
        {
            var device = await operations.RunAsync(vaultService.GetLockedHelloDevice, token).ConfigureAwait(false);
            var saved = await operations.RunAsync(vaultService.LockedDevice, token).ConfigureAwait(false);
            if ((device is null && saved is null) || !Current()) return false;
            key = await Task.Run(() => saved is null ? device!.Unseal(token)
                : ((IDeviceHelloProvider)helloProvider!).UnsealDevice(saved, token), token).ConfigureAwait(false);
            var opened = await operations.RunAsync(() =>
            {
                vaultService.CheckExpiration();
                if (!Current() || !(saved != null ? vaultService.OpenDeviceHello(saved, key, otp, fresh) : vaultService.ReopenWithHello(device!, key))) return false;
                if (version != LifecycleVersion || IsLocking || token.IsCancellationRequested || !vaultService.IsVaultUnlocked)
                {
                    if (fresh) vaultService.ClearSession(); else vaultService.LockVault();
                    return false;
                }
                FlowState = AppFlowState.Unlocked;
                return true;
            }).ConfigureAwait(false);
            if (!opened) return false;
            if (!token.IsCancellationRequested && IsCurrentNormalUnlock(version)) return true;
            await DiscardUnlockAsync(version, previousState, preserveSignIn: !fresh).ConfigureAwait(false);
            return false;
        }
        catch (CryptographicException)
        {
            await operations.RunAsync(() =>
            {
                if (version == LifecycleVersion) vaultService.DisableHello();
            }).ConfigureAwait(false);
            return false;
        }
        finally
        {
            if (key is not null) CryptographicOperations.ZeroMemory(key);
            Interlocked.CompareExchange(ref pendingHello, null, attempt);
        }
    }
}
