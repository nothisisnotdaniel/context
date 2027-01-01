using System.Text;

namespace Context.Tests;

// 1181: a graph's own template for daily notes (lookup, filling, the second-template check).
public sealed class DailyNoteTemplateTests : IDisposable
{
    private const string Declaring = "template-for:: daily notes\n";

    private static readonly DateOnly Today = new(2026, 10, 29);
    private static readonly DateTime LocalNow = new(2026, 10, 29, 7, 5, 0, DateTimeKind.Local);
    private static readonly TimeZoneInfo Zone = IcsParserTests.Zone;

    private readonly string parent;
    private readonly string root;
    private DateTime clock = new(2026, 10, 20, 9, 0, 0, DateTimeKind.Utc);

    public DailyNoteTemplateTests()
    {
        parent = Path.Combine(Path.GetTempPath(), "context-dailytemplate-" + Guid.NewGuid().ToString("N"));
        root = Path.Combine(parent, "Context");
        Directory.CreateDirectory(parent);
    }

    public void Dispose()
    {
        if (Directory.Exists(parent))
        {
            foreach (string file in Directory.EnumerateFiles(parent, "*", SearchOption.AllDirectories))
            {
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }
            }

            Directory.Delete(parent, recursive: true);
        }
    }

    private NoteStore Notes() => new(root);

    private TodoStore Todos(string at) => new(at, () => clock = clock.AddMinutes(1));

    private void WriteFile(string relative, string text, string? at = null) =>
        WriteBytes(relative, Encoding.UTF8.GetBytes(text), at);

    private void WriteBytes(string relative, byte[] bytes, string? at = null)
    {
        string path = Path.Combine(at ?? root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }

    private void WriteTemplate(string title, string text, string? at = null) =>
        WriteFile(Path.Combine(NoteTemplates.FolderName, title + ".md"), text, at);

    private DailyNoteText ComposeFor(string? at = null)
    {
        string graph = at ?? root;
        return DailyNote.ComposeFor(new NoteStore(graph), Todos(graph), new CalendarStore(graph, Zone), null, Today, LocalNow);
    }

    private string Standard(string? at = null)
    {
        string graph = at ?? root;
        return DailyNote.Compose(Todos(graph), new CalendarStore(graph, Zone), null, Today);
    }

    private static string Calendar(params string[] events) =>
        "BEGIN:VCALENDAR\r\n" + string.Concat(events) + "END:VCALENDAR\r\n";

    // Two appointments, a bad .ics and due and overdue todos (AC-3's data).
    private void WriteDayData()
    {
        TodoStore todos = Todos(root);
        todos.Add("due today", Today);
        todos.Add("overdue", new DateOnly(2026, 10, 1));
        todos.Add("tomorrow", Today.AddDays(1));
        WriteFile(Path.Combine(CalendarStore.FolderName, "work.ics"), Calendar(
            "BEGIN:VEVENT\r\nSUMMARY:Standup\r\nDTSTART:20261029T090000\r\nDTEND:20261029T093000\r\nEND:VEVENT\r\n",
            "BEGIN:VEVENT\r\nSUMMARY:Review\r\nDTSTART:20261029T140000\r\nDTEND:20261029T150000\r\nEND:VEVENT\r\n"));
        WriteFile(Path.Combine(CalendarStore.FolderName, "bad.ics"), "not a calendar");
    }

    [Theory]
    [InlineData("template-for:: daily notes\n", true)]
    [InlineData("# T\nTemplate-For::   Daily   Notes  \n", true)]
    [InlineData("template-for:: meetings\n", false)]
    [InlineData("  template-for:: daily notes\n", false)]
    [InlineData("```\ntemplate-for:: daily notes\n```\n", false)]
    [InlineData("- template-for:: daily notes\n", false)]
    [InlineData("nothing here\n", false)]
    public void Declares_ReadsTheAttributeLineOutsideFences(string text, bool declares)
    {
        Assert.Equal(declares, DailyNoteTemplate.Declares(text));
    }

    // AC-7: no template-for line anywhere and every template readable: no template and no message.
    [Fact]
    public void Find_NoDeclaringTemplate_None()
    {
        WriteTemplate("meeting", "# Meeting\n");

        DailyTemplateLookup lookup = DailyNoteTemplate.Find(Notes());

        Assert.Equal(DailyTemplateKind.None, lookup.Kind);
        Assert.Empty(lookup.Names);
    }

    // AC-1: the one declaring template is found with its text.
    [Fact]
    public void Find_OneDeclaring_Found()
    {
        WriteTemplate("meeting", "# Meeting\n");
        WriteTemplate("Day", "# {{date}}\n" + Declaring);

        DailyTemplateLookup lookup = DailyNoteTemplate.Find(Notes());

        Assert.Equal(DailyTemplateKind.Found, lookup.Kind);
        Assert.Equal("Day", lookup.Name);
        Assert.Equal("# {{date}}\n" + Declaring, lookup.Text);
    }

    // AC-4, AC-7: two or three declaring templates are all named, in List() order.
    [Fact]
    public void Find_SeveralDeclaring_NamesAllInListOrder()
    {
        WriteTemplate("b", Declaring);
        WriteTemplate("A", Declaring);
        WriteTemplate("c", Declaring);

        DailyTemplateLookup lookup = DailyNoteTemplate.Find(Notes());

        Assert.Equal(DailyTemplateKind.Several, lookup.Kind);
        Assert.Equal(["A", "b", "c"], lookup.Names);
    }

    // AC-4: a template over MaxEditBytes can't be read and is named when no readable one matches.
    [Fact]
    public void Find_TooLarge_Unreadable()
    {
        WriteTemplate("meeting", "# Meeting\n");
        WriteBytes(Path.Combine(NoteTemplates.FolderName, "big.md"), new byte[NoteStore.MaxEditBytes + 1]);
        WriteBytes(Path.Combine(NoteTemplates.FolderName, "huge.md"), new byte[NoteStore.MaxEditBytes + 1]);

        DailyTemplateLookup lookup = DailyNoteTemplate.Find(Notes());

        Assert.Equal(DailyTemplateKind.Unreadable, lookup.Kind);
        Assert.Equal(["big", "huge"], lookup.Names);
    }

    // AC-4: a template the OS won't let Context read is unreadable (no read permission off Windows, a file held with
    // FileShare.None on Windows).
    [Fact]
    public void Find_LockedFile_Unreadable()
    {
        WriteTemplate("locked", Declaring);
        string path = Path.Combine(root, NoteTemplates.FolderName, "locked.md");
        FileStream? held = null;
        if (OperatingSystem.IsWindows())
        {
            held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        }
        else
        {
            File.SetUnixFileMode(path, UnixFileMode.None);
            if (CanRead(path))
            {
                // Running as root: the mode does not stop the read, so there is nothing to check here.
                return;
            }
        }

        try
        {
            DailyTemplateLookup lookup = DailyNoteTemplate.Find(Notes());

            Assert.Equal(DailyTemplateKind.Unreadable, lookup.Kind);
            Assert.Equal(["locked"], lookup.Names);
        }
        finally
        {
            held?.Dispose();
        }
    }

    // AC-8: an unreadable template is skipped when a readable one matches: that one is used, with no message.
    [Fact]
    public void Find_UnreadableAndMatching_Found()
    {
        WriteBytes(Path.Combine(NoteTemplates.FolderName, "big.md"), new byte[NoteStore.MaxEditBytes + 1]);
        WriteTemplate("day", Declaring);

        DailyNoteText text = ComposeFor();

        Assert.Equal(string.Empty, text.Text);
        Assert.Null(text.Problem);
    }

    // AC-7: unknown values are named; with an unreadable one too, the unreadable text wins.
    [Fact]
    public void Find_UnknownValue_AndUnreadableBeforeUnknown()
    {
        WriteTemplate("a", "template-for:: meetings\n");
        WriteTemplate("b", "template-for:: weekly notes\n");
        Assert.Equal(DailyTemplateKind.UnknownValue, DailyNoteTemplate.Find(Notes()).Kind);
        Assert.Equal(["a", "b"], DailyNoteTemplate.Find(Notes()).Names);

        WriteBytes(Path.Combine(NoteTemplates.FolderName, "c.md"), new byte[NoteStore.MaxEditBytes + 1]);
        DailyTemplateLookup lookup = DailyNoteTemplate.Find(Notes());

        Assert.Equal(DailyTemplateKind.Unreadable, lookup.Kind);
        Assert.Equal(["c"], lookup.Names);
    }

    // AC-4: a sensitive templates note with listed templates reads no template; without templates it is no problem.
    [Fact]
    public void Find_SensitiveTemplates()
    {
        WriteBytes(NoteTemplates.FolderName + NoteStore.SensitiveExtension, [1, 2, 3]);
        Assert.Equal(DailyTemplateKind.None, DailyNoteTemplate.Find(Notes()).Kind);

        WriteTemplate("day", Declaring);
        DailyTemplateLookup lookup = DailyNoteTemplate.Find(Notes());

        Assert.Equal(DailyTemplateKind.TemplatesSensitive, lookup.Kind);
        Assert.Empty(lookup.Names);
    }

    // AC-12: at most 100 templates are read; a 101st declaring template is never read.
    [Fact]
    public void Find_OnlyTheFirstHundredRead()
    {
        for (int i = 0; i < DailyNoteTemplate.MaxChecked; i++)
        {
            WriteTemplate("t" + i.ToString("D3", System.Globalization.CultureInfo.InvariantCulture), "# plain\n");
        }

        WriteTemplate("zzz", Declaring);
        Assert.Equal("zzz", new NoteTemplates(Notes()).List()[^1]);

        Assert.Equal(DailyTemplateKind.None, DailyNoteTemplate.Find(Notes()).Kind);
    }

    // AC-1, AC-3: the template's text, no template-for line, no headings of its own, tokens as the standard lines.
    [Fact]
    public void ComposeFor_FilledTemplate_SameLinesAsStandardNote()
    {
        WriteDayData();
        WriteTemplate(
            "Day",
            "# Journal {{title}}\n" + Declaring + "## Plan\n{{appointments}}\n## Due\n- {{todos}}\n"
            + "  {{todos}}  \nHabits: {{habits}} {{nope}}\nAt {{time}} on {{date}}: {{appointments}}\n");
        (string appointments, string todos) = DailyNote.SectionLines(
            Todos(root), new CalendarStore(root, Zone), null, Today);
        string[] todoLines = todos.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        DailyNoteText text = ComposeFor();

        Assert.Equal(
            "# Journal 2026-10-29\n## Plan\n" + appointments + "## Due\n" + todos
            + string.Concat(todoLines.Select(l => "  " + l + "\n"))
            + "Habits: {{habits}} {{nope}}\nAt 07:05 on 2026-10-29: "
            + string.Join("; ", appointments.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l[2..])) + "\n",
            text.Text);
        Assert.Null(text.Problem);
        Assert.DoesNotContain("template-for", text.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("## Appointments", text.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("## Todos", text.Text, StringComparison.Ordinal);
        // The standard note holds the same lines (as bullets below its headings).
        string standard = Standard();
        Assert.Contains("- 09:00-09:30 Standup", appointments, StringComparison.Ordinal);
        Assert.Contains("Can't read calendar/bad.ics.", appointments, StringComparison.Ordinal);
        Assert.Equal(["- overdue (due 2026-10-01)", "- due today"], todoLines);
        foreach (string line in (appointments + todos).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            Assert.Contains("  " + line + "\n", standard, StringComparison.Ordinal);
        }
    }

    // AC-3: an empty day gives the standard note's empty lines; a CRLF template keeps its line ends.
    [Fact]
    public void Compose_EmptyDayAndCrlf()
    {
        string filled = DailyNoteTemplate.Compose(
            "template-for:: daily notes\r\n# T\r\n  - {{appointments}}\r\n{{todos}}\r\nend",
            Today,
            LocalNow,
            () => ("- No appointments.\n- Can't read calendar/x.ics.\n", "- Nothing due.\n"))!;

        Assert.Equal(
            "# T\r\n  - No appointments.\r\n  - Can't read calendar/x.ics.\r\n- Nothing due.\r\nend", filled);
    }

    // The sections are read only when a token needs them; inserted text is never expanded again.
    [Fact]
    public void Compose_SectionsReadOnlyWhenUsed_AndNotExpandedAgain()
    {
        int calls = 0;
        (string, string) Sections()
        {
            calls++;
            return ("- {{todos}}\n", "- {{date}}\n");
        }

        Assert.Equal("# {{x}} 2026-10-29\n", DailyNoteTemplate.Compose("# {{x}} {{date}}\n", Today, LocalNow, Sections));
        Assert.Equal(0, calls);

        Assert.Equal(
            "- {{todos}}\n{{todos}} {{date}}\n",
            DailyNoteTemplate.Compose("{{appointments}}\n{{appointments}} {{todos}}\n", Today, LocalNow, Sections));
        Assert.Equal(1, calls);
    }

    // AC-4 (Core): a filled text over MaxEditBytes counts as unreadable.
    [Fact]
    public void Compose_OverMaxEditBytes_Null()
    {
        string big = new string('a', 1000);
        string template = string.Concat(Enumerable.Repeat("{{todos}} x\n", 6000));

        Assert.Null(DailyNoteTemplate.Compose(template, Today, LocalNow, () => (string.Empty, "- " + big + "\n")));
    }

    // AC-4 (Core): a long indent before a token repeats on every section line; the cap stops it part way, long before
    // the ten billion characters the whole section would need.
    [Fact]
    public void Compose_LongIndentOverMaxEditBytes_Null()
    {
        string template = new string(' ', 1_000_000) + "{{todos}}\n";
        string todos = string.Concat(Enumerable.Repeat("- a\n", 10_000));

        Assert.Null(DailyNoteTemplate.Compose(template, Today, LocalNow, () => (string.Empty, todos)));
    }

    // AC-4: a template whose filled text is too big gives the standard note and names it as unreadable.
    [Fact]
    public void ComposeFor_FilledTooBig_StandardNoteAndUnreadable()
    {
        TodoStore todos = Todos(root);
        todos.Add(new string('x', 400), Today);
        WriteTemplate("day", Declaring + string.Concat(Enumerable.Repeat("{{todos}}\n", 15000)));

        DailyNoteText text = ComposeFor();

        Assert.Equal(Standard(), text.Text);
        Assert.Equal(DailyTemplateKind.Unreadable, text.Problem!.Kind);
        Assert.Equal(["day"], text.Problem.Names);
        Assert.Equal("2026-10-29", text.Problem.Note);
    }

    // AC-2: two graphs with different templates, and a third without one that gets the standard note byte for byte.
    [Fact]
    public void ComposeFor_EachGraphItsOwnTemplate()
    {
        string first = Path.Combine(parent, "First");
        string second = Path.Combine(parent, "Second");
        string third = Path.Combine(parent, "Third");
        WriteTemplate("day", "# One {{date}}\n" + Declaring, first);
        WriteTemplate("journal", Declaring + "# Two {{date}}\n", second);
        WriteTemplate("meeting", "# Meeting\n", third);

        Assert.Equal("# One 2026-10-29\n", ComposeFor(first).Text);
        Assert.Equal("# Two 2026-10-29\n", ComposeFor(second).Text);
        DailyNoteText standard = ComposeFor(third);
        Assert.Equal(Standard(third), standard.Text);
        Assert.Null(standard.Problem);
        Assert.True(standard.Outline);
    }

    // AC-4, AC-10: two declaring templates (one written straight to the folder) give the standard note and both names.
    [Fact]
    public void ComposeFor_Several_StandardNoteWithNames()
    {
        WriteTemplate("day", Declaring);
        WriteTemplate("other", Declaring);

        DailyNoteText text = ComposeFor();

        Assert.Equal(Standard(), text.Text);
        Assert.Equal(DailyTemplateKind.Several, text.Problem!.Kind);
        Assert.Equal(["day", "other"], text.Problem.Names);
    }

    // Open decision: a template-made note is an outline note only when the template is one.
    [Fact]
    public void ComposeFor_OutlineOnlyWhenTheTemplateIsOne()
    {
        WriteTemplate("day", Declaring + "# {{date}}\n");
        Assert.False(ComposeFor().Outline);

        new OutlineNotesStore(root).Write([NoteTemplates.FolderName + "/day"]);
        Assert.True(ComposeFor().Outline);
    }

    // AC-1, AC-6: Ensure creates the note from the template, and the template file keeps its bytes and time.
    [Fact]
    public void Ensure_FromTemplate_TemplateFileUnchanged()
    {
        WriteTemplate("day", "# {{date}}\n" + Declaring + "- ok\n");
        string path = Path.Combine(root, NoteTemplates.FolderName, "day.md");
        DateTime written = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, written);
        byte[] before = File.ReadAllBytes(path);
        NoteStore notes = Notes();

        DailyNoteResult result = DailyNote.EnsureText(notes, Today, () => ComposeFor());

        Assert.Equal(DailyNoteKind.Created, result.Kind);
        Assert.Null(result.Problem);
        Assert.Equal("# 2026-10-29\n- ok\n", File.ReadAllText(Path.Combine(root, "2026-10-29.md")));
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal(written, File.GetLastWriteTimeUtc(path));
        Assert.Empty(new OutlineNotesStore(root).Read());
    }

    // AC-6: an existing daily note (plain or sensitive) is never read or changed when a template is there.
    [Theory]
    [InlineData(".md")]
    [InlineData(NoteStore.SensitiveExtension)]
    public void Ensure_ExistingNote_NeitherReadNorChanged(string extension)
    {
        WriteTemplate("day", Declaring + "# new\n");
        WriteFile("2026-10-29" + extension, "kept\r\n");
        string path = Path.Combine(root, "2026-10-29" + extension);
        DateTime written = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, written);
        bool composed = false;

        DailyNoteResult result = DailyNote.EnsureText(Notes(), Today, () =>
        {
            composed = true;
            return ComposeFor();
        });

        Assert.NotEqual(DailyNoteKind.Created, result.Kind);
        Assert.Null(result.Problem);
        Assert.False(composed);
        Assert.Equal("kept\r\n", File.ReadAllText(path));
        Assert.Equal(written, File.GetLastWriteTimeUtc(path));
    }

    // AC-5, AC-9: a second declaring template is refused with the first one's name; not refused: a note outside
    // templates/, an edit of a template that already declared (also with a second one written straight to the folder).
    [Fact]
    public void SecondTemplate_RefusedOnlyForANewSecondOne()
    {
        NoteStore notes = Notes();
        Assert.Null(DailyNoteTemplate.SecondTemplate(notes, [("templates/first", Declaring)], []));

        WriteTemplate("first", Declaring);
        WriteTemplate("plain", "# plain\n");
        Assert.Equal("first", DailyNoteTemplate.SecondTemplate(notes, [("templates/second", Declaring)], []));
        Assert.Equal("first", DailyNoteTemplate.SecondTemplate(notes, [("Templates/plain", "# x\n" + Declaring)], []));
        Assert.Null(DailyNoteTemplate.SecondTemplate(notes, [("templates/first", Declaring + "# edit\n")], []));
        Assert.Null(DailyNoteTemplate.SecondTemplate(notes, [("journal", Declaring)], []));
        Assert.Null(DailyNoteTemplate.SecondTemplate(notes, [("templates/first/deep", Declaring)], []));
        Assert.Null(DailyNoteTemplate.SecondTemplate(notes, [("templates/second", "# nothing\n")], []));
        Assert.Null(DailyNoteTemplate.SecondTemplate(notes, [("templates/second", Declaring)], ["templates/first"]));

        WriteTemplate("outside", Declaring);
        Assert.Null(DailyNoteTemplate.SecondTemplate(notes, [("templates/first", Declaring + "# edit\n")], []));
        Assert.Null(DailyNoteTemplate.SecondTemplate(notes, [("templates/outside", Declaring + "# edit\n")], []));
    }

    // AC-5: a rename or move into templates/ of a declaring note, or of a note with declaring subpages to templates.
    [Fact]
    public void SecondTemplateAfterMove_NoteAndSubpages()
    {
        NoteStore notes = Notes();
        WriteFile("Day.md", Declaring);
        WriteFile("Old.md", "# Old\n");
        WriteFile(Path.Combine("Old", "a.md"), Declaring);
        WriteFile(Path.Combine("Old", "b.md"), Declaring);

        Assert.Null(DailyNoteTemplate.SecondTemplateAfterMove(notes, "Day", "templates/Day"));
        Assert.Equal("a", DailyNoteTemplate.SecondTemplateAfterMove(notes, "Old", "templates"));

        WriteTemplate("first", Declaring);
        Assert.Equal("first", DailyNoteTemplate.SecondTemplateAfterMove(notes, "Day", "templates/Day"));
        Assert.Equal("first", DailyNoteTemplate.SecondTemplateAfterMove(notes, "Old", "Templates"));
        Assert.Null(DailyNoteTemplate.SecondTemplateAfterMove(notes, "Day", "Journal"));
    }

    [Theory]
    [InlineData("templates/day", "day")]
    [InlineData("Templates/Day", "Day")]
    [InlineData("templates", null)]
    [InlineData("templates/", null)]
    [InlineData("templates/a/b", null)]
    [InlineData("other/day", null)]
    public void TemplateTitle_OnlyDirectChildren(string name, string? title)
    {
        Assert.Equal(title, DailyNoteTemplate.TemplateTitle(name));
    }

    // AC-5 (Core): NoteTemplates.Save creates templates (heading only) and stores the bytes as they are.
    [Fact]
    public void NoteTemplatesSave_CreatesTemplatesAndStoresBytes()
    {
        byte[] content = Encoding.UTF8.GetBytes(Declaring + "# {{date}}\n");
        NoteTemplates templates = new NoteTemplates(Notes());

        (NoteInfo note, bool replaced) = templates.Save("Day", content);

        Assert.False(replaced);
        Assert.Equal("templates/Day", note.Name);
        Assert.Equal(content, File.ReadAllBytes(Path.Combine(root, NoteTemplates.FolderName, "Day.md")));
        Assert.Equal("# templates\n", File.ReadAllText(Path.Combine(root, NoteTemplates.FolderName + ".md")));
        Assert.Throws<NoteTakenException>(() => templates.Save("day", content, createOnly: true));

        (NoteInfo again, bool replacedAgain) = templates.Save("day", Encoding.UTF8.GetBytes("new"));
        Assert.True(replacedAgain);
        Assert.Equal("templates/Day", again.Name);
        Assert.Equal("new", File.ReadAllText(Path.Combine(root, NoteTemplates.FolderName, "Day.md")));
    }

    // AC-11: Prepare (new --template, /new) never copies the template-for line.
    [Fact]
    public void Prepare_RemovesTemplateForLine()
    {
        WriteTemplate("day", "# {{title}}\ntemplate-for:: daily notes\nbody\n");

        TemplateNote prepared = new NoteTemplates(Notes()).Prepare("Plan", "day", LocalNow);

        Assert.Equal(TemplateNoteKind.Ready, prepared.Kind);
        Assert.DoesNotContain("template-for", prepared.Text, StringComparison.Ordinal);
        Assert.Contains("body", prepared.Text, StringComparison.Ordinal);
    }

    private static bool CanRead(string path)
    {
        try
        {
            using FileStream stream = File.OpenRead(path);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
