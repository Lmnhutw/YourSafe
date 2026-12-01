using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Automation;
using PasswordTool.Core.Models;
using PasswordTool.Core.Services;
using PasswordTool.Presentation;

namespace PasswordTool_WinUI;

public sealed partial class MainPage
{
    private TotpPanel? activeTotpPanel;
    private Flyout? activeTotpFlyout;
    private readonly TotpService editorTotpService = App.Services.GetRequiredService<TotpService>();
    private int editorTotpRevision;
    private bool editorTotpIsReadOnly;

    private void CloseTotpPanel()
    {
        activeTotpPanel?.Dispose();
        activeTotpPanel = null;
        activeTotpFlyout?.Hide();
        activeTotpFlyout = null;
    }

    private async Task<bool> EnsureTotpUnlockedAsync()
    {
        if (ViewModel.IsTableLocked) await ViewModel.UnlockTableAsync();
        return ViewModel.IsCurrentNormalUnlock(ViewModel.LifecycleVersion);
    }

    private async void CopyTotpRowButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: Guid id, IsEnabled: true } button) return;
        button.IsEnabled = false;
        try
        {
            if (!await EnsureTotpUnlockedAsync()) return;
            await App.Services.GetRequiredService<AppFlowCoordinator>().CopyWebsiteTotpAsync(id);
        }
        catch (OperationCanceledException) { }
        catch (Exception) { await dialogs.ShowErrorAsync("Copy failed", "The verification code could not be copied. Try again."); }
        finally { button.IsEnabled = true; }
    }

    private async void ViewTotpRowButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: Guid id } button) return;
        CloseTotpPanel();
        if (!await EnsureTotpUnlockedAsync()) return;
        var item = ViewModel.Vault.Items.FirstOrDefault(item => item.Id == id && item.HasTotp);
        if (item is null) return;
        var manage = new HyperlinkButton { Content = "Manage verification code →", Padding = new Thickness(0, 4, 0, 4), HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(manage, "Manage verification code");
        var livePanel = activeTotpPanel = new TotpPanel(id, item.Title, item.Username, compact: true, manage: manage);
        var presenterStyle = new Style(typeof(FlyoutPresenter));
        presenterStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(12)));
        var flyout = activeTotpFlyout = new Flyout { Content = livePanel, Placement = FlyoutPlacementMode.Bottom, FlyoutPresenterStyle = presenterStyle };
        var version = ViewModel.LifecycleVersion;
        var manageRequested = false;
        manage.Click += (_, _) => { manageRequested = true; CloseTotpPanel(); };
        flyout.Closed += async (_, _) =>
        {
            livePanel.Dispose();
            flyout.Content = null;
            if (activeTotpFlyout == flyout) { activeTotpFlyout = null; activeTotpPanel = null; }
            if (manageRequested && ViewModel.IsCurrentNormalUnlock(version)) await ManageTotpAsync(id);
        };
        flyout.ShowAt(button);
    }

    private async Task ManageTotpAsync(Guid id)
    {
        CloseTotpPanel();
        if (!await EnsureTotpUnlockedAsync()) return;
        await OpenEditorAsync(id);
        if (ViewModel.CurrentRoute == AppRoute.ItemEditor && editingItemId == id)
        {
            EditorPage.UpdateLayout();
            Control action = editorTotpIsReadOnly ? EditorRemoveTotpButton : EditorTotpSecret;
            action.Focus(FocusState.Programmatic);
            action.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
        }
    }

    private void SetEditorTotpConfiguration(TotpConfiguration? configuration, bool readOnly = false)
    {
        editorTotpRevision++;
        draftTotp = configuration;
        editorTotpIsReadOnly = configuration is not null && readOnly;
        EditorTotpSecret.PasswordRevealMode = editorTotpIsReadOnly ? PasswordRevealMode.Hidden : PasswordRevealMode.Peek;
        EditorTotpSecret.Password = configuration?.Secret ?? string.Empty;
        EditorTotpSecret.IsEnabled = !editorTotpIsReadOnly;
        EditorScanTotpButton.IsEnabled = !editorTotpIsReadOnly && editorScan is null;
        EditorTotpButton.IsEnabled = !editorTotpIsReadOnly;
        EditorRemoveTotpButton.Visibility = BoolToVisibility(configuration is not null);
        if (editorValidationAttempted) ValidateEditor();
    }

    private bool TryReadEditorTotp(out TotpConfiguration? configuration, out string error)
    {
        configuration = null;
        error = string.Empty;
        if (editorTotpIsReadOnly)
        {
            configuration = draftTotp;
            return true;
        }
        var setupKey = EditorTotpSecret.Password;
        if (string.IsNullOrWhiteSpace(setupKey))
        {
            if (draftTotp is null) return true;
            error = "Enter the setup key or choose Remove to delete the verification code.";
            return false;
        }
        if (setupKey.TrimStart().StartsWith("otpauth:", StringComparison.OrdinalIgnoreCase))
        {
            error = "To paste a setup link, open Advanced setup.";
            return false;
        }
        if (!editorTotpService.TryNormalizeWebsiteSecret(setupKey, out var normalized))
        {
            error = "Enter a valid setup key from the website.";
            return false;
        }
        configuration = draftTotp is null
            ? new TotpConfiguration(normalized, EditorItemTitle.Text.Trim(), EditorUsername.Text.Trim())
            : draftTotp with { Secret = normalized };
        return true;
    }

    private void SetEditorTotpStatus(string message)
    {
        if (EditorTotpStatus is null) return;
        EditorTotpStatus.Text = message;
        EditorTotpStatus.Visibility = BoolToVisibility(message.Length != 0);
    }

    private void EditorTotpSecret_Changed(object sender, RoutedEventArgs e)
    {
        editorTotpRevision++;
        SetEditorTotpStatus(string.Empty);
        EditorField_Changed(sender, e);
    }

    private async void EditTotpButton_Click(object sender, RoutedEventArgs e)
    {
        var version = ViewModel.LifecycleVersion;
        var revision = editorRevision;
        if (editorTotpIsReadOnly || editorScan is not null || !IsCurrentEditor(version, revision)
            || !ViewModel.IsCurrentNormalUnlock(version)) return;
        TryReadEditorTotp(out var edited, out _);
        var configuration = await TotpConfigurationDialog.ShowAsync(edited ?? draftTotp, EditorItemTitle.Text,
            EditorUsername.Text, EditorTotpSecret.Password);
        if (configuration is null || !IsCurrentEditor(version, revision) || !ViewModel.IsCurrentNormalUnlock(version)) return;
        SetEditorTotpConfiguration(configuration);
        SetEditorTotpStatus("Authenticator setup updated.");
    }

    private async void RemoveTotpButton_Click(object sender, RoutedEventArgs e)
    {
        var version = ViewModel.LifecycleVersion;
        var revision = editorRevision;
        if (editorScan is not null || draftTotp is null || !IsCurrentEditor(version, revision) || !ViewModel.IsCurrentNormalUnlock(version)) return;
        if (!await dialogs.ConfirmAsync("Remove verification code?", $"Remove the setup key from '{EditorItemTitle.Text}'? You can add a new key before saving.", "Remove")
            || !IsCurrentEditor(version, revision) || !ViewModel.IsCurrentNormalUnlock(version)) return;
        SetEditorTotpConfiguration(null);
        SetEditorTotpStatus(string.Empty);
        EditorTotpSecret.Focus(FocusState.Programmatic);
    }

    private async void ScanTotpButton_Click(object sender, RoutedEventArgs e)
    {
        var version = ViewModel.LifecycleVersion;
        var revision = editorRevision;
        var keyRevision = editorTotpRevision;
        bool CanApplyScan() => IsCurrentEditor(version, revision) && ViewModel.IsCurrentNormalUnlock(version)
            && !editorTotpIsReadOnly && !ViewModel.IsSavingItem && keyRevision == editorTotpRevision;
        if (editorScan is not null || !CanApplyScan()) return;
        using var cancellation = new CancellationTokenSource();
        editorScan = cancellation;
        EditorScanTotpButton.IsEnabled = false;
        SetEditorTotpStatus("Choose the window or display that shows the authenticator QR code.");
        try
        {
            var codes = await TotpQrScreenCapture.ScanAsync(App.WindowHandle, cancellation.Token);
            if (!CanApplyScan()) return;
            if (codes is null)
            {
                SetEditorTotpStatus(string.Empty);
                return;
            }
            var matches = codes
                .Select(code => code.StartsWith("otpauth://totp/", StringComparison.OrdinalIgnoreCase)
                    && editorTotpService.TryParseWebsiteConfiguration(code, out var configuration, out _) ? configuration : null)
                .OfType<TotpConfiguration>().Distinct().Take(2).ToArray();
            if (matches.Length != 1)
            {
                SetEditorTotpStatus(matches.Length == 0
                    ? "No authenticator QR code found. Show the full QR code and try again."
                    : "More than one authenticator QR code was found. Show only the code for this item and try again.");
                return;
            }
            SetEditorTotpConfiguration(matches[0]);
            SetEditorTotpStatus("Authenticator QR code imported.");
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (CanApplyScan())
                SetEditorTotpStatus("Could not scan the screen. Try again or enter the setup key.");
        }
        finally
        {
            if (editorScan == cancellation)
            {
                editorScan = null;
                EditorScanTotpButton.IsEnabled = !editorTotpIsReadOnly;
            }
        }
    }

    private async Task CopyRecoveryCodesAsync(Guid id)
    {
        var flow = App.Services.GetRequiredService<AppFlowCoordinator>();
        var version = ViewModel.LifecycleVersion;
        try
        {
            var codes = await flow.GetRecoveryCodesAsync(id, string.Empty);
            if (ViewModel.IsCurrentUnlock(version))
                await sensitiveClipboard.CopyAsync(string.Join(Environment.NewLine, codes), () => ViewModel.IsCurrentUnlock(version));
        }
        catch (OperationCanceledException) { }
        catch (Exception) { await dialogs.ShowErrorAsync("Copy failed", "Unlock the vault and try again."); }
    }
}
