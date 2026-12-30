using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Context;

/// <summary>Why decision numbering was refused: the named file can't be read or written (job 1110).</summary>
internal sealed class DecisionFileException : Exception
{
    public DecisionFileException(string fileName)
        : base($"Can't use {fileName}.")
    {
        FileName = fileName;
    }

    /// <summary><see cref="DecisionFolder.FileName"/> or <see cref="DecisionNumberFile.FileName"/>.</summary>
    public string FileName { get; }
}

/// <summary>
/// The decision numbers given in this data folder (job 1110), kept in <c>&lt;root&gt;/decision-numbers.json</c> so they
/// outlive <c>context.db</c>: the prefix the counter belongs to, the highest number given, the other numbers above it that
/// are never given (typed by hand, or named by an older link) and, by prefix, the numbers saved as decided. No note text.
/// It stays out of backups (<see cref="GraphBackup"/>).
/// </summary>
internal sealed record DecisionNumberFile
{
    /// <summary>The file name inside the root.</summary>
    public const string FileName = "decision-numbers.json";

    /// <summary>The largest file that is read or written; a bigger one is invalid and never overwritten.</summary>
    public const int MaxFileBytes = 8 * 1024 * 1024;

    /// <summary>The red line while the file can't be read: nothing is numbered.</summary>
    public const string UnreadableText = "Can't read decision-numbers.json. Decisions are not numbered.";

    private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);

    public DecisionNumberFile(
        string prefix, int high, IReadOnlyCollection<int> used, IReadOnlyDictionary<string, IReadOnlyCollection<int>> decided)
    {
        Prefix = prefix;
        High = high;
        Used = used;
        Decided = decided;
    }

    /// <summary>Returns only the type name.</summary>
    public override string ToString() => nameof(DecisionNumberFile);

    /// <summary>The prefix the counter belongs to: the folder's current one when the file was written.</summary>
    public string Prefix { get; }

    /// <summary>The highest number given; 0 before the first.</summary>
    public int High { get; }

    /// <summary>The numbers above <see cref="High"/> that are never given.</summary>
    public IReadOnlyCollection<int> Used { get; }

    /// <summary>The numbers saved as decided, by prefix (the current one and earlier ones).</summary>
    public IReadOnlyDictionary<string, IReadOnlyCollection<int>> Decided { get; }

    /// <summary>The full path of the file in <paramref name="root"/>.</summary>
    public static string PathIn(string root) => Path.Combine(Path.GetFullPath(root), FileName);

    /// <summary>
    /// The numbers in <paramref name="root"/>'s file, or <c>null</c> when there is none. Throws
    /// <see cref="DecisionFileException"/> when it can't be read, is over <see cref="MaxFileBytes"/> or is invalid.
    /// Never creates or changes anything.
    /// </summary>
    public static DecisionNumberFile? Read(string root)
    {
        string path = PathIn(root);
        try
        {
            return Parse(BoundedFile.Read(path, MaxFileBytes)) ?? throw new DecisionFileException(FileName);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // A folder of that name is no missing file.
            return Directory.Exists(path) ? throw new DecisionFileException(FileName) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DecisionFileException(FileName);
        }
    }

    /// <summary>
    /// The numbers in <paramref name="bytes"/>, or <c>null</c> when they are no strict UTF-8 JSON object with exactly the
    /// properties <c>prefix</c>, <c>high</c>, <c>used</c> (an array of numbers) and <c>decided</c> (an object: prefix to
    /// array of numbers), each once, with every prefix and number valid.
    /// </summary>
    public static DecisionNumberFile? Parse(byte[] bytes)
    {
        if (bytes.Length == 0 || bytes.Length > MaxFileBytes)
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(
                StrictUtf8.GetString(bytes), new JsonDocumentOptions { AllowDuplicateProperties = false });
            if (document.RootElement.ValueKind != JsonValueKind.Object || document.RootElement.EnumerateObject().Count() != 4)
            {
                return null;
            }

            string? prefix = document.RootElement.GetProperty("prefix").GetString();
            int high = document.RootElement.GetProperty("high").GetInt32();
            if (!IsStoredPrefix(prefix) || high < 0 || high > DecisionParser.MaxNumber)
            {
                return null;
            }

            Dictionary<string, IReadOnlyCollection<int>> decided = new(StringComparer.Ordinal);
            foreach (JsonProperty property in document.RootElement.GetProperty("decided").EnumerateObject())
            {
                if (!IsStoredPrefix(property.Name) || Numbers(property.Value) is not { } numbers)
                {
                    return null;
                }

                decided.Add(property.Name, numbers);
            }

            return Numbers(document.RootElement.GetProperty("used")) is { } used
                ? new DecisionNumberFile(prefix!, high, used, decided)
                : null;
        }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException or ArgumentException
            or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// Writes the numbers into <paramref name="root"/> through a temp file moved over the old one, unless the file already
    /// holds exactly them. Throws <see cref="DecisionFileException"/> when it can't be written or would be over
    /// <see cref="MaxFileBytes"/>; the old file is then still there.
    /// </summary>
    public void Write(string root)
    {
        byte[] bytes = Bytes();
        if (bytes.Length > MaxFileBytes)
        {
            throw new DecisionFileException(FileName);
        }

        string path = PathIn(root);
        try
        {
            if (File.Exists(path) && BoundedFile.Read(path, MaxFileBytes).AsSpan().SequenceEqual(bytes))
            {
                return;
            }

            DecisionFolder.Replace(path, bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DecisionFileException(FileName);
        }
    }

    private static bool IsStoredPrefix(string? prefix) =>
        DecisionFolder.IsPrefix(prefix) && string.Equals(prefix, prefix!.ToLowerInvariant(), StringComparison.Ordinal);

    private static List<int>? Numbers(JsonElement array)
    {
        List<int> numbers = [];
        foreach (JsonElement element in array.EnumerateArray())
        {
            int number = element.GetInt32();
            if (number is < 1 or > DecisionParser.MaxNumber)
            {
                return null;
            }

            numbers.Add(number);
        }

        return numbers;
    }

    // Prefixes and numbers sorted, so the same numbers always give the same bytes.
    private byte[] Bytes()
    {
        StringBuilder json = new();
        json.Append("{\"prefix\":\"").Append(Prefix).Append("\",\"high\":")
            .Append(High.ToString(CultureInfo.InvariantCulture)).Append(",\"used\":");
        AppendNumbers(json, Used);
        json.Append(",\"decided\":{");
        string separator = string.Empty;
        foreach ((string prefix, IReadOnlyCollection<int> numbers) in Decided.OrderBy(d => d.Key, StringComparer.Ordinal))
        {
            if (numbers.Count > 0)
            {
                json.Append(separator).Append('"').Append(prefix).Append("\":");
                AppendNumbers(json, numbers);
                separator = ",";
            }
        }

        return Encoding.UTF8.GetBytes(json.Append("}}").ToString());
    }

    private static void AppendNumbers(StringBuilder json, IReadOnlyCollection<int> numbers) =>
        json.Append('[')
            .AppendJoin(',', numbers.Distinct().Order().Select(n => n.ToString(CultureInfo.InvariantCulture)))
            .Append(']');
}
