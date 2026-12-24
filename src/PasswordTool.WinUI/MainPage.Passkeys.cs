using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PasswordTool.Core.Services;
using PasswordTool.Presentation;

namespace PasswordTool_WinUI;

public sealed partial class MainPage
{
    private AppFlowCoordinator KeyFlow => App.Services.GetRequiredService<AppFlowCoordinator>();
    private CancellationTokenSource? keySignInRequest;
    private int keyRefresh;
    private PasskeyInfo? SelectedSignInKey => !ViewModel.IsSignedIn && KeySignInMethod.Visibility == Visibility.Visible
        ? (KeySignInMethod.SelectedItem as ComboBoxItem)?.Tag as PasskeyInfo : null;
    private PasskeyInfo? SelectedManagedKey => (ManagedKey.SelectedItem as ComboBoxItem)?.Tag as PasskeyInfo;

    private void InitializePasskeys()
    {
#if DEBUG || YOURSAFE_PASSKEYS_VERIFIED
#if DEBUG
        if (Environment.GetEnvironmentVariable("YOURSAFE_TEST_PASSKEYS") != "1" ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PASSWORDTOOL_UI_TEST_DIRECTORY"))) return;
#endif
        if (WindowsPasskeyProvider.Api == 0) return;
        var allowOffline = false;
#if DEBUG || YOURSAFE_OFFLINE_KEYS_VERIFIED
        allowOffline = true;
#endif
        KeyFlow.InitializePasskeys(new WindowsPasskeyProvider(App.WindowHandle), allowOffline);
#endif
    }

    private async void RefreshPasskeys(Guid? select = null)
    {
        if (!KeyFlow.PasskeysAvailable) return;
        var refresh = ++keyRefresh;
        var login = ViewModel.FlowState == AppFlowState.Unlock && !ViewModel.IsSignedIn;
        var settings = ViewModel.IsCurrentNormalUnlock(ViewModel.LifecycleVersion);
        KeySignInMethod.Visibility = KeyProtectionSummary.Visibility = Visibility.Collapsed;
        KeySettingsCard.Visibility = BoolToVisibility(settings);
        KeySignInMethod.Items.Clear();
        ManagedKey.Items.Clear();
        KeyLabel.Text = KeySettingsStatus.Text = KeyCapabilities.Text = KeyProtectionSummary.Text = string.Empty;
        ExternalKey.IsChecked = ReplaceCode.IsChecked = false;
        MasterPasswordInput.Visibility = Visibility.Visible;
        if (!login && !settings) return;
        try
        {
            var keys = await KeyFlow.ListPasskeysAsync();
            if (refresh != keyRefresh || !IsLoaded || (settings && !ViewModel.IsCurrentNormalUnlock(ViewModel.LifecycleVersion))) return;
            if (login && keys.Length > 0)
            {
                KeySignInMethod.Items.Add(new ComboBoxItem { Content = "Master Password and Authenticator" });
                foreach (var k in keys)
                    KeySignInMethod.Items.Add(new ComboBoxItem { Content = k.Name, Tag = k });
                KeySignInMethod.Visibility = Visibility.Visible;
                var preferred = Array.FindIndex(keys, k => k.Preferred);
                KeySignInMethod.SelectedIndex = MasterPasswordInput.Password.Length == 0 ? preferred + 1 : 0;
                if (MasterPasswordInput.Visibility == Visibility.Collapsed) UnlockButton.Focus(FocusState.Programmatic);
            }
            if (!settings) return;
            ManagedKey.Items.Add(new ComboBoxItem { Content = "Add a key" });
            foreach (var k in keys)
                ManagedKey.Items.Add(new ComboBoxItem { Content = k.Name + (k.Preferred ? " (preferred)" : ""), Tag = k });
            ManagedKey.SelectedIndex = Array.FindIndex(keys, k => k.Id == select) + 1;
            KeyProtectionSummary.Visibility = BoolToVisibility(keys.Length > 0);
            KeyProtectionSummary.Text = keys.Count(k => k.Offline) == 1
                ? "Only one key supports passwordless sign-in. Keep your password and Authenticator available."
                : keys.Length == 1 ? "One key registered. Keep your password and Authenticator available."
                : $"{keys.Length} keys registered. Test your spare key in Settings.";
        }
        catch (Exception)
        {
            if (refresh == keyRefresh && settings)
                KeySettingsStatus.Text = "Unable to read local keys. Your password and Authenticator still work.";
        }
    }

    private void KeySignInMethod_Changed(object sender, SelectionChangedEventArgs args)
    {
        if (ViewModel.IsSignedIn || ViewModel.FlowState != AppFlowState.Unlock) return;
        var key = SelectedSignInKey;
        var offline = key?.Offline == true && KeyFlow.OfflineAvailable;
        MasterPasswordInput.Visibility = InvertBoolToVisibility(offline);
        if (offline) MasterPasswordInput.Password = string.Empty;
        UnlockDescription.Text = key == null ? "Enter your Master Password, then verify your Authenticator code."
            : (offline ? "Verify your passkey." : "Enter your Master Password and verify your passkey.") +
              (key.ReplacesOtp ? "" : " An Authenticator code is also required.");
    }

    private void ManagedKey_Changed(object sender, SelectionChangedEventArgs args)
    {
        var key = SelectedManagedKey;
        NewKeyOptions.Visibility = BoolToVisibility(key == null);
        ExistingKeyOptions.Visibility = BoolToVisibility(key != null);
        KeyLabel.Text = key?.Name ?? "";
        KeySettingsStatus.Text = "";
        if (key == null)
        {
            KeyCapabilities.Text = "Verify the new key twice in Windows. Use a name you can recognize before sign-in.";
            return;
        }
        KeyCapabilities.Text = (key.External ? "External security key. " : "Windows passkey. ") +
            (key.ReplacesOtp ? "Replaces the sign-in code. " : "Authenticator code required. ") +
            (key.Offline && KeyFlow.OfflineAvailable ? "Passwordless enabled." :
                KeyFlow.OfflineAvailable ? "Master Password required." : "Passwordless unavailable in this build or on this PC.");
        KeyPreference.Content = key.Preferred ? "Prefer Master Password" : "Use by default";
        KeyPreference.Tag = key.Preferred ? "UsePassword" : "Prefer";
        KeyOtpPolicy.Content = key.ReplacesOtp ? "Require Authenticator code" : "Replace sign-in code with this key";
        KeyOtpPolicy.Tag = key.ReplacesOtp ? "RequireOtp" : "ReplaceOtp";
        KeyOffline.Visibility = BoolToVisibility(KeyFlow.OfflineAvailable || key.Offline);
        KeyOffline.Content = key.Offline ? "Require Master Password" : "Set up passwordless sign-in";
        KeyOffline.Tag = key.Offline ? "DisableOffline" : "EnableOffline";
    }

    private async void ManageKey_Click(object sender, RoutedEventArgs args)
    {
        var version = ViewModel.LifecycleVersion;
        if (!IsCurrentSettings(version) || settingsSecurityDialog != null || ViewModel.Settings.IsBusy ||
            sender is not Button { Tag: string action } button) return;
        var selected = SelectedManagedKey;
        var name = KeyLabel.Text.Trim();
        if ((action is "Rename" or "Register") && name.Length == 0)
        {
            KeySettingsStatus.Text = "Enter a name for this key.";
            KeyLabel.Focus(FocusState.Programmatic);
            return;
        }

        using var request = settingsSecurityDialog = new CancellationTokenSource();
        var token = request.Token;
        SetKeyActionsEnabled(false);
        KeySettingsStatus.Text = "";
        try
        {
            if (action == "Test" && selected != null)
            {
                if (selected.Offline && !KeyFlow.OfflineAvailable)
                {
                    KeySettingsStatus.Text = "This PC cannot verify the passwordless key. Use a compatible Windows build.";
                    return;
                }
                await KeyFlow.TestPasskeyAsync(selected.Id, token);
                if (IsCurrentSettings(version))
                    KeySettingsStatus.Text = selected.Offline
                        ? "Key verified against this vault. Restart behavior requires a separate check."
                        : "Key verified. Your sign-in settings are unchanged.";
                return;
            }
            var explanation = action switch
            {
                "Remove" => "This removes the key from this vault on this PC. The credential on the authenticator is not deleted.",
                "EnableOffline" => "Verify this key twice. Anyone who can use it and meet the sign-in requirements can open this vault without your Master Password.",
                "ReplaceOtp" => "Use this verified key instead of an Authenticator code for sign-in only.",
                _ => "Verify your Master Password and enter a fresh Authenticator code to change sign-in settings."
            };
            var password = await dialogs.PromptMasterPasswordAsync(button.Content.ToString()!, "Continue", token, explanation);
            if (password == null || !IsCurrentSettings(version)) return;
            var otp = await dialogs.PromptTotpAsync("Verify Authenticator", "Enter a new 6-digit code.", token);
            if (otp == null || !IsCurrentSettings(version)) return;
            if (action == "Register")
                await KeyFlow.AddPasskeyAsync(name, ExternalKey.IsChecked == true, ReplaceCode.IsChecked == true, password, otp, token);
            else if (selected != null)
                await KeyFlow.ChangePasskeyAsync(selected.Id, Enum.Parse<PasskeyChange>(action), name, password, otp, token);
            if (IsCurrentSettings(version)) RefreshPasskeys(selected?.Id);
        }
        catch (OperationCanceledException)
        {
            if (IsCurrentSettings(version)) KeySettingsStatus.Text = "Request canceled. No key settings changed.";
        }
        catch (Exception)
        {
            if (IsCurrentSettings(version))
                KeySettingsStatus.Text = action == "Test"
                    ? "Could not verify this key. Check the selected key and try again."
                    : "No change saved. Check your password, use a fresh code and verify that your key supports this action.";
        }
        finally
        {
            settingsSecurityDialog = null;
            SetKeyActionsEnabled(true);
            UpdateHelloControls();
        }
    }

    private void SetKeyActionsEnabled(bool enabled)
    {
        foreach (var panel in new[] { KeySettingsActions, NewKeyOptions, ExistingKeyOptions })
            foreach (var child in panel.Children)
                if (child is Control control) control.IsEnabled = enabled;
    }

    private async Task SignInWithKeyAsync(PasskeyInfo key)
    {
        using var request = keySignInRequest = new CancellationTokenSource();
        var token = request.Token;
        KeySignInMethod.IsEnabled = false;
        var offline = key.Offline && KeyFlow.OfflineAvailable;
        try
        {
            var password = offline ? string.Empty : MasterPasswordInput.Password;
            if (!offline && !await ViewModel.ValidateMasterPasswordAsync(password))
            {
                RefreshAuthenticationValidation();
                return;
            }
            var otp = key.ReplacesOtp ? "" : await dialogs.PromptTotpAsync("Verify Authenticator", "Enter the 6-digit sign-in code.", token);
            if (otp == null) return;
            MasterPasswordInput.Password = "";
            if (await ViewModel.SignInWithPasskeyAsync(key.Id, password, otp, offline, token))
            {
                hadSignIn = true;
                ApplyShellState();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (!token.IsCancellationRequested && ViewModel.FlowState == AppFlowState.Unlock)
                await dialogs.ShowErrorAsync("Sign-in failed", "Check your key and sign-in details, or choose Master Password and Authenticator.", token);
        }
        finally
        {
            keySignInRequest = null;
            KeySignInMethod.IsEnabled = true;
        }
    }
}
