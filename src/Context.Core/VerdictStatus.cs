using System.Text.Json;

namespace Context;

/// <summary>How a request that came from Context stands in Verdict, as its status file says (job 1136).</summary>
internal enum VerdictState
{
    Draft,
    Open,
    Decided,
    Undecided,
    Withdrawn,

    /// <summary>Decided, and a later decision replaced it.</summary>
    Superseded,

    /// <summary>The draft was thrown away and never sent.</summary>
    Discarded,
}

/// <summary>
/// One file of Verdict's <c>context-status/</c> (job 1136, docs/verdict.md). The files are untrusted: a file that isn't
/// strictly of the format is skipped, and the note's title in it is checked but not kept, so no text of a file can be
/// shown.
/// </summary>
internal sealed record VerdictStatus
{
    /// <summary>The folder in Verdict's data folder that holds the files.</summary>
    public const string FolderName = "context-status";

    /// <summary>The largest file that is read.</summary>
    public const int MaxBytes = 4096;

    /// <summary>The most files read per load: the ones written last.</summary>
    public const int MaxFiles = 1000;

    private const string Extension = ".json";
    private const int MaxRequestLength = 64;

    private static readonly string[] Properties =
    [
        "version", "note", "questionKey", "request", "round", "state", "verdictsGiven", "verdictsNeeded", "due", "updated",
    ];

    public VerdictStatus(
        string key, string request, VerdictState state, int given, int needed, DateTimeOffset? due, DateTimeOffset updated)
    {
        Key = key;
        Request = request;
        State = state;
        Given = given;
        Needed = needed;
        Due = due;
        Updated = updated;
    }

    /// <summary>The question's key as Context sent it (<c>ab12-1234</c>). Never shown.</summary>
    public string Key { get; }

    /// <summary>The request's id in Verdict. Never shown.</summary>
    public string Request { get; }

    public VerdictState State { get; }

    /// <summary>How many verdicts an open request has; else 0.</summary>
    public int Given { get; }

    /// <summary>How many verdicts an open request needs; else 0.</summary>
    public int Needed { get; }

    /// <summary>An open request's deadline, or <c>null</c>.</summary>
    public DateTimeOffset? Due { get; }

    /// <summary>When Verdict wrote the file.</summary>
    public DateTimeOffset Updated { get; }

    /// <summary>Returns only the type name: the ids come from a file another app wrote.</summary>
    public override string ToString() => nameof(VerdictStatus);

    /// <summary>True for a request's id: 1 to 64 of <c>A-Z a-z 0-9 _ -</c>.</summary>
    public static bool IsRequest(string id) =>
        id.Length is > 0 and <= MaxRequestLength && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    /// <summary>
    /// Every usable status in <paramref name="verdict"/>'s <c>context-status</c>, of the <see cref="MaxFiles"/> files
    /// written last; empty when the folder is missing, a link or unreadable. Never throws and never writes.
    /// </summary>
    public static IReadOnlyList<VerdictStatus> ReadAll(string verdict)
    {
        List<FileInfo> files;
        try
        {
            DirectoryInfo folder = new(Path.Combine(verdict, FolderName));
            if (!folder.Exists || folder.LinkTarget is not null)
            {
                return [];
            }

            files = folder.EnumerateFiles()
                .Where(f => f.Name.EndsWith(Extension, StringComparison.Ordinal) && IsRequest(f.Name[..^Extension.Length]))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ThenBy(f => f.Name, StringComparer.Ordinal)
                .Take(MaxFiles)
                .ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return [];
        }

        return files.Select(Read).OfType<VerdictStatus>().ToList();
    }

