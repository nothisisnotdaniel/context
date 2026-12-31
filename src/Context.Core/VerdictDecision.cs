using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace Context;

/// <summary>Why a file of Verdict's <c>context-decisions</c> isn't used (job 1138). No text of the file is ever kept.</summary>
internal enum VerdictRefusal
{
    /// <summary>The whole folder is a link.</summary>
    LinkedFolder,

    /// <summary>The folder or a file can't be read.</summary>
    Unreadable,

    /// <summary>A link, a folder or another special file.</summary>
    NotAFile,

    /// <summary>Over <see cref="VerdictDecision.MaxBytes"/>.</summary>
    TooLarge,

    /// <summary>Not strictly a decision of version 1.</summary>
    Damaged,

    /// <summary>A version other than 1.</summary>
    OtherVersion,

    /// <summary>The file's name doesn't match its <c>id</c> and <c>round</c>.</summary>
    WrongName,

    /// <summary>Beyond the newest <see cref="VerdictDecision.MaxFiles"/> files or <see cref="VerdictDecision.MaxTotalBytes"/>.</summary>
    TooMany,

    /// <summary>Its question's key is in no note and was never sent from here.</summary>
    UnknownQuestion,

    /// <summary>Decided more than <see cref="VerdictDecision.MaxAhead"/> after now.</summary>
    Future,
}

/// <summary>One decider of a <see cref="VerdictDecision"/> and that person's verdict, if any. All texts are raw.</summary>
internal sealed record VerdictDecider
{
    public VerdictDecider(string id, string? option, string? reason)
    {
        Id = id;
        Option = option;
        Reason = reason;
    }

    /// <summary>Returns only the type name: the texts come from a file another app wrote.</summary>
    public override string ToString() => nameof(VerdictDecider);

    /// <summary>The person's id, a public key.</summary>
    public string Id { get; }

    /// <summary>The title of the option this person chose, or <c>null</c> without a verdict.</summary>
    public string? Option { get; }

    /// <summary>The reason given, or <c>null</c>.</summary>
    public string? Reason { get; }
}

/// <summary>What <see cref="VerdictDecision.ReadAll"/> found: the usable decisions and how many files it refused, by reason.</summary>
internal sealed record VerdictDecisionFiles
{
    public VerdictDecisionFiles(IReadOnlyList<VerdictDecision> decisions, IReadOnlyDictionary<VerdictRefusal, int> refused)
    {
        Decisions = decisions;
        Refused = refused;
    }

    /// <summary>Returns only the type name: the texts come from files another app wrote.</summary>
    public override string ToString() => nameof(VerdictDecisionFiles);

    public IReadOnlyList<VerdictDecision> Decisions { get; }

    public IReadOnlyDictionary<VerdictRefusal, int> Refused { get; }
}

/// <summary>
/// One file of Verdict's <c>context-decisions/</c> (job 1138, docs/verdict.md): a decision made there, one round of one
/// request. The files are untrusted: one that isn't strictly of the format is refused and only counted. Every text here
/// is raw; <see cref="VerdictDecisionText"/> makes it safe before it is shown or written.
/// </summary>
internal sealed record VerdictDecision
{
    /// <summary>The folder in Verdict's data folder that holds the files.</summary>
    public const string FolderName = "context-decisions";

    /// <summary>The largest file that is read (1 MiB).</summary>
    public const int MaxBytes = 1024 * 1024;

    /// <summary>The most files read per load: the ones written last.</summary>
    public const int MaxFiles = 1000;

    /// <summary>The most bytes read per load, all files together (32 MiB).</summary>
    public const long MaxTotalBytes = 32L * 1024 * 1024;

    /// <summary>
    /// How far after now a decision may be dated, for clocks that differ. One dated later would count as the newest of
    /// its question for good.
    /// </summary>
    public static readonly TimeSpan MaxAhead = TimeSpan.FromDays(1);

    private const string Extension = ".json";
    private const int MaxIdLength = 100;
    private const string TimeFormat = "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'";

    private static readonly string[] Rules = ["single-owner", "all-agree", "majority", "consult-then-owner"];

    public VerdictDecision(
        string request,
        int round,
        string asker,
        string question,
        string answer,
        IReadOnlyList<VerdictDecider> deciders,
        DateTimeOffset decidedAt,
        string? key,
        string? supersedes,
        string hash)
    {
        Request = request;
        Round = round;
        Asker = asker;
        Question = question;
        Answer = answer;
        Deciders = deciders;
        DecidedAt = decidedAt;
        Key = key;
        Supersedes = supersedes;
        Hash = hash;
    }

    /// <summary>Returns only the type name: the texts come from a file another app wrote.</summary>
    public override string ToString() => nameof(VerdictDecision);

    /// <summary>The request's id in Verdict.</summary>
    public string Request { get; }

    /// <summary>The request's round, from 1.</summary>
    public int Round { get; }

    /// <summary>The id of the person who asked.</summary>
    public string Asker { get; }

