using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Photino.NET;

namespace Context;

/// <summary>
/// The real <see cref="IPdfRenderer"/> on Windows (#339): a WebView2 of its own, made through the
/// <c>WebView2Loader.dll</c> that ships with Photino, in a controller that is never shown (never the app's page), with
/// page scripts off, loads the HTML from a file and prints it to an A4 PDF. Every COM call runs on the window's thread
/// through the window's <c>Invoke</c>, and none of them waits: WebView2 reports back on that thread. The page, the PDF
/// and the web view's own data are in a new folder of its own under the system temp folder, which is removed again on
/// success and on failure.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsPdfRenderer : IPdfRenderer
{
    // Together the longest one render may take: 60 seconds.
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(50);
    private static readonly TimeSpan RemoveLimit = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan RemoveWait = TimeSpan.FromMilliseconds(100);

    private readonly Func<PhotinoWindow?> window;

    public WindowsPdfRenderer(Func<PhotinoWindow?> window)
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

            // From a file, as NavigateToString takes at most 2 MB and a page with images is larger.
            string page = Path.Combine(workFolder, "page.html");
            PrivateFile.Write(page, Encoding.UTF8.GetBytes(html));
            string file = Path.Combine(workFolder, "note.pdf");
            string address = new Uri(page).GetLeftPart(UriPartial.Path); // escaped
            PrintJob job = new PrintJob(shown, Path.Combine(workFolder, "webview"), address, file);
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
            await RemoveWorkFolder(workFolder);
        }
    }

    // The web view's processes end a moment after it is closed and hold their files until then, so it tries again.
    private static async Task RemoveWorkFolder(string workFolder)
    {
        long started = Environment.TickCount64;
        while (Directory.Exists(workFolder))
        {
            try
            {
                Directory.Delete(workFolder, recursive: true);
                return;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                if (Environment.TickCount64 - started >= RemoveLimit.TotalMilliseconds)
                {
                    // Best effort: the folder is in the user's own temp folder.
                    return;
                }
            }

            await Task.Delay(RemoveWait);
        }
    }

    // One render. Every field but the task is touched only on the window's thread; no exception crosses into native code.
    private sealed class PrintJob
    {
        // A4 and its 56 pt margins in inches.
        private const double PageWidth = 595.28 / 72;
        private const double PageHeight = 841.89 / 72;
        private const double Margin = 56.0 / 72;

        // HWND_MESSAGE: a parent that is never on screen.
        private static readonly IntPtr NoScreen = new(-3);

        private readonly PhotinoWindow shown;
        private readonly string userData;
        private readonly string address;
        private readonly string file;
        private readonly TaskCompletionSource done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private IntPtr environment;
        private IntPtr controller;
        private IntPtr view;
        private bool printing;
        private bool ended;

        public PrintJob(PhotinoWindow shown, string userData, string address, string file)
        {
            this.shown = shown;
            this.userData = userData;
            this.address = address;
            this.file = file;
        }

        /// <summary>Ends when the PDF is written, or with the failure.</summary>
        public Task Done => done.Task;

        public void Start() => Step(() => WithHandler<IEnvironmentCompleted>(
            new EnvironmentCompleted(this),
            handler => CreateEnvironment(null, userData, IntPtr.Zero, handler)));

        /// <summary>Lets the web view go on the window's thread.</summary>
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

        private void EnvironmentReady(int result, IntPtr made) => Step(() =>
        {
            Check(result);
            environment = Kept(made);
            WithHandler<IControllerCompleted>(
                new ControllerCompleted(this),
                handler => Method<HandleAndPointer>(environment, 3)(environment, NoScreen, handler));
        });

        private void ControllerReady(int result, IntPtr made)
        {
            if (ended && result >= 0 && made != IntPtr.Zero)
            {
                // Given up while it was made: nobody else closes it.
                _ = Method<NoArgument>(made, 24)(made);
                return;
            }

            Step(() =>
            {
                Check(result);
                controller = Kept(made);
                Check(Method<Number>(controller, 4)(controller, 0)); // put_IsVisible
                Check(Method<OutPointer>(controller, 25)(controller, out view)); // get_CoreWebView2
                TurnOffScripts();
                WithHandler<IProcessFailed>(
                    new ProcessFailed(this),
                    handler => Method<PointerOutToken>(view, 25)(view, handler, out _)); // add_ProcessFailed
                WithHandler<INavigationCompleted>(
                    new NavigationCompleted(this),
                    handler => Method<PointerOutToken>(view, 15)(view, handler, out _)); // add_NavigationCompleted
                Check(Method<Text>(view, 5)(view, address)); // Navigate
            });
        }

        private void TurnOffScripts()
        {
            Check(Method<OutPointer>(view, 3)(view, out IntPtr settings)); // get_Settings
            try
            {
                Check(Method<Number>(settings, 4)(settings, 0)); // put_IsScriptEnabled
                Check(Method<Number>(settings, 6)(settings, 0)); // put_IsWebMessageEnabled
                Check(Method<Number>(settings, 8)(settings, 0)); // put_AreDefaultScriptDialogsEnabled
                Check(Method<Number>(settings, 16)(settings, 0)); // put_AreHostObjectsAllowed
            }
            finally
            {
                _ = Marshal.Release(settings);
            }
        }

        // The page is loaded, or not: prints it once.
        private void Navigated(IntPtr arguments) => Step(() =>
        {
            Check(Method<OutNumber>(arguments, 3)(arguments, out int success)); // get_IsSuccess
            if (success == 0)
            {
                Fail();
                return;
            }

            if (printing)
            {
                return;
            }

            printing = true;
            IntPtr settings = PrintSettings();
            try
            {
                IntPtr printer = As(view, "79c24d83-09a3-45ae-9418-487f32a58740"); // ICoreWebView2_7
                try
                {
                    WithHandler<IPrintToPdfCompleted>(
                        new PrintToPdfCompleted(this),
                        handler => Method<TextAndPointers>(printer, 80)(printer, file, settings, handler)); // PrintToPdf
                }
                finally
                {
                    _ = Marshal.Release(printer);
                }
            }
            finally
            {
                _ = Marshal.Release(settings);
            }
        });

        // A4, portrait, no header or footer. The caller releases it.
        private IntPtr PrintSettings()
        {
            IntPtr maker = As(environment, "e59ee362-acbd-4857-9a8e-d3644d9459a9"); // ICoreWebView2Environment6
            IntPtr settings;
            try
            {
                Check(Method<OutPointer>(maker, 14)(maker, out settings)); // CreatePrintSettings
            }
            finally
            {
                _ = Marshal.Release(maker);
            }

            try
            {
                Check(Method<Number>(settings, 4)(settings, 0)); // put_Orientation: portrait
                Check(Method<Real>(settings, 6)(settings, 1)); // put_ScaleFactor
                Check(Method<Real>(settings, 8)(settings, PageWidth));
                Check(Method<Real>(settings, 10)(settings, PageHeight));
                foreach (int margin in new[] { 12, 14, 16, 18 })
                {
                    Check(Method<Real>(settings, margin)(settings, Margin)); // put_MarginTop, Bottom, Left, Right
                }

                Check(Method<Number>(settings, 20)(settings, 1)); // put_ShouldPrintBackgrounds
                Check(Method<Number>(settings, 24)(settings, 0)); // put_ShouldPrintHeaderAndFooter
                return settings;
            }
            catch (Exception)
            {
                _ = Marshal.Release(settings);
                throw;
            }
        }

        private void Printed(int result, int success) => Step(() =>
        {
            Check(result);
            if (success == 0)
            {
                Fail();
                return;
            }

            done.TrySetResult();
        });

        private void Fail() => done.TrySetException(new InvalidOperationException("The web view made no PDF."));

        private void Step(Action step)
        {
            if (ended)
            {
                return;
            }

            try
            {
                step();
            }
            catch (Exception e)
            {
                done.TrySetException(e);
            }
        }

        private void Release()
        {
            ended = true;
            if (controller != IntPtr.Zero)
            {
                _ = Method<NoArgument>(controller, 24)(controller); // Close
            }

            Free(ref view);
            Free(ref controller);
            Free(ref environment);
        }

        private static void Free(ref IntPtr pointer)
        {
            if (pointer != IntPtr.Zero)
            {
                _ = Marshal.Release(pointer);
                pointer = IntPtr.Zero;
            }
        }

        // WebView2 lends the object only for the callback, so a kept one takes a reference of its own.
        private static IntPtr Kept(IntPtr made)
        {
            if (made == IntPtr.Zero)
            {
                throw new InvalidOperationException("A native object could not be made.");
            }

            _ = Marshal.AddRef(made);
            return made;
        }

        // Another interface of the same object; the caller releases it.
        private static IntPtr As(IntPtr pointer, string type)
        {
            Guid wanted = new Guid(type);
            Check(Marshal.QueryInterface(pointer, in wanted, out IntPtr found));
            return found;
        }

        // Hands WebView2 a handler; it takes a reference of its own.
        private static void WithHandler<T>(T handler, Func<IntPtr, int> call)
            where T : class
        {
            IntPtr pointer = Marshal.GetComInterfaceForObject(handler, typeof(T));
            try
            {
                Check(call(pointer));
            }
            finally
            {
                _ = Marshal.Release(pointer);
            }
        }

        private static void Check(int result) => Marshal.ThrowExceptionForHR(result);

        // The method at a place in the object's COM table (WebView2.h, IUnknown's three included).
        private static T Method<T>(IntPtr pointer, int place)
            where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(
                Marshal.ReadIntPtr(Marshal.ReadIntPtr(pointer), place * IntPtr.Size));

        private sealed class EnvironmentCompleted : IEnvironmentCompleted
        {
            private readonly PrintJob job;

            public EnvironmentCompleted(PrintJob job)
            {
                this.job = job;
            }

            public void Invoke(int result, IntPtr made) => job.EnvironmentReady(result, made);
        }

        private sealed class ControllerCompleted : IControllerCompleted
        {
            private readonly PrintJob job;

            public ControllerCompleted(PrintJob job)
            {
                this.job = job;
            }

            public void Invoke(int result, IntPtr made) => job.ControllerReady(result, made);
        }

        private sealed class NavigationCompleted : INavigationCompleted
        {
            private readonly PrintJob job;

            public NavigationCompleted(PrintJob job)
            {
                this.job = job;
            }

            public void Invoke(IntPtr sender, IntPtr arguments) => job.Navigated(arguments);
        }

        private sealed class PrintToPdfCompleted : IPrintToPdfCompleted
        {
            private readonly PrintJob job;

            public PrintToPdfCompleted(PrintJob job)
            {
                this.job = job;
            }

            public void Invoke(int result, int success) => job.Printed(result, success);
        }

        private sealed class ProcessFailed : IProcessFailed
        {
            private readonly PrintJob job;

            public ProcessFailed(PrintJob job)
            {
                this.job = job;
            }

            public void Invoke(IntPtr sender, IntPtr arguments) => job.Fail();
        }
    }

    // The WebView2 callbacks (WebView2.h); COM asks for them by their id.
    [ComImport]
    [Guid("4e8a3389-c9d8-4bd2-b6b5-124fee6cc14d")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnvironmentCompleted
    {
        public void Invoke(int result, IntPtr made);
    }

    [ComImport]
    [Guid("6c4819f3-c9b7-4260-8127-c9f5bde7f68c")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IControllerCompleted
    {
        public void Invoke(int result, IntPtr made);
    }

    [ComImport]
    [Guid("d33a35bf-1c49-4f98-93ab-006e0533fe1c")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface INavigationCompleted
    {
        public void Invoke(IntPtr sender, IntPtr arguments);
    }

    [ComImport]
    [Guid("ccf1ef04-fd8e-4d5f-b2de-0983e41b8c36")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPrintToPdfCompleted
    {
        public void Invoke(int result, int success);
    }

    [ComImport]
    [Guid("79e0aea4-990b-42d9-aa1d-0fcc2e5bc7f1")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IProcessFailed
    {
        public void Invoke(IntPtr sender, IntPtr arguments);
    }

    // The shapes of the COM methods called above; every one answers an HRESULT.
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int NoArgument(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Number(IntPtr self, int value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Real(IntPtr self, double value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Text(IntPtr self, [MarshalAs(UnmanagedType.LPWStr)] string value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int TextAndPointers(IntPtr self, [MarshalAs(UnmanagedType.LPWStr)] string value, IntPtr first, IntPtr second);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int HandleAndPointer(IntPtr self, IntPtr handle, IntPtr value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int OutPointer(IntPtr self, out IntPtr value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int OutNumber(IntPtr self, out int value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int PointerOutToken(IntPtr self, IntPtr value, out long token);

    [DllImport("WebView2Loader.dll", EntryPoint = "CreateCoreWebView2EnvironmentWithOptions", ExactSpelling = true)]
    private static extern int CreateEnvironment(
        [MarshalAs(UnmanagedType.LPWStr)] string? browserFolder,
        [MarshalAs(UnmanagedType.LPWStr)] string userData,
        IntPtr options,
        IntPtr handler);
}
