using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Context;

/// <summary><c>verdict-sent.json</c> can't be read, is too large or isn't of its shape; it is never overwritten then.</summary>
internal sealed class VerdictSentException : IOException
{
    public VerdictSentException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>The last send of one question to Verdict (job 1136).</summary>
internal sealed record VerdictSentQuestion
{
    public VerdictSentQuestion(string key, DateTime sent, IReadOnlyList<string> known)
    {
        Key = key;
        Sent = sent;
        Known = known;
    }

    /// <summary>The question's full marker token (<c>ab12-1234</c>).</summary>
    public string Key { get; }

    /// <summary>When it was sent (UTC).</summary>
    public DateTime Sent { get; }

    /// <summary>The ids of the question's requests that Verdict had a status for before this send.</summary>
    public IReadOnlyList<string> Known { get; }
}

/// <summary>
/// <c>&lt;root&gt;/verdict-sent.json</c> (job 1136): <c>{"questions":[{"key","sent","known":["&lt;request&gt;", …]}, …]}</c>,
/// the last send of each question, oldest first, at most <see cref="MaxQuestions"/>. It tells an old request's status
/// from the one of the last send. A broken file is not read as empty: <see cref="Read"/> throws, and nothing is sent.
/// </summary>
internal sealed class VerdictSent
{
    /// <summary>The file's name in the root.</summary>
    public const string FileName = "verdict-sent.json";

    /// <summary>The most questions the file keeps; a save drops the oldest beyond it.</summary>
    public const int MaxQuestions = 500;

    /// <summary>The largest file that is read (256 KiB); a save drops the oldest questions until the file fits.</summary>
    public const long MaxBytes = 256 * 1024;

    private const string QuestionsKey = "questions";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly string root;

    public VerdictSent(string root)
    {
        this.root = root;
    }

    /// <summary>The file's full path.</summary>
    public string FilePath => Path.Combine(root, FileName);

    /// <summary>
    /// The recorded sends, oldest first; a missing file is empty. Throws <see cref="VerdictSentException"/> when the
    /// file can't be read, is no regular file, is over <see cref="MaxBytes"/> or isn't exactly of its shape.
    /// </summary>
    public IReadOnlyList<VerdictSentQuestion> Read()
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
            throw new VerdictSentException("Can't read verdict-sent.json.", ex);
        }

        return Parse(bytes);
    }

    /// <summary>
    /// Writes <paramref name="questions"/> (oldest first) through a private temp file and a move, keeping only the last
    /// <see cref="MaxQuestions"/>, and dropping more of the oldest while the file would be over <see cref="MaxBytes"/>.
    /// Creates the root folder when missing. Throws <see cref="IOException"/> or
    /// <see cref="UnauthorizedAccessException"/> when it can't be written.
    /// </summary>
    public void Save(IReadOnlyList<VerdictSentQuestion> questions)
    {
        // Newest first until the file is full; the newest always fits, since a question knows at most
        // VerdictStatus.MaxFiles request ids of at most 64 characters.
        List<JsonObject> kept = [];
        long size = Utf8NoBom.GetByteCount($"{{\"{QuestionsKey}\":[]}}\n");
        foreach (VerdictSentQuestion question in questions.Reverse().Take(MaxQuestions))
        {
            JsonObject one = ToJson(question);
            size += Utf8NoBom.GetByteCount(one.ToJsonString()) + 1;
            if (size > MaxBytes)
            {
                break;
            }

            kept.Add(one);
        }

        kept.Reverse();
        JsonObject document = new() { [QuestionsKey] = new JsonArray([.. kept]) };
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

    private static JsonObject ToJson(VerdictSentQuestion question) => new()
    {
        ["key"] = question.Key,
        ["sent"] = question.Sent.ToString("O", CultureInfo.InvariantCulture),
        ["known"] = new JsonArray([.. question.Known.Select(id => JsonValue.Create(id))]),
    };

    private static List<VerdictSentQuestion> Parse(byte[] bytes)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
            JsonElement list = document.RootElement.GetProperty(QuestionsKey);
            if (list.GetArrayLength() > MaxQuestions)
            {
                throw new VerdictSentException("Too many questions in verdict-sent.json.");
            }

            List<VerdictSentQuestion> questions = [];
            HashSet<string> keys = new(StringComparer.Ordinal);
            foreach (JsonElement item in list.EnumerateArray())
            {
                string? key = item.GetProperty("key").GetString();
                List<string?> known = item.GetProperty("known").EnumerateArray().Select(i => i.GetString()).ToList();
                if (key is null || !VerdictIntake.IsKey(key) || !keys.Add(key)
                    || !item.GetProperty("sent").TryGetDateTimeOffset(out DateTimeOffset sent)
                    || known.Any(id => id is null || !VerdictStatus.IsRequest(id)))
                {
                    throw new VerdictSentException("Bad question in verdict-sent.json.");
                }

                questions.Add(new VerdictSentQuestion(key, sent.UtcDateTime, known.Select(id => id!).ToList()));
            }

            return questions;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException)
        {
            throw new VerdictSentException("Not a valid verdict-sent.json.", ex);
        }
    }
}
