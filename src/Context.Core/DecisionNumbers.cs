namespace Context;

/// <summary>
/// One token a save wrote (job 349): the <see cref="Index"/>-th decision of the text (<see cref="DecisionParser.Parse"/>,
/// in document order) had the token <see cref="Old"/> (lower case; <c>null</c> when bare) and now has
/// <see cref="New"/> (<c>ab12-1234</c>).
/// </summary>
internal sealed record DecisionSet(int Index, string? Old, string New)
{
    /// <summary>Returns only the type name.</summary>
    public override string ToString() => nameof(DecisionSet);
}

/// <summary>
/// One <c>?d</c> that a save turned back into <c>!d</c> (job 1110): the <see cref="Index"/>-th decision of the text, as in
/// <see cref="DecisionSet"/>, whose number <see cref="Token"/> (<c>ab12-42</c>) was already saved as decided.
/// </summary>
internal sealed record DecisionReclosed(int Index, string Token)
{
    /// <summary>Returns only the type name.</summary>
    public override string ToString() => nameof(DecisionReclosed);
}

/// <summary>
/// What <see cref="DecisionNumbers"/> did to a note's text (job 349): the new text, the tokens it set (in marker
/// order), the folder GUID whose <c>decision-folder::</c> line it added, the markers left as typed because no numbers
/// were left, and the questions it turned back into decisions (job 1110).
/// </summary>
internal sealed record DecisionEdits
{
    public DecisionEdits(
        string text,
        IReadOnlyList<DecisionSet> set,
        Guid? folder = null,
        int unnumbered = 0,
        IReadOnlyList<DecisionReclosed>? reclosed = null)
    {
        Text = text;
        Set = set;
        Folder = folder;
        Unnumbered = unnumbered;
        Reclosed = reclosed ?? [];
    }

    /// <summary>Returns only the type name: the text is raw note text.</summary>
    public override string ToString() => nameof(DecisionEdits);

    /// <summary>The note's text after the edits (the same instance when nothing changed).</summary>
    public string Text { get; }

    /// <summary>The tokens set, in marker order.</summary>
    public IReadOnlyList<DecisionSet> Set { get; }

    /// <summary>The GUID of the <c>decision-folder::</c> line added, or <c>null</c> when none was.</summary>
    public Guid? Folder { get; }

    /// <summary>How many markers kept their typed (or missing) token because no decision numbers are left.</summary>
    public int Unnumbered { get; }

    /// <summary>The <c>?d</c> markers that are <c>!d</c> again, in marker order.</summary>
    public IReadOnlyList<DecisionReclosed> Reclosed { get; }

    /// <summary>Whether the text changed.</summary>
    public bool Changed => Set.Count > 0 || Folder is not null || Reclosed.Count > 0;

    /// <summary>Whether the user should be told something: a change or numbers that ran out.</summary>
    public bool Noteworthy => Changed || Unnumbered > 0;
}

/// <summary>
/// Numbers the <c>!d</c> and <c>?d</c> markers of a note with the folder's prefix (jobs 349, 1110): pure strings, the
/// index is reached only through the callbacks.
/// </summary>
internal static class DecisionNumbers
{
    /// <summary>
    /// <see cref="Apply(string, Guid, Func{string, bool}, Func{string, int, string, bool}, Func{string, int, bool}, Func{int, ValueTuple{string, int}?})"/>
    /// for <paramref name="folder"/> as it is, with nothing saved as decided yet.
    /// </summary>
    public static DecisionEdits Apply(
        string text, DecisionFolder folder, Func<int, string, bool> keeps, Func<int, int?> next)
    {
        Guid? noteGuid = DecisionFolder.NoteGuid(text);
        return Apply(
            text,
            folder.Guid,
            prefix => folder.Owns(prefix) && !folder.Clashes(noteGuid, prefix),
            (_, number, decision) => keeps(number, decision),
            (_, _) => false,
            count => next(count) is int first ? (folder.Prefix, first) : null);
    }

