using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Media.Animation;
using PasswordTool.Core.Models;
using PasswordTool.Presentation;
using QRCoder;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Streams;

namespace PasswordTool_WinUI;

public sealed partial class MainPage : Page
{
    public ShellViewModel ViewModel { get; } = App.Services.GetRequiredService<ShellViewModel>();
    private readonly ISystemLockMonitor systemLockMonitor = App.Services.GetRequiredService<ISystemLockMonitor>();
    private readonly ISensitiveClipboardService sensitiveClipboard = App.Services.GetRequiredService<ISensitiveClipboardService>();
    private readonly NavigationDialogService dialogs = App.Services.GetRequiredService<NavigationDialogService>();
    private readonly AutofillApprovalService autofillApproval = App.Services.GetRequiredService<AutofillApprovalService>();
    private readonly AppearanceService appearance = App.Services.GetRequiredService<AppearanceService>();
    private readonly SiteIconCache siteIcons = App.Services.GetRequiredService<SiteIconCache>();
    private readonly PasswordGeneratorDialogService passwordGeneratorDialog = App.Services.GetRequiredService<PasswordGeneratorDialogService>();
    private readonly PasswordTool.Core.Services.PasswordGeneratorService passwordGenerator = App.Services.GetRequiredService<PasswordTool.Core.Services.PasswordGeneratorService>();
    private long toolGenerationVersion;
    private long toolGeneratedLifecycleVersion;
    private Guid? editingItemId;
    private TotpConfiguration? draftTotp;
    private bool recoveryWizardInProgress;
    private bool setupCompletionInProgress;
    private int displayedSetupStep;
    private Storyboard? setupBodyAnimation;
    private TaskCompletionSource<bool>? onboardingRecoveryConfirmation;
    private long onboardingRecoveryVersion;
    private bool authenticatorSetupUpdating;
    private bool rotatingRecoveryKey;
    private bool savingSettings;
    private bool integrationReminderDismissed;
    private bool updatingAppearanceInputs = true;
    private bool updatingNavigation;
    private bool confirmingEditorDiscard;
    private bool editorValidationAttempted;
    private VaultItemEditorInput? editorBaseline;
    private readonly DispatcherTimer signInTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool hadSignIn;
    private readonly Windows.UI.ViewManagement.AccessibilitySettings accessibility = new();
    private readonly Windows.UI.ViewManagement.UISettings uiSettings = new();

    public MainPage()
    {
        InitializeComponent();
        EditorShowPassword.RegisterPropertyChangedCallback(
            ButtonBase.IsPressedProperty, (_, _) => SetEditorPasswordRevealed(EditorShowPassword.IsPressed && EditorShowPassword.IsEnabled));
        SubscribeFormValidation();
        InitializeAuthenticationValidation();
        InitializeUpdateChecks();
        signInTimer.Tick += async (_, _) =>
        {
            UpdateVaultLockStatus();
            if (ViewModel.FlowState == AppFlowState.Unlocked && ViewModel.IsSignedIn && !ViewModel.IsVaultSessionActive)
            {
                // The shell invalidates the session and clears sensitive controls before its first await.
                await ViewModel.LockTableAsync();
            }
            else if (ViewModel.FlowState == AppFlowState.SaveRecoveryKey && !ViewModel.IsVaultSessionActive)
                SystemLockMonitor_LockRequired(this, EventArgs.Empty);
            if (ViewModel.IsSignedIn) hadSignIn = true;
            else if (hadSignIn)
            {
                hadSignIn = false;
                SystemLockMonitor_LockRequired(this, EventArgs.Empty);
            }
        };
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        ViewModel.Vault.PropertyChanged += Vault_PropertyChanged;
        Loaded += (_, _) =>
        {
            InitializePasskeys();
            systemLockMonitor.LockRequired += SystemLockMonitor_LockRequired;
            // SystemEvents initialization must run after XAML finishes the Loaded callback.
            DispatcherQueue.TryEnqueue(systemLockMonitor.Start);
            signInTimer.Start();
            uiSettings.ColorValuesChanged += UiSettings_ColorValuesChanged;
            appearance.Changed += Appearance_Changed;
            autofillApproval.PendingChanged += AutofillApproval_PendingChanged;
            AutofillApproval_PendingChanged();
            SyncAppearanceInputs();
            UpdateGroupChips();
            UpdateCredentialSortHeaders();
            ApplyShellState();
            FocusCurrentAuthenticationStep();
        };
        Unloaded += (_, _) =>
        {
            keySignInRequest?.Cancel();
            systemLockMonitor.LockRequired -= SystemLockMonitor_LockRequired;
            uiSettings.ColorValuesChanged -= UiSettings_ColorValuesChanged;
            appearance.Changed -= Appearance_Changed;
            autofillApproval.PendingChanged -= AutofillApproval_PendingChanged;
            systemLockMonitor.Stop();
            signInTimer.Stop();
            CloseTotpPanel();
            ClearEditor();
        };
    }

