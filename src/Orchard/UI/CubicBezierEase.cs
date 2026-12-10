using System.Windows;
using System.Windows.Media.Animation;

namespace Orchard.UI;

/// <summary>
/// CSS-style cubic-bezier easing for WPF animations. Theme.xaml uses (0.4, 0, 0.2, 1), the same curve as the site, so
/// switches, slider thumbs and buttons move alike in both places. Use it with EasingMode="EaseIn" so the curve is taken
/// as written (WPF's default EaseOut would mirror it).
/// </summary>
public sealed class CubicBezierEase : EasingFunctionBase
{
    public static readonly DependencyProperty X1Property = DependencyProperty.Register(nameof(X1), typeof(double), typeof(CubicBezierEase), new PropertyMetadata(0.4));
    public static readonly DependencyProperty Y1Property = DependencyProperty.Register(nameof(Y1), typeof(double), typeof(CubicBezierEase), new PropertyMetadata(0.0));
    public static readonly DependencyProperty X2Property = DependencyProperty.Register(nameof(X2), typeof(double), typeof(CubicBezierEase), new PropertyMetadata(0.2));
    public static readonly DependencyProperty Y2Property = DependencyProperty.Register(nameof(Y2), typeof(double), typeof(CubicBezierEase), new PropertyMetadata(1.0));

    public double X1 { get => (double)GetValue(X1Property); set => SetValue(X1Property, value); }

    public double Y1 { get => (double)GetValue(Y1Property); set => SetValue(Y1Property, value); }

    public double X2 { get => (double)GetValue(X2Property); set => SetValue(X2Property, value); }

    public double Y2 { get => (double)GetValue(Y2Property); set => SetValue(Y2Property, value); }

    /// <summary>The curve's y for time x (both 0 to 1).</summary>
    internal static double Solve(double x, double x1, double y1, double x2, double y2)
    {
        if (x <= 0)
        {
            return 0;
        }

        if (x >= 1)
        {
            return 1;
        }

        // Find the curve parameter t whose x is the given time (x(t) rises monotonically for x1, x2 in 0..1), then read y(t).
        double lo = 0, hi = 1, t = x;
        for (int i = 0; i < 40; i++)
        {
            double bx = Bezier(t, x1, x2);
            if (Math.Abs(bx - x) < 1e-6)
            {
                break;
            }

            if (bx < x)
            {
                lo = t;
            }
            else
            {
                hi = t;
            }

            t = (lo + hi) / 2;
        }

        return Bezier(t, y1, y2);
    }

    protected override double EaseInCore(double normalizedTime) => Solve(normalizedTime, X1, Y1, X2, Y2);

    protected override Freezable CreateInstanceCore() => new CubicBezierEase();

    private static double Bezier(double t, double p1, double p2)
    {
        double u = 1 - t;
        return (3 * u * u * t * p1) + (3 * u * t * t * p2) + (t * t * t);
    }
}
