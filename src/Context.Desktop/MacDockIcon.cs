using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Photino.NET;

namespace Context;

/// <summary>
/// The real <see cref="IAppIcon"/> on macOS (job 663): sets <c>NSApplication.applicationIconImage</c> to the icon with
/// the accent bookmark, from PNG bytes <see cref="AccentIcon"/> made, on the main thread through the window's
/// <c>Invoke</c>. Only fixed class names and selectors go to the Objective-C runtime. The Dock shows it while the app
/// runs; after quitting it shows the bundle's <c>Context.icns</c> again. Before the window exists, without layers, for
/// the accent shown last and on any failure nothing changes.
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed class MacDockIcon : IAppIcon
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    private readonly Func<PhotinoWindow?> window;
    private readonly (IconImage Base, IconImage Bookmark)? layers;
    private readonly object gate = new();
    private string? shown;

    public MacDockIcon(Func<PhotinoWindow?> window, (IconImage Base, IconImage Bookmark)? layers)
    {
        this.window = window;
        this.layers = layers;
    }

    public Task Show(string accent) => Task.Run(() => Apply(accent));

    // Off the caller's thread: the image work, then the one native call on the main thread.
    private void Apply(string accent)
    {
        try
        {
            lock (gate)
            {
                if (layers is not { } parts || window() is not { } shownIn
                    || string.Equals(accent, shown, StringComparison.Ordinal))
                {
                    return;
                }

                byte[] png = AccentIcon.Png(AccentIcon.Compose(parts.Base, parts.Bookmark, accent));
                bool set = false;
                shownIn.Invoke(() => set = SetDockImage(png));
                if (set)
                {
                    shown = accent;
                }
            }
        }
        catch (Exception)
        {
            // The icon stays as it was; the next theme tries again.
        }
    }

    // NSData from the bytes, NSImage from the data, then the application's icon image; both objects made here are
    // released again (the application keeps its own reference to the image).
    private static bool SetDockImage(byte[] png)
    {
        IntPtr data = SendBytes(
            Send(GetClass("NSData"), RegisterSelector("alloc")), RegisterSelector("initWithBytes:length:"), png, (nuint)png.Length);
        if (data == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            IntPtr image = SendWith(Send(GetClass("NSImage"), RegisterSelector("alloc")), RegisterSelector("initWithData:"), data);
            if (image == IntPtr.Zero)
            {
                return false;
            }

            try
            {
                IntPtr application = Send(GetClass("NSApplication"), RegisterSelector("sharedApplication"));
                if (application == IntPtr.Zero)
                {
                    return false;
                }

                SendVoidWith(application, RegisterSelector("setApplicationIconImage:"), image);
                return true;
            }
            finally
            {
                SendVoid(image, RegisterSelector("release"));
            }
        }
        finally
        {
            SendVoid(data, RegisterSelector("release"));
        }
    }

    [DllImport(ObjC, EntryPoint = "objc_getClass")]
    private static extern IntPtr GetClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(ObjC, EntryPoint = "sel_registerName")]
    private static extern IntPtr RegisterSelector([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr Send(IntPtr receiver, IntPtr selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendWith(IntPtr receiver, IntPtr selector, IntPtr argument);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendBytes(IntPtr receiver, IntPtr selector, byte[] bytes, nuint length);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendVoid(IntPtr receiver, IntPtr selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendVoidWith(IntPtr receiver, IntPtr selector, IntPtr argument);
}