    public static Visibility BoolToVisibility(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    private void AutofillApproval_PendingChanged() => AutofillPendingInfoBar.IsOpen = autofillApproval.IsPending;
    public bool ShowIntegrationReminder(AppRoute route, bool integrationEnabled) =>
        route == AppRoute.Vault && !integrationEnabled && !integrationReminderDismissed;

    private void IntegrationReminder_Closing(InfoBar sender, InfoBarClosingEventArgs args)
    {
        if (args.Reason == InfoBarCloseReason.CloseButton) integrationReminderDismissed = true;
    }
    public static bool Not(bool value) => !value;
    public static InfoBarSeverity StatusSeverity(bool success) => success ? InfoBarSeverity.Success : InfoBarSeverity.Error;
    public static bool CanEditItem(bool isSaving, bool isSignedIn) => !isSaving && isSignedIn;
    public static bool HasSelection(object? value) => value is not null;
    public static Visibility EmptyVisibility(int count) => count == 0 ? Visibility.Visible : Visibility.Collapsed;
    public static Visibility InvertBoolToVisibility(bool value) => value ? Visibility.Collapsed : Visibility.Visible;
    public static string ItemAutomationId(string action, Guid id) => $"{action}_{id:N}";
    public static string GroupAutomationId(Guid? id) => id is null ? "Group_All" : $"Group_{id:N}";
    private static Brush GroupBrush(string value) => new SolidColorBrush(Windows.UI.Color.FromArgb(255,
            Convert.ToByte(value.Substring(1, 2), 16),
            Convert.ToByte(value.Substring(3, 2), 16),
            Convert.ToByte(value.Substring(5, 2), 16)));
    private static Brush GroupTextBrush(string value) => GroupBrush(AppearanceSettings.TextColorFor(value));

    private void ApplyVaultIconHover(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is Button button)
            {
                if (button.Content is IconElement) button.Style = (Style)Resources["VaultRowIconButtonStyle"];
                continue;
            }

            ApplyVaultIconHover(child);
        }
    }

    private void Vault_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(VaultWorkspaceViewModel.SelectedGroup))
        {
            UpdateGroupChips();
            DispatcherQueue.TryEnqueue(BringActiveGroupIntoView);
        }

        if (e.PropertyName == nameof(VaultWorkspaceViewModel.SelectedSortOrder))
            UpdateCredentialSortHeaders();
    }

    private void UiSettings_ColorValuesChanged(Windows.UI.ViewManagement.UISettings sender, object args) =>
        DispatcherQueue.TryEnqueue(UpdateGroupChips);

    private static string DisplayGroupName(VaultItemGroup group) => group.Name;
    private static string? GroupColor(VaultItemGroup group) => group.AccentColor;

    private void Appearance_Changed(object? sender, EventArgs e)
    {
        SyncAppearanceInputs();
        UpdateGroupChips();
    }

    private void SyncAppearanceInputs()
    {
        updatingAppearanceInputs = true;
        try
        {
            AppThemeInput.SelectedIndex = (int)appearance.Settings.Theme;
            AppIconToggle.IsOn = appearance.Settings.DownloadWebsiteIcons;
            siteIcons.SetDownloadsEnabled(appearance.Settings.DownloadWebsiteIcons);
            CredentialDensityInput.SelectedIndex = (int)appearance.Settings.Grid.Density;
            UpdateCredentialLayout();
        }
        finally { updatingAppearanceInputs = false; }
    }

    private void AppearanceSelection_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (updatingAppearanceInputs || AppThemeInput.SelectedIndex < 0) return;
        SaveAppearance(appearance.Settings with { Theme = (AppearanceTheme)AppThemeInput.SelectedIndex });
    }

    private void AppIcon_Toggled(object sender, RoutedEventArgs e)
    {
        if (!updatingAppearanceInputs && sender is ToggleSwitch toggle && toggle.IsOn != appearance.Settings.DownloadWebsiteIcons)
            SaveAppearance(appearance.Settings with { DownloadWebsiteIcons = toggle.IsOn });
    }

    private void SaveAppearance(AppearanceSettings settings)
    {
        try { appearance.Save(settings); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            SyncAppearanceInputs();
            ViewModel.StatusMessage = "Appearance could not be saved. Check access to the app's local storage and try again.";
            ViewModel.IsStatusOpen = true;
        }
    }


    private async void UnlockButton_Click(object sender, RoutedEventArgs e)
    {
        if (!UnlockButton.IsEnabled || recoveryWizardInProgress) return;
        RecoverySuccessInfoBar.IsOpen = false;
        InlineValidation.ClearError(ForgotMasterPasswordButton, TxtRecoveryFlowError);
        UnlockButton.IsEnabled = false;
        try
        {
            if (SelectedSignInKey is { } signInKey)
            {
                await SignInWithKeyAsync(signInKey);
                return;
            }
            var password = MasterPasswordInput.Password;
            if (!await ViewModel.ValidateMasterPasswordAsync(password))
            {
                RefreshAuthenticationValidation();
                return;
            }
            if (ViewModel.IsSignedIn) await ViewModel.UnlockAsync(password, string.Empty);
            else
            {
                VaultUnlockResult? submitted = null;
                string? code;
                AuthenticationCard.Visibility = Visibility.Collapsed;
                try
                {
                    code = await dialogs.PromptSignInVerificationAsync(async (value, token) =>
                    {
                        submitted = await ViewModel.SubmitUnlockAsync(password, value, token);
                        return new OperationResult(submitted.Success, submitted.Message);
                    });
                }
                finally { AuthenticationCard.Visibility = Visibility.Visible; }

                if (code is null)
                {
                    MasterPasswordInput.Password = string.Empty;
                    FocusCurrentAuthenticationStep();
                    return;
                }
                if (submitted is null || !await ViewModel.CompleteSubmittedUnlockAsync(submitted)) return;
            }
            if (ViewModel.FlowState == AppFlowState.SaveRecoveryKey)
            {
                var key = await ConfirmRecoveryKeyAsync();
                try
                {
                    if (key is null) await ViewModel.LockCommand.ExecuteAsync(null);
                    else await ViewModel.SaveRecoveryKeyAsync(password, key, true);
                }
                catch (OperationCanceledException) { await ViewModel.LockCommand.ExecuteAsync(null); }
                catch (Exception)
                {
                    await ViewModel.LockCommand.ExecuteAsync(null);
                    await dialogs.ShowErrorAsync("Recovery Key was not saved", "The vault remains locked. Sign in again to finish saving the Recovery Key.");
                }
                finally { key = null; }
            }
            hadSignIn = ViewModel.IsSignedIn;

            if (ViewModel.IsUnlocked)
            {
                MasterPasswordInput.Password = string.Empty;
            }
            ApplyShellState();
        }
        catch (OperationCanceledException) { }
        finally
        {
            await ViewModel.CancelSubmittedUnlockAsync();
            UnlockButton.IsEnabled = true;
        }
    }

    private void MasterPasswordInput_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            UnlockButton_Click(UnlockButton, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    private async void ShellNavigation_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (updatingNavigation) return;
        var selectedItem = args.SelectedItemContainer ?? args.SelectedItem as NavigationViewItem;
        if (selectedItem?.Tag is not string tag) return;
        if (Enum.TryParse<AppRoute>(tag, out var route))
        {
            var version = ViewModel.LifecycleVersion;
            if (route != ViewModel.CurrentRoute && !await CanLeaveEditorAsync())
            {
                ApplyRoute(ViewModel.CurrentRoute);
                return;
            }
            if (!ViewModel.IsCurrentUnlock(version)) return;
            if (route != AppRoute.ItemEditor) ClearEditor();
            ViewModel.Navigate(route);
            if (route == AppRoute.Settings) await ViewModel.Settings.LoadAsync();
            if (route == AppRoute.Backup) await ViewModel.Backup.LoadAsync();
            if (route == AppRoute.Trash) await ViewModel.Trash.LoadAsync();
            if (ViewModel.IsCurrentUnlock(version) && ViewModel.CurrentRoute == route) ApplyRoute(route);
        }
    }

    private async void LockVaultButton_Click(object sender, RoutedEventArgs e)
    {
        if (!VaultLockButton.IsEnabled) return;
        VaultLockButton.IsEnabled = false;
        try
        {
            if (ViewModel.IsTableLocked)
            {
                await ViewModel.UnlockTableAsync();
                return;
            }
            var locking = ViewModel.LockTableAsync();
            var version = ViewModel.LifecycleVersion;
            await locking;
            if (version != ViewModel.LifecycleVersion) return;
            ApplyShellState();
            if (!ViewModel.IsTableLocked) MasterPasswordInput.Focus(FocusState.Programmatic);
        }
        finally { VaultLockButton.IsEnabled = true; UpdateVaultLockButton(); }
    }

    private bool vaultLockButtonHovered;

    private void VaultLockButton_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        vaultLockButtonHovered = true;
        UpdateVaultLockButton();
    }

    private void VaultLockButton_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        vaultLockButtonHovered = false;
        UpdateVaultLockButton();
    }

    private void UpdateVaultLockButton()
    {
        var locked = ViewModel.IsTableLocked;
        VaultLockLabel.Text = locked ? "Unlock vault" : "Lock vault";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(VaultLockButton, VaultLockLabel.Text);
        VaultLockIcon.Glyph = locked != vaultLockButtonHovered ? "\uE72E" : "\uE785";
        UpdateVaultLockStatus();
    }

    private void UpdateVaultLockStatus()
    {
        UpdateHelloControls();
        var locked = ViewModel.IsTableLocked;
        var status = locked ? "Vault locked" : "Vault unlocked";
        if (VaultLockStatus.Text != status) VaultLockStatus.Text = status;
        VaultLockedIndicator.Visibility = BoolToVisibility(locked);
        VaultUnlockedIndicator.Visibility = InvertBoolToVisibility(locked);
        var remaining = ViewModel.VaultLockRemaining;
        if (remaining is { } time)
        {
            var seconds = (int)Math.Ceiling(time.TotalSeconds);
            var countdown = seconds >= 3600 ? $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}"
                : $"{seconds / 60}:{seconds % 60:00}";
            VaultLockHint.Text = $"Vault locks in {countdown}";
        }
        else
        {
            VaultLockHint.Text = ViewModel.IsTableLocked
                ? ViewModel.HelloEnabled ? "Use Windows Hello or your Master Password to unlock."
                    : "Your vault is locked. Enter your Master Password to view or edit saved items."
                : string.Empty;
        }
        EditorLockWarning.IsOpen = ViewModel.CurrentRoute == AppRoute.ItemEditor && remaining is { TotalSeconds: <= 15 };
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ShellViewModel.IsUnlocked) or nameof(ShellViewModel.FlowState)) ApplyShellState();
        if (e.PropertyName == nameof(ShellViewModel.MasterPasswordError))
            InlineValidation.SetError(MasterPasswordInput, masterPasswordError, ViewModel.MasterPasswordError, false);
        if (e.PropertyName == nameof(ShellViewModel.RecoveryPasswordError))
            InlineValidation.SetError(RecoveryPassphraseInput, recoveryPasswordError, ViewModel.RecoveryPasswordError, false);
    }

    private void CreateVaultButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.BeginNewVault();
        ApplyShellState();
        FocusCurrentAuthenticationStep();
    }

    private void RecoverVaultButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.BeginRecovery();
        ApplyShellState();
    }

    private async void ChooseRecoveryButton_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.SelectRecoveryFileAsync();

    private void AuthenticationScroll_SizeChanged(object sender, SizeChangedEventArgs e) =>
        AuthenticationViewport.MinHeight = e.NewSize.Height;

    public static string RecoveryFileLabel(string path) =>
        BackupFileLabel(Path.GetFileName(path), "Drop an encrypted backup file here");

    private void RecoveryFile_DragOver(object sender, DragEventArgs e)
    {
        e.AcceptedOperation = ViewModel.FlowState == AppFlowState.Recover && VerifyAndContinueRecoveryButton.IsEnabled
            && e.DataView.Contains(StandardDataFormats.StorageItems) ? DataPackageOperation.Copy : DataPackageOperation.None;
        e.Handled = true;
    }

    private async void RecoveryFile_Drop(object sender, DragEventArgs e)
    {
        if (ViewModel.FlowState != AppFlowState.Recover || !VerifyAndContinueRecoveryButton.IsEnabled
            || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var version = ViewModel.LifecycleVersion;
        e.Handled = true;
        var deferral = e.GetDeferral();
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            if (version == ViewModel.LifecycleVersion && items.Count == 1 && items[0] is StorageFile file)
                ViewModel.SelectRecoveryFile(file.Path);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or COMException or InvalidOperationException) { }
        finally { deferral.Complete(); }
    }

    private async void VerifyAndContinueRecoveryButton_Click(object sender, RoutedEventArgs e)
    {
        if (!VerifyAndContinueRecoveryButton.IsEnabled || ViewModel.FlowState != AppFlowState.Recover) return;
        VerifyAndContinueRecoveryButton.IsEnabled = false;
        try
        {
            await ViewModel.InspectRecoveryAsync(RecoveryPassphraseInput.Password);
            if (ViewModel.FlowState != AppFlowState.Recover) return;
            if (!ViewModel.CanContinueRecovery)
            {
                RefreshAuthenticationValidation();
                return;
            }

            ViewModel.ContinueRecovery();
            FocusCurrentAuthenticationStep();
        }
        finally { VerifyAndContinueRecoveryButton.IsEnabled = true; }
    }

    private async void ContinueMasterPasswordButton_Click(object sender, RoutedEventArgs e)
    {
        if (!ValidateFirstLaunchPassword()) return;
        ViewModel.PrepareAuthenticator(NewMasterPasswordInput.Password, ConfirmMasterPasswordInput.Password);
        ApplyShellState();
        await ShowFirstLaunchAuthenticatorAsync(refresh: false);
    }

    private async void RefreshAuthenticatorSetupButton_Click(object sender, RoutedEventArgs e) =>
        await ShowFirstLaunchAuthenticatorAsync(refresh: true);

    private async Task ShowFirstLaunchAuthenticatorAsync(bool refresh)
    {
        if (authenticatorSetupUpdating || setupCompletionInProgress || ViewModel.FlowState != AppFlowState.SetupAuthenticator
            || ViewModel.PendingAuthenticatorSetup is not { } current) return;

        var version = ViewModel.LifecycleVersion;
        bool IsCurrent() => version == ViewModel.LifecycleVersion && ViewModel.FlowState == AppFlowState.SetupAuthenticator;
        authenticatorSetupUpdating = true;
        SetAuthenticatorSetupBusy(true);
        try
        {
            var setup = refresh ? ViewModel.CreateAuthenticatorSetup() : current;
            var qr = await CreateQrBitmapAsync(setup.OtpAuthUri);
            if (!IsCurrent() || !ReferenceEquals(ViewModel.PendingAuthenticatorSetup, current)) return;

            ViewModel.PendingAuthenticatorSetup = setup;
            AuthenticatorSecretText.Text = string.Join(" ", setup.SecretBase32.Chunk(4).Select(chunk => new string(chunk)));
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(AuthenticatorSecretText, setup.SecretBase32);
            AuthenticatorQrImage.Source = qr;
            AuthenticatorConfirmationInput.Clear();
            InlineValidation.ClearError(AuthenticatorConfirmationInput, authenticatorSetupError);
            ViewModel.IsStatusOpen = false;
            if (refresh) await sensitiveClipboard.ClearOwnedValueAsync();
        }
        catch (Exception)
        {
            if (!IsCurrent() || !ReferenceEquals(ViewModel.PendingAuthenticatorSetup, current)) return;
            ViewModel.StatusMessage = "Could not generate the QR code. Try refreshing it again.";
            ViewModel.IsStatusOpen = true;
        }
        finally
        {
            authenticatorSetupUpdating = false;
            SetAuthenticatorSetupBusy(false);
            if (IsCurrent() && AuthenticatorConfirmationInput.IsEnabled) AuthenticatorConfirmationInput.FocusFirst();
        }
    }

    private void SetAuthenticatorSetupBusy(bool busy)
    {
        var ready = !busy && AuthenticatorQrImage.Source is not null;
        BackAuthenticatorSetupButton.IsEnabled = !busy;
        RefreshAuthenticatorSetupButton.IsEnabled = !busy;
        CopyAuthenticatorSetupKeyButton.IsEnabled = ready;
        CompleteAuthenticatorSetupButton.IsEnabled = ready;
        AuthenticatorConfirmationInput.IsEnabled = ready;
    }

    private async void BackToMasterPasswordSetupButton_Click(object sender, RoutedEventArgs e)
    {
        if (authenticatorSetupUpdating || setupCompletionInProgress || ViewModel.FlowState != AppFlowState.SetupAuthenticator) return;
        ClearAuthenticatorSetupInputs();
        ViewModel.BackToMasterPasswordSetup();
        FocusCurrentAuthenticationStep();
        await sensitiveClipboard.ClearOwnedValueAsync();
    }

    private async void CompleteAuthenticatorButton_Click(object sender, RoutedEventArgs e)
    {
        if (setupCompletionInProgress || authenticatorSetupUpdating || ViewModel.FlowState != AppFlowState.SetupAuthenticator) return;
        setupCompletionInProgress = true;
        SetAuthenticatorSetupBusy(true);
        var version = ViewModel.LifecycleVersion;
        var confirmationCode = AuthenticatorConfirmationInput.Code;
        string? recoveryKey = null;
        try
        {
            if (ViewModel.PendingAuthenticatorSetup is not { } setup
                || !await ViewModel.ValidateAuthenticatorSetupAsync(setup, confirmationCode))
            {
                InlineValidation.SetError(AuthenticatorConfirmationInput, authenticatorSetupError,
                    "The code could not be verified. Enter the current code from your Authenticator app.");
                return;
            }
            if (version != ViewModel.LifecycleVersion || ViewModel.FlowState != AppFlowState.SetupAuthenticator) return;
            var deviceFlow = App.Services.GetRequiredService<AppFlowCoordinator>();
            var source = ViewModel.RecoveryPath;
            var standardRecovery = ViewModel.IsRecovering && AppFlowCoordinator.IsPair(source) && !deviceFlow.DeviceAvailable;
            if (!await dialogs.ConfirmAsync(standardRecovery ? "Recover without TPM protection?" : "New vault protection", deviceFlow.DeviceAvailable
                ? "TPM protection will bind this vault to this device. Keep the Recovery Key separate from your vault files."
                : standardRecovery
                    ? "This vault copy will rely on your new Master Password for file protection. The source files will stay unchanged. Save a new Recovery Key next."
                    : "Standard protection will be used. TPM protection is unavailable on this device or build.",
                standardRecovery ? "Use standard protection" : "Continue")
                || version != ViewModel.LifecycleVersion || source != ViewModel.RecoveryPath || ViewModel.FlowState != AppFlowState.SetupAuthenticator) return;
            recoveryKey = await ConfirmRecoveryKeyAsync(isOnboarding: true);
            if (recoveryKey is null || version != ViewModel.LifecycleVersion || source != ViewModel.RecoveryPath || ViewModel.FlowState != AppFlowState.SetupAuthenticator) return;
            await ViewModel.CompleteAuthenticatorSetupAsync(
                NewMasterPasswordInput.Password,
                RecoveryPassphraseInput.Password,
                confirmationCode,
                recoveryKey,
                true, allowStandard: standardRecovery);
        }
        catch (OperationCanceledException) { }
        finally
        {
            recoveryKey = null;
            if (version == ViewModel.LifecycleVersion)
            {
                if (ViewModel.FlowState != AppFlowState.SetupAuthenticator)
                {
                    ClearFirstLaunchInputs();
                    ApplyShellState();
                }
            }
            setupCompletionInProgress = false;
            if (onboardingRecoveryConfirmation is not null)
            {
                onboardingRecoveryConfirmation = null;
                OnboardingRecoveryBody.Content = null;
                ApplyShellState();
            }
            SetAuthenticatorSetupBusy(false);
        }
    }

    private async void CopyAuthenticatorSecretButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.PendingAuthenticatorSetup is not { } setup) return;
        var version = ViewModel.LifecycleVersion;
        bool CanCopy() => version == ViewModel.LifecycleVersion
            && ViewModel.FlowState == AppFlowState.SetupAuthenticator
            && ReferenceEquals(ViewModel.PendingAuthenticatorSetup, setup);
        try { await sensitiveClipboard.CopyAsync(setup.SecretBase32, CanCopy); }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (!CanCopy()) return;
            ViewModel.StatusMessage = "The clipboard is unavailable. Please try again.";
            ViewModel.IsStatusOpen = true;
        }
    }

    private async Task<string?> ConfirmRecoveryKeyAsync(bool isOnboarding = false)
    {
        var version = ViewModel.LifecycleVersion;
        var lifetime = App.Services.GetRequiredService<DialogLifetime>();
        var generation = lifetime.Generation;
        var key = PasswordTool.Core.Services.RecoveryKeyService.Generate();
        var content = new SaveRecoveryKeyContent();
        if (isOnboarding) content.ShowOnboardingLayout();
        content.KeyText.Text = key;
        content.CopyStatus.Text = "Auto-clears in 30s";
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        long copiedAt = 0;
        var closed = false;
        void UpdateCountdown(object? sender, object args)
        {
            var remaining = Math.Max(0, (int)Math.Ceiling(30 - Stopwatch.GetElapsedTime(copiedAt).TotalSeconds));
            content.CopyStatus.Text = remaining > 0 ? $"Auto-clears in {remaining}s" : "Copy again if needed";
            if (remaining == 0)
                timer.Stop();
        }
        timer.Tick += UpdateCountdown;
        content.CopyButton.Click += async (_, _) =>
        {
            if (closed || !content.CopyButton.IsEnabled) return;
            content.CopyButton.IsEnabled = false;
            try
            {
                var startedAt = Stopwatch.GetTimestamp();
                await sensitiveClipboard.CopyAsync(key,
                    () => !closed && version == ViewModel.LifecycleVersion
                        && (isOnboarding ? onboardingRecoveryConfirmation is not null : lifetime.IsCurrent(generation)));
                if (closed) return;
                copiedAt = startedAt;
                timer.Stop();
                UpdateCountdown(null, EventArgs.Empty);
                timer.Start();
            }
            catch (Exception)
            {
                if (!closed)
                {
                    timer.Stop();
                    content.CopyStatus.Text = "Copy failed. Try again.";
                }
            }
            finally { if (!closed) content.CopyButton.IsEnabled = true; }
        };
        var confirmed = false;
        try
        {
            if (isOnboarding)
            {
                var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                onboardingRecoveryVersion = version;
                onboardingRecoveryConfirmation = completion;
                OnboardingRecoveryBody.Content = content;
                FinishOnboardingRecoveryButton.IsEnabled = false;
                content.Saved.Checked += (_, _) => FinishOnboardingRecoveryButton.IsEnabled = true;
                content.Saved.Unchecked += (_, _) => FinishOnboardingRecoveryButton.IsEnabled = false;
                ApplyShellState();
                content.CopyButton.Focus(FocusState.Programmatic);
                confirmed = await completion.Task;
            }
            else
            {
                var dialog = new AppContentDialog(AuthenticationDialogLayout.SaveRecoveryKey)
                {
                    Content = content,
                    PrimaryButtonText = "I've saved it",
                    CloseButtonText = "Cancel",
                    IsPrimaryButtonEnabled = false
                };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(dialog, "Save your Recovery Key");
                content.CloseButton.Click += (_, _) => dialog.Hide();
                dialog.Closed += (_, _) => closed = true;
                content.Saved.Checked += (_, _) => dialog.IsPrimaryButtonEnabled = true;
                content.Saved.Unchecked += (_, _) => dialog.IsPrimaryButtonEnabled = false;
                confirmed = await lifetime.ShowAsync(dialog, CancellationToken.None) == ContentDialogResult.Primary;
            }
            return confirmed ? key : null;
        }
        finally
        {
            closed = true;
            content.CopyButton.IsEnabled = false;
            timer.Stop();
            timer.Tick -= UpdateCountdown;
            content.KeyText.Text = string.Empty;
            key = string.Empty;
            if (isOnboarding && !confirmed)
            {
                onboardingRecoveryConfirmation = null;
                OnboardingRecoveryBody.Content = null;
                ApplyShellState();
                if (version == ViewModel.LifecycleVersion && ViewModel.FlowState == AppFlowState.SetupAuthenticator)
                    BackAuthenticatorSetupButton.Focus(FocusState.Programmatic);
            }
            await sensitiveClipboard.ClearOwnedValueAsync();
        }
    }

    private void BackOnboardingRecovery_Click(object sender, RoutedEventArgs e) =>
        onboardingRecoveryConfirmation?.TrySetResult(false);

    private void FinishOnboardingRecovery_Click(object sender, RoutedEventArgs e)
    {
        if (OnboardingRecoveryBody.Content is SaveRecoveryKeyContent { Saved.IsChecked: true })
        {
            FinishOnboardingRecoveryButton.IsEnabled = false;
            onboardingRecoveryConfirmation?.TrySetResult(true);
        }
    }

    private async void RotateRecoveryKeyButton_Click(object sender, RoutedEventArgs e)
    {
        if (rotatingRecoveryKey) return;
        if (!ViewModel.IsCurrentNormalUnlock(ViewModel.LifecycleVersion))
        {
            await dialogs.ShowErrorAsync("Unlock vault first", "Unlock your vault before creating a new Recovery Key.");
            return;
        }
        rotatingRecoveryKey = true;
        var version = ViewModel.LifecycleVersion;
        string? key = null;
        string? password = null;
        try
        {
            password = await dialogs.PromptMasterPasswordAsync("Create a new Recovery Key", "Continue");
            if (password is null || !ViewModel.IsCurrentNormalUnlock(version)
                || !await ViewModel.ValidateMasterPasswordAsync(password) || !ViewModel.IsCurrentNormalUnlock(version)
                || ViewModel.CurrentRoute != AppRoute.Settings) return;
            key = await ConfirmRecoveryKeyAsync();
            if (key is null || !ViewModel.IsCurrentNormalUnlock(version)) return;
            await ViewModel.SaveRecoveryKeyAsync(password, key, true);
        }
        catch (OperationCanceledException) { }
        catch (Exception) { await dialogs.ShowErrorAsync("Recovery Key was not changed", "Verify your Master Password and try again."); }
        finally
        {
            key = null;
            password = null;
            rotatingRecoveryKey = false;
        }
    }

    private async void ForgotMasterPasswordButton_Click(object sender, RoutedEventArgs e)
    {
        if (recoveryWizardInProgress || !UnlockButton.IsEnabled) return;
        RecoverySuccessInfoBar.IsOpen = false;
        InlineValidation.ClearError(ForgotMasterPasswordButton, TxtRecoveryFlowError);
        recoveryWizardInProgress = true;
        var recovery = new PasswordBox { Header = "Recovery Key" };
        var password = new PasswordBox { Header = "New Master Password" };
        var confirm = new PasswordBox { Header = "Confirm Master Password" };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(recovery, "TxtRecoveryKey");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(password, "TxtRecoveryNewPassword");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(confirm, "TxtRecoveryConfirmPassword");
        var keyError = InlineValidation.CreateError("TxtRecoveryKeyError");
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(recovery);
        panel.Children.Add(keyError);
        var dialog = new AppContentDialog { Title = "Validate Recovery Key", Content = panel, PrimaryButtonText = "Continue", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary };
        recovery.PasswordChanged += (_, _) => InlineValidation.ClearError(recovery, keyError);
        dialog.Opened += (_, _) => recovery.Focus(FocusState.Programmatic);
        string? newKey = null;
        long? wizardVersion = null;
        try
        {
            var entryVersion = ViewModel.LifecycleVersion;
            var recoveryExplanation = new RecoveryExplanationContent();
            var explanation = new AppContentDialog(AuthenticationDialogLayout.RecoveryExplanation)
            {
                Content = recoveryExplanation,
                PrimaryButtonText = "Enter Recovery Key",
                CloseButtonText = "Back to sign in"
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(explanation, "Forgot Master Password?");
            recoveryExplanation.CloseButton.Click += (_, _) => explanation.Hide();
            if (await App.Services.GetRequiredService<DialogLifetime>().ShowAsync(explanation, CancellationToken.None) != ContentDialogResult.Primary
                || entryVersion != ViewModel.LifecycleVersion || ViewModel.FlowState != AppFlowState.Unlock) return;
            ViewModel.BeginRecoveryKeyReset();
            var version = ViewModel.LifecycleVersion;
            wizardVersion = version;
            InlineValidation.AttachAsyncSubmit(dialog, recovery, keyError, async token =>
            {
                token.ThrowIfCancellationRequested();
                try { await ViewModel.ValidateRecoveryKeyAsync(recovery.Password); }
                catch (Exception exception) when (exception is System.Security.Cryptography.CryptographicException or FormatException or ArgumentException)
                {
                    return new OperationResult(false, "The Recovery Key could not be verified. Check the key and try again.");
                }
                return new OperationResult(true, string.Empty);
            });
            if (await App.Services.GetRequiredService<DialogLifetime>().ShowAsync(dialog, CancellationToken.None) != ContentDialogResult.Primary) return;
            if (version != ViewModel.LifecycleVersion) return;
            ViewModel.RefreshFlowState();
            var passwordError = InlineValidation.CreateError("TxtRecoveryNewPasswordError");
            var confirmationError = InlineValidation.CreateError("TxtRecoveryConfirmationError");
            var passwordPanel = new StackPanel { Spacing = 12 };
            passwordPanel.Children.Add(password);
            passwordPanel.Children.Add(passwordError);
            passwordPanel.Children.Add(confirm);
            passwordPanel.Children.Add(confirmationError);
            var passwordDialog = new AppContentDialog { Title = "Choose new Master Password", Content = passwordPanel, PrimaryButtonText = "Continue", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary };
            password.PasswordChanged += (_, _) => InlineValidation.ClearError(password, passwordError);
            confirm.PasswordChanged += (_, _) => InlineValidation.ClearError(confirm, confirmationError);
            passwordDialog.Opened += (_, _) => password.Focus(FocusState.Programmatic);
            InlineValidation.AttachAsyncSubmit(passwordDialog, password, passwordError, async token =>
            {
                token.ThrowIfCancellationRequested();
                InlineValidation.ClearError(password, passwordError);
                InlineValidation.ClearError(confirm, confirmationError);
                try { PasswordTool.Core.Services.MasterPasswordService.ValidateNewMasterPassword(password.Password); }
                catch (ArgumentException) { return new OperationResult(false, "Use a Master Password with at least 12 characters."); }
                if (!string.Equals(password.Password, confirm.Password, StringComparison.Ordinal))
                {
                    InlineValidation.SetError(confirm, confirmationError, "The Master Passwords do not match.");
                    return new OperationResult(false, string.Empty);
                }
                try { await ViewModel.PrepareRecoveryKeyResetAsync(password.Password, confirm.Password, token); }
                catch (ArgumentException) { return new OperationResult(false, "Choose a different Master Password from your current one."); }
                return new OperationResult(true, string.Empty);
            });
            if (await App.Services.GetRequiredService<DialogLifetime>().ShowAsync(passwordDialog, CancellationToken.None) != ContentDialogResult.Primary
                || version != ViewModel.LifecycleVersion) return;
            ViewModel.RefreshFlowState();
            newKey = await ConfirmRecoveryKeyAsync();
            if (newKey is null || version != ViewModel.LifecycleVersion) return;
            ViewModel.ConfirmRecoveryKeySaved(true);
            AuthenticatorSetup? setup = ViewModel.CreateAuthenticatorSetup();
            var verification = new SignInVerificationContent();
            verification.ShowRecoverySetup(await CreateQrBitmapAsync(setup.OtpAuthUri));
            var code = verification.Input;
            var codeError = verification.Error;
            var resetError = verification.ResetError;
            var authDialog = new AppContentDialog(AuthenticationDialogLayout.RecoveryAuthenticator)
            {
                Content = verification,
                PrimaryButtonText = "Verify",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(authDialog, "Set up new Authenticator");
            var authDialogClosed = false;
            var codeVerified = false;
            void RequireVerification()
            {
                codeVerified = false;
                authDialog.PrimaryButtonText = "Verify";
                verification.VerifiedMessage.Visibility = Visibility.Collapsed;
            }
            authDialog.Closed += (_, _) => authDialogClosed = true;
            code.CodeChanged += (_, _) =>
            {
                InlineValidation.ClearError(code, codeError);
                if (codeVerified) RequireVerification();
            };
            authDialog.Opened += (_, _) => code.FocusFirst();
            verification.RefreshQrButton.Click += async (_, _) =>
            {
                if (authDialogClosed || !authDialog.IsPrimaryButtonEnabled || !verification.RefreshQrButton.IsEnabled) return;
                verification.RefreshQrButton.IsEnabled = false;
                authDialog.IsPrimaryButtonEnabled = false;
                code.IsEnabled = false;
                try
                {
                    var replacement = ViewModel.CreateAuthenticatorSetup();
                    var qr = await CreateQrBitmapAsync(replacement.OtpAuthUri);
                    if (authDialogClosed || version != ViewModel.LifecycleVersion) return;
                    setup = replacement;
                    verification.ShowRecoverySetup(qr);
                    RequireVerification();
                    code.Clear();
                    InlineValidation.ClearError(code, resetError);
                }
                catch (Exception)
                {
                    if (!authDialogClosed && version == ViewModel.LifecycleVersion)
                        InlineValidation.SetError(code, resetError, "Couldn't refresh the QR code. Try again.", selectInput: false);
                }
                finally
                {
                    if (!authDialogClosed && version == ViewModel.LifecycleVersion)
                    {
                        verification.RefreshQrButton.IsEnabled = true;
                        authDialog.IsPrimaryButtonEnabled = true;
                        code.IsEnabled = true;
                        code.FocusFirst();
                    }
                }
            };
            InlineValidation.AttachAsyncSubmit(authDialog, code, codeError, async token =>
            {
                token.ThrowIfCancellationRequested();
                if (setup is not { } currentSetup) return new OperationResult(false, string.Empty);
                verification.RefreshQrButton.IsEnabled = false;
                try
                {
                    InlineValidation.ClearError(code, resetError);
                    var value = code.Code;
                    if (!codeVerified)
                    {
                        var valid = await ViewModel.ValidateAuthenticatorSetupAsync(currentSetup, value);
                        token.ThrowIfCancellationRequested();
                        if (!valid)
                            return new OperationResult(false, "The code could not be verified. Enter the current code from your Authenticator app.");
                        codeVerified = true;
                        authDialog.PrimaryButtonText = "Reset credentials";
                        verification.VerifiedMessage.Visibility = Visibility.Visible;
                        return new OperationResult(false, string.Empty);
                    }
                    try
                    {
                        await ViewModel.ResetWithRecoveryKeyAsync(new RecoveryKeyResetRequest(recovery.Password, password.Password, newKey, true, currentSetup.SecretBase32, value), token);
                    }
                    catch (AuthenticatorVerificationException exception)
                    {
                        RequireVerification();
                        return new OperationResult(false, exception.Message);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        InlineValidation.SetError(code, resetError, App.Services.GetRequiredService<IUserErrorMapper>().Map(exception), false);
                        return new OperationResult(false, string.Empty);
                    }
                    return new OperationResult(true, string.Empty);
                }
                finally
                {
                    if (!authDialogClosed && version == ViewModel.LifecycleVersion)
                        verification.RefreshQrButton.IsEnabled = true;
                }
            });
            try
            {
                if (version != ViewModel.LifecycleVersion) return;
                if (await App.Services.GetRequiredService<DialogLifetime>().ShowAsync(authDialog, CancellationToken.None) != ContentDialogResult.Primary) return;
                await ViewModel.LockCommand.ExecuteAsync(null);
                ApplyShellState();
                RecoverySuccessInfoBar.IsOpen = true;
            }
            finally
            {
                setup = null;
                code.Clear();
                verification.ClearRecoveryQr();
                if (version != ViewModel.LifecycleVersion)
                {
                    ViewModel.RefreshFlowState();
                    ApplyShellState();
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            var message = wizardVersion is null
                ? "Couldn't open password recovery. Try again."
                : "Couldn't finish password recovery. Try signing in or start recovery again.";
            InlineValidation.SetError(ForgotMasterPasswordButton, TxtRecoveryFlowError, message, selectInput: false);
        }
        finally
        {
            recovery.Password = password.Password = confirm.Password = string.Empty;
            newKey = null;
            if (wizardVersion == ViewModel.LifecycleVersion)
            {
                ViewModel.CancelRecoveryKeyReset();
                ApplyShellState();
            }
            recoveryWizardInProgress = false;
        }
    }

    private void BackToWelcomeButton_Click(object sender, RoutedEventArgs e)
    {
        ClearFirstLaunchInputs();
        ViewModel.CancelFirstLaunchStep();
        ApplyShellState();
    }

    private void ExitButton_Click(object sender, RoutedEventArgs e) => Application.Current.Exit();

    private void SensitiveClipboardKeyboardAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (FocusManager.GetFocusedElement(XamlRoot) is FrameworkElement { Tag: "SensitiveInput" })
            args.Handled = true;
    }

    private void SensitiveTextBox_ContextMenuOpening(object sender, ContextMenuEventArgs e) => e.Handled = true;
    private void SensitiveTextBox_CopyingToClipboard(TextBox sender, TextControlCopyingToClipboardEventArgs args) => args.Handled = true;
    private void SensitiveTextBox_CuttingToClipboard(TextBox sender, TextControlCuttingToClipboardEventArgs args) => args.Handled = true;

    private void SystemLockMonitor_LockRequired(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(async () =>
        {
            // A Windows lock must supersede a pending table timeout. SystemLockMonitor coalesces repeats.
            try
            {
                var wasFirstLaunch = ViewModel.FlowState is AppFlowState.FirstLaunch or AppFlowState.CreateMasterPassword or AppFlowState.SetupAuthenticator
                    || ViewModel.FlowState == AppFlowState.Recover && !ViewModel.HasPartialStorage;
                var wasPartialStorage = ViewModel.FlowState == AppFlowState.Recover && ViewModel.HasPartialStorage;
                var locking = ViewModel.LockCommand.ExecuteAsync(null);
                var version = ViewModel.LifecycleVersion;
                // A verification dialog may be open while the shell is already in Unlock.
                App.Services.GetRequiredService<DialogLifetime>().DismissAll();
                MasterPasswordInput.Password = string.Empty;
                ClearFirstLaunchInputs();
                await locking;
                if (version != ViewModel.LifecycleVersion) return;
                if (wasFirstLaunch) ViewModel.CancelFirstLaunchStep();
                else if (wasPartialStorage) ViewModel.BeginRecovery();
                ApplyShellState();
                MasterPasswordInput.Focus(FocusState.Programmatic);
            }
            finally
            {
                if (IsLoaded) systemLockMonitor.Start();
            }
        });
    }

    private void ApplyShellState()
    {
        UpdateVaultLockButton();
        if (ViewModel.FlowState != AppFlowState.Unlocked)
        {
            ResetToolGenerator();
            CloseTotpPanel();
            HashVerifyPassword.Password = string.Empty;
            HashVerifyStored.Text = HashInspectStored.Text = string.Empty;
            inspectedToolHash = null;
            ViewModel.HashTool.Inspection = null;
            ViewModel.HashTool.ErrorMessage = string.Empty;
            HashInspectionComponents.ItemsSource = HashInspectionFacts.ItemsSource = null;
            HashInspectionText.Text = string.Empty;
            HashInspectionResults.Visibility = Visibility.Collapsed;
            HashErrorInfoBar.IsOpen = false;
            ResetHashVerification();
        }
        if (ViewModel.IsTableLocked)
        {
            ClearEditor();
            ClearSettingsInputs(); ClearBackupInputs();
            App.Services.GetRequiredService<DialogLifetime>().DismissAll();
        }
        AuthenticationPanel.Visibility = ViewModel.IsUnlocked ? Visibility.Collapsed : Visibility.Visible;
        ShellNavigation.Visibility = ViewModel.IsUnlocked ? Visibility.Visible : Visibility.Collapsed;
        LoadingPanel.Visibility = Visibility.Collapsed;
        PartialStoragePanel.Visibility = Visibility.Collapsed;
        FirstLaunchPanel.Visibility = Visibility.Collapsed;
        RecoveryPanel.Visibility = Visibility.Collapsed;
        CreateMasterPasswordPanel.Visibility = Visibility.Collapsed;
        SetupAuthenticatorPanel.Visibility = Visibility.Collapsed;
        OnboardingRecoveryStep.Visibility = Visibility.Collapsed;
        var setupStep = ViewModel.FlowState switch
        {
            AppFlowState.CreateMasterPassword => 1,
            AppFlowState.SetupAuthenticator when onboardingRecoveryConfirmation is not null
                && onboardingRecoveryVersion == ViewModel.LifecycleVersion => 3,
            AppFlowState.SetupAuthenticator => 2,
            _ => 0
        };
        if (setupStep != 3) onboardingRecoveryConfirmation?.TrySetResult(false);
        var previousSetupStep = displayedSetupStep;
        var previousBodyHeight = SetupStepBody.ActualHeight;
        var animateSetup = previousSetupStep > 0 && setupStep > 0 && uiSettings.AnimationsEnabled;
        displayedSetupStep = setupStep;
        SetupStepBody.Visibility = BoolToVisibility(setupStep > 0);
        SetupStepHeader.Visibility = BoolToVisibility(setupStep > 0);
        if (setupStep > 0) SetupStepHeader.SetStep(setupStep, animateSetup);
        var recovery = ViewModel.FlowState == AppFlowState.Recover && !ViewModel.HasPartialStorage;
        AuthenticationContent.Spacing = setupStep > 0 || recovery ? 0 : 16;
        AuthenticationStatusInfoBar.Margin = recovery ? new Thickness(28, 0, 28, 16) : new Thickness(0);
        UnlockPanel.Visibility = Visibility.Collapsed;
        UnlockHeading.Text = ViewModel.IsSignedIn ? "Unlock vault" : "Sign in";
        UnlockDescription.Text = ViewModel.HelloEnabled
            ? "Use Windows Hello or your Master Password to unlock your local vault."
            : ViewModel.IsSignedIn
                ? "Enter your Master Password to unlock your local vault."
                : "Enter your Master Password, then verify your Authenticator code.";
        UnlockButton.Content = ViewModel.IsSignedIn ? "Unlock vault" : "Sign in";
        RefreshPasskeys();
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(UnlockButton, ViewModel.IsSignedIn ? "Unlock vault" : "Sign in");

        if (!ViewModel.IsUnlocked)
        {
            ClearEditor();
            ClearSettingsInputs();
            ClearBackupInputs();
            MasterPasswordInput.Password = string.Empty;
            App.Services.GetRequiredService<DialogLifetime>().DismissAll();
            if (ViewModel.FlowState is AppFlowState.Unlock or AppFlowState.FirstLaunch)
                ClearFirstLaunchInputs();
            switch (ViewModel.FlowState)
            {
                case AppFlowState.Loading:
                    LoadingPanel.Visibility = Visibility.Visible;
                    break;
                case AppFlowState.FirstLaunch:
                    FirstLaunchPanel.Visibility = Visibility.Visible;
                    break;
                case AppFlowState.Recover when ViewModel.HasPartialStorage:
                    PartialStoragePanel.Visibility = Visibility.Visible;
                    break;
                case AppFlowState.Recover:
                    RecoveryPanel.Visibility = Visibility.Visible;
                    break;
                case AppFlowState.CreateMasterPassword:
                    CreateMasterPasswordPanel.Visibility = Visibility.Visible;
                    break;
                case AppFlowState.SetupAuthenticator:
                    SetupAuthenticatorPanel.Visibility = BoolToVisibility(setupStep == 2);
                    OnboardingRecoveryStep.Visibility = BoolToVisibility(setupStep == 3);
                    break;
                default:
                    UnlockPanel.Visibility = Visibility.Visible;
                    break;
            }
        }

        var authenticationCardStyle = ViewModel.FlowState switch
        {
            AppFlowState.FirstLaunch or AppFlowState.Recover when !ViewModel.HasPartialStorage => "AuthenticationOnboardingCardStyle",
            AppFlowState.CreateMasterPassword or AppFlowState.SetupAuthenticator => "AuthenticationSetupStepCardStyle",
            _ when UnlockPanel.Visibility == Visibility.Visible => "AuthenticationSignInCardStyle",
            _ => "AuthenticationSetupCardStyle"
        };
        AuthenticationCard.Style = (Style)Application.Current.Resources[authenticationCardStyle];
        var paddedCard = authenticationCardStyle is "AuthenticationSignInCardStyle" or "AuthenticationSetupCardStyle";
        AuthenticationVersionText.Visibility = BoolToVisibility(paddedCard);
        AuthenticationContent.Margin = new Thickness(0, 0, 0, paddedCard ? 18 : 0);
        if (previousSetupStep != setupStep)
            UpdateSetupBodyHeight(setupStep, previousBodyHeight, animateSetup);
        ApplyRoute(ViewModel.CurrentRoute);
    }

    private void UpdateSetupBodyHeight(int step, double previousHeight, bool animate)
    {
        setupBodyAnimation?.Stop();
        setupBodyAnimation = null;
        SetupStepBody.ClearValue(FrameworkElement.HeightProperty);
        if (!animate || previousHeight <= 0 || SetupStepBody.ActualWidth <= 0) return;

        FrameworkElement panel = step switch
        {
            1 => CreateMasterPasswordPanel,
            2 => SetupAuthenticatorPanel,
            _ => OnboardingRecoveryStep
        };
        panel.InvalidateMeasure();
        panel.Measure(new Windows.Foundation.Size(SetupStepBody.ActualWidth, double.PositiveInfinity));
        var nextHeight = panel.DesiredSize.Height;
        if (nextHeight <= 0) return;
        if (Math.Abs(nextHeight - previousHeight) < 1) return;

        var animation = new DoubleAnimation
        {
            From = previousHeight,
            To = nextHeight,
            Duration = new Duration(OnboardingStepHeader.TransitionDuration),
            EasingFunction = (EasingFunctionBase)Application.Current.Resources["AuthenticationSetupTransitionEasing"],
            EnableDependentAnimation = true
        };
        Storyboard.SetTarget(animation, SetupStepBody);
        Storyboard.SetTargetProperty(animation, nameof(FrameworkElement.Height));
        var storyboard = new Storyboard();
        storyboard.Children.Add(animation);
        storyboard.Completed += (_, _) =>
        {
            if (!ReferenceEquals(setupBodyAnimation, storyboard)) return;
            setupBodyAnimation = null;
            storyboard.Stop();
            SetupStepBody.ClearValue(FrameworkElement.HeightProperty);
        };
        setupBodyAnimation = storyboard;
        SetupStepBody.Height = previousHeight;
        storyboard.Begin();
    }

    private void FocusCurrentAuthenticationStep()
    {
        if (ViewModel.IsUnlocked) return;
        switch (ViewModel.FlowState)
        {
            case AppFlowState.Unlock:
                if (MasterPasswordInput.Visibility == Visibility.Visible) MasterPasswordInput.Focus(FocusState.Programmatic);
                else UnlockButton.Focus(FocusState.Programmatic);
                break;
            case AppFlowState.CreateMasterPassword:
                NewMasterPasswordInput.Focus(FocusState.Programmatic);
                break;
        }
    }

    private void ClearFirstLaunchInputs()
    {
        NewMasterPasswordInput.Password = string.Empty;
        ConfirmMasterPasswordInput.Password = string.Empty;
        RecoveryPassphraseInput.Password = string.Empty;
        ClearAuthenticatorSetupInputs();
        InlineValidation.ClearError(NewMasterPasswordInput, newMasterPasswordError);
        InlineValidation.ClearError(ConfirmMasterPasswordInput, confirmMasterPasswordError);
        InlineValidation.ClearError(RecoveryPassphraseInput, recoveryPasswordError);
    }

    private void ClearAuthenticatorSetupInputs()
    {
        AuthenticatorConfirmationInput.Clear();
        AuthenticatorSecretText.Text = string.Empty;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(AuthenticatorSecretText, string.Empty);
        AuthenticatorQrImage.Source = null;
        InlineValidation.ClearError(AuthenticatorConfirmationInput, authenticatorSetupError);
    }

    private static async Task<BitmapImage> CreateQrBitmapAsync(string value)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(value, QRCodeGenerator.ECCLevel.Q);
        using var qrCode = new PngByteQRCode(data);
        var png = qrCode.GetGraphic(12);
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream))
            {
                writer.WriteBytes(png);
                await writer.StoreAsync();
                writer.DetachStream();
            }
            stream.Seek(0);
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(stream);
            return bitmap;
        }
        finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(png); }
    }

    private void ApplyRoute(AppRoute route)
    {
        var returningFromEditor = route == AppRoute.Vault && EditorLayout.Visibility == Visibility.Visible;
        if (route != AppRoute.Settings && SettingsPage.Visibility == Visibility.Visible) ClearSettingsInputs();
        if (route != AppRoute.Backup && BackupPage.Visibility == Visibility.Visible) ClearBackupInputs();
        if (route != AppRoute.HashTool) ResetToolGenerator();
        if (route != AppRoute.Vault) CloseTotpPanel();
        WorkspaceContent.MaxWidth = double.PositiveInfinity;
        updatingNavigation = true;
        try
        {
            ShellNavigation.SelectedItem = ShellNavigation.MenuItems.OfType<NavigationViewItem>()
                .FirstOrDefault(item => item.Tag as string == route.ToString());
        }
        finally { updatingNavigation = false; }
        VaultPage.Visibility = route == AppRoute.Vault ? Visibility.Visible : Visibility.Collapsed;
        TrashPage.Visibility = route == AppRoute.Trash ? Visibility.Visible : Visibility.Collapsed;
        EditorLayout.Visibility = route == AppRoute.ItemEditor ? Visibility.Visible : Visibility.Collapsed;
        UpdateVaultLockStatus();
        HashToolPage.Visibility = route == AppRoute.HashTool ? Visibility.Visible : Visibility.Collapsed;
        BackupPage.Visibility = route == AppRoute.Backup ? Visibility.Visible : Visibility.Collapsed;
        SecurityCheckPage.Visibility = route == AppRoute.SecurityCheck ? Visibility.Visible : Visibility.Collapsed;
        if (route == AppRoute.SecurityCheck)
        {
            RestoreAuditFilter();
            _ = ViewModel.SecurityCheck.RefreshProtectionAsync();
#if DEBUG
            AuditPreview.Visibility = BoolToVisibility(!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PASSWORDTOOL_UI_TEST_DIRECTORY")));
#endif
        }
        SettingsPage.Visibility = route == AppRoute.Settings ? Visibility.Visible : Visibility.Collapsed;
        if (returningFromEditor)
            DispatcherQueue.TryEnqueue(RestoreCredentialFocus);
        if (route == AppRoute.Settings)
        {
            RefreshStartupSetting();
            VaultDurationInput.SelectedIndex = Array.IndexOf(new[] { 1, 2, 5, 10, 30, 60, 120, 300 }, (int)ViewModel.Settings.VaultDurationMinutes);
        }
    }

    private async void AddItemButton_Click(object sender, RoutedEventArgs e) => await OpenNewEditorAsync();

    private async Task OpenNewEditorAsync()
    {
        if (!await ViewModel.BeginAddItemAsync() || ViewModel.CurrentRoute != AppRoute.ItemEditor
            || !ViewModel.IsCurrentNormalUnlock(ViewModel.LifecycleVersion)) return;
        ClearEditor();
        editorBaseline = ReadEditorInput();
        ApplyRoute(AppRoute.ItemEditor);
        EditorItemTitle.Focus(FocusState.Programmatic);
        EditorPage.ChangeView(null, 0, null, disableAnimation: true);
    }

    private async void AddGroupButton_Click(object sender, RoutedEventArgs e)
    {
        var name = await PromptAsync("Create group", "Group name", string.Empty, automationId: "TxtNewGroupName");
        if (name is not null) await ViewModel.CreateGroupAsync(name);
    }

    private async void VaultItems_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (sender is ListView { SelectedItem: VaultItemListItem item }) await OpenEditorAsync(item.Id);
    }

    private async Task OpenSelectedEditorAsync()
    {
        if (ViewModel.Vault.SelectedItem is not { } selected) return;
        await OpenEditorAsync(selected.Id);
    }

    private async void RenameGroupMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not VaultItemGroup { Id: { } id, IsAll: false } group) return;
        var version = ViewModel.LifecycleVersion;
        var name = await PromptAsync("Rename group", "Group name", DisplayGroupName(group), "Confirm", "TxtTabName", id);
        if (name is null || !ViewModel.IsCurrentUnlock(version)) return;
        await ViewModel.UpdateGroupAsync(id, name, group.AccentColor);
    }

    private async void ChangeGroupColorMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not VaultItemGroup { Id: { } id, IsAll: false } group) return;
        var version = ViewModel.LifecycleVersion;
        var chosen = await PickColorAsync(DisplayGroupName(group), GroupColor(group));
        if (!chosen.Confirmed || !ViewModel.IsCurrentUnlock(version)) return;
        await ViewModel.UpdateGroupAsync(id, group.Name, chosen.Color);
    }

    private async Task<(bool Confirmed, string? Color)> PickColorAsync(string groupName, string? current)
    {
        var picker = new ColorPicker
        {
            Color = ((SolidColorBrush)GroupBrush(current ?? AppearanceSettings.DefaultAccent)).Color,
            IsAlphaEnabled = false, IsHexInputVisible = false,
            IsColorChannelTextInputVisible = false, IsMoreButtonVisible = false,
            IsAlphaSliderVisible = false, IsAlphaTextInputVisible = false
        };
        var input = new TextBox { Header = "RGB color (#RRGGBB)", Text = current ?? AppearanceSettings.DefaultAccent, MaxLength = 7 };
        var error = new InfoBar { IsClosable = false, Severity = InfoBarSeverity.Error, Title = "Color is not valid" };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(picker, "GroupColorPicker");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(picker, "Choose a color");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(input, "TxtGroupColorHex");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(error, "GroupColorError");
        var previewText = new TextBlock { Text = groupName, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        var preview = new Border { Child = previewText, Padding = new Thickness(16, 8, 16, 8), CornerRadius = new CornerRadius(6), HorizontalAlignment = HorizontalAlignment.Left };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(preview, "TabColorPreview");
        void UpdatePreview(string color)
        {
            preview.Background = GroupBrush(color);
            previewText.Foreground = GroupTextBrush(color);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(preview, $"Preview: {groupName}, {color}");
        }
        UpdatePreview(current ?? AppearanceSettings.DefaultAccent);
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(preview);
        panel.Children.Add(input);
        panel.Children.Add(error);
        panel.Children.Add(picker);
        var dialog = new AppContentDialog
        {
            Title = $"Color for {groupName}", Content = panel, PrimaryButtonText = "Save",
            SecondaryButtonText = "Reset color", CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };
        var syncing = false;
        picker.ColorChanged += (_, args) =>
        {
            if (syncing) return;
            input.Text = $"#{args.NewColor.R:X2}{args.NewColor.G:X2}{args.NewColor.B:X2}";
        };
        input.TextChanged += (_, _) =>
        {
            try
            {
                var normalized = AppearanceSettings.NormalizeRgb(input.Text);
                syncing = true;
                try { picker.Color = ((SolidColorBrush)GroupBrush(normalized)).Color; }
                finally { syncing = false; }
                UpdatePreview(normalized);
                error.IsOpen = false;
            }
            catch (ArgumentException) { error.Message = "Enter # followed by six hexadecimal digits, such as #204BDB."; error.IsOpen = true; }
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            try { AppearanceSettings.NormalizeRgb(input.Text); }
            catch (ArgumentException) { args.Cancel = true; error.IsOpen = true; }
        };
        var result = await App.Services.GetRequiredService<DialogLifetime>().ShowAsync(dialog, CancellationToken.None);
        return result switch
        {
            ContentDialogResult.Primary => (true, AppearanceSettings.NormalizeRgb(input.Text)),
            ContentDialogResult.Secondary => (true, null),
            _ => (false, null)
        };
    }

    private async void DeleteGroupMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is VaultItemGroup { Id: { } id } group) await ViewModel.DeleteGroupAsync(id, group.Name);
    }

    private async Task<string?> PromptAsync(string title, string header, string value, string primaryText = "Save", string? automationId = null, Guid? groupId = null)
    {
        var version = ViewModel.LifecycleVersion;
        var input = new TextBox { Header = header, Text = value, MinWidth = 320, MaxLength = 100 };
        if (automationId is not null) Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(input, automationId);
        var error = InlineValidation.CreateError("TxtGroupNameError");
        var dialog = new AppContentDialog { Title = title, Content = new StackPanel { Spacing = 4, Children = { input, error } }, PrimaryButtonText = primaryText, CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary };
        input.TextChanged += (_, _) => InlineValidation.ClearError(input, error);
        dialog.PrimaryButtonClick += (_, args) =>
        {
            var name = input.Text.Trim();
            var message = name.Length == 0 ? "Enter a group name."
                : ViewModel.Vault.Groups.Any(group => group.Id != groupId && string.Equals(group.Name, name, StringComparison.CurrentCultureIgnoreCase))
                    ? "A group with this name already exists." : string.Empty;
            args.Cancel = message.Length > 0;
            if (args.Cancel) InlineValidation.SetError(input, error, message);
        };
        dialog.Opened += (_, _) => { input.Focus(FocusState.Programmatic); input.SelectAll(); };
        return await App.Services.GetRequiredService<DialogLifetime>().ShowAsync(dialog, CancellationToken.None,
            () => ViewModel.IsCurrentUnlock(version)) == ContentDialogResult.Primary ? input.Text.Trim() : null;
    }

    private async Task OpenEditorAsync(Guid itemId, bool duplicate = false)
    {
        if (ViewModel.CurrentRoute == AppRoute.ItemEditor) return;
        var version = ViewModel.LifecycleVersion;
        var route = ViewModel.CurrentRoute;
        var revision = editorRevision;
        var item = await ViewModel.GetItemForEditingAsync(itemId);
        if (item is null || revision != editorRevision || !ViewModel.IsCurrentUnlock(version) || ViewModel.CurrentRoute != route) return;

        ResetEditorValidation();
        editingItemId = duplicate ? null : item.Id;
        EditorTitle.Text = duplicate ? "Duplicate item" : "Edit item";
        EditorItemTitle.Text = item.Title + (duplicate ? " (copy)" : string.Empty);
        SetEditorUsername(item.Username);
        SetEditorPassword(item.Password);
        EditorRecoveryCodes.Text = string.Join(Environment.NewLine, item.RecoveryCodes);
        SetEditorTotpConfiguration(item.GetTotpConfiguration(), readOnly: true);
        EditorUrl.Text = item.Url;
        EditorNoUrl.IsChecked = string.IsNullOrWhiteSpace(item.Url);
        EditorUrl.IsEnabled = EditorNoUrl.IsChecked != true;
        EditorGroup.SelectedItem = ViewModel.Vault.GroupOptions.FirstOrDefault(option => option.GroupId == item.GroupId) ?? ViewModel.Vault.GroupOptions[0];
        EditorNotes.Text = item.Notes;
        EditorFavorite.IsChecked = item.IsFavorite;
        EditorHideUrl.IsChecked = item.HideUrl;
        EditorHideNotes.IsChecked = item.HideNotes;
        UpdateEditorAutofillStatus();
        editorBaseline = ReadEditorInput();
        ViewModel.Navigate(AppRoute.ItemEditor);
        ApplyRoute(AppRoute.ItemEditor);
        EditorPage.ChangeView(null, 0, null, disableAnimation: true);
        EditorItemTitle.Focus(FocusState.Programmatic);
    }

    private void MoreItemActions_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: Guid id } button) return;
        var flyout = new MenuFlyout();
        void Add(string title, RoutedEventHandler handler, Symbol? icon = null)
        {
            var menu = new MenuFlyoutItem { Text = title, Tag = id };
            if (icon is { } symbol) menu.Icon = new SymbolIcon(symbol);
            menu.Click += handler;
            flyout.Items.Add(menu);
        }
        Add("View details", async (_, _) => await ShowItemDetailsAsync(id), Symbol.View);
        Add("Duplicate", async (_, _) => await OpenEditorAsync(id, duplicate: true), Symbol.Copy);
        Add("Move to group", async (_, _) => await MoveItemToGroupAsync(id), Symbol.Folder);
        if (ViewModel.Vault.Items.Any(item => item.Id == id && item.HasPassword))
            Add("History", PasswordHistoryRowMenuItem_Click, Symbol.Clock);
        flyout.Items.Add(new MenuFlyoutSeparator());
        Add("Delete", TrashRowMenuItem_Click, Symbol.Delete);
        ((MenuFlyoutItem)flyout.Items[^1]).Foreground = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"];
        flyout.ShowAt(button);
    }

    private async Task MoveItemToGroupAsync(Guid id)
    {
        var version = ViewModel.LifecycleVersion;
        var item = await ViewModel.GetItemForEditingAsync(id);
        if (item is null || !ViewModel.IsCurrentUnlock(version)) return;
        var picker = new AppComboBox { Header = "Group", ItemsSource = ViewModel.Vault.GroupOptions, DisplayMemberPath = "Label" };
        picker.SelectedItem = ((IEnumerable<VaultGroupOption>)picker.ItemsSource).FirstOrDefault(group => group.GroupId == item.GroupId);
        var dialog = new AppContentDialog { Title = "Move to group", Content = picker, PrimaryButtonText = "Move", CloseButtonText = "Cancel" };
        if (await App.Services.GetRequiredService<DialogLifetime>().ShowAsync(dialog, CancellationToken.None) != ContentDialogResult.Primary
            || !ViewModel.IsCurrentUnlock(version) || picker.SelectedItem is not VaultGroupOption selected) return;
        await ViewModel.MoveItemToGroupAsync(id, selected.GroupId);
    }

    private async Task ShowItemDetailsAsync(Guid id)
    {
        var version = ViewModel.LifecycleVersion;
        var item = ViewModel.Vault.Items.FirstOrDefault(item => item.Id == id);
        if (item is null || !ViewModel.IsCurrentUnlock(version)) return;
        var content = new ItemDetailsContent();
        const string mask = "••••••••••••";
        static string DisplayValue(string? value) => string.IsNullOrWhiteSpace(value) ? "—" : value;
        content.TitleValue.Text = DisplayValue(item.Title);
        content.UsernameValue.Text = DisplayValue(item.Username);
        content.UrlValue.Text = DisplayValue(item.Url);
        content.UpdatedValue.Text = $"Updated {item.UpdatedDisplay}";
        content.PasswordValue.Text = item.HasPassword ? mask : "—";
        content.PasswordActions.Visibility = BoolToVisibility(item.HasPassword);
        content.CopyUsername.Visibility = BoolToVisibility(!string.IsNullOrWhiteSpace(item.Username));
        content.CopyUrl.Visibility = BoolToVisibility(!string.IsNullOrWhiteSpace(item.Url));
        content.NotesValue.Text = item.HideNotes ? mask : DisplayValue(item.Notes);
        content.ViewNotes.Visibility = BoolToVisibility(item.HideNotes);
        content.TotpBadge.Visibility = BoolToVisibility(item.HasTotp);
        if (Uri.TryCreate(item.Url, UriKind.Absolute, out var url) && url.Scheme is "http" or "https")
        {
            content.UrlLink.NavigateUri = url;
            content.UrlLinkText.Text = $"{item.Url} ↗";
            content.UrlValue.Visibility = Visibility.Collapsed;
            content.UrlLinkBlock.Visibility = Visibility.Visible;
        }
        if (item.HasRecoveryCodes)
        {
            content.RecoveryCodeCount.Text = $"{item.RecoveryCodeCount} recovery codes saved";
            content.RecoveryDetails.Visibility = Visibility.Visible;
        }
        var styles = Application.Current.Resources;
        var dialog = new AppContentDialog
        {
            Style = (Style)styles["AuthenticationDialogStyle"],
            Content = content,
            CloseButtonText = "Close",
            SecondaryButtonText = "Edit item",
            CloseButtonStyle = (Style)styles["ItemDetailsCloseButtonStyle"],
            SecondaryButtonStyle = (Style)styles["ItemDetailsActionButtonStyle"],
            CompactFooter = true,
            DefaultButton = ContentDialogButton.Close
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(dialog, "View details");
        dialog.Resources["ContentDialogPadding"] = styles["ItemDetailsDialogPadding"];
        dialog.Resources["ContentDialogMinWidth"] = styles["ItemDetailsDialogWidth"];
        dialog.Resources["ContentDialogMaxWidth"] = styles["ItemDetailsDialogWidth"];
        dialog.Resources["ContentDialogTopOverlay"] = styles["AuthenticationTransparentBrush"];
        content.HeaderClose.Click += (_, _) => dialog.Hide();
        Func<Task>? nextAction = null;
        void OpenAfterClose(Button button, Func<Task> action)
        {
            button.Click += (_, _) =>
            {
                nextAction = action;
                dialog.Hide();
            };
        }
        content.CopyUsername.Click += async (_, _) => await ViewModel.CopyUsernameAsync(id);
        content.CopyPassword.Click += async (_, _) => await ViewModel.CopyPasswordAsync(id);
        content.CopyUrl.Click += async (_, _) =>
        {
            content.ActionError.IsOpen = false;
            try
            {
                await sensitiveClipboard.CopyAsync(item.Url, () => ViewModel.IsCurrentUnlock(version));
            }
            catch (OperationCanceledException) { }
            catch (Exception)
            {
                if (!ViewModel.IsCurrentUnlock(version)) return;
                content.ActionError.Message = "Couldn't copy the URL. Try again.";
                content.ActionError.IsOpen = true;
            }
        };
        TotpPanel? totpPanel = null;
        if (item.HasTotp)
        {
            if (!await EnsureTotpUnlockedAsync()) return;
            CloseTotpPanel();
            totpPanel = activeTotpPanel = new TotpPanel(id);
            content.TotpHost.Content = totpPanel;
            content.TotpHost.Visibility = Visibility.Visible;
            OpenAfterClose(totpPanel.DetailsManageButton, () => ManageTotpAsync(id));
        }
        OpenAfterClose(content.ViewPassword, () => ViewModel.RevealPasswordAsync(id));
        OpenAfterClose(content.ViewRecoveryCodes, () => ViewModel.RevealRecoveryCodesAsync(id));
        OpenAfterClose(content.CopyRecoveryCodes, () => CopyRecoveryCodesAsync(id));
        OpenAfterClose(content.ViewNotes, () => ViewModel.RevealNotesAsync(id));
        ContentDialogResult result;
        try { result = await App.Services.GetRequiredService<DialogLifetime>().ShowAsync(dialog, CancellationToken.None); }
        finally
        {
            totpPanel?.Dispose();
            if (activeTotpPanel == totpPanel) activeTotpPanel = null;
            content.TotpHost.Content = null;
        }
        if (!ViewModel.IsCurrentUnlock(version)) return;
        if (result == ContentDialogResult.Secondary) await OpenEditorAsync(id);
        else if (nextAction is not null) await nextAction();
    }

    private async void SaveEditorButton_Click(object sender, RoutedEventArgs e) => await SaveEditorAsync();

    private async Task SaveEditorAsync()
    {
        var version = ViewModel.LifecycleVersion;
        var revision = editorRevision;
        if (!IsCurrentEditor(version, revision) || ViewModel.IsSavingItem || confirmingEditorDiscard) return;
        editorValidationAttempted = true;
        if (!ValidateEditor(focusFirstError: true)) return;
        var input = ReadEditorInput();
        var refreshIcon = !input.HideUrl && (input.Id is null || editorBaseline is null || editorBaseline.HideUrl
            || !string.Equals(input.Url.Trim(), editorBaseline.Url.Trim(), StringComparison.Ordinal));
        var saved = await ViewModel.SaveItemAsync(input);
        if (!saved || revision != editorRevision || !ViewModel.IsCurrentUnlock(version)) return;
        if (refreshIcon && appearance.Settings.DownloadWebsiteIcons) siteIcons.QueueRefresh(input.Url);
        ClearEditor();
        ApplyRoute(AppRoute.Vault);
    }

    private async void CancelEditorButton_Click(object sender, RoutedEventArgs e) => await CancelEditorAsync();

    private async Task CancelEditorAsync()
    {
        if (ViewModel.CurrentRoute != AppRoute.ItemEditor) return;
        if (!await CanLeaveEditorAsync()) return;
        ClearEditor();
        ViewModel.Navigate(AppRoute.Vault);
        ApplyRoute(AppRoute.Vault);
    }

    private VaultItemEditorInput ReadEditorInput()
    {
        var hasValidTotp = TryReadEditorTotp(out var configuration, out _);
        var setupKey = hasValidTotp ? configuration?.Secret ?? string.Empty : EditorTotpSecret.Password.Trim();
        return new VaultItemEditorInput(editingItemId, EditorItemTitle.Text, EditorUsername.Text, EditorPassword.Password,
            EditorRecoveryCodes.Text, setupKey, EditorUrl.Text, EditorNotes.Text,
            (EditorGroup.SelectedItem as VaultGroupOption)?.GroupId,
            EditorFavorite.IsChecked == true, EditorHideUrl.IsChecked == true, EditorHideNotes.IsChecked == true, configuration);
    }

    private bool ValidateEditor(bool focusFirstError = false)
    {
        var errors = new Dictionary<string, string>(ReadEditorInput().Validate());
        if (EditorNoUrl.IsChecked != true && string.IsNullOrWhiteSpace(EditorUrl.Text))
            errors.Add(nameof(VaultItemEditorInput.Url), "Enter a URL or select No URL.");
        if (!TryReadEditorTotp(out _, out var totpError))
            errors.Add(nameof(VaultItemEditorInput.TotpSecretBase32), totpError);
        var fields = new (string Name, Control Input, TextBlock Error)[]
        {
            (nameof(VaultItemEditorInput.Title), EditorItemTitle, EditorTitleError),
            (nameof(VaultItemEditorInput.Username), EditorUsername, EditorUsernameError),
            (nameof(VaultItemEditorInput.Password), EditorPassword, EditorPasswordError),
            (nameof(VaultItemEditorInput.TotpSecretBase32), EditorTotpSecret, EditorTotpError),
            (nameof(VaultItemEditorInput.RecoveryCodesText), EditorRecoveryCodes, EditorRecoveryCodesError),
            (nameof(VaultItemEditorInput.Url), EditorUrl, EditorUrlError)
        };
        Control? firstInvalid = null;
        foreach (var (name, input, error) in fields)
        {
            var message = errors.GetValueOrDefault(name, string.Empty);
            error.Text = message;
            error.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(input, message);
            if (message.Length > 0) firstInvalid ??= input;
        }
        if (focusFirstError && firstInvalid is not null)
        {
            firstInvalid.Focus(FocusState.Programmatic);
            firstInvalid.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
        }
        return errors.Count == 0;
    }

    private void ResetEditorValidation()
    {
        editorValidationAttempted = false;
        foreach (var error in new[] { EditorTitleError, EditorUsernameError, EditorPasswordError, EditorTotpError, EditorRecoveryCodesError, EditorUrlError })
        {
            error.Text = string.Empty;
            error.Visibility = Visibility.Collapsed;
        }
        foreach (var input in new Control[] { EditorItemTitle, EditorUsername, EditorPassword, EditorTotpSecret, EditorRecoveryCodes, EditorUrl })
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(input, string.Empty);
    }

    private void EditorField_Changed(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox input && input == EditorUsername)
            RefreshEditorUsernameCopyButton();
        if (editorValidationAttempted) ValidateEditor();
    }

    private void EditorAutofillUrl_Changed(object sender, RoutedEventArgs e)
    {
        UpdateEditorAutofillStatus();
        EditorField_Changed(sender, e);
    }

    private void UpdateEditorAutofillStatus()
    {
        if (EditorAutofillStatus is null) return;
        EditorAutofillStatus.Text = VaultItemEditorInput.DescribeAutofillUrl(
            EditorNoUrl.IsChecked == true ? string.Empty : EditorUrl.Text, EditorHideUrl?.IsChecked == true);
    }

    private void EditorHelp_GotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is Button { FocusState: FocusState.Keyboard } button && ToolTipService.GetToolTip(button) is ToolTip tooltip)
            tooltip.IsOpen = true;
    }

    private void EditorHelp_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && ToolTipService.GetToolTip(button) is ToolTip tooltip) tooltip.IsOpen = false;
    }

    private void EditorHelp_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && ToolTipService.GetToolTip(button) is ToolTip tooltip) tooltip.IsOpen = true;
    }

    private async Task<bool> CanLeaveEditorAsync()
    {
        if (ViewModel.CurrentRoute != AppRoute.ItemEditor) return true;
        if (ViewModel.IsSavingItem || confirmingEditorDiscard) return false;
        if (editorBaseline == ReadEditorInput()) return true;
        var version = ViewModel.LifecycleVersion;
        var revision = editorRevision;
        confirmingEditorDiscard = true;
        try
        {
            return await dialogs.ConfirmAsync("Discard changes?", "Your changes have not been saved. Discard them and leave this item?", "Discard")
                && IsCurrentEditor(version, revision);
        }
        finally { if (revision == editorRevision) confirmingEditorDiscard = false; }
    }

    private void ClearEditor()
    {
        confirmingEditorDiscard = false;
        ResetEditorInteractions();
        ResetEditorValidation();
        editorBaseline = null;
        editingItemId = null;
        SetEditorTotpConfiguration(null);
        EditorTitle.Text = "Add item";
        EditorItemTitle.Text = string.Empty;
        SetEditorUsername(string.Empty);
        SetEditorPassword(string.Empty);
        EditorRecoveryCodes.Text = string.Empty;
        EditorUrl.Text = string.Empty;
        EditorNoUrl.IsChecked = false;
        EditorUrl.IsEnabled = true;
        EditorGroup.SelectedIndex = 0;
        EditorNotes.Text = string.Empty;
        EditorFavorite.IsChecked = false;
        EditorHideUrl.IsChecked = false;
        EditorHideNotes.IsChecked = false;
        UpdateEditorAutofillStatus();
    }

    private void EditorNoUrl_Changed(object sender, RoutedEventArgs e)
    {
        var noUrl = EditorNoUrl.IsChecked == true;
        EditorUrl.IsEnabled = !noUrl;
        if (noUrl) EditorUrl.Text = string.Empty;
        UpdateEditorAutofillStatus();
        if (editorValidationAttempted) ValidateEditor();
    }

    private void ClearSettingsInputs()
    {
        SetHelloMessage(string.Empty);
        settingsSecurityDialog?.Cancel();
        ViewModel.Settings.SecuritySettingsPasswordError = string.Empty;
        ClearMasterPasswordForm();
        ClearAuthenticatorForm();
    }

    private void ClearBackupInputs()
    {
        ViewModel.Backup.BackupPasswordError = ViewModel.Backup.ConfirmBackupPasswordError =
            ViewModel.Backup.SnapshotMasterPasswordError = ViewModel.Backup.SnapshotRestoreError = string.Empty;
        ViewModel.Backup.BackupPassword = ViewModel.Backup.ConfirmBackupPassword = string.Empty;
    }

    private async void CopyUsernameRowButton_Click(object sender, RoutedEventArgs e)
    {
        if (GetItemId(sender) is { } id) await ViewModel.CopyUsernameAsync(id);
    }

    private async void RevealPasswordRowButton_Click(object sender, RoutedEventArgs e)
    {
        if (GetItemId(sender) is { } id) await ViewModel.RevealPasswordAsync(id);
    }

    private async void CopyPasswordRowButton_Click(object sender, RoutedEventArgs e)
    {
        if (GetItemId(sender) is { } id) await ViewModel.CopyPasswordAsync(id);
    }

    private async void RevealRecoveryCodesRowButton_Click(object sender, RoutedEventArgs e)
    {
        if (GetItemId(sender) is { } id) await ViewModel.RevealRecoveryCodesAsync(id);
    }

    private async void RevealNotesRowButton_Click(object sender, RoutedEventArgs e)
    {
        if (GetItemId(sender) is { } id) await ViewModel.RevealNotesAsync(id);
    }

    private async void EditRowMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (GetItemId(sender) is { } id) await OpenEditorAsync(id);
    }

    private async void PasswordHistoryRowMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (GetItemId(sender) is { } id) await ViewModel.ViewPasswordHistoryAsync(id);
    }

    private async void TrashRowMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (GetItemId(sender) is { } id) await ViewModel.DeleteItemAsync(id);
    }

    private static Guid? GetItemId(object sender) => (sender as FrameworkElement)?.Tag is Guid id ? id : null;

    private void SearchKeyboardAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!ViewModel.IsUnlocked || ViewModel.CurrentRoute != AppRoute.Vault) return;
        VaultSearchInput.Focus(FocusState.Programmatic);
        VaultSearchInput.SelectAll();
        args.Handled = true;
    }

    private async void NewItemKeyboardAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!ViewModel.IsUnlocked) return;
        if (ViewModel.CurrentRoute == AppRoute.ItemEditor) { args.Handled = true; return; }
        args.Handled = true;
        await OpenNewEditorAsync();
    }

    private async void SaveSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (savingSettings || ViewModel.Settings.IsBusy || sender is not Button button || !button.IsEnabled || VaultDurationInput.SelectedIndex < 0) return;
        savingSettings = true;
        button.IsEnabled = false;
        string? password = null;
        ViewModel.Settings.VaultDurationMinutes = new[] { 1, 2, 5, 10, 30, 60, 120, 300 }[VaultDurationInput.SelectedIndex];
        try
        {
            var version = ViewModel.LifecycleVersion;
            password = await dialogs.PromptMasterPasswordAsync("Save security settings", "Save security settings");
            if (password is null || !ViewModel.IsCurrentUnlock(version)) return;
            if (await ViewModel.Settings.SaveAsync(password) && ViewModel.IsCurrentUnlock(version))
            {
                var dialog = new AppContentDialog
                {
                    Title = "Settings saved",
                    Content = "Vault timeout saved. Restart YourSafe to apply it.",
                    CloseButtonText = "Got it"
                };
                await App.Services.GetRequiredService<DialogLifetime>().ShowAsync(dialog, CancellationToken.None);
            }
        }
        finally { password = null; savingSettings = false; button.IsEnabled = true; }
    }


    private async void UpgradeKdfButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || !button.IsEnabled) return;
        button.IsEnabled = false;
        var version = ViewModel.LifecycleVersion;
        try
        {
            if (!await dialogs.ConfirmAsync("Upgrade password protection?",
                "This makes guessing your password harder. Your Master Password and saved items stay the same. Upgrade now?", "Upgrade")
                || !ViewModel.IsCurrentUnlock(version)) return;
            if (await ViewModel.Settings.UpgradeKdfAsync(CurrentMasterPassword.Password))
                CurrentMasterPassword.Password = string.Empty;
        }
        finally { button.IsEnabled = !ViewModel.Settings.IsBusy; }
    }

    private async void BackupReminderCreate_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.IsBackupReminderOpen = false;
        ViewModel.Navigate(AppRoute.Backup);
        ApplyRoute(AppRoute.Backup);
        await ViewModel.Backup.LoadAsync();
    }

    private async void OpenIntegrationSettings_Click(object sender, RoutedEventArgs e)
    {
        var version = ViewModel.LifecycleVersion;
        if (!await CanLeaveEditorAsync() || !ViewModel.IsCurrentUnlock(version)) return;
        ClearEditor();
        ViewModel.Navigate(AppRoute.Settings);
        await ViewModel.Settings.LoadAsync();
        if (ViewModel.IsCurrentUnlock(version)) ApplyRoute(AppRoute.Settings);
    }

    private void BackupReminderLater_Click(object sender, RoutedEventArgs e) => ViewModel.IsBackupReminderOpen = false;

    private async void PreviewCsvButton_Click(object sender, RoutedEventArgs e) => await ViewModel.Backup.PreviewCsvAsync();
    private async void ImportCsvButton_Click(object sender, RoutedEventArgs e) => await ViewModel.Backup.ImportCsvAsync();
}