    private static VerdictStatus? Read(FileInfo file)
    {
        try
        {
            using FileStream stream = RegularFile.Open(
                file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, null);
            return Parse(BoundedFile.Read(stream, MaxBytes), file.Name[..^Extension.Length]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// The status in <paramref name="bytes"/>, the file of <paramref name="stem"/>, or <c>null</c> when it isn't strictly
    /// of the format.
    /// </summary>
    internal static VerdictStatus? Parse(byte[] bytes, string stem)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal)
                    .SequenceEqual(Properties.Order(StringComparer.Ordinal))
                || root.GetProperty("version").GetInt32() != 1
                || root.GetProperty("round").GetInt32() < 1
                || root.GetProperty("note").GetString() is not { } note
                || string.IsNullOrWhiteSpace(note) || note.Length > VerdictIntake.MaxNoteLength || note.Any(char.IsControl)
                || root.GetProperty("questionKey").GetString() is not { } key || !IsQuestionKey(key)
                || root.GetProperty("request").GetString() is not { } request || !IsRequest(request) || request != stem
                || StateOf(root.GetProperty("state").GetString()) is not { } state
                || !root.GetProperty("updated").TryGetDateTimeOffset(out DateTimeOffset updated))
            {
                return null;
            }

            int? given = IntOrNull(root.GetProperty("verdictsGiven"));
            int? needed = IntOrNull(root.GetProperty("verdictsNeeded"));
            JsonElement deadline = root.GetProperty("due");
            DateTimeOffset? due = deadline.ValueKind == JsonValueKind.Null ? null : deadline.GetDateTimeOffset();
            bool fits = state == VerdictState.Open
                ? given >= 0 && needed >= 1 && given <= needed
                : given is null && needed is null && due is null;
            return fits ? new VerdictStatus(key, request, state, given ?? 0, needed ?? 0, due, updated) : null;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or ArgumentException)
        {
            return null;
        }
    }

    private static int? IntOrNull(JsonElement value) => value.ValueKind == JsonValueKind.Null ? null : value.GetInt32();

    private static bool IsQuestionKey(string key) =>
        key.Length is > 0 and <= 100 && key.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or ':' or '-');

    private static VerdictState? StateOf(string? name) => name switch
    {
        "draft" => VerdictState.Draft,
        "open" => VerdictState.Open,
        "decided" => VerdictState.Decided,
        "undecided" => VerdictState.Undecided,
        "withdrawn" => VerdictState.Withdrawn,
        "superseded" => VerdictState.Superseded,
        "discarded" => VerdictState.Discarded,
        _ => null,
    };
}

/// <summary>How a question stands in Verdict, all in all (<see cref="VerdictStanding.Of"/>).</summary>
internal enum VerdictStandingKind
{
    /// <summary>Verdict doesn't have it, and Context never sent it.</summary>
    NotSent,

    /// <summary>Sent; Verdict has not said anything about it yet.</summary>
    Waiting,

    Draft,
    Open,

    /// <summary>Decided there, also when a later decision replaced that one.</summary>
    Decided,

    Undecided,
    Withdrawn,
    Discarded,

    /// <summary>Verdict took the file but gave no status for longer than <see cref="VerdictStanding.StatusWait"/>.</summary>
    NoStatus,
}

/// <summary>
/// How a question stands in Verdict (job 1136): the one rule over its intake file, its statuses and its last send.
/// </summary>
internal sealed record VerdictStanding
{
    /// <summary>How long a taken file without a status counts as waiting; Verdict retries a status every minute.</summary>
    public static readonly TimeSpan StatusWait = TimeSpan.FromMinutes(10);

    /// <summary>A question that was never sent.</summary>
    public static readonly VerdictStanding NotSent = new(VerdictStandingKind.NotSent);

    public VerdictStanding(VerdictStandingKind kind, int given = 0, int needed = 0, DateTimeOffset? due = null)
    {
        Kind = kind;
        Given = given;
        Needed = needed;
        Due = due;
    }

    public VerdictStandingKind Kind { get; }

    /// <summary>For <c>Open</c>: how many verdicts there are.</summary>
    public int Given { get; }

    /// <summary>For <c>Open</c>: how many verdicts are needed.</summary>
    public int Needed { get; }

