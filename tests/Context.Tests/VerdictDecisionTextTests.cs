using System.Text.Json;
using System.Text.RegularExpressions;

namespace Context.Tests;

// 1138 AC-2, AC-10, AC-16: the paragraph a decision of Verdict becomes, its limits, and that Verdict's texts create
// nothing in the note.
public sealed class VerdictDecisionTextTests : IDisposable
{
    private const string Before = "# Plan\n\n- [ ] ring @[Bo] #work\n\n?d ab12-42 Which one, see [[Costs]]?\n\n- Red\n- Blue\n\nend #!d7\n";

    private static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(1), "test", "test");

    // Every text form that means something to a parser or to Markdown.
    private static readonly string[] Markers =
    [
        "#private", "#tag", "#[a b]", "@[x]", "@bo", "[[x]]", "[[x|y]]", "!d", "?d ab12-1 x", "#!d1", "#!dab12-1", "- [ ] todo", "- [x] done",
        "[ ] todo", "TODO x", "+ topic", "a:: b", "review:: 2026-12-31", "#1234", "AB#1234", "https://a.de/x", "http:x", "www.a.de", "WWW.A.DE",
        "mailto:a@b.de", "a@b.de", "![x](y)", "[x](y)", "[x]: y", "<b>x</b>", "<!-- x", "`x`", "```", "~~~", "~~x~~", "*x*", "**x**", "_x_", "__a__",
        "a_b_c", "\\*x", "&lt;b&gt;", "&amp", "a\nb", "a\r\n!d b", "a\u2028b", "a\u0085b", "\u202Ex", "a\u200Db", "a\u0000b", "\uD83D", "| a | b |",
        "====", "due:2026-12-31", "!2026-12-31", "x :: y", "a::b", "http:", "10:30", ":", "::", "((x))", "==x==", "$x$",
    ];

    private readonly string verdict = Directory.CreateTempSubdirectory("context-verdict-").FullName;

    public void Dispose() => Directory.Delete(verdict, recursive: true);

    // AC-2: the paragraph with a reason, another option, no verdict, the day in the app's zone and the round.
    [Fact]
    public void Paragraph_WholeText()
    {
        VerdictDecision decision = Decision(VerdictFiles.Decision(
            "Zk3x_9aQ", answer: "SQLite", round: 2, at: "2026-12-29T23:30:00Z", deciders: ["Ana", "Ben", "Cem", "Dee"],
            verdicts: [VerdictFiles.Given("Ana", "a", "cheap to run"), VerdictFiles.Given("Ben"), VerdictFiles.Given("Cem", "b", "known")]));

        Assert.Equal(
            "!d ab12-42 Which one? SQLite. Decided by Ana (because cheap to run), Ben, Cem (for Blue, because known), Dee (no verdict)"
                + " on 2026-12-30. Verdict request Zk3x_9aQ, round 2.",
            VerdictDecisionText.Paragraph("ab12-42", null, decision, Names, Zone));
        Assert.StartsWith(
            "!d ab12-42 Colour: SQLite. Decided by", VerdictDecisionText.Paragraph("ab12-42", "Colour", decision, Names, Zone),
            StringComparison.Ordinal);
    }

    // No name, reason or option can end its entry and look like the next decider.
    [Fact]
    public void Paragraph_NoSecondDeciderFromAText()
    {
        VerdictDecision decision = Decision(VerdictFiles.Decision(
            "A", deciders: ["ana", "x), Eve (", "y, Ben"],
            verdicts: [VerdictFiles.Given("ana", "a", "cheap), Ben (because I say so")]));

        Assert.EndsWith(
            "Decided by ana (because cheap›, Ben ‹because I say so), x›‚ Eve ‹ (no verdict), y‚ Ben (no verdict) on 2026-12-30. Verdict request A.",
            VerdictDecisionText.Paragraph("ab12-42", null, decision, Names, Zone), StringComparison.Ordinal);
    }

    // AC-16: 500, 200, 500 characters and 20 deciders are written whole; one more is cut.
    [Fact]
    public void Paragraph_Limits()
    {
        string Text(int length, int people) => VerdictDecisionText.Paragraph("ab12-42", null, Decision(VerdictFiles.Decision(
            "A", key: null, question: new string('q', length), answer: new string('x', length),
            deciders: Enumerable.Range(1, people).Select(i => "p" + i).ToArray(),
            verdicts: [VerdictFiles.Given("p1", "a", new string('r', length - 300))])), Names, Zone);

        string whole = Text(500, 20);
        Assert.Contains($"{new string('q', 500)}: {new string('x', 500)}. Decided by p1 (because {new string('r', 200)}), p2", whole, StringComparison.Ordinal);
        Assert.Contains("p20 (no verdict) on 2026-12-30.", whole, StringComparison.Ordinal);
        string cut = Text(501, 22);
        Assert.Contains($"{new string('q', 500)}…: {new string('x', 500)}…. Decided by p1 (because {new string('r', 200)}…), p2", cut, StringComparison.Ordinal);
        Assert.Contains("p20 (no verdict) and 2 more on 2026-12-30.", cut, StringComparison.Ordinal);
    }

    [Fact]
    public void Cut_NeverHalfACharacter() =>
        Assert.Equal("a…", VerdictDecisionText.Cut("a😀b", 2));

    // Plain writing stays readable.
    [Theory]
    [InlineData("Use snake_case at 10:30, it's 50% off: yes!")]
    [InlineData("R&D (v1.2) costs 5 € / day; ok?")]
    public void Inert_PlainText_Unchanged(string text) => Assert.Equal(text, VerdictDecisionText.Inert(text));

    // AC-10: each form in each of Verdict's texts, at its start, middle and end, leaves the note with what a plain word
    // gives, on one line and without formatting.
    [Fact]
    public void Texts_CreateNothing()
    {
        foreach (string marker in Markers)
        {
            foreach (string text in new[] { marker, $"a {marker} b", $"a{marker}", $"{marker}b" })
            {
                AssertInert(VerdictFiles.Decision(
                    "A", key: null, question: text, answer: text, deciders: [text],
                    verdicts: [VerdictFiles.Given(text, "a", text)]));
                AssertInert(VerdictFiles.Decision("A", answer: text, deciders: ["ana"], verdicts: [VerdictFiles.Given("ana", "b", text)]));
            }
        }
    }

    // AC-10: a form split over two texts that stand next to each other.
    [Fact]
    public void Texts_SplitForms_CreateNothing()
    {
        foreach (string marker in Markers.Where(m => m.Length > 1 && !m.Any(char.IsControl)))
        {
            for (int at = 1; at < marker.Length; at++)
            {
                (string first, string last) = (marker[..at], marker[at..]);
                AssertInert(VerdictFiles.Decision(
                    "A", key: null, question: "a " + first, answer: last + " a " + first, deciders: [last + first],
                    verdicts: [VerdictFiles.Given(last + first, "a", last)]));
            }
        }
    }

    // AC-10: the request ids Verdict allows can look like an attribute, bold text or a URL.
    [Theory]
    [InlineData("a::b")]
    [InlineData("__a__")]
    [InlineData("_a_")]
    [InlineData("www.a.de")]
    [InlineData("http:")]
    [InlineData("a.:::-_")]
    public void RequestIds_CreateNothing(string id) => AssertInert(VerdictFiles.Decision(id));

    // AC-10: an over-long line stays linear work; the test ends at once or not at all.
    [Fact]
    public void Inert_LongTexts_Idempotent()
    {
        foreach (string part in new[] { "&a", "www", "::", "_", "[", "\u202E", "a " })
        {
            string inert = VerdictDecisionText.Inert(string.Concat(Enumerable.Repeat(part, 200_000)));
            Assert.Equal(inert, VerdictDecisionText.Inert(inert));
        }
    }

    // The last guard: a text that would create something after all is found.
    [Theory]
    [InlineData("!d ab12-42 a word", "!d ab12-42 a #tag")]
    [InlineData("!d ab12-42 a word", "!d ab12-42 a @[Bo]")]
    [InlineData("!d ab12-42 a word", "!d ab12-42 a [[x]]")]
    [InlineData("!d ab12-42 a word", "!d ab12-42 a #!d1")]
    [InlineData("!d ab12-42 a word", "!d ab12-42 a\n!d b")]
    [InlineData("!d ab12-42 a word", "!d ab12-42 a #private")]
    public void CreatesNothing_FindsWhatIsNew(string plain, string written)
    {
        Assert.True(VerdictDecisionText.CreatesNothing(plain, plain));
        Assert.False(VerdictDecisionText.CreatesNothing(written, plain));
    }

    private VerdictNames Names => VerdictNames.Read(verdict);

    private static VerdictDecision Decision(Dictionary<string, object?> file)
    {
        string name = (string)file["id"]! + (file["round"] is int and > 1 ? $"@{file["round"]}" : string.Empty);
        (VerdictDecision? decision, VerdictRefusal reason) = VerdictDecision.Parse(JsonSerializer.SerializeToUtf8Bytes(file), name);
        Assert.True(decision is not null, $"{reason}: {JsonSerializer.Serialize(file)}");
        return decision!;
    }

    private void AssertInert(Dictionary<string, object?> file)
    {
        // A lone surrogate can't be written as JSON text; the read refuses such a file.
        if (VerdictDecision.Parse(JsonSerializer.SerializeToUtf8Bytes(file), (string)file["id"]!).Decision is not { } decision)
        {
            return;
        }

        VerdictPlace place = VerdictPlace.All("Plan", Before)[0];
        VerdictOffer offer = decision.Key is null
            ? new VerdictOffer(decision, VerdictOfferKind.New, null, null, null, null)
            : new VerdictOffer(decision, VerdictOfferKind.Answer, "ab12-42", "ab12-42", place, "Which one, see [[Costs]]?");
        VerdictEdit edit = decision.Key is null
            ? VerdictEdit.AppendDecision(Before, null, "ab12-50", decision, Names, Zone)
            : VerdictEdit.ReplaceDecision(offer, Names, Zone);

        Assert.True(edit.Kind == VerdictEditKind.Done, JsonSerializer.Serialize(file));
        Assert.DoesNotContain(edit.Paragraph, c => char.IsControl(c));
        Assert.DoesNotContain(Enumerable.Range(0, edit.Paragraph.Length), i => SafeText.IsInvisible(edit.Paragraph, i));
        string own = edit.Paragraph.Replace("[[Costs]]", "Costs", StringComparison.Ordinal);
        Assert.Equal(Tags("word"), Tags(own));
        Assert.DoesNotMatch(@"[#@`*~<>\[\]\\|]|https?:[/\w]|www\.\w|::|&\w+;", own);
    }

    // The HTML tags of the shared page of a note with this text.
    private static string[] Tags(string text) => Regex.Matches(NoteHtml.Render("Note", text, _ => null, leaveOutPrivate: false).Html, "<[^>]*>")
        .Select(m => m.Value)
        .ToArray();
}
