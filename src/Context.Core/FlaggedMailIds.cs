using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Context;

/// <summary><c>flagged-mail.json</c> can't be read, is too large or isn't of its shape; it is never overwritten then.</summary>
internal sealed class FlaggedMailIdsException : IOException
{
    public FlaggedMailIdsException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>
/// <c>&lt;root&gt;/flagged-mail.json</c> (job 1004): <c>{"ids":["&lt;EntryID&gt;", …]}</c>, the EntryIDs of the flagged
/// mails already added to the inbox, oldest first, at most <see cref="MaxIds"/>, so each flagged mail is added once, also
/// across restarts. Unlike the app's lists of names, a broken file is not read as empty: starting over would add every
/// flagged mail again, so <see cref="Read"/> throws and the caller adds nothing.
/// </summary>
internal sealed class FlaggedMailIds
{
    /// <summary>The file's name in the root.</summary>
    public const string FileName = "flagged-mail.json";

    /// <summary>The most ids the file keeps; a save drops the oldest beyond it.</summary>
    public const int MaxIds = 2000;

    /// <summary>The largest file that is read (256 KiB); a save drops the oldest ids until the file fits.</summary>
    public const long MaxBytes = 256 * 1024;

    private const string IdsKey = "ids";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly string root;

    public FlaggedMailIds(string root)
    {
        this.root = root;
    }

    /// <summary>The file's full path.</summary>
    public string FilePath => Path.Combine(root, FileName);

    /// <summary>
    /// The stored ids, oldest first; a missing file is empty. Throws <see cref="FlaggedMailIdsException"/> when the
    /// file can't be read, is a folder, is over <see cref="MaxBytes"/>, isn't valid JSON, isn't an object whose
    /// <c>ids</c> is an array of at most <see cref="MaxIds"/> strings, or holds an id that fails
    /// <see cref="FlaggedMailLine.IsEntryId"/>.
    /// </summary>
    public IReadOnlyList<string> Read()
    {
        byte[] bytes;
        try
        {
            if (Directory.Exists(FilePath))
            {
                throw new FlaggedMailIdsException("Not a file.");
            }

            bytes = BoundedFile.Read(FilePath, MaxBytes);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return [];
        }
        catch (Exception ex) when (ex is not FlaggedMailIdsException
            && ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new FlaggedMailIdsException("Can't read flagged-mail.json.", ex);
        }

        return Parse(bytes);
    }

    /// <summary>
    /// Writes <paramref name="ids"/> (oldest first; each must pass <see cref="FlaggedMailLine.IsEntryId"/>, else
    /// <see cref="ArgumentException"/>) through a private temp file and a move, keeping only the last
    /// <see cref="MaxIds"/>, and dropping more of the oldest while the file would be over <see cref="MaxBytes"/>. Creates
    /// the root folder when missing. Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when
    /// it can't be written.
    /// </summary>
    public void Save(IReadOnlyList<string> ids)
    {
        foreach (string id in ids)
        {
            if (!FlaggedMailLine.IsEntryId(id))
            {
                throw new ArgumentException("Not an EntryID.", nameof(ids));
            }
        }

        int skip = Math.Max(0, ids.Count - MaxIds);
        byte[] bytes = Serialize(ids, skip);
        while (bytes.Length > MaxBytes)
        {
            // Each id is at most FlaggedMailLine.MaxIdLength + 4 bytes in the file, so this ends well before the list
            // is empty.
            skip += Math.Max(1, (int)((bytes.Length - MaxBytes) / (FlaggedMailLine.MaxIdLength + 4)) + 1);
            bytes = Serialize(ids, Math.Min(skip, ids.Count));
        }

        PrivateFile.CreateFolder(root);
        string temp = Path.Combine(root, $".{FileName}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (FileStream stream = PrivateFile.OpenNew(temp))
            {
                stream.Write(bytes);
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

    private static byte[] Serialize(IReadOnlyList<string> ids, int skip)
    {
        JsonArray array = [];
        for (int i = skip; i < ids.Count; i++)
        {
            array.Add(ids[i]);
        }

        JsonObject document = new JsonObject { [IdsKey] = array };
        return Utf8NoBom.GetBytes(document.ToJsonString() + "\n");
    }

    private static List<string> Parse(byte[] bytes)
    {
        try
        {
            ReadOnlySpan<byte> json = bytes;
            if (json.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
            {
                json = json[3..];
            }

            JsonNode? node = JsonNode.Parse(
                json, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false });
            if (node is not JsonObject document
                || !document.TryGetPropertyValue(IdsKey, out JsonNode? value)
                || value is not JsonArray array
                || array.Count > MaxIds)
            {
                throw new FlaggedMailIdsException("Bad flagged-mail.json.");
            }

            List<string> ids = new List<string>(array.Count);
            foreach (JsonNode? item in array)
            {
                if (item is not JsonValue text || !text.TryGetValue(out string? id) || !FlaggedMailLine.IsEntryId(id))
                {
                    throw new FlaggedMailIdsException("Bad id in flagged-mail.json.");
                }

                ids.Add(id);
            }

            return ids;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new FlaggedMailIdsException("Not valid JSON.", ex);
        }
    }
}