    /// <summary>For <c>Open</c>: the deadline, or <c>null</c>.</summary>
    public DateTimeOffset? Due { get; }

    /// <summary>Whether Verdict has the question now, so it can't be decided in Context.</summary>
    public bool Blocks => Kind is VerdictStandingKind.Waiting or VerdictStandingKind.Draft or VerdictStandingKind.Open;

    /// <summary>Whether the question can be sent (again).</summary>
    public bool CanSend => !Blocks && Kind != VerdictStandingKind.Decided;

    /// <summary>
    /// The standing of one question. An open request wins, then a draft, then a waiting file
    /// (<paramref name="pending"/>), then a decision; otherwise the newest status of a request that the last send
    /// (<paramref name="sent"/>) didn't know yet counts, and without one the time since that send.
    /// </summary>
    public static VerdictStanding Of(
        bool pending, IReadOnlyList<VerdictStatus> statuses, VerdictSentQuestion? sent, DateTime utcNow)
    {
        // The id settles equal times, so the answer never depends on the order of the files.
        List<VerdictStatus> newest = statuses
            .OrderByDescending(s => s.Updated)
            .ThenBy(s => s.Request, StringComparer.Ordinal)
            .ToList();
        if (newest.Find(s => s.State == VerdictState.Open) is { } open)
        {
            return new VerdictStanding(VerdictStandingKind.Open, open.Given, open.Needed, open.Due);
        }

        if (newest.Exists(s => s.State == VerdictState.Draft))
        {
            return new VerdictStanding(VerdictStandingKind.Draft);
        }

        if (pending)
        {
            return new VerdictStanding(VerdictStandingKind.Waiting);
        }

        if (newest.Exists(s => s.State is VerdictState.Decided or VerdictState.Superseded))
        {
            return new VerdictStanding(VerdictStandingKind.Decided);
        }

        if (newest.Find(s => sent is null || !sent.Known.Contains(s.Request, StringComparer.Ordinal)) is { } ended)
        {
            return new VerdictStanding(ended.State switch
            {
                VerdictState.Undecided => VerdictStandingKind.Undecided,
                VerdictState.Withdrawn => VerdictStandingKind.Withdrawn,
                _ => VerdictStandingKind.Discarded,
            });
        }

        if (sent is null)
        {
            return NotSent;
        }

        // Duration: a clock that was set back must not keep the question waiting for longer either.
        return new VerdictStanding(
            (utcNow - sent.Sent).Duration() < StatusWait ? VerdictStandingKind.Waiting : VerdictStandingKind.NoStatus);
    }

    /// <summary>
    /// The standing of each of <paramref name="keys"/>, with one read of Verdict's folder and of <paramref name="sent"/>.
    /// Never throws and never writes; an unreadable record counts as none here (a send refuses it).
    /// </summary>
    public static IReadOnlyDictionary<string, VerdictStanding> Read(
        string verdict, VerdictSent sent, IEnumerable<string> keys, DateTime utcNow)
    {
        // Verdict writes the status before it deletes the file it took: files first, so none is missed in between.
        List<(string Key, bool Pending)> asked = keys.Distinct(StringComparer.Ordinal)
            .Select(k => (k, VerdictIntake.IsPending(verdict, k)))
            .ToList();
        if (asked.Count == 0)
        {
            return new Dictionary<string, VerdictStanding>();
        }

        ILookup<string, VerdictStatus> statuses = VerdictStatus.ReadAll(verdict).ToLookup(s => s.Key, StringComparer.Ordinal);
        Dictionary<string, VerdictSentQuestion> sends = [];
        try
        {
            sends = sent.Read().ToDictionary(q => q.Key, StringComparer.Ordinal);
        }
        catch (VerdictSentException)
        {
            // Said by the send, which refuses.
        }

        return asked.ToDictionary(
            a => a.Key,
            a => Of(a.Pending, statuses[a.Key].ToList(), sends.GetValueOrDefault(a.Key), utcNow),
            StringComparer.Ordinal);
    }
}
