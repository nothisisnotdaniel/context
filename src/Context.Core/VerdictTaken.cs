using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Context;

/// <summary>
/// <c>verdict-decisions.json</c> can't be read, is too large or isn't of its shape; it is never overwritten then.
/// </summary>
internal sealed class VerdictTakenException : IOException
{
    public VerdictTakenException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>The paragraph a taken decision was written as (job 1138), without any of its text.</summary>
internal sealed record VerdictTakenText
{
    public VerdictTakenText(string token, int asked, string hash)
    {
        Token = token;
        Asked = asked;
        Hash = hash;
    }

    /// <summary>The number it stands under, as a full token in lower case (<c>ab12-43</c>).</summary>
    public string Token { get; }

    /// <summary>How many characters of the paragraph, after the marker and its token, are the question.</summary>
    public int Asked { get; }

    /// <summary>The <see cref="VerdictTaken.HashOf"/> the paragraph: one that differs now was edited since.</summary>
    public string Hash { get; }
}

/// <summary>One decision of Verdict the user took into a note or dismissed (job 1138).</summary>
internal sealed record VerdictTakenDecision
{
    public VerdictTakenDecision(
        string request, int round, string? key, string? supersedes, DateTimeOffset decidedAt, string answer, VerdictTakenText? written)
    {
        Request = request;
        Round = round;
        Key = key;
        Supersedes = supersedes;
        DecidedAt = decidedAt;
        Answer = answer;
        Written = written;
    }

    /// <summary>The entry for <paramref name="decision"/>, taken as <paramref name="written"/> or, with <c>null</c>, dismissed.</summary>
    public static VerdictTakenDecision For(VerdictDecision decision, VerdictTakenText? written) => new(
        decision.Request, decision.Round, decision.Key, decision.Supersedes, decision.DecidedAt,
        VerdictTaken.HashOf(decision.Answer), written);

    public string Request { get; }

    public int Round { get; }

    /// <summary>The key of the Context question, or <c>null</c> when the decision started in Verdict.</summary>
    public string? Key { get; }

    /// <summary>The request it replaced in Verdict, or <c>null</c>.</summary>
    public string? Supersedes { get; }

    public DateTimeOffset DecidedAt { get; }

    /// <summary>The <see cref="VerdictTaken.HashOf"/> the decided option's title, to tell another answer from the same one.</summary>
    public string Answer { get; }

    /// <summary>What was written, or <c>null</c> when the decision was dismissed.</summary>
    public VerdictTakenText? Written { get; }

    /// <summary>Whether this is <paramref name="decision"/>: the same round of the same request.</summary>
    public bool Is(VerdictDecision decision) =>
        Round == decision.Round && string.Equals(Request, decision.Request, StringComparison.Ordinal);
}

/// <summary>
/// <c>&lt;root&gt;/verdict-decisions.json</c> (job 1138): <c>{"decisions":[{"request","round","key","supersedes",
/// "decidedAt","answer","written":{"token","asked","hash"}|null}, …]}</c>, the decisions of Verdict that were taken
/// (<c>written</c>) or dismissed (<c>null</c>), oldest first, at most <see cref="MaxDecisions"/>. It holds ids, numbers
/// and hashes, no text. A broken file is not read as empty: <see cref="Read"/> throws, and nothing is taken or dismissed.
/// </summary>
internal sealed class VerdictTaken
{
    /// <summary>The file's name in the root.</summary>
    public const string FileName = "verdict-decisions.json";

    /// <summary>The most decisions the file keeps; a save drops the oldest beyond it.</summary>
    public const int MaxDecisions = 1000;

    /// <summary>The largest file that is read (1 MiB); a save drops the oldest decisions until the file fits.</summary>
    public const long MaxBytes = 1024 * 1024;

    private const string DecisionsKey = "decisions";
    private const int HashLength = 64;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly string root;

    public VerdictTaken(string root)
    {
        this.root = root;
    }

    /// <summary>The file's full path.</summary>
    public string FilePath => Path.Combine(root, FileName);

