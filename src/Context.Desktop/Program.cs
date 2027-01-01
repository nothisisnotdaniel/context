using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Extensions.DependencyInjection;
using Photino.Blazor;
using Photino.NET;
using Velopack;

namespace Context;

/// <summary>
/// Wires up the desktop window; reads live in <see cref="DesktopState"/>, changes in <see cref="DesktopActions"/>, the
/// page's editor is reached only through <see cref="EditorInterop"/>, a newer build through <see cref="StartupUpdate"/>,
/// the OS default editor through <see cref="ShellNoteLauncher"/>, system notifications through
/// <see cref="SystemNotifier"/>, the OS key store for sensitive notes through
/// <see cref="IKeyStore"/>, unexpected errors through <see cref="CrashLog"/>; the graph it opens through
/// <see cref="GraphStart"/> (job 666).
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // Job 1173: CONTEXT_DESKTOP_HOME starts the app on a throwaway folder (docs/testing.md). Decided before anything
        // else, so a value that can't be used ends the app before it touches the user's own folder.
        DesktopHome home = DesktopHome.Resolve(
            Environment.GetEnvironmentVariable(DesktopHome.VariableName), NoteStore.DefaultFolder());
        if (home.Refusal is string refusal)
        {
            if (OperatingSystem.IsWindows())
            {
                ParentConsole.Attach();
            }

            Console.Error.WriteLine(refusal);
            return 1;
        }

        // The one app folder from here on, and the gate every part outside it goes through.
        string appFolder = home.Folder;
        OutsideParts outside = new OutsideParts(off: home.IsTest);

        // Job 1066: a build downloaded earlier is put in place here, unless another copy is open (the updater would
        // replace it, on Windows also end it) or, on macOS, that would need an administrator password.
        using RunningCopies copies = RunningCopies.Enter(Environment.ProcessPath);
        if (!home.IsTest)
        {
            VelopackApp.Build().SetAutoApplyOnStartup(copies.AloneAtStart && MacAppBundle.CanReplaceRunning()).Run();
        }

        // The crash log (job 237): an unexpected error is written to <data folder>/.logs, and the session marker there
        // notices an exit that left no exception (a hard kill or a stopped web view). The handlers never throw.
        CrashLog crashLog = new CrashLog(
            appFolder,
            () => DateTime.UtcNow,
            StartupUpdate.CurrentVersion,
            RuntimeInformation.OSDescription + " " + RuntimeInformation.ProcessArchitecture,
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            crashLog.Write("unhandled", e.ExceptionObject as Exception ?? new InvalidOperationException("A non-exception object was thrown."));
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            crashLog.Write("unobserved-task", e.Exception);
            e.SetObserved();
        };

        // Job 334: how the app ends is recorded in the session while it still runs, so the next start's unclean-exit
        // log can name it. A normal exit raises ProcessExit after End(), which then records nothing.
        AppDomain.CurrentDomain.ProcessExit += (_, _) => crashLog.RecordExit(ExitReason.ProcessExit);

        // A second copy (job 315): the running lock is taken before anything else, and only the copy that holds it
        // reads and writes the crash session, so a second start files no false unclean-exit log. On Windows a second
        // start leaves a show request for the open window and exits at once.
        // Job 518: on Windows the second copy lets the running one take the foreground before it hands over.
        Action<int> allowForeground = _ => { };
        if (OperatingSystem.IsWindows())
        {
            allowForeground = WindowsFrontWindow.AllowForeground;
        }

        DesktopStart start = DesktopStartup.Begin(appFolder, crashLog, OperatingSystem.IsWindows(), allowForeground);
        if (start.HandOver)
        {
            return 0;
        }

        // Job 334: the Windows session ending (logoff, shutdown or restart, an installer's close) is recorded too.
        if (OperatingSystem.IsWindows())
        {
            _ = new SessionEndWatcher(crashLog).Start();
        }

        using FileStream? runningLock = start.Lock;
        CrashHint? crashHint = start.Hint;

        static DateOnly Today() => DateOnly.FromDateTime(DateTime.Now);

        // The OS key store for sensitive notes; other systems have none.
        IKeyStore KeyStore()
        {
            return outside.KeyStore(() =>
            {
                if (OperatingSystem.IsWindows())
                {
                    return new WindowsKeyStore();
                }

                if (OperatingSystem.IsMacOS())
                {
                    return new MacKeyStore();
                }

                return new UnsupportedKeyStore();
            });
        }

        // A Pro licence item (job 367): the Keychain or the Credential Manager; other systems have none. Job 634: the
        // Context Pro item, and the old licence item the key is moved from once at start.
        ILicenceStore LicenceStore(string macService, string windowsTarget)
        {
            return outside.LicenceStore(() =>
            {
                if (OperatingSystem.IsWindows())
                {
                    return new WindowsLicenceStore(windowsTarget);
                }

                if (OperatingSystem.IsMacOS())
                {
                    return new MacLicenceStore(macService, Environment.ProcessPath);
                }

                return new UnsupportedLicenceStore();
            });
        }

        // Classic Outlook's COM interface, read-only; other systems have none.
        IOutlookSource Outlook()
        {
            return outside.Outlook(() =>
            {
                if (OperatingSystem.IsWindows())
                {
                    return new OutlookComSource();
                }

                return new UnsupportedOutlookSource();
            });
        }

        // The screenshot hotkey's area picker and the hotkey itself (job 260): macOS only; other systems have neither.
        IScreenCapture? ScreenCapture(string root)
        {
            return outside.ScreenCapture(() =>
            {
                if (OperatingSystem.IsMacOS())
                {
                    return new MacScreenCapture(root);
                }

                return null;
            });
        }

        // The hidden web view that makes a shared note's PDF (#339); Linux has none.
        static IPdfRenderer PdfRenderer(Func<PhotinoWindow?> window)
        {
            if (OperatingSystem.IsWindows())
            {
                return new WindowsPdfRenderer(window);
            }

            if (OperatingSystem.IsMacOS())
            {
                return new MacPdfRenderer(window);
            }

            return new UnsupportedPdfRenderer();
        }

        // Job 663: the running app's icon with the bookmark in the theme's accent: the Dock icon on macOS, else the
        // window icon from <app folder>/.desktop (job 666: next to the open requests, whatever graph is open; a graph
        // switch restarts the app). It reaches the window through the getter once the window exists.
        static IAppIcon RunningIcon(string root, Func<PhotinoWindow?> window, (IconImage Base, IconImage Bookmark)? layers)
        {
            if (OperatingSystem.IsMacOS())
            {
                return new MacDockIcon(window, layers);
            }

            return new WindowAppIcon(root, OperatingSystem.IsWindows(), window, layers);
        }

        // Each hotkey with its own id (job 282), so the screenshot and the command bar presses stay apart.
        IGlobalHotkey? Hotkey(uint keyCode, uint modifiers, uint id)
        {
            return outside.Hotkey(() =>
            {
                if (OperatingSystem.IsMacOS())
                {
                    return new MacGlobalHotkey(keyCode, modifiers, id);
                }

                return null;
            });
        }

        // Brings the window to the front on a show request (job 315, job 518): through Win32 on Windows, where the
        // second copy granted the foreground first (DesktopStartup), else exactly job 315's Photino calls.
        static IFrontWindow FrontWindow(PhotinoWindow shown)
        {
            if (OperatingSystem.IsWindows())
            {
                return new WindowsFrontWindow(shown);
            }

            return new PhotinoFrontWindow(shown);
        }

        // The window's own title bar (job 583): the Windows App SDK's on the Windows build, else the system's.
        static ITitleBar TitleBar()
        {
#if WINDOWS
            if (OperatingSystem.IsWindows())
            {
                return new WindowsTitleBar();
            }
#endif
            return new NoTitleBar();
        }

        // Job 666: the graph is the saved choice of <app folder>/graphs.json (no flag, no variable), checked before any
        // store is built. The crash log, the running lock, the open requests and the update log stay in the app folder.
        // Job 1173: every other graph lies outside a test start's folder, so there only default opens.
        GraphRegistry graphs = new GraphRegistry(appFolder) { OnlyDefault = home.IsTest };

        // Job 945 (#221): one reminder notifier per app run, outside StartData, so a graph opened again keeps it; a
        // failed or hung helper writes at most one line to <app folder>/.logs/notify.log.
        NotifyLog notifyLog = new NotifyLog(appFolder, () => DateTime.UtcNow);
        INotifier notifier = outside.Notifier(() =>
        {
            return new SystemNotifier(notifyLog.Write);
        });
        GraphStart graphStart = new GraphStart(graphs);
        GraphResolution first = graphStart.TryOpen();
        bool openedAtOnce = first.Kind == GraphResolveKind.Opened && first.Root is not null;
        PhotinoGraphPrompt graphPrompt = new PhotinoGraphPrompt(openedAtOnce);

        using SocketsHttpHandler http = outside.CalendarHandler();

        // Page titles for pasted links (job 244, only when the setting is on): a handler of its own, without cookies or
        // credentials, so nothing of the calendar feed's is shared; it never connects to a local or private address
        // and ignores the system proxy (job 907), at most 3 fetches run at once and each is cut off after 3 s.
        using SocketsHttpHandler titleHttp = PageTitleFetcher.CreateHandler();
        PageTitleFetcher pageTitles = new PageTitleFetcher(titleHttp, TimeSpan.FromSeconds(3));

        // Job 992: the Azure DevOps work item status (only when the setting is on): a handler of its own without
        // cookies, credentials, proxy or redirects, through the same guarded connect step, so the token's Basic header
        // never leaves the Azure DevOps host; the token stays in its own key store item and is read at lookup time.
        ILicenceStore devOpsToken = LicenceStore(DevOpsTokenNames.MacService, DevOpsTokenNames.WindowsTarget);
        using SocketsHttpHandler devOpsHttp = DevOpsLookup.CreateHandler();
        DevOpsLookup devOps = new DevOpsLookup(devOpsHttp, devOpsToken, () => DateTime.UtcNow, TimeSpan.FromSeconds(5));

        // Job 1087: the AI requests (off in every graph until it is turned on there; each one is asked about first): the
        // key stays in its own key store item, the handler follows the lookup's rules, and a failed request writes one
        // line to <app folder>/.logs/ai.log. The layer itself is built per graph in StartData.
        ILicenceStore claudeKey = LicenceStore(AiKeyNames.MacService, AiKeyNames.WindowsTarget);
        using SocketsHttpHandler aiHttp = ClaudeClient.CreateHandler();
        AiLog aiLog = new AiLog(appFolder, () => DateTime.UtcNow);
        SensitiveSession session = new SensitiveSession(() => DateTime.UtcNow);

        // The graph's state and actions exist once its stores are built (at once, or after the start-up prompt); the
        // page asks for them only then (App shows Main only after the prompt opened).
        GraphData? data = null;

        PhotinoBlazorAppBuilder builder = PhotinoBlazorAppBuilder.CreateDefault(args);
        builder.Services.AddSingleton(_ => data?.State ?? throw new InvalidOperationException("The graph is not open."));
        builder.Services.AddSingleton(crashLog);
        if (crashHint is not null)
        {
            builder.Services.AddSingleton(crashHint);
        }

        builder.Services.AddSingleton(_ => data?.Changes ?? throw new InvalidOperationException("The graph is not open."));
        builder.Services.AddSingleton(graphPrompt);
        // Job 396: what this start's update check found, shown in Settings' Version section.
        UpdateStatus updateStatus = new UpdateStatus();
        builder.Services.AddSingleton(updateStatus);
        // Job 455: the status bar along the bottom of the window; every feedback message goes there.
        // Job 1077: with the pause after which it stops offering Undo.
        builder.Services.AddSingleton<IUndoPause>(new UndoPause());
        builder.Services.AddSingleton<StatusBar>();
        // Job 1150: every open dialog counts itself here; Back and Forward wait for it.
        builder.Services.AddSingleton<OpenDialogs>();
        builder.Services.AddTransient<EditorInterop>();
        builder.Services.AddSingleton<IAutoSavePause>(new AutoSavePause());
        // Job 492: the pause before the top bar's Search popover searches as you type.
        builder.Services.AddSingleton<ISearchPause>(new SearchPause());
        // Filled in once the window exists; the guard only calls it after a save-first finished.
        PhotinoWindow? window = null;
        CloseGuard closeGuard = new CloseGuard(() => window?.Invoke(() => window.Close()));
        builder.Services.AddSingleton(closeGuard);
        builder.Services.AddSingleton(RunningIcon(appFolder, () => window, AppIcon.Layers(AppContext.BaseDirectory)));
        // One per app run (#339); it reaches the window through the getter, only when a PDF is made.
        IPdfRenderer pdfRenderer = PdfRenderer(() => window);
        PhotinoFileDialog dialog = new PhotinoFileDialog();
        builder.Services.AddSingleton<IFileDialog>(dialog);
        // The command bar's way into Main (job 282): Main registers its runner for todo, note and capture lines.
        CommandBarContext commandBarContext = new CommandBarContext();
        builder.Services.AddSingleton(commandBarContext);
        // Job 583: Main starts the page's title bar reports only when this one is active.
        ITitleBar titleBar = TitleBar();
        builder.Services.AddSingleton(titleBar);
        builder.RootComponents.Add<App>("app");
        PhotinoBlazorApp app = builder.Build();

        // Release builds never offer Inspect or dev tools. Right-click menus are handled by the page: the page's
        // contextmenu listener is the only mechanism; the platform switch would also remove the text-field menu.
