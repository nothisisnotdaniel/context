namespace Context;

/// <summary>
/// Where <see cref="StartupUpdate"/> gets a newer build of the desktop app from. The app has one real source (the
/// installed copy, on Windows or macOS, and this repository's GitHub releases); tests use a fake, so no test touches
/// the network.
/// </summary>
internal interface IUpdateSource
{
    /// <summary>
    /// True only for a copy that holds the updater's parts: put there by the installer on Windows, in the
    /// <c>Context.app</c> of a develop build or a release on macOS. Every other copy is never checked or changed.
    /// </summary>
    public bool IsInstalled { get; }

    /// <summary>
    /// Can an update be put in place of this copy without asking the user? Always true on Windows; on macOS it depends
    /// on where the app is (<see cref="MacAppBundle"/>).
    /// </summary>
    public bool CanReplace { get; }

    /// <summary>Asks the release feed for a newer version and remembers it. True when there is one.</summary>
    public Task<bool> CheckAsync();

    /// <summary>The version the last <see cref="CheckAsync"/> found, or <c>null</c>.</summary>
    public string? FoundVersion { get; }

    /// <summary>Downloads the version the last <see cref="CheckAsync"/> found.</summary>
    public Task DownloadAsync();

    /// <summary>
    /// Starts the updater, which puts the downloaded version in place once the app has ended; the app is not started
    /// again. Only for an app that is closing: after 60 seconds the updater no longer waits for it.
    /// </summary>
    public void ApplyOnExit();
}
