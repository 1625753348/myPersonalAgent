using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace WorkList;

public partial class ReactorVisual : UserControl
{
    private static readonly TimeSpan PulseDuration = TimeSpan.FromSeconds(3.4);

    public ReactorVisual()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) =>
        {
            UpdatePulse(OuterPulse, TimeSpan.Zero);
            UpdatePulse(InnerPulse, TimeSpan.FromSeconds(1.7));
        };
    }

    private void UpdatePulse(Ellipse ring, TimeSpan delay)
    {
        var scale = (ScaleTransform)ring.RenderTransform;
        if (!IsVisible)
        {
            ring.BeginAnimation(OpacityProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            return;
        }

        var expand = new DoubleAnimation(1.0, 4.1, new Duration(PulseDuration))
        {
            BeginTime = delay,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
        var fade = new DoubleAnimationUsingKeyFrames
        {
            BeginTime = delay,
            Duration = new Duration(PulseDuration),
            RepeatBehavior = RepeatBehavior.Forever
        };
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(0)));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0.65, KeyTime.FromPercent(0.12)));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0.28, KeyTime.FromPercent(0.7)));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(1)));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, expand);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, expand);
        ring.BeginAnimation(OpacityProperty, fade);
    }
}
