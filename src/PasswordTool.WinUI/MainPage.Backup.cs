using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using PasswordTool.Core.Models;
using PasswordTool.Core.Services;
using PasswordTool.Core.Utilities;
using PasswordTool.Presentation;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace PasswordTool_WinUI;

public sealed partial class MainPage
{
    private async void DeviceEnable_Click(object sender, RoutedEventArgs e)
    {
        var version = ViewModel.LifecycleVersion;
        if (settingsSecurityDialog is not null || ViewModel.Settings.IsBusy ||
            !IsCurrentSettings(version) || !ViewModel.IsCurrentNormalUnlock(version)) return;
        using var request = settingsSecurityDialog = new CancellationTokenSource();
        DeviceEnable.IsEnabled = false;
        try
        {
            if (!await dialogs.ConfirmAsync("Enable TPM protection?",
                "Save a verified encrypted backup first. A new Recovery Key will replace your current key. Older snapshots cannot be restored directly and retain their previous protection.",
                "Continue", request.Token) || !IsCurrentSettings(version)) return;
            var password = await dialogs.PromptMasterPasswordAsync("Enable TPM protection", "Continue", request.Token);
            if (password is null || !IsCurrentSettings(version) || request.IsCancellationRequested) return;
            if (!await ViewModel.ValidateMasterPasswordAsync(password))
            {
                if (IsCurrentSettings(version)) await dialogs.ShowErrorAsync("Device protection", "The Master Password is incorrect.");
                return;
            }
            if (!IsCurrentSettings(version) || request.IsCancellationRequested) return;
            var key = await ConfirmRecoveryKeyAsync();
            if (key is null || !IsCurrentSettings(version)) return;
            var otp = await dialogs.PromptTotpAsync("Verify Authenticator", "Enter a fresh code.", request.Token);
            if (otp is null || !IsCurrentSettings(version)) return;
            await App.Services.GetRequiredService<AppFlowCoordinator>().EnableDeviceAsync(password, otp, key, request.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception) { if (IsCurrentSettings(version)) await dialogs.ShowErrorAsync("TPM protection failed", "Check your credentials and device. Keep your existing Recovery Key."); }
        finally
        {
            settingsSecurityDialog = null;
            DeviceEnable.IsEnabled = true;
            UpdateHelloControls();
        }
    }

    private async void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        var version = ViewModel.LifecycleVersion;
        bool Current() => ViewModel.CurrentRoute == AppRoute.Backup && ViewModel.IsCurrentNormalUnlock(version);
        if (!Current()) return;
        try
        {
            var flow = App.Services.GetRequiredService<AppFlowCoordinator>();
            var omitted = await flow.CountOtpOnlyAsync();
            if (!Current()) return;
            var include = new CheckBox { Content = "Include TOTP secrets", IsChecked = false };
            var content = new StackPanel { Spacing = 10 };
            content.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap,
                Text = $"Anyone with this file can read passwords and notes. Choose a private folder outside cloud sync. An interruption can leave a temporary copy there. Do not open in spreadsheets, which can execute formulas. Without TOTP, {omitted} TOTP-only entries will be skipped. History, recovery codes and trash are excluded." });
            content.Children.Add(include);
            var dialog = new AppContentDialog { Title = "Export unencrypted logins?", Content = content,
                PrimaryButtonText = "Continue", CloseButtonText = "Cancel" };
            if (await App.Services.GetRequiredService<DialogLifetime>().ShowAsync(dialog, CancellationToken.None, Current)
                != ContentDialogResult.Primary || !Current()) return;
            var secrets = include.IsChecked == true;
            if (secrets && (!await dialogs.ConfirmAsync("Include TOTP secrets?", "Anyone with the file can generate login codes.", "Include secrets") || !Current())) return;
            var path = await App.Services.GetRequiredService<IFilePickerService>().PickSavePathAsync("YourSafe-logins.csv");
            if (path is null || !Current()) return;
            var password = await dialogs.PromptMasterPasswordAsync("Export unencrypted CSV", "Export");
            if (password is null || !Current()) return;
            await flow.ExportCsvAsync(path, password, secrets);
        }
        catch (OperationCanceledException) { }
        catch (Exception) { if (Current()) await dialogs.ShowErrorAsync("CSV export failed", "Check your Master Password and choose a new CSV filename."); }
    }

    public static Visibility BackupTextVisibility(string text) => BoolToVisibility(!string.IsNullOrWhiteSpace(text));
    public static string BackupFileLabel(string fileName, string placeholder) =>
        string.IsNullOrEmpty(fileName) ? placeholder : fileName;
    public static string BackupSnapshotDate(DateTimeOffset createdAt) => createdAt.ToLocalTime().ToString("g");

    private void BackupSections_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width <= 0) return;
        var wide = e.NewSize.Width >= 840;
        if (wide == (Grid.GetColumn(CsvImportSection) == 1)) return;
        BackupSections.ColumnDefinitions[0].Width = new GridLength(wide ? 3 : 1, GridUnitType.Star);
        BackupSecondaryColumn.Width = wide ? new GridLength(2, GridUnitType.Star) : new GridLength(0);
        BackupSections.ColumnSpacing = wide ? 18 : 0;
        BackupSections.RowSpacing = wide ? 0 : 16;
        Grid.SetColumn(CsvImportSection, wide ? 1 : 0);
        Grid.SetRow(CsvImportSection, wide ? 0 : 1);
    }

    private async void BrowseBackupImport_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.Backup.BrowseImportSourceAsync(csv: false);

    private async void BrowseCsvImport_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.Backup.BrowseImportSourceAsync(csv: true);

    private async void ExportBackupButton_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.Backup.ExportAsync(() => RequestBackupPasswordAsync(
            "Create backup", "You’ll need this password to open the backup file.",
            "Choose save location", confirmPassword: true));

    private async void VerifyBackupButton_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.Backup.VerifyAsync(path => RequestBackupPasswordAsync(
            "Verify backup file", $"Enter the backup password for {Path.GetFileName(path)}.", "Verify file"));

    private async void PreviewBackupImportButton_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.Backup.PreviewImportAsync(path => RequestBackupPasswordAsync(
            "Preview backup import", $"Enter the backup password for {Path.GetFileName(path)}.", "Preview import"));

    private async void ImportBackupButton_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.Backup.ImportBackupAsync(showPasswordErrorInStatus: true);

    private async Task<string?> RequestBackupPasswordAsync(string title, string message, string primaryAction, bool confirmPassword = false)
    {
        var version = ViewModel.LifecycleVersion;
        var requirements = confirmPassword
            ? $"Use at least {VaultBackupService.MinPassphraseCharacters} characters, including one uppercase letter. Choose a separate password from your Master Password."
            : "Use the original password for this backup file.";
        var password = new PasswordBox { Header = CreateBackupPasswordHeader(requirements), MaxLength = PasswordHashLimits.MaxPasswordCharacters };
        var passwordError = InlineValidation.CreateError("BackupPasswordError");
        AutomationProperties.SetAutomationId(password, "TxtBackupPassword");
        AutomationProperties.SetName(password, "Backup password");
        AutomationProperties.SetHelpText(password, requirements);
        var content = new StackPanel
        {
            Spacing = 8,
            Children = { new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, password, passwordError }
        };
        PasswordBox? confirmation = null;
        var confirmationError = InlineValidation.CreateError("BackupConfirmationError");
        if (confirmPassword)
        {
            confirmation = new PasswordBox { Header = "Confirm backup password", MaxLength = PasswordHashLimits.MaxPasswordCharacters };
            AutomationProperties.SetAutomationId(confirmation, "TxtConfirmBackupPassword");
            content.Children.Add(confirmation);
            content.Children.Add(confirmationError);
            confirmation.PasswordChanged += (_, _) => InlineValidation.ClearError(confirmation, confirmationError);
        }

        var dialog = new AppContentDialog
        {
            Title = title, Content = content, PrimaryButtonText = primaryAction,
            CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary
        };
        password.PasswordChanged += (_, _) =>
        {
            InlineValidation.ClearError(password, passwordError);
            if (confirmation is not null) InlineValidation.ClearError(confirmation, confirmationError);
        };
        dialog.Opened += (_, _) => password.Focus(FocusState.Programmatic);
        dialog.PrimaryButtonClick += (_, args) =>
        {
            var error = GetBackupPasswordError(password.Password, confirmPassword);
            if (error.Length > 0)
            {
                args.Cancel = true;
                InlineValidation.SetError(password, passwordError, error, selectInput: false);
                password.Focus(FocusState.Programmatic);
                return;
            }

            if (confirmation is not null)
            {
                var confirmationMessage = string.IsNullOrWhiteSpace(confirmation.Password)
                    ? "Please confirm your backup password."
                    : !string.Equals(password.Password, confirmation.Password, StringComparison.Ordinal)
                        ? "The backup passwords do not match." : string.Empty;
                if (confirmationMessage.Length > 0)
                {
                    args.Cancel = true;
                    InlineValidation.SetError(confirmation, confirmationError, confirmationMessage);
                }
            }
        };

        try
        {
            var lifetime = App.Services.GetRequiredService<DialogLifetime>();
            var result = await lifetime.ShowAsync(dialog, CancellationToken.None,
                () => ViewModel.CurrentRoute == AppRoute.Backup && ViewModel.IsCurrentUnlock(version));
            return result == ContentDialogResult.Primary ? password.Password : null;
        }
        finally
        {
            password.Password = string.Empty;
            if (confirmation is not null) confirmation.Password = string.Empty;
        }
    }

    private StackPanel CreateBackupPasswordHeader(string requirements)
    {
        var help = (Button)((DataTemplate)Application.Current.Resources["FieldHelpButtonTemplate"]).LoadContent();
        help.ClearValue(Control.ForegroundProperty);
        AutomationProperties.SetAutomationId(help, "BtnBackupPasswordRequirements");
        AutomationProperties.SetName(help, "About the backup password");
        AutomationProperties.SetHelpText(help, requirements);
        help.Flyout = new Flyout
        {
            Content = new TextBlock { Text = requirements, TextWrapping = TextWrapping.Wrap, MaxWidth = 290 }
        };
        return new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 4,
            Children = { new TextBlock { Text = "Backup password", VerticalAlignment = VerticalAlignment.Center }, help }
        };
    }

    private static string GetBackupPasswordError(string password, bool newPassword)
    {
        if (string.IsNullOrWhiteSpace(password)) return "Please enter your backup password.";
        if (password.Length < VaultBackupService.MinPassphraseCharacters)
            return $"Use at least {VaultBackupService.MinPassphraseCharacters} characters.";
        if (password.Length > PasswordHashLimits.MaxPasswordCharacters)
            return $"Use no more than {PasswordHashLimits.MaxPasswordCharacters} characters.";
        if (newPassword && !password.Any(char.IsUpper)) return "Include at least one uppercase letter.";
        return string.Empty;
    }

    private void BackupImport_DragOver(object sender, DragEventArgs e)
    {
        e.AcceptedOperation = !ViewModel.Backup.IsBusy && e.DataView.Contains(StandardDataFormats.StorageItems)
            ? DataPackageOperation.Copy : DataPackageOperation.None;
        e.Handled = true;
    }

    private async void BackupImport_Drop(object sender, DragEventArgs e)
    {
        var version = ViewModel.LifecycleVersion;
        if (ViewModel.Backup.IsBusy || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.Handled = true;
        var deferral = e.GetDeferral();
        string? path = null;
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            if (items.Count == 1 && items[0] is StorageFile file) path = file.Path;
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or COMException or InvalidOperationException) { }
        finally { deferral.Complete(); }

        if (ViewModel.CurrentRoute == AppRoute.Backup && ViewModel.IsCurrentUnlock(version))
            ViewModel.Backup.SelectDroppedImportSource(sender is FrameworkElement { Tag: "Csv" }, path);
    }

    private async void SelectBackupSnapshot_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: VaultSnapshotInfo snapshot }) return;
        var backup = ViewModel.Backup;
        var lifetime = App.Services.GetRequiredService<DialogLifetime>();
        var version = ViewModel.LifecycleVersion;
        var generation = lifetime.Generation;
        if (backup.IsBusy || lifetime.IsDialogOpen || !CanRestore()) return;

        var content = (StackPanel)((DataTemplate)Resources["SnapshotRestoreForm"]).LoadContent();
        ((TextBlock)content.FindName("SnapshotRestoreSummary")).Text =
            $"Replace the current vault and security settings with the snapshot from {BackupSnapshotDate(snapshot.CreatedAtUtc)} and return to sign in.";
        var password = (PasswordBox)content.FindName("SnapshotMasterPassword");
        var previousPassword = (PasswordBox)content.FindName("SnapshotPreviousMasterPassword");
        var currentError = (TextBlock)content.FindName("SnapshotCurrentPasswordError");
        var restoreError = (TextBlock)content.FindName("SnapshotRestoreError");
        var dialog = new AppContentDialog
        {
            Title = "Restore snapshot",
            Content = content,
            PrimaryButtonText = "Restore",
            CloseButtonText = "Cancel"
        };
        backup.SelectedSnapshot = snapshot;
        dialog.Opened += (_, _) => password.Focus(FocusState.Programmatic);
        password.PasswordChanged += (_, _) =>
        {
            InlineValidation.ClearError(password, currentError);
            InlineValidation.ClearError(previousPassword, restoreError);
        };
        previousPassword.PasswordChanged += (_, _) => InlineValidation.ClearError(previousPassword, restoreError);

        var restoring = false;
        var restored = false;
        dialog.Closing += (_, args) =>
        {
            if (restoring && CanRestore()) args.Cancel = true;
        };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            if (restoring || !CanRestore()) return;
            var deferral = args.GetDeferral();
            restoring = true;
            dialog.IsPrimaryButtonEnabled = false;
            password.IsEnabled = previousPassword.IsEnabled = false;
            try
            {
                restored = await backup.RestoreSnapshotAsync(password.Password, previousPassword.Password);
                args.Cancel = !restored;
                if (!restored && CanRestore())
                {
                    password.IsEnabled = previousPassword.IsEnabled = true;
                    InlineValidation.SetError(password, currentError, backup.SnapshotMasterPasswordError);
                    InlineValidation.SetError(previousPassword, restoreError,
                        backup.IsStatusOpen ? backup.StatusMessage : backup.SnapshotRestoreError);
                    backup.IsStatusOpen = false;
                }
            }
            finally
            {
                restoring = false;
                dialog.IsPrimaryButtonEnabled = true;
                deferral.Complete();
            }
        };

        try { await lifetime.ShowAsync(dialog, CancellationToken.None, CanRestore); }
        finally
        {
            password.Password = previousPassword.Password = string.Empty;
            backup.SelectedSnapshot = null;
        }
        if (!restored) return;
        await ViewModel.LockCommand.ExecuteAsync(null);
        ClearEditor();
        ClearSettingsInputs();
        ClearBackupInputs();
        ApplyShellState();
        FocusCurrentAuthenticationStep();

        bool CanRestore() => ViewModel.CurrentRoute == AppRoute.Backup && ViewModel.IsCurrentUnlock(version)
            && lifetime.IsCurrent(generation);
    }
}
