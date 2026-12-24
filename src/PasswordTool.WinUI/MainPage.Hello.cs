using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using PasswordTool.Presentation;
using Windows.Security.Credentials.UI;

namespace PasswordTool_WinUI;

public sealed partial class MainPage
{
    private bool helloUnlockPending;

    private static string StandardProtectionMessage()
    {
#if DEBUG
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PASSWORDTOOL_UI_TEST_DIRECTORY")))
            return "Standard protection is active. TPM is disabled for this test profile. Start a separate test profile with -WithTpm to try device protection.";
#elif !YOURSAFE_TPM_VERIFIED
        return "Standard protection is active. This build does not include TPM protection.";
#endif
        return "Standard protection is active. YourSafe could not access a compatible TPM. Check Security processor in Windows Security.";
    }

    private bool syncingHello;
    private bool? displayedHello;
    private bool editingHello;

    private async void HelloSwitch_Toggled(object sender, RoutedEventArgs args)
    {
        if (syncingHello || HelloOptions == null) return;
        SetHelloMessage("");
        editingHello = HelloSwitch.IsOn;
        HelloOptions.Visibility = BoolToVisibility(editingHello);
        if (editingHello || !ViewModel.HelloEnabled) return;
        HelloSwitch.IsEnabled = false;
        try { await App.Services.GetRequiredService<AppFlowCoordinator>().DisableHelloAsync(); }
        catch (Exception) { SetHelloMessage("Could not finish removing Windows Hello access. Check your settings."); }
        finally
        {
            displayedHello = null;
            UpdateHelloControls();
        }
    }

    private int helloIntervalDays = 7;

    private void HelloInterval_Click(object sender, RoutedEventArgs args)
    {
        if (sender is Microsoft.UI.Xaml.Controls.RadioButton item && int.TryParse(item.Tag as string, out var days))
        {
            SelectHelloInterval(days);
            HelloInterval.Flyout.Hide();
        }
    }

    private void SelectHelloInterval(int days)
    {
        if (HelloInterval.Flyout is not Microsoft.UI.Xaml.Controls.Flyout { Content: Microsoft.UI.Xaml.Controls.StackPanel choices }) return;
        foreach (var entry in choices.Children)
        {
            if (entry is not Microsoft.UI.Xaml.Controls.RadioButton item ||
                !int.TryParse(item.Tag as string, out var value) || value != days) continue;
            item.IsChecked = true;
            HelloInterval.Content = item.Content;
            helloIntervalDays = days;
            return;
        }
    }

    private void HelloScopeChanged(object sender, RoutedEventArgs args)
    {
        if (HelloSchedule != null)
            HelloSchedule.Visibility = BoolToVisibility(HelloPersistent.IsChecked == true);
    }

    private void UpdateHelloControls()
    {
        var enabled = ViewModel.HelloEnabled;
        HelloSettingsCard.Visibility = BoolToVisibility(App.Services.GetRequiredService<AppFlowCoordinator>().HelloAvailable);
        var deviceFlow = App.Services.GetRequiredService<AppFlowCoordinator>();
        if (ViewModel.IsCurrentNormalUnlock(ViewModel.LifecycleVersion))
        {
            var protectedVault = deviceFlow.DeviceProtected;
            DeviceStatus.Text = protectedVault
                ? "TPM protection is on. This vault is bound to this PC. Keep your Recovery Key in a safe place."
                : deviceFlow.DeviceAvailable
                    ? "Standard protection is active. Enable TPM protection to bind this vault to this PC."
                    : StandardProtectionMessage();
            DeviceEnable.Visibility = BoolToVisibility(!protectedVault && deviceFlow.DeviceAvailable);
        }
        else DeviceEnable.Visibility = Visibility.Collapsed;
        HelloUnlockButton.Visibility = BoolToVisibility(enabled && ViewModel.FlowState == AppFlowState.Unlock);
        HelloTableUnlockButton.Visibility = BoolToVisibility(enabled && ViewModel.IsTableLocked);
        HelloUnlockButton.IsEnabled = HelloTableUnlockButton.IsEnabled = !helloUnlockPending;
        HelloPersistent.Visibility = BoolToVisibility(deviceFlow.DeviceHelloAvailable);
        var busy = settingsSecurityDialog != null || ViewModel.Settings.IsBusy;
        HelloSwitch.IsEnabled = !busy && (enabled || ViewModel.IsCurrentNormalUnlock(ViewModel.LifecycleVersion));
        if (displayedHello != enabled || !ViewModel.IsVaultSessionActive)
        {
            syncingHello = true;
            displayedHello = enabled;
            editingHello = false;
            HelloSwitch.IsOn = enabled;
            HelloOptions.Visibility = BoolToVisibility(enabled);
            if (deviceFlow.HelloDays is int days)
            {
                HelloPersistent.IsChecked = true;
                SelectHelloInterval(days);
            }
            else HelloTemporary.IsChecked = true;
            syncingHello = false;
        }
        HelloTemporary.IsEnabled = HelloPersistent.IsEnabled = HelloInterval.IsEnabled = !busy && !enabled;
        HelloSettingsButton.Visibility = BoolToVisibility(!enabled);
        HelloSettingsButton.IsEnabled = !busy && editingHello && HelloSwitch.IsOn;
    }

