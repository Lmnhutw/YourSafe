using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace PasswordTool_WinUI;

public sealed partial class SaveRecoveryKeyContent : UserControl
{
    public SaveRecoveryKeyContent() => InitializeComponent();

    internal void ShowOnboardingLayout()
    {
        RecoveryKeyBody.Padding = new Thickness(28, 22, 28, 18);
        CloseButton.Visibility = Visibility.Collapsed;
    }
}
