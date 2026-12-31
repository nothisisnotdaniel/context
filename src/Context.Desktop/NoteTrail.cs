namespace Context;

/// <summary>
/// The notes and pages a pane showed in this session, in order, with the current position, as a browser's history (jobs
/// 582 and 1150). Back and Forward step through it; opening something else drops every later entry. In memory only:
/// nothing is read or written.
/// </summary>
internal sealed class NoteTrail
{
    /// <summary>The most entries kept; the oldest goes first.</summary>
    internal const int MaxEntries = 100;

    private readonly List<Entry> entries = [];
    private int position = -1;

    /// <summary>The entries' names, oldest first (for tests): a note's name, or the name of its page or panel.</summary>
    internal IReadOnlyList<string> Entries => entries.Select(e => e.Shown.Name).ToList();

    /// <summary>The entries themselves, oldest first (for tests).</summary>
    internal IReadOnlyList<Entry> Stops => entries;

    /// <summary>The index of the current entry, or -1 while the trail is empty.</summary>
    internal int Position => position;

    /// <summary>The current entry, or null while the trail is empty.</summary>
    internal Entry? Current => position < 0 ? null : entries[position];

    /// <summary>A note was opened (not by a step), with nothing over it.</summary>
    public void Visit(string name) => Visit(PaneShown.Plain(name));

    /// <summary>
    /// Something was opened (not by a step): every later entry goes and it becomes the current one. What is already the
    /// current entry adds nothing; the entry then only takes over what changed inside it, such as a filter.
    /// </summary>
    public Entry Visit(PaneShown shown)
    {
        if (Current is { } current)
        {
            if (current.Shown.Same(shown))
            {
                current.Shown = shown;
                return current;
            }

            current.Left(shown);
        }

        Entry entry = new Entry(shown);
        entries.RemoveRange(position + 1, entries.Count - position - 1);
        entries.Add(entry);
        if (entries.Count > MaxEntries)
        {
            entries.RemoveRange(0, entries.Count - MaxEntries);
        }

        position = entries.Count - 1;
        return entry;
    }

    /// <summary>
    /// A page or panel was closed and <paramref name="shown"/> came up from under it. When the entry before, else the one
    /// after, is just that, the position moves there, so the closed one stays in reach; otherwise it is a new entry.
    /// </summary>
    public Entry Settle(PaneShown shown)
    {
        foreach (int index in new[] { position, position - 1, position + 1 })
        {
            if (index >= 0 && index < entries.Count && entries[index].Shown.Same(shown))
            {
                position = index;
                entries[index].Shown = shown;
                return entries[index];
            }
        }

        return Visit(shown);
    }

    /// <summary>
    /// The nearest earlier entry that isn't what the current one shows, or null: a page, a panel, or a note that exists.
    /// Changes nothing.
    /// </summary>
    public Target? BackTarget(Func<string, bool> exists) => Find(-1, exists);

    /// <summary>The nearest later entry of that kind, or null. Changes nothing.</summary>
    public Target? ForwardTarget(Func<string, bool> exists) => Find(1, exists);

    /// <summary>
    /// Moves the position to a target <see cref="BackTarget"/> or <see cref="ForwardTarget"/> gave; a target the trail
    /// no longer holds (another entry at that index) changes nothing. True when the position moved.
    /// </summary>
    public bool MoveTo(Target target)
    {
        if (!Holds(target))
        {
            return false;
        }

        if (target.Index != position)
        {
            Current?.Left(entries[target.Index].Shown);
        }

        position = target.Index;
        return true;
    }

    /// <summary>Whether the target's entry is still at its index, under the same name.</summary>
    public bool Holds(Target target) =>
        target.Index >= 0 && target.Index < entries.Count
        && (target.Entry is null || ReferenceEquals(target.Entry, entries[target.Index]))
        && string.Equals(entries[target.Index].Shown.Name, target.Name, StringComparison.Ordinal);

    /// <summary>
    /// The note oldName was renamed or moved to newName: every entry of it takes the new name, and every entry of one
    /// of its subpages (<c>oldName/…</c>, which go with it) the new prefix.
    /// </summary>
    public void Renamed(string oldName, string newName)
    {
        foreach (Entry entry in entries)
        {
            entry.Shown = entry.Shown.Renamed(oldName, newName);
        }
    }

    /// <summary>
    /// <paramref name="name"/> after the note oldName was renamed or moved to newName: newName for oldName itself, the
    /// new prefix for one of its subpages (<c>oldName/…</c>), else name as it is (job 1150: also for the note under a page).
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

    private Target? Find(int step, Func<string, bool> exists)
    {
        if (Current is not { } current)
        {
            return null;
        }

        for (int i = position + step; i >= 0 && i < entries.Count; i += step)
        {
            PaneShown shown = entries[i].Shown;
            if (!shown.Same(current.Shown) && (shown.Covered || (shown.Note is { } note && exists(note))))
            {
                return new Target(i, shown.Name, entries[i]);
            }
        }

        return null;
    }

    /// <summary>One stop: what the pane showed, its scroll place and its page's kept state.</summary>
    internal sealed class Entry
    {
        public Entry(PaneShown shown)
        {
            Shown = shown;
        }

        public PaneShown Shown { get; set; }

        /// <summary>
        /// The pane's scroll top when the page was left, or when a page covered the note; null: not known, the top.
        /// </summary>
        public double? Scroll { get; set; }

        /// <summary>What the page keeps for the next time it is shown; entries over the same mounted page share it.</summary>
        public PageSlot Slot { get; set; } = new PageSlot();

        /// <summary>The page was asked for anew: it starts without its kept state, at the top.</summary>
        public void StartOver()
        {
            Slot = new PageSlot();
            Scroll = null;
        }

        /// <summary>
        /// The entry gives way to <paramref name="next"/>: a note that another note replaces opens at its top again, only
        /// one that a page covers keeps its place.
        /// </summary>
        public void Left(PaneShown next)
        {
            if (!Shown.Covered && next.Page == Page.None && !string.Equals(next.Note, Shown.Note, StringComparison.Ordinal))
            {
                Scroll = null;
            }
        }

        /// <summary>The type name only, as for <see cref="PaneShown"/>.</summary>
        public override string ToString() => nameof(Entry);
    }

    /// <summary>A step's goal: the index of an entry and its name.</summary>
    internal sealed class Target
    {
        public Target(int index, string name, Entry? entry = null)
        {
            Index = index;
            Name = name;
            Entry = entry;
        }

        public int Index { get; }

        public string Name { get; }

        public Entry? Entry { get; }

        /// <summary>The type name only, so a note's name never ends up in a log by accident.</summary>
        public override string ToString() => nameof(Target);
    }
}
