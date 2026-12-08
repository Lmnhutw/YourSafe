using PasswordTool.Core.Models;
using PasswordTool.Core.Services;
using PasswordTool.Presentation.Autofill;

namespace PasswordTool.Presentation.Tests;

public sealed class AutofillApprovalTests
{
    [Fact]
    public async Task Browser_integration_description_notifies_when_toggled_or_synchronized()
    {
        using var fixture = new Fixture();
        var settings = new SettingsViewModel(fixture.Flow, new UserErrorMapper());
        const string off = "Browser integration is off. Your browser cannot access saved accounts. Turn it on to enable autofill and authenticator codes.";
        const string on = "Browser integration is on. Matching account names and usernames are shared with your extension. Passwords and authenticator codes require your approval each time.";
        var changes = new List<string?>();
        settings.PropertyChanged += (_, args) => changes.Add(args.PropertyName);
        Assert.Equal(off, settings.BrowserIntegrationDescription);

        settings.BrowserIntegrationEnabled = true;
        Assert.Equal(on, settings.BrowserIntegrationDescription);
        Assert.Contains(nameof(settings.BrowserIntegrationDescription), changes);
        Assert.True(fixture.Flow.BrowserIntegrationEnabled);

        changes.Clear();
        settings.BrowserIntegrationEnabled = false;
        Assert.Equal(off, settings.BrowserIntegrationDescription);
        Assert.Contains(nameof(settings.BrowserIntegrationDescription), changes);
        Assert.False(fixture.Flow.BrowserIntegrationEnabled);

        changes.Clear();
        fixture.Flow.SetBrowserIntegrationEnabled(true);
        await settings.LoadAsync();
        Assert.Equal(on, settings.BrowserIntegrationDescription);
        Assert.Contains(nameof(settings.BrowserIntegrationDescription), changes);

        changes.Clear();
        await fixture.Flow.LogoutAsync();
        settings.Clear();
        Assert.Equal("Unlock the vault before enabling browser integration.", settings.BrowserIntegrationDescription);
        Assert.False(settings.CanChangeBrowserIntegration);
        Assert.Contains(nameof(settings.BrowserIntegrationDescription), changes);
    }

