using System.Text.Encodings.Web;
using System.Text.Json;

namespace Context;

/// <summary>Whether a question fits what Verdict takes (<see cref="VerdictIntake.Build"/>).</summary>
internal enum VerdictFit
{
    /// <summary>It fits; the file's bytes are given.</summary>
    Fits,

    /// <summary>Context itself read only a part of the options (<see cref="DecisionOptions.More"/>).</summary>
    Cut,

    /// <summary>The question has no text.</summary>
    BlankQuestion,

    /// <summary>An option, a pro or a con has no text.</summary>
    BlankOption,

    /// <summary>More than <see cref="VerdictIntake.MaxOptions"/> options.</summary>
    TooManyOptions,

    /// <summary>An option with more than <see cref="VerdictIntake.MaxPoints"/> pros or cons.</summary>
    TooManyPoints,

    /// <summary>A pro or con over <see cref="VerdictIntake.MaxPointLength"/> characters.</summary>
    PointTooLong,

    /// <summary>The note's shown title is blank or over <see cref="VerdictIntake.MaxNoteLength"/> characters.</summary>
    BadNote,

    /// <summary>The key can't name a file that Verdict takes.</summary>
    BadKey,

    /// <summary>The file would be over <see cref="VerdictIntake.MaxBytes"/>.</summary>
    TooLarge,
}

/// <summary>What <see cref="VerdictIntake.SendToVerdict"/> did.</summary>
internal enum VerdictSendKind
{
    /// <summary>The file is in Verdict's intake folder.</summary>
    Sent,

    /// <summary>Verdict's folder or its <c>intake</c> is missing: Verdict was never opened.</summary>
    NotSetUp,

    /// <summary>One of the two folders is a link, no folder, or open to group or others.</summary>
    UnsafeFolder,

    /// <summary>Verdict already has the question (waiting, draft, open or decided).</summary>
    AlreadyThere,

    /// <summary><c>verdict-sent.json</c> can't be read; it is left as it is.</summary>
    RecordUnreadable,

    /// <summary>The record or the file can't be written.</summary>
    WriteFailed,
}

/// <summary>
/// The file that hands an open question to the app Verdict (job 1136, docs/verdict.md):
/// <c>&lt;Verdict&gt;/intake/context-&lt;key&gt;.json</c>. Verdict takes and deletes it, and silently deletes one it can't
/// use, so <see cref="Build"/> checks Verdict's limits first. Apart from this file (and its <c>.tmp</c> while it is
/// written) nothing in Verdict's folders is ever written, renamed, deleted or given another mode.
/// </summary>
internal static class VerdictIntake
{
    /// <summary>The folder in Verdict's data folder that takes the files.</summary>
    public const string FolderName = "intake";

    /// <summary>The largest file Verdict takes.</summary>
    public const int MaxBytes = 65536;

    /// <summary>The most options Verdict takes.</summary>
    public const int MaxOptions = 10;

    /// <summary>The most pros, and the most cons, Verdict takes per option.</summary>
    public const int MaxPoints = 20;

    /// <summary>The most characters of a pro or con.</summary>
    public const int MaxPointLength = 500;

    /// <summary>The most characters of the note's title.</summary>
    public const int MaxNoteLength = 255;

    // Verdict takes file name stems of at most 64 characters: "context-" and the key.
    private const string Prefix = "context-";
    private const int MaxKeyLength = 64 - 8;

    // One send at a time in this app: each reads the record, writes it and then writes its file.
    private static readonly Lock Sending = new();

    /// <summary>
    /// One text as it is sent: <paramref name="links"/> replaces the links that must not leave Context, then one trimmed
    /// line. Job 1138 cleans a question the same way before it compares it with the one that came back.
    /// </summary>
    public static string Line(string text, Func<string, string> links) => TodoPicker.OneLine(links(text)).Trim();