#if DEBUG
        const bool DevTools = true;
#else
        const bool DevTools = false;
#endif
        app.MainWindow
            .SetTitle(GraphStart.Title(
                openedAtOnce ? first.Name ?? GraphRegistry.DefaultName : GraphRegistry.DefaultName, home.IsTest))
            .SetSize(1100, 750)
            .SetGrantBrowserPermissions(false)
            .SetDevToolsEnabled(DevTools);
        // Job 840: on Windows the sandboxed Mermaid frame stays in the page's WebView2 process, so the app itself
        // answers its mermaid-frame.js request (WebViewArguments); the macOS window passes no browser arguments.
        if (OperatingSystem.IsWindows())
        {
            app.MainWindow.SetBrowserControlInitParameters(WebViewArguments.Windows);
        }

        // Job 1173: Photino's own notifications write a Start menu link on Windows, and its web view keeps its profile in
        // a folder the user's copy shares; a test start has neither.
        if (home.IsTest)
        {
            app.MainWindow.SetNotificationsEnabled(false);
            if (OperatingSystem.IsWindows())
            {
                app.MainWindow.SetTemporaryFilesPath(Path.Combine(appFolder, ".webview"));
            }
        }

        // Job 836: once the window exists, its smallest client area is 480 x 360 (WindowMinimum); a failure keeps the
        // system's minimum and never stops start-up.
        app.MainWindow.RegisterWindowCreatedHandler((_, _) => SetMinimumSize(app.MainWindow));
        // The window icon (job 284) comes only from the app's own folder; a missing file or a Photino failure keeps
        // the default icon and never stops start-up.
        string? iconFile = AppIcon.File(AppContext.BaseDirectory, OperatingSystem.IsWindows());
        if (iconFile is not null)
        {
            try
            {
                app.MainWindow.SetIconFile(iconFile);
            }
            catch (Exception)
            {
                // The default icon stays.
            }
        }

        dialog.Window = app.MainWindow;
        window = app.MainWindow;
