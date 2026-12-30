namespace Context;

/// <summary>
/// Numbers a plain note's <c>!d</c> and <c>?d</c> markers against the index (job 349; moved out of the desktop's state so
/// the command-line tool numbers the same way). The caller holds whatever lock guards <paramref name="index"/> and passes
/// only plain notes: a sensitive note is never numbered.
/// </summary>
internal static class DecisionNumbering
{
    /// <summary>
    /// The data folder's decision id (<see cref="DecisionFolder"/>), made on the first call: the index is synced first, so
    /// the new prefix is none that a note already uses (<see cref="TagIndex.CreateDecisionFolder"/>). <c>null</c> when the
    /// file can't be read or made; when a decision file is the reason, <paramref name="refused"/> gets its name
    /// (<see cref="DecisionFileException.FileName"/>). Never throws.
    /// </summary>
    public static DecisionFolder? EnsureFolder(
        TagIndex index,
        NoteStore store,
        Func<int, int>? randomBelow = null,
        Func<Guid>? newGuid = null,
        Action<string>? refused = null)
    {
        try
        {
            string path = DecisionFolder.PathIn(store.Root);
            DecisionFolder? folder;
            if (File.Exists(path) || Directory.Exists(path))
            {
                folder = DecisionFolder.Read(store.Root);
            }
            else
            {
                index.Sync(store);
                folder = index.CreateDecisionFolder(randomBelow, newGuid);
            }

            if (folder is null)
            {
                refused?.Invoke(DecisionFolder.FileName);
            }

            return folder;
        }
        catch (DecisionFileException ex)
        {
            refused?.Invoke(ex.FileName);
            return null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// The desktop's start step (job 1110), before the first numbering: the folder id (<see cref="EnsureFolder"/>), with a
    /// new prefix when its counter is not known (<see cref="DecisionLedger.Known"/>), and <c>decision-numbers.json</c>
    /// written from the index when it is missing or behind. Changes no note. <c>null</c> when a decision file or the index
    /// can't be used; <paramref name="refused"/> is as for <see cref="EnsureFolder"/>.
    /// </summary>
    public static DecisionFolder? Start(
        TagIndex index,
        NoteStore store,
        Func<int, int>? randomBelow = null,
        Func<Guid>? newGuid = null,
        Action<string>? refused = null)
    {
        try
        {
            if (EnsureFolder(index, store, randomBelow, newGuid, refused) is null)
            {
                return null;
            }

            index.Sync(store);
            return index.InLedger(null, ledger =>
            {
                if (!ledger.Known)
                {
                    ledger.TakeNewPrefix(randomBelow ?? DecisionFolder.RandomBelow, string.Empty);
                }

                ledger.Store();
                return ledger.Folder;
            });
        }
        catch (DecisionFileException ex)
        {
            refused?.Invoke(ex.FileName);
            return null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Numbers the markers of <paramref name="note"/>'s new <paramref name="text"/> with the folder's current prefix
    /// (<see cref="DecisionNumbers"/>): syncs the index first (so it holds the note as stored), then works in one
    /// <see cref="TagIndex.InLedger"/> transaction on the folder id and the numbers as they are on disk now
    /// (<paramref name="folder"/> counts only while there is no <c>decision-folder.json</c>). An own token stays when this
    /// note owns that number, the owner's paragraph has exactly this text, or it has an earlier prefix and no owner. New
    /// numbers step over every own number in use, in the text's tokens or in its references. The folder takes a new prefix
    /// first (<see cref="DecisionLedger.TakeNewPrefix"/>) when its counter is not known, and before it numbers in a note of
    /// a folder that clashes with its prefix. In another folder's note an own prefix counts as pasted, not as a clash, when
    /// the note as stored had that folder's line and no marker with the prefix, and no indexed note clashes with it; that
    /// pair, and the one of the numbers given there, is then joined (<see cref="DecisionLedger.Join"/>).
    /// <c>null</c> when there is nothing to tell, the numbered text would be over <see cref="NoteStore.MaxNoteBytes"/>, or
    /// anything fails: the note is then saved as typed. When a decision file can't be read or written,
    /// <paramref name="refused"/> gets its name.
    /// </summary>
    public static DecisionEdits? Number(
        TagIndex index,
        NoteStore store,
        DecisionFolder folder,
        string note,
        string text,
        Func<int, int>? randomBelow = null,
        Action<string>? refused = null)
    {
        if (!DecisionParser.MayHaveMarker(text) || DecisionParser.Parse(text).Count == 0)
        {
            return null;
        }

        try
        {
            index.Sync(store);
            DecisionEdits? edits = index.InLedger(
                folder, ledger => Number(ledger, note, text, randomBelow ?? DecisionFolder.RandomBelow));
            return edits is { Noteworthy: true } ? edits : null;
        }
        catch (DecisionFileException ex)
        {
            refused?.Invoke(ex.FileName);
            return null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static DecisionEdits? Number(DecisionLedger ledger, string note, string text, Func<int, int> randomBelow)
    {
        if (!ledger.Known)
        {
            ledger.TakeNewPrefix(randomBelow, text);
        }

        DecisionFolder folder = ledger.Folder;
        Guid? noteGuid = DecisionFolder.NoteGuid(text);
        HashSet<string> clashing = new(StringComparer.Ordinal);
        HashSet<string> pasted = new(StringComparer.Ordinal);
        if (noteGuid is Guid other && other != Guid.Empty && other != folder.Guid)
        {
            bool stored = ledger.Stored(note) is string before && DecisionFolder.NoteGuid(before) == other;
            foreach (string prefix in DecisionParser.Markers(text).Select(d => d.Prefix).OfType<string>().Distinct())
            {
                if (folder.Clashes(other, prefix))
                {
                    // A marker the stored note already had would be a clash in the index.
                    (stored && !ledger.ClashesInANote(other, prefix) ? pasted : clashing).Add(prefix);
                }
            }
        }

        DecisionEdits edits = DecisionNumbers.Apply(
            text,
            folder.Guid,
            prefix => folder.Owns(prefix) && !clashing.Contains(prefix),
            (prefix, number, decision) => Keeps(note, number, decision, prefix != folder.Prefix, ledger.Held(prefix)),
            ledger.Decided,
            count =>
            {
                if (noteGuid is Guid guid && folder.Clashes(guid, folder.Prefix)
                    && (clashing.Contains(folder.Prefix) || ledger.ClashesInANote(guid, folder.Prefix)))
                {
                    ledger.TakeNewPrefix(randomBelow, text);
                }

                string current = ledger.Folder.Prefix;
                List<int> taken =
                [
                    .. DecisionParser.Markers(text).Where(d => d.Prefix == current).Select(d => d.Number ?? 0),
                    .. DecisionParser.References(text).Where(r => r.Prefix is null || r.Prefix == current).Select(r => r.Number),
                ];
                return ledger.Reserve(count, taken) is int first ? (current, first) : null;
            });
        if (System.Text.Encoding.UTF8.GetByteCount(edits.Text) > NoteStore.MaxNoteBytes)
        {
            return null;
        }

        // Last, so a note that is not numbered joins nothing.
        if (noteGuid is Guid joined)
        {
            if (edits.Set.Count > 0)
            {
                pasted.Add(ledger.Folder.Prefix);
            }

            foreach (string prefix in pasted.Where(p => ledger.Folder.Clashes(joined, p)).Order(StringComparer.Ordinal))
            {
                ledger.Join(joined, prefix);
            }
        }

        return edits;
    }

    /// <summary>
    /// Before the app writes <paramref name="text"/> with this folder's markers into the plain note <paramref name="note"/>
    /// without a save (a merge): when that note is another folder's, joins the pasted prefixes as <see cref="Number"/> does
    /// (job 1110), so they are not taken for that folder's own. Never throws.
    /// </summary>
    public static void JoinPasted(TagIndex index, NoteStore store, string note, string text)
    {
        try
        {
            if (!DecisionParser.MayHaveMarker(text) || DecisionFolder.Read(store.Root) is not { } own
                || DecisionFolder.NoteGuid(text) is not Guid other || other == Guid.Empty || other == own.Guid)
            {
                return;
            }

            index.Sync(store);
            index.InLedger(own, ledger =>
            {
                if (ledger.Stored(note) is string before && DecisionFolder.NoteGuid(before) == other)
                {
                    foreach (string prefix in DecisionParser.Markers(text).Select(d => d.Prefix).OfType<string>().Distinct())
                    {
                        if (ledger.Folder.Clashes(other, prefix) && !ledger.ClashesInANote(other, prefix))
                        {
                            ledger.Join(other, prefix);
                        }
                    }
                }

                return 0;
            });
        }
        catch (Exception)
        {
            // The markers then show under an alias, as another folder's.
        }
    }

    /// <summary>
    /// Right after a plain note was written with <paramref name="text"/> (job 1110): takes its newly decided numbers into
    /// <c>decision-numbers.json</c>, also when none was given, so they stay decided when <c>context.db</c> is lost. Does
    /// nothing for a text without a marker, or while the folder has no known counter. Never throws: on a failure the next
    /// numbering writes them. <paramref name="refused"/> is as for <see cref="Number"/>.
    /// </summary>
    public static void RecordSaved(TagIndex index, NoteStore store, string text, Action<string>? refused = null)
    {
        if (!DecisionParser.MayHaveMarker(text) || !File.Exists(DecisionFolder.PathIn(store.Root))
            || DecisionParser.Parse(text).Count == 0)
        {
            return;
        }

        try
        {
            index.Sync(store);
            index.InLedger(null, ledger =>
            {
                ledger.Store();
                return 0;
            });
        }
        catch (DecisionFileException ex)
        {
            refused?.Invoke(ex.FileName);
        }
        catch (Exception)
        {
            // Left to the next numbering.
        }
    }

    /// <summary>
    /// After a write that was not a save (capture, import, the day's end, a merge) of the plain note
    /// <paramref name="name"/>: numbers it in a second write that goes through only while the file is as it was read
    /// (else the next save numbers it), keeping the file's previous bytes in <paramref name="history"/> first (job 351),
    /// so a wrong numbering can be undone. Returns whether it wrote; never throws: when the history can't be kept
    /// (<see cref="NoteHistoryException"/>) the note stays as written. A sensitive note is never found here
    /// (<see cref="NoteStore.TryFind"/>), so it is never numbered.
    /// </summary>
    public static bool NumberWritten(TagIndex index, NoteStore store, NoteHistory history, DecisionFolder folder, string name) =>
        NumberWritten(index, store, history, folder, name, out _);

    /// <summary>
    /// <see cref="NumberWritten(TagIndex, NoteStore, NoteHistory, DecisionFolder, string)"/>, also giving the numbering's result
    /// (<c>null</c> when there was nothing to tell), so the desktop can tell when no numbers were left.
    /// </summary>
    public static bool NumberWritten(
        TagIndex index, NoteStore store, NoteHistory history, DecisionFolder folder, string name, out DecisionEdits? numbered) =>
        NumberWritten(index, store, history, () => folder, name, out numbered);

    /// <summary>
    /// <see cref="NumberWritten(TagIndex, NoteStore, NoteHistory, DecisionFolder, string, out DecisionEdits?)"/> that asks
    /// <paramref name="folder"/> for the folder id only when the note holds a <c>!d</c> or <c>?d</c> marker, so a write
    /// without one never creates <c>decision-folder.json</c>; a <c>null</c> folder numbers nothing. Its decided numbers are
    /// recorded (<see cref="RecordSaved"/>), whether or not it was written again.
    /// </summary>
    public static bool NumberWritten(
        TagIndex index,
        NoteStore store,
        NoteHistory history,
        Func<DecisionFolder?> folder,
        string name,
        out DecisionEdits? numbered,
        Func<int, int>? randomBelow = null,
        Action<string>? refused = null)
    {
        ArgumentNullException.ThrowIfNull(history);
        numbered = null;
        try
        {
            if (!store.TryFind(name, out NoteInfo? found) || found is null)
            {
                return false;
            }

            EditableNote opened = store.ReadForEdit(found);
            if (!DecisionParser.MayHaveMarker(opened.Text) || folder() is not { } decisionFolder)
            {
                return false;
            }

            bool blocked = false;
            numbered = Number(index, store, decisionFolder, found.Name, opened.Text, randomBelow, file =>
            {
                blocked = true;
                refused?.Invoke(file);
            });
            bool written = numbered is { Changed: true } edits
                && store.SaveIfUnchanged(opened, edits.Text, out _, history) == NoteSaveResult.Saved;
            if (!blocked)
            {
                RecordSaved(index, store, opened.Text, refused);
            }

            return written;
        }
        catch (Exception)
        {
            // The write is done (a failed history keep writes nothing); the markers stay as they are until the next save.
            return false;
        }
    }

    // An own token stays when this note owns it, or its owner's logged paragraph has exactly this text (a copy). Without an
    // owner only one with an earlier prefix stays: no new number is ever given there, so it is nobody else's.
    private static bool Keeps(
        string note,
        int number,
        string text,
        bool earlier,
        (IReadOnlyDictionary<int, string> Owners, IReadOnlyDictionary<int, string> Texts) held)
    {
        if (!held.Owners.TryGetValue(number, out string? owner))
        {
            return earlier;
        }

        return string.Equals(owner, note, StringComparison.Ordinal)
            || (held.Texts.TryGetValue(number, out string? logged) && string.Equals(logged, text, StringComparison.Ordinal));
    }
}
