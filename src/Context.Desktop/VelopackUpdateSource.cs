#if CONTEXT_TEST_UPDATE_FEED
using System.Reflection;
#endif
using Velopack;
using Velopack.Sources;

namespace Context;

/// <summary>
/// The real <see cref="IUpdateSource"/> (this project's interface, not Velopack's): Velopack's update manager over
/// the GitHub releases of this repository. The updater checks no signature, so an update is trusted only as an HTTPS
/// download from this repository's releases, which only the release workflow writes. No access token is embedded, the channel
/// is the one the copy was installed from (none is set here; on macOS each architecture has its own), and a lower
/// version is never installed. On Windows only a copy installed by <c>Setup.exe</c> counts as installed, never the
/// portable one; on macOS only an app with the updater's parts, which only develop builds have (job 1066).
/// </summary>
internal sealed class VelopackUpdateSource : IUpdateSource
{
    private const string Repository = "https://github.com/nothisisnotdaniel/context";

    private readonly bool prereleases;
    private UpdateManager? manager;
    private UpdateInfo? found;

    public VelopackUpdateSource(bool prereleases)
    {
        this.prereleases = prereleases;
    }

    public bool IsInstalled
    {
        get
        {
            if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS())
            {
                return false;
            }

            // On macOS IsPortable is always true, so it says nothing there.
            UpdateManager updates = Manager();
            return OperatingSystem.IsMacOS() ? updates.IsInstalled : updates.IsInstalled && !updates.IsPortable;
        }
    }

    public bool CanReplace => MacAppBundle.CanReplaceRunning();

    public string? FoundVersion => found?.TargetFullRelease.Version.ToString();

    public async Task<bool> CheckAsync()
    {
        found = await Manager().CheckForUpdatesAsync().ConfigureAwait(false);
        return found is not null;
    }

    public async Task DownloadAsync()
    {
        if (found is null)
        {
            return;
        }

        await Manager().DownloadUpdatesAsync(found).ConfigureAwait(false);
    }

    public void ApplyOnExit()
    {
        if (found is null)
        {
            return;
        }

        // silent: no updater window; restart: false, the app is not started again.
        Manager().WaitExitThenApplyUpdates(found.TargetFullRelease, true, false);
    }

    private UpdateManager Manager()
    {
        manager ??= new UpdateManager(
            Feed(),
            new UpdateOptions { AllowVersionDowngrade = false });
        return manager;
    }

#if CONTEXT_TEST_UPDATE_FEED
    // Only in a build made with -p:ContextTestUpdateFeed=<folder> (docs/release.md), never in a release: updates come
    // from that local folder, fixed when the app is built.
    private static SimpleFileSource Feed()
    {
        string folder = typeof(VelopackUpdateSource).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(entry => entry.Key == "ContextTestUpdateFeed").Value!;
        return new SimpleFileSource(new DirectoryInfo(folder));
    }
#else
    private GithubSource Feed()
    {
        return new GithubSource(Repository, null, prereleases);
    }
#endif
}