    /// <summary>The SHA-256 of <paramref name="text"/> in lower-case hex.</summary>
    public static string HashOf(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>
    /// The recorded decisions, oldest first; a missing file is empty. Throws <see cref="VerdictTakenException"/> when the
    /// file can't be read, is no regular file, is over <see cref="MaxBytes"/> or isn't of its shape.
    /// </summary>
    public IReadOnlyList<VerdictTakenDecision> Read()
    {
        byte[] bytes;
        try
        {
            using FileStream stream = RegularFile.Open(
                FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, null);
            bytes = BoundedFile.Read(stream, MaxBytes);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new VerdictTakenException($"Can't read {FileName}.", ex);
        }

        return Parse(bytes);
    }

    /// <summary>
    /// Writes <paramref name="decisions"/> (oldest first) through a private temp file and a move, keeping only the last
    /// <see cref="MaxDecisions"/>, and dropping more of the oldest while the file would be over <see cref="MaxBytes"/>.
    /// Creates the root folder when missing. Throws <see cref="IOException"/> or
    /// <see cref="UnauthorizedAccessException"/> when it can't be written.
    /// </summary>
    public void Save(IReadOnlyList<VerdictTakenDecision> decisions)
    {
        List<JsonObject> kept = [];
        long size = Utf8NoBom.GetByteCount($"{{\"{DecisionsKey}\":[]}}\n");
        foreach (VerdictTakenDecision decision in decisions.Reverse().Take(MaxDecisions))
        {
            JsonObject one = ToJson(decision);
            size += Utf8NoBom.GetByteCount(one.ToJsonString()) + 1;
            if (size > MaxBytes)
            {
                break;
            }

            kept.Add(one);
        }

        kept.Reverse();
        JsonObject document = new() { [DecisionsKey] = new JsonArray([.. kept]) };
        PrivateFile.CreateFolder(root);
        string temp = Path.Combine(root, $".{FileName}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (FileStream stream = PrivateFile.OpenNew(temp))
            {
                stream.Write(Utf8NoBom.GetBytes(document.ToJsonString() + "\n"));
            }

            File.Move(temp, FilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    private static JsonObject ToJson(VerdictTakenDecision decision) => new()
    {
        ["request"] = decision.Request,
        ["round"] = decision.Round,
        ["key"] = decision.Key,
        ["supersedes"] = decision.Supersedes,
        ["decidedAt"] = decision.DecidedAt.ToString("O", CultureInfo.InvariantCulture),
        ["answer"] = decision.Answer,
        ["written"] = decision.Written is not { } written
            ? null
            : new JsonObject { ["token"] = written.Token, ["asked"] = written.Asked, ["hash"] = written.Hash },
    };

    private static List<VerdictTakenDecision> Parse(byte[] bytes)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
            JsonElement list = document.RootElement.GetProperty(DecisionsKey);
            if (list.GetArrayLength() > MaxDecisions)
            {
                throw new VerdictTakenException($"Too many decisions in {FileName}.");
            }

            return list.EnumerateArray().Select(FromJson).ToList();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException
            or ArgumentException)
        {
            throw new VerdictTakenException($"Not a valid {FileName}.", ex);
        }
    }

    private static VerdictTakenDecision FromJson(JsonElement item)
    {
        string request = Checked(item.GetProperty("request").GetString(), VerdictDecision.IsRequest);
        int round = item.GetProperty("round").GetInt32();
        string? key = item.GetProperty("key").GetString();
        string? supersedes = item.GetProperty("supersedes").GetString();
        if (round < 1 || (key is not null && !VerdictDecision.IsRequest(key))
            || (supersedes is not null && !VerdictDecision.IsRequest(supersedes)))
        {
            throw new FormatException();
        }

        JsonElement written = item.GetProperty("written");
        VerdictTakenText? text = null;
        if (written.ValueKind != JsonValueKind.Null)
        {
            int asked = written.GetProperty("asked").GetInt32();
            text = new VerdictTakenText(
                Checked(written.GetProperty("token").GetString(), VerdictDecision.IsRequest),
                asked >= 1 ? asked : throw new FormatException(),
                Checked(written.GetProperty("hash").GetString(), IsHash));
        }

        return new VerdictTakenDecision(
            request, round, key, supersedes, item.GetProperty("decidedAt").GetDateTimeOffset(),
            Checked(item.GetProperty("answer").GetString(), IsHash), text);
    }

    private static string Checked(string? value, Func<string, bool> valid) =>
        value is not null && valid(value) ? value : throw new FormatException();

    private static bool IsHash(string value) => value.Length == HashLength && value.All(char.IsAsciiHexDigitLower);
}
