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
    private readonly Lazy<string> paragraph;

    public VerdictPlace(string note, string markdown, ParsedDecision marker)
        : this(note, markdown, marker, new Lazy<List<(int Start, string Line)>>(() => DecisionParser.Lines(markdown)))
    {
    }

    private VerdictPlace(string note, string markdown, ParsedDecision marker, Lazy<List<(int Start, string Line)>> lines)
    {
        Note = note;
        Markdown = markdown;
        Marker = marker;
        paragraph = new Lazy<string>(() => DecisionAnswer.Paragraph(markdown, marker, lines.Value));
    }

    /// <summary>Every marker of the note, in its order; the note is parsed and split into lines once for all.</summary>
    public static List<VerdictPlace> All(string note, string markdown)
    {
        Lazy<List<(int Start, string Line)>> lines = new(() => DecisionParser.Lines(markdown));
        return DecisionParser.Markers(markdown).Select(m => new VerdictPlace(note, markdown, m, lines)).ToList();
    }

    /// <summary>Returns only the type name: the text is raw note text.</summary>
    public override string ToString() => nameof(VerdictPlace);

    /// <summary>The note's full name.</summary>
    public string Note { get; }

    /// <summary>The note's text with <c>\n</c> line ends.</summary>
    public string Markdown { get; }

    public ParsedDecision Marker { get; }

    /// <summary>The marker's paragraph as it stands there.</summary>
    public string Paragraph => paragraph.Value;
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
/// only the newest, and only while it was neither taken nor dismissed and doesn't say the same as the one taken. A
/// decision that names a question Context doesn't have counts for nothing, and one chain never joins two questions: a
/// decision belongs to the question it names itself, and one that names none to the question of its chain. Reads only.
/// </summary>
internal sealed class VerdictArrivals
{
    /// <summary>The plain note that gets the decisions which started in Verdict.</summary>
    public const string NoteName = "Decisions";

    private readonly IReadOnlyList<VerdictTakenDecision> taken;
    private readonly Dictionary<string, string> parents = new(StringComparer.Ordinal);
    private readonly ILookup<string, VerdictDecision> groups;
    private readonly ILookup<string, VerdictTakenDecision> takenGroups;

    // The key of each group that has one, by the group's root.
    private readonly Dictionary<string, string> keys = new(StringComparer.Ordinal);

    /// <summary>
    /// Groups <paramref name="decisions"/> with what was <paramref name="taken"/>. <paramref name="inContext"/> says
    /// whether a key is a question of Context: one in a note, or ever sent to Verdict from here.
    /// </summary>
    public VerdictArrivals(
        IReadOnlyList<VerdictDecision> decisions, IReadOnlyList<VerdictTakenDecision> taken, Func<string, bool> inContext)
    {
        this.taken = taken;

        // A key in the record was one of Context when it was written there.
        HashSet<string> known = taken.SelectMany(t => new[] { t.Key, t.Written?.Token }).OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
        known.UnionWith(decisions.Select(d => d.Key).OfType<string>().Distinct(StringComparer.Ordinal)
            .Where(k => !known.Contains(k) && inContext(k)).ToList());
        List<VerdictDecision> usable = decisions.Where(d => d.Key is null || known.Contains(d.Key)).ToList();
        Unknown = decisions.Count - usable.Count;

        Group(usable.Select(d => (d.Request, d.Key, d.Supersedes))
            .Concat(taken.Select(t => (t.Request, t.Key, t.Supersedes))));
        groups = usable.ToLookup(d => Root(Node(d.Request, d.Key)), StringComparer.Ordinal);
        takenGroups = taken.ToLookup(t => Root(Node(t.Request, t.Key)), StringComparer.Ordinal);
    }

    /// <summary>How many decisions name a question that Context doesn't have; none of them is used.</summary>
    public int Unknown { get; }

