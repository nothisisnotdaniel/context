using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Context.Tests;

// Job 1136: a fake Verdict data folder inside a test's own temp folder, never the real one.
internal static class VerdictFiles
{
    public const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    public static readonly DateTimeOffset Updated = new(2026, 10, 29, 9, 0, 0, TimeSpan.Zero);

    /// <summary>After every date the decision files of the tests have (job 1138).</summary>
    public static readonly DateTimeOffset AfterDecisions = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Makes the folder with its <c>intake</c>, <c>context-status</c> and <c>context-decisions</c>, as Verdict does at its start.</summary>
    public static void Make(string verdict)
    {
        foreach (string path in new[] { verdict, Path.Combine(verdict, "intake"), Path.Combine(verdict, "context-status"), Decisions(verdict) })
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

    /// <summary>The folder of job 1138.</summary>
    public static string Decisions(string verdict) => Path.Combine(verdict, "context-decisions");

    /// <summary>
    /// A decision file's fields as Verdict writes them (job 1138): Ana and Ben decide "Which one?" for "Red" on
    /// 2026-12-30, in the question ab12-42, or without a question when <paramref name="key"/> is null.
    /// </summary>
    public static Dictionary<string, object?> Decision(
        string request, string? key = "ab12-42", string question = "Which one?", string answer = "Red", int round = 1,
        string at = "2026-12-30T10:00:00Z", string? supersedes = null, object[]? verdicts = null, string[]? deciders = null) => new()
        {
            ["version"] = 1,
            ["id"] = request,
            ["asker"] = "me",
            ["question"] = question,
            ["context"] = "",
            ["options"] = new object[]
            {
                new { id = "a", title = answer, pros = Array.Empty<string>(), cons = Array.Empty<string>() },
                new { id = "b", title = "Blue", pros = new[] { "calm" }, cons = Array.Empty<string>() },
            },
            ["recommendation"] = null,
            ["deciders"] = deciders ?? ["ana", "ben"],
            ["consulted"] = Array.Empty<string>(),
            ["rule"] = "majority",
            ["verdicts"] = verdicts ?? [Given("ana", "a", "cheap to run"), Given("ben")],
            ["decidedOption"] = "a",
            ["decidedAt"] = at,
            ["contextSource"] = key is null ? null : new { note = "Plan", question = key },
            ["round"] = round,
            ["supersedes"] = supersedes is null ? null : new { id = supersedes, round = 1 },
        };

    /// <summary>One verdict in a decision file.</summary>
    public static object Given(string decider, string option = "a", string? reason = null) =>
        new { decider, option, at = "2026-12-29T10:00:00Z", reason };

    /// <summary>Writes a decision file under the name Verdict gives it and returns its path.</summary>
    public static string WriteDecision(string verdict, Dictionary<string, object?> decision)
    {
        string round = decision["round"] is int and > 1 ? $"@{decision["round"]}" : string.Empty;
        string path = Path.Combine(Decisions(verdict), $"{decision["id"]}{round}.json");
        File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(decision));
        return path;
    }

    /// <summary>A peer card as Verdict makes it, and the id on it.</summary>
    public static (string Id, string Card) Card(string name, byte seed)
    {
        string id = Base64Url.EncodeToString(Enumerable.Repeat(seed, 32).ToArray());
        string body = $"verdict-peer-v1.{Base64Url.EncodeToString(Encoding.UTF8.GetBytes(name))}.{id}.{id}";
        return (id, $"{body}.{Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(body))[..4])}");
    }

    public static void WritePeers(string verdict, params string[] cards) => File.WriteAllText(
        Path.Combine(verdict, "peers.json"),
        JsonSerializer.Serialize(new { version = 2, peers = cards.Select(card => new { card, verified = (string?)null }) }));

    public static void WriteSettings(string verdict, string name) =>
        File.WriteAllText(Path.Combine(verdict, "settings.json"), JsonSerializer.Serialize(new { version = 4, name }));

    /// <summary>Every file and folder below <paramref name="verdict"/> with its bytes and mode.</summary>
    public static string[] Snapshot(string verdict) => !Directory.Exists(verdict) ? [] : Directory
        .GetFileSystemEntries(verdict, "*", SearchOption.AllDirectories)
        .Order(StringComparer.Ordinal)
        .Select(p => $"{p} {(OperatingSystem.IsWindows() ? 0 : File.GetUnixFileMode(p))} "
            + (File.Exists(p) ? Convert.ToHexString(File.ReadAllBytes(p)) : "folder"))
        .ToArray();

    /// <summary>The names in <c>intake</c>, sorted.</summary>
    public static string[] Intake(string verdict) =>
        Directory.Exists(Path.Combine(verdict, "intake"))
            ? Directory.GetFileSystemEntries(Path.Combine(verdict, "intake")).Select(p => Path.GetFileName(p)).Order(StringComparer.Ordinal).ToArray()
            : [];
}
