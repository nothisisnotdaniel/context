namespace Context;

/// <summary>
/// The desktop window's smallest client area (job 836), in device-independent pixels: below it the top bar's Capture
/// icon and its popover no longer fit. Photino's minimum size is the window's outer size, so <see cref="Outer"/> adds
/// the frame around the client area.
/// </summary>
internal static class WindowMinimum
{
    /// <summary>The narrowest client area.</summary>
    public const int ClientWidth = 480;

    /// <summary>The lowest client area.</summary>
    public const int ClientHeight = 360;

    /// <summary>
    /// The outer window size for the minimum client area: the client scaled by <paramref name="scale"/> (device pixels
    /// per device-independent pixel) plus the frame's <paramref name="frameWidth"/> and <paramref name="frameHeight"/>
    /// (outer size minus client size, in the same pixels as the result), each rounded up.
    /// </summary>
    public static (int Width, int Height) Outer(int frameWidth, int frameHeight, double scale) =>
        ((int)Math.Ceiling((ClientWidth * scale) + frameWidth), (int)Math.Ceiling((ClientHeight * scale) + frameHeight));
}
