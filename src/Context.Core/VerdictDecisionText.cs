using System.Globalization;
using System.Text;

namespace Context;

/// <summary>
/// The paragraph a decision from Verdict becomes in a note (job 1138, docs/verdict.md):
/// <c>!d ab12-42 &lt;question&gt; &lt;answer&gt;. Decided by Ana (because cheap to run), Ben on 2026-12-30. Verdict
/// request Zk3x_9aQ, round 2.</c>, always one line. Only a question of a note stays as the note has it; every text of
/// Verdict goes through <see cref="Inert"/>, so it creates no tag, person, link, marker, URL or formatting.
/// </summary>
internal static class VerdictDecisionText
{
    /// <summary>The most characters of the answer, and of another option a decider chose; then <c>…</c>.</summary>
    public const int MaxAnswerLength = 500;

    /// <summary>The most characters of a question that started in Verdict; then <c>…</c>.</summary>
    public const int MaxQuestionLength = 500;

    /// <summary>The most characters of a decider's reason; then <c>…</c>.</summary>
    public const int MaxReasonLength = 200;

    /// <summary>The most characters of a person's name; then <c>…</c>.</summary>
    public const int MaxNameLength = 100;

    /// <summary>The most deciders written; the others are counted.</summary>
    public const int MaxDeciders = 20;

    // The longest name of an HTML entity (&CounterClockwiseContourIntegral;) and a little more.
    private const int MaxEntityLength = 40;

    private const string Cutoff = "…";
    private const string ZeroWidthJoiner = "\u200D";
    private const string PlainWord = "word";

    /// <summary>The file's question as it is shown, and written when it started in Verdict: inert and cut.</summary>
    public static string Question(VerdictDecision decision) => Cut(Inert(decision.Question), MaxQuestionLength);

    /// <summary>The decided option as it is shown and written: inert and cut.</summary>
    public static string Answer(VerdictDecision decision) => Cut(Inert(decision.Answer), MaxAnswerLength);

    /// <summary>
    /// The whole paragraph under the number <paramref name="token"/>: <paramref name="asked"/> is the question as the note
    /// has it, or <c>null</c> to write Verdict's own. The day is the decision's in <paramref name="zone"/>.
    /// </summary>
    public static string Paragraph(
        string token, string? asked, VerdictDecision decision, VerdictNames names, TimeZoneInfo zone) =>
        Paragraph(token, asked, decision, names, zone, text => text);

    /// <summary>
    /// <see cref="Paragraph(string, string?, VerdictDecision, VerdictNames, TimeZoneInfo)"/> with a plain word in place of
    /// each text of Verdict, for <see cref="CreatesNothing"/>.
    /// </summary>
    public static string PlainParagraph(
        string token, string? asked, VerdictDecision decision, VerdictNames names, TimeZoneInfo zone) =>
        Paragraph(token, asked, decision, names, zone, _ => PlainWord);

    private static string Paragraph(
        string token, string? asked, VerdictDecision decision, VerdictNames names, TimeZoneInfo zone, Func<string, string> text)
    {
        string question = asked ?? text(Question(decision));
        return $"{DecisionParser.Marker} {token} {question}{DecisionAnswer.Separator(question)}{Rest(decision, names, zone, text)}";
    }

    /// <summary>Everything after the question and its separator.</summary>
    public static string Rest(VerdictDecision decision, VerdictNames names, TimeZoneInfo zone) =>
        Rest(decision, names, zone, text => text);

