namespace Context;

/// <summary>
/// The one rule for paths that name a Windows device, the same on every OS and without touching the file system: a
/// device prefix (<c>\\.\</c>, <c>\\?\</c>, <c>\??\</c>, with <c>\</c> and <c>/</c> in any mix) or a last segment
/// whose name Windows reserves (<c>CON</c>, <c>PRN</c>, <c>AUX</c>, <c>NUL</c>, <c>COM1</c>-<c>COM9</c>,
/// <c>LPT1</c>-<c>LPT9</c> and the superscript digit forms, with any extension, in any case).
/// </summary>
internal static class DeviceNames
{
    /// <summary>
    /// Device names Windows reserves, with or without an extension: <c>CON</c>, <c>PRN</c>, <c>AUX</c>,
    /// <c>NUL</c>, <c>COM1</c>-<c>COM9</c>, <c>LPT1</c>-<c>LPT9</c> and the superscript digit forms.
    /// </summary>
    internal static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "COM\u00B9", "COM\u00B2", "COM\u00B3",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        "LPT\u00B9", "LPT\u00B2", "LPT\u00B3",
    };

    /// <summary>
    /// True when <paramref name="path"/> starts with a device prefix, or when its last segment (after the last
    /// <c>\</c> or <c>/</c>) has a reserved stem: the part before its first <c>.</c> or <c>:</c>, trailing spaces
    /// removed.
    /// </summary>
    public static bool IsDevicePath(string path)
    {
        if (HasDevicePrefix(path))
        {
            return true;
        }

        int slash = path.LastIndexOfAny(['\\', '/']);
        string name = path[(slash + 1)..];
        int end = name.IndexOfAny(['.', ':']);
        string stem = (end < 0 ? name : name[..end]).TrimEnd(' ');
        return Reserved.Contains(stem);
    }

    private static bool HasDevicePrefix(string path)
    {
        if (path.Length < 4 || !IsSeparator(path[0]) || !IsSeparator(path[3]))
        {
            return false;
        }

        bool dosDevice = IsSeparator(path[1]) && path[2] is ('.' or '?');
        bool ntObject = path[1] == '?' && path[2] == '?';
        return dosDevice || ntObject;
    }

    private static bool IsSeparator(char c) => c is '\\' or '/';
}
