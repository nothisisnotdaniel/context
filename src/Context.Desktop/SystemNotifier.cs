using System.Diagnostics;
using System.Text;

namespace Context;

/// <summary>
/// The real <see cref="INotifier"/>: a macOS notification through <c>/usr/bin/osascript</c>, a Windows toast through
/// <c>powershell.exe</c>, nothing on other systems. Both run a fixed script with no shell; the title and body reach it
/// only as separate process arguments (macOS, <c>argv</c>) or environment values (Windows), never as script text, so
/// todo text can't inject script or XML. Each text is one line (<see cref="DesktopText.OneLine"/>) of at most
/// <see cref="MaxTextLength"/> characters. <see cref="Show"/> returns right after the start; job 945 (#221): a
/// background <see cref="Watch"/> waits at most <see cref="HelperTimeout"/> for the helper, kills a hung one with its
/// process tree and disposes it. A failed start, wait or kill and a timeout call the log once per notifier (one per app
/// run, <see cref="LogLine"/>, no todo text); every failure is swallowed and the todo stays notified.
/// </summary>
internal sealed class SystemNotifier : INotifier
{
    /// <summary>The longest title or body passed on; longer text is cut.</summary>
    public const int MaxTextLength = 200;

    /// <summary>How long the watch waits for a helper before it kills it (a constant, not a setting).</summary>
    public static readonly TimeSpan HelperTimeout = TimeSpan.FromSeconds(10);

    /// <summary>The one line the log gets, at most once per notifier; it holds no todo text.</summary>
    public const string LogLine = "A reminder notification helper failed or did not exit in time and was stopped.";

    private readonly IHelperRunner runner;
    private readonly Action<string> log;
    private int logged;

    /// <summary>A notifier that starts the real helper process; <paramref name="log"/> gets <see cref="LogLine"/> once.</summary>
    public SystemNotifier(Action<string> log)
        : this(new ProcessHelperRunner(), log)
    {
    }

    /// <summary>A notifier over <paramref name="runner"/> (tests pass a fake).</summary>
    internal SystemNotifier(IHelperRunner runner, Action<string> log)
    {
        this.runner = runner;
        this.log = log;
    }

    public void Show(string title, string body)
    {
        IHelperProcess? process;
        try
        {
            process = runner.Start(Clean(title), Clean(body));
        }
        catch (Exception)
        {
            // A notification that can't be shown is skipped; the todo stays notified.
            LogOnce();
            return;
        }

        if (process is not null)
        {
            // Never awaited: Show returns at once and the watch carries on in the background.
            _ = Watch(process);
        }
    }

    /// <summary>
    /// Waits at most <see cref="HelperTimeout"/> for <paramref name="process"/> to exit; a hung one is killed (a kill that
    /// throws is swallowed) and logged, a failed wait is logged, and the process is disposed in every case. Never faults.
    /// </summary>
    internal async Task Watch(IHelperProcess process)
    {
        try
        {
            if (!await process.WaitForExit(HelperTimeout).ConfigureAwait(false))
            {
                try
                {
                    process.Kill();
                }
                catch (Exception)
                {
                    // It exited meanwhile, or can't be killed; nothing more to do.
                }

                LogOnce();
            }
        }
        catch (Exception)
        {
            LogOnce();
        }
        finally
        {
            try
            {
                process.Dispose();
            }
            catch (Exception)
            {
                // Disposing is best effort.
            }
        }
    }

    // The log gets one fixed line per notifier (Program.cs builds one per app run); a throwing log is swallowed.
    private void LogOnce()
    {
        if (Interlocked.Exchange(ref logged, 1) != 0)
        {
            return;
        }

        try
        {
            log(LogLine);
        }
        catch (Exception)
        {
            // The notify log is best effort.
        }
    }

    // One line, at most MaxTextLength characters, never starting with '-' (so no argument reads as an option).
    private static string Clean(string text)
    {
        string line = DesktopText.OneLine(text).Trim();
        if (line.Length > MaxTextLength)
        {
            line = line[..(char.IsHighSurrogate(line[MaxTextLength - 1]) ? MaxTextLength - 1 : MaxTextLength)];
        }

        return line.StartsWith('-') ? " " + line : line;
    }
}

