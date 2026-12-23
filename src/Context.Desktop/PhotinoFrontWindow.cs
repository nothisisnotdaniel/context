using Photino.NET;

namespace Context;

/// <summary>
/// The window a show request brings back off Windows (job 518): exactly the Photino calls of job 315, so macOS
/// behaviour does not change. <see cref="Raise"/> always reports success and <see cref="Flash"/> does nothing.
/// </summary>
internal sealed class PhotinoFrontWindow : IFrontWindow
{
    private readonly PhotinoWindow window;

    public PhotinoFrontWindow(PhotinoWindow window)
    {
        this.window = window;
    }

    public bool IsMinimized => window.Minimized;

    public void Invoke(Action action) => window.Invoke(action);

    public void Restore() => window.SetMinimized(false);

    public bool Raise()
    {
        window.SetTopMost(true);
        window.SetTopMost(false);
        return true;
    }

    public void Flash()
    {
        // Off Windows nothing flashes.
    }
}
