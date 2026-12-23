using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Photino.NET;

namespace Context;

/// <summary>
/// The window a show request brings back on Windows (job 518): the Win32 window behind
/// <see cref="PhotinoWindow.WindowHandle"/>, on Photino's window thread (<see cref="PhotinoWindow.Invoke"/>). It
/// restores with <c>ShowWindow(SW_RESTORE)</c>, raises with <c>SetForegroundWindow</c> (true only when the foreground
/// window is then this one) and flashes the taskbar button with <c>FlashWindowEx</c> until the window comes to the
/// front. <see cref="AllowForeground"/> is the second copy's side: it lets the running copy take the foreground. Any
/// failure is swallowed; no test loads this class (tests use a fake window).
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsFrontWindow : IFrontWindow
{
    private const int RestoreCommand = 9; // SW_RESTORE

    private const uint FlashTray = 0x2; // FLASHW_TRAY

    private const uint FlashUntilForeground = 0xC; // FLASHW_TIMERNOFG

    private readonly PhotinoWindow window;

    public WindowsFrontWindow(PhotinoWindow window)
    {
        this.window = window;
    }

    public bool IsMinimized
    {
        get
        {
            try
            {
                return IsIconic(window.WindowHandle);
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Lets the process <paramref name="processId"/> (the running copy) take the foreground, which Windows allows the
    /// process the user just started to grant. Never throws.
    /// </summary>
    public static void AllowForeground(int processId)
    {
        try
        {
            _ = AllowSetForegroundWindow(processId);
        }
        catch (Exception)
        {
            // The running copy then falls back to the taskbar flash.
        }
    }

    public void Invoke(Action action) => window.Invoke(action);

    public void Restore()
    {
        try
        {
            _ = ShowWindow(window.WindowHandle, RestoreCommand);
        }
        catch (Exception)
        {
            // The window stays as it is.
        }
    }

    public bool Raise()
    {
        try
        {
            IntPtr handle = window.WindowHandle;
            return handle != IntPtr.Zero && SetForegroundWindow(handle) && GetForegroundWindow() == handle;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void Flash()
    {
        try
        {
            FlashInfo info = new FlashInfo
            {
                Size = (uint)Marshal.SizeOf<FlashInfo>(),
                Window = window.WindowHandle,
                Flags = FlashTray | FlashUntilForeground,
                Count = 0,
                Timeout = 0,
            };
            _ = FlashWindowEx(ref info);
        }
        catch (Exception)
        {
            // No flash.
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public uint Size;
        public IntPtr Window;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    [DllImport("user32.dll", ExactSpelling = true, EntryPoint = "IsIconic")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll", ExactSpelling = true, EntryPoint = "ShowWindow")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr window, int command);

    [DllImport("user32.dll", ExactSpelling = true, EntryPoint = "SetForegroundWindow")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll", ExactSpelling = true, EntryPoint = "GetForegroundWindow")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true, EntryPoint = "FlashWindowEx")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlashWindowEx(ref FlashInfo info);

    [DllImport("user32.dll", ExactSpelling = true, EntryPoint = "AllowSetForegroundWindow")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int processId);
}
