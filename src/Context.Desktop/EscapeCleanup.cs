using System.Text.Json;

namespace Context;

/// <summary>Job 970: one line the old escape cleanup changes, 1-based, before and after (whole source lines).</summary>
internal sealed record EscapeCleanupLine
{
    public EscapeCleanupLine(int line, string before, string after)
    {
        Line = line;
        Before = before;
        After = after;
    }

    public int Line { get; }

    public string Before { get; }

    public string After { get; }
}

/// <summary>
/// Job 970: the editor bundle's answer to <c>oldEscapeCleanupJson</c>: the cleaned text, how many escapes it removes,
/// the lines that change and whether the check stopped at its cap.
/// </summary>
internal sealed record EscapeCleanup
{
    public EscapeCleanup(string text, int removed, IReadOnlyList<EscapeCleanupLine> lines, bool capped)
    {
        Text = text;
        Removed = removed;
        Lines = lines;
        Capped = capped;
    }

    public string Text { get; }

    public int Removed { get; }

    public IReadOnlyList<EscapeCleanupLine> Lines { get; }

    public bool Capped { get; }

    /// <summary>
    /// The answer in <paramref name="json"/>, or null when it is not an object with a string <c>text</c>, a
    /// non-negative whole <c>removed</c>, a <c>lines</c> array of objects with a positive whole <c>line</c> and string
    /// <c>before</c> and <c>after</c>, and a boolean <c>capped</c>; also null when <c>removed</c> is 0 but lines are
    /// listed, or the other way round. Never throws.
    /// </summary>
    public static EscapeCleanup? TryParse(string? json)
    {
        if (json is null)
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("text", out JsonElement text) || text.ValueKind != JsonValueKind.String
                || !root.TryGetProperty("removed", out JsonElement removed)
                || removed.ValueKind != JsonValueKind.Number || !removed.TryGetInt32(out int count)
                || count < 0
                || !root.TryGetProperty("lines", out JsonElement lines) || lines.ValueKind != JsonValueKind.Array
                || !root.TryGetProperty("capped", out JsonElement capped)
                || capped.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                return null;
            }

            EscapeCleanupLine?[] read = lines.EnumerateArray().Select(LineOf).ToArray();
            if (read.Any(l => l is null))
            {
                return null;
            }

            EscapeCleanupLine[] changed = read.Select(l => l!).ToArray();
            if ((count == 0) != (changed.Length == 0))
            {
                return null;
            }

            return new EscapeCleanup(text.GetString()!, count, changed, capped.GetBoolean());
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // One entry of lines, or null when it is not an object with a positive whole line and string before and after.
    private static EscapeCleanupLine? LineOf(JsonElement line)
    {
        if (line.ValueKind != JsonValueKind.Object
            || !line.TryGetProperty("line", out JsonElement number)
            || number.ValueKind != JsonValueKind.Number || !number.TryGetInt32(out int at) || at < 1
            || !line.TryGetProperty("before", out JsonElement before) || before.ValueKind != JsonValueKind.String
            || !line.TryGetProperty("after", out JsonElement after) || after.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return new EscapeCleanupLine(at, before.GetString()!, after.GetString()!);
    }
}
