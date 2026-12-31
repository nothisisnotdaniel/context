using System.Text;
using System.Text.Json;

namespace Context.Tests;

// Job 1136: a fake Verdict data folder inside a test's own temp folder, never the real one.
internal static class VerdictFiles
{
    public const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    public static readonly DateTimeOffset Updated = new(2026, 10, 29, 9, 0, 0, TimeSpan.Zero);

    /// <summary>Makes the folder with its <c>intake</c> and <c>context-status</c>, as Verdict does at its start.</summary>
    public static void Make(string verdict)
    {
        foreach (string path in new[] { verdict, Path.Combine(verdict, "intake"), Path.Combine(verdict, "context-status") })
        {
            if (OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(path);
            }
            else
            {
                Directory.CreateDirectory(path, OwnerOnly);
            }
        }
    }

    /// <summary>A status file's text as Verdict writes it; an open request has 1 of 3 verdicts, due 2026-11-05.</summary>
    public static string Status(string request, string state, string key = "ab12-42", DateTimeOffset? updated = null, string note = "Plan")
    {
        bool open = state == "open";
        return JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["version"] = 1,
            ["note"] = note,
            ["questionKey"] = key,
            ["request"] = request,
            ["round"] = 1,
            ["state"] = state,
            ["verdictsGiven"] = open ? 1 : null,
            ["verdictsNeeded"] = open ? 3 : null,
            ["due"] = open ? "2026-11-05T12:00:00+00:00" : null,
            ["updated"] = (updated ?? Updated).ToString("O"),
        });
    }

    public static string StatusPath(string verdict, string request) => Path.Combine(verdict, "context-status", request + ".json");

    public static void WriteStatus(
        string verdict, string request, string state, string key = "ab12-42", DateTimeOffset? updated = null, string note = "Plan") =>
        File.WriteAllText(StatusPath(verdict, request), Status(request, state, key, updated, note), new UTF8Encoding(false));

    /// <summary>The names in <c>intake</c>, sorted.</summary>
    public static string[] Intake(string verdict) =>
        Directory.Exists(Path.Combine(verdict, "intake"))
            ? Directory.GetFileSystemEntries(Path.Combine(verdict, "intake")).Select(p => Path.GetFileName(p)).Order(StringComparer.Ordinal).ToArray()
            : [];
}
