namespace Context;

/// <summary>
/// The rows of the pinned and recent lists (jobs 240, 278), shared by <c>NotesPanel</c> and the collapsed sidebar's
/// <c>ActivityStrip</c> (job 608), so both show the same pinned rows. Nothing is read from disk.
/// </summary>
internal static class PinnedRows
{
    /// <summary>
    /// The stored pinned entries that name an existing plain or sensitive note (exact, ordinal), in pinned order, each
    /// with whether it is sensitive (shown as locked).
    /// </summary>
    public static List<(NoteInfo Note, bool Locked)> Select(DesktopSnapshot snapshot, IReadOnlyList<string> pinned)
    {
        Dictionary<string, (NoteInfo Note, bool Locked)> known = Known(snapshot);
        return pinned
            .Where(known.ContainsKey)
            .Distinct(StringComparer.Ordinal)
            .Take(PinnedNotes.MaxCount)
            .Select(name => known[name])
            .ToList();
    }

    /// <summary>Every plain and sensitive note by its exact full name, with whether it is sensitive.</summary>
    public static Dictionary<string, (NoteInfo Note, bool Locked)> Known(DesktopSnapshot snapshot)
    {
        Dictionary<string, (NoteInfo Note, bool Locked)> known = new(StringComparer.Ordinal);
        foreach (NoteInfo note in snapshot.Notes)
        {
            known.TryAdd(note.Name, (note, false));
        }

        foreach (NoteInfo note in snapshot.Sensitive)
        {
            known.TryAdd(note.Name, (note, true));
        }

        return known;
    }
}
