using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace PasswordTool_WinUI;

public sealed partial class SignInVerificationContent : UserControl
{
    public SignInVerificationContent() => InitializeComponent();

    internal void ShowRecoverySetup(ImageSource source)
    {
        Heading.Text = "Set up new Authenticator";
        Instructions.Text = "Scan the QR code with your Authenticator app, then verify the 6-digit code.";
        AutomationProperties.SetAutomationId(Error, "TxtRecoveryAuthenticatorError");
        QrImage.Source = source;
        QrPanel.Visibility = Visibility.Visible;
    }

    internal void ClearRecoveryQr() => QrImage.Source = null;
}