    /// <summary>True for a question's full marker token (<c>ab12-1234</c>) that can be part of a file name.</summary>
    public static bool IsKey(string key) =>
        key.Length is > 0 and <= MaxKeyLength && key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    /// <summary>
    /// The file's bytes: exactly <c>version</c>, <c>question</c>, <c>note</c>, <c>questionKey</c> and <c>options</c> with
    /// <c>title</c>, <c>pros</c> and <c>cons</c>. Each text first goes through <paramref name="links"/> (which hides links
    /// to private notes), then is cleaned to one line. When anything doesn't fit there are no bytes: never a part.
    /// </summary>
    public static (VerdictFit Fit, byte[]? Bytes) Build(
        string question, string note, string key, DecisionOptions options, Func<string, string> links)
    {
        if (options.More)
        {
            return (VerdictFit.Cut, null);
        }

        if (!IsKey(key))
        {
            return (VerdictFit.BadKey, null);
        }

        if (options.Options.Count > MaxOptions)
        {
            return (VerdictFit.TooManyOptions, null);
        }

        string asked = Line(question);
        if (asked.Length == 0)
        {
            return (VerdictFit.BlankQuestion, null);
        }

        string title = Line(note);
        if (title.Length is 0 or > MaxNoteLength)
        {
            return (VerdictFit.BadNote, null);
        }

        List<DecisionOption> cleaned = [];
        foreach (DecisionOption option in options.Options)
        {
            DecisionOption one = new(Line(option.Text), option.Pros.Select(Line).ToList(), option.Cons.Select(Line).ToList());
            if (one.Pros.Count > MaxPoints || one.Cons.Count > MaxPoints)
            {
                return (VerdictFit.TooManyPoints, null);
            }

            if (one.Text.Length == 0 || one.Pros.Concat(one.Cons).Any(p => p.Length == 0))
            {
                return (VerdictFit.BlankOption, null);
            }

            if (one.Pros.Concat(one.Cons).Any(p => p.Length > MaxPointLength))
            {
                return (VerdictFit.PointTooLong, null);
            }

            cleaned.Add(one);
        }

        byte[] bytes = Serialize(asked, title, key, cleaned);
        return bytes.Length > MaxBytes ? (VerdictFit.TooLarge, null) : (VerdictFit.Fits, bytes);

        string Line(string text) => VerdictIntake.Line(text, links);
    }

    /// <summary>True while the file of <paramref name="key"/> waits in the intake folder. Never throws.</summary>
    public static bool IsPending(string verdict, string key) => IsKey(key) && Path.Exists(FileFor(verdict, key));

    /// <summary>
    /// Sends the question <paramref name="key"/>: checks the two folders and that Verdict doesn't have it, records the
    /// send in <paramref name="sent"/>, then writes <c>context-&lt;key&gt;.tmp</c> (owner only) and moves it without
    /// overwriting. Never throws for a file that can't be read or written, and creates no folder. When the write fails
    /// the record is put back, so the question doesn't count as sent.
    /// </summary>
    public static VerdictSendKind SendToVerdict(string verdict, VerdictSent sent, string key, byte[] bytes, DateTime utcNow)
    {
        if (!IsKey(key))
        {
            throw new ArgumentException("Not a question's key.", nameof(key));
        }

        lock (Sending)
        {
            return CheckFolders(verdict) ?? SendNow(verdict, sent, key, bytes, utcNow);
        }
    }

