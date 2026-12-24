namespace Context.Tests;

// Job 895: writes and removes a regular file with a Windows device name (con.md) in a test's own temp folder. On
// Windows a plain path to such a name opens the device, so both go through the \\?\ form of the full path there.
internal static class DeviceFile
{
    public static void Write(string path, string text) => File.WriteAllText(Raw(path), text);

    public static void Delete(string path)
    {
        string raw = Raw(path);
        if (File.Exists(raw))
        {
            File.Delete(raw);
        }
    }

    private static string Raw(string path) => OperatingSystem.IsWindows() ? @"\\?\" + Path.GetFullPath(path) : path;
}
