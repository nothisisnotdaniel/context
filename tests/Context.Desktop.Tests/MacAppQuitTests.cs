using System.Runtime.InteropServices;

namespace Context.Tests;

/// <summary>
/// The macOS quit notification (job 1066). The test posts the notification itself, so no app is started or quit; off
/// macOS there is nothing to test. One test only, because the observer is registered once per process.
/// </summary>
public sealed class MacAppQuitTests
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    [Fact]
    public void OnQuit_CallsTheActionWhenAppKitSaysTheAppTerminates_AndSwallowsAThrow()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        _ = NativeLibrary.Load("/System/Library/Frameworks/Foundation.framework/Foundation");
        int calls = 0;
        Assert.True(MacAppQuit.OnQuit(() =>
        {
            calls++;
            throw new InvalidOperationException("must not reach AppKit");
        }));

        Post("NSApplicationDidResignActiveNotification");
        Assert.Equal(0, calls);

        Post("NSApplicationWillTerminateNotification");
        Assert.Equal(1, calls);
    }

    private static void Post(string notification)
    {
        IntPtr center = Send(GetClass("NSNotificationCenter"), RegisterSelector("defaultCenter"));
        IntPtr name = SendText(GetClass("NSString"), RegisterSelector("stringWithUTF8String:"), notification);
        SendPost(center, RegisterSelector("postNotificationName:object:"), name, IntPtr.Zero);
    }

    [DllImport(ObjC, EntryPoint = "objc_getClass")]
    private static extern IntPtr GetClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(ObjC, EntryPoint = "sel_registerName")]
    private static extern IntPtr RegisterSelector([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr Send(IntPtr receiver, IntPtr selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendText(IntPtr receiver, IntPtr selector, [MarshalAs(UnmanagedType.LPUTF8Str)] string text);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendPost(IntPtr receiver, IntPtr selector, IntPtr name, IntPtr sender);
}
