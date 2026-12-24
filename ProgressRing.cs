using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Notchion;

public sealed class ProgressRing : FrameworkElement
{
    private static readonly DependencyProperty FractionProperty = DependencyProperty.Register(
        "Fraction", typeof(double), typeof(ProgressRing),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

    public void SetProgress(double fraction, bool animate)
    {
        var old = (double)GetValue(FractionProperty);
        SetValue(FractionProperty, fraction);
        BeginAnimation(FractionProperty, animate ? new DoubleAnimation(old, fraction, TimeSpan.FromMilliseconds(190))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        } : null);
    }

    protected override void OnRender(DrawingContext drawing)
    {
        var fraction = (double)GetValue(FractionProperty);
        var mint = (Brush)FindResource("Mint");
        var pen = new Pen(mint, 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var center = new Point(12, 12);
        drawing.PushTransform(new ScaleTransform(ActualWidth / 24, ActualHeight / 24));
        drawing.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromRgb(61, 77, 77)), 2), center, 10, 10);
        if (fraction >= 1)
        {
            drawing.DrawEllipse(mint, null, center, 11, 11);
            pen.Brush = new SolidColorBrush(Color.FromRgb(17, 42, 35));
        }
        else if (fraction > 0)
        {
            double angle = Math.Tau * fraction;
            var end = new Point(12 + 10 * Math.Sin(angle), 12 - 10 * Math.Cos(angle));
            var arc = new StreamGeometry();
            using (var context = arc.Open())
            {
                context.BeginFigure(new Point(12, 2), false, false);
                context.ArcTo(end, new Size(10, 10), 0, fraction > .5, SweepDirection.Clockwise, true, true);
            }
            drawing.DrawGeometry(null, pen, arc);
        }
        drawing.DrawLine(pen, new Point(7.8, 12.1), new Point(10.8, 15));
        drawing.DrawLine(pen, new Point(10.8, 15), new Point(16.4, 9.1));
        drawing.Pop();
    }
}
