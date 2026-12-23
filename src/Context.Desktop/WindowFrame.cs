using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Context;

/// <summary>
/// The desktop window's frame (job 836): how much wider and taller the outer window is than its client area, which
/// <see cref="WindowMinimum.Outer"/> adds to the minimum client size. Read-only native calls with fixed names only:
/// on Windows <c>GetWindowRect</c>, <c>GetClientRect</c> and <c>GetDpiForWindow</c> on the window's handle; on macOS
/// <c>+[NSWindow frameRectForContentRect:styleMask:]</c> for Photino's titled, closable, miniaturizable and resizable
/// window. Any failure gives null, and the window keeps today's minimum.
/// </summary>
internal static class WindowFrame
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    // NSWindowStyleMaskTitled | Closable | Miniaturizable | Resizable: Photino's window with the system title bar.
    private const nuint MacStyle = 1 | 2 | 4 | 8;

    /// <summary>The frame in device pixels and the window's scale (its DPI over 96), or null when a call fails.</summary>
    [SupportedOSPlatform("windows")]
    public static (int Width, int Height, double Scale)? Windows(IntPtr window)
    {
        if (window == IntPtr.Zero || !GetWindowRect(window, out Rect outer) || !GetClientRect(window, out Rect client))
        {
            return null;
        }

        uint dpi = GetDpiForWindow(window);
        int width = (outer.Right - outer.Left) - (client.Right - client.Left);
        int height = (outer.Bottom - outer.Top) - (client.Bottom - client.Top);
        if (dpi == 0 || width < 0 || height < 0)
        {
            return null;
        }

        return (width, height, dpi / 96.0);
    }

    /// <summary>The frame in points (the title bar's height on top), or null when AppKit gives no answer.</summary>
    [SupportedOSPlatform("macos")]
    public static (int Width, int Height)? Mac()
    {
        IntPtr windowClass = GetClass("NSWindow");
        if (windowClass == IntPtr.Zero)
        {
            return null;
        }

        IntPtr selector = RegisterSelector("frameRectForContentRect:styleMask:");
        MacRect content = new MacRect { Width = WindowMinimum.ClientWidth, Height = WindowMinimum.ClientHeight };
        MacRect frame = RuntimeInformation.ProcessArchitecture == Architecture.X64
            ? SendRectStret(windowClass, selector, content, MacStyle)
            : SendRect(windowClass, selector, content, MacStyle);
        double width = frame.Width - content.Width;
        double height = frame.Height - content.Height;
        if (double.IsNaN(width) || double.IsNaN(height) || width < 0 || height < 0 || frame.Width <= 0)
        {
            return null;
        }

        return ((int)Math.Ceiling(width), (int)Math.Ceiling(height));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MacRect
    {
        public double X;
        public double Y;
        public double Width;
        public double Height;
    }

    [DllImport("user32.dll", ExactSpelling = true, EntryPoint = "GetWindowRect")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out Rect rect);

    [DllImport("user32.dll", ExactSpelling = true, EntryPoint = "GetClientRect")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr window, out Rect rect);

    [DllImport("user32.dll", ExactSpelling = true, EntryPoint = "GetDpiForWindow")]
    private static extern uint GetDpiForWindow(IntPtr window);

    [DllImport(ObjC, EntryPoint = "objc_getClass")]
    private static extern IntPtr GetClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(ObjC, EntryPoint = "sel_registerName")]
    private static extern IntPtr RegisterSelector([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    // On arm64 an NSRect comes back in registers; on x64 through the hidden return pointer of objc_msgSend_stret.
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern MacRect SendRect(IntPtr receiver, IntPtr selector, MacRect rect, nuint style);

    [DllImport(ObjC, EntryPoint = "objc_msgSend_stret")]
    private static extern MacRect SendRectStret(IntPtr receiver, IntPtr selector, MacRect rect, nuint style);
}
