using System.Collections.Concurrent;
using System.Diagnostics;

namespace Context.Tests;

/// <summary>
/// The watcher test classes (job 570). Not run next to other tests: xUnit runs a collection without parallelization
/// after all parallel ones, so the thousands of temp files the rest of the suite writes no longer hold up fseventsd
/// (seen: 2 to 45 s from a write to its event) while these tests wait for their watchers.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class WatcherCollection
{
    /// <summary>The collection's name.</summary>
    public const string Name = "Watchers";
}

/// <summary>
/// The readiness wait of the watcher tests (job 570). On macOS a <see cref="FileSystemWatcher"/> gets its events from
/// an FSEvents stream that only reports changes made after the stream is running, and under load that can be well
/// after <c>EnableRaisingEvents = true</c> returned: a write made right after <c>Start()</c> is then never reported.
/// So a test first writes a probe file the watcher acts on in no other way and waits until the watcher's
/// <c>EventSeen</c> hook (set to <see cref="Saw"/>) reports it; each try writes the probe again, each wait is bounded.
/// Once one event came, every later write is reported, in order.
/// </summary>
internal sealed class WatcherReady
{
    /// <summary>How long one try waits for the probe's event before it writes the probe again.</summary>
    public static readonly TimeSpan TryBound = TimeSpan.FromSeconds(2);

    /// <summary>The probe's file name; a dot name, so no watcher treats it as a note, a request or an image.</summary>
    public const string ProbeName = ".watcher-probe";

    /// <summary>The sentinel's file name, written after the files a negative check looks at.</summary>
    public const string SentinelName = ".watcher-sentinel";

    /// <summary>The probe of <see cref="Settle"/>.</summary>
    public const string SettleName = ".watcher-settle";

    private readonly ConcurrentDictionary<string, bool> seen = new(StringComparer.Ordinal);

    /// <summary>The <c>EventSeen</c> hook: records the file name of each event the watcher received.</summary>
    public void Saw(string path) => seen[Path.GetFileName(path)] = true;

    /// <summary>True once the watcher received an event of a file named <paramref name="name"/>.</summary>
    public bool HasSeen(string name) => seen.ContainsKey(name);

    /// <summary>
    /// Writes the probe into <paramref name="folder"/> until the watcher reports its event: each try (re)creates the
    /// same file and waits at most <see cref="TryBound"/>; after <paramref name="bound"/> in all it fails, naming what
    /// it waited for. The same path each try, so a watcher that handles each path once handles the probe once.
    /// </summary>
    public void WaitLive(string folder, TimeSpan bound, string watcher) => WaitFor(folder, ProbeName, bound, watcher);

    /// <summary>
    /// Waits until the system has handed over every write made so far in <paramref name="folder"/>: a watcher of its
    /// own reports a probe written after them (<see cref="WaitLive"/> with <see cref="SettleName"/>). A busy fseventsd
    /// gives a write its place in the event stream late, so a watcher started right after it can still report it;
    /// one started after this never does.
    /// </summary>
    public static void Settle(string folder, TimeSpan bound)
    {
        WatcherReady own = new();
        using FileSystemWatcher settling = new FileSystemWatcher(folder) { NotifyFilter = NotifyFilters.FileName };
        settling.Created += (_, e) => own.Saw(e.FullPath);
        settling.EnableRaisingEvents = true;
        own.WaitFor(folder, SettleName, bound, "a watcher of the test's own");
    }

    private void WaitFor(string folder, string name, TimeSpan bound, string watcher)
    {
        string probe = Path.Combine(folder, name);
        Stopwatch total = Stopwatch.StartNew();
        int tries = 0;
        while (total.Elapsed < bound)
        {
            tries++;
            Write(probe);
            TimeSpan left = bound - total.Elapsed;
            if (SpinWait.SpinUntil(() => HasSeen(name), left < TryBound ? left : TryBound))
            {
                return;
            }
        }

        Assert.Fail($"waited {BoundedWait.Describe(bound)} for {watcher} to report the event of its probe file "
            + $"{name} ({tries} tries)");
    }

    /// <summary>
    /// Writes the sentinel into <paramref name="folder"/> and waits, at most <paramref name="bound"/>, until the
    /// watcher reports its event: every event of an earlier write has then reached the watcher.
    /// </summary>
    public void WaitSentinel(string folder, TimeSpan bound, string watcher)
    {
        Write(Path.Combine(folder, SentinelName));
        Assert.True(
            SpinWait.SpinUntil(() => HasSeen(SentinelName), bound),
            $"waited {BoundedWait.Describe(bound)} for {watcher} to report the event of the sentinel {SentinelName}");
    }

    // A new file each time (deleted first), so a watcher of Created events sees it again.
    private static void Write(string path)
    {
        File.Delete(path);
        File.WriteAllBytes(path, []);
    }
}
