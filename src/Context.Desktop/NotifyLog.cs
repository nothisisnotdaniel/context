using System.Globalization;

namespace Context;

/// <summary>
/// The notify log (job 945, #221): the reminder notifier's one line per app run, when a reminder's helper
/// failed or was stopped, appended to <c>&lt;root&gt;/.logs/notify.log</c> as <c>&lt;yyyy-MM-ddTHH:mm:ssZ&gt;
/// &lt;line&gt;</c>. It follows the update log's rules: only through <see cref="PrivateFile"/> (<c>0600</c>, folder
/// <c>0700</c> off Windows), never through a link or onto a folder (<see cref="CrashLog.IsPlainFolder"/>), read only
/// through <see cref="RegularFile.Open"/>, the newest <see cref="UpdateLog.MaxLines"/> lines below
/// <see cref="CrashLog.MaxBytes"/>, each cut to <see cref="UpdateLog.MaxLineLength"/>; it never throws.
/// </summary>
internal sealed class NotifyLog
{
    /// <summary>The log's file name inside the crash folder.</summary>
    public const string FileName = "notify.log";

    private readonly Func<DateTime> utcNow;

    public NotifyLog(string root, Func<DateTime> utcNow)
        : this(root, utcNow, FileName)
    {
    }

    /// <summary>A log by the same rules in another file of the crash folder (job 1087, <see cref="AiLog"/>).</summary>
    public NotifyLog(string root, Func<DateTime> utcNow, string fileName)
    {
        Folder = Path.Combine(root, CrashLog.FolderName);
        LogPath = Path.Combine(Folder, fileName);
        this.utcNow = utcNow;
    }

    /// <summary>The crash folder, <c>&lt;root&gt;/.logs</c>.</summary>
    public string Folder { get; }

    /// <summary>The log file, <c>&lt;root&gt;/.logs/notify.log</c>.</summary>
    public string LogPath { get; }

    /// <summary>Appends one dated line for <paramref name="line"/>. Never throws.</summary>
    public void Write(string line)
    {
        try
        {
            string dated = Line(line);

            // Never through a link: a linked .logs folder or notify.log (or a folder in its place) is left alone.
            PrivateFile.CreateFolder(Folder);
            if (!CrashLog.IsPlainFolder(Folder))
            {
                return;
            }

            FileInfo file = new FileInfo(LogPath);
            if (file.LinkTarget is not null || Directory.Exists(LogPath)
                || (file.Exists && file.Attributes.HasFlag(FileAttributes.ReparsePoint)))
            {
                return;
            }

            List<string> lines = [.. file.Exists ? UpdateLog.Existing(file) : [], dated];
            byte[] bytes = UpdateLog.Bytes(lines);
            if (file.Exists)
            {
                PrivateFile.Rewrite(LogPath, bytes);
            }
            else
            {
                using FileStream stream = PrivateFile.OpenNew(LogPath);
                stream.Write(bytes, 0, bytes.Length);
            }
        }
        catch (Exception)
        {
            // The notify log is best effort.
        }
    }

    private string Line(string line)
    {
        DateTime utc = utcNow();
        utc = utc.Kind == DateTimeKind.Local ? utc.ToUniversalTime() : DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        string text = UpdateOutcome.OneLine(
            utc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) + " " + line);
        return text.Length <= UpdateLog.MaxLineLength ? text : text[..UpdateLog.MaxLineLength];
    }
}