    /// <summary>
    /// Gives every decision and open question of <paramref name="text"/> (<see cref="DecisionParser.Parse"/>) that has no
    /// number yet a fresh <c>&lt;prefix&gt;-&lt;n&gt;</c>, in document order: a bare marker, a plain number, and a token
    /// with a prefix of this folder (<paramref name="owns"/>) that <paramref name="keeps"/> (given the prefix, the number
    /// and the decision's text) refuses. A token with any other prefix is another folder's and stays as written, whatever
    /// folder the note's <c>decision-folder::</c> line names. An own token that repeats in the text is kept when its text
    /// equals the first kept one's, else replaced. A kept <c>?d</c> whose number was already saved as decided
    /// (<paramref name="decided"/>) becomes <c>!d</c>. A bare marker gets <c> &lt;token&gt;</c> after it; any other token
    /// is replaced in place; every other char stays. When own tokens remain and the note has no <c>decision-folder::</c>
    /// line, <see cref="DecisionFolder.WithFolderLine"/> adds it. <paramref name="next"/> is called at most once, with the
    /// count of tokens to set, and returns the prefix and the first of that many consecutive numbers, or <c>null</c> when
    /// none are left: those markers then stay as typed (<see cref="DecisionEdits.Unnumbered"/>).
    /// </summary>
    public static DecisionEdits Apply(
        string text,
        Guid folder,
        Func<string, bool> owns,
        Func<string, int, string, bool> keeps,
        Func<string, int, bool> decided,
        Func<int, (string Prefix, int First)?> next)
    {
        IReadOnlyList<ParsedDecision> decisions = DecisionParser.Parse(text);
        if (decisions.Count == 0)
        {
            return new DecisionEdits(text, []);
        }

        Dictionary<(string Prefix, int Number), string> keptTexts = [];
        List<int> replace = [];
        HashSet<int> reclose = [];
        for (int i = 0; i < decisions.Count; i++)
        {
            ParsedDecision decision = decisions[i];
            if (decision is { Prefix: string prefix, Number: int number })
            {
                if (!owns(prefix))
                {
                    continue;
                }

                bool keep = keptTexts.TryGetValue((prefix, number), out string? kept)
                    ? string.Equals(kept, decision.Text, StringComparison.Ordinal)
                    : keeps(prefix, number, decision.Text);
                if (keep)
                {
                    keptTexts.TryAdd((prefix, number), decision.Text);
                    if (decision.Open && decided(prefix, number))
                    {
                        reclose.Add(i);
                    }

                    continue;
                }
            }

            replace.Add(i);
        }

        (string Prefix, int First)? given = replace.Count > 0 ? next(replace.Count) : null;
        if (given is { First: int start } && (start < 1 || start > DecisionParser.MaxNumber - replace.Count + 1))
        {
            throw new ArgumentOutOfRangeException(nameof(next), "The reserved numbers are out of range.");
        }

        int unnumbered = replace.Count > 0 && given is null ? replace.Count : 0;
        List<DecisionSet> set = [];
        List<DecisionReclosed> reclosed = [];
        System.Text.StringBuilder builder = new(text.Length + (replace.Count * 16));
        int at = 0;
        foreach (int i in replace.Where(_ => given is not null).Concat(reclose).Order())
        {
            ParsedDecision decision = decisions[i];
            if (reclose.Contains(i))
            {
                builder.Append(text, at, decision.MarkerIndex - at).Append(DecisionParser.Marker);
                at = decision.MarkerIndex + DecisionParser.OpenMarker.Length;
                reclosed.Add(new DecisionReclosed(i, decision.Token!));
                continue;
            }

            string token = DecisionParser.Label(given!.Value.Prefix, given.Value.First + set.Count);
            set.Add(new DecisionSet(i, decision.Token, token));
            builder.Append(text, at, decision.TokenIndex - at);
            builder.Append(decision.Bare ? " " + token : token);
            at = decision.TokenIndex + decision.TokenLength;
        }

        string edited = set.Count + reclosed.Count == 0 ? text : builder.Append(text, at, text.Length - at).ToString();
        Guid? added = null;
        if ((keptTexts.Count > 0 || set.Count > 0) && DecisionFolder.NoteGuid(text) is null)
        {
            edited = DecisionFolder.WithFolderLine(edited, folder);
            added = folder;
        }

        return new DecisionEdits(edited, set, added, unnumbered, reclosed);
    }
}
