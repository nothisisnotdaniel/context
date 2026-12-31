namespace Context;

/// <summary>What can be done with a decision that came from Verdict (<see cref="VerdictArrivals"/>).</summary>
internal enum VerdictOfferKind
{
    /// <summary>It started in Verdict: it can become a new entry in the decisions note.</summary>
    New,

    /// <summary>It answers an open question of a note.</summary>
    Answer,

    /// <summary>It replaces the decision taken earlier, under the same number.</summary>
    Replace,

    /// <summary>The question in the note is not the one that was decided.</summary>
    Changed,

    /// <summary>The question, or the decision taken earlier, is in no note any more.</summary>
    Removed,

    /// <summary>The question was decided in Context, not by a decision taken from Verdict.</summary>
    DecidedHere,

    /// <summary>The paragraph taken earlier was edited since.</summary>
    Edited,
}

/// <summary>A numbered question or decision in a plain note, as the note is on disk now.</summary>
internal sealed record VerdictPlace
{
    public VerdictPlace(string note, string markdown, ParsedDecision marker)
    {
        Note = note;
        Markdown = markdown;
        Marker = marker;
    }

    /// <summary>Returns only the type name: the text is raw note text.</summary>
    public override string ToString() => nameof(VerdictPlace);

    /// <summary>The note's full name.</summary>
    public string Note { get; }

    /// <summary>The note's text with <c>\n</c> line ends.</summary>
    public string Markdown { get; }

    public ParsedDecision Marker { get; }

    /// <summary>The marker's paragraph as it stands there.</summary>
    public string Paragraph => DecisionAnswer.Paragraph(Markdown, Marker);
}

/// <summary>One decision from Verdict to show (job 1138), with where it goes or why it can't.</summary>
internal sealed record VerdictOffer
{
    public VerdictOffer(VerdictDecision decision, VerdictOfferKind kind, string? key, string? token, VerdictPlace? place, string? asked)
    {
        Decision = decision;
        Kind = kind;
        Key = key;
        Token = token;
        Place = place;
        Asked = asked;
    }

    /// <summary>Returns only the type name: the texts are raw outside text.</summary>
    public override string ToString() => nameof(VerdictOffer);

    public VerdictDecision Decision { get; }

    public VerdictOfferKind Kind { get; }

    /// <summary>The key of the Context question it belongs to (<c>ab12-42</c>), or <c>null</c>.</summary>
    public string? Key { get; }

    /// <summary>The number it would be written under, or <c>null</c> for <see cref="VerdictOfferKind.New"/> and a removed one.</summary>
    public string? Token { get; }

    /// <summary>The paragraph it would replace, or <c>null</c>.</summary>
    public VerdictPlace? Place { get; }

    /// <summary>The question as the note has it, which stays; <c>null</c> to write Verdict's own.</summary>
    public string? Asked { get; }

    /// <summary>Whether it can be brought into a note.</summary>
    public bool CanTake => Kind is VerdictOfferKind.New or VerdictOfferKind.Answer or VerdictOfferKind.Replace;

    /// <summary>
    /// Whether <paramref name="now"/> is still this offer: the same file, unchanged, for the same paragraph of the same
    /// note.
    /// </summary>
    public bool StillIs(VerdictOffer now) =>
        Kind == now.Kind && string.Equals(Decision.Hash, now.Decision.Hash, StringComparison.Ordinal)
        && string.Equals(Decision.Request, now.Decision.Request, StringComparison.Ordinal)
        && string.Equals(Token, now.Token, StringComparison.Ordinal)
        && string.Equals(Place?.Note, now.Place?.Note, StringComparison.Ordinal)
        && string.Equals(Place?.Paragraph, now.Place?.Paragraph, StringComparison.Ordinal);
}

/// <summary>What came back from Verdict, as read at one moment (job 1138).</summary>
internal sealed record VerdictInbox
{
    /// <summary>Returns only the type name: the texts are raw outside text.</summary>
    public override string ToString() => nameof(VerdictInbox);

    /// <summary>What can be brought into a note or dismissed, newest first.</summary>
    public IReadOnlyList<VerdictOffer> Offers { get; init; } = [];

    /// <summary>How many files (or, for <see cref="VerdictRefusal.LinkedFolder"/>, the folder) were refused, by reason.</summary>
    public IReadOnlyDictionary<VerdictRefusal, int> Refused { get; init; } = new Dictionary<VerdictRefusal, int>();

    /// <summary>
    /// Whether there are decisions but <c>verdict-decisions.json</c> can't be read: none is offered then, as it isn't
    /// known which were taken.
    /// </summary>
    public bool RecordUnreadable { get; init; }

    /// <summary>The names of the deciders.</summary>
    public VerdictNames? Names { get; init; }

