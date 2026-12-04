using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace PasswordTool_WinUI;

public sealed partial class OnboardingStepHeader : UserControl
{
    internal static readonly TimeSpan TransitionDuration = TimeSpan.FromMilliseconds(220);

    private int currentStep;
    private Storyboard? progressAnimation;

    public OnboardingStepHeader() => InitializeComponent();

    internal void SetStep(int step, bool animate)
    {
        if (step == currentStep && animate) return;
        var (title, next) = step switch
        {
            1 => ("MASTER PASSWORD", "Next: Authenticator"),
            2 => ("AUTHENTICATOR", "Next: Recovery Key"),
            3 => ("RECOVERY KEY", "Final step"),
            _ => throw new ArgumentOutOfRangeException(nameof(step))
        };
        StepLabel.Text = $"STEP {step} OF 3 · {title}";
        NextLabel.Text = next;
        var secondFrom = SecondSegment.ScaleX;
        var thirdFrom = ThirdSegment.ScaleX;
        progressAnimation?.Stop();
        SecondSegment.ScaleX = step >= 2 ? 1 : 0;
        ThirdSegment.ScaleX = step == 3 ? 1 : 0;
        currentStep = step;
        if (!animate) return;

        var storyboard = new Storyboard();
        AddSegmentAnimation(storyboard, SecondSegment, secondFrom);
        AddSegmentAnimation(storyboard, ThirdSegment, thirdFrom);
        progressAnimation = storyboard;
        storyboard.Begin();
    }

    private static void AddSegmentAnimation(Storyboard storyboard, ScaleTransform segment, double from)
    {
        var animation = new DoubleAnimation
        {
            From = from,
            To = segment.ScaleX,
            Duration = new Duration(TransitionDuration),
            EasingFunction = (EasingFunctionBase)Application.Current.Resources["AuthenticationSetupTransitionEasing"],
            FillBehavior = FillBehavior.Stop
        };
        Storyboard.SetTarget(animation, segment);
        Storyboard.SetTargetProperty(animation, nameof(ScaleTransform.ScaleX));
        storyboard.Children.Add(animation);
    }
}
