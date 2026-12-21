using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using PasswordTool.Presentation;
using Windows.Security.Credentials.UI;

namespace PasswordTool_WinUI;

public sealed partial class MainPage
{
    private bool helloUnlockPending;

    private void UpdateHelloControls()
    {
        var enabled = ViewModel.HelloEnabled;
        HelloSettingsCard.Visibility = BoolToVisibility(App.Services.GetRequiredService<AppFlowCoordinator>().HelloAvailable);
        var deviceFlow = App.Services.GetRequiredService<AppFlowCoordinator>();
        if (ViewModel.IsCurrentNormalUnlock(ViewModel.LifecycleVersion))
        {
            var protectedVault = deviceFlow.DeviceProtected;
            DeviceStatus.Text = protectedVault ? "TPM device protection enabled" :
                deviceFlow.DeviceAvailable ? "Standard protection. Enable TPM to bind this vault to this device." :
                "Standard protection. TPM protection is unavailable in this build or on this device.";
            DeviceEnable.Visibility = BoolToVisibility(!protectedVault && deviceFlow.DeviceAvailable);
        }
        else DeviceEnable.Visibility = Visibility.Collapsed;
        HelloUnlockButton.Visibility = BoolToVisibility(enabled && ViewModel.FlowState == AppFlowState.Unlock);
        HelloTableUnlockButton.Visibility = BoolToVisibility(enabled && ViewModel.IsTableLocked);
        HelloUnlockButton.IsEnabled = HelloTableUnlockButton.IsEnabled = !helloUnlockPending;
        HelloSettingsButton.Content = enabled ? "Disable Windows Hello" : "Enable for this session";
        HelloSettingsButton.IsEnabled = settingsSecurityDialog is null && !ViewModel.Settings.IsBusy &&
            (enabled || ViewModel.IsCurrentNormalUnlock(ViewModel.LifecycleVersion));
    }

    private void SetHelloMessage(string message)
    {
        HelloSettingsMessage.Text = message;
        HelloSettingsMessage.Visibility = BoolToVisibility(message.Length > 0);
    }

    private async void HelloSettings_Click(object sender, RoutedEventArgs args)
    {
        if (settingsSecurityDialog is not null || ViewModel.Settings.IsBusy) return;
        var flow = App.Services.GetRequiredService<AppFlowCoordinator>();
        var version = ViewModel.LifecycleVersion;
        if (!IsCurrentSettings(version)) return;
        using var request = settingsSecurityDialog = new CancellationTokenSource();
        UpdateHelloControls();
        SetHelloMessage(string.Empty);
        try
        {
            if (flow.HelloEnabled)
            {
                await flow.DisableHelloAsync();
                return;
            }

            var availability = await UserConsentVerifier.CheckAvailabilityAsync();
            if (request.IsCancellationRequested || !IsCurrentSettings(version)) return;
            if (availability != UserConsentVerifierAvailability.Available)
            {
                SetHelloMessage("Check Windows Hello in Windows sign-in options and try again.");
                return;
            }

            var password = await dialogs.PromptMasterPasswordAsync("Enable Windows Hello", "Continue", request.Token,
                "Confirm your Master Password to allow Windows Hello for this session.");
            if (password is null || request.IsCancellationRequested || !IsCurrentSettings(version)) return;
            var otp = await dialogs.PromptTotpAsync("Verify Authenticator",
                "Enter the 6-digit code from your current Authenticator.", request.Token);
            if (otp is null || request.IsCancellationRequested || !IsCurrentSettings(version)) return;
            var enabling = flow.EnableHelloAsync(password, otp, request.Token);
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
            var unlocking = ViewModel.UnlockWithHelloAsync();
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

        if (version != ViewModel.LifecycleVersion || !ViewModel.IsSignedIn || ViewModel.IsVaultSessionActive) return;
        if (!ViewModel.HelloEnabled) ApplyShellState();
        try { await dialogs.ShowErrorAsync("Unable to unlock", "Windows Hello could not unlock this vault. Use your Master Password."); }
        catch (OperationCanceledException) { }
    }
}
