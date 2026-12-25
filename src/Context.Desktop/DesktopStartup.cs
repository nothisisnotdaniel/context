namespace Context;

/// <summary>
/// What <see cref="DesktopStartup.Begin"/> found (job 315): the running lock this copy holds until it exits (null when
/// another copy holds it or it can't be made), the crash hint of <see cref="CrashLog.Begin"/> (null when it wasn't
/// called or found nothing), and whether this copy hands over to the running one and exits at once.
/// </summary>
internal sealed record DesktopStart(FileStream? Lock, CrashHint? Hint, bool HandOver);

/// <summary>
/// The start of the desktop app before anything else is built (job 315): it takes <c>&lt;root&gt;/.desktop/running.lock</c>
/// first, so only the copy that holds it reads and writes the crash session (<see cref="CrashLog.Begin"/>). A second
/// copy, which finds the lock held, never touches the session and so never files a false <c>unclean-exit</c> log; on
/// Windows it leaves the show request (<see cref="DesktopRequest.WriteShow"/>) for the running window and hands over.
/// Job 518: on Windows the copy that takes the lock writes its process id (<see cref="DesktopRequest.WritePrimary"/>),
/// and a second copy first lets that process take the foreground, so the running window can come to the front.
/// </summary>
internal static class DesktopStartup
{
    /// <summary>
    /// Takes the running lock in <paramref name="root"/>, then: taken, calls <paramref name="crashLog"/>'s
    /// <see cref="CrashLog.Begin"/>; held by another holder, calls nothing, and on Windows writes the show request and
    /// hands over; can't be made for another reason (the folder can't be made, access denied, or job 920's
    /// <see cref="NotRegularFileException"/> for a link, FIFO or device in its place), calls
    /// <see cref="CrashLog.Begin"/> with no lock, as before job 315, and neither hands over nor writes a show request. Job 518, Windows only: taken, it writes
    /// <c>primary.pid</c> with this process's id (a failure is ignored); held, it calls
    /// <paramref name="allowForeground"/> with the id <see cref="DesktopRequest.ReadPrimary"/> gives (none, no call)
    /// before it writes the show request, and a throw from it is ignored. Never throws.
    /// </summary>
    public static DesktopStart Begin(string root, CrashLog crashLog, bool isWindows, Action<int> allowForeground)
    {
        FileStream? held;
        try
        {
            PrivateFile.CreateFolder(DesktopRequest.Folder(root));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException)
        {
            return new DesktopStart(null, crashLog.Begin(), false);
        }

        try
        {
            held = PrivateFile.OpenLock(DesktopRequest.LockPath(root));
        }
        catch (NotRegularFileException)
        {
            // Job 920: a link, FIFO or device as running.lock is no other copy; this one runs without a lock.
            return new DesktopStart(null, crashLog.Begin(), false);
        }
        catch (IOException)
        {
            // Another copy runs: its session is left alone.
            if (!isWindows)
            {
                return new DesktopStart(null, null, false);
            }

            AllowPrimary(root, allowForeground);
            try
            {
                DesktopRequest.WriteShow(root);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The running window stays where it is; this copy still hands over.
            }

            return new DesktopStart(null, null, true);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new DesktopStart(null, crashLog.Begin(), false);
        }

        if (isWindows)
        {
            WritePrimary(root);
        }

        return new DesktopStart(held, crashLog.Begin(), false);
    }

    // Lets the running copy named in primary.pid take the foreground; nothing when there is no valid id.
    private static void AllowPrimary(string root, Action<int> allowForeground)
    {
        if (DesktopRequest.ReadPrimary(root) is not { } primary)
        {
            return;
        }

        try
        {
            allowForeground(primary);
        }
        catch (Exception)
        {
            // The running copy then falls back to the taskbar flash; this copy still hands over.
        }
    }

    // This copy holds the lock: its process id goes to primary.pid for the next copy.
    private static void WritePrimary(string root)
    {
        try
        {
            DesktopRequest.WritePrimary(root, Environment.ProcessId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A second copy then hands over without granting the foreground.
        }
    }
}
