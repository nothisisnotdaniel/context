using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Context;

/// <summary>
/// The names of the people in Verdict's decisions (job 1138), read from its <c>peers.json</c> (the peers' cards) and
/// <c>settings.json</c> (the user's own name). Both are untrusted and only read; one that is missing, no regular file,
/// too large or damaged gives no names, and <see cref="Of"/> then falls back to a short id.
/// </summary>
internal sealed class VerdictNames
{
    /// <summary>The file with the peers' cards in Verdict's data folder.</summary>
    public const string PeersName = "peers.json";

    /// <summary>The file with the user's own name in Verdict's data folder.</summary>
    public const string SettingsName = "settings.json";

    /// <summary>The largest <c>peers.json</c> that is read (1 MiB).</summary>
    public const int MaxPeersBytes = 1024 * 1024;

    /// <summary>The largest <c>settings.json</c> that is read (64 KiB).</summary>
    public const int MaxSettingsBytes = 64 * 1024;

    /// <summary>The longest id that is shown whole.</summary>
    public const int MaxWholeId = 9;

    private const string CardPrefix = "verdict-peer-v1";
    private const int MaxCardLength = 512;
    private const int KeyBytes = 32;
    private const int MaxNameBytes = 100;
    private const int CheckBytes = 4;
    private const int IdEnd = 4;

    private readonly Dictionary<string, string> peers;
    private readonly string? own;

    private VerdictNames(Dictionary<string, string> peers, string? own)
    {
        this.peers = peers;
        this.own = own;
    }

    /// <summary>The names in <paramref name="verdict"/>, Verdict's data folder. Never throws and never writes.</summary>
    public static VerdictNames Read(string verdict)
    {
        Dictionary<string, string> peers = new(StringComparer.Ordinal);
        foreach (string card in Read(verdict, PeersName, MaxPeersBytes, Cards) ?? [])
        {
            if (Card(card) is (string id, string name))
            {
                peers.TryAdd(id, name);
            }
        }

        return new VerdictNames(peers, Read(verdict, SettingsName, MaxSettingsBytes, OwnName));
    }

    /// <summary>
    /// The name to write for <paramref name="id"/>, inert: a peer's name, the user's own when the id is no peer's and the
    /// asker of a decision that <paramref name="fromContext"/> says was asked here, else the id, shortened to its first
    /// and last four characters when it has more than <see cref="MaxWholeId"/>.
    /// </summary>
    public string Of(string id, string asker, bool fromContext)
    {
        // The peer first: a file that names a peer as its asker doesn't make that person the user.
        string? name = peers.TryGetValue(id, out string? peer) ? peer
            : fromContext && string.Equals(id, asker, StringComparison.Ordinal) ? own : null;
        string shown = VerdictDecisionText.Inert(name ?? string.Empty);
        return HasLetter(shown) ? shown : Short(id);
    }

    // A name without any letter or digit, such as only placeholders of removed characters, names nobody.
    private static bool HasLetter(string text) => text.Any(c => char.IsLetterOrDigit(c) || char.IsSurrogate(c));

    // The way Verdict itself writes the id of a person it has no name for. Not cut inside a surrogate pair.
    private static string Short(string id)
    {
        string whole = VerdictDecisionText.Inert(id);
        if (whole.Length <= MaxWholeId)
        {
            return whole.Length == 0 ? SafeText.Placeholder.ToString() : whole;
        }

        int from = whole.Length - IdEnd;
        from += char.IsLowSurrogate(whole[from]) ? 1 : 0;
        return VerdictDecisionText.Inert(VerdictDecisionText.Head(whole, IdEnd).Trim() + ".." + whole[from..].Trim());
    }

    // What parse reads from the file, or null when it can't be used.
    private static T? Read<T>(string verdict, string file, int max, Func<JsonElement, T> parse)
        where T : class
    {
        try
        {
            using FileStream stream = RegularFile.Open(
                Path.Combine(verdict, file), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, null);
            using JsonDocument document = JsonDocument.Parse(
                BoundedFile.Read(stream, max), new JsonDocumentOptions { AllowDuplicateProperties = false });
            return parse(document.RootElement);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException
            or JsonException or InvalidOperationException or FormatException or KeyNotFoundException)
        {
            return null;
        }
    }

    // Version 1 has the cards alone, version 2 one object per card.
    private static List<string> Cards(JsonElement root)
    {
        int version = root.GetProperty("version").GetInt32();
        IEnumerable<JsonElement> peers = root.GetProperty("peers").EnumerateArray();
        return (version switch
        {
            1 => peers,
            2 => peers.Select(p => p.GetProperty("card")),
            _ => throw new FormatException(),
        }).Select(c => c.GetString() ?? throw new FormatException()).ToList();
    }

    private static string OwnName(JsonElement root) =>
        root.GetProperty("version").GetInt32() is >= 1 and <= 4
            ? root.GetProperty("name").GetString() ?? throw new FormatException()
            : throw new FormatException();

    // The id (the signing key) and name on a peer card, "verdict-peer-v1.<name>.<signing key>.<sealing key>.<check>" with
    // each part in base64url, or null when Verdict wouldn't take the card.
    private static (string Id, string Name)? Card(string text)
    {
        string card = text.Trim();
        string[] parts = card.Length <= MaxCardLength ? card.Split('.') : [];
        if (parts.Length != 5 || !string.Equals(parts[0], CardPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            byte[][] bytes = parts.Skip(1).Select(Decode).ToArray();
            byte[] check = SHA256.HashData(Encoding.ASCII.GetBytes(card[..card.LastIndexOf('.')]))[..CheckBytes];
            if (bytes[0].Length > MaxNameBytes || bytes[1].Length != KeyBytes || bytes[2].Length != KeyBytes
                || !bytes[3].AsSpan().SequenceEqual(check))
            {
                return null;
            }

            string name = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes[0]);
            return string.IsNullOrWhiteSpace(name) ? null : (parts[2], name);
        }
        catch (Exception e) when (e is FormatException or ArgumentException)
        {
            return null;
        }
    }

    // Only the one way to write the bytes counts, so an id has one form.
    private static byte[] Decode(string part)
    {
        byte[] bytes = Base64Url.DecodeFromChars(part);
        return string.Equals(Base64Url.EncodeToString(bytes), part, StringComparison.Ordinal) ? bytes : throw new FormatException();
    }
}
