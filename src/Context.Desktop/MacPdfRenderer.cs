using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Photino.NET;

namespace Context;

/// <summary>
/// The real <see cref="IPdfRenderer"/> on macOS (#339): a <c>WKWebView</c> of its own in a window that is never shown
/// (never the app's page), with page scripts off, loads the HTML; then its print operation saves an A4 PDF without any
/// panel. Every native call runs on the window's thread through the window's <c>Invoke</c>, and none of them waits: the
/// web view and the print operation report back to a small Objective-C delegate made here. Only fixed class names,
/// selectors and constants go to the Objective-C runtime. The PDF is written to a new folder of its own under the
/// system temp folder, which is removed again on success and on failure.
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed class MacPdfRenderer : IPdfRenderer
{
    /// <summary>The longest one render may take.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    private readonly Func<PhotinoWindow?> window;

    public MacPdfRenderer(Func<PhotinoWindow?> window)
    {
        this.window = window;
    }

    public bool Available => true;

    public Task<byte[]> Render(string html) => Task.Run(() => RenderNow(html));

    private async Task<byte[]> RenderNow(string html)
    {
        PhotinoWindow shown = window() ?? throw new InvalidOperationException("There is no window yet.");
        string workFolder = Path.Combine(Path.GetTempPath(), "context-pdf-" + Guid.NewGuid().ToString("N"));
        try
        {
            PrivateFile.CreateFolder(workFolder);
            string file = Path.Combine(workFolder, "note.pdf");
            PrintJob job = new PrintJob(shown, html, file);
            try
            {
                // Invoke waits for the window's thread, so it runs on a pool thread of its own: a stuck window can't
                // hold this render over its limit.
                Task start = Task.Run(() => shown.Invoke(job.Start));
                Task all = Task.WhenAll(start, job.Done);

                // A failure after the limit has nobody waiting for it; it is no error of the app.
                _ = all.ContinueWith(late => _ = late.Exception, TaskScheduler.Default);
                await all.WaitAsync(Limit);
            }
            finally
            {
                _ = Task.Run(job.End);
            }

            return await File.ReadAllBytesAsync(file);
        }
        finally
        {
            RemoveWorkFolder(workFolder);
        }
    }

    private static void RemoveWorkFolder(string workFolder)
    {
        try
        {
            if (Directory.Exists(workFolder))
            {
                Directory.Delete(workFolder, recursive: true);
            }
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            // Best effort: the folder is readable by the user only, and the system empties its temp folder.
        }
    }

    // One render. Every field but the task is touched only on the window's thread; no exception crosses into native code.
    private sealed class PrintJob
    {
        // A4 and its margins in points.
        private const double PageWidth = 595.28;
        private const double PageHeight = 841.89;
        private const double Margin = 56;

        private const nuint Utf8 = 4; // NSUTF8StringEncoding
        private const nuint Buffered = 2; // NSBackingStoreBuffered

        private readonly PhotinoWindow shown;
        private readonly string html;
        private readonly string file;
        private readonly TaskCompletionSource done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private IntPtr handler;
        private IntPtr host;
        private IntPtr view;
        private bool printing;
        private bool ended;

        public PrintJob(PhotinoWindow shown, string html, string file)
        {
            this.shown = shown;
            this.html = html;
            this.file = file;
        }

        /// <summary>Ends when the PDF is written, or with the failure.</summary>
        public Task Done => done.Task;

        // Makes the hidden window and its web view and starts loading the page.
        public void Start()
        {
            if (ended)
            {
                return;
            }

            try
            {
                handler = Delegates.New(this);
                Rect page = new Rect { Width = PageWidth, Height = PageHeight };
                host = Made(SendWindow(
                    Send(Class("NSWindow"), Selector("alloc")),
                    Selector("initWithContentRect:styleMask:backing:defer:"), page, 0, Buffered, true));
                SendVoidFlag(host, Selector("setReleasedWhenClosed:"), false);

                IntPtr configuration = Made(Send(Send(Class("WKWebViewConfiguration"), Selector("alloc")), Selector("init")));
                try
                {
                    IntPtr preferences = Made(Send(configuration, Selector("defaultWebpagePreferences")));
                    SendVoidFlag(preferences, Selector("setAllowsContentJavaScript:"), false);
                    SendVoidWith(
                        configuration, Selector("setWebsiteDataStore:"),
                        Made(Send(Class("WKWebsiteDataStore"), Selector("nonPersistentDataStore"))));
                    view = Made(SendView(
                        Send(Class("WKWebView"), Selector("alloc")), Selector("initWithFrame:configuration:"), page, configuration));
                }
                finally
                {
                    SendVoid(configuration, Selector("release"));
                }

                SendVoidWith(host, Selector("setContentView:"), view);
                SendVoidWith(view, Selector("setNavigationDelegate:"), handler);
                IntPtr text = NewText(html);
                try
                {
                    _ = Made(SendWithTwo(view, Selector("loadHTMLString:baseURL:"), text, IntPtr.Zero));
                }
                finally
                {
                    SendVoid(text, Selector("release"));
                }
            }
            catch (Exception e)
            {
                done.TrySetException(e);
            }
        }

        // The page is loaded: saves it as a PDF, reported by Printed.
        public void Loaded()
        {
            if (ended || printing)
            {
                return;
            }

            try
            {
                IntPtr info = Made(Send(Send(Class("NSPrintInfo"), Selector("alloc")), Selector("init")));
                try
                {
                    SendVoidNumber(info, Selector("setOrientation:"), 0);
                    SendVoidSize(info, Selector("setPaperSize:"), new Size { Width = PageWidth, Height = PageHeight });
                    foreach (string side in new[] { "setTopMargin:", "setBottomMargin:", "setLeftMargin:", "setRightMargin:" })
                    {
                        SendVoidDouble(info, Selector(side), Margin);
                    }

                    SendVoidDouble(info, Selector("setScalingFactor:"), 1);
                    SendVoidFlag(info, Selector("setHorizontallyCentered:"), false);
                    SendVoidFlag(info, Selector("setVerticallyCentered:"), false);
                    SendVoidWith(info, Selector("setJobDisposition:"), AppKitText("NSPrintSaveJob"));
                    IntPtr path = NewText(file);
                    try
                    {
                        IntPtr url = Made(SendWith(Class("NSURL"), Selector("fileURLWithPath:"), path));
                        SendVoidWithTwo(
                            Made(Send(info, Selector("dictionary"))), Selector("setObject:forKey:"), url, AppKitText("NSPrintJobSavingURL"));
                    }
                    finally
                    {
                        SendVoid(path, Selector("release"));
                    }

                    IntPtr operation = Made(SendWith(view, Selector("printOperationWithPrintInfo:"), info));
                    SendVoidFlag(operation, Selector("setShowsPrintPanel:"), false);
                    SendVoidFlag(operation, Selector("setShowsProgressPanel:"), false);

                    // WebKit's print view starts empty, and an empty view prints nothing.
                    SendVoidRect(
                        Made(Send(operation, Selector("view"))), Selector("setFrame:"), new Rect { Width = PageWidth, Height = PageHeight });
                    printing = true;
                    SendVoidRun(
                        operation, Selector("runOperationModalForWindow:delegate:didRunSelector:contextInfo:"),
                        host, handler, Selector(Delegates.DidRun), IntPtr.Zero);
                }
                finally
                {
                    SendVoid(info, Selector("release"));
                }
            }
            catch (Exception e)
            {
                printing = false;
                done.TrySetException(e);
            }
        }

        public void Printed(bool success)
        {
            printing = false;
            if (success)
            {
                done.TrySetResult();
            }
            else
            {
                Fail();
            }

            if (ended)
            {
                // Given up while it printed: only now can its objects go, and not inside their own callback.
                _ = Task.Run(End);
            }
        }

        public void Fail() => done.TrySetException(new InvalidOperationException("The web view made no PDF."));

        // Lets the native objects go on the window's thread; while the print operation still runs, Printed does it later.
        public void End()
        {
            try
            {
                shown.Invoke(Release);
            }
            catch (Exception)
            {
                // The window is gone, and the app with it.
            }
        }

        private void Release()
        {
            ended = true;
            if (printing)
            {
                return;
            }

            if (view != IntPtr.Zero)
            {
                SendVoidWith(view, Selector("setNavigationDelegate:"), IntPtr.Zero);
                SendVoid(view, Selector("stopLoading"));
                SendVoid(view, Selector("release"));
                view = IntPtr.Zero;
            }

            if (host != IntPtr.Zero)
            {
                SendVoid(host, Selector("close"));
                SendVoid(host, Selector("release"));
                host = IntPtr.Zero;
            }

            if (handler != IntPtr.Zero)
            {
                Delegates.Remove(handler);
                SendVoid(handler, Selector("release"));
                handler = IntPtr.Zero;
            }
        }

        // An NSString the caller releases.
        private static IntPtr NewText(string text)
        {
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(text);
            return Made(SendText(
                Send(Class("NSString"), Selector("alloc")), Selector("initWithBytes:length:encoding:"), bytes, (nuint)bytes.Length, Utf8));
        }

        // One of AppKit's own NSString constants.
        private static IntPtr AppKitText(string name) =>
            Made(Marshal.ReadIntPtr(NativeLibrary.GetExport(NativeLibrary.Load(AppKit), name)));
    }

    // The Objective-C class whose objects hear from the web view and the print operation, made once per app run; each
    // object belongs to one PrintJob.
    private static class Delegates
    {
        public const string DidRun = "printOperationDidRun:success:contextInfo:";

        private static readonly ConcurrentDictionary<IntPtr, PrintJob> Jobs = new();

        // Held here for the whole run: native code keeps only the raw function pointers.
        private static readonly TwoArguments Finished = (self, _, _, _) => Job(self)?.Loaded();
        private static readonly ThreeArguments Failed = (self, _, _, _, _) => Job(self)?.Fail();
        private static readonly OneArgument Terminated = (self, _, _) => Job(self)?.Fail();
        private static readonly RunEnded Ran = (self, _, _, success, _) => Job(self)?.Printed(success);

        private static readonly Lazy<IntPtr> Type = new(Register);

        private delegate void OneArgument(IntPtr self, IntPtr selector, IntPtr first);

        private delegate void TwoArguments(IntPtr self, IntPtr selector, IntPtr first, IntPtr second);

        private delegate void ThreeArguments(IntPtr self, IntPtr selector, IntPtr first, IntPtr second, IntPtr third);

        private delegate void RunEnded(
            IntPtr self, IntPtr selector, IntPtr operation, [MarshalAs(UnmanagedType.I1)] bool success, IntPtr context);

        public static IntPtr New(PrintJob job)
        {
            IntPtr made = Made(Send(Send(Type.Value, Selector("alloc")), Selector("init")));
            Jobs[made] = job;
            return made;
        }

        public static void Remove(IntPtr handler) => Jobs.TryRemove(handler, out _);

        private static PrintJob? Job(IntPtr self) => Jobs.TryGetValue(self, out PrintJob? job) ? job : null;

        private static IntPtr Register()
        {
            IntPtr type = Made(AllocateClass(Class("NSObject"), "ContextPdfDelegate", 0));
            Method(type, "webView:didFinishNavigation:", Finished, "v@:@@");
            Method(type, "webView:didFailNavigation:withError:", Failed, "v@:@@@");
            Method(type, "webView:didFailProvisionalNavigation:withError:", Failed, "v@:@@@");
            Method(type, "webViewWebContentProcessDidTerminate:", Terminated, "v@:@");
            Method(type, DidRun, Ran, "v@:@B^v");
            RegisterClass(type);
            return type;
        }

        private static void Method(IntPtr type, string selector, Delegate body, string types)
        {
            if (!AddMethod(type, Selector(selector), Marshal.GetFunctionPointerForDelegate(body), types))
            {
                throw new InvalidOperationException("Can't make the PDF delegate.");
            }
        }
    }

    private static IntPtr Made(IntPtr made) =>
        made != IntPtr.Zero ? made : throw new InvalidOperationException("A native object could not be made.");

    [StructLayout(LayoutKind.Sequential)]
    private struct Size
    {
        public double Width;
        public double Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public double X;
        public double Y;
        public double Width;
        public double Height;
    }

    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private const string AppKit = "/System/Library/Frameworks/AppKit.framework/AppKit";

    [DllImport(ObjC, EntryPoint = "objc_getClass")]
    private static extern IntPtr Class([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(ObjC, EntryPoint = "sel_registerName")]
    private static extern IntPtr Selector([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(ObjC, EntryPoint = "objc_allocateClassPair")]
    private static extern IntPtr AllocateClass(IntPtr parent, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, nuint extra);

    [DllImport(ObjC, EntryPoint = "objc_registerClassPair")]
    private static extern void RegisterClass(IntPtr type);

    [DllImport(ObjC, EntryPoint = "class_addMethod")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool AddMethod(
        IntPtr type, IntPtr selector, IntPtr body, [MarshalAs(UnmanagedType.LPUTF8Str)] string types);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr Send(IntPtr receiver, IntPtr selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendWith(IntPtr receiver, IntPtr selector, IntPtr argument);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendWithTwo(IntPtr receiver, IntPtr selector, IntPtr first, IntPtr second);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendText(IntPtr receiver, IntPtr selector, byte[] bytes, nuint length, nuint encoding);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendWindow(
        IntPtr receiver, IntPtr selector, Rect content, nuint style, nuint backing, [MarshalAs(UnmanagedType.I1)] bool defer);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendView(IntPtr receiver, IntPtr selector, Rect frame, IntPtr configuration);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendVoid(IntPtr receiver, IntPtr selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendVoidWith(IntPtr receiver, IntPtr selector, IntPtr argument);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendVoidWithTwo(IntPtr receiver, IntPtr selector, IntPtr first, IntPtr second);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendVoidFlag(IntPtr receiver, IntPtr selector, [MarshalAs(UnmanagedType.I1)] bool argument);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendVoidNumber(IntPtr receiver, IntPtr selector, nint argument);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendVoidDouble(IntPtr receiver, IntPtr selector, double argument);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendVoidSize(IntPtr receiver, IntPtr selector, Size argument);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendVoidRect(IntPtr receiver, IntPtr selector, Rect argument);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendVoidRun(
        IntPtr receiver, IntPtr selector, IntPtr window, IntPtr handler, IntPtr didRun, IntPtr context);
}
