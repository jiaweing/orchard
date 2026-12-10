using Orchard.UI;

namespace Orchard.Tests;

/// <summary>The switch and slider motion: CSS cubic-bezier(.4, 0, .2, 1), the same curve as the site.</summary>
public class CubicBezierEaseTests
{
    [Theory]
    [InlineData(0.1)]
    [InlineData(0.25)]
    [InlineData(0.5)]
    [InlineData(0.75)]
    [InlineData(0.9)]
    public void Matches_the_curve_sampled_directly(double x)
    {
        // Walk the curve's parameter finely and take the point whose x is closest: an independent reading of the curve.
        double best = double.MaxValue, expected = 0;
        for (int i = 0; i <= 200_000; i++)
        {
            double t = i / 200_000.0;
            double bx = Point(t, 0.4, 0.2);
            if (Math.Abs(bx - x) < best)
            {
                best = Math.Abs(bx - x);
                expected = Point(t, 0, 1);
            }
        }

        Assert.Equal(expected, CubicBezierEase.Solve(x, 0.4, 0, 0.2, 1), 3);
    }

    [Fact]
    public void Starts_at_0_ends_at_1_and_never_goes_back()
    {
        Assert.Equal(0, CubicBezierEase.Solve(0, 0.4, 0, 0.2, 1));
        Assert.Equal(1, CubicBezierEase.Solve(1, 0.4, 0, 0.2, 1));
        double last = 0;
        for (int i = 1; i <= 100; i++)
        {
            double y = CubicBezierEase.Solve(i / 100.0, 0.4, 0, 0.2, 1);
            Assert.True(y >= last, $"y fell at x = {i / 100.0}");
            last = y;
        }
    }

    [Fact]
    public void A_straight_curve_is_linear()
    {
        for (int i = 0; i <= 10; i++)
        {
            Assert.Equal(i / 10.0, CubicBezierEase.Solve(i / 10.0, 1 / 3.0, 1 / 3.0, 2 / 3.0, 2 / 3.0), 4);
        }
    }

    private static double Point(double t, double p1, double p2)
    {
        double u = 1 - t;
        return (3 * u * u * t * p1) + (3 * u * t * t * p2) + (t * t * t);
    }
}
