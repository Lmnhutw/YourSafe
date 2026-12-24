using PasswordTool.Core.Services;
using YourSafe.Testing;

namespace PasswordTool.Presentation.Tests;

public sealed partial class RecoveryAndActionFlowTests
{
    [Fact]
    public async Task Platform_passkey_requires_password_and_explicit_otp_substitution()
    {
        using var context = new Context();
        using var provider = new TestAuthenticator { SupportsPrf = false };
        var flow = context.Flow;
        flow.InitializePasskeys(provider, true);
        Assert.False(flow.OfflineAvailable);
        await flow.AddPasskeyAsync("Laptop", false, false, Context.Password, context.Code, default);
        var key = Assert.Single(await flow.ListPasskeysAsync());
        Assert.False(key.External || key.Offline || key.ReplacesOtp);
        await flow.LogoutAsync();
        Task<bool> Login(string password, string code) =>
            context.Shell.SignInWithPasskeyAsync(key.Id, password, code, false, default);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Login(Context.Password, ""));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Login("wrong", context.Code));
        Assert.False(flow.IsSignedIn);
        Assert.True(await Login(Context.Password, context.Totp.GetCurrentCode(context.Secret, DateTimeOffset.UtcNow.AddSeconds(30)).Code));
        Assert.True(context.Vault.IsVaultUnlocked);
    }

    [Fact]
    public async Task PasskeyQualification_Testing_a_key_preserves_policy_and_rejects_canceled_results()
    {
        using var context = new Context();
        using var provider = new TestAuthenticator { SupportsPrf = false };
        var flow = context.Flow;
        flow.InitializePasskeys(provider, false);
        await flow.AddPasskeyAsync("Laptop", false, false, Context.Password, context.Code, default);
        var key = Assert.Single(await flow.ListPasskeysAsync());
        var version = context.Vault.MutationVersion;
        var deadline = context.Vault.LoginExpiresAt;
        var integration = flow.BrowserIntegrationEnabled;
        await flow.TestPasskeyAsync(key.Id, default);
        using var cancel = new CancellationTokenSource();
        provider.DuringPrompt = cancel.Cancel;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => flow.TestPasskeyAsync(key.Id, cancel.Token));
        Assert.Equal(key, Assert.Single(await flow.ListPasskeysAsync()));
        Assert.Equal(version, context.Vault.MutationVersion);
        Assert.Equal(deadline, context.Vault.LoginExpiresAt);
        Assert.Equal(integration, flow.BrowserIntegrationEnabled);
        Assert.True(context.Vault.IsVaultUnlocked);
    }

    [Fact]
    public async Task PasskeyQualification_Expired_sign_in_cannot_open_the_vault_or_enable_autofill()
    {
        using var context = new Context();
        using var provider = new TestAuthenticator();
        var flow = context.Flow;
        flow.InitializePasskeys(provider, true);
        await flow.AddPasskeyAsync("External", true, true, Context.Password, context.Code, default);
        var key = Assert.Single(await flow.ListPasskeysAsync());
        await flow.LogoutAsync();
        provider.DuringPrompt = () => context.Now = context.Now.AddMinutes(1);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            context.Shell.SignInWithPasskeyAsync(key.Id, Context.Password, "", false, default));
        Assert.False(context.Vault.IsVaultUnlocked);
        Assert.False(flow.IsSignedIn);
        Assert.False(flow.BrowserIntegrationEnabled);
    }

    [Fact]
    public async Task Lock_invalidates_a_late_key_response_without_blocking_the_runner()
    {
        using var context = new Context();
        using var provider = new TestAuthenticator();
        var flow = context.Flow;
        flow.InitializePasskeys(provider, false);
        await flow.AddPasskeyAsync("External", true, true, Context.Password, context.Code, default);
        var key = Assert.Single(await flow.ListPasskeysAsync());
        await flow.LogoutAsync();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var proceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.DuringPrompt = () => { started.SetResult(); proceed.Task.Wait(TimeSpan.FromSeconds(10)); };
        var login = context.Shell.SignInWithPasskeyAsync(key.Id, Context.Password, "", false, default);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Assert.ThrowsAsync<InvalidOperationException>(() => flow.TestPasskeyAsync(key.Id, default));
            await flow.LockAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { proceed.TrySetResult(); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => login);
        Assert.False(context.Vault.IsVaultUnlocked);
        Assert.False(flow.IsSignedIn);
        Assert.False(flow.BrowserIntegrationEnabled);
    }
}
