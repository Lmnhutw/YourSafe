using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using PasswordTool.Core.Models;
using PasswordTool.Core.Services;
using PasswordTool.Presentation;

namespace PasswordTool_WinUI;

internal static class TotpConfigurationDialog
{
    private static StackPanel HeaderWithHelp(string label, string explanation, string helpId)
    {
        var help = (Button)((DataTemplate)Application.Current.Resources["FieldHelpButtonTemplate"]).LoadContent();
        var tooltip = new ToolTip { Content = new TextBlock { Text = explanation, TextWrapping = TextWrapping.Wrap, MaxWidth = 300 } };
        ToolTipService.SetToolTip(help, tooltip);
        AutomationProperties.SetName(help, $"Help: {label}");
        AutomationProperties.SetHelpText(help, explanation);
        AutomationProperties.SetAutomationId(help, helpId);
        help.GotFocus += (_, _) => { if (help.FocusState == FocusState.Keyboard) tooltip.IsOpen = true; };
        help.LostFocus += (_, _) => tooltip.IsOpen = false;
        help.Click += (_, _) => tooltip.IsOpen = true;
        return new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 4,
            Children = { new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center }, help }
        };
    }

    public static async Task<TotpConfiguration?> ShowAsync(TotpConfiguration? existing, string title, string username, string setupKey)
    {
        var shell = App.Services.GetRequiredService<ShellViewModel>();
        var version = shell.LifecycleVersion;
        if (!shell.IsCurrentNormalUnlock(version)) return null;
        var parser = App.Services.GetRequiredService<TotpService>();
        var content = new TotpConfigurationContent();
        var method = content.Method;
        method.Header = HeaderWithHelp("Choose a method", "Get a setup key or link from the website's two-step verification settings.", "HelpTotpInputMethod");
        var secret = content.Secret;
        secret.Password = setupKey;
        setupKey = string.Empty;
        content.SecretHeader.Content = HeaderWithHelp("Secret key", "Can't scan the QR code? Choose manual setup on the website and copy its key here. This private string of letters and numbers is the secret key, not the changing authenticator code.", "HelpTotpSecret");
        content.UriHeader.Content = HeaderWithHelp("Setup link", "Paste a link starting with otpauth://totp/. It contains the secret and settings from the QR code. An ordinary website URL won't work. If no link is available, choose Enter a setup key.", "HelpTotpUri");
        content.IssuerHeader.Content = HeaderWithHelp("Website or service (optional)", "Issuer means the service that gave you the key, such as Google or GitHub. This label helps you recognize the account; it doesn't change the code.", "HelpTotpIssuer");
        content.PeriodHeader.Content = HeaderWithHelp("Code refresh interval (seconds)", "Match the website's interval, usually 30 seconds.", "HelpTotpPeriod");
        var uri = content.Uri;
        var issuer = content.Issuer;
        issuer.Text = existing?.Issuer ?? title;
        var account = content.Account;
        account.Text = existing?.AccountName ?? username;
        var algorithm = content.Algorithm;
        algorithm.ItemsSource = Enum.GetValues<TotpAlgorithm>();
        algorithm.SelectedItem = existing?.Algorithm ?? TotpAlgorithm.Sha1;
        var digits = content.Digits;
        digits.ItemsSource = new[] { 6, 8 };
        digits.SelectedItem = existing?.Digits ?? 6;
        var period = content.Period;
        period.Text = (existing?.Period ?? 30).ToString(CultureInfo.InvariantCulture);
        var advanced = content.Advanced;
        var review = content.Review;
        var secretError = content.SecretError;
        var uriError = content.UriError;
        var algorithmError = content.AlgorithmError;
        var digitsError = content.DigitsError;
        var periodError = content.PeriodError;
        var dialog = new AppContentDialog
        {
            Title = existing is null ? "Add authenticator code" : "Edit authenticator code",
            Content = content,
            PrimaryButtonText = "Apply", CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };
        TotpConfiguration? parsed = null;
        void ClearErrors()
        {
            InlineValidation.ClearError(secret, secretError);
            InlineValidation.ClearError(uri, uriError);
            InlineValidation.ClearError(algorithm, algorithmError);
            InlineValidation.ClearError(digits, digitsError);
            InlineValidation.ClearError(period, periodError);
        }
        bool Parse(bool selectInput)
        {
            parsed = null;
            ClearErrors();
            bool Fail(Control input, TextBlock error, string message)
            {
                InlineValidation.SetError(input, error, message, selectInput);
                return false;
            }
            if (method.SelectedIndex == 1 && !uri.Password.TrimStart().StartsWith("otpauth://", StringComparison.OrdinalIgnoreCase))
            {
                return Fail(uri, uriError, "Paste the full setup link starting with otpauth://totp, or choose Enter a setup key.");
            }
            if (!parser.TryParseWebsiteConfiguration(method.SelectedIndex == 1 ? uri.Password : secret.Password, out var configuration, out var message))
            {
                return method.SelectedIndex == 1 ? Fail(uri, uriError, message) : Fail(secret, secretError, message);
            }
            if (method.SelectedIndex == 0)
            {
                if (secret.Password.TrimStart().StartsWith("otpauth:", StringComparison.OrdinalIgnoreCase))
                {
                    return Fail(secret, secretError, "This is a setup link. Choose Paste a setup link to import its settings.");
                }
                if (algorithm.SelectedItem is not TotpAlgorithm selectedAlgorithm)
                {
                    advanced.IsExpanded = true;
                    return Fail(algorithm, algorithmError, "Choose the algorithm used by the website.");
                }
                if (digits.SelectedItem is not int selectedDigits || selectedDigits is not (6 or 8))
                {
                    advanced.IsExpanded = true;
                    return Fail(digits, digitsError, "Choose 6 or 8 digits to match the website.");
                }
                if (!int.TryParse(period.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) || seconds <= 0)
                {
                    advanced.IsExpanded = true;
                    return Fail(period, periodError, "Enter a refresh interval greater than zero.");
                }
                configuration = configuration! with { Issuer = issuer.Text.Trim(), AccountName = account.Text.Trim(), Algorithm = selectedAlgorithm, Digits = selectedDigits, Period = seconds };
            }
            parsed = configuration;
            review.Text = $"Website or service: {configuration!.Issuer}\nAccount: {configuration.AccountName}\nCode settings will be copied from this link.";
            return true;
        }
        method.SelectionChanged += (_, _) =>
        {
            var importing = method.SelectedIndex == 1;
            content.SecretField.Visibility = content.Manual.Visibility = importing ? Visibility.Collapsed : Visibility.Visible;
            content.UriField.Visibility = review.Visibility = importing ? Visibility.Visible : Visibility.Collapsed;
            parsed = null;
            ClearErrors();
            review.Text = string.Empty;
        };
        secret.PasswordChanged += (_, _) => { parsed = null; InlineValidation.ClearError(secret, secretError); };
        period.TextChanged += (_, _) => { parsed = null; InlineValidation.ClearError(period, periodError); };
        algorithm.SelectionChanged += (_, _) => { parsed = null; InlineValidation.ClearError(algorithm, algorithmError); };
        digits.SelectionChanged += (_, _) => { parsed = null; InlineValidation.ClearError(digits, digitsError); };
        uri.PasswordChanged += (_, _) => { review.Text = string.Empty; InlineValidation.ClearError(uri, uriError); if (uri.Password.Length > 0) Parse(false); };
        dialog.PrimaryButtonClick += (_, args) => args.Cancel = !Parse(true);
        dialog.Opened += (_, _) => secret.Focus(FocusState.Programmatic);
        try
        {
            var result = await App.Services.GetRequiredService<DialogLifetime>().ShowAsync(dialog, CancellationToken.None);
            return result == ContentDialogResult.Primary && shell.IsCurrentNormalUnlock(version) ? parsed : null;
        }
        finally
        {
            secret.Password = uri.Password = string.Empty;
            issuer.Text = account.Text = review.Text = string.Empty;
            parsed = null;
            existing = null;
        }
    }
}
