namespace Context;

/// <summary>
/// The AI log (job 1087): one line per AI request that was sent and failed, the time and the fixed reason
/// (<see cref="DesktopText.AiFailureText"/>), in <c>&lt;root&gt;/.logs/ai.log</c>. It takes only an
/// <see cref="AiFailure"/>, so no key, request text, note name, reply or server text can reach the file. The rules and
/// limits are <see cref="NotifyLog"/>'s; it never throws.
/// </summary>
internal sealed class AiLog
{
    /// <summary>The log's file name inside the crash folder.</summary>
    public const string FileName = "ai.log";

    private readonly object gate = new();
    private readonly NotifyLog log;

    public AiLog(string root, Func<DateTime> utcNow)
    {
        log = new NotifyLog(root, utcNow, FileName);
    }

    /// <summary>The log file, <c>&lt;root&gt;/.logs/ai.log</c>.</summary>
    public string LogPath => log.LogPath;

    /// <summary>Appends one dated line for <paramref name="failure"/>. Never throws.</summary>
    public void Write(AiFailure failure)
    {
        // Two requests can fail at the same time, and a write reads the file first.
        lock (gate)
        {
            log.Write(DesktopText.AiFailureText(failure));
        }
    }
}