    public string Question { get; }

    /// <summary>The title of the decided option.</summary>
    public string Answer { get; }

    /// <summary>The deciders in the file's order; <see cref="VerdictDecider.Option"/> is set for everyone with a verdict.</summary>
    public IReadOnlyList<VerdictDecider> Deciders { get; }

    public DateTimeOffset DecidedAt { get; }

    /// <summary>The key of the Context question it answers (<c>ab12-1234</c>), or <c>null</c> when it started in Verdict.</summary>
    public string? Key { get; }

    /// <summary>The id of the request this one replaces, or <c>null</c>.</summary>
    public string? Supersedes { get; }

    /// <summary>The SHA-256 of the file's bytes, in hex: tells whether the file is still the one that was shown.</summary>
    public string Hash { get; }

    /// <summary>True for a request's id: 1 to 100 of <c>A-Z a-z 0-9 . _ : -</c>.</summary>
    public static bool IsRequest(string id) =>
        id.Length is > 0 and <= MaxIdLength && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or ':' or '-');

    /// <summary>
    /// Every usable decision in <paramref name="verdict"/>'s <c>context-decisions</c>, of the <see cref="MaxFiles"/>
    /// files written last and at most <see cref="MaxTotalBytes"/> together, newest file first, and what was refused.
    /// Files without <c>.json</c> (Verdict's unfinished <c>.tmp</c>) don't count. <paramref name="now"/> is the current
    /// time, for <see cref="MaxAhead"/>. Never throws and never writes.
    /// </summary>
    public static VerdictDecisionFiles ReadAll(string verdict, DateTimeOffset now)
    {
        List<VerdictDecision> decisions = [];
        Dictionary<VerdictRefusal, int> refused = [];
        void Refuse(VerdictRefusal reason, int count = 1) => refused[reason] = refused.GetValueOrDefault(reason) + count;

        string path = Path.Combine(verdict, FolderName);
        VerdictDecisionFiles Linked() => new([], new Dictionary<VerdictRefusal, int> { [VerdictRefusal.LinkedFolder] = 1 });

        List<FileSystemInfo> files;
        try
        {
            DirectoryInfo folder = new(path);
            if (folder.LinkTarget is not null)
            {
                return Linked();
            }

            if (!folder.Exists)
            {
                return new VerdictDecisionFiles(decisions, refused);
            }

            // Not EnumerateFiles: a folder named like a decision is refused and counted, not passed over.
            files = folder.EnumerateFileSystemInfos()
                .Where(f => f.Name.EndsWith(Extension, StringComparison.Ordinal))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ThenBy(f => f.Name, StringComparer.Ordinal)
                .ToList();
        }
        catch (Exception e) when (IsReadError(e))
        {
            Refuse(VerdictRefusal.Unreadable);
            return new VerdictDecisionFiles(decisions, refused);
        }

        long left = MaxTotalBytes;
        for (int i = 0; i < files.Count; i++)
        {
            if (i == MaxFiles || left <= 0)
            {
                Refuse(VerdictRefusal.TooMany, files.Count - i);
                break;
            }

            (VerdictDecision? decision, VerdictRefusal reason) = Read(files[i], ref left);
            if (decision is null)
            {
                Refuse(reason);
            }
            else if (decision.DecidedAt - now > MaxAhead)
            {
                Refuse(VerdictRefusal.Future);
            }
            else
            {
                decisions.Add(decision);
            }
        }

        // The files were opened by path, so a folder that became a link meanwhile spoils all of them.
        try
        {
            return new DirectoryInfo(path).LinkTarget is null ? new VerdictDecisionFiles(decisions, refused) : Linked();
        }
        catch (Exception e) when (IsReadError(e))
        {
            Refuse(VerdictRefusal.Unreadable);
            return new VerdictDecisionFiles([], refused);
        }
    }

    // One file, reading at most left bytes, which it takes off.
    private static (VerdictDecision? Decision, VerdictRefusal Reason) Read(FileSystemInfo file, ref long left)
    {
        byte[] bytes;
        try
        {
            if (file is DirectoryInfo || file.LinkTarget is not null)
            {
                return (null, VerdictRefusal.NotAFile);
            }

            using FileStream stream = RegularFile.Open(
                file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, null);
            bytes = BoundedFile.Read(stream, Math.Min(MaxBytes, left));
        }
        catch (NotRegularFileException)
        {
            return (null, VerdictRefusal.NotAFile);
        }
        catch (FileTooLargeException)
        {
            if (left >= MaxBytes)
            {
                return (null, VerdictRefusal.TooLarge);
            }

            left = 0;
            return (null, VerdictRefusal.TooMany);
        }
        catch (Exception e) when (IsReadError(e))
        {
            return (null, VerdictRefusal.Unreadable);
        }

        left -= bytes.Length;
        return Parse(bytes, file.Name[..^Extension.Length]);
    }

    private static bool IsReadError(Exception e) =>
        e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException
            or System.Security.SecurityException;

    /// <summary>
    /// The decision in <paramref name="bytes"/>, the file of <paramref name="stem"/> (<c>&lt;id&gt;</c>, or
    /// <c>&lt;id&gt;@&lt;round&gt;</c> from round 2), or the reason it is refused. Unknown fields are ignored.
    /// </summary>
    internal static (VerdictDecision? Decision, VerdictRefusal Reason) Parse(byte[] bytes, string stem)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
            JsonElement root = document.RootElement;
            if (root.GetProperty("version").GetInt32() != 1)
            {
                return (null, VerdictRefusal.OtherVersion);
            }

            string request = Id(root);
            int round = root.TryGetProperty("round", out JsonElement value) ? RoundOf(value) : 1;
            VerdictDecision decision = Decision(root, request, round, Convert.ToHexStringLower(SHA256.HashData(bytes)));
            string name = round == 1 ? request : $"{request}@{round.ToString(CultureInfo.InvariantCulture)}";
            return string.Equals(name, stem, StringComparison.Ordinal) ? (decision, default) : (null, VerdictRefusal.WrongName);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or ArgumentException
            or KeyNotFoundException)
        {
            return (null, VerdictRefusal.Damaged);
        }
    }

    // Everything but the request's id and round. A field of another kind or a bad value throws, for Parse to refuse.
    private static VerdictDecision Decision(JsonElement root, string request, int round, string hash)
    {
        string asker = Text(root, "asker");
        string question = Text(root, "question");
        _ = Text(root, "context");
        _ = OptionalText(root, "recommendation");
        _ = Texts(root, "consulted");
        Require(Rules.Contains(Text(root, "rule"), StringComparer.Ordinal));

        Dictionary<string, string> options = new(StringComparer.Ordinal);
        foreach (JsonElement option in root.GetProperty("options").EnumerateArray())
        {
            _ = Texts(option, "pros");
            _ = Texts(option, "cons");
            options.Add(Text(option, "id"), Text(option, "title"));
        }

        Dictionary<string, (string Option, string? Reason)> verdicts = new(StringComparer.Ordinal);
        foreach (JsonElement verdict in root.GetProperty("verdicts").EnumerateArray())
        {
            _ = Time(verdict, "at");
            verdicts.Add(Text(verdict, "decider"), (options[Text(verdict, "option")], OptionalText(verdict, "reason")));
        }

        string answer = options[Text(root, "decidedOption")];
        List<string> deciders = Texts(root, "deciders");
        // Something has to be left to show and to write.
        Require(VerdictDecisionText.Inert(question).Length > 0 && VerdictDecisionText.Inert(answer).Length > 0);
        Require(deciders.Count > 0 && deciders.Distinct(StringComparer.Ordinal).Count() == deciders.Count);
        Require(verdicts.Keys.All(deciders.ToHashSet(StringComparer.Ordinal).Contains));
        return new VerdictDecision(
            request,
            round,
            asker,
            question,
            answer,
            deciders.Select(d => verdicts.TryGetValue(d, out (string Option, string? Reason) given)
                ? new VerdictDecider(d, given.Option, given.Reason)
                : new VerdictDecider(d, null, null)).ToList(),
            Time(root, "decidedAt"),
            Source(root),
            Superseded(root),
            hash);
    }

    private static string Id(JsonElement parent)
    {
        string id = Text(parent, "id");
        Require(IsRequest(id));
        return id;
    }

    private static int RoundOf(JsonElement value)
    {
        int round = value.GetInt32();
        Require(round >= 1);
        return round;
    }

    // The key in contextSource, whose note is checked but not kept; null when the decision started in Verdict.
    private static string? Source(JsonElement root)
    {
        JsonElement source = root.GetProperty("contextSource");
        if (source.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        string note = Text(source, "note");
        string key = Text(source, "question");
        Require(!string.IsNullOrWhiteSpace(note) && note.Length <= VerdictIntake.MaxNoteLength && !note.Any(char.IsControl));
        Require(IsRequest(key));
        return key;
    }

    private static string? Superseded(JsonElement root)
    {
        if (!root.TryGetProperty("supersedes", out JsonElement value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        _ = RoundOf(value.GetProperty("round"));
        return Id(value);
    }

    private static void Require(bool holds)
    {
        if (!holds)
        {
            throw new FormatException();
        }
    }

    private static string Text(JsonElement parent, string name) =>
        parent.GetProperty(name).GetString() ?? throw new FormatException();

    private static string? OptionalText(JsonElement parent, string name) => parent.GetProperty(name).GetString();

    private static List<string> Texts(JsonElement parent, string name) =>
        parent.GetProperty(name).EnumerateArray().Select(t => t.GetString() ?? throw new FormatException()).ToList();

    private static DateTimeOffset Time(JsonElement parent, string name) => new(
        DateTime.ParseExact(
            Text(parent, name), TimeFormat, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal),
        TimeSpan.Zero);
}