    /// <summary>The groups the offers come from, for the new record of an action.</summary>
    public VerdictArrivals? Arrivals { get; init; }

    /// <summary>Whether a page shows anything for it.</summary>
    public bool Any => Offers.Count > 0 || Refused.Count > 0 || RecordUnreadable;
}

/// <summary>
/// Which decisions of Verdict to offer (job 1138): of each question, and of each chain of rounds and <c>supersedes</c>,
/// only the newest, and only while it was neither taken nor dismissed and doesn't say the same as the one taken. Reads
/// only.
/// </summary>
internal sealed class VerdictArrivals
{
    /// <summary>The plain note that gets the decisions which started in Verdict.</summary>
    public const string NoteName = "Decisions";

    private readonly IReadOnlyList<VerdictTakenDecision> taken;
    private readonly Dictionary<string, string> parents = new(StringComparer.Ordinal);
    private readonly ILookup<string, VerdictDecision> groups;
    private readonly Dictionary<string, string> keys = new(StringComparer.Ordinal);

    public VerdictArrivals(IReadOnlyList<VerdictDecision> decisions, IReadOnlyList<VerdictTakenDecision> taken)
    {
        this.taken = taken;
        foreach ((string request, string? key, string? supersedes) in decisions.Select(d => (d.Request, d.Key, d.Supersedes))
            .Concat(taken.Select(t => (t.Request, t.Key, t.Supersedes))))
        {
            // A key can't be mistaken for a request: no request has a space.
            Join(request, key is null ? null : "key " + key);
            Join(request, supersedes);
        }

        foreach ((string request, string key) in decisions.Where(d => d.Key is not null).Select(d => (d.Request, d.Key!))
            .Concat(taken.Where(t => t.Key is not null).Select(t => (t.Request, t.Key!))))
        {
            string group = Root(request);
            if (!keys.TryGetValue(group, out string? known) || string.CompareOrdinal(key, known) < 0)
            {
                keys[group] = key;
            }
        }

        groups = decisions.ToLookup(d => Root(d.Request), StringComparer.Ordinal);
    }

