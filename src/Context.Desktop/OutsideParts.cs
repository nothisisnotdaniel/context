namespace Context;

/// <summary>
/// The one gate to what the app uses outside its own folder (job 1173): the user's secrets, other apps' data and the
/// system. <c>Program.cs</c> hands it a factory for each real part. A normal start calls the factory; a test start
/// (<see cref="DesktopHome.IsTest"/>) never does and gets a part that is off.
/// </summary>
internal sealed class OutsideParts
{
    private readonly bool off;

    /// <param name="off">True in a test start: no factory is ever called.</param>
    public OutsideParts(bool off)
    {
        this.off = off;
    }

    /// <summary>The key store for sensitive notes.</summary>
    public IKeyStore KeyStore(Func<IKeyStore> real) => off ? new UnsupportedKeyStore() : real();

    /// <summary>A secret in a key store item of its own: the licence (new and old), a token, an AI key.</summary>
    public ILicenceStore LicenceStore(Func<ILicenceStore> real) => off ? new UnsupportedLicenceStore() : real();

    /// <summary>The licence file another app reads too.</summary>
    public LicenceActivationFile? ActivationFile(Func<LicenceActivationFile> real) => off ? null : real();

    /// <summary>Another app's data folder; null leaves its feature and its watcher out.</summary>
    public string? OtherAppFolder(Func<string?> real) => off ? null : real();

    /// <summary>The user's mail and calendar.</summary>
    public IOutlookSource Outlook(Func<IOutlookSource> real) => off ? new UnsupportedOutlookSource() : real();

    /// <summary>The system-wide shortcut's area picker.</summary>
    public IScreenCapture? ScreenCapture(Func<IScreenCapture?> real) => off ? null : real();

    /// <summary>A system-wide shortcut; null registers none.</summary>
    public IGlobalHotkey? Hotkey(Func<IGlobalHotkey?> real) => off ? null : real();

    /// <summary>Where newer builds come from; a test start counts as a copy that wasn't installed, so it never asks.</summary>
    public IUpdateSource UpdateSource(Func<IUpdateSource> real) => off ? new NotInstalled() : real();

    /// <summary>
    /// System notifications. A test start sends none, as a made-up reminder looks like a real one. To send them there
    /// too, return <paramref name="real"/>'s part always.
    /// </summary>
    public INotifier Notifier(Func<INotifier> real) => off ? new NoNotifier() : real();

    /// <summary>
    /// The calendar link's HTTP handler. It works in a test start too, because only the folder's own settings can ask for
    /// a download, but there it keeps no cookies and skips the system proxy, so a request can carry no sign-in of the
    /// user. The caller disposes it.
    /// </summary>
    public SocketsHttpHandler CalendarHandler()
    {
        SocketsHttpHandler handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5,
        };
        if (off)
        {
            handler.UseCookies = false;
            handler.UseProxy = false;
            handler.Credentials = null;
        }

        return handler;
    }

    private sealed class NoNotifier : INotifier
    {
        public void Show(string title, string body)
        {
        }
    }

    private sealed class NotInstalled : IUpdateSource
    {
        public bool IsInstalled => false;

        public bool CanReplace => false;

        public string? FoundVersion => null;

        public Task<bool> CheckAsync() => Task.FromResult(false);

        public Task DownloadAsync() => Task.CompletedTask;

        public void ApplyOnExit()
        {
        }
    }
}
