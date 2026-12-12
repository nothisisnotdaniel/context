using System.Runtime.InteropServices;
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
/// <see cref="IKeyStore"/>, unexpected errors through <see cref="CrashLog"/>.
/// </summary>
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        VelopackApp.Build().Run();

        // The crash log (job 237): an unexpected error is written to <data folder>/.logs, and the session marker there
        // notices an exit that left no exception (a hard kill or a stopped web view). The handlers never throw.
        CrashLog crashLog = new CrashLog(
            NoteStore.DefaultFolder(),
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
        DesktopStart start = DesktopStartup.Begin(NoteStore.DefaultFolder(), crashLog, OperatingSystem.IsWindows());
        if (start.HandOver)
        {
            return;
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
        static IKeyStore KeyStore()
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
        }

        // The shared Suite Pro licence item (job 367): the Keychain or the Credential Manager; other systems have none.
        static ILicenceStore LicenceStore()
        {
            if (OperatingSystem.IsWindows())
            {
                return new WindowsLicenceStore();
            }

            if (OperatingSystem.IsMacOS())
            {
                return new MacLicenceStore(Environment.ProcessPath);
            }

            return new UnsupportedLicenceStore();
        }

        // Classic Outlook's COM interface, read-only; other systems have none.
        static IOutlookSource Outlook()
        {
            if (OperatingSystem.IsWindows())
            {
                return new OutlookComSource();
            }

            return new UnsupportedOutlookSource();
        }

        // The screenshot hotkey's area picker and the hotkey itself (job 260): macOS only; other systems have neither.
        static IScreenCapture? ScreenCapture(string root)
        {
            if (OperatingSystem.IsMacOS())
            {
                return new MacScreenCapture(root);
            }

            return null;
        }

        // Each hotkey with its own id (job 282), so the screenshot and the command bar presses stay apart.
        static IGlobalHotkey? Hotkey(uint keyCode, uint modifiers, uint id)
        {
            if (OperatingSystem.IsMacOS())
            {
                return new MacGlobalHotkey(keyCode, modifiers, id);
            }

            return null;
        }

        // Brings the window to the front (job 315): restored when minimized, then raised above the others for a moment.
        // Runs on the window's thread; a Photino failure, also from Invoke while the window closes, leaves the window
        // where it is and never reaches the watcher's pool thread.
        static void BringToFront(PhotinoWindow shown)
        {
            try
            {
                shown.Invoke(() =>
                {
                    try
                    {
                        if (shown.Minimized)
                        {
                            shown.SetMinimized(false);
                        }

                        shown.SetTopMost(true);
                        shown.SetTopMost(false);
                    }
                    catch (Exception)
                    {
                        // The window stays where it is.
                    }
                });
            }
            catch (Exception)
            {
                // The window is closing or gone.
            }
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

        // The installed Times command (job 282): the .NET tool's `tm` in ~/.dotnet/tools, else on PATH.
        static string? TimesCommand() => TimesExecutable.Find(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetEnvironmentVariable("PATH"),
            OperatingSystem.IsWindows(),
            File.Exists);

        string folder = NoteStore.DefaultFolder();
        NoteStore notes = new NoteStore(folder);
        TagIndex index = new TagIndex(folder);
        TodoStore todos = new TodoStore(folder);
        CalendarStore calendar = new CalendarStore(folder, TimeZoneInfo.Local);
        CalendarLink calendarLink = new CalendarLink(folder);
        using SocketsHttpHandler http = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5,
        };
        CalendarFeed feed = new CalendarFeed(folder, calendarLink, http, () => DateTime.UtcNow);

        // Page titles for pasted links (job 244, only when the setting is on): a handler of its own, without cookies or
        // credentials, so nothing of the calendar feed's is shared; each fetch is cut off after 3 s.
        using SocketsHttpHandler titleHttp = new SocketsHttpHandler
        {
            UseCookies = false,
            Credentials = null,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5,
        };
        PageTitleFetcher pageTitles = new PageTitleFetcher(titleHttp, TimeSpan.FromSeconds(3));
        SensitiveSession session = new SensitiveSession(() => DateTime.UtcNow);
        string? timesFolder = TimesFolder.Resolve(Environment.GetEnvironmentVariable(TimesFolder.VariableName));
        DesktopState state = new DesktopState(
            notes, todos, index, calendar, feed, Today, () => DateTime.UtcNow, KeyStore(), session, calendarLink, Outlook(),
            pageTitles: pageTitles, timesFolder: timesFolder, timesCommand: TimesCommand,
            pro: Pro.ForBuild(LicenceStore()),
            activationFile: new LicenceActivationFile(LicenceActivationFile.DefaultFolder(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData))));
        // The Times runner (job 282): the command bar's one-shots and /meeting's booking (job 381); no shell, 10 s timeout.
        TimesProcessRunner timesRunner = new TimesProcessRunner(TimesCommand, TimeSpan.FromSeconds(10));
        DesktopActions actions = new DesktopActions(
            notes, todos, state, new ShellNoteLauncher(), calendarLink, feed, () => DateTime.Now, calendar,
            timesFolder, new SystemNotifier(),
            ScreenCapture(folder), new ShellUrlLauncher(), timesRunner);

        PhotinoBlazorAppBuilder builder = PhotinoBlazorAppBuilder.CreateDefault(args);
        builder.Services.AddSingleton(state);
        builder.Services.AddSingleton(crashLog);
        if (crashHint is not null)
        {
            builder.Services.AddSingleton(crashHint);
        }

        builder.Services.AddSingleton(actions);
        // Job 396: what this start's update check found, shown in Settings' Version section.
        UpdateStatus updateStatus = new UpdateStatus();
        builder.Services.AddSingleton(updateStatus);
        // Job 455: the status bar along the bottom of the window; every feedback message goes there.
        builder.Services.AddSingleton(new StatusBar());
        builder.Services.AddTransient<EditorInterop>();
        builder.Services.AddSingleton<IAutoSavePause>(new AutoSavePause());
        // Job 492: the pause before the top bar's Search popover searches as you type.
        builder.Services.AddSingleton<ISearchPause>(new SearchPause());
        // Filled in once the window exists; the guard only calls it after a save-first finished.
        PhotinoWindow? window = null;
        CloseGuard closeGuard = new CloseGuard(() => window?.Invoke(() => window.Close()));
        builder.Services.AddSingleton(closeGuard);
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
            .SetTitle("Context")
            .SetSize(1100, 750)
            .SetGrantBrowserPermissions(false)
            .SetDevToolsEnabled(DevTools);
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

        // Old "- [ ]" note todos become "- { }" once per data folder (job 329), then every box its Logseq keyword (job
        // 602), before the todo migrate, the watcher and the first refresh, so the first index sync already sees them as
        // todos; Main shows the result.
        actions.ConvertTodoMarkers().GetAwaiter().GetResult();

        // Job 343's "#!d" decision markers become "!d <prefix>-<n>" once per data folder (job 349), before the first
        // refresh and the first numbering; the old bytes of each rewritten note are kept as a version.
        actions.MigrateDecisions().GetAwaiter().GetResult();

        // Job 349: the clash lines Main shows; a clash stored by another process is found here.
        state.CheckDecisionClashes();

        // Todos stored without a usable id get their derived ids written once, before the watcher and the first
        // refresh; an unreadable file is left alone and shows as unreadable.
        todos.Migrate();

        // The two automatic writes, always through DesktopActions. Once now, then on their own timer (never from
        // DesktopState, the watcher or Tick): the day's end (Times' worked hours into the daily note at a leaving, and
        // the due todos moved once a day, see DayEnd.AutoClose), and once it has finished, the morning briefing
        // (written once a day at the first Times arrival or a weekday start, see Briefing.ShouldCreate).
        static Task AutoWrites(DesktopActions actions) =>
            actions.AutoDayEnd().ContinueWith(_ => actions.AutoBriefing(), TaskScheduler.Default).Unwrap();

        // The timed-todo reminders, also through DesktopActions: once now, before the automatic writes (so a todo whose
        // time passed while the app was closed shows at start), then on their own timer, half an interval after the
        // day-end timer so the two rarely meet (a call refused as busy is retried on the next tick). Between them, once
        // at start only, today's daily note is made sure of (created when missing) and offered to Main, which opens it
        // while nothing else is shown.
        _ = actions.AutoReminders()
            .ContinueWith(_ => actions.AutoOpenToday(), TaskScheduler.Default).Unwrap()
            .ContinueWith(_ => AutoWrites(actions), TaskScheduler.Default).Unwrap();
        using Timer dayEnd = new Timer(
            _ => _ = AutoWrites(actions), null, DesktopActions.DayEndInterval, DesktopActions.DayEndInterval);
        using Timer reminders = new Timer(
            _ => _ = actions.AutoReminders(), null, DesktopActions.ReminderInterval / 2, DesktopActions.ReminderInterval);

        using DataWatcher watcher = new DataWatcher(folder, state);
        watcher.Start();

        // Work item pages from the command line (job 280): while the app runs it holds <root>/.desktop/running.lock open
        // (taken at start, see DesktopStartup), so `context item <n> --open` knows not to start a second copy and only
        // leaves its request, which this watcher reads, deletes and hands to the actions (Main then opens the page). When
        // the lock can't be taken the app runs without it; the command line then starts the app again, which only brings
        // it to the front on macOS. A show request from a second copy on Windows (job 315) brings this window to the front.
        using OpenRequestWatcher openRequests = new OpenRequestWatcher(folder);
        openRequests.ItemRequested += item => _ = actions.OpenRequestedItem(item);
        openRequests.ShowRequested += () => BringToFront(app.MainWindow);
        openRequests.Start();

        // Screenshots into the inbox (job 260): the watched folder from the settings page follows every state change, and
        // on macOS Control+Option+Shift+S opens the area picker. Both write only through the actions.
        using ScreenshotFolderWatcher screenshots = new ScreenshotFolderWatcher(
            new SettingsStore(folder), state, (path, lastTry) => actions.ImportScreenshot(path, lastTry));
        screenshots.Start();
        IGlobalHotkey? hotkey = Hotkey(GlobalHotkeys.KeyS, GlobalHotkeys.ScreenshotModifiers, GlobalHotkeys.ScreenshotId);
        using ScreenshotHotkey? screenshotHotkey =
            hotkey is null ? null : new ScreenshotHotkey(hotkey, () => actions.CaptureScreenshot());
        _ = screenshotHotkey?.Register();

        // The command bar (job 282): on macOS Control+Option+Space opens a small window that runs Times one-shots
        // (`tm <words>`, no shell, 10 s timeout) or Context's todo, note and capture lines through Main's hook.
        PhotinoCommandBarWindow commandBar = new PhotinoCommandBarWindow(
            app.MainWindow,
            () => new CommandBarHost(timesRunner, commandBarContext, () => TimesProjects.Read(timesFolder), Task.Delay));
        IGlobalHotkey? barHotkey = Hotkey(GlobalHotkeys.KeySpace, GlobalHotkeys.CommandBarModifiers, GlobalHotkeys.CommandBarId);
        using CommandBarHotkey? commandBarHotkey = barHotkey is null ? null : new CommandBarHotkey(barHotkey, commandBar);
        _ = commandBarHotkey?.Register();
        _ = state.Refresh();

        // Installed Windows copies only: look for a newer build in the background; it is put in place after exit.
        // Job 396: every start's outcome becomes one line in <data folder>/.logs/update.log and shows in Settings.
        UpdateLog updateLog = new UpdateLog(
            NoteStore.DefaultFolder(),
            () => DateTime.UtcNow,
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        StartupUpdate update = new StartupUpdate(
            new VelopackUpdateSource(StartupUpdate.IncludePrereleases(StartupUpdate.CurrentVersion)),
            updateStatus,
            updateLog.Write,
            () => DateTime.UtcNow);
        _ = update.Start();
        app.Run();
        crashLog.End();
    }
}