    [Fact]
    public async Task Disabled_integration_and_absent_handler_deny_all_secret_operations()
    {
        using var fixture = new Fixture();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Flow.FindAutofillCredentialsAsync(Fixture.Origin));
        foreach (var action in Enum.GetValues<AutofillAction>())
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Request(action));
        fixture.Flow.SetBrowserIntegrationEnabled(true);
        foreach (var action in Enum.GetValues<AutofillAction>())
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Request(action));
        Assert.Equal(0, fixture.Clipboard.Writes);
    }

    [Fact]
    public async Task Site_icon_requires_an_unlocked_integration_and_a_visible_url_for_the_exact_origin()
    {
        using var fixture = new Fixture();
        const string hidden = "https://hidden.example.test";
        await fixture.Flow.AddItemAsync(new VaultItem { Title = "Hidden account", Url = hidden + "/login", HideUrl = true, Password = "synthetic" });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Flow.HasVisibleAutofillUrlAsync(Fixture.Origin, default));
        fixture.Flow.SetBrowserIntegrationEnabled(true);

        Assert.True(await fixture.Flow.HasVisibleAutofillUrlAsync(Fixture.Origin, default));
        Assert.False(await fixture.Flow.HasVisibleAutofillUrlAsync(Fixture.Origin + ":8443", default));
        Assert.Single(await fixture.Flow.FindAutofillCredentialsAsync(hidden));
        Assert.False(await fixture.Flow.HasVisibleAutofillUrlAsync(hidden, default));

        await fixture.Flow.LockTableAsync();
        Assert.False(fixture.Flow.GetAutofillStatus().Unlocked);
        await Assert.ThrowsAsync<OperationCanceledException>(() => fixture.Flow.HasVisibleAutofillUrlAsync(Fixture.Origin, default));
    }

    [Theory]
    [InlineData(AutofillAction.Password)]
    [InlineData(AutofillAction.ViewTotp)]
    [InlineData(AutofillAction.CopyTotp)]
    public async Task Each_action_requires_its_own_vault_derived_desktop_approval(AutofillAction action)
    {
        using var fixture = new Fixture();
        fixture.Flow.SetBrowserIntegrationEnabled(true);
        var approvals = new List<AutofillApprovalRequest>();
        fixture.Flow.RequestAutofillApprovalAsync = (request, _) => { approvals.Add(request); return Task.FromResult(false); };
        await Assert.ThrowsAsync<AutofillApprovalDeclinedException>(() => fixture.Request(action));
        var denied = Assert.Single(approvals);
        Assert.Equal(fixture.Item.Id, denied.Credential.Id);
        Assert.Equal("Synthetic account", denied.Credential.Title);
        Assert.Equal(Fixture.Origin, denied.Origin);
        Assert.Equal(action, denied.Action);
        Assert.Equal(0, fixture.Clipboard.Writes);
        fixture.Flow.RequestAutofillApprovalAsync = (request, _) => { approvals.Add(request); return Task.FromResult(true); };
        await fixture.Request(action);
        Assert.Equal(2, approvals.Count);
        Assert.Equal(action == AutofillAction.CopyTotp ? 1 : 0, fixture.Clipboard.Writes);
        if (action == AutofillAction.CopyTotp) Assert.True(fixture.Clipboard.ClearAutomatically);
        // A subsequent request cannot reuse the previous decision.
        fixture.Flow.RequestAutofillApprovalAsync = (_, _) => Task.FromResult(false);
        await Assert.ThrowsAsync<AutofillApprovalDeclinedException>(() => fixture.Request(action));
    }

    [Theory]
    [InlineData("lock")]
    [InlineData("logout")]
    [InlineData("disable")]
    [InlineData("edit")]
    [InlineData("delete")]
    [InlineData("settings")]
    [InlineData("deadline")]
    [InlineData("disconnect")]
    public async Task Pending_approval_is_invalidated_without_holding_vault_runner(string transition)
    {
        var clock = new ApprovalClock();
        using var fixture = new Fixture(clock);
        fixture.Flow.SetBrowserIntegrationEnabled(true);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var consent = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Flow.RequestAutofillApprovalAsync = (_, _) => { entered.TrySetResult(); return consent.Task; };
        using var client = new CancellationTokenSource();
        var reading = fixture.Flow.GetAutofillCredentialSecretAsync(Fixture.Origin, fixture.Item.Id, client.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        // A second action or client cannot share the pending approval.
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Request(AutofillAction.ViewTotp));
        switch (transition)
        {
            case "lock":
                await fixture.Flow.LockAsync().WaitAsync(TimeSpan.FromSeconds(5));
                await fixture.Flow.UnlockAsync(Fixture.Password, fixture.Totp.GetCurrentCode(Fixture.Seed).Code);
                break;
            case "logout": await fixture.Flow.LogoutAsync().WaitAsync(TimeSpan.FromSeconds(5)); break;
            case "disable": fixture.Flow.SetBrowserIntegrationEnabled(false); break;
            case "edit":
                var edit = fixture.Vault.GetItemForEditing(fixture.Item.Id, "");
                edit.Password = "changed-synthetic-password";
                await fixture.Flow.UpdateItemAsync(edit).WaitAsync(TimeSpan.FromSeconds(5));
                break;
            case "delete": await fixture.Flow.DeleteItemAsync(fixture.Item.Id).WaitAsync(TimeSpan.FromSeconds(5)); break;
            case "settings": Assert.True((await fixture.Flow.UpdateSettingsAsync(Fixture.Password, 2)).Success); break;
            case "deadline": clock.Fire(); break;
            case "disconnect": client.Cancel(); break;
        }
        consent.TrySetResult(true);
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading);
        if (transition == "deadline") Assert.IsType<AutofillApprovalTimedOutException>(error);
        else Assert.IsNotType<AutofillApprovalTimedOutException>(error);
        Assert.Equal(0, fixture.Clipboard.Writes);
    }

    [Fact]
    public async Task Global_desktop_rate_limit_applies_to_discovery_and_new_clients()
    {
        using var fixture = new Fixture();
        fixture.Flow.SetBrowserIntegrationEnabled(true);
        for (var i = 0; i < 30; i++) Assert.Single(await fixture.Flow.FindAutofillCredentialsAsync(Fixture.Origin));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Flow.FindAutofillCredentialsAsync(Fixture.Origin));
        fixture.Flow.RequestAutofillApprovalAsync = (_, _) => throw new InvalidOperationException("Must not prompt past rate limit");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Request(AutofillAction.Password));
        fixture.Flow.SetBrowserIntegrationEnabled(false);
        fixture.Flow.SetBrowserIntegrationEnabled(true);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Request(AutofillAction.CopyTotp));
    }

    [Fact]
    public async Task Control_status_reports_normal_unlock_even_when_integration_is_off_and_never_unlocks()
    {
        using var fixture = new Fixture();
        Assert.Equal(new PasswordTool.Autofill.StatusResult(false, true), fixture.Flow.GetAutofillStatus());
        await fixture.Flow.LockTableAsync();
        Assert.Equal(new PasswordTool.Autofill.StatusResult(false, false), fixture.Flow.GetAutofillStatus());
        var disabled = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Flow.FindAutofillCredentialsAsync(Fixture.Origin));
        Assert.Equal("Browser integration is disabled.", disabled.Message);
        foreach (var action in Enum.GetValues<AutofillAction>())
            Assert.Equal("Browser integration is disabled.", (await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Request(action))).Message);
        Assert.True(fixture.Flow.TryAcceptAutofillControlRequest());
        Assert.False(fixture.Vault.IsVaultUnlocked);
        Assert.Equal(AppFlowState.TableLocked, fixture.Flow.FlowState);
        Assert.True((await fixture.Flow.UnlockAsync(Fixture.Password, "")).Success);
        fixture.Flow.SetBrowserIntegrationEnabled(true);
        await fixture.Flow.LockTableAsync();
        Assert.Equal(new PasswordTool.Autofill.StatusResult(true, false), fixture.Flow.GetAutofillStatus());
        await Assert.ThrowsAsync<OperationCanceledException>(() => fixture.Flow.FindAutofillCredentialsAsync(Fixture.Origin));
    }

    [Fact]
    public async Task Control_and_secret_quotas_are_independent_and_each_expire_after_one_minute()
    {
        var clock = new RequestClock();
        using var fixture = new Fixture(clock);
        for (var i = 0; i < 30; i++) Assert.True(fixture.Flow.TryAcceptAutofillControlRequest());
        Assert.False(fixture.Flow.TryAcceptAutofillControlRequest());
        fixture.Flow.SetBrowserIntegrationEnabled(true);
        for (var i = 0; i < 30; i++) Assert.Single(await fixture.Flow.FindAutofillCredentialsAsync(Fixture.Origin));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Flow.FindAutofillCredentialsAsync(Fixture.Origin));
        clock.Advance(TimeSpan.FromSeconds(59));
        Assert.False(fixture.Flow.TryAcceptAutofillControlRequest());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Flow.FindAutofillCredentialsAsync(Fixture.Origin));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(fixture.Flow.TryAcceptAutofillControlRequest());
        Assert.Single(await fixture.Flow.FindAutofillCredentialsAsync(Fixture.Origin));
        fixture.Flow.SetBrowserIntegrationEnabled(false);
        Assert.True(fixture.Flow.TryAcceptAutofillControlRequest());
    }

    [Fact]
    public async Task Control_polling_and_its_quota_do_not_cancel_or_repeat_pending_approval()
    {
        using var fixture = new Fixture();
        fixture.Flow.SetBrowserIntegrationEnabled(true);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var consent = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var approvalCount = 0;
        CancellationToken approvalToken = default;
        fixture.Flow.RequestAutofillApprovalAsync = (_, token) =>
        {
            approvalCount++;
            approvalToken = token;
            entered.TrySetResult();
            return consent.Task;
        };
        var pending = fixture.Flow.GetAutofillCredentialSecretAsync(Fixture.Origin, fixture.Item.Id);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        for (var i = 0; i < 30; i++)
        {
            Assert.True(fixture.Flow.TryAcceptAutofillControlRequest());
            Assert.Equal(new PasswordTool.Autofill.StatusResult(true, true), fixture.Flow.GetAutofillStatus());
        }
        Assert.False(fixture.Flow.TryAcceptAutofillControlRequest());
        Assert.False(approvalToken.IsCancellationRequested);
        Assert.False(pending.IsCompleted);
        Assert.Equal(1, approvalCount);
        consent.TrySetResult(true);
        Assert.Equal("synthetic-test-password", (await pending.WaitAsync(TimeSpan.FromSeconds(5))).Password);
        Assert.Equal(1, approvalCount);
    }

    [Fact]
    public async Task Disabling_integration_invalidates_a_queued_approved_clipboard_write()
    {
        using var fixture = new Fixture();
        fixture.Flow.SetBrowserIntegrationEnabled(true);
        fixture.Flow.RequestAutofillApprovalAsync = (_, _) => Task.FromResult(true);
        fixture.Clipboard.Delay = true;
        var copying = fixture.Flow.CopyAutofillCredentialTotpAsync(Fixture.Origin, fixture.Item.Id);
        await fixture.Clipboard.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        fixture.Flow.SetBrowserIntegrationEnabled(false);
        fixture.Clipboard.Release.TrySetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => copying);
        Assert.Equal(0, fixture.Clipboard.Writes);
    }

    [Fact]
    public async Task Original_pipe_guard_is_rechecked_at_the_approved_clipboard_write()
    {
        using var fixture = new Fixture();
        fixture.Flow.SetBrowserIntegrationEnabled(true);
        fixture.Flow.RequestAutofillApprovalAsync = (_, _) => Task.FromResult(true);
        fixture.Clipboard.Delay = true;
        var requestValid = true;
        var copying = fixture.Flow.CopyAutofillCredentialTotpAsync(Fixture.Origin, fixture.Item.Id,
            canCopy: () => requestValid);
        await fixture.Clipboard.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        requestValid = false;
        fixture.Clipboard.Release.TrySetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => copying);
        Assert.Equal(0, fixture.Clipboard.Writes);
    }

    private sealed class Fixture : IDisposable
    {
        public const string Password = "correct horse battery staple", Seed = "JBSWY3DPEHPK3PXP", Origin = "https://example.com";
        private readonly string directory = Path.Combine(Path.GetTempPath(), "YourSafe.Approval.Tests", Guid.NewGuid().ToString("N"));
        private readonly VaultOperationRunner runner = new();
        public TotpService Totp { get; } = new();
        public VaultService Vault { get; }
        public AppFlowCoordinator Flow { get; }
        public VaultItem Item { get; }
        public DeferredClipboard Clipboard { get; } = new();
        public Fixture(TimeProvider? timeProvider = null)
        {
            Vault = new VaultService(new VaultStorageService(directory), new EncryptionService(), Totp);
            Vault.InitializeNewVault(Password, Seed, Totp.GetCurrentCode(Seed).Code, RecoveryKeyService.Generate(), true);
            Item = Vault.AddItem(new VaultItem { Title = "Synthetic account", Username = "test@example.test", Url = Origin, Password = "synthetic-test-password", TotpSecretBase32 = Seed });
            Flow = new AppFlowCoordinator(Vault, runner, Totp, Clipboard, timeProvider);
        }
        public Task Request(AutofillAction action) => action switch
        {
            AutofillAction.Password => Flow.GetAutofillCredentialSecretAsync(Origin, Item.Id),
            AutofillAction.ViewTotp => Flow.GetAutofillCredentialTotpAsync(Origin, Item.Id),
            AutofillAction.CopyTotp => Flow.CopyAutofillCredentialTotpAsync(Origin, Item.Id),
            _ => throw new InvalidOperationException()
        };
        public void Dispose() { Vault.Dispose(); runner.Dispose(); if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    private sealed class DeferredClipboard : ISensitiveClipboardService
    {
        public bool Delay;
        public int Writes;
        public bool ClearAutomatically;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task CopyAsync(string value, CancellationToken token = default) { Writes++; return Task.CompletedTask; }
        public async Task CopyAsync(string value, Func<bool> canCopy, CancellationToken token = default, bool clearAutomatically = true)
        {
            Entered.TrySetResult();
            if (Delay) await Release.Task.WaitAsync(token);
            token.ThrowIfCancellationRequested();
            if (!canCopy()) throw new OperationCanceledException();
            ClearAutomatically = clearAutomatically;
            Writes++;
        }
        public Task ClearOwnedValueAsync(CancellationToken token = default) => Task.CompletedTask;
    }

    private sealed class ApprovalClock : TimeProvider
    {
        private readonly List<Timer> timers = [];
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Assert.Equal(TimeSpan.FromSeconds(60), dueTime);
            var timer = new Timer(callback, state);
            timers.Add(timer);
            return timer;
        }
        public void Fire()
        {
            foreach (var timer in timers.ToArray()) timer.Fire();
        }
        private sealed class Timer(TimerCallback callback, object? state) : ITimer
        {
            private bool disposed;
            public void Fire() { if (!disposed) callback(state); }
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;
            public void Dispose() => disposed = true;
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }

    private sealed class RequestClock : TimeProvider
    {
        private long timestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => timestamp;
        public void Advance(TimeSpan duration) => timestamp += duration.Ticks;
    }
}
