using Microsoft.Data.Sqlite;

namespace Context;

/// <summary>
/// The folder's decision numbers inside one write transaction of the index (job 1110, <see cref="TagIndex.InLedger"/>):
/// what <c>context.db</c> and <c>decision-numbers.json</c> hold, joined, so losing either of them never gives a number
/// twice. Everything that gives numbers, takes a new prefix or changes <c>decision-folder.json</c> goes through here:
/// the transaction lets one process at a time do it, and the files are read again inside it. A file that can't be read or
/// written throws <see cref="DecisionFileException"/>; the transaction is then rolled back and nothing is numbered.
/// </summary>
internal sealed class DecisionLedger
{
    private readonly SqliteConnection connection;
    private readonly SqliteTransaction transaction;
    private readonly string root;
    private readonly HashSet<int> used = [];
    private readonly Dictionary<string, HashSet<int>> decided = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (IReadOnlyDictionary<int, string> Owners, IReadOnlyDictionary<int, string> Texts)> held =
        new(StringComparer.Ordinal);
    private long high;

    private readonly string? filePrefix;

    // The prefix whose counter is known (from either place), or null.
    private string? counterPrefix;

    /// <param name="fallback">The folder id to use while there is no <c>decision-folder.json</c>.</param>
    public DecisionLedger(SqliteConnection connection, SqliteTransaction transaction, string root, DecisionFolder? fallback)
    {
        this.connection = connection;
        this.transaction = transaction;
        this.root = root;
        bool onDisk = File.Exists(DecisionFolder.PathIn(root)) || Directory.Exists(DecisionFolder.PathIn(root));
        Folder = (onDisk ? DecisionFolder.Read(root) : fallback) ?? throw new DecisionFileException(DecisionFolder.FileName);
        DecisionNumberFile? file = DecisionNumberFile.Read(root);
        (long High, string? Prefix)? counter = TagIndex.DecisionCounter(connection, transaction);
        high = Math.Max(Math.Max(counter?.High ?? 0, file?.High ?? 0), 0);
        filePrefix = file?.Prefix;
        counterPrefix = file?.Prefix == Folder.Prefix || counter?.Prefix == Folder.Prefix || !onDisk ? Folder.Prefix : null;
        used.UnionWith(file?.Used ?? []);
        foreach ((string prefix, IReadOnlyCollection<int> numbers) in file?.Decided ?? new Dictionary<string, IReadOnlyCollection<int>>())
        {
            DecidedOf(prefix).UnionWith(numbers);
        }

        foreach ((string prefix, int number, bool isDecided) in TagIndex.SeenDecisionNumbers(connection, transaction))
        {
            if (prefix == Folder.Prefix)
            {
                used.Add(number);
            }

            if (isDecided && Folder.Owns(prefix))
            {
                DecidedOf(prefix).Add(number);
            }
        }

        used.UnionWith(Held(Folder.Prefix).Owners.Keys);
    }

    /// <summary>The folder's id as it is now: changed by <see cref="TakeNewPrefix"/> and <see cref="Join"/>.</summary>
    public DecisionFolder Folder { get; private set; }

    /// <summary>
    /// Whether the counter of the current prefix is known. When not (the folder was restored, or both files are gone),
    /// numbers given earlier can't be told, so a new prefix is taken before anything is numbered.
    /// </summary>
    public bool Known => counterPrefix == Folder.Prefix;

    /// <summary>Takes the counter as this folder's, for a caller that knows it is.</summary>
    public void AssumeKnown() => counterPrefix = Folder.Prefix;

    /// <summary>The synced text of the plain note <paramref name="note"/>, or <c>null</c> when it has none.</summary>
    public string? Stored(string note) => TagIndex.NoteBody(connection, transaction, note);

    /// <summary>Whether <paramref name="prefix"/>-<paramref name="number"/> was saved as decided.</summary>
    public bool Decided(string prefix, int number) => decided.TryGetValue(prefix, out HashSet<int>? numbers) && numbers.Contains(number);

    /// <summary>The owners of <paramref name="prefix"/>'s numbers and their owners' texts, as last synced.</summary>
    public (IReadOnlyDictionary<int, string> Owners, IReadOnlyDictionary<int, string> Texts) Held(string prefix)
    {
        if (!held.TryGetValue(prefix, out (IReadOnlyDictionary<int, string> Owners, IReadOnlyDictionary<int, string> Texts) found))
        {
            found = (
                TagIndex.DecisionOwners(connection, transaction, prefix),
                TagIndex.OwnedDecisionTexts(connection, transaction, prefix));
            held[prefix] = found;
        }

        return found;
    }

    /// <summary>Whether an indexed note of folder <paramref name="guid"/> holds <paramref name="prefix"/> as its own (an alias).</summary>
    public bool ClashesInANote(Guid guid, string prefix) => TagIndex.HasClash(connection, transaction, guid, prefix);

