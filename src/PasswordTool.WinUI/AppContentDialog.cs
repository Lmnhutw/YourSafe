using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace PasswordTool_WinUI;

internal enum AuthenticationDialogLayout
{
    Verification,
    RecoveryAuthenticator,
    RecoveryExplanation,
    SaveRecoveryKey,
    OnboardingRecoveryKey
}

internal sealed class AppContentDialog : ContentDialog
{
    private readonly AuthenticationDialogLayout? authenticationLayout;

    public bool CompactFooter { get; init; }
    public bool KeyRegistration { get; init; }
    public bool CenterTitle { get; init; }

    public AppContentDialog() { }

    public AppContentDialog(AuthenticationDialogLayout layout)
    {
        authenticationLayout = layout;
        var styles = Application.Current.Resources;
        var verification = layout is AuthenticationDialogLayout.Verification or AuthenticationDialogLayout.RecoveryAuthenticator;
        Style = (Style)styles["AuthenticationDialogStyle"];
        PrimaryButtonStyle = (Style)styles[layout == AuthenticationDialogLayout.RecoveryExplanation
            ? "AuthenticationRecoveryButtonStyle" : "AuthenticationAccentButtonStyle"];
        CloseButtonStyle = (Style)styles[layout switch
        {
            AuthenticationDialogLayout.Verification => "AuthenticationBackButtonStyle",
            AuthenticationDialogLayout.OnboardingRecoveryKey => "AuthenticationOnboardingBackButtonStyle",
            _ => "AuthenticationRecoveryBackButtonStyle"
        }];
        var width = styles[layout switch
        {
            AuthenticationDialogLayout.OnboardingRecoveryKey => "AuthenticationSetupStepWidth",
            AuthenticationDialogLayout.SaveRecoveryKey => "SaveRecoveryKeyDialogWidth",
            _ => verification ? "VerificationDialogWidth" : "RecoveryExplanationDialogWidth"
        }];
        Resources["ContentDialogMinWidth"] = width;
        Resources["ContentDialogMaxWidth"] = width;
        Resources["ContentDialogPadding"] = layout switch
        {
            AuthenticationDialogLayout.OnboardingRecoveryKey => new Thickness(0),
            AuthenticationDialogLayout.Verification => styles["VerificationDialogPadding"],
            AuthenticationDialogLayout.RecoveryAuthenticator => styles["RecoveryAuthenticatorDialogPadding"],
            _ => styles["RecoveryDialogPadding"]
        };
        Resources["ContentDialogTopOverlay"] = styles["AuthenticationTransparentBrush"];

        if (layout == AuthenticationDialogLayout.Verification)
        {
            Resources["ContentDialogSeparatorThickness"] = styles["VerificationDialogSeparatorThickness"];
            Resources["ContentDialogSmokeFill"] = styles["AuthenticationTransparentBrush"];
        }
    }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (authenticationLayout is { } layout)
        {
            ApplyAuthenticationLayout(layout);
            return;
        }

        if (CenterTitle && GetTemplateChild("Title") is ContentControl title)
        {
            title.HorizontalAlignment = HorizontalAlignment.Stretch;
            title.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        }
        if (CompactFooter && GetTemplateChild("CommandSpace") is Grid footer)
        {
            footer.Style = (Style)Application.Current.Resources["AuthenticationRecoveryFooterStyle"];
            footer.ClearValue(Panel.BackgroundProperty);
            footer.ClearValue(Grid.PaddingProperty);
            if (GetTemplateChild("SecondaryButton") is Button secondary)
                secondary.HorizontalAlignment = HorizontalAlignment.Left;
            if (GetTemplateChild("CloseButton") is Button close)
                close.HorizontalAlignment = HorizontalAlignment.Right;
        }
        if (string.IsNullOrEmpty(PrimaryButtonText) || string.IsNullOrEmpty(CloseButtonText)
            || GetTemplateChild("CommandSpace") is not Grid commands) return;

        // Reverse the native footer without mirroring button text or changing dialog results.
        if (KeyRegistration)
        {
            commands.HorizontalAlignment = HorizontalAlignment.Right;
            commands.Width = 228;
            commands.Padding = new Thickness(16, 14, 24, 14);
        }
        commands.FlowDirection = FlowDirection.RightToLeft;
        foreach (var button in commands.Children.OfType<Button>())
        {
            button.FlowDirection = FlowDirection.LeftToRight;
            button.TabIndex = button.Name switch
            {
                "CloseButton" => 0,
                "SecondaryButton" => 1,
                _ => 2
            };
        }
    }

    private void ApplyAuthenticationLayout(AuthenticationDialogLayout layout)
    {
        if (GetTemplateChild("ContentScrollViewer") is ScrollViewer scroll)
            scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;

        if (GetTemplateChild("CommandSpace") is not Grid footer
            || GetTemplateChild("PrimaryButton") is not Button primary
            || GetTemplateChild("CloseButton") is not Button close) return;

        var styles = Application.Current.Resources;
        close.HorizontalAlignment = HorizontalAlignment.Left;
        if (layout != AuthenticationDialogLayout.Verification)
        {
            footer.Style = (Style)styles["AuthenticationRecoveryFooterStyle"];
            footer.ClearValue(Panel.BackgroundProperty);
            footer.ClearValue(Grid.PaddingProperty);
            if (layout == AuthenticationDialogLayout.RecoveryAuthenticator)
            {
                footer.Padding = (Thickness)styles["RecoveryAuthenticatorFooterPadding"];
                close.MinWidth = (double)styles["RecoveryAuthenticatorCancelMinWidth"];
                primary.MinWidth = (double)styles["RecoveryAuthenticatorPrimaryMinWidth"];
            }
            if (layout == AuthenticationDialogLayout.OnboardingRecoveryKey)
                footer.Padding = new Thickness(28, 14, 28, 14);
            Grid.SetColumn(close, 0);
            Grid.SetColumn(primary, footer.ColumnDefinitions.Count - 1);
            primary.HorizontalAlignment = HorizontalAlignment.Right;
            foreach (var button in new[] { close, primary })
            {
                if (layout == AuthenticationDialogLayout.RecoveryExplanation)
                    button.Width = (double)styles["RecoveryExplanationButtonWidth"];
                button.Height = button.MinHeight = (double)styles["RecoveryFooterButtonHeight"];
                button.Padding = (Thickness)styles["RecoveryFooterButtonPadding"];
                button.FontSize = (double)styles["RecoveryFooterButtonFontSize"];
            }
            close.TabIndex = 0;
            primary.TabIndex = 1;
            return;
        }

        footer.Padding = (Thickness)styles["VerificationFooterPadding"];
        footer.RowSpacing = (double)styles["VerificationFooterRowSpacing"];
        footer.RowDefinitions.Clear();
        footer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        footer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetColumnSpan(primary, footer.ColumnDefinitions.Count);
        Grid.SetColumn(close, 0);
        Grid.SetRow(close, 1);
        primary.TabIndex = 0;
        close.TabIndex = 1;
    }
}