    /// <summary>
    /// The offers, newest decision first. <paramref name="find"/> gives the markers of a full token in the plain notes
    /// (more than one only when another folder's note has the same token), <paramref name="decisionsNote"/> the places of the decisions note's markers, <paramref name="sent"/> whether a key
    /// was ever sent to Verdict from here, and <paramref name="clean"/> a question as it is sent. A decision whose key is
    /// in no note and was never sent is counted in <paramref name="unknown"/> instead.
    /// </summary>
    public IReadOnlyList<VerdictOffer> Offers(
        Func<string, IReadOnlyList<VerdictPlace>> find,
        Func<IReadOnlyList<VerdictPlace>> decisionsNote,
        Func<string, bool> sent,
        Func<string, string> clean,
        VerdictNames names,
        TimeZoneInfo zone,
        out int unknown)
    {
        List<VerdictOffer> offers = [];
        unknown = 0;
        foreach (IGrouping<string, VerdictDecision> group in groups)
        {
            VerdictDecision newest = Newest(group);
            List<VerdictTakenDecision> known = taken.Where(t => Root(t.Request) == group.Key).ToList();
            if (known.Exists(t => t.Is(newest) || t.DecidedAt >= newest.DecidedAt))
            {
                continue;
            }

            string? key = keys.GetValueOrDefault(group.Key);
            VerdictPlace? place = null;
            VerdictTakenDecision? last = known.FindLast(t => t.Written is not null);
            if (last?.Written is { } written)
            {
                IReadOnlyList<VerdictPlace> places = find(written.Token);
                place = places.FirstOrDefault(p => VerdictTaken.HashOf(p.Paragraph) == written.Hash) ?? places.FirstOrDefault();
            }
            else if (key is not null)
            {
                IReadOnlyList<VerdictPlace> places = find(key);
                place = places.FirstOrDefault(p => p.Marker.Open
                    && SameQuestion(DecisionAnswer.Asked(p.Markdown, p.Marker), newest, clean)) ?? places.FirstOrDefault();
                last = place is null ? null : Recognized(group, place, key, clean, names, zone);
            }
            else
            {
                foreach (VerdictPlace entry in decisionsNote())
                {
                    if (Recognized(group, entry, null, clean, names, zone) is { } found)
                    {
                        (place, last) = (entry, found);
                    }
                }
            }

            if (last is not null
                && (last.Is(newest) || string.Equals(last.Answer, VerdictTaken.HashOf(newest.Answer), StringComparison.Ordinal)))
            {
                continue;
            }

            if (place is null && last is null && key is not null && !sent(key))
            {
                unknown++;
                continue;
            }

            offers.Add(Offer(newest, key, place, last, clean));
        }

        return offers
            .OrderByDescending(o => o.Decision.DecidedAt)
            .ThenBy(o => o.Decision.Request, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// The record after <paramref name="decision"/> was taken as <paramref name="written"/>, or dismissed with
    /// <c>null</c>: what it replaces goes, the entry comes last. A dismissal keeps what was taken earlier, since that is
    /// still in a note.
    /// </summary>
    public IReadOnlyList<VerdictTakenDecision> With(VerdictDecision decision, VerdictTakenText? written) =>
    [
        .. taken.Where(t => Root(t.Request) != Root(decision.Request) || (written is null && t.Written is not null)),
        VerdictTakenDecision.For(decision, written),
    ];

    private static VerdictDecision Newest(IEnumerable<VerdictDecision> group) => group
        .OrderByDescending(d => d.DecidedAt)
        .ThenByDescending(d => d.Round)
        .ThenBy(d => d.Request, StringComparer.Ordinal)
        .First();

    private static VerdictOffer Offer(
        VerdictDecision newest, string? key, VerdictPlace? place, VerdictTakenDecision? last, Func<string, string> clean)
    {
        VerdictOffer Of(VerdictOfferKind kind, string? asked = null) =>
            new(newest, kind, key, place?.Marker.Token, place, asked);

        if (place is null)
        {
            return Of(key is null && last is null ? VerdictOfferKind.New : VerdictOfferKind.Removed);
        }

        string asked;
        if (place.Marker.Open)
        {
            asked = DecisionAnswer.Asked(place.Markdown, place.Marker);
        }
        else if (last?.Written is not { } written)
        {
            return Of(VerdictOfferKind.DecidedHere);
        }
        else
        {
            string paragraph = place.Paragraph;
            int from = place.Marker.MarkerEnd - place.Marker.MarkerIndex + 1;
            if (VerdictTaken.HashOf(paragraph) != written.Hash || from + written.Asked > paragraph.Length)
            {
                return Of(VerdictOfferKind.Edited);
            }

            if (key is null)
            {
                return Of(VerdictOfferKind.Replace);
            }

            asked = paragraph.Substring(from, written.Asked);
        }

        // Only a question that is still the one Verdict decided gets its answer.
        return !SameQuestion(asked, newest, clean)
            ? Of(VerdictOfferKind.Changed)
            : Of(place.Marker.Open ? VerdictOfferKind.Answer : VerdictOfferKind.Replace, asked);
    }

    // The file's question was cleaned when it was sent; cleaning it again also covers a note that became private since.
    private static bool SameQuestion(string asked, VerdictDecision decision, Func<string, string> clean) =>
        string.Equals(clean(asked), clean(decision.Question), StringComparison.Ordinal);

    // The entry for the paragraph of place when it was written from a decision of the group but not recorded: it ends with
    // that request and round. A paragraph that isn't exactly what would be written counts as edited since.
    private static VerdictTakenDecision? Recognized(
        IEnumerable<VerdictDecision> group, VerdictPlace place, string? key, Func<string, string> clean, VerdictNames names, TimeZoneInfo zone)
    {
        if (place.Marker.Open || place.Marker.Token is not string token)
        {
            return null;
        }

        string paragraph = place.Paragraph;
        int from = place.Marker.MarkerEnd - place.Marker.MarkerIndex + 1;
        VerdictDecision? decision = group.FirstOrDefault(
            d => paragraph.EndsWith(VerdictDecisionText.Origin(d), StringComparison.Ordinal));
        if (decision is null)
        {
            return null;
        }

        string rest = VerdictDecisionText.Rest(decision, names, zone);
        int end = paragraph.Length - rest.Length;
        if (end <= from || !paragraph.EndsWith(rest, StringComparison.Ordinal))
        {
            return VerdictTakenDecision.For(decision, new VerdictTakenText(token, 1, VerdictTaken.HashOf(string.Empty)));
        }

        // The separator is " " or ": "; a question may end in a colon itself.
        string asked = paragraph[from..end].TrimEnd(' ');
        if (asked.EndsWith(':') && !(key is not null && clean(asked) == clean(decision.Question)))
        {
            asked = asked[..^1];
        }

        return VerdictTakenDecision.For(
            decision, new VerdictTakenText(token, Math.Max(asked.Length, 1), VerdictTaken.HashOf(paragraph)));
    }

    // Requests, keys and what they supersede, joined into groups (a union by path halving, so it is close to linear).
    private void Join(string request, string? other)
    {
        string one = Root(request);
        if (other is not null)
        {
            parents[Root(other)] = one;
        }
    }

    private string Root(string item)
    {
        string at = item;
        while (parents.TryGetValue(at, out string? parent) && parent != at)
        {
            if (parents.TryGetValue(parent, out string? above))
            {
                parents[at] = above;
            }

            at = parent;
        }

        return at;
    }
}