#if WINDOWS
        // Set up once Photino has created the window; a failure there keeps the system title bar.
        if (titleBar is WindowsTitleBar windowsTitleBar)
        {
            windowsTitleBar.Attach(app.MainWindow);
        }
#endif

        // Closing with unsaved changes cancels the close and saves first (CloseGuard; the save runs asynchronously, so
        // this handler never waits on the Blazor dispatcher); after the save, or Discard, the guard closes the window
        // again. An open sensitive note is locked when the window does close and after five minutes without use.
        app.MainWindow.RegisterWindowClosingHandler((_, _) =>
        {
            if (closeGuard.Closing())
            {
                return true;
            }

            session.Lock();
            return false;
        });
        using Timer idle = new Timer(_ => session.Tick(), null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(15));

        // Builds the graph's stores, state and actions and starts its timers and watchers (everything but the hotkeys,
        // which StartHotkeys registers on the window's thread).
        GraphData StartData(GraphResolution graph)
        {
            string folder = graph.Root ?? appFolder;
            // #602: deletes, seals, renames and moves remove or move the note's Logseq-notation backup copies.
            NoteStore notes = new NoteStore(folder) { BackupPaths = JournalDirectory.RealPaths };
            TagIndex index = new TagIndex(folder);
            TodoStore todos = new TodoStore(folder);
            CalendarStore calendar = new CalendarStore(folder, TimeZoneInfo.Local);
            CalendarLink calendarLink = new CalendarLink(folder);
            CalendarFeed feed = new CalendarFeed(folder, calendarLink, http, () => DateTime.UtcNow);
            DesktopState state = new DesktopState(
                notes, todos, index, calendar, feed, Today, () => DateTime.UtcNow, KeyStore(), session, calendarLink, Outlook(),
                pageTitles: pageTitles,
                pro: Pro.ForBuild(LicenceStore(LicenceStoreNames.MacService, LicenceStoreNames.WindowsTarget)),
                activationFile: outside.ActivationFile(() => new LicenceActivationFile(LicenceActivationFile.DefaultFolder(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)))),
                oldLicenceStore: LicenceStore(LicenceStoreNames.OldMacService, LicenceStoreNames.OldWindowsTarget))
            {
                Graphs = graphs,
                ActiveGraph = graph.Name ?? GraphRegistry.DefaultName,
                DevOps = devOps,
                DevOpsToken = devOpsToken,
                Ai = new AiRequests(
                    notes, new SettingsStore(folder), claudeKey, aiHttp, TimeSpan.FromMinutes(2), aiLog.Write,
                    () => DateTime.UtcNow),
                ClaudeKey = claudeKey,
                VerdictFolder = outside.OtherAppFolder(
                    () => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData) is { Length: > 0 } appData
                        ? Path.Combine(appData, "Verdict")
                        : null),
            };
            DesktopActions actions = new DesktopActions(
                notes, todos, state, new ShellNoteLauncher(), calendarLink, feed, () => DateTime.Now, calendar,
                notifier, ScreenCapture(folder), new ShellUrlLauncher(), pdfRenderer);
            actions.Changelog = ShippedChangelog.Of(typeof(ShippedChangelog).Assembly);
            GraphData started = new GraphData(state, actions);

            // Job 634: a licence in the old licence item moves to the Context Pro item once, before the app shows, so
            // nobody activates again; a failure keeps the old item and the app starts as usual.
            actions.MovePro().GetAwaiter().GetResult();

            // Old "- [ ]" note todos become "- { }" once per data folder (job 329), then every box its Logseq keyword
            // (job 602), before the todo migrate, the watcher and the first refresh, so the first index sync already sees
            // them as todos; Main shows the result.
            actions.ConvertTodoMarkers().GetAwaiter().GetResult();

            // Job 343's "#!d" decision markers become "!d <prefix>-<n>" once per data folder (job 349), before the first
            // refresh and the first numbering; the old bytes of each rewritten note are kept as a version.
            actions.MigrateDecisions().GetAwaiter().GetResult();

            // Job 349: the clash lines Main shows; a clash stored by another process is found here.
            state.CheckDecisionClashes();

            // Todos stored without a usable id get their derived ids written once, before the watcher and the first
            // refresh; an unreadable file is left alone and shows as unreadable.
            todos.Migrate();

            // The automatic write, always through DesktopActions. Once now, then on its own timer (never from
            // DesktopState, the watcher or Tick): the morning briefing (written once a day at a weekday start, see
            // Briefing.ShouldCreate).
            static Task AutoWrites(DesktopActions actions) => actions.AutoBriefing();

            // The timed-todo reminders, also through DesktopActions: once now, before the automatic writes (so a todo
            // whose time passed while the app was closed shows at start), then on their own timer, half an interval after
            // the briefing timer so the two rarely meet (a call refused as busy is retried on the next tick). Between
            // them, once at start only, today's daily note is made sure of (created when missing) and offered to Main,
            // which opens it while nothing else is shown (job 1062: at a new release's first start its changelog note is
            // written too and offered instead); then (job 1005) the On this day banner is offered when its
            // setting asks for it (its last-shown day is the only write). Job 1004: flagged Inbox mail (opt-in) is
            // added to the inbox last at start, then on its own timer (it does nothing while the setting or Outlook
            // is off).
            _ = actions.AutoReminders()
                .ContinueWith(_ => actions.AutoOpenToday(), TaskScheduler.Default).Unwrap()
                .ContinueWith(_ => actions.AutoOnThisDay(), TaskScheduler.Default).Unwrap()
                .ContinueWith(_ => AutoWrites(actions), TaskScheduler.Default).Unwrap()
                .ContinueWith(_ => actions.AutoFlaggedMail(), TaskScheduler.Default).Unwrap();
            _ = started.Own(new Timer(
                _ => _ = AutoWrites(actions), null, DesktopActions.DayEndInterval, DesktopActions.DayEndInterval));
            _ = started.Own(new Timer(
                _ => _ = actions.AutoReminders(), null, DesktopActions.ReminderInterval / 2, DesktopActions.ReminderInterval));
            _ = started.Own(new Timer(
                _ => _ = actions.AutoFlaggedMail(), null, DesktopActions.FlaggedMailInterval, DesktopActions.FlaggedMailInterval));

            DataWatcher watcher = started.Own(new DataWatcher(folder, state));
            watcher.Start();

            // Job 1136: what Verdict does with a sent question shows without a click.
            if (state.VerdictFolder is string verdictFolder)
            {
                VerdictWatcher verdict = started.Own(new VerdictWatcher(verdictFolder, state));
                verdict.Start();
            }

            // Work item pages from the command line (job 280): while the app runs it holds <app folder>/.desktop/
            // running.lock open (taken at start, see DesktopStartup), so `context item <n> --open` knows not to start a
            // second copy and only leaves its request, which this watcher reads, deletes and hands to the actions (Main
            // then opens the page). Job 666: the request lives in the app folder whatever graph is open; the command line
            // only leaves one for the saved graph. When the lock can't be taken the app runs without it; the command line
            // then starts the app again, which only brings it to the front on macOS. A show request from a second copy
            // on Windows (job 315) brings this window to the front (job 518: FrontRaise restores, raises or flashes it).
            OpenRequestWatcher openRequests = started.Own(new OpenRequestWatcher(appFolder));
            openRequests.ItemRequested += item => _ = actions.OpenRequestedItem(item);
            IFrontWindow front = FrontWindow(app.MainWindow);
            openRequests.ShowRequested += () => FrontRaise.Bring(front);
            openRequests.Start();

            // Screenshots into the inbox (job 260): the watched folder from the settings page follows every state
            // change. Writes go only through the actions.
            ScreenshotFolderWatcher screenshots = started.Own(new ScreenshotFolderWatcher(
                new SettingsStore(folder), state, (path, lastTry) => actions.ImportScreenshot(path, lastTry)));
            screenshots.Start();
            return started;
        }

        // On macOS Control+Option+Shift+S opens the screenshot area picker (job 260), and Control+Option+Space the command
        // bar (job 282), a small window that runs Context's todo, note and capture lines through Main's hook. Registered
        // on the window's thread.
        void StartHotkeys(GraphData started, DesktopActions actions)
        {
            IGlobalHotkey? hotkey = Hotkey(GlobalHotkeys.KeyS, GlobalHotkeys.ScreenshotModifiers, GlobalHotkeys.ScreenshotId);
            ScreenshotHotkey? screenshotHotkey =
                hotkey is null ? null : started.Own(new ScreenshotHotkey(hotkey, () => actions.CaptureScreenshot()));
            _ = screenshotHotkey?.Register();

            PhotinoCommandBarWindow commandBar = new PhotinoCommandBarWindow(
                app.MainWindow,
                () => new CommandBarHost(commandBarContext, Task.Delay));
            IGlobalHotkey? barHotkey = Hotkey(GlobalHotkeys.KeySpace, GlobalHotkeys.CommandBarModifiers, GlobalHotkeys.CommandBarId);
            CommandBarHotkey? commandBarHotkey = barHotkey is null ? null : started.Own(new CommandBarHotkey(barHotkey, commandBar));
            _ = commandBarHotkey?.Register();
            _ = started.State.Refresh();
        }

        if (openedAtOnce)
        {
            data = StartData(first);
            StartHotkeys(data, data.Changes);
        }
        else
        {
            // Job 666: the saved graph can't be opened. The window shows the prompt (GraphPromptView); its answer is
            // waited for on a pool thread, never the window's. Open default saves default and starts on it; Quit closes the
            // window with nothing written.
            _ = Task.Run(() =>
            {
                try
                {
                    GraphResolution? chosen = graphStart.Ask(first, graphPrompt);
                    if (chosen is null)
                    {
                        app.MainWindow.Invoke(() => app.MainWindow.Close());
                        return;
                    }

                    GraphData started = StartData(chosen);
                    data = started;
                    app.MainWindow.Invoke(() =>
                    {
                        app.MainWindow.SetTitle(GraphStart.Title(chosen.Name ?? GraphRegistry.DefaultName, home.IsTest));
                        StartHotkeys(started, started.Changes);
                        graphPrompt.Open();
                    });
                }
                catch (Exception e)
                {
                    crashLog.Write("graph-start", e);
                }
            });
        }

        // Installed copies only (Windows and macOS): look for a newer build in the background.
        // The updater is started only when the app closes, never while it is open (StartupUpdate.Closing).
        // Job 396: every start's outcome becomes one line in <data folder>/.logs/update.log and shows in Settings.
        UpdateLog updateLog = new UpdateLog(
            appFolder,
            () => DateTime.UtcNow,
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        StartupUpdate update = new StartupUpdate(
            outside.UpdateSource(
                () => new VelopackUpdateSource(StartupUpdate.IncludePrereleases(StartupUpdate.CurrentVersion))),
            updateStatus,
            updateLog.Write,
            () => DateTime.UtcNow,
            copies.Leave);
        if (OperatingSystem.IsMacOS())
        {
            FinishOnQuit(crashLog, update);
        }

        _ = update.Start();
        app.Run();
        crashLog.End();
        data?.Dispose();

        // Last, when everything is saved and closed and the session is marked clean: the updater may end this process.
        // On macOS the app has ended inside Run.
        update.Closing();
        return 0;
    }

    // Job 1066: on macOS quitting never returns from Run, so what follows it there hangs on AppKit's quit notification:
    // the session is marked clean first, then the updater starts. Without it a downloaded build waits for the next start.
    [SupportedOSPlatform("macos")]
    private static void FinishOnQuit(CrashLog crashLog, StartupUpdate update)
    {
        try
        {
            bool added = MacAppQuit.OnQuit(() =>
            {
                crashLog.End();
                update.Closing();
            });
            if (!added)
            {
                crashLog.Write("quit-notification", new InvalidOperationException("macOS refused the quit notification."));
            }
        }
        catch (Exception e)
        {
            crashLog.Write("quit-notification", e);
        }
    }

    // Job 836: the window's minimum outer size for a 480 x 360 client area, from its measured frame (Windows: device
    // pixels at the window's DPI; macOS: points). Runs on the window's thread in Photino's WindowCreated event; any
    // failure keeps the system's minimum.
    private static void SetMinimumSize(PhotinoWindow window)
    {
        try
        {
            (int Width, int Height)? outer = null;
            if (OperatingSystem.IsWindows() && WindowFrame.Windows(window.WindowHandle) is { } frame)
            {
                outer = WindowMinimum.Outer(frame.Width, frame.Height, frame.Scale);
            }
            else if (OperatingSystem.IsMacOS() && WindowFrame.Mac() is { } macFrame)
            {
                outer = WindowMinimum.Outer(macFrame.Width, macFrame.Height, 1.0);
            }

            if (outer is { } size)
            {
                window.SetMinSize(size.Width, size.Height);
            }
        }
        catch (Exception)
        {
            // The system's minimum stays.
        }
    }

    /// <summary>The open graph's state and actions and what its start owns (timers, watchers, hotkeys), disposed at exit.</summary>
    private sealed class GraphData : IDisposable
    {
        private readonly object gate = new();
        private readonly Stack<IDisposable> owned = new();

        public GraphData(DesktopState state, DesktopActions changes)
        {
            State = state;
            Changes = changes;
        }

        public DesktopState State { get; }

        /// <summary>The graph's <see cref="DesktopActions"/>.</summary>
        public DesktopActions Changes { get; }

        public T Own<T>(T item)
            where T : IDisposable
        {
            lock (gate)
            {
                owned.Push(item);
            }

            return item;
        }

        public void Dispose()
        {
            while (true)
            {
                IDisposable? item;
                lock (gate)
                {
                    if (!owned.TryPop(out item))
                    {
                        return;
                    }
                }

                item.Dispose();
            }
        }
    }
}