    /// <summary>
    /// The offers, newest decision first. <paramref name="find"/> gives the markers of a full token in the plain notes
    /// (more than one only when another folder's note has the same token), <paramref name="decisionsNote"/> the places
    /// of the decisions note's markers, and <paramref name="clean"/> a question as it is sent.
    /// </summary>
    public IReadOnlyList<VerdictOffer> Offers(
        Func<string, IReadOnlyList<VerdictPlace>> find,
        Func<IReadOnlyList<VerdictPlace>> decisionsNote,
        Func<string, string> clean,
        VerdictNames names,
        TimeZoneInfo zone)
    {
        List<VerdictOffer> offers = [];
        foreach (IGrouping<string, VerdictDecision> group in groups)
        {
            VerdictDecision newest = Newest(group);
            List<VerdictTakenDecision> known = takenGroups[group.Key].ToList();
            if (known.Exists(t => t.Is(newest) || t.DecidedAt >= newest.DecidedAt))
            {
                continue;
            }

            // What was written elsewhere, by a decision without a key in the same chain, isn't this question's answer.
            string? key = keys.GetValueOrDefault(group.Key);
            VerdictTakenDecision? last = known.FindLast(t => t.Written is { } text && (key is null || text.Token == key));
            Lazy<List<(string Origin, VerdictDecision Decision)>> origins = new(
                () => group.Select(d => (VerdictDecisionText.Origin(d), d)).ToList());
            VerdictPlace? place = null;
            if (last?.Written is { } written)
            {
                IReadOnlyList<VerdictPlace> places = find(written.Token);
                place = places.FirstOrDefault(p => VerdictTaken.HashOf(p.Paragraph) == written.Hash);
                if (place is null && places.Count > 0)
                {
                    // A later decision may have been written there without a record; else the paragraph was edited.
                    place = places[0];
                    if (Recognized(origins.Value, place, key, clean, names, zone) is { } later
                        && (later.Request != last.Request || later.Round != last.Round))
                    {
                        last = later;
                    }
                }
            }
            else if (key is not null)
            {
                IReadOnlyList<VerdictPlace> places = find(key);
                place = places.FirstOrDefault(p => p.Marker.Open
                    && SameQuestion(DecisionAnswer.Asked(p.Markdown, p.Marker), newest, clean)) ?? places.FirstOrDefault();
                last = place is null ? null : Recognized(origins.Value, place, key, clean, names, zone);
            }
            else
            {
                foreach (VerdictPlace entry in decisionsNote())
                {
                    if (Recognized(origins.Value, entry, null, clean, names, zone) is { } found)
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
    public IReadOnlyList<VerdictTakenDecision> With(VerdictDecision decision, VerdictTakenText? written)
    {
        string group = Root(Node(decision.Request, decision.Key));
        return
        [
            .. taken.Where(t => Root(Node(t.Request, t.Key)) != group || (written is null && t.Written is not null)),
            VerdictTakenDecision.For(decision, written),
        ];
    }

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
        List<(string Origin, VerdictDecision Decision)> origins,
        VerdictPlace place,
        string? key,
        Func<string, string> clean,
        VerdictNames names,
        TimeZoneInfo zone)
    {
        if (place.Marker.Open || place.Marker.Token is not string token)
        {
            return null;
        }

        string paragraph = place.Paragraph;
        int from = place.Marker.MarkerEnd - place.Marker.MarkerIndex + 1;
        VerdictDecision? decision = origins.Find(o => paragraph.EndsWith(o.Origin, StringComparison.Ordinal)).Decision;
        if (decision is null)
        {
            return null;
        }

        string rest = VerdictDecisionText.Rest(decision, names, zone);
        int end = paragraph.Length - rest.Length;
        VerdictTakenDecision edited = VerdictTakenDecision.For(
            decision, new VerdictTakenText(token, 1, VerdictTaken.HashOf(string.Empty)));
        if (end <= from || !paragraph.EndsWith(rest, StringComparison.Ordinal))
        {
            return edited;
        }

        string asked;
        if (key is null)
        {
            // The question is Verdict's own there.
            asked = VerdictDecisionText.Question(decision);
            if (paragraph[from..end] != asked + DecisionAnswer.Separator(asked))
            {
                return edited;
            }
        }
        else
        {
            // The separator is " " or ": "; a question may end in a colon itself.
            asked = paragraph[from..end].TrimEnd(' ');
            if (asked.EndsWith(':') && clean(asked) != clean(decision.Question))
            {
                asked = asked[..^1];
            }
        }

        return VerdictTakenDecision.For(
            decision, new VerdictTakenText(token, Math.Max(asked.Length, 1), VerdictTaken.HashOf(paragraph)));
    }

    // What is grouped: a question with everything that names it, or a request's rounds that name none. A key can't be
    // mistaken for a request, as neither has a space.
    private static string Node(string request, string? key) => key is null ? "request " + request : "key " + key;

    // Joins the rounds of each request, then what each supersedes. A decision without a key goes first, so that it stays
    // with the one it supersedes when a later one names another question. The order of the files changes nothing.
    private void Group(IEnumerable<(string Request, string? Key, string? Supersedes)> decisions)
    {
        List<(string Request, string? Key, string? Supersedes)> all = decisions
            .Distinct()
            .OrderBy(d => d.Key is not null)
            .ThenBy(d => d.Request, StringComparer.Ordinal)
            .ThenBy(d => d.Key, StringComparer.Ordinal)
            .ThenBy(d => d.Supersedes, StringComparer.Ordinal)
            .ToList();
        foreach (string key in all.Select(d => d.Key).OfType<string>())
        {
            keys[Node(string.Empty, key)] = key;
        }

        Dictionary<string, List<string>> nodes = all.GroupBy(d => d.Request, StringComparer.Ordinal).ToDictionary(
            r => r.Key,
            r => r.Select(d => Node(d.Request, d.Key)).Distinct(StringComparer.Ordinal).ToList(),
            StringComparer.Ordinal);
        foreach (List<string> rounds in nodes.Values)
        {
            rounds.ForEach(n => Join(rounds[0], n));
        }

        foreach ((string request, string? key, string? supersedes) in all.Where(d => d.Supersedes is not null))
        {
            foreach (string earlier in nodes.GetValueOrDefault(supersedes!) ?? [Node(supersedes!, null)])
            {
                Join(Node(request, key), earlier);
            }
        }
    }

    // Makes one group of two, unless each has a key: no chain makes two questions one. A union by path halving, so it is
    // close to linear.
    private void Join(string item, string other)
    {
        (string one, string two) = (Root(item), Root(other));
        if (one == two || (keys.ContainsKey(one) && keys.ContainsKey(two)))
        {
            return;
        }

        parents[two] = one;
        if (keys.TryGetValue(two, out string? key))
        {
            keys[one] = key;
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
