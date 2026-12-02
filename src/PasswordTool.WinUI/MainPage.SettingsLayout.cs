using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PasswordTool.Presentation;

namespace PasswordTool_WinUI;

public sealed partial class MainPage
{
    private AuthenticatorSetup? settingsAuthenticatorSetup;
    private CancellationTokenSource? settingsSecurityDialog;
    private bool refreshingAuthenticator;

    private void SettingsSections_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (SettingsPreferences is null || SettingsCredentials is null || args.NewSize.Width <= 0) return;

        var wide = args.NewSize.Width >= 900;
        if (wide == (Grid.GetColumn(SettingsPreferences) == 1)) return;

        SettingsSections.ColumnDefinitions[0].Width = new GridLength(wide ? 3 : 1, GridUnitType.Star);
        SettingsSections.ColumnDefinitions[1].Width = wide ? new GridLength(2, GridUnitType.Star) : new GridLength(0);
        SettingsSections.ColumnSpacing = wide ? 18 : 0;
        Grid.SetColumn(SettingsPreferences, wide ? 1 : 0);
        Grid.SetRow(SettingsPreferences, wide ? 0 : 1);
        Grid.SetRowSpan(SettingsPreferences, wide ? 2 : 1);
        Grid.SetRow(SettingsCredentials, wide ? 1 : 2);
    }

    private void OpenMasterPasswordChange_Click(object sender, RoutedEventArgs args)
    {
        SettingsMasterPasswordForm.Visibility = Visibility.Visible;
        CurrentMasterPassword.Focus(FocusState.Programmatic);
    }

    private void CancelMasterPasswordChange_Click(object sender, RoutedEventArgs args)
    {
        ClearMasterPasswordForm();
        OpenMasterPasswordChange.Focus(FocusState.Programmatic);
    }

    private void CancelAuthenticatorChange_Click(object sender, RoutedEventArgs args)
    {
        ClearAuthenticatorForm();
        OpenAuthenticatorChange.Focus(FocusState.Programmatic);
    }

    private void ClearMasterPasswordForm()
    {
        ViewModel.Settings.CurrentMasterPasswordError = ViewModel.Settings.NewMasterPasswordError =
            ViewModel.Settings.ConfirmMasterPasswordError = string.Empty;
        CurrentMasterPassword.Password = string.Empty;
        ReplacementMasterPassword.Password = string.Empty;
        ConfirmReplacementMasterPassword.Password = string.Empty;
        SettingsMasterPasswordForm.Visibility = Visibility.Collapsed;
    }

    private void ClearAuthenticatorForm()
    {
        ViewModel.Settings.CancelAuthenticatorChange();
        ViewModel.Settings.AuthenticatorCodeError = string.Empty;
        AuthenticatorResetCode.Clear();
        SettingsAuthenticatorSecret.Text = string.Empty;
        SettingsAuthenticatorQr.Source = null;
        SettingsAuthenticatorForm.Visibility = Visibility.Collapsed;
        settingsAuthenticatorSetup = null;
    }

    private bool IsCurrentSettings(long version) =>
        ViewModel.IsCurrentUnlock(version) && ViewModel.CurrentRoute == AppRoute.Settings;

    private async void ChangeMasterPasswordButton_Click(object sender, RoutedEventArgs args)
    {
        if (settingsSecurityDialog is not null || ViewModel.Settings.IsBusy) return;
        using var request = settingsSecurityDialog = new CancellationTokenSource();
        var settings = ViewModel.Settings;
        var version = ViewModel.LifecycleVersion;
        var currentPassword = CurrentMasterPassword.Password;
        var newPassword = ReplacementMasterPassword.Password;
        var confirmation = ConfirmReplacementMasterPassword.Password;
        try
        {
            if (!await settings.ValidateMasterPasswordChangeAsync(currentPassword, newPassword, confirmation)
                || request.IsCancellationRequested || !IsCurrentSettings(version)
                || SettingsMasterPasswordForm.Visibility != Visibility.Visible) return;
            var code = await dialogs.PromptTotpAsync("Confirm Master Password change",
                "Enter the 6-digit code from your current Authenticator to change your Master Password.",
                (value, token) => settings.ChangeMasterPasswordAsync(currentPassword, newPassword, value, token),
                request.Token);
            if (code is not null && IsCurrentSettings(version)) ClearMasterPasswordForm();
        }
        catch (OperationCanceledException) { }
        finally { settingsSecurityDialog = null; }
    }

    private async void PrepareAuthenticatorResetButton_Click(object sender, RoutedEventArgs args)
    {
        if (settingsSecurityDialog is not null || ViewModel.Settings.IsBusy) return;
        if (SettingsAuthenticatorForm.Visibility == Visibility.Visible)
        {
            ClearAuthenticatorForm();
            return;
        }

        using var request = settingsSecurityDialog = new CancellationTokenSource();
        var settings = ViewModel.Settings;
        var version = ViewModel.LifecycleVersion;
        try
        {
            if (!ViewModel.IsCurrentNormalUnlock(version))
            {
                await dialogs.ShowErrorAsync("Vault is locked", "Unlock the vault before changing your Authenticator.", request.Token);
                return;
            }
            var password = await dialogs.PromptMasterPasswordAsync("Change Authenticator", "Continue", request.Token,
                "Enter your Master Password to start changing your Authenticator.");
            if (password is null || request.IsCancellationRequested || !IsCurrentSettings(version)) return;

            AuthenticatorSetup? setup = null;
            var code = await dialogs.PromptTotpAsync("Verify current Authenticator",
                "Enter the 6-digit code from your current Authenticator to generate a new setup key.",
                async (value, token) =>
                {
                    var authorization = await settings.AuthorizeAuthenticatorChangeAsync(password, value, token);
                    setup = authorization.Setup;
                    return authorization.Result;
                }, request.Token);
            password = null;
            if (code is not null && setup is not null && !request.IsCancellationRequested && IsCurrentSettings(version))
                await ShowAuthenticatorSetupAsync(setup, version);
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (IsCurrentSettings(version))
                await dialogs.ShowErrorAsync("Could not show Authenticator setup", "Try starting the Authenticator change again.", request.Token);
        }
        finally
        {
            if (SettingsAuthenticatorForm.Visibility != Visibility.Visible) ClearAuthenticatorForm();
            settingsSecurityDialog = null;
        }
    }

    private async Task ShowAuthenticatorSetupAsync(AuthenticatorSetup setup, long version)
    {
        settingsAuthenticatorSetup = setup;
        var bitmap = await CreateQrBitmapAsync(setup.OtpAuthUri);
        if (!IsCurrentSettings(version) || !ReferenceEquals(settingsAuthenticatorSetup, setup)) return;
        SettingsAuthenticatorQr.Source = bitmap;
        SettingsAuthenticatorSecret.Text = $"Setup key: {setup.SecretBase32}";
        ViewModel.Settings.AuthenticatorCodeError = string.Empty;
        AuthenticatorResetCode.Clear();
        SettingsAuthenticatorForm.Visibility = Visibility.Visible;
        AuthenticatorResetCode.FocusFirst();
    }

    private async void RefreshAuthenticatorButton_Click(object sender, RoutedEventArgs args)
    {
        if (refreshingAuthenticator || ViewModel.Settings.IsBusy || settingsAuthenticatorSetup is not { } setup) return;
        refreshingAuthenticator = true;
        RefreshSettingsAuthenticator.IsEnabled = false;
        var version = ViewModel.LifecycleVersion;
        try
        {
            var replacement = await ViewModel.Settings.RefreshAuthenticatorChangeAsync(setup);
            if (!IsCurrentSettings(version) || !ReferenceEquals(settingsAuthenticatorSetup, setup)) return;
            if (replacement is null) ClearAuthenticatorForm();
            else await ShowAuthenticatorSetupAsync(replacement, version);
        }
        catch (Exception)
        {
            if (IsCurrentSettings(version))
            {
                ClearAuthenticatorForm();
                await dialogs.ShowErrorAsync("Could not refresh Authenticator setup", "Try starting the Authenticator change again.");
            }
        }
        finally
        {
            refreshingAuthenticator = false;
            RefreshSettingsAuthenticator.IsEnabled = !ViewModel.Settings.IsBusy;
        }
    }

    private async void ResetAuthenticatorButton_Click(object sender, RoutedEventArgs args)
    {
        if (refreshingAuthenticator || settingsAuthenticatorSetup is not { } setup) return;
        if (await ViewModel.Settings.ResetAuthenticatorAsync(setup, AuthenticatorResetCode.Code)) ClearAuthenticatorForm();
    }
}
