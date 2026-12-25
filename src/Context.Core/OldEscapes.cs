namespace Context;

/// <summary>
/// Job 970: the check behind the desktop's <c>Clean up old escapes</c>. The editor bundle works out which backslash
/// escapes a note doesn't need; this check makes sure its answer only removes backslashes, so nothing else of the
/// note can change on disk.
/// </summary>
internal static class OldEscapes
{
    /// <summary>
    /// True when <paramref name="after"/> is <paramref name="before"/> with at least one <c>\</c> removed and nothing
    /// else changed, and each removed <c>\</c> stood in front of ASCII punctuation other than <c>|</c> (in
    /// <paramref name="before"/>). In a run of backslashes any of them may go, since each but the last stands in front
    /// of another backslash; the last one only before such punctuation.
    /// </summary>
    public static bool IsEscapeRemoval(string? before, string? after)
    {
        if (before is null || after is null || after.Length >= before.Length)
        {
            return false;
        }

        int i = 0;
        int j = 0;
        while (i < before.Length)
        {
            if (before[i] != '\\')
            {
                if (j >= after.Length || after[j] != before[i])
                {
                    return false;
                }

                i++;
                j++;
                continue;
            }

            int run = Run(before, i);
            int kept = Run(after, j);
            if (kept > run)
            {
                return false;
            }

            if (kept == 0 && !IsEscapable(i + run < before.Length ? before[i + run] : '\0'))
            {
                return false;
            }

            i += run;
            j += kept;
        }

        return j == after.Length;
    }

    // ASCII punctuation other than '|': the characters after which a removed backslash was an escape.
    private static bool IsEscapable(char c) =>
        c != '|' && (c is >= '!' and <= '/' or >= ':' and <= '@' or >= '[' and <= '`' or >= '{' and <= '~');

    // The number of backslashes starting at index start.
    private static int Run(string text, int start)
    {
        int end = start;
        while (end < text.Length && text[end] == '\\')
        {
            end++;
        }

        return end - start;
    }
}
