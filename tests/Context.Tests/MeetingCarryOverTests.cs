namespace Context.Tests;

// 245: the agenda carry-over's pure steps (previous note, open points, section text).
public sealed class MeetingCarryOverTests : IDisposable
{
    private readonly string parent;
    private readonly string root;

    public MeetingCarryOverTests()
    {
        parent = Path.Combine(Path.GetTempPath(), "context-carryover-" + Guid.NewGuid().ToString("N"));
        root = Path.Combine(parent, "Context");
        Directory.CreateDirectory(parent);
    }

    public void Dispose()
    {
        if (Directory.Exists(parent))
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    private void WriteNote(string name, string text)
    {
        string path = Path.Combine([root, .. name.Split('/')]) + ".md";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    // AC-2: the latest earlier yyyy-MM-dd subpage; later, equal and other names are ignored.
    [Fact]
    public void Previous_LatestEarlierDateSubpage()
    {
        WriteNote("Meetings", "# Meetings\n");
        WriteNote("Meetings/Weekly", "# Weekly\n");
        foreach (string title in new[] { "2026-11-05", "2026-11-12", "2026-11-26", "2026-11-19", "Agenda", "2026-13-01", "2026-11-18 x" })
        {
            WriteNote("Meetings/Weekly/" + title, "x");
        }

        WriteNote("Meetings/Other", "# Other\n");
        WriteNote("Meetings/Other/2026-11-18", "x");

        NoteInfo? previous = MeetingCarryOver.Previous(new NoteStore(root), "Meetings/weekly", new DateOnly(2026, 11, 19));

        Assert.NotNull(previous);
        Assert.Equal("Meetings/Weekly/2026-11-12", previous.Name);
    }

    // AC-2: no earlier dated subpage, or no page at all: null.
    [Fact]
    public void Previous_NoneEarlier_Null()
    {
        WriteNote("Meetings", "# Meetings\n");
        WriteNote("Meetings/Weekly", "# Weekly\n");
        WriteNote("Meetings/Weekly/2026-11-26", "x");
        WriteNote("Meetings/Weekly/Agenda", "x");

        NoteStore notes = new NoteStore(root);
        Assert.Null(MeetingCarryOver.Previous(notes, "Meetings/Weekly", new DateOnly(2026, 11, 19)));
        Assert.Null(MeetingCarryOver.Previous(notes, "Meetings/Missing", new DateOnly(2026, 11, 19)));
    }

    // AC-1: open todos only, done ones left out.
    [Fact]
    public void Extract_OpenTodosOnly()
    {
        Assert.Equal(["- LATER Send budget"], MeetingCarryOver.Extract("# 2026-11-12\n\n- LATER Send budget\n- DONE Done thing\n"));
    }

    // AC-3: an Open points section (any level, any case) without its heading, up to the next same or higher heading;
    // a deeper heading is copied, fenced headings don't count, a todo inside appears once.
    [Fact]
    public void Extract_OpenPointsSection()
    {
        string markdown = string.Join(
            "\n",
            "# Note",
            "- LATER before",
            "### open POINTS ##",
            "",
            "Budget question",
            "#### Detail",
            "- LATER inside todo",
            "```",
            "## not a heading",
            "```",
            "after fence",
            "",
            "## Next",
            "plain text",
            "- LATER after");

        Assert.Equal(
            [
                "- LATER before",
                "Budget question",
                "#### Detail",
                "- LATER inside todo",
                "```",
                "## not a heading",
                "```",
                "after fence",
                "- LATER after",
            ],
            MeetingCarryOver.Extract(markdown));
    }

    // AC-3: a section runs to the end; a same-level heading ends it; a heading inside a fence doesn't start one.
    [Fact]
    public void Extract_SectionEndsAndFencedHeadingIgnored()
    {
        string markdown = "```\n## Open points\nfenced\n```\n## Open points\none\n## Other\nskip\n# Open Points\n\ntwo\n\n";

        Assert.Equal(["one", "two"], MeetingCarryOver.Extract(markdown));
    }

    // AC-4: fenced todos outside a section are skipped, indented todos are trimmed, CRLF gives \n-only lines.
    [Fact]
    public void Extract_FencesIndentAndCrlf()
    {
        string markdown = "# N\r\n```\r\n- LATER fenced\r\n```\r\n  \t- LATER indented\r\n## Open points\r\nkept\r\n";

        IReadOnlyList<string> lines = MeetingCarryOver.Extract(markdown);

        Assert.Equal(["- LATER indented", "kept"], lines);
        Assert.DoesNotContain(lines, l => l.Contains('\r', StringComparison.Ordinal));
    }

    // AC-5: nothing open gives no lines.
    [Fact]
    public void Extract_NothingOpen_Empty()
    {
        Assert.Empty(MeetingCarryOver.Extract("# N\n- DONE done\ntext\n## Open points\n\n## Next\n"));
    }

    // 329 AC-4: open "LATER" checkboxes and open "GLATER" todos are both carried, in line order, each once; done ones of
    // either kind are not; an open-points todo stays once.
    [Fact]
    public void Extract_CheckboxesAndTodos_InLineOrder()
    {
        string markdown = "# N\n  - GLATER todo one\n- LATER box one\n- GDONE done todo\n- DONE done box\n"
            + "* LATER box two\n```\n- GLATER fenced\n```\n## Open points\n- GLATER inside\n- LATER also\n";

        Assert.Equal(
            ["- GLATER todo one", "- LATER box one", "* LATER box two", "- GLATER inside", "- LATER also"],
            MeetingCarryOver.Extract(markdown));
        Assert.Empty(MeetingCarryOver.Extract("- GDONE a\n- DONE b\n- LATER \n- GLATERx c\n"));
    }

    // AC-1: the section text with a link to the previous note.
    [Fact]
    public void Section_LinksPreviousNote()
    {
        Assert.Equal(
            "\n## From last time\n\nFrom [[Meetings/Weekly/2026-11-12]]:\n\n- LATER a\nb\n",
            MeetingCarryOver.Section("Meetings/Weekly/2026-11-12", ["- LATER a", "b"]));
    }

    // AC-9: a name a link can't carry is written as plain text.
    [Theory]
    [InlineData("Meetings/C# sync/2026-11-12")]
    [InlineData("Meetings/a `b/2026-11-12")]
    public void Section_UnlinkableName_PlainText(string name)
    {
        string text = MeetingCarryOver.Section(name, ["x"]);

        Assert.Equal($"\n## From last time\n\nFrom {name}:\n\nx\n", text);
        Assert.DoesNotContain("[[", text, StringComparison.Ordinal);
    }

    // 957 AC-2: a name with [ or ] is linked in the escaped form, which parses back to that name.
    [Theory]
    [InlineData("Meetings/a [b/2026-11-12", "From [[Meetings/a \\[b/2026-11-12]]:")]
    [InlineData("Meetings/a ]b/2026-11-12", "From [[Meetings/a \\]b/2026-11-12]]:")]
    [InlineData("Plan [draft]", "From [[Plan \\[draft\\]]]:")]
    public void Section_BracketName_EscapedLink(string name, string line)
    {
        string text = MeetingCarryOver.Section(name, ["x"]);

        Assert.Equal($"\n## From last time\n\n{line}\n\nx\n", text);
        Assert.Equal([name], NoteLinkParser.Parse(text));
    }

    // AC-10: at most 200 lines, then a line with the rest's count.
    [Fact]
    public void Section_OverMaxLines_Cut()
    {
        string[] points = Enumerable.Range(1, 201).Select(i => $"- LATER p{i}").ToArray();

        string[] lines = MeetingCarryOver.Section("P", MeetingCarryOver.Extract(string.Join("\n", points))).Split('\n');

        Assert.Equal(MeetingCarryOver.MaxLines, lines.Count(l => l.StartsWith("- LATER p", StringComparison.Ordinal)));
        Assert.Equal("- LATER p200", lines[^4]);
        Assert.Equal(string.Empty, lines[^3]);
        Assert.Equal("_… and 1 more in the previous note._", lines[^2]);
        Assert.Equal(string.Empty, lines[^1]);
        Assert.DoesNotContain(lines, l => l.StartsWith("- …", StringComparison.Ordinal));
    }

    // 955 AC-1, AC-6: 201 plain lines give exactly the 200 lines, a blank line and the italic overflow paragraph.
    [Fact]
    public void Section_OverMaxLines_ExactBytes()
    {
        string[] points = Enumerable.Range(1, 201).Select(i => $"p{i}").ToArray();

        string section = MeetingCarryOver.Section("P", points);

        string expected = "\n## From last time\n\nFrom [[P]]:\n\n"
            + string.Concat(Enumerable.Range(1, 200).Select(i => $"p{i}\n"))
            + "\n_… and 1 more in the previous note._\n";
        Assert.Equal(expected, section);
        Assert.DoesNotContain(section.Split('\n'), l => l.StartsWith("- …", StringComparison.Ordinal));
    }

    // AC-10: exactly 200 lines get no extra line.
    [Fact]
    public void Section_AtMaxLines_NoExtraLine()
    {
        string[] points = Enumerable.Range(1, 200).Select(i => $"p{i}").ToArray();

        string section = MeetingCarryOver.Section("P", points);

        string expected = "\n## From last time\n\nFrom [[P]]:\n\n" + string.Concat(points.Select(p => p + "\n"));
        Assert.Equal(expected, section);
        Assert.DoesNotContain("more", section, StringComparison.Ordinal);
        Assert.EndsWith("p200\n", section, StringComparison.Ordinal);
    }

    // 330 AC-2: "[>]" lines come over as "- LATER " plus the text after the marker as written, in line order with the
    // open todos, checkboxes and open points; done lines do not. The indented "[>]" line is in "- GLATER todo"'s block
    // (685), so it keeps its outdented indent.
    [Fact]
    public void Extract_CarriedLines_AsOpenCheckboxes_InLineOrder()
    {
        string markdown = "# N\n- GLATER todo\n  * [>] carried  `code`  due:2026-01-01\n- DONE done box\n- GDONE done todo\n"
            + "- LATER box\n+ [>] second\n```\n- [>] fenced\n```\n## Open points\n- open point\n## Next\n- [>] last\n";

        Assert.Equal(
            ["- GLATER todo", "  - LATER carried  `code`  due:2026-01-01", "- LATER box", "- LATER second", "- open point", "- LATER last"],
            MeetingCarryOver.Extract(markdown));
    }

    // 330 AC-3: a "[>]" line inside an Open points section appears once, as an open checkbox.
    [Fact]
    public void Extract_CarriedLineInOpenPoints_Once()
    {
        string markdown = "## Open points\n- plain\n- [>] carried\r\n- LATER box\n";

        Assert.Equal(["- plain", "- LATER carried", "- LATER box"], MeetingCarryOver.Extract(markdown));
    }

    // 685 AC-7: an open todo comes with its block, outdented and in order; a done todo and its block do not.
    [Fact]
    public void Extract_OpenTodo_WithItsBlock()
    {
        Assert.Equal(
            ["- LATER a", "  - b", "    - c"],
            MeetingCarryOver.Extract("- LATER a\n  - b\n    - c\n- DONE d\n  - e\n"));
        Assert.Equal(
            ["- GLATER x", "  - y"],
            MeetingCarryOver.Extract("# N\n  - GLATER x\r\n    - y\r\n  - after\n"));
    }

    // 685 AC-7: inner blank lines stay, trailing ones and the lines after the block (a fence ends it) do not; a tab that
    // doesn't start with the todo's indent stays as written.
    [Fact]
    public void Extract_Block_EndsAtIndentOrFence()
    {
        Assert.Equal(
            ["- LATER x", "  - y", "\t- z", "", "  - w"],
            MeetingCarryOver.Extract("  - LATER x\n    - y\n\t- z\n\n    - w\n\n  - out\n"));
        Assert.Equal(
            ["- LATER x", "  - y"],
            MeetingCarryOver.Extract("- LATER x\n  - y\n  ```\n  - fenced\n  ```\n"));
    }

    // 685 AC-7: a line in a copied block appears once: a nested todo is not copied again, and a "[>]" line inside the
    // block is "<outdented indent>- LATER <text>".
    [Fact]
    public void Extract_NestedTodosInBlock_Once()
    {
        Assert.Equal(
            ["- GLATER a", "  - LATER b", "    - GNOW c", "  - LATER carried"],
            MeetingCarryOver.Extract("- GLATER a\n  - LATER b\n    - GNOW c\n  * [>] carried\n"));
    }

    // 685 AC-7: lines in an Open points section stay exactly as written (a todo's block too); ExtractGroups puts a
    // todo and its block in one group, every other line in its own.
    [Fact]
    public void ExtractGroups_OpenPoints_AsWritten_TodoWithBlockGrouped()
    {
        string markdown = "## Open points\n- plain\n  - LATER a\n      - b\n- [>] carried\n    - c\n## Next\n- LATER d\n  - e\n";

        IReadOnlyList<IReadOnlyList<string>> groups = MeetingCarryOver.ExtractGroups(markdown);

        Assert.Equal(
            ["- plain", "  - LATER a|      - b", "- LATER carried|    - c", "- LATER d|  - e"],
            groups.Select(g => string.Join('|', g)));
    }

    // 685 AC-7: the 200-line cap counts child lines, so "… and <k> more" counts them too.
    [Fact]
    public void Section_CapCountsChildLines()
    {
        string markdown = string.Concat(Enumerable.Range(1, 101).Select(i => $"- LATER t{i}\n  - c{i}\n"));

        IReadOnlyList<string> lines = MeetingCarryOver.Extract(markdown);
        string section = MeetingCarryOver.Section("P", lines);

        Assert.Equal(202, lines.Count);
        Assert.EndsWith("\n\n_… and 2 more in the previous note._\n", section, StringComparison.Ordinal);
        Assert.DoesNotContain(section.Split('\n'), l => l.StartsWith("- …", StringComparison.Ordinal));
    }
}