    /// <summary>
    /// Gives the folder a new prefix: unlike its former ones, every alias, and every prefix that a marker or reference in a
    /// plain note or in <paramref name="text"/> (the note being saved) has. The old one joins
    /// <see cref="DecisionFolder.Earlier"/>. Every number held by one of this folder's markers there, or by a plain
    /// reference, is never given, so an old link gets no new target. <c>decision-numbers.json</c> is written before
    /// <c>decision-folder.json</c>: after a stop between the two, the old prefix has no counter in that file, so either the
    /// index still knows it or another new prefix is taken.
    /// </summary>
    public void TakeNewPrefix(Func<int, int> randomBelow, string text)
    {
        HashSet<string> avoid = new(TagIndex.KnownDecisionPrefixes(connection, transaction), StringComparer.Ordinal);
        avoid.UnionWith(Folder.Prefixes);
        avoid.UnionWith(decided.Keys);
        if (filePrefix is not null)
        {
            avoid.Add(filePrefix);
        }

        foreach (string body in TagIndex.NoteBodies(connection, transaction).Append(text))
        {
            foreach (DecisionRef held in AddPrefixes(body, avoid))
            {
                if (held.Prefix is null || Folder.Owns(held.Prefix))
                {
                    used.Add(held.Number);
                }
            }
        }

        DecisionFolder changed = Folder with
        {
            Prefix = DecisionFolder.NewPrefix(randomBelow, avoid),
            Earlier = [.. Folder.Earlier, Folder.Prefix],
        };
        changed.CheckSize();
        Folder = changed;
        counterPrefix = changed.Prefix;
        foreach (int number in used.Where(n => n > high))
        {
            TagIndex.AddSeenDecisionNumber(connection, transaction, changed.Prefix, number);
        }

        Store();
        changed.Write(root);
    }

    /// <summary>
    /// Adds the prefix of every complete marker and every reference in <paramref name="body"/> to
    /// <paramref name="prefixes"/>, and returns those markers' numbers with their prefix and all references as written.
    /// </summary>
    internal static List<DecisionRef> AddPrefixes(string body, HashSet<string> prefixes)
    {
        List<DecisionRef> held = [];
        if (DecisionParser.MayHaveMarker(body))
        {
            foreach (ParsedDecision marker in DecisionParser.Markers(body))
            {
                if (marker is { Prefix: string prefix, Number: int number })
                {
                    held.Add(new DecisionRef(prefix, number));
                }
            }
        }

        held.AddRange(DecisionParser.References(body));
        prefixes.UnionWith(held.Select(h => h.Prefix).OfType<string>());
        return held;
    }

    /// <summary>
    /// Notes that the notes of folder <paramref name="guid"/> hold numbers of this folder under
    /// <paramref name="prefix"/>, so they are not taken for that folder's own.
    /// </summary>
    public void Join(Guid guid, string prefix)
    {
        if (Folder.Joined.Contains((guid, prefix)))
        {
            return;
        }

        DecisionFolder changed = Folder with { Joined = [.. Folder.Joined, (guid, prefix)] };
        changed.Write(root);
        Folder = changed;
    }

    /// <summary>
    /// The first of <paramref name="count"/> consecutive new numbers: the lowest run above the counter without a number
    /// that is in use or in <paramref name="taken"/>, or <c>null</c> when none is left (nothing changes then). The counter
    /// moves to the run's last number in both places, the file before the transaction ends, so a failed note write only
    /// leaves a gap.
    /// </summary>
    public int? Reserve(int count, IReadOnlyCollection<int> taken)
    {
        long first = high + 1;
        foreach (int number in used.Concat(taken).Where(n => n > high).Order())
        {
            if (number >= first + count)
            {
                break;
            }

            if (number >= first)
            {
                first = (long)number + 1;
            }
        }

        long last = first + count - 1;
        if (last > DecisionParser.MaxNumber)
        {
            return null;
        }

        high = last;
        Store();
        return (int)first;
    }

    /// <summary>
    /// Writes the joined numbers to <c>decision-numbers.json</c>, when they differ from what it holds, and the counter to
    /// the index. Does nothing while the counter is not <see cref="Known"/>: a file would make it look known.
    /// </summary>
    public void Store()
    {
        if (!Known)
        {
            return;
        }

        new DecisionNumberFile(
            Folder.Prefix,
            (int)high,
            used.Where(n => n > high).ToList(),
            decided.Where(d => Folder.Owns(d.Key)).ToDictionary(d => d.Key, d => (IReadOnlyCollection<int>)d.Value)).Write(root);
        TagIndex.StoreDecisionCounter(connection, transaction, high, Folder.Prefix);
    }

    private HashSet<int> DecidedOf(string prefix)
    {
        if (!decided.TryGetValue(prefix, out HashSet<int>? numbers))
        {
            numbers = [];
            decided[prefix] = numbers;
        }

        return numbers;
    }
}