    private static VerdictSendKind SendNow(string verdict, VerdictSent sent, string key, byte[] bytes, DateTime utcNow)
    {
        IReadOnlyList<VerdictSentQuestion> earlier;
        try
        {
            earlier = sent.Read();
        }
        catch (VerdictSentException)
        {
            return VerdictSendKind.RecordUnreadable;
        }

        // Verdict writes the status before it deletes the file it took, so the file is looked for first.
        bool pending = IsPending(verdict, key);
        List<VerdictStatus> statuses = VerdictStatus.ReadAll(verdict).Where(s => s.Key == key).ToList();
        if (!VerdictStanding.Of(pending, statuses, earlier.FirstOrDefault(q => q.Key == key), utcNow).CanSend)
        {
            return VerdictSendKind.AlreadyThere;
        }

        try
        {
            VerdictSentQuestion now = new(key, utcNow, statuses.Select(s => s.Request).ToList());
            sent.Save([.. earlier.Where(q => q.Key != key), now]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return VerdictSendKind.WriteFailed;
        }

        VerdictSendKind result = Write(verdict, key, bytes);
        if (result == VerdictSendKind.WriteFailed)
        {
            try
            {
                sent.Save(earlier);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The question then counts as sent for ten minutes, after which it can be sent again.
            }
        }

        return result;
    }

    private static string FileFor(string verdict, string key) => Path.Combine(verdict, FolderName, Prefix + key + ".json");

    // Why nothing may be written into Verdict's folder, or null. Only looks: no mode is changed.
    private static VerdictSendKind? CheckFolders(string verdict)
    {
        foreach (string path in new[] { verdict, Path.Combine(verdict, FolderName) })
        {
            try
            {
                DirectoryInfo folder = new(path);
                if (folder.LinkTarget is not null || File.Exists(path))
                {
                    return VerdictSendKind.UnsafeFolder;
                }

                if (!folder.Exists)
                {
                    return VerdictSendKind.NotSetUp;
                }

                if (folder.Attributes.HasFlag(FileAttributes.ReparsePoint)
                    || (!OperatingSystem.IsWindows() && (folder.UnixFileMode & PrivateFile.GroupOrOther) != 0))
                {
                    return VerdictSendKind.UnsafeFolder;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return VerdictSendKind.UnsafeFolder;
            }
        }

        return null;
    }

    // The .tmp stays open, and so locked, until it has its final name: a send of a second Context at the same time then
    // finds it in use and never takes a half-written one for a leftover.
    private static VerdictSendKind Write(string verdict, string key, byte[] bytes)
    {
        string path = FileFor(verdict, key);
        string temp = Path.ChangeExtension(path, ".tmp");
        bool mine = false;
        try
        {
            if (File.Exists(temp) && !RemoveLeftover(temp))
            {
                return VerdictSendKind.AlreadyThere;
            }

            using FileStream stream = PrivateFile.OpenNew(temp, FileShare.Delete);
            mine = true;
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
            File.Move(temp, path, overwrite: false);
            mine = false;
            return VerdictSendKind.Sent;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Another send won: its file is there, or is just being written.
            bool lost = Path.Exists(path)
                || (!mine && e is IOException and not NotRegularFileException && File.Exists(temp));
            return lost ? VerdictSendKind.AlreadyThere : VerdictSendKind.WriteFailed;
        }
        finally
        {
            if (mine)
            {
                Remove(temp);
            }
        }
    }

    // Removes a .tmp that an earlier send left behind when the app ended; false while a send still writes it.
    private static bool RemoveLeftover(string temp)
    {
        try
        {
            using FileStream held = RegularFile.Open(temp, FileMode.Open, FileAccess.Read, FileShare.None, null);
        }
        catch (FileNotFoundException)
        {
            return true;
        }
        catch (IOException e) when (RegularFile.IsInUse(e))
        {
            return false;
        }

        File.Delete(temp);
        return true;
    }

    private static void Remove(string temp)
    {
        try
        {
            File.Delete(temp);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Verdict never reads a .tmp, and the next send of this question removes it.
        }
    }

    private static byte[] Serialize(string question, string note, string key, List<DecisionOption> options)
    {
        using MemoryStream stream = new();
        // Letters outside ASCII stay as they are, so a long question in another language isn't refused for its escapes.
        JsonWriterOptions written = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        using (Utf8JsonWriter writer = new(stream, written))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteString("question", question);
            writer.WriteString("note", note);
            writer.WriteString("questionKey", key);
            writer.WriteStartArray("options");
            foreach (DecisionOption option in options)
            {
                writer.WriteStartObject();
                writer.WriteString("title", option.Text);
                WriteAll(writer, "pros", option.Pros);
                WriteAll(writer, "cons", option.Cons);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    private static void WriteAll(Utf8JsonWriter writer, string name, IReadOnlyList<string> texts)
    {
        writer.WriteStartArray(name);
        foreach (string text in texts)
        {
            writer.WriteStringValue(text);
        }

        writer.WriteEndArray();
    }
}
