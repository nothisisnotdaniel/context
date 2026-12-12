using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Photino.NET;
using Windows.Graphics;

namespace Context;

/// <summary>
/// Job 583: the Windows title bar through the Windows App SDK (compiled for the Windows target only, the only file that
/// names <c>Microsoft.UI</c>). Once Photino has created the window it creates a dispatcher queue on the window's thread
/// (without it <see cref="InputNonClientPointerSource"/> refuses access), takes the window's
/// <see cref="AppWindow"/> and, when title bar customization is supported, extends the page into the title bar. The
/// system keeps its caption buttons, edge resize, double-click maximize and Snap Layouts; <see cref="Apply"/> sets the
/// page's drag strips and the caption button colours. Any failure leaves <see cref="Active"/> false and the system
/// title bar in place; nothing here throws.
/// </summary>
internal sealed class WindowsTitleBar : ITitleBar
{
    // Windows' tall title bar height in DIPs, used when the title bar reports none.
    private const double TallHeight = 48;

    private readonly object gate = new object();

    // Kept alive for the window's lifetime: its queue runs on the window's message loop.
    private DispatcherQueueController? controller;
    private AppWindowTitleBar? titleBar;
    private InputNonClientPointerSource? pointerSource;
    private bool active;
    private double rightInset;
    private double captionHeight;

    public bool Active
    {
        get
        {
            lock (gate)
            {
                return active;
            }
        }
    }

    public double RightInset
    {
        get
        {
            lock (gate)
            {
                return active ? rightInset : 0;
            }
        }
    }

    public double CaptionHeight
    {
        get
        {
            lock (gate)
            {
                return active ? captionHeight : 0;
            }
        }
    }

    /// <summary>Sets the title bar up once <paramref name="window"/> exists (on the window's thread).</summary>
    public void Attach(PhotinoWindow window) => window.RegisterWindowCreatedHandler((_, _) => Setup(window));

    /// <summary>Hands <paramref name="plan"/> to the window's thread; does nothing while inactive.</summary>
    public void Apply(CaptionPlan plan)
    {
        DispatcherQueue? target;
        lock (gate)
        {
            target = active ? controller?.DispatcherQueue : null;
        }

        if (target is null)
        {
            return;
        }

        try
        {
            _ = target.TryEnqueue(() => ApplyNow(plan));
        }
        catch (Exception)
        {
            // The window is closing; the strips and colours stay as they are.
        }
    }

    // Runs on the window's thread, inside Photino's WindowCreated event.
    private void Setup(PhotinoWindow window)
    {
        AppWindowTitleBar? bar = null;
        try
        {
            DispatcherQueueController created = DispatcherQueueController.CreateOnCurrentThread();
            WindowId id = Win32Interop.GetWindowIdFromWindow(window.WindowHandle);
            AppWindow? appWindow = AppWindow.GetFromWindowId(id);
            if (appWindow is null || !AppWindowTitleBar.IsCustomizationSupported())
            {
                lock (gate)
                {
                    controller = created;
                }

                return;
            }

            InputNonClientPointerSource source = InputNonClientPointerSource.GetForWindowId(id);
            bar = appWindow.TitleBar;
            bar.ExtendsContentIntoTitleBar = true;
            // Tall (48 DIPs): the caption buttons' middle lines up with the page's top bar buttons (8px frame plus
            // half of the 36px bar), and the right column starts below them.
            bar.PreferredHeightOption = TitleBarHeightOption.Tall;
            double scale = Scale(window);
            double inset = bar.RightInset / scale;
            double height = bar.Height > 0 ? bar.Height / scale : TallHeight;
            lock (gate)
            {
                controller = created;
                titleBar = bar;
                pointerSource = source;
                rightInset = inset;
                captionHeight = height;
                active = true;
            }
        }
        catch (Exception)
        {
            lock (gate)
            {
                active = false;
            }

            Restore(bar);
        }
    }

    // The window's scale (physical pixels per DIP); 1 when Photino can't tell.
    private static double Scale(PhotinoWindow window)
    {
        try
        {
            uint dpi = window.ScreenDpi;
            return dpi > 0 ? dpi / 96.0 : 1;
        }
        catch (Exception)
        {
            return 1;
        }
    }

    // Gives the title bar back to the system after a failed setup.
    private static void Restore(AppWindowTitleBar? bar)
    {
        if (bar is null)
        {
            return;
        }

        try
        {
            bar.ExtendsContentIntoTitleBar = false;
        }
        catch (Exception)
        {
            // The window keeps whatever title bar it has.
        }
    }

    // Runs on the window's thread.
    private void ApplyNow(CaptionPlan plan)
    {
        AppWindowTitleBar? bar;
        InputNonClientPointerSource? source;
        lock (gate)
        {
            bar = titleBar;
            source = pointerSource;
        }

        if (bar is null || source is null)
        {
            return;
        }

        try
        {
            RectInt32[] rects = [.. plan.Rects.Select(rect => new RectInt32(rect.X, rect.Y, rect.Width, rect.Height))];
            source.SetRegionRects(NonClientRegionKind.Caption, rects);
            CaptionColours? colours = plan.Colours;
            bar.ButtonBackgroundColor = Colour(colours?.Background);
            bar.ButtonForegroundColor = Colour(colours?.Foreground);
            bar.ButtonHoverBackgroundColor = Colour(colours?.HoverBackground);
            bar.ButtonHoverForegroundColor = Colour(colours?.HoverForeground);
            bar.ButtonPressedBackgroundColor = Colour(colours?.PressedBackground);
            bar.ButtonPressedForegroundColor = Colour(colours?.PressedForeground);
            bar.ButtonInactiveBackgroundColor = Colour(colours?.InactiveBackground);
            bar.ButtonInactiveForegroundColor = Colour(colours?.InactiveForeground);
        }
        catch (Exception)
        {
            // The window is closing or refused the change; the strips and colours stay as they are.
        }
    }

    // Null (the system default) for no colour.
    private static Windows.UI.Color? Colour(CaptionColour? colour) =>
        colour is { } c ? new Windows.UI.Color { A = c.A, R = c.R, G = c.G, B = c.B } : null;
}