/// <summary>Starts the helper process of a notification; null when this system has none. May throw.</summary>
internal interface IHelperRunner
{
    public IHelperProcess? Start(string title, string body);
}

/// <summary>A started helper process: its bounded wait and its kill.</summary>
internal interface IHelperProcess : IDisposable
{
    /// <summary>True when the helper exited within <paramref name="limit"/>, false when it is still running.</summary>
    public Task<bool> WaitForExit(TimeSpan limit);

    /// <summary>Kills the helper and every process it started.</summary>
    public void Kill();
}

/// <summary>The real runner: <c>osascript</c> on macOS, <c>powershell.exe</c> on Windows, nothing elsewhere.</summary>
internal sealed class ProcessHelperRunner : IHelperRunner
{
    private const string TitleVariable = "CONTEXT_NOTIFY_TITLE";
    private const string BodyVariable = "CONTEXT_NOTIFY_BODY";

    // AppleScript: the title and body are the script's run arguments.
    private static readonly string[] MacScript =
    [
        "on run argv",
        "display notification (item 2 of argv) with title (item 1 of argv)",
        "end run",
    ];

    // PowerShell (passed base64-encoded as a whole): reads the texts from the environment and puts them into the toast as
    // XML text nodes.
    private const string WindowsScript =
        "$ErrorActionPreference = 'Stop'\n"
        + "[Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType = WindowsRuntime] > $null\n"
        + "[Windows.Data.Xml.Dom.XmlDocument, Windows.Data.Xml.Dom.XmlDocument, ContentType = WindowsRuntime] > $null\n"
        + "$xml = [Windows.UI.Notifications.ToastNotificationManager]::GetTemplateContent("
        + "[Windows.UI.Notifications.ToastTemplateType]::ToastText02)\n"
        + "$texts = $xml.GetElementsByTagName('text')\n"
        + "$texts.Item(0).AppendChild($xml.CreateTextNode($env:" + TitleVariable + ")) > $null\n"
        + "$texts.Item(1).AppendChild($xml.CreateTextNode($env:" + BodyVariable + ")) > $null\n"
        + "$app = '{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\\WindowsPowerShell\\v1.0\\powershell.exe'\n"
        + "[Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier($app).Show("
        + "[Windows.UI.Notifications.ToastNotification]::new($xml))\n";

    public IHelperProcess? Start(string title, string body)
    {
        if (OperatingSystem.IsMacOS())
        {
            ProcessStartInfo mac = Fixed("/usr/bin/osascript");
            foreach (string line in MacScript)
            {
                mac.ArgumentList.Add("-e");
                mac.ArgumentList.Add(line);
            }

            mac.ArgumentList.Add(title);
            mac.ArgumentList.Add(body);
            return Run(mac);
        }

        if (OperatingSystem.IsWindows())
        {
            ProcessStartInfo windows = Fixed(
                Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"));
            windows.ArgumentList.Add("-NoProfile");
            windows.ArgumentList.Add("-NonInteractive");
            windows.ArgumentList.Add("-EncodedCommand");
            windows.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(WindowsScript)));
            windows.Environment[TitleVariable] = title;
            windows.Environment[BodyVariable] = body;
            return Run(windows);
        }

        return null;
    }

    // The started helper, or null when none was started.
    private static ProcessHelper? Run(ProcessStartInfo start)
    {
        Process? process = Process.Start(start);
        return process is null ? null : new ProcessHelper(process);
    }

    // A program started directly, with no shell and no window.
    private static ProcessStartInfo Fixed(string program) => new ProcessStartInfo
    {
        FileName = program,
        UseShellExecute = false,
        CreateNoWindow = true,
    };

    private sealed class ProcessHelper : IHelperProcess
    {
        private readonly Process process;

        public ProcessHelper(Process process)
        {
            this.process = process;
        }

        public async Task<bool> WaitForExit(TimeSpan limit)
        {
            using CancellationTokenSource timeout = new CancellationTokenSource(limit);
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                return true;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        public void Kill() => process.Kill(entireProcessTree: true);

        public void Dispose() => process.Dispose();
    }
}
