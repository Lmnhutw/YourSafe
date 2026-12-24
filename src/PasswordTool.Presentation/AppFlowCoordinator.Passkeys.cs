using System.Security.Cryptography;
using PasswordTool.Core.Services;

namespace PasswordTool.Presentation;

public sealed partial class AppFlowCoordinator
{
    private IPasskeyProvider? passkeys;
    private CancellationTokenSource? keyPrompt;
    public bool PasskeysAvailable => passkeys != null;
    public bool OfflineAvailable { get; private set; }

    public void InitializePasskeys(IPasskeyProvider provider, bool allowOffline)
    {
        if (passkeys != null) return;
        passkeys = provider;
        OfflineAvailable = allowOffline && provider.SupportsPrf;
    }

    public Task<PasskeyInfo[]> ListPasskeysAsync() =>
        operations.RunAsync(() => passkeys == null ? Array.Empty<PasskeyInfo>() : vaultService.ListPasskeys(passkeys));

    public Task TestPasskeyAsync(Guid id, CancellationToken cancellationToken) =>
        WithKeyPromptAsync(async (provider, token) =>
        {
            var version = LifecycleVersion;
            var trial = await operations.RunAsync(() =>
            {
                if (!IsCurrentNormalUnlock(version)) throw new OperationCanceledException();
                return vaultService.BeginKeyTrial(provider, id);
            }, token).ConfigureAwait(false);
            if (trial.Salt != null && !OfflineAvailable) throw new PlatformNotSupportedException();
            using var result = await Task.Run(() => provider.Get(trial.Proof.ClientData, trial.Credential,
                trial.External, trial.Salt, token), token).ConfigureAwait(false);
            await operations.RunAsync(() =>
            {
                if (!IsCurrentNormalUnlock(version)) throw new OperationCanceledException();
                vaultService.VerifyKeyTrial(provider, trial, result, token);
            }, token).ConfigureAwait(false);
        }, cancellationToken);

    private void CancelPasskeys()
    {
        try { _ = Volatile.Read(ref keyPrompt)?.CancelAsync(); }
        catch (ObjectDisposedException) { }
    }

    private async Task WithKeyPromptAsync(Func<IPasskeyProvider, CancellationToken, Task> operation, CancellationToken token)
    {
        var provider = passkeys ?? throw new PlatformNotSupportedException();
        using var prompt = CancellationTokenSource.CreateLinkedTokenSource(token);
        prompt.CancelAfter(TimeSpan.FromMinutes(2));
        if (Interlocked.CompareExchange(ref keyPrompt, prompt, null) != null) throw new InvalidOperationException();
        try { await operation(provider, prompt.Token).ConfigureAwait(false); }
        finally { Interlocked.CompareExchange(ref keyPrompt, null, prompt); }
    }

    public async Task<Guid> AddPasskeyAsync(string name, bool external, bool replaceOtp, string password, string otp,
        CancellationToken cancellationToken)
    {
        var id = Guid.Empty;
        await WithKeyPromptAsync(async (provider, token) =>
        {
            var version = LifecycleVersion;
            var attempt = await operations.RunAsync(() =>
            {
                if (!IsCurrentNormalUnlock(version)) throw new OperationCanceledException();
                return vaultService.AuthorizeKeyChange(provider, password, otp);
            }, token).ConfigureAwait(false);
            password = otp = string.Empty;
            var creation = new PasskeyCeremony(true);
            var registration = await Task.Run(() => provider.Create(creation.ClientData,
                RandomNumberGenerator.GetBytes(32), external, OfflineAvailable, token), token).ConfigureAwait(false);
            var entry = VaultService.NewKey(attempt, name, external, replaceOtp, creation, registration);
            var proof = new PasskeyCeremony(false);
            using var result = await Task.Run(() => provider.Get(proof.ClientData, entry.Credential.ToArray(),
                external, null, token), token).ConfigureAwait(false);
            await operations.RunAsync(() =>
            {
                if (!IsCurrentNormalUnlock(version)) throw new OperationCanceledException();
                vaultService.RegisterKey(provider, attempt, entry, proof, result, token);
                id = entry.Id;
            }, token).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        return id;
    }

    public Task ChangePasskeyAsync(Guid id, PasskeyChange change, string name, string password, string otp,
        CancellationToken cancellationToken) =>
        WithKeyPromptAsync(async (provider, token) =>
        {
            var version = LifecycleVersion;
            var attempt = await operations.RunAsync(() =>
            {
                if (!IsCurrentNormalUnlock(version)) throw new OperationCanceledException();
                return vaultService.AuthorizeKeyChange(provider, password, otp);
            }, token).ConfigureAwait(false);
            password = otp = string.Empty;
            if (change == PasskeyChange.EnableOffline)
            {
                if (!OfflineAvailable) throw new PlatformNotSupportedException();
                var entry = attempt.Before.Entries.Single(x => x.Id == id);
                var salt = RandomNumberGenerator.GetBytes(32);
                var first = new PasskeyCeremony(false);
                var second = new PasskeyCeremony(false);
                using var a = await Task.Run(() => provider.Get(first.ClientData, entry.Credential.ToArray(),
                    entry.External, salt.ToArray(), token), token).ConfigureAwait(false);
                using var b = await Task.Run(() => provider.Get(second.ClientData, entry.Credential.ToArray(),
                    entry.External, salt.ToArray(), token), token).ConfigureAwait(false);
                await operations.RunAsync(() =>
                {
                    if (!IsCurrentNormalUnlock(version)) throw new OperationCanceledException();
                    vaultService.EnableOffline(provider, attempt, id, salt, first, a, second, b, token);
                }, token).ConfigureAwait(false);
                return;
            }
            await operations.RunAsync(() =>
            {
                if (!IsCurrentNormalUnlock(version)) throw new OperationCanceledException();
                vaultService.ChangeKey(provider, attempt, id, change, name, token);
            }, token).ConfigureAwait(false);
        }, cancellationToken);

    internal Task SignInWithPasskeyAsync(Guid id, string password, string otp, bool offline, CancellationToken cancellationToken) =>
        WithKeyPromptAsync(async (provider, token) =>
        {
            if (IsLocking || FlowState != AppFlowState.Unlock || IsSignedIn || (offline && !OfflineAvailable))
                throw new InvalidOperationException();
            var version = Interlocked.Increment(ref lifecycleVersion);
            var attempt = await operations.RunAsync(() =>
            {
                EnsureCurrentFlow(version, AppFlowState.Unlock);
                return vaultService.BeginKeySignIn(provider);
            }, token).ConfigureAwait(false);
            var entry = attempt.Before.Entries.Single(k => k.Id == id);
            var proof = new PasskeyCeremony(false);
            using var response = await Task.Run(() => provider.Get(proof.ClientData, entry.Credential.ToArray(),
                entry.External, offline ? entry.Salt?.ToArray() : null, token), token).ConfigureAwait(false);
            await operations.RunAsync(() =>
            {
                EnsureCurrentFlow(version, AppFlowState.Unlock);
                vaultService.CompleteKeySignIn(provider, attempt, id, proof, response, password, otp, offline, token);
                if (token.IsCancellationRequested || version != LifecycleVersion || IsLocking)
                {
                    vaultService.ClearSession();
                    throw new OperationCanceledException();
                }
                FlowState = AppFlowState.Unlocked;
            }).ConfigureAwait(false);
        }, cancellationToken);
}
