using System.Security.Cryptography;
using PasswordTool.Core.Models;
using PasswordTool.Core.Services;

namespace PasswordTool.Presentation.Tests;

public sealed partial class RecoveryAndActionFlowTests
{
    [Fact]
    public async Task Login_code_cannot_be_replayed_for_Hello_or_after_logout()
    {
        using var context = new Context(helloProvider: new HelloDevice());
        await context.Flow.LogoutAsync();
        var code = context.Code;
        Assert.True((await context.Flow.UnlockAsync(Context.Password, code)).Success);
        Assert.False(await context.Flow.EnableHelloAsync(Context.Password, code));
        await context.Flow.LogoutAsync();
        Assert.False((await context.Flow.UnlockAsync(Context.Password, code)).Success);
        Assert.False(context.Flow.IsSignedIn);
    }

    [Fact]
    public async Task Hello_is_opt_in_and_checks_both_factors_before_creating_keys()
    {
        var device = new HelloDevice();
        using var context = new Context(helloProvider: device);
        Assert.False(context.Shell.HelloEnabled);
        Assert.False(await context.Flow.EnableHelloAsync("wrong", context.Code));
        Assert.False(await context.Flow.EnableHelloAsync(Context.Password, "invalid"));
        await context.Shell.LockTableAsync();
        Assert.False(await context.Flow.EnableHelloAsync(Context.Password, context.Code));
        Assert.False(await context.Shell.UnlockWithHelloAsync());
        Assert.Equal(0, device.Created);
        Assert.True((await context.Flow.UnlockAsync(Context.Password, "")).Success);
    }

