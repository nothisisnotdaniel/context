namespace Context;

/// <summary>
/// The notes opened in this session, in order, with the current position, as a browser's history (job 582). Back and
/// Forward step through it; opening another note drops every later entry. In memory only: nothing is read or written.
/// </summary>
internal sealed class NoteTrail
{
    /// <summary>The most entries kept; the oldest goes first.</summary>
    internal const int MaxEntries = 100;

    private readonly List<string> entries = [];
    private int position = -1;

    /// <summary>The entries, oldest first (for tests).</summary>
    internal IReadOnlyList<string> Entries => entries;

    /// <summary>The index of the current entry, or -1 while the trail is empty.</summary>
    internal int Position => position;

    /// <summary>
    /// A note was opened (not by a step): every later entry goes and the note becomes the current one. The note that
    /// is already the current entry adds nothing.
    /// </summary>
    public void Visit(string name)
    {
        if (position >= 0 && string.Equals(entries[position], name, StringComparison.Ordinal))
        {
            return;
        }

        entries.RemoveRange(position + 1, entries.Count - position - 1);
        entries.Add(name);
        if (entries.Count > MaxEntries)
        {
            entries.RemoveRange(0, entries.Count - MaxEntries);
        }

        position = entries.Count - 1;
    }

    /// <summary>The nearest earlier entry that exists and is not the current note, or null. Changes nothing.</summary>
    public Target? BackTarget(Func<string, bool> exists) => Find(-1, exists);

    /// <summary>The nearest later entry that exists and is not the current note, or null. Changes nothing.</summary>
    public Target? ForwardTarget(Func<string, bool> exists) => Find(1, exists);

    /// <summary>
    /// Moves the position to a target <see cref="BackTarget"/> or <see cref="ForwardTarget"/> gave; a target the trail
    /// no longer holds (another entry at that index) changes nothing. True when the position moved.
    /// </summary>
    public bool MoveTo(Target target)
    {
        if (target.Index < 0 || target.Index >= entries.Count
            || !string.Equals(entries[target.Index], target.Name, StringComparison.Ordinal))
        {
            return false;
        }

        position = target.Index;
        return true;
    }

    /// <summary>
    /// The note oldName was renamed or moved to newName: every entry of it takes the new name, and every entry of one
    /// of its subpages (<c>oldName/…</c>, which go with it) the new prefix.
    /// </summary>
    public void Renamed(string oldName, string newName)
    {
        for (int i = 0; i < entries.Count; i++)
        {
            entries[i] = RenamedName(entries[i], oldName, newName);
        }
    }

    /// <summary>
    /// <paramref name="name"/> after the note oldName was renamed or moved to newName: newName for oldName itself, the
    /// new prefix for one of its subpages (<c>oldName/…</c>), else name as it is (job 804 shares it with the trail).
    /// </summary>
    internal static string RenamedName(string name, string oldName, string newName)
    {
        if (string.Equals(name, oldName, StringComparison.Ordinal))
        {
            return newName;
        }

        string oldPrefix = oldName + "/";
        return name.StartsWith(oldPrefix, StringComparison.Ordinal) ? newName + "/" + name[oldPrefix.Length..] : name;
    }

    /// <summary>The current entry, or null while the trail is empty (job 804: the note the Decisions view opened over).</summary>
    internal Target? Current => position < 0 ? null : new Target(position, entries[position]);

    private Target? Find(int step, Func<string, bool> exists)
    {
        if (position < 0)
        {
            return null;
        }

        string current = entries[position];
        for (int i = position + step; i >= 0 && i < entries.Count; i += step)
        {
            string name = entries[i];
            if (!string.Equals(name, current, StringComparison.Ordinal) && exists(name))
            {
                return new Target(i, name);
            }
        }

        return null;
    }

    /// <summary>An entry of the trail: its index and note name.</summary>
    internal sealed class Target
    {
        public Target(int index, string name)
        {
            Index = index;
            Name = name;
        }

        public int Index { get; }

        public string Name { get; }

        /// <summary>The type name only, so a note's name never ends up in a log by accident.</summary>
        public override string ToString() => nameof(Target);
    }
}
