using System.Security.Cryptography;
using System.Text;

namespace Context;

/// <summary>
/// Knows whether another copy of the app, of the same user, runs from the same executable (job 1066). An update replaces the app's files,
/// and on Windows the updater also ends every process in the install folder, so a build is only put in place when no
/// other copy is open. Another user's copy isn't seen. Every copy keeps one named system object open, called after the executable's path, until it
/// closes; the system drops it when the last copy ends, also after a crash. The data folder plays no part.
/// </summary>
internal sealed class RunningCopies : IDisposable
{
    private readonly string name;
    private Mutex? handle;

    private RunningCopies(string name)
    {
        this.name = name;
    }

    /// <summary>Was this the only copy when it started? False on any error, so nothing is replaced then.</summary>
    public bool AloneAtStart { get; private set; }

    /// <summary>Counts this copy in for <paramref name="executable"/>. Never throws.</summary>
    public static RunningCopies Enter(string? executable)
    {
        RunningCopies copies = new RunningCopies(NameFor(executable ?? string.Empty));
        try
        {
            copies.handle = copies.Open(out bool first);
            copies.AloneAtStart = first;
        }
        catch (Exception)
        {
            // Not known: an earlier download then waits for a later start.
            copies.AloneAtStart = false;
        }

        return copies;
    }

    /// <summary>
    /// Counts this closing copy out and tells whether no other one is left. A copy that starts afterwards finds itself
    /// alone, so it puts the downloaded build in place itself before it opens a window. The exception is a copy that
    /// starts in the short moment in which this check holds the object open: it opens as a second copy while this one
    /// still counts as the last, so the updater can replace or end it. Throws when the system can't tell.
    /// </summary>
    public bool Leave()
    {
        Dispose();
        using Mutex again = Open(out bool first);
        return first;
    }

    public void Dispose()
    {
        handle?.Dispose();
        handle = null;
    }

    // The path itself may hold characters a system name can't, and Windows compares paths without case.
    private static string NameFor(string executable)
    {
        string path = OperatingSystem.IsWindows() ? executable.ToUpperInvariant() : executable;
        return "Context-running-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..32];
    }

    // Never owned, only kept open: "created new" means that nobody else has it open. All sessions of this user count.
    private Mutex Open(out bool first)
    {
        NamedWaitHandleOptions options = new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = false };
        return new Mutex(false, name, options, out first);
    }
}