    [Fact]
    public async Task Hello_reopens_each_lock_without_writing_state_or_extending_login()
    {
        var device = new HelloDevice();
        using var context = new Context(helloProvider: device);
        var deadline = context.Vault.LoginExpiresAt!.Value;
        string[] Files() => Directory.GetFiles(context.Directory, "*", SearchOption.AllDirectories)
            .Order().Select(path => path + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))).ToArray();
        var before = Files();
        Assert.True(await context.Flow.EnableHelloAsync(Context.Password, context.Code));
        Assert.True(context.Shell.HelloEnabled);
        Assert.Equal(before, Files());
        Assert.False(await context.Shell.UnlockWithHelloAsync());
        await context.Shell.LockTableAsync();
        Assert.False(context.Vault.IsVaultUnlocked);
        Assert.True(await context.Shell.UnlockWithHelloAsync());
        Assert.True(context.Vault.IsVaultUnlocked);
        await context.Shell.LockCommand.ExecuteAsync(null);
        context.Now = deadline.AddSeconds(-10);
        Assert.True(await context.Shell.UnlockWithHelloAsync());
        Assert.Equal(AppFlowState.Unlocked, context.Shell.FlowState);
        Assert.Equal(deadline, context.Vault.LoginExpiresAt);
        Assert.Equal(TimeSpan.FromSeconds(10), context.Vault.VaultLockRemaining);
        Assert.Equal(3, device.Returned.Count);
        Assert.All(device.Returned, key => Assert.Equal(new byte[32], key));
        context.Now = deadline;
        context.Vault.CheckExpiration();
        Assert.True(device.Disposed);
        Assert.False(context.Flow.HelloEnabled);
        Assert.False(context.Vault.IsVaultUnlocked);
    }

    [Theory]
    [InlineData("disable")]
    [InlineData("password")]
    [InlineData("recovery")]
    [InlineData("authenticator")]
    [InlineData("logout")]
    [InlineData("wrong-key")]
    public async Task Hello_revocation_and_device_failure_leave_standard_unlock_intact(string reason)
    {
        var device = new HelloDevice();
        using var context = new Context(helloProvider: device);
        Assert.True(await context.Flow.EnableHelloAsync(Context.Password, context.Totp.GetCurrentCode(context.Secret, DateTimeOffset.UtcNow.AddSeconds(-30)).Code));
        var password = Context.Password;
        if (reason == "recovery")
        {
            await context.Flow.LockAsync();
            Assert.True(await context.Flow.UnlockWithHelloAsync());
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                context.Flow.SaveRecoveryKeyAsync("wrong", RecoveryKeyService.Generate(), true));
            await context.Flow.SaveRecoveryKeyAsync(password, RecoveryKeyService.Generate(), true);
        }
        if (reason == "authenticator")
        {
            var (_, setup) = await context.Flow.AuthorizeAuthenticatorChangeAsync(password, context.Code);
            Assert.NotNull(setup);
            var otp = context.Totp.GetCurrentCode(setup.SecretBase32).Code;
            Assert.True((await context.Flow.ResetAuthenticatorAsync(setup, otp)).Success);
        }
        if (reason == "password")
        {
            password = Context.ReplacementPassword;
            Assert.True((await context.Flow.ChangeMasterPasswordAsync(Context.Password, password, context.Code)).Success);
        }
        if (reason == "disable") await context.Flow.DisableHelloAsync();
        if (reason == "logout") await context.Flow.LogoutAsync();
        else await context.Flow.LockAsync();
        if (reason == "wrong-key") device.WrongKey = true;
        Assert.False(await context.Flow.UnlockWithHelloAsync());
        Assert.True(device.Disposed);
        Assert.False(context.Flow.HelloEnabled);
        Assert.False(context.Vault.IsVaultUnlocked);
        if (reason == "logout") Assert.False((await context.Flow.UnlockAsync(password, "")).Success);
        Assert.True((await context.Flow.UnlockAsync(password, context.Code)).Success);
        Assert.False(context.Flow.HelloEnabled);
    }

    [Theory]
    [InlineData("lock")]
    [InlineData("cancel")]
    [InlineData("expiry")]
    [InlineData("logout")]
    [InlineData("enrollment")]
    public async Task Late_Hello_result_cannot_publish_or_resume_access(string reason)
    {
        var device = new HelloDevice();
        using var context = new Context(helloProvider: device);
        using var cancellation = new CancellationTokenSource();
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (reason != "enrollment")
        {
            Assert.True(await context.Flow.EnableHelloAsync(Context.Password, context.Code));
            await context.Flow.LockAsync();
        }
        device.OnPrompt = () =>
        {
            entered.TrySetResult();
            Assert.True(release.Wait(TimeSpan.FromSeconds(10)));
        };
        var attempt = reason == "enrollment"
            ? context.Flow.EnableHelloAsync(Context.Password, context.Code, cancellation.Token)
            : context.Flow.UnlockWithHelloAsync(cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            Assert.False(await context.Flow.UnlockWithHelloAsync());
            if (reason == "expiry") context.Now = context.Vault.LoginExpiresAt!.Value;
            else if (reason == "cancel") cancellation.Cancel();
            else if (reason == "logout") await context.Flow.LogoutAsync().WaitAsync(TimeSpan.FromSeconds(3));
            else await context.Flow.LockAsync().WaitAsync(TimeSpan.FromSeconds(3));
        }
        finally { release.Set(); }
        Assert.False(await attempt);
        Assert.False(context.Vault.IsVaultUnlocked);
        Assert.Equal(AppFlowState.Unlock, context.Flow.FlowState);
        Assert.Equal(reason is "lock" or "cancel", context.Flow.HelloEnabled);
        Assert.All(device.Returned, key => Assert.Equal(new byte[32], key));
        Assert.Equal(!context.Flow.HelloEnabled, device.Disposed);
    }

    [Fact]
    public async Task Failed_device_verification_does_not_install_a_binding_or_end_the_login()
    {
        var device = new HelloDevice { OnPrompt = () => throw new CryptographicException() };
        using var context = new Context(helloProvider: device);
        await Assert.ThrowsAsync<CryptographicException>(() => context.Flow.EnableHelloAsync(Context.Password, context.Code));
        Assert.True(device.Disposed);
        Assert.False(context.Flow.HelloEnabled);
        Assert.True(context.Vault.IsVaultUnlocked);
        await context.Flow.LockAsync();
        Assert.False(await context.Flow.UnlockWithHelloAsync());
        Assert.True((await context.Flow.UnlockAsync(Context.Password, "")).Success);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(30)]
    [InlineData(0)]
    public async Task Device_Hello_survives_restart_but_requires_otp_and_respects_deadline(int days)
    {
        var device = new FakeDeviceHello();
        using var context = new Context(helloProvider: device);
        Assert.True(await context.Flow.EnableHelloAsync(Context.Password, context.Code, days: days));
        await context.Flow.EndSessionAsync();
        using var vault = new VaultService(new VaultStorageService(context.Directory), new EncryptionService(),
            context.Totp, utcNow: () => context.Now);
        var flow = new AppFlowCoordinator(vault, context.Runner, context.Totp, helloProvider: device);
        Assert.Equal(days, flow.HelloDays);
        Assert.False(await flow.UnlockWithHelloAsync(otp: ""));
        Assert.False(flow.IsSignedIn);
        Assert.True(await flow.UnlockWithHelloAsync(otp: context.Code));
        await flow.EndSessionAsync();
        context.Now = context.Now.AddDays(days == 0 ? 365 : days);
        Assert.Equal(days == 0, flow.HelloEnabled);
        await flow.LogoutAsync();
        Assert.True(device.Removed);
        Assert.False(flow.HelloEnabled);
    }

    private sealed class FakeDeviceHello : IDeviceHelloProvider
    {
        public bool SupportsPersistence => true;
        public bool Removed { get; private set; }
        public string Protect(string value) => value;
        public string Unprotect(string value) => value;
        public HelloDescriptor CreateDevice(CancellationToken token) => new(Guid.NewGuid(), new byte[256], new byte[256]);
        public byte[] UnsealDevice(HelloDescriptor descriptor, CancellationToken token) => new byte[32];
        public void RemoveDevice(Guid id) => Removed = true;
        public IWindowsHelloSession CreateSession(CancellationToken token) => throw new NotSupportedException();
    }

    private sealed class HelloDevice : IWindowsHelloProvider, IWindowsHelloSession
    {
        public int Created { get; private set; }
        public bool Disposed { get; private set; }
        public bool WrongKey { get; set; }
        public Action? OnPrompt { get; set; }
        public List<byte[]> Returned { get; } = [];

        public IWindowsHelloSession CreateSession(CancellationToken cancellationToken)
        {
            Created++;
            return this;
        }

        public byte[] Unseal(CancellationToken cancellationToken)
        {
            OnPrompt?.Invoke(); // Simulate a native operation that ignores cancellation.
            var key = Enumerable.Repeat(WrongKey ? (byte)1 : (byte)2, 32).ToArray();
            Returned.Add(key);
            return key;
        }

        public void Dispose() => Disposed = true;
    }

    [Theory]
    [InlineData("table")]
    [InlineData("windows")]
    [InlineData("logout")]
    public async Task Cancelling_the_caller_cannot_skip_queued_vault_revocation(string transition)
    {
        using var context = new Context();
        using var cancellation = new CancellationTokenSource();
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var busy = context.Runner.RunAsync(() =>
        {
            entered.TrySetResult();
            Assert.True(release.Wait(TimeSpan.FromSeconds(10)));
        });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var previous = context.Flow.LifecycleVersion;
        var closing = transition switch
        {
            "table" => context.Flow.LockTableAsync(cancellation.Token),
            "windows" => context.Flow.LockAsync(cancellation.Token),
            _ => context.Flow.LogoutAsync(cancellation.Token)
        };
        try
        {
            cancellation.Cancel();
            Assert.False(context.Flow.IsCurrentUnlock(previous));
            Assert.False(context.Flow.IsCurrentUnlock(context.Flow.LifecycleVersion));
            Assert.False(closing.IsCompleted);
        }
        finally { release.Set(); }
        await Task.WhenAll(busy, closing).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(context.Vault.IsVaultUnlocked);
        Assert.Equal(transition != "logout", context.Vault.IsSignInSessionActive);
        Assert.Throws<InvalidOperationException>(() => context.Vault.GetItems());
    }

    [Fact]
    public async Task Table_lock_clears_clipboard_and_exits_editor_before_runner_completes()
    {
        var runner = new HoldFirstResultRunner(false);
        var clipboard = new DeferredClipboard();
        using var context = new Context(runner, clipboard);
        var item = context.Vault.AddItem(new VaultItem { Title = "Test", Password = "synthetic-password" });
        clipboard.Release.SetResult();
        await context.Shell.CopyPasswordAsync(item.Id);
        Assert.Equal("synthetic-password", clipboard.Value);
        context.Shell.Navigate(AppRoute.ItemEditor);
        context.Shell.Backup.BackupPassword = "synthetic-backup";
        runner.HoldNextResult();
        var locking = context.Shell.LockTableAsync(preserveCurrentRoute: true);
        await runner.Completed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            Assert.True(context.Shell.IsTableLocked);
            Assert.Equal(AppRoute.Vault, context.Shell.CurrentRoute);
            Assert.Empty(context.Shell.Backup.BackupPassword);
            Assert.Null(clipboard.Value);
            await context.Shell.LockCommand.ExecuteAsync(null);
        }
        finally { runner.Release.SetResult(); }
        await locking;
        Assert.Equal(AppFlowState.Unlock, context.Shell.FlowState);
        Assert.False(context.Vault.IsVaultUnlocked);
    }

    [Fact]
    public async Task Late_editor_data_is_discarded_after_lock_and_reunlock()
    {
        var runner = new HoldFirstResultRunner();
        using var context = new Context(runner);
        var item = context.Vault.AddItem(new VaultItem { Title = "Test", Password = "synthetic-password" });
        var editing = context.Shell.GetItemForEditingAsync(item.Id);
        await runner.Completed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await context.Shell.LockTableAsync();
        await context.Shell.UnlockAsync(Context.Password, "");
        runner.Release.SetResult();
        Assert.Null(await editing);
        Assert.True(context.Vault.IsVaultUnlocked);
        Assert.Equal(AppRoute.Vault, context.Shell.CurrentRoute);
        Assert.False(context.Shell.IsStatusOpen);
    }

    [Fact]
    public async Task Cancelled_read_cannot_return_a_secret_after_runner_completes()
    {
        var runner = new HoldFirstResultRunner(ignoreCancellationAfterRead: true);
        using var context = new Context(runner);
        using var cancellation = new CancellationTokenSource();
        var item = context.Vault.AddItem(new VaultItem { Title = "Test", Password = "synthetic-password" });
        var reading = context.Flow.GetPasswordAsync(item.Id, "", cancellation.Token);
        await runner.Completed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cancellation.Cancel();
        runner.Release.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading);
    }

    [Fact]
    public async Task Clipboard_unavailable_does_not_interrupt_logout_or_preserve_editor_state()
    {
        using var context = new Context(clipboard: new UnavailableClipboard());
        context.Shell.Navigate(AppRoute.ItemEditor);
        context.Shell.Backup.BackupPassword = "synthetic";
        context.Flow.SetBrowserIntegrationEnabled(true);
        await context.Shell.LogoutCommand.ExecuteAsync(null);
        Assert.False(context.Vault.IsSignInSessionActive);
        Assert.False(context.Vault.IsVaultUnlocked);
        Assert.False(context.Flow.BrowserIntegrationEnabled);
        Assert.Equal(AppFlowState.Unlock, context.Shell.FlowState);
        Assert.Equal(AppRoute.Vault, context.Shell.CurrentRoute);
        Assert.Empty(context.Shell.Backup.BackupPassword);
    }

    private sealed class UnavailableClipboard : ISensitiveClipboardService
    {
        public Task CopyAsync(string value, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException();
        public Task ClearOwnedValueAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException();
    }

    [Theory]
    [InlineData(false, "lock")]
    [InlineData(true, "lock")]
    [InlineData(false, "tableLock")]
    [InlineData(true, "tableLock")]
    [InlineData(false, "logout")]
    [InlineData(true, "logout")]
    public async Task Queued_manual_clipboard_write_is_discarded_after_session_transition(bool username, string transition)
    {
        var clipboard = new DeferredClipboard();
        using var context = new Context(clipboard: clipboard);
        var item = context.Vault.AddItem(new VaultItem { Title = "Synthetic account", Username = "synthetic-user", Password = "synthetic-password" });
        var copying = username ? context.Shell.CopyUsernameAsync(item.Id) : context.Shell.CopyPasswordAsync(item.Id);
        await clipboard.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        if (transition == "tableLock") await context.Shell.LockTableAsync();
        else if (transition == "logout") await context.Shell.LogoutCommand.ExecuteAsync(null);
        else await context.Shell.LockCommand.ExecuteAsync(null);
        await context.Shell.UnlockAsync(Context.Password, context.Totp.GetCurrentCode(context.Secret).Code);
        Assert.True(context.Shell.IsUnlocked);
        clipboard.Release.SetResult();
        await copying;
        Assert.Equal(0, clipboard.Writes);
        Assert.Null(clipboard.Value);
        Assert.False(context.Shell.IsStatusOpen);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Manual_clipboard_write_from_current_session_is_cleared_on_lock(bool username)
    {
        var clipboard = new DeferredClipboard();
        using var context = new Context(clipboard: clipboard);
        var item = context.Vault.AddItem(new VaultItem { Title = "Synthetic account", Username = "synthetic-user", Password = "synthetic-password" });
        var copying = username ? context.Shell.CopyUsernameAsync(item.Id) : context.Shell.CopyPasswordAsync(item.Id);
        await clipboard.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        clipboard.Release.SetResult();
        await copying;
        Assert.Equal(username ? "synthetic-user" : "synthetic-password", clipboard.Value);
        Assert.Equal(1, clipboard.Writes);
        await context.Shell.LockCommand.ExecuteAsync(null);
        Assert.Null(clipboard.Value);
    }

    [Fact]
    public async Task Saved_vault_timeout_is_preserved_when_settings_are_reopened_after_table_lock()
    {
        using var context = new Context();
        await context.Shell.Vault.RefreshAsync();
        await context.Shell.Settings.LoadAsync();
        Assert.Equal(1, context.Shell.Settings.VaultDurationMinutes);
        context.Shell.Settings.VaultDurationMinutes = 30;
        Assert.True(await context.Shell.Settings.SaveAsync(Context.Password));
        Assert.Equal(30, context.Vault.SecuritySettings.VaultOpenDurationMinutes);
        await context.Shell.LockTableAsync();
        await context.Shell.Settings.LoadAsync();
        Assert.Equal(30, context.Shell.Settings.VaultDurationMinutes);
        Assert.Equal(0, context.Dialogs.PasswordPrompts);
        Assert.True(context.Shell.IsTableLocked);
        Assert.False(context.Vault.IsVaultUnlocked);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Settings_use_the_supplied_password_once_and_preserve_the_original_lock_state(bool tableLocked)
    {
        using var context = new Context();
        if (tableLocked) await context.Shell.LockTableAsync();
        context.Flow.RequestActionPasswordAsync = _ => throw new InvalidOperationException("A supplied password must not prompt again.");
        context.Shell.Settings.VaultDurationMinutes = 30;

        Assert.True(await context.Shell.Settings.SaveAsync(Context.Password));

        Assert.Equal(30, context.Vault.SecuritySettings.VaultOpenDurationMinutes);
        Assert.Equal(tableLocked, context.Shell.IsTableLocked);
        Assert.Equal(!tableLocked, context.Vault.IsVaultUnlocked);
        Assert.False(context.Shell.Settings.IsBusy);
        Assert.Equal("Security settings saved.", context.Shell.Settings.StatusMessage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Incorrect_settings_password_does_not_save_or_discard_the_selected_duration(bool tableLocked)
    {
        using var context = new Context();
        if (tableLocked) await context.Shell.LockTableAsync();
        context.Shell.Settings.VaultDurationMinutes = 30;

        Assert.False(await context.Shell.Settings.SaveAsync("wrong"));

        Assert.Equal(1, context.Vault.SecuritySettings.VaultOpenDurationMinutes);
        Assert.Equal(30, context.Shell.Settings.VaultDurationMinutes);
        Assert.Equal(tableLocked, context.Shell.IsTableLocked);
        Assert.False(context.Shell.Settings.IsBusy);
        Assert.Equal("The Master Password is incorrect.", context.Shell.Settings.SecuritySettingsPasswordError);
    }

    [Fact]
    public async Task Settings_cannot_save_after_the_sign_in_deadline()
    {
        using var context = new Context();
        await context.Shell.LockTableAsync();
        context.Shell.Settings.VaultDurationMinutes = 30;
        context.Now = context.Vault.LoginExpiresAt!.Value;

        Assert.False(await context.Shell.Settings.SaveAsync(Context.Password));

        Assert.Equal(1, context.Vault.SecuritySettings.VaultOpenDurationMinutes);
        Assert.Equal(30, context.Shell.Settings.VaultDurationMinutes);
        Assert.False(context.Vault.IsVaultUnlocked);
    }

    [Fact]
    public async Task Overlapping_settings_saves_are_ignored_until_the_first_save_finishes()
    {
        var runner = new HoldFirstResultRunner();
        using var context = new Context(runner);
        context.Shell.Settings.VaultDurationMinutes = 30;
        var saving = context.Shell.Settings.SaveAsync(Context.Password);
        await runner.Completed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(context.Shell.Settings.IsBusy);
        context.Shell.Settings.VaultDurationMinutes = 60;
        Assert.False(await context.Shell.Settings.SaveAsync(Context.Password));
        Assert.Equal(1, context.Vault.SecuritySettings.VaultOpenDurationMinutes);
        runner.Release.SetResult();
        Assert.True(await saving);
        Assert.Equal(30, context.Vault.SecuritySettings.VaultOpenDurationMinutes);
        Assert.False(context.Shell.Settings.IsBusy);
    }

    [Fact]
    public async Task Group_creation_reports_success_after_persistence_without_changing_the_selected_group()
    {
        using var context = new Context();
        var original = context.Vault.AddGroup("Original");
        await context.Shell.Vault.RefreshAsync();
        context.Shell.Vault.SelectGroup(context.Shell.Vault.Groups.Single(group => group.Id == original.Id));

        var created = await context.Shell.CreateGroupAsync("New group");

        Assert.NotNull(created);
        Assert.Contains(context.Vault.GetGroups(), group => group.Id == created.Id);
        Assert.Equal(original.Id, context.Shell.Vault.SelectedGroup.Id);
        Assert.Equal("Group “New group” created.", context.Shell.StatusMessage);
        Assert.Equal("Group created", context.Shell.StatusTitle);
        Assert.True(context.Shell.IsStatusSuccess);
        Assert.True(context.Shell.IsStatusOpen);
        Assert.Null(await context.Shell.CreateGroupAsync(""));
        Assert.False(context.Shell.IsStatusSuccess);
        Assert.Equal("Unable to complete action", context.Shell.StatusTitle);
    }

    [Fact]
    public async Task Editing_and_saving_with_action_password_keeps_the_vault_locked()
    {
        using var context = new Context();
        var item = context.Vault.AddItem(new VaultItem { Title = "Original", Username = "user", Password = "synthetic-password" });
        await context.Shell.Vault.RefreshAsync();
        await context.Shell.LockTableAsync();
        context.Dialogs.ActionPassword = "wrong";
        Assert.Null(await context.Shell.GetItemForEditingAsync(item.Id));
        context.Dialogs.ActionPassword = Context.Password;
        var editable = await context.Shell.GetItemForEditingAsync(item.Id);
        Assert.NotNull(editable);
        Assert.True(context.Shell.IsTableLocked);
        Assert.False(context.Vault.IsVaultUnlocked);
        context.Shell.Navigate(AppRoute.ItemEditor);
        var input = new VaultItemEditorInput(item.Id, "Edited", editable.Username, editable.Password,
            "", "", editable.Url, editable.Notes, editable.GroupId, false, false, false);
        context.Dialogs.ActionPassword = "wrong";
        Assert.False(await context.Shell.SaveItemAsync(input));
        Assert.Equal(AppRoute.ItemEditor, context.Shell.CurrentRoute);
        context.Dialogs.ActionPassword = Context.Password;
        Assert.True(await context.Shell.SaveItemAsync(input));
        Assert.Equal("Edited", Assert.Single(context.Shell.Vault.Items).Title);
        Assert.Equal(AppRoute.Vault, context.Shell.CurrentRoute);
        Assert.True(context.Shell.IsTableLocked);
        Assert.False(context.Vault.IsVaultUnlocked);
        Assert.Equal(4, context.Dialogs.PasswordPrompts);
    }

    [Fact]
    public async Task Table_lock_keeps_login_and_metadata_but_requires_password_for_each_action()
    {
        using var context = new Context();
        var item = context.Vault.AddItem(new VaultItem { Title = "Test", Password = "synthetic-password", Url = "https://example.com", Notes = "synthetic-note" });
        await context.Shell.Vault.RefreshAsync();
        var loginDeadline = context.Vault.LoginExpiresAt;
        context.Now = context.Now.AddMinutes(1);
        await context.Shell.LockTableAsync();
        Assert.True(context.Shell.IsSignedIn);
        Assert.True(context.Shell.IsTableLocked);
        Assert.Single(context.Shell.Vault.Items);
        Assert.False(context.Vault.IsVaultUnlocked);
        context.Dialogs.ActionPassword = "wrong";
        await context.Shell.RevealPasswordAsync(item.Id);
        Assert.Empty(context.Dialogs.Secrets);
        Assert.Contains("Master Password is incorrect", context.Shell.StatusMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("permission", context.Shell.StatusMessage, StringComparison.OrdinalIgnoreCase);
        context.Dialogs.ActionPassword = Context.Password;
        await context.Shell.RevealPasswordAsync(item.Id);
        await context.Shell.RevealPasswordAsync(item.Id);
        Assert.Equal(3, context.Dialogs.PasswordPrompts);
        Assert.Equal(2, context.Dialogs.Secrets.Count);
        context.Dialogs.ActionPassword = null;
        await context.Shell.RevealNotesAsync(item.Id);
        Assert.Equal(2, context.Dialogs.Secrets.Count);
        Assert.False(context.Vault.IsVaultUnlocked);
        context.Dialogs.ActionPassword = Context.Password;
        var promptsBeforeMove = context.Dialogs.PasswordPrompts;
        await context.Shell.MoveItemToGroupAsync(item.Id, null);
        Assert.Equal(promptsBeforeMove + 1, context.Dialogs.PasswordPrompts);
        Assert.False(context.Vault.IsVaultUnlocked);
        Assert.Equal(loginDeadline, context.Vault.LoginExpiresAt);
        Assert.Equal("Browser integration is disabled.", (await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => context.Flow.FindAutofillCredentialsAsync("https://example.com"))).Message);
        await context.Shell.UnlockTableAsync();
        Assert.False(context.Shell.IsTableLocked);
        var prompts = context.Dialogs.PasswordPrompts;
        await context.Shell.RevealPasswordAsync(item.Id);
        Assert.Equal(prompts, context.Dialogs.PasswordPrompts);
        context.Now = loginDeadline!.Value;
        await context.Shell.LockTableAsync();
        Assert.False(context.Shell.IsSignedIn);
        Assert.Empty(context.Shell.Vault.Items);
    }

    [Fact]
    public async Task Expiring_login_while_action_password_is_pending_cannot_release_a_secret()
    {
        using var context = new Context();
        var item = context.Vault.AddItem(new VaultItem { Title = "Test", Password = "synthetic-password" });
        await context.Shell.LockTableAsync();
        var pending = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        context.Flow.RequestActionPasswordAsync = _ => pending.Task;
        var reveal = context.Shell.RevealPasswordAsync(item.Id);
        context.Now = context.Vault.LoginExpiresAt!.Value;
        pending.SetResult(Context.Password);
        await reveal;
        Assert.Empty(context.Dialogs.Secrets);
        Assert.False(context.Vault.IsVaultUnlocked);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pending_table_reunlock_cannot_revive_the_editor_after_a_lifecycle_lock(bool logout)
    {
        using var context = new Context();
        context.Shell.Navigate(AppRoute.ItemEditor);
        await context.Shell.LockTableAsync();
        Assert.Equal(AppRoute.Vault, context.Shell.CurrentRoute);
        context.Dialogs.PendingPassword = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var unlocking = context.Shell.UnlockTableAsync();
        Assert.Equal(1, context.Dialogs.PasswordPrompts);
        if (logout) await context.Shell.LogoutCommand.ExecuteAsync(null);
        else await context.Shell.LockCommand.ExecuteAsync(null);
        context.Dialogs.PendingPassword.SetResult(Context.Password);

        Assert.False(await unlocking);
        Assert.Equal(AppFlowState.Unlock, context.Shell.FlowState);
        Assert.Equal(AppRoute.Vault, context.Shell.CurrentRoute);
        Assert.False(context.Vault.IsVaultUnlocked);
        Assert.Equal(!logout, context.Shell.IsSignedIn);
    }

    [Fact]
    public async Task Signing_in_updates_the_editor_sign_in_binding()
    {
        using var context = new Context();
        await context.Shell.LogoutCommand.ExecuteAsync(null);
        var boundIsSignedIn = context.Shell.IsSignedIn;
        context.Shell.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ShellViewModel.IsSignedIn))
                boundIsSignedIn = context.Shell.IsSignedIn;
        };

        await context.Shell.UnlockAsync(Context.Password, context.Totp.GetCurrentCode(context.Secret).Code);

        Assert.True(boundIsSignedIn);
        Assert.True(await context.Shell.BeginAddItemAsync());
        Assert.Equal(AppRoute.ItemEditor, context.Shell.CurrentRoute);
    }

    [Fact]
    public async Task Adding_an_item_to_an_unlocked_vault_does_not_prompt_again()
    {
        using var context = new Context();
        Assert.True(await context.Shell.BeginAddItemAsync());
        Assert.Equal(AppRoute.ItemEditor, context.Shell.CurrentRoute);
        Assert.Equal(0, context.Dialogs.PasswordPrompts);
        Assert.True(context.Vault.IsVaultUnlocked);
    }

    [Fact]
    public async Task Adding_an_item_unlocks_the_vault_before_opening_an_editable_editor()
    {
        using var context = new Context();
        await context.Shell.LockTableAsync();
        context.Dialogs.ActionPassword = Context.Password;
        Assert.True(await context.Shell.BeginAddItemAsync());
        Assert.Equal(1, context.Dialogs.PasswordPrompts);
        Assert.Equal(AppRoute.ItemEditor, context.Shell.CurrentRoute);
        Assert.False(context.Shell.IsTableLocked);
        Assert.True(context.Vault.IsVaultUnlocked);
        Assert.Empty(context.Vault.GetItems());
        Assert.True(await context.Shell.SaveItemAsync(new VaultItemEditorInput(null, "New account", "user", "saved password", "", "", "", "", null, false, false, false)));
        Assert.Single(context.Vault.GetItems());
        Assert.Equal(1, context.Dialogs.PasswordPrompts);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("wrong")]
    public async Task Cancelled_or_incorrect_unlock_cannot_open_the_new_item_editor(string? password)
    {
        using var context = new Context();
        await context.Shell.LockTableAsync();
        context.Dialogs.ActionPassword = password;
        Assert.False(await context.Shell.BeginAddItemAsync());
        Assert.Equal(AppRoute.Vault, context.Shell.CurrentRoute);
        Assert.True(context.Shell.IsTableLocked);
        Assert.False(context.Vault.IsVaultUnlocked);
        Assert.Equal(password is not null, context.Shell.IsStatusOpen);
    }

    [Fact]
    public async Task Vault_countdown_uses_the_existing_deadline_and_disappears_when_locked()
    {
        using var context = new Context();
        var deadline = context.Vault.VaultExpiresAt!.Value;
        Assert.Equal(deadline - context.Now, context.Shell.VaultLockRemaining);
        context.Now = deadline.AddMilliseconds(-500);
        Assert.Equal(TimeSpan.FromMilliseconds(500), context.Shell.VaultLockRemaining);
        context.Now = deadline;
        Assert.Null(context.Shell.VaultLockRemaining);
        Assert.True(context.Shell.IsSignedIn);
        await context.Shell.LockTableAsync();
        Assert.Null(context.Shell.VaultLockRemaining);
    }

    [Fact]
    public async Task Adding_after_vault_timeout_prompts_even_before_the_ui_timer_locks_the_table()
    {
        using var context = new Context();
        context.Now = context.Vault.VaultExpiresAt!.Value;
        context.Dialogs.ActionPassword = Context.Password;
        Assert.Equal(AppFlowState.Unlocked, context.Shell.FlowState);
        Assert.True(await context.Shell.BeginAddItemAsync());
        Assert.Equal(1, context.Dialogs.PasswordPrompts);
        Assert.True(context.Vault.IsVaultUnlocked);
        Assert.Equal(AppRoute.ItemEditor, context.Shell.CurrentRoute);
    }

    [Fact]
    public async Task Expiring_login_while_new_item_unlock_is_pending_returns_to_sign_in()
    {
        using var context = new Context();
        await context.Shell.LockTableAsync();
        context.Dialogs.PendingPassword = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var adding = context.Shell.BeginAddItemAsync();
        context.Now = context.Vault.LoginExpiresAt!.Value;
        context.Dialogs.PendingPassword.SetResult(Context.Password);
        Assert.False(await adding);
        Assert.Equal(AppFlowState.Unlock, context.Shell.FlowState);
        Assert.Equal(AppRoute.Vault, context.Shell.CurrentRoute);
        Assert.False(context.Shell.IsSignedIn);
        Assert.False(context.Vault.IsVaultUnlocked);
    }

    [Fact]
    public async Task New_item_unlock_from_an_earlier_session_is_discarded_and_overlapping_requests_do_not_prompt()
    {
        using var context = new Context();
        await context.Shell.LockTableAsync();
        context.Dialogs.PendingPassword = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var adding = context.Shell.BeginAddItemAsync();
        Assert.False(await context.Shell.BeginAddItemAsync());
        Assert.Equal(1, context.Dialogs.PasswordPrompts);
        await context.Shell.LockCommand.ExecuteAsync(null);
        await context.Shell.UnlockAsync(Context.Password, "");
        context.Dialogs.PendingPassword.SetResult(Context.Password);
        Assert.False(await adding);
        Assert.Equal(AppRoute.Vault, context.Shell.CurrentRoute);
        Assert.True(await context.Shell.BeginAddItemAsync());
        Assert.Equal(AppRoute.ItemEditor, context.Shell.CurrentRoute);
        Assert.Equal(1, context.Dialogs.PasswordPrompts);
    }

    [Fact]
    public async Task Security_center_shows_only_status_and_clears_on_lock()
    {
        using var context = new Context();
        var center = context.Shell.SecurityCheck;
        await center.RefreshProtectionAsync();
        Assert.Null(center.Report);
        Assert.False(center.ShowResults);
        Assert.All(new[] { center.Protection.Vault, center.Protection.SignIn, center.Protection.Recovery,
            center.Protection.Deadline }, value => Assert.False(string.IsNullOrWhiteSpace(value)));
        await center.RunAsync();
        Assert.True(center.ShowResults);
        center.PreviewInitial = true;
        Assert.False(center.ShowResults);
        Assert.NotNull(center.Report);
        Assert.Equal("Backup verified: never", center.Protection.Backup);
        Assert.True(center.Protection.BackupDue);
        Assert.Equal("Key configured", center.Protection.Recovery);
        Assert.DoesNotContain(context.Secret, center.Protection.ToString());
        Assert.DoesNotContain(context.RecoveryKey, center.Protection.ToString());
        Assert.DoesNotContain(Context.Password, center.Protection.ToString());
        await context.Shell.LockCommand.ExecuteAsync(null);
        Assert.Same(ProtectionStatus.Empty, center.Protection);
        Assert.Null(center.Report);
    }

    [Fact]
    public async Task StandardPairRecoveryRequiresConsentOnEachAttempt()
    {
        using var folder = new Context();
        var totp = new TotpService();
        var key = RecoveryKeyService.Generate();
        var secret = totp.GenerateSecret();
        using var source = new VaultService(new VaultStorageService(Path.Combine(folder.Directory, "source")), new EncryptionService(), totp);
        source.InitializeNewVault(Context.Password, secret, totp.GetCurrentCode(secret).Code, key, true);
        using var target = new VaultService(new VaultStorageService(Path.Combine(folder.Directory, "target")), new EncryptionService(), totp);
        using var runner = new VaultOperationRunner();
        var flow = new AppFlowCoordinator(target, runner, totp);
        flow.BeginRecovery();
        var preview = await flow.InspectRecoveryBackupAsync(source.ConfigPath, key);
        flow.BeginNewVault();
        var setup = flow.PrepareAuthenticator(Context.Password, Context.Password);
        var next = RecoveryKeyService.Generate();
        Task Restore(bool consent = false) => flow.CompleteRecoveryAsync(source.ConfigPath, preview.SourceId, key, Context.Password,
            setup, totp.GetCurrentCode(setup.SecretBase32).Code, next, true, allowStandard: consent);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Restore());
        source.AddItem(new VaultItem { Title = "Changed", Password = "synthetic" });
        await Assert.ThrowsAsync<BackupOperationException>(() => Restore(true));
        preview = await flow.InspectRecoveryBackupAsync(source.ConfigPath, key);
        Assert.False(File.Exists(target.ConfigPath));
        await Restore(true);
        Assert.Equal(AppFlowState.Unlocked, flow.FlowState);
        Assert.False(flow.DeviceProtected);
    }

    [Fact]
    public async Task New_setup_requires_saved_recovery_key_before_creating_storage()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PasswordTool.Presentation.Tests", Guid.NewGuid().ToString("N"));
        try
        {
            var totp = new TotpService();
            using var vault = new VaultService(new VaultStorageService(directory), new EncryptionService(), totp);
            using var runner = new VaultOperationRunner();
            var flow = new AppFlowCoordinator(vault, runner, totp);
            flow.BeginNewVault();
            var setup = flow.PrepareAuthenticator(Context.Password, Context.Password);
            var code = totp.GetCurrentCode(setup.SecretBase32).Code;
            Assert.True(await flow.ValidateAuthenticatorSetupAsync(setup, code));
            var key = RecoveryKeyService.Generate();
            await Assert.ThrowsAsync<InvalidOperationException>(() => flow.CompleteNewVaultAsync(Context.Password, setup, code, key, false));
            Assert.False(File.Exists(vault.ConfigPath));
            Assert.False(File.Exists(vault.VaultPath));
            Assert.Equal(AppFlowState.SetupAuthenticator, flow.FlowState);
            flow.ReturnToFirstLaunch();
            await Assert.ThrowsAsync<InvalidOperationException>(() => flow.CompleteNewVaultAsync(Context.Password, setup, code, key, true));
            flow.BeginNewVault();
            setup = flow.PrepareAuthenticator(Context.Password, Context.Password);
            await flow.CompleteNewVaultAsync(Context.Password, setup, totp.GetCurrentCode(setup.SecretBase32).Code, key, true);
            Assert.Equal(AppFlowState.Unlocked, flow.FlowState);
            Assert.False(flow.NeedsRecoveryKey);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Sign_in_submission_retries_without_publishing_until_the_dialog_accepts()
    {
        using var context = new Context();
        await context.Shell.LogoutCommand.ExecuteAsync(null);
        var wrongCode = Enumerable.Range(0, 10).Select(value => $"00000{value}")
            .First(value => !context.Totp.VerifyCode(context.Secret, value));

        Assert.False((await context.Shell.SubmitUnlockAsync(Context.Password, wrongCode)).Success);
        Assert.Equal(AppFlowState.Unlock, context.Shell.FlowState);
        Assert.False(context.Shell.IsStatusOpen);
        Assert.False(context.Vault.IsVaultUnlocked);

        var accepted = await context.Shell.SubmitUnlockAsync(Context.Password, context.Totp.GetCurrentCode(context.Secret).Code);
        Assert.True(accepted.Success);
        Assert.Equal(AppFlowState.Unlock, context.Shell.FlowState);
        Assert.Equal(AppFlowState.Unlocked, context.Flow.FlowState);
        Assert.True(await context.Shell.CompleteSubmittedUnlockAsync(accepted));
        Assert.Equal(AppFlowState.Unlocked, context.Shell.FlowState);
        Assert.False(await context.Shell.CompleteSubmittedUnlockAsync(accepted));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Dismissed_successful_submission_drops_access_and_preserves_only_an_existing_login(bool tableLocked)
    {
        using var context = new Context();
        if (tableLocked) await context.Shell.LockTableAsync();
        else await context.Shell.LogoutCommand.ExecuteAsync(null);
        var loginDeadline = context.Vault.LoginExpiresAt;
        var result = await context.Shell.SubmitUnlockAsync(Context.Password, context.Totp.GetCurrentCode(context.Secret).Code);
        Assert.True(result.Success);

        await context.Shell.CancelSubmittedUnlockAsync();

        Assert.False(context.Vault.IsVaultUnlocked);
        Assert.Equal(tableLocked, context.Shell.IsSignedIn);
        Assert.Equal(loginDeadline, context.Vault.LoginExpiresAt);
        Assert.Equal(tableLocked ? AppFlowState.TableLocked : AppFlowState.Unlock, context.Flow.FlowState);
        Assert.False(await context.Shell.CompleteSubmittedUnlockAsync(result));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Locking_an_unpublished_unlock_preserves_only_a_preexisting_login(bool previouslySignedIn, bool tableLock)
    {
        using var context = new Context();
        if (previouslySignedIn) await context.Shell.LockTableAsync();
        else await context.Shell.LogoutCommand.ExecuteAsync(null);
        var loginDeadline = context.Vault.LoginExpiresAt;
        var result = await context.Shell.SubmitUnlockAsync(Context.Password, context.Totp.GetCurrentCode(context.Secret).Code);
        Assert.True(result.Success);

        if (tableLock) await context.Shell.LockTableAsync();
        else await context.Shell.LockCommand.ExecuteAsync(null);
        await context.Shell.CancelSubmittedUnlockAsync();

        Assert.Equal(previouslySignedIn, context.Shell.IsSignedIn);
        Assert.Equal(loginDeadline, context.Vault.LoginExpiresAt);
        Assert.False(context.Vault.IsVaultUnlocked);
        Assert.False(await context.Shell.CompleteSubmittedUnlockAsync(result));
        Assert.Equal(previouslySignedIn && tableLock ? AppFlowState.TableLocked : AppFlowState.Unlock, context.Shell.FlowState);
    }

    [Fact]
    public async Task Cancellation_after_authentication_before_result_delivery_drops_unpublished_access()
    {
        var runner = new HoldFirstResultRunner(false);
        using var context = new Context(runner);
        await context.Shell.LogoutCommand.ExecuteAsync(null);
        runner.HoldNextResult();
        using var cancellation = new CancellationTokenSource();
        var submitting = context.Shell.SubmitUnlockAsync(Context.Password, context.Totp.GetCurrentCode(context.Secret).Code, cancellation.Token);
        await runner.Completed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(context.Vault.IsVaultUnlocked);

        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => submitting);

        Assert.False(context.Shell.IsSignedIn);
        Assert.False(context.Vault.IsVaultUnlocked);
        Assert.Equal(AppFlowState.Unlock, context.Shell.FlowState);
        Assert.Equal(AppFlowState.Unlock, context.Flow.FlowState);
    }

    [Fact]
    public async Task A_submitted_result_cannot_publish_after_logout()
    {
        using var context = new Context();
        await context.Shell.LockTableAsync();
        var result = await context.Shell.SubmitUnlockAsync(Context.Password, "");
        await context.Shell.LogoutCommand.ExecuteAsync(null);

        Assert.False(await context.Shell.CompleteSubmittedUnlockAsync(result));
        Assert.False(context.Shell.IsSignedIn);
        Assert.False(context.Vault.IsVaultUnlocked);
        Assert.Equal(AppFlowState.Unlock, context.Shell.FlowState);
    }

    [Fact]
    public async Task An_expired_submission_cannot_publish_when_the_dialog_accepts_late()
    {
        using var context = new Context();
        await context.Shell.LogoutCommand.ExecuteAsync(null);
        var result = await context.Shell.SubmitUnlockAsync(Context.Password, context.Totp.GetCurrentCode(context.Secret).Code);
        context.Now = context.Vault.VaultExpiresAt!.Value;

        Assert.False(await context.Shell.CompleteSubmittedUnlockAsync(result));
        Assert.False(context.Shell.IsSignedIn);
        Assert.False(context.Vault.IsVaultUnlocked);
        Assert.Equal(AppFlowState.Unlock, context.Shell.FlowState);
    }

    [Fact]
    public async Task Recovery_dialog_transitions_publish_after_acceptance_and_reject_reused_passwords_early()
    {
        using var context = new Context();
        await context.Shell.LogoutCommand.ExecuteAsync(null);
        context.Shell.BeginRecoveryKeyReset();
        await context.Shell.ValidateRecoveryKeyAsync(context.RecoveryKey);
        Assert.Equal(AppFlowState.RecoveryKeyValidation, context.Shell.FlowState);
        Assert.Equal(AppFlowState.RecoveryMasterPassword, context.Flow.FlowState);
        context.Shell.RefreshFlowState();
        var originalConfig = File.ReadAllBytes(context.Vault.ConfigPath);

        await Assert.ThrowsAsync<ArgumentException>(() => context.Shell.PrepareRecoveryKeyResetAsync(Context.Password, Context.Password));
        Assert.Equal(AppFlowState.RecoveryMasterPassword, context.Flow.FlowState);
        Assert.Equal(originalConfig, File.ReadAllBytes(context.Vault.ConfigPath));
        await context.Shell.PrepareRecoveryKeyResetAsync(Context.ReplacementPassword, Context.ReplacementPassword);
        Assert.Equal(AppFlowState.RecoveryMasterPassword, context.Shell.FlowState);
        Assert.Equal(AppFlowState.RecoveryKeySave, context.Flow.FlowState);
        context.Shell.RefreshFlowState();
        context.Shell.ConfirmRecoveryKeySaved(true);
        var setup = context.Flow.CreateAuthenticatorSetup();
        await context.Shell.ResetWithRecoveryKeyAsync(new RecoveryKeyResetRequest(context.RecoveryKey, Context.ReplacementPassword,
            RecoveryKeyService.Generate(), true, setup.SecretBase32, context.Totp.GetCurrentCode(setup.SecretBase32).Code));
        Assert.Equal(AppFlowState.RecoveryAuthenticator, context.Shell.FlowState);
        Assert.Equal(AppFlowState.Unlock, context.Flow.FlowState);
        Assert.False(context.Vault.IsVaultUnlocked);
        await context.Shell.LockCommand.ExecuteAsync(null);
        Assert.Equal(AppFlowState.Unlock, context.Shell.FlowState);
    }

    [Fact]
    public async Task Empty_sign_in_password_reports_the_required_field_inline()
    {
        using var context = new Context();
        await context.Shell.LogoutCommand.ExecuteAsync(null);
        Assert.False(await context.Shell.ValidateMasterPasswordAsync(string.Empty));
        Assert.Equal("Enter your Master Password.", context.Shell.MasterPasswordError);
        Assert.False(context.Shell.IsStatusOpen);
        Assert.False(context.Vault.IsVaultUnlocked);
    }

    [Fact]
    public async Task Locked_settings_require_unlock_to_enable_browser_integration_but_allow_turning_it_off()
    {
        using var context = new Context();
        await context.Shell.LockTableAsync();
        Assert.False(context.Shell.Settings.CanChangeBrowserIntegration);
        Assert.Equal("Unlock the vault before enabling browser integration.", context.Shell.Settings.BrowserIntegrationDescription);
        context.Dialogs.ActionPassword = Context.Password;
        Assert.True(await context.Shell.UnlockTableAsync());
        Assert.True(context.Shell.Settings.CanChangeBrowserIntegration);
        Assert.False(context.Shell.Settings.BrowserIntegrationEnabled);
        context.Shell.Settings.BrowserIntegrationEnabled = true;
        await context.Shell.LockTableAsync();
        Assert.True(context.Shell.Settings.CanChangeBrowserIntegration);
        context.Shell.Settings.BrowserIntegrationEnabled = false;
        Assert.False(context.Shell.Settings.CanChangeBrowserIntegration);
    }

    [Fact]
    public async Task Authentication_password_failure_is_inline_and_backup_retry_invalidates_the_previous_preview()
    {
        using var context = new Context();
        await context.Shell.LogoutCommand.ExecuteAsync(null);
        Assert.False(await context.Shell.ValidateMasterPasswordAsync("wrong"));
        Assert.Contains("Master Password is incorrect", context.Shell.MasterPasswordError, StringComparison.Ordinal);
        Assert.False(context.Shell.IsStatusOpen);
        context.Shell.BeginRecovery();
        context.Shell.RecoveryPath = Path.Combine(context.Directory, "recovery-backup.json");
        File.WriteAllText(context.Shell.RecoveryPath, new VaultBackupService().CreateBackup([], Context.Password, context.Now));
        await context.Shell.InspectRecoveryAsync(Context.Password);
        Assert.NotEmpty(context.Shell.RecoverySummary);

        await context.Shell.InspectRecoveryAsync("a wrong backup password");

        Assert.Empty(context.Shell.RecoverySummary);
        Assert.Contains("backup password is incorrect", context.Shell.RecoveryPasswordError, StringComparison.Ordinal);
        Assert.False(context.Shell.IsStatusOpen);
        context.Shell.ContinueRecovery();
        Assert.Equal(AppFlowState.Recover, context.Shell.FlowState);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Recovery_cancelled_after_staged_verification_cannot_commit_credentials(bool cancelWizard)
    {
        using var cancellation = new CancellationTokenSource();
        AppFlowCoordinator? activeFlow = null;
        var armed = false;
        using var context = new Context(stateWriteCheckpoint: phase =>
        {
            if (!armed || phase != "verified") return;
            if (cancelWizard) activeFlow!.CancelRecoveryKeyReset();
            else cancellation.Cancel();
        });
        activeFlow = context.Flow;
        await context.Shell.LogoutCommand.ExecuteAsync(null);
        context.Flow.BeginRecoveryKeyReset();
        await context.Flow.ValidateRecoveryKeyAsync(context.RecoveryKey);
        await context.Flow.PrepareRecoveryKeyResetAsync(Context.ReplacementPassword, Context.ReplacementPassword);
        context.Flow.ConfirmRecoveryKeySaved(true);
        var setup = context.Flow.CreateAuthenticatorSetup();
        var request = new RecoveryKeyResetRequest(context.RecoveryKey, Context.ReplacementPassword,
            RecoveryKeyService.Generate(), true, setup.SecretBase32, context.Totp.GetCurrentCode(setup.SecretBase32).Code);
        var config = File.ReadAllBytes(context.Vault.ConfigPath);
        var payload = File.ReadAllBytes(context.Vault.VaultPath);
        armed = true;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => context.Flow.ResetWithRecoveryKeyAsync(request, cancellation.Token));

        Assert.Equal(config, File.ReadAllBytes(context.Vault.ConfigPath));
        Assert.Equal(payload, File.ReadAllBytes(context.Vault.VaultPath));
        Assert.False(context.Flow.IsSignedIn);
        Assert.False(context.Vault.IsVaultUnlocked);
        Assert.Equal(cancelWizard ? AppFlowState.Unlock : AppFlowState.RecoveryAuthenticator, context.Flow.FlowState);
    }

    [Fact]
    public async Task Recovery_requires_each_step_and_never_opens_the_workspace()
    {
        using var context = new Context();
        await context.Flow.LogoutAsync();
        var config = File.ReadAllBytes(context.Vault.ConfigPath);
        var payload = File.ReadAllBytes(context.Vault.VaultPath);
        var setup = context.Flow.CreateAuthenticatorSetup();
        var request = new RecoveryKeyResetRequest(context.RecoveryKey, Context.ReplacementPassword,
            RecoveryKeyService.Generate(), true, setup.SecretBase32, "");

        await Assert.ThrowsAsync<InvalidOperationException>(() => context.Flow.ResetWithRecoveryKeyAsync(request));
        context.Flow.BeginRecoveryKeyReset();
        Assert.Equal(AppFlowState.RecoveryKeyValidation, context.Flow.FlowState);
        Assert.Throws<InvalidOperationException>(() => context.Flow.PrepareRecoveryKeyReset(Context.ReplacementPassword, Context.ReplacementPassword));
        await Assert.ThrowsAnyAsync<CryptographicException>(() => context.Flow.ValidateRecoveryKeyAsync(RecoveryKeyService.Generate()));
        Assert.Equal(AppFlowState.RecoveryKeyValidation, context.Flow.FlowState);
        await context.Flow.ValidateRecoveryKeyAsync(context.RecoveryKey);
        Assert.Equal(AppFlowState.RecoveryMasterPassword, context.Flow.FlowState);
        await Assert.ThrowsAsync<OperationCanceledException>(() => context.Flow.GetListItemsAsync());
        Assert.False(context.Flow.IsSignedIn);
        Assert.Throws<ArgumentException>(() => context.Flow.PrepareRecoveryKeyReset(Context.ReplacementPassword, "mismatch"));
        Assert.Equal(AppFlowState.RecoveryMasterPassword, context.Flow.FlowState);
        context.Flow.PrepareRecoveryKeyReset(Context.ReplacementPassword, Context.ReplacementPassword);
        Assert.Equal(AppFlowState.RecoveryKeySave, context.Flow.FlowState);
        Assert.Throws<InvalidOperationException>(() => context.Flow.ConfirmRecoveryKeySaved(false));
        await Assert.ThrowsAsync<InvalidOperationException>(() => context.Flow.ResetWithRecoveryKeyAsync(request));
        context.Flow.ConfirmRecoveryKeySaved(true);
        Assert.Equal(AppFlowState.RecoveryAuthenticator, context.Flow.FlowState);
        await Assert.ThrowsAsync<AuthenticatorVerificationException>(() => context.Flow.ResetWithRecoveryKeyAsync(request));
        Assert.Equal(config, File.ReadAllBytes(context.Vault.ConfigPath));
        Assert.Equal(payload, File.ReadAllBytes(context.Vault.VaultPath));
        context.Flow.CancelRecoveryKeyReset();
        Assert.Equal(AppFlowState.Unlock, context.Flow.FlowState);
        context.Flow.BeginRecoveryKeyReset();
        await context.Flow.ValidateRecoveryKeyAsync(context.RecoveryKey);
        context.Flow.PrepareRecoveryKeyReset(Context.ReplacementPassword, Context.ReplacementPassword);
        context.Flow.ConfirmRecoveryKeySaved(true);
        await context.Flow.ResetWithRecoveryKeyAsync(request with { TotpConfirmationCode = context.Totp.GetCurrentCode(setup.SecretBase32).Code });
        Assert.Equal(AppFlowState.Unlock, context.Flow.FlowState);
        Assert.False(context.Flow.IsSignedIn);
        Assert.False(context.Flow.IsVaultSessionActive);
        Assert.Equal(payload, File.ReadAllBytes(context.Vault.VaultPath));
        Assert.False((await context.Flow.UnlockAsync(Context.ReplacementPassword, "")).Success);
        Assert.True((await context.Flow.UnlockAsync(Context.ReplacementPassword, context.Totp.GetCurrentCode(setup.SecretBase32).Code)).Success);
    }

    [Fact]
    public async Task Cancelled_recovery_validation_cannot_advance_a_new_wizard()
    {
        using var context = new Context();
        context.Vault.ClearSession();
        var runner = new HoldFirstResultRunner();
        var flow = new AppFlowCoordinator(context.Vault, runner, context.Totp);
        flow.BeginRecoveryKeyReset();
        var validation = flow.ValidateRecoveryKeyAsync(context.RecoveryKey);
        await runner.Completed.Task;
        flow.CancelRecoveryKeyReset();
        flow.BeginRecoveryKeyReset();
        runner.Release.SetResult();
        await Assert.ThrowsAsync<OperationCanceledException>(() => validation);
        Assert.Equal(AppFlowState.RecoveryKeyValidation, flow.FlowState);
        Assert.False(flow.IsSignedIn);
    }

    [Fact]
    public async Task V3_enrollment_withholds_workspace_until_key_confirmation_and_cancels_on_expiry()
    {
        using var context = new Context();
        var storage = new VaultStorageService(context.Directory);
        var config = storage.LoadConfig();
        config.Version = 3;
        config.RecoveryKeySlot = null;
        storage.SaveConfig(config);
        context.Vault.ClearSession();
        var payload = File.ReadAllBytes(context.Vault.VaultPath);
        var flow = new AppFlowCoordinator(context.Vault, context.Runner, context.Totp);
        Assert.True((await flow.UnlockAsync(Context.Password, context.Totp.GetCurrentCode(context.Secret).Code)).Success);
        Assert.Equal(AppFlowState.SaveRecoveryKey, flow.FlowState);
        Assert.True(flow.IsVaultSessionActive);
        await Assert.ThrowsAsync<OperationCanceledException>(() => flow.GetListItemsAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => flow.SaveRecoveryKeyAsync(Context.Password, RecoveryKeyService.Generate(), false));
        Assert.Equal(AppFlowState.SaveRecoveryKey, flow.FlowState);
        await flow.SaveRecoveryKeyAsync(Context.Password, RecoveryKeyService.Generate(), true);
        Assert.Equal(AppFlowState.Unlocked, flow.FlowState);
        Assert.Equal(payload, File.ReadAllBytes(context.Vault.VaultPath));

        await flow.LockAsync();
        Assert.True((await flow.UnlockAsync(Context.Password, "")).Success);
        var before = File.ReadAllBytes(context.Vault.ConfigPath);
        context.Now = context.Now.AddMinutes(1);
        await Assert.ThrowsAsync<OperationCanceledException>(() => flow.SaveRecoveryKeyAsync(Context.Password, RecoveryKeyService.Generate(), true));
        Assert.Equal(before, File.ReadAllBytes(context.Vault.ConfigPath));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Expiry_discards_completed_reads_and_unlocks_before_their_results_are_delivered(bool unlock)
    {
        using var context = new Context();
        if (unlock) context.Vault.LockVault();
        var runner = new HoldFirstResultRunner();
        var flow = new AppFlowCoordinator(context.Vault, runner, context.Totp);
        if (unlock)
        {
            var operation = flow.UnlockAsync(Context.Password, "");
            await runner.Completed.Task;
            context.Now = context.Now.AddHours(5);
            runner.Release.SetResult();
            Assert.False((await operation).Success);
            Assert.Equal(AppFlowState.Unlock, flow.FlowState);
        }
        else
        {
            var operation = flow.GetListItemsAsync();
            await runner.Completed.Task;
            context.Now = context.Now.AddMinutes(1);
            runner.Release.SetResult();
            await Assert.ThrowsAsync<OperationCanceledException>(() => operation);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Duplicate_save_keeps_the_group_uses_a_new_id_without_history_and_move_trash_restore_preserve_data(bool grouped)
    {
        using var context = new Context();
        var group = context.Vault.AddGroup("Destination");
        var sourceGroupId = grouped ? context.Vault.AddGroup("Original").Id : (Guid?)null;
        var source = new VaultItem { Title = "Source", Username = "user", Password = "first password", RecoveryCodes = ["account-code-123", "account-code-456"], Notes = "notes", HideNotes = true, GroupId = sourceGroupId };
        source.Id = context.Vault.AddItem(source).Id;
        source.Password = "second password";
        context.Vault.UpdateItem(source);
        await context.Shell.Vault.RefreshAsync();
        var editorSource = await context.Shell.GetItemForEditingAsync(source.Id);
        Assert.NotNull(editorSource);
        Assert.Equal(sourceGroupId, editorSource.GroupId);
        var input = new VaultItemEditorInput(null, editorSource.Title + " (copy)", editorSource.Username,
            editorSource.Password, string.Join('\n', editorSource.RecoveryCodes), editorSource.TotpSecretBase32,
            editorSource.Url, editorSource.Notes, editorSource.GroupId,
            editorSource.IsFavorite, editorSource.HideUrl, editorSource.HideNotes);
        Assert.Single(context.Vault.GetItems()); // Opening duplicate data does not create an item.
        Assert.DoesNotContain(editorSource.Password, input.ToString());
        Assert.True(await context.Shell.SaveItemAsync(input));
        var duplicate = context.Vault.GetItems().Single(item => item.Title == "Source (copy)");
        Assert.NotEqual(source.Id, duplicate.Id);
        Assert.Equal(sourceGroupId, duplicate.GroupId);
        Assert.Empty(context.Vault.GetPasswordHistory(duplicate.Id, ""));
        Assert.Single(context.Vault.GetPasswordHistory(source.Id, ""));
        await context.Shell.MoveItemToGroupAsync(source.Id, group.Id);
        var moved = context.Vault.GetItemForEditing(source.Id, "");
        Assert.Equal(group.Id, moved.GroupId);
        Assert.Equal("second password", moved.Password);
        Assert.Equal(["account-code-123", "account-code-456"], moved.RecoveryCodes);
        Assert.Equal("notes", moved.Notes);
        Assert.Single(moved.PasswordHistory);
        await context.Shell.ViewPasswordHistoryAsync(source.Id);
        Assert.Contains("first password", Assert.Single(context.Dialogs.Secrets));
        await context.Shell.DeleteItemAsync(source.Id);
        Assert.Contains(context.Vault.GetDeletedItems(), item => item.Id == source.Id);
        await context.Shell.Trash.LoadAsync();
        context.Shell.Trash.SelectedItem = Assert.Single(context.Shell.Trash.Items);
        context.Dialogs.Confirmed = false;
        await context.Shell.Trash.RestoreSelectedAsync();
        Assert.Equal(source.Id, Assert.Single(context.Vault.GetDeletedItems()).Id);
        Assert.Contains("Restore item", context.Dialogs.ConfirmationTitles);
        context.Dialogs.Confirmed = true;
        await context.Shell.Trash.RestoreSelectedAsync();
        var restored = context.Vault.GetItemForEditing(source.Id, "");
        Assert.Equal(group.Id, restored.GroupId);
        Assert.Single(restored.PasswordHistory);
        Assert.False(restored.IsDeleted);
        await context.Shell.DeleteItemAsync(source.Id);
        await context.Shell.Trash.LoadAsync();
        context.Shell.Trash.SelectedItem = Assert.Single(context.Shell.Trash.Items);
        context.Dialogs.Confirmed = false;
        await context.Shell.Trash.PermanentlyDeleteSelectedAsync();
        Assert.Single(context.Vault.GetDeletedItems());
        context.Dialogs.Confirmed = true;
        await context.Shell.Trash.PermanentlyDeleteSelectedAsync();
        Assert.Empty(context.Vault.GetDeletedItems());
        Assert.Contains("Delete permanently", context.Dialogs.ConfirmationTitles);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Overlapping_item_saves_add_one_record_and_release_busy_state_after_completion_or_lock(bool lockBeforeCompletion)
    {
        var runner = new HoldFirstResultRunner();
        using var context = new Context(runner);
        var input = new VaultItemEditorInput(null, "First item", "user", "saved password", "", "", "", "", null, false, false, false);
        var saving = context.Shell.SaveItemAsync(input);
        await runner.Completed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(context.Shell.IsSavingItem);
        Assert.False(await context.Shell.SaveItemAsync(input));
        Assert.Single(context.Vault.GetItems());
        if (lockBeforeCompletion) await context.Shell.LockCommand.ExecuteAsync(null);
        runner.Release.SetResult();
        Assert.Equal(!lockBeforeCompletion, await saving);
        Assert.False(context.Shell.IsSavingItem);

        if (lockBeforeCompletion) await context.Shell.UnlockAsync(Context.Password, "");
        Assert.Single(context.Vault.GetItems());
        Assert.False(await context.Shell.SaveItemAsync(input with { Title = "" }));
        Assert.False(context.Shell.IsSavingItem);
        Assert.Single(context.Vault.GetItems());
        Assert.True(await context.Shell.SaveItemAsync(input with { Title = "Second item" }));
        Assert.False(context.Shell.IsSavingItem);
        Assert.Equal(2, context.Vault.GetItems().Count);
    }

    [Fact]
    public async Task Permanent_delete_confirmation_from_a_previous_unlock_is_discarded()
    {
        using var context = new Context();
        var item = context.Vault.AddItem(new VaultItem { Title = "Trashed", Password = "password" });
        context.Vault.DeleteItem(item.Id);
        await context.Shell.Trash.LoadAsync();
        context.Shell.Trash.SelectedItem = Assert.Single(context.Shell.Trash.Items);
        context.Dialogs.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var deletion = context.Shell.Trash.PermanentlyDeleteSelectedAsync();
        await context.Shell.LockCommand.ExecuteAsync(null);
        await context.Shell.UnlockAsync(Context.Password, "");
        context.Dialogs.Pending.SetResult(true);
        await deletion;
        Assert.Single(context.Vault.GetDeletedItems());
        Assert.False(context.Shell.Trash.IsErrorOpen);
    }

    [Fact]
    public async Task ReplacingVaultWhileLockedEndsSessionEvenWithSamePassword()
    {
        using var first = new Context();
        using var second = new Context();
        await first.Flow.LockAsync();
        foreach (var file in new[] { ".config", ".storage" })
            File.Copy(Path.Combine(second.Directory, file), Path.Combine(first.Directory, file), true);
        Assert.False((await first.Flow.UnlockAsync(Context.Password, "")).Success);
        Assert.False(first.Flow.IsSignedIn);
    }

    private sealed class Context : IDisposable
    {
        public const string Password = "correct horse battery staple";
        public const string ReplacementPassword = "a replacement strong master password";
        public string Directory { get; } = Path.Combine(Path.GetTempPath(), "PasswordTool.Presentation.Tests", Guid.NewGuid().ToString("N"));
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public TotpService Totp { get; } = new();
        public string Secret { get; }
        public string Code => Totp.GetCurrentCode(Secret).Code;
        public string RecoveryKey { get; } = RecoveryKeyService.Generate();
        public VaultOperationRunner Runner { get; } = new();
        public Dialogs Dialogs { get; } = new();
        public VaultService Vault { get; }
        public AppFlowCoordinator Flow { get; }
        public ShellViewModel Shell { get; }

        public Context(IVaultOperationRunner? operationRunner = null, ISensitiveClipboardService? clipboard = null,
            Action<string>? stateWriteCheckpoint = null, IWindowsHelloProvider? helloProvider = null)
        {
            Secret = Totp.GenerateSecret();
            Vault = new(new VaultStorageService(Directory, stateWriteCheckpoint), new EncryptionService(), Totp, utcNow: () => Now);
            Vault.InitializeNewVault(Password, Secret, Totp.GetCurrentCode(Secret).Code, RecoveryKey, true);
            Flow = new(Vault, operationRunner ?? Runner, Totp, helloProvider: helloProvider);
            var workspace = new VaultWorkspaceViewModel(Flow);
            var picker = new Picker();
            var mapper = new UserErrorMapper();
            Shell = new(Flow, workspace, null!, new SettingsViewModel(Flow, mapper),
                new BackupViewModel(Flow, picker, mapper, workspace), new SecurityCheckViewModel(Flow, mapper),
                new TrashViewModel(Flow, Dialogs, mapper, workspace), new NavigationService(), clipboard ?? new Clipboard(), picker, mapper, Dialogs);
        }

        public void Dispose()
        {
            Vault.Dispose();
            Runner.Dispose();
            if (System.IO.Directory.Exists(Directory)) System.IO.Directory.Delete(Directory, true);
        }
    }

    private sealed class HoldFirstResultRunner(bool holdImmediately = true, bool ignoreCancellationAfterRead = false) : IVaultOperationRunner
    {
        private int first = holdImmediately ? 1 : 0;
        public void HoldNextResult() => Interlocked.Exchange(ref first, 1);
        public TaskCompletionSource Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<T> RunAsync<T>(Func<T> operation, CancellationToken cancellationToken = default)
        {
            var result = operation();
            if (Interlocked.Exchange(ref first, 0) == 1)
            {
                Completed.SetResult();
                await Release.Task.WaitAsync(ignoreCancellationAfterRead ? CancellationToken.None : cancellationToken);
            }
            return result;
        }
        public Task RunAsync(Action operation, CancellationToken cancellationToken = default) =>
            RunAsync(() => { operation(); return true; }, cancellationToken);
    }

    private sealed class Dialogs : IUserDialogService
    {
        public string? ActionPassword { get; set; }
        public TaskCompletionSource<string?>? PendingPassword { get; set; }
        public int PasswordPrompts { get; private set; }
        public Task<string?> PromptMasterPasswordAsync(CancellationToken cancellationToken = default)
        {
            PasswordPrompts++;
            return PendingPassword?.Task ?? Task.FromResult(ActionPassword);
        }
        public bool Confirmed { get; set; } = true;
        public TaskCompletionSource<bool>? Pending { get; set; }
        public List<string> Secrets { get; } = [];
        public List<string> ConfirmationTitles { get; } = [];
        public Task<bool> ConfirmAsync(string title, string message, string confirmText, CancellationToken cancellationToken = default)
        {
            ConfirmationTitles.Add(title);
            return Pending?.Task ?? Task.FromResult(Confirmed);
        }
        public Task ShowSecretAsync(string title, string value, bool multiline, CancellationToken cancellationToken = default) { Secrets.Add(value); return Task.CompletedTask; }
        public Task<(string Confirmation, string TotpCode)?> ConfirmGroupDeletionAsync(string groupName, CancellationToken cancellationToken = default) => Task.FromResult<(string, string)?>(null);
        public Task ShowErrorAsync(string title, string message, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<string?> PromptTotpAsync(string title, string message, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task<string?> PromptBackupPassphraseAsync(string title, string message, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    }

    private sealed class Clipboard : ISensitiveClipboardService
    {
        public Task CopyAsync(string value, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ClearOwnedValueAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class DeferredClipboard : ISensitiveClipboardService
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Writes { get; private set; }
        public string? Value { get; private set; }
        public Task CopyAsync(string value, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Manual secrets must use the guarded clipboard overload.");
        public async Task CopyAsync(string value, Func<bool> canCopy, CancellationToken cancellationToken = default, bool clearAutomatically = true)
        {
            Entered.SetResult();
            await Release.Task.WaitAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!canCopy()) throw new OperationCanceledException();
            Value = value;
            Writes++;
        }
        public Task ClearOwnedValueAsync(CancellationToken cancellationToken = default) { Value = null; return Task.CompletedTask; }
    }

    private sealed class Picker : IFilePickerService
    {
        public Task<string?> PickOpenPathAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task<string?> PickSavePathAsync(string suggestedFileName, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    }
}
