using Orchard.Core.Layout;

namespace Orchard.Core.Tests;

public sealed class FlyoutPlacementTests
{
    private static readonly (int, int, int, int) Screen = (0, 0, 1920, 1080);
    private static readonly (int, int) Size = (320, 300);

    [Fact]
    public void BottomTaskbarSitsAboveItCentredOnTheIcon()
    {
        (int x, int y) = FlyoutPlacement.Place((1500, 1060), (0, 0, 1920, 1032), Screen, Size, 12);
        Assert.Equal(1500 - 160, x);
        Assert.Equal(1032 - 12 - 300, y);
    }

    [Fact]
    public void StaysOnScreenWhenTheIconIsNearTheRightEdge()
    {
        (int x, int y) = FlyoutPlacement.Place((1900, 1060), (0, 0, 1920, 1032), Screen, Size, 12);
        Assert.Equal(1920 - 12 - 320, x);
        Assert.Equal(1032 - 12 - 300, y);
    }

    [Fact]
    public void TopTaskbarSitsBelowIt()
    {
        (int x, int y) = FlyoutPlacement.Place((1500, 20), (0, 48, 1920, 1080), Screen, Size, 12);
        Assert.Equal(1340, x);
        Assert.Equal(60, y);
    }

    [Fact]
    public void LeftAndRightTaskbarsSitBesideThem()
    {
        Assert.Equal((60, 1080 - 12 - 300), FlyoutPlacement.Place((20, 1060), (48, 0, 1920, 1080), Screen, Size, 12));
        Assert.Equal((1872 - 12 - 320, 500 - 150), FlyoutPlacement.Place((1900, 500), (0, 0, 1872, 1080), Screen, Size, 12));
    }

    [Fact]
    public void HiddenTaskbarUsesTheBottomEdge()
    {
        (int x, int y) = FlyoutPlacement.Place((1700, 1079), Screen, Screen, Size, 12);
        Assert.Equal(1700 - 160, x);
        Assert.Equal(1080 - 12 - 300, y);
    }

    [Fact]
    public void WorksOnAScreenLeftOfThePrimary()
    {
        (int x, int y) = FlyoutPlacement.Place((-100, 1060), (-1920, 0, 0, 1032), (-1920, 0, 0, 1080), Size, 12);
        Assert.Equal(-12 - 320, x);
        Assert.Equal(720, y);
    }

    [Fact]
    public void APanelLargerThanTheScreenStartsAtTheTopLeftGap()
    {
        Assert.Equal((12, 12), FlyoutPlacement.Place((100, 100), (0, 0, 300, 200), (0, 0, 300, 240), (400, 400), 12));
    }
}
