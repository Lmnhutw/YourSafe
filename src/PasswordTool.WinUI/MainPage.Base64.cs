using System.Security.Cryptography;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PasswordTool.Presentation;

namespace PasswordTool_WinUI;

public sealed partial class MainPage
{
    private long base64ResultVersion;

    private void Base64GenerationMode_Changed(object sender, RoutedEventArgs args)
    {
        if (Base64GeneratedCard is null) return;

        Base64GeneratedCard.Visibility = BoolToVisibility(Base64GenerationToggle.IsChecked == true);
        ClearBase64Result();
    }

    private void ClearBase64Result()
    {
        if (ToolBase64Status is null) return;

        base64ResultVersion++;
        ToolBase64Result.Text = string.Empty;
        ToolBase64Length.Text = string.Empty;
        ToolBase64Copy.IsEnabled = false;
        ToolBase64Status.IsOpen = false;
        ToolBase64Status.Message = string.Empty;
    }

    private void GenerateToolBase64(string password)
    {
        var bytes = Encoding.UTF8.GetBytes(password);
        try
        {
            var encoded = Convert.ToBase64String(bytes);
            ToolBase64Result.Text = encoded;
            ToolBase64Length.Text = $"UTF-8 Base64 · {encoded.Length:N0} characters";
            ToolBase64Copy.IsEnabled = true;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private async void ToolBase64Copy_Click(object sender, RoutedEventArgs e)
    {
        if (!ToolBase64Copy.IsEnabled) return;

        var value = ToolBase64Result.Text;
        var version = ViewModel.LifecycleVersion;
        var resultVersion = base64ResultVersion;
        bool CanCopy() => value.Length > 0 && resultVersion == base64ResultVersion &&
            ViewModel.IsCurrentUnlock(version) && ViewModel.CurrentRoute == AppRoute.HashTool &&
            Base64GenerationToggle.IsChecked == true &&
            HashModeSelector.SelectedItem == HashModeSelector.Items[0];

        if (!CanCopy()) return;
        ToolBase64Copy.IsEnabled = false;
        try
        {
            await sensitiveClipboard.CopyAsync(value, CanCopy);
            if (CanCopy()) ShowBase64Status("Copied", "Base64 result copied.", InfoBarSeverity.Success);
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (CanCopy()) ShowBase64Status("Copy failed", "The clipboard is unavailable. Try copying again.", InfoBarSeverity.Error);
        }
        finally
        {
            if (CanCopy()) ToolBase64Copy.IsEnabled = true;
        }
    }

    private void ShowBase64Status(string title, string message, InfoBarSeverity severity)
    {
        ToolBase64Status.Title = title;
        ToolBase64Status.Message = message;
        ToolBase64Status.Severity = severity;
        ToolBase64Status.IsOpen = true;
    }
}