    private void SetHelloMessage(string message)
    {
        HelloSettingsMessage.Text = message;
        HelloSettingsMessage.Visibility = BoolToVisibility(message.Length > 0);
    }

    private async void HelloSettings_Click(object sender, RoutedEventArgs args)
    {
        if (!editingHello || !HelloSwitch.IsOn || settingsSecurityDialog is not null || ViewModel.Settings.IsBusy) return;
        var flow = App.Services.GetRequiredService<AppFlowCoordinator>();
        var version = ViewModel.LifecycleVersion;
        if (!IsCurrentSettings(version)) return;
        using var request = settingsSecurityDialog = new CancellationTokenSource();
        UpdateHelloControls();
        SetHelloMessage(string.Empty);
        try
        {
            if (flow.HelloEnabled) return;
            int? days = HelloPersistent.IsChecked == true ? helloIntervalDays : null;
            var availability = await UserConsentVerifier.CheckAvailabilityAsync();
            if (request.IsCancellationRequested || !IsCurrentSettings(version)) return;
            if (availability != UserConsentVerifierAvailability.Available)
            {
                SetHelloMessage("Check Windows Hello in Windows sign-in options and try again.");
                return;
            }

            var password = await dialogs.PromptMasterPasswordAsync("Enable Windows Hello", "Continue", request.Token,
                days == null ? "Confirm your Master Password to allow Windows Hello for this session." : "Anyone with your Windows PIN can use Hello. A new session still requires an Authenticator code. Signing out removes access.");
            if (password is null || request.IsCancellationRequested || !IsCurrentSettings(version)) return;
            var otp = await dialogs.PromptTotpAsync("Verify Authenticator",
                "Enter the 6-digit code from your current Authenticator.", request.Token);
            if (otp is null || request.IsCancellationRequested || !IsCurrentSettings(version)) return;
            var enabling = flow.EnableHelloAsync(password, otp, request.Token, days);
            password = otp = null;
            if (!await enabling && !request.IsCancellationRequested && IsCurrentSettings(version))
                SetHelloMessage("Could not enable Windows Hello. Check your Master Password and Authenticator code.");
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (!request.IsCancellationRequested && IsCurrentSettings(version))
                SetHelloMessage("Windows Hello or the required TPM protection is unavailable. Use your Master Password.");
        }
        finally
        {
            settingsSecurityDialog = null;
            UpdateHelloControls();
        }
    }

    private async void HelloUnlock_Click(object sender, RoutedEventArgs args)
    {
        if (helloUnlockPending || !ViewModel.HelloEnabled || !UnlockButton.IsEnabled || !VaultLockButton.IsEnabled) return;
        helloUnlockPending = true;
        UpdateHelloControls();
        MasterPasswordInput.Password = string.Empty;
        var version = ViewModel.LifecycleVersion;
        try
        {
            var otp = ViewModel.IsSignedIn ? "" : await dialogs.PromptTotpAsync("Verify Authenticator",
                "Enter your 6-digit Authenticator code to start a new session.", CancellationToken.None);
            if (otp == null || version != ViewModel.LifecycleVersion) return;
            var unlocking = ViewModel.UnlockWithHelloAsync(otp: otp);
            version = ViewModel.LifecycleVersion;
            if (await unlocking) return;
        }
        catch (OperationCanceledException) { return; }
        catch (Exception) { /* Avoid exposing native error details. */ }
        finally
        {
            helloUnlockPending = false;
            UpdateHelloControls();
        }

        if (version != ViewModel.LifecycleVersion || ViewModel.IsVaultSessionActive) return;
        if (!ViewModel.HelloEnabled) ApplyShellState();
        try { await dialogs.ShowErrorAsync("Unable to unlock", "Windows Hello could not unlock this vault. Use your Master Password."); }
        catch (OperationCanceledException) { }
    }
}
