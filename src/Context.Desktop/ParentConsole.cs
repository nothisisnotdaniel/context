using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Context;

/// <summary>
/// The terminal Context was started from (job 1173). On Windows a window app has no console of its own, so a message to
/// standard error shows nowhere until it joins the one of the program that started it; .NET has no call for that.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ParentConsole
{
    private const uint Parent = 0xFFFFFFFF; // ATTACH_PARENT_PROCESS

    /// <summary>Joins that console. Without one (a start from the desktop) nothing happens.</summary>
    public static void Attach() => _ = AttachConsole(Parent);

    [DllImport("kernel32.dll", ExactSpelling = true, EntryPoint = "AttachConsole")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(uint owner);
}
