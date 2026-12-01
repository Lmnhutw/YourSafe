using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using PasswordTool.Core.Models;
using PasswordTool.Presentation;

namespace PasswordTool_WinUI;

public sealed partial class MainPage
{
    private const double EditorTwoColumnWidth = 840;
    private const int DefaultEditorPasswordLength = 20;
    private int editorRevision;
    private CancellationTokenSource? editorScan;
    private bool settingEditorPasswordReveal;

    private bool IsCurrentEditor(long version, int revision) =>
        revision == editorRevision && ViewModel.CurrentRoute == AppRoute.ItemEditor && ViewModel.IsCurrentUnlock(version);

    private void EditorSections_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var wide = e.NewSize.Width >= EditorTwoColumnWidth;
        if (wide == (Grid.GetColumn(EditorSecondaryCards) == 1)) return;
        EditorSecondaryColumn.Width = wide ? new GridLength(2, GridUnitType.Star) : new GridLength(0);
        EditorPrimaryColumn.Width = new GridLength(wide ? 3 : 1, GridUnitType.Star);
        EditorSections.ColumnSpacing = wide ? 20 : 0;
        EditorSections.RowSpacing = wide ? 0 : 16;
        Grid.SetColumn(EditorSecondaryCards, wide ? 1 : 0);
        Grid.SetRow(EditorSecondaryCards, wide ? 0 : 1);
    }

    private bool CanUseEditorShortcuts() =>
        ViewModel.CurrentRoute == AppRoute.ItemEditor && !ViewModel.IsSavingItem && !confirmingEditorDiscard
        && !EditorGroup.IsDropDownOpen && editorScan is null && !App.Services.GetRequiredService<DialogLifetime>().IsDialogOpen;

    private async void SaveEditorShortcut_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!CanUseEditorShortcuts()) return;
        args.Handled = true;
        await SaveEditorAsync();
    }

    private async void CancelEditorShortcut_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!CanUseEditorShortcuts()) return;
        args.Handled = true;
        await CancelEditorAsync();
    }

    private void ResetEditorInteractions()
    {
        editorRevision++;
        var scan = editorScan;
        editorScan = null;
        scan?.Cancel();
        EditorPasswordLength.Value = DefaultEditorPasswordLength;
        EditorPasswordUppercase.IsChecked = EditorPasswordLowercase.IsChecked =
            EditorPasswordDigits.IsChecked = EditorPasswordSymbols.IsChecked = true;
        EditorStrength.Visibility = Visibility.Collapsed;
        EditorStrengthText.Text = string.Empty;
        EditorCopyStatus.Visibility = Visibility.Collapsed;
        EditorCopyStatus.Text = string.Empty;
        SetEditorTotpStatus(string.Empty);
    }

    private void EditorPasswordLength_Changed(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (EditorPasswordLengthLabel is not null)
            EditorPasswordLengthLabel.Text = $"{e.NewValue:0} characters";
    }

    private void EditorPasswordOptions_Changed(object sender, RoutedEventArgs e)
    {
        if (EditorGeneratorError is null) return;
        var hasCharacterGroup = EditorPasswordUppercase.IsChecked == true || EditorPasswordLowercase.IsChecked == true
            || EditorPasswordDigits.IsChecked == true || EditorPasswordSymbols.IsChecked == true;
        EditorGenerateButton.IsEnabled = hasCharacterGroup;
        EditorGeneratorError.Visibility = BoolToVisibility(!hasCharacterGroup);
    }

    private void GeneratePasswordButton_Click(object sender, RoutedEventArgs e)
    {
        if (!IsCurrentEditor(ViewModel.LifecycleVersion, editorRevision) || !EditorGenerateButton.IsEnabled) return;
        var password = passwordGenerator.GeneratePassword(new PasswordGenerationOptions
        {
            Length = (int)EditorPasswordLength.Value,
            IncludeUppercase = EditorPasswordUppercase.IsChecked == true,
            IncludeLowercase = EditorPasswordLowercase.IsChecked == true,
            IncludeDigits = EditorPasswordDigits.IsChecked == true,
            IncludeSymbols = EditorPasswordSymbols.IsChecked == true
        });
        SetEditorPassword(password);
        var strength = passwordGenerator.EstimatePasswordStrength(password);
        var level = strength.Rating switch { "Weak" => 1, "Normal" => 2, "Good" => 3, _ => 4 };
        EditorStrengthSecond.Visibility = BoolToVisibility(level >= 2);
        EditorStrengthThird.Visibility = BoolToVisibility(level >= 3);
        EditorStrengthFourth.Visibility = BoolToVisibility(level >= 4);
        EditorStrengthText.Text = $"Estimated strength: {strength.Rating}";
        EditorStrength.Visibility = Visibility.Visible;
    }

    private async void GenerateEditorPassphrase_Click(object sender, RoutedEventArgs e)
    {
        var version = ViewModel.LifecycleVersion;
        var revision = editorRevision;
        if (!IsCurrentEditor(version, revision)) return;
        var generated = await passwordGeneratorDialog.ShowAsync(startInPassphraseMode: true);
        if (generated is not null && IsCurrentEditor(version, revision))
            SetEditorPassword(generated);
    }

    private void SetEditorUsername(string username)
    {
        EditorUsername.Text = username;
        RefreshEditorUsernameCopyButton();
    }

    private void RefreshEditorUsernameCopyButton()
    {
        if (EditorCopyUsername is not null)
            EditorCopyUsername.IsEnabled = !string.IsNullOrEmpty(EditorUsername.Text);
    }

    private void SetEditorPassword(string password)
    {
        SetEditorPasswordRevealed(false);
        EditorPassword.Password = password;
        RefreshEditorPasswordState();
    }

    private void EditorPassword_Changed(object sender, RoutedEventArgs e)
    {
        if (!settingEditorPasswordReveal) RefreshEditorPasswordState();
    }

    private void RefreshEditorPasswordState()
    {
        if (EditorStrength is not null)
        {
            EditorStrength.Visibility = Visibility.Collapsed;
            EditorStrengthText.Text = string.Empty;
        }
        if (EditorShowPassword is not null)
        {
            var hasPassword = !string.IsNullOrEmpty(EditorPassword.Password);
            if (!hasPassword) SetEditorPasswordRevealed(false);
            EditorShowPassword.IsEnabled = hasPassword;
            EditorCopyPassword.IsEnabled = hasPassword;
        }
        if (editorValidationAttempted) ValidateEditor();
    }

    private void EditorShowPassword_LostFocus(object sender, RoutedEventArgs e) => SetEditorPasswordRevealed(false);

    private void SetEditorPasswordRevealed(bool revealed)
    {
        var mode = revealed ? PasswordRevealMode.Visible : PasswordRevealMode.Hidden;
        if (EditorPassword.PasswordRevealMode == mode) return;
        settingEditorPasswordReveal = true;
        try
        {
            EditorPassword.PasswordRevealMode = mode;
        }
        finally { settingEditorPasswordReveal = false; }
        AutomationProperties.SetItemStatus(EditorShowPassword, revealed ? "Password visible" : "Password hidden");
    }

    private async void EditorCopyButton_Click(object sender, RoutedEventArgs e)
    {
        var password = sender is Button button && button == EditorCopyPassword;
        string ReadValue() => password ? EditorPassword.Password : EditorUsername.Text;
        var value = ReadValue();
        var version = ViewModel.LifecycleVersion;
        var revision = editorRevision;
        bool CanCopy() => IsCurrentEditor(version, revision) && !ViewModel.IsSavingItem && ReadValue() == value;
        if (string.IsNullOrEmpty(value) || !CanCopy()) return;
        try
        {
            await sensitiveClipboard.CopyAsync(value, CanCopy);
            if (!CanCopy()) return;
            EditorCopyStatus.Text = password ? "Password copied." : "Username copied.";
        }
        catch (OperationCanceledException) { return; }
        catch (Exception)
        {
            if (!CanCopy()) return;
            EditorCopyStatus.Text = "The clipboard is unavailable. Try copying again.";
        }
        EditorCopyStatus.Visibility = Visibility.Visible;
    }
}