    private static string Rest(VerdictDecision decision, VerdictNames names, TimeZoneInfo zone, Func<string, string> text)
    {
        List<string> people = decision.Deciders.Take(MaxDeciders).Select(d => Person(decision, d, names, text)).ToList();
        int more = decision.Deciders.Count - people.Count;
        string day = TimeZoneInfo.ConvertTime(decision.DecidedAt, zone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return $"{text(Answer(decision))}. Decided by {string.Join(", ", people)}"
            + (more > 0 ? $" and {more.ToString(CultureInfo.InvariantCulture)} more" : string.Empty)
            + $" on {day}.{Origin(decision, text)}";
    }

    /// <summary>The end of the paragraph, which names the request and, from the second one, the round.</summary>
    public static string Origin(VerdictDecision decision) => Origin(decision, text => text);

    private static string Origin(VerdictDecision decision, Func<string, string> text) =>
        $" Verdict request {text(Inert(decision.Request))}"
        + (decision.Round > 1 ? $", round {decision.Round.ToString(CultureInfo.InvariantCulture)}" : string.Empty)
        + ".";

    // "Ana", "Ana (because cheap)", "Ana (for Postgres, because known)" or "Ana (no verdict)".
    private static string Person(VerdictDecision decision, VerdictDecider decider, VerdictNames names, Func<string, string> text)
    {
        string name = text(NoCommas(NoBrackets(Cut(names.Of(decider.Id, decision.Asker, decision.Key is not null), MaxNameLength))));
        if (decider.Option is not string option)
        {
            return $"{name} (no verdict)";
        }

        List<string> said = [];
        if (!string.Equals(option, decision.Answer, StringComparison.Ordinal))
        {
            said.Add("for " + text(NoBrackets(Cut(Inert(option), MaxAnswerLength))));
        }

        string reason = NoBrackets(Cut(Inert(decider.Reason ?? string.Empty), MaxReasonLength));
        if (reason.Length > 0)
        {
            said.Add("because " + text(reason));
        }

        return said.Count == 0 ? name : $"{name} ({string.Join(", ", said)})";
    }

    // Within one decider's entry only its own brackets are round, so no text can end it and look like the next person's.
    private static string NoBrackets(string inert) => inert.Replace('(', '‹').Replace(')', '›');

    // A comma parts the deciders, so a name has none: "x, Ben" would read as two people.
    private static string NoCommas(string name) => name.Replace(',', '‚');

    /// <summary>
    /// <paramref name="text"/> as one line that means nothing to Markdown or to the app's own parsers: control and
    /// invisible characters become <see cref="SafeText.Placeholder"/>, and each character that could start or join a tag,
    /// person, link, reference, attribute, URL, HTML or formatting becomes one that looks alike. An underscore inside a
    /// word, a colon before a space and a time (<c>10:30</c>) stay. Linear, and a second time changes nothing.
    /// </summary>
    public static string Inert(string text)
    {
        string line = TagParser.CollapseWhitespace(
            SafeText.Clean(text.Replace(ZeroWidthJoiner, string.Empty, StringComparison.Ordinal)));
        StringBuilder inert = new(line.Length);
        for (int i = 0; i < line.Length; i++)
        {
            char before = i > 0 ? line[i - 1] : ' ';
            char after = i + 1 < line.Length ? line[i + 1] : ' ';
            inert.Append(line[i] switch
            {
                '#' => '＃',
                '@' => '＠',
                '[' => '(',
                ']' => ')',
                '`' => '\'',
                '<' => '‹',
                '>' => '›',
                '*' => '∗',
                '~' => '∼',
                '|' => '¦',
                '\\' => '∖',
                '_' when !char.IsAsciiLetterOrDigit(before) || !char.IsAsciiLetterOrDigit(after) => '＿',
                ':' when before == ':' || !(after == ' ' || (char.IsAsciiDigit(before) && char.IsAsciiDigit(after))) => '∶',
                '.' when after != ' ' && EndsInWww(line, i) => '․',
                '&' when IsEntity(line, i) => '＆',
                char c => c,
            });
        }

        return inert.ToString();
    }

    private static bool EndsInWww(string line, int end) =>
        end >= 3 && line.AsSpan(end - 3, 3).Equals("www", StringComparison.OrdinalIgnoreCase);

    // Whether the & at index at starts an HTML entity, such as &lt; (a numeric one has a #, which is replaced anyway).
    private static bool IsEntity(string line, int at)
    {
        int end = at + 1;
        while (end < line.Length && end - at <= MaxEntityLength && char.IsAsciiLetterOrDigit(line[end]))
        {
            end++;
        }

        return end > at + 1 && end < line.Length && line[end] == ';';
    }

    /// <summary>The inert text <paramref name="inert"/>, cut after <paramref name="max"/> characters with <c>…</c>.</summary>
    public static string Cut(string inert, int max) =>
        inert.Length <= max ? inert : Inert(Head(inert, max).TrimEnd() + Cutoff);

    /// <summary>The first <paramref name="length"/> characters of <paramref name="text"/>, never half a surrogate pair.</summary>
    internal static string Head(string text, int length) =>
        text.Length <= length ? text : text[..(char.IsHighSurrogate(text[length - 1]) ? length - 1 : length)];

    /// <summary>
    /// Whether <paramref name="written"/>, a note with Verdict's texts in it, gives the app's parsers exactly what
    /// <paramref name="plain"/> gives them, the same note with a plain word in place of each text: the same private lines,
    /// tags, people, links, todos, topics, attributes, work items, glossary lines, review date, markers and references.
    /// </summary>
    public static bool CreatesNothing(string written, string plain) => Found(written).SequenceEqual(Found(plain), StringComparer.Ordinal);

    // What the parsers find, one string each, without the texts of whole lines: only those may differ.
    private static IEnumerable<string> Found(string markdown)
    {
        string[] lines = markdown.Split('\n');
        IEnumerable<string> Todos(string kind, IReadOnlyList<ParsedNoteTodo> todos) => todos.Select(t =>
            $"{kind} {t.Line} {t.Due:O} {t.Now} {string.Join(' ', t.Children.Select(c => c.Depth))}");

        return
        [
            $"lines {lines.Length}",
            .. Enumerable.Range(0, lines.Length).Where(i => PrivateText.IsPrivateLine(lines[i])).Select(i => $"private {i}"),
            .. TagParser.Parse(markdown).Select(t => "tag " + t),
            .. PersonParser.Parse(markdown).Select(p => "person " + p),
            .. NoteLinkParser.Parse(markdown).Select(l => "link " + l),
            .. Todos("todo", NoteTodoParser.Parse(markdown)),
            .. Todos("box", NoteTodoParser.ParseCheckboxes(markdown)),
            .. Todos("carried", NoteTodoParser.ParseCarried(markdown)),
            .. Todos("done", NoteTodoParser.ParseDone(markdown)),
            .. TopicParser.Parse(markdown).Select(t => $"topic {t.Line} {t.Person}"),
            .. AttributeParser.Parse(markdown).Select(a => $"attribute {a.Key} {a.Value}"),
            .. WorkItemParser.Parse(markdown).Select(w => $"item {w}"),
            .. GlossaryParser.Parse(markdown).Select(g => $"term {g.Line} {g.Term}"),
            ReviewDateParser.Parse(markdown) is { } review ? $"review {review.Line} {review.Due:O}" : "no review",
            .. DecisionParser.Markers(markdown).Select(d => $"marker {d.Line} {d.Open} {d.Token}"),
            .. DecisionParser.References(markdown).Select(r => $"reference {r.Text}"),
        ];
    }
}
