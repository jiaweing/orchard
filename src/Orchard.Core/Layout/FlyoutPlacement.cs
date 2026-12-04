namespace Orchard.Core.Layout;

/// <summary>Where the tray panel goes: against the taskbar, as close to the tray icon as fits on the screen.</summary>
public static class FlyoutPlacement
{
    /// <summary>
    /// Top-left corner for a panel of <paramref name="size"/>, all in screen pixels. The taskbar side is the side on
    /// which the work area is smaller than the screen; with a hidden taskbar the panel sits at the bottom.
    /// </summary>
    /// <param name="cursor">Where the tray icon was clicked.</param>
    /// <param name="work">The screen without the taskbar.</param>
    /// <param name="screen">The whole screen.</param>
    /// <param name="size">Panel width and height.</param>
    /// <param name="gap">Distance to keep from the work area's edges.</param>
    public static (int X, int Y) Place(
        (int X, int Y) cursor,
        (int Left, int Top, int Right, int Bottom) work,
        (int Left, int Top, int Right, int Bottom) screen,
        (int Width, int Height) size,
        int gap)
    {
        int minX = work.Left + gap;
        int maxX = Math.Max(minX, work.Right - gap - size.Width);
        int minY = work.Top + gap;
        int maxY = Math.Max(minY, work.Bottom - gap - size.Height);
        int centredX = Math.Clamp(cursor.X - (size.Width / 2), minX, maxX);
        int centredY = Math.Clamp(cursor.Y - (size.Height / 2), minY, maxY);

        if (work.Bottom < screen.Bottom)
        {
            return (centredX, maxY);
        }

        if (work.Top > screen.Top)
        {
            return (centredX, minY);
        }

        if (work.Left > screen.Left)
        {
            return (minX, centredY);
        }

        if (work.Right < screen.Right)
        {
            return (maxX, centredY);
        }

        return (centredX, maxY);
    }
}
