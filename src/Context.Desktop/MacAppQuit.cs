using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Context;

/// <summary>
/// The moment a macOS app quits (job 1066). Closing the last window, Quit (Cmd+Q), the Dock's Quit and a logout all end
/// in AppKit's <c>terminate:</c>, which ends the process itself: <c>app.Run()</c> never returns there. So work for the
/// end of the app hangs on AppKit's will-terminate notification, which comes when nothing can cancel the quit any more.
/// An app that is killed or crashes sends none.
/// </summary>
[SupportedOSPlatform("macos")]
internal static class MacAppQuit
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    private const string Notification = "NSApplicationWillTerminateNotification";

    // Kept for the life of the app: AppKit calls back through this pointer.
    private static readonly WillTerminate Callback = OnWillTerminate;

    private static Action? closing;

    private delegate void WillTerminate(IntPtr self, IntPtr selector, IntPtr notification);

    /// <summary>
    /// Has <paramref name="action"/> called on the main thread when the app quits. Call it once. False when macOS
    /// refused; then nothing is called.
    /// </summary>
    public static bool OnQuit(Action action)
    {
        IntPtr type = AllocateClass(GetClass("NSObject"), "ContextQuitObserver", IntPtr.Zero);
        IntPtr center = Send(GetClass("NSNotificationCenter"), RegisterSelector("defaultCenter"));
        if (type == IntPtr.Zero || center == IntPtr.Zero)
        {
            return false;
        }

        IntPtr selector = RegisterSelector("contextWillTerminate:");
        AddMethod(type, selector, Marshal.GetFunctionPointerForDelegate(Callback), "v@:@");
        RegisterClass(type);
        IntPtr text = Marshal.StringToCoTaskMemUTF8(Notification);
        try
        {
            closing = action;
            IntPtr observer = Send(type, RegisterSelector("new"));
            IntPtr name = SendPointer(GetClass("NSString"), RegisterSelector("stringWithUTF8String:"), text);
            if (observer == IntPtr.Zero || name == IntPtr.Zero)
            {
                return false;
            }

            SendObserver(center, RegisterSelector("addObserver:selector:name:object:"), observer, selector, name, IntPtr.Zero);
            return true;
        }
        finally
        {
            Marshal.FreeCoTaskMem(text);
        }
    }

    /// <summary>
    /// From now on the app has <paramref name="seconds"/> left: then the system ends the process, whatever still hangs in
    /// it. Only for an app that is quitting.
    /// </summary>
    public static void EndWithin(uint seconds)
    {
        _ = Alarm(seconds);
    }

    private static void OnWillTerminate(IntPtr self, IntPtr selector, IntPtr notification)
    {
        try
        {
            closing?.Invoke();
        }
        catch (Exception)
        {
            // An exception must not reach AppKit; the app quits as usual.
        }
    }

    [DllImport(ObjC, EntryPoint = "objc_getClass")]
    private static extern IntPtr GetClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(ObjC, EntryPoint = "sel_registerName")]
    private static extern IntPtr RegisterSelector([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(ObjC, EntryPoint = "objc_allocateClassPair")]
    private static extern IntPtr AllocateClass(IntPtr superclass, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, IntPtr extra);

    [DllImport(ObjC, EntryPoint = "objc_registerClassPair")]
    private static extern void RegisterClass(IntPtr type);

    [DllImport(ObjC, EntryPoint = "class_addMethod")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool AddMethod(IntPtr type, IntPtr selector, IntPtr implementation, [MarshalAs(UnmanagedType.LPUTF8Str)] string types);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr Send(IntPtr receiver, IntPtr selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendPointer(IntPtr receiver, IntPtr selector, IntPtr value);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendObserver(IntPtr receiver, IntPtr selector, IntPtr observer, IntPtr method, IntPtr name, IntPtr sender);

    // alarm(2): SIGALRM, which nothing in the app handles, ends the process; a child process doesn't inherit it.
    [DllImport("libc", EntryPoint = "alarm")]
    private static extern uint Alarm(uint seconds);
}
