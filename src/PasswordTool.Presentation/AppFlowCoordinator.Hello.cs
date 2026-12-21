using System.Security.Cryptography;
using PasswordTool.Core.Services;

namespace PasswordTool.Presentation;

public sealed partial class AppFlowCoordinator
{
    private readonly IWindowsHelloProvider? helloProvider;
    private CancellationTokenSource? pendingHello;
    public bool HelloEnabled => vaultService.HelloEnabled;
    public bool HelloAvailable => helloProvider is not null;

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

    public async Task<bool> EnableHelloAsync(string password, string otp, CancellationToken token = default)
    {
        var version = LifecycleVersion;
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (helloProvider is null || !IsCurrentNormalUnlock(version) || HelloEnabled ||
            Interlocked.CompareExchange(ref pendingHello, attempt, null) is not null) return false;
        token = attempt.Token;
        IWindowsHelloSession? candidate = null;
        byte[]? key = null;
        var installed = false;
        try
        {
            var authorization = await operations.RunAsync(() => IsCurrentNormalUnlock(version)
                ? vaultService.AuthorizeHello(password, otp) : null, token).ConfigureAwait(false);
            password = otp = string.Empty;
            if (authorization is null || !IsCurrentNormalUnlock(version)) return false;

            // Never hold the vault runner or pass it to a blocking Windows prompt.
            candidate = await Task.Run(() => helloProvider.CreateSession(token), token).ConfigureAwait(false);
            if (!IsCurrentNormalUnlock(version)) return false;
            key = await Task.Run(() => candidate.Unseal(token), token).ConfigureAwait(false);
            await operations.RunAsync(() =>
            {
                if (token.IsCancellationRequested || !IsCurrentNormalUnlock(version)) return;
                installed = vaultService.EnableHello(authorization, candidate, key);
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
        }
    }

    public async Task<bool> UnlockWithHelloAsync(CancellationToken token = default)
    {
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (IsLocking || FlowState is not (AppFlowState.TableLocked or AppFlowState.Unlock) ||
            !HelloEnabled || Interlocked.CompareExchange(ref pendingHello, attempt, null) is not null) return false;
        token = attempt.Token;
        var previousState = FlowState;
        var version = Interlocked.Increment(ref lifecycleVersion);
        bool Current() => version == LifecycleVersion && !IsLocking && !token.IsCancellationRequested
            && IsSignedIn && FlowState is AppFlowState.TableLocked or AppFlowState.Unlock;
        byte[]? key = null;
        try
        {
            var device = await operations.RunAsync(vaultService.GetLockedHelloDevice, token).ConfigureAwait(false);
            if (device is null || !Current()) return false;
            key = await Task.Run(() => device.Unseal(token), token).ConfigureAwait(false);
            var opened = await operations.RunAsync(() =>
            {
                vaultService.CheckExpiration();
                if (!Current() || !vaultService.ReopenWithHello(device, key)) return false;
                if (!Current() || !vaultService.IsVaultUnlocked)
                {
                    vaultService.LockVault();
                    return false;
                }
                FlowState = AppFlowState.Unlocked;
                return true;
            }).ConfigureAwait(false);
            if (!opened) return false;
            if (!token.IsCancellationRequested && IsCurrentNormalUnlock(version)) return true;
            await DiscardUnlockAsync(version, previousState, preserveSignIn: true).ConfigureAwait(false);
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
