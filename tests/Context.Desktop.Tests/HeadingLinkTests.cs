using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components.Web;

namespace Context.Tests;

// 205 AC-6 to AC-8: [[Note#Heading]] links in the editor and through Main, with the page's editor mocked: headings
// returns canned JSON and every scrollToHeading call is recorded.
public sealed class HeadingLinkTests : IDisposable
{
    // Opening a note reads it on Task.Run; every wait passes this bounded timeout, a real failure still fails within it.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    // Plan's headings as the editor reports them: "Goals" matches the second one, after trimming, collapsing spaces and
    // ignoring case; the third has the same text and is never the one picked.
    private const string PlanHeadings =
        """[{"level":2,"text":"Intro"},{"level":2,"text":"  next   GOALS "},{"level":3,"text":"Next goals"}]""";

    private readonly DesktopFixture data = new();

    private IRenderedComponent<StatusBarView>? bar;

    // 455: feedback goes to the status bar, which Main renders; tests render the bar next to the panel.
    private IRenderedComponent<StatusBarView> Bar => bar ??= data.Bunit.Render<StatusBarView>();

    public void Dispose() => data.Dispose();

    // AC-6: a heading link to another note asks Main to open the resolved note at the heading.
    [Fact]
    public async Task Editor_HeadingLink_OpensNoteWithHeading()
    {
        data.WriteNote("Other", "See [[plan#Next goals]]\n");
        data.WriteNote("Plan", "## Intro\n");
        EditorJs js = new EditorJs(data.Bunit);
        List<(string Name, string Heading)> headings = [];
        List<string> opened = [];
        IRenderedComponent<NoteEditor> cut = await Render("Other", p => p
            .Add(e => e.OnOpenHeading, ((string Name, string Heading) link) => headings.Add(link))
            .Add(e => e.OnOpenNote, (string name) => opened.Add(name)));

        await cut.InvokeAsync(() => js.Page().OnLink("[[plan#Next goals]]", false));

        Assert.Equal([("Plan", "Next goals")], headings);
        Assert.Empty(opened);
        Assert.Empty(js.Jumps());
    }

    // AC-4/6: a note whose name has a # opens as a note, with no heading.
    [Fact]
    public async Task Editor_NameWithHash_OpensWholeName()
    {
        data.WriteNote("Other", "See [[C# notes]]\n");
        data.WriteNote("C# notes", "x\n");
        data.WriteNote("C", "x\n");
        EditorJs js = new EditorJs(data.Bunit);
        List<(string Name, string Heading)> headings = [];
        List<string> opened = [];
        IRenderedComponent<NoteEditor> cut = await Render("Other", p => p
            .Add(e => e.OnOpenHeading, ((string Name, string Heading) link) => headings.Add(link))
            .Add(e => e.OnOpenNote, (string name) => opened.Add(name)));

        await cut.InvokeAsync(() => js.Page().OnLink("[[C# notes]]", false));

        Assert.Equal(["C# notes"], opened);
        Assert.Empty(headings);
    }

    // AC-6: a note opened at a heading jumps once to the first heading that matches, after its mount.
    [Fact]
    public async Task Editor_OpenedAtHeading_JumpsToFirstMatch()
    {
        data.WriteNote("Plan", "## Intro\n");
        EditorJs js = new EditorJs(data.Bunit);
        js.SetHeadings(PlanHeadings);

        IRenderedComponent<NoteEditor> cut = await Render("Plan", p => p.Add(e => e.Heading, " Next Goals"));

        cut.WaitForAssertion(() => Assert.Equal([1], js.Jumps()), Wait);
        Assert.Equal(string.Empty, data.StatusBar.Text.Trim());
    }

    // AC-7: a heading the note doesn't have: no jump, and the grey line says so.
    [Fact]
    public async Task Editor_OpenedAtMissingHeading_GreyLineNoJump()
    {
        data.WriteNote("Plan", "## Intro\n");
        EditorJs js = new EditorJs(data.Bunit);
        js.SetHeadings(PlanHeadings);

        IRenderedComponent<NoteEditor> cut = await Render("Plan", p => p.Add(e => e.Heading, "Goals\nnow"));

        Bar.WaitForAssertion(() => Assert.Equal("Plan has no heading Goals now.", data.StatusBar.Text), Wait);
        Assert.Equal("grey", data.StatusBar.Css);
        Assert.Empty(js.Jumps());
    }

    // AC-7 (205), 233 AC-7: without an OnCreateNote delegate a heading link to a missing note still names the whole
    // target in grey.
    [Fact]
    public async Task Editor_HeadingLinkToMissingNote_NoNoteNamed()
    {
        data.WriteNote("Plan", "See [[Ghost#Goals]]\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<NoteEditor> cut = await Render("Plan", _ => { });

        await cut.InvokeAsync(() => js.Page().OnLink("[[Ghost#Goals]]", false));

        Assert.Equal("No note named Ghost#Goals.", data.StatusBar.Text);
        Assert.Equal("grey", data.StatusBar.Css);
        Assert.Empty(js.Jumps());
    }

    // 233 AC-7: with an OnCreateNote delegate a link to a missing note calls it with the target as written (no
    // brackets); nothing is opened and no "No note named" line shows.
    [Theory]
    [InlineData("[[Ghost]]", "Ghost")]
    [InlineData("[[Ghost#Goals]]", "Ghost#Goals")]
    public async Task Editor_LinkToMissingNote_CallsOnCreateNote(string raw, string target)
    {
        data.WriteNote("Plan", "See " + raw + "\n");
        EditorJs js = new EditorJs(data.Bunit);
        List<string> created = [];
        List<string> opened = [];
        List<(string Name, string Heading)> headings = [];
        IRenderedComponent<NoteEditor> cut = await Render("Plan", p => p
            .Add(e => e.OnCreateNote, (string t) => created.Add(t))
            .Add(e => e.OnOpenHeading, ((string Name, string Heading) link) => headings.Add(link))
            .Add(e => e.OnOpenNote, (string name) => opened.Add(name)));

        await cut.InvokeAsync(() => js.Page().OnLink(raw, false));

        Assert.Equal([target], created);
        Assert.Empty(opened);
        Assert.Empty(headings);
        Assert.DoesNotContain("No note named", cut.Markup, StringComparison.Ordinal);
        Assert.Empty(js.Jumps());
    }

    // 233 AC-7: [[#Goals]] and a link to an existing note behave as before, even with an OnCreateNote delegate.
    [Fact]
    public async Task Editor_OwnHeadingOrExistingNote_NoOnCreateNote()
    {
        data.WriteNote("Plan", "See [[#next goals]] and [[Other]]\n");
        data.WriteNote("Other", "x\n");
        EditorJs js = new EditorJs(data.Bunit);
        js.SetHeadings(PlanHeadings);
        List<string> created = [];
        List<string> opened = [];
        IRenderedComponent<NoteEditor> cut = await Render("Plan", p => p
            .Add(e => e.OnCreateNote, (string t) => created.Add(t))
            .Add(e => e.OnOpenNote, (string name) => opened.Add(name)));

        await cut.InvokeAsync(() => js.Page().OnLink("[[#next goals]]", false));
        await cut.InvokeAsync(() => js.Page().OnLink("[[Other]]", false));

        Assert.Empty(created);
        Assert.Equal([1], js.Jumps());
        Assert.Equal(["Other"], opened);
    }

    // AC-8: [[#Heading]] and a heading link to the open note itself jump in place: no remount, unsaved text kept.
    [Theory]
    [InlineData("[[#next goals]]")]
    [InlineData("[[plan.md#Next  goals]]")]
    public async Task Editor_OwnHeading_JumpsInPlace(string raw)
    {
        data.WriteNote("Plan", "See " + raw + "\n");
        EditorJs js = new EditorJs(data.Bunit);
        js.SetHeadings(PlanHeadings);
        List<string> opened = [];
        List<(string Name, string Heading)> headings = [];
        IRenderedComponent<NoteEditor> cut = await Render("Plan", p => p
            .Add(e => e.OnOpenHeading, ((string Name, string Heading) link) => headings.Add(link))
            .Add(e => e.OnOpenNote, (string name) => opened.Add(name)));
        await js.Change(cut, "unsaved\n");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("span.dirty-dot")), Wait);

        await cut.InvokeAsync(() => js.Page().OnLink(raw, false));

        Assert.Equal([1], js.Jumps());
        Assert.Single(js.Calls("ContextEditor.mount"));
        Assert.Single(cut.FindAll("span.dirty-dot"));
        Assert.Equal("See " + raw + "\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.Empty(opened);
        Assert.Empty(headings);
    }

    // AC-8: [[#Heading]] the open note doesn't have says so, and opens nothing.
    [Fact]
    public async Task Editor_OwnMissingHeading_GreyLine()
    {
        data.WriteNote("Plan", "See [[#Nope]]\n");
        EditorJs js = new EditorJs(data.Bunit);
        js.SetHeadings(PlanHeadings);
        IRenderedComponent<NoteEditor> cut = await Render("Plan", _ => { });

        await cut.InvokeAsync(() => js.Page().OnLink("[[#Nope]]", false));

        Assert.Equal("Plan has no heading Nope.", data.StatusBar.Text);
        Assert.Empty(js.Jumps());
    }

    // AC-6: through Main, a dirty note is saved first, then Plan opens and jumps to the heading.
    [Fact]
    public async Task Main_HeadingLink_SavesFirst_OpensAtHeading()
    {
        data.WriteNote("Other", "See [[Plan#Next goals]]\n");
        data.WriteNote("Plan", "## Intro\n");
        EditorJs js = new EditorJs(data.Bunit);
        js.SetHeadings(PlanHeadings);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Other");
        await js.Change(cut, "Edited [[Plan#Next goals]]\n");
        int mounts = js.Calls("ContextEditor.mount").Count;

        await cut.InvokeAsync(() => js.Page().OnLink("[[Plan#Next goals]]", false));

        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        cut.WaitForAssertion(() => Assert.Equal([1], js.Jumps()), Wait);
        Assert.Equal("Plan", cut.Find(".note-title").TextContent);
        Assert.Equal("Edited [[Plan#Next goals]]\n", File.ReadAllText(Path.Combine(data.Root, "Other.md")));
        Assert.Empty(cut.FindAll(".dialog"));
    }

    // AC-7: through Main, a missing heading opens Plan at the top with the grey line.
    [Fact]
    public async Task Main_MissingHeading_OpensAtTop_GreyLine()
    {
        data.WriteNote("Other", "See [[Plan#Goals]]\n");
        data.WriteNote("Plan", "## Intro\n");
        EditorJs js = new EditorJs(data.Bunit);
        js.SetHeadings("""[{"level":2,"text":"Intro"}]""");
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Other");

        await cut.InvokeAsync(() => js.Page().OnLink("[[Plan#Goals]]", false));

        cut.WaitForAssertion(() => Assert.Equal("Plan has no heading Goals.", cut.Find(".main-status").TextContent), Wait);
        Assert.Equal("Plan", cut.Find(".note-title").TextContent);
        Assert.Empty(js.Jumps());
    }

    // 235 AC-5: a missing heading in a subpage names the subpage by its full name, while its title shows only its own name.
    [Fact]
    public async Task Main_MissingHeading_Subpage_LineNamesFullName()
    {
        data.WriteNote("Other", "See [[a/b/c#Goals]]\n");
        data.WriteNote("a", "# a\n");
        data.WriteFile(Path.Combine("a", "b.md"), "# b\n");
        data.WriteFile(Path.Combine("a", "b", "c.md"), "## Intro\n");
        EditorJs js = new EditorJs(data.Bunit);
        js.SetHeadings("""[{"level":2,"text":"Intro"}]""");
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Other");

        await cut.InvokeAsync(() => js.Page().OnLink("[[a/b/c#Goals]]", false));

        cut.WaitForAssertion(() => Assert.Equal("a/b/c has no heading Goals.", cut.Find(".main-status").TextContent), Wait);
        Assert.Equal("c", cut.Find(".note-title").TextContent);
        Assert.Equal("a/b/c", cut.Find(".note-title").GetAttribute("title"));
        Assert.Empty(js.Jumps());
    }

    // AC-6: a plain link after a heading link opens at the top: the heading is used once.
    [Fact]
    public async Task Main_PlainLinkAfterHeadingLink_NoJump()
    {
        data.WriteNote("Other", "See [[Plan#Next goals]]\n");
        data.WriteNote("Plan", "See [[Other]]\n");
        EditorJs js = new EditorJs(data.Bunit);
        js.SetHeadings(PlanHeadings);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Other");
        int mounts = js.Calls("ContextEditor.mount").Count;
        await cut.InvokeAsync(() => js.Page().OnLink("[[Plan#Next goals]]", false));
        cut.WaitForAssertion(() => Assert.Equal([1], js.Jumps()), Wait);

        await cut.InvokeAsync(() => js.Page().OnLink("[[Other]]", false));

        cut.WaitForAssertion(() => Assert.Equal(mounts + 2, js.Calls("ContextEditor.mount").Count), Wait);
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
        Assert.Equal("Other", cut.Find(".note-title").TextContent);
        Assert.Equal([1], js.Jumps());
    }

    private const string Meeting = "Meetings/Weekly/2026-10-22";

    // 1070: a meeting note whose title line is hidden, so the page's headings leave it out, as the real editor does.
    private void WriteMeeting(string title)
    {
        data.WriteNote("Meetings", "# Meetings\n");
        data.WriteFile(Path.Combine("Meetings", "Weekly.md"), "# Weekly\n");
        data.WriteFile(Path.Combine("Meetings", "Weekly", "2026-10-22.md"), title + "\n\n## Intro\n");
    }

    // 1070 AC-10: a meeting note opened at its hidden title line, in the old or new form, scrolls to the top, quietly.
    [Theory]
    [InlineData("2026-10-22")]
    [InlineData("Weekly 2026-10-22")]
    public async Task Editor_MeetingTitleHeading_OpenedByLink_ScrollsToTop(string heading)
    {
        WriteMeeting("# 2026-10-22");
        EditorJs js = new EditorJs(data.Bunit);
        js.SetHeadings(PlanHeadings);

        IRenderedComponent<NoteEditor> cut = await Render(Meeting, p => p.Add(e => e.Heading, heading));

        cut.WaitForAssertion(() => Assert.Equal([0d], js.RegionScrolls()), Wait);
        Assert.Empty(js.Jumps());
        Assert.Equal(string.Empty, data.StatusBar.Text.Trim());
    }

    // 1070 AC-10: the same in the note that is already open: no remount, unsaved text kept.
    [Theory]
    [InlineData("[[#2026-10-22]]")]
    [InlineData("[[#Weekly 2026-10-22]]")]
    [InlineData("[[Meetings/Weekly/2026-10-22#Weekly 2026-10-22]]")]
    public async Task Editor_MeetingTitleHeading_AlreadyOpen_ScrollsToTop(string raw)
    {
        WriteMeeting("# Weekly 2026-10-22");
        EditorJs js = new EditorJs(data.Bunit);
        js.SetHeadings(PlanHeadings);
        IRenderedComponent<NoteEditor> cut = await Render(Meeting, _ => { });
        await js.Change(cut, "unsaved\n");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("span.dirty-dot")), Wait);

        await cut.InvokeAsync(() => js.Page().OnLink(raw, false));

        Assert.Equal([0d], js.RegionScrolls());
        Assert.Empty(js.Jumps());
        Assert.Single(js.Calls("ContextEditor.mount"));
        Assert.Single(cut.FindAll("span.dirty-dot"));
        Assert.DoesNotContain("has no heading", data.StatusBar.Text, StringComparison.Ordinal);
    }

    // 1070 AC-10: a shown heading with that text still wins; another heading, and another note's date, behave as before.
    [Fact]
    public async Task Editor_MeetingTitleHeading_ShownMatchWins_OthersAsBefore()
    {
        WriteMeeting("# 2026-10-22");
        EditorJs js = new EditorJs(data.Bunit);
        js.SetHeadings("""[{"level":2,"text":"Intro"},{"level":2,"text":"2026-10-22"}]""");
        IRenderedComponent<NoteEditor> cut = await Render(Meeting, _ => { });

        await cut.InvokeAsync(() => js.Page().OnLink("[[#2026-10-22]]", false));
        Assert.Equal([1], js.Jumps());
        await cut.InvokeAsync(() => js.Page().OnLink("[[#2026-10-23]]", false));

        Assert.Equal(Meeting + " has no heading 2026-10-23.", data.StatusBar.Text);
        Assert.Equal([1], js.Jumps());
        Assert.Empty(js.RegionScrolls());
    }

    // 1070 AC-10: a note that is no meeting note keeps the grey line for its own title.
    [Fact]
    public async Task Editor_OtherNoteTitleHeading_GreyLine()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        js.SetHeadings("[]");
        IRenderedComponent<NoteEditor> cut = await Render("Plan", _ => { });

        await cut.InvokeAsync(() => js.Page().OnLink("[[#Plan]]", false));

        Assert.Equal("Plan has no heading Plan.", data.StatusBar.Text);
        Assert.Empty(js.RegionScrolls());
    }

    // 1070 AC-3: through Main, the headings are changed in Settings, then the updated link is followed to the note.
    [Fact]
    public async Task Main_ChangedHeadings_UpdatedLinkJumps()
    {
        WriteMeeting("# 2026-10-22");
        data.WriteNote("Other", $"See [[{Meeting}#2026-10-22]]\n");
        EditorJs js = new EditorJs(data.Bunit);
        js.SetHeadings("""[{"level":2,"text":"Intro"}]""");
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Other");
        await StaleClick.ClickAsync(cut, "button.settings-open");
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Find(".settings-panel").TextContent, StringComparison.Ordinal), Wait);
        await StaleClick.ClickAsync(cut, "button.meeting-headings-check");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[role=dialog]")), Wait);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".meeting-headings-result")), Wait);
        cut.WaitForAssertion(() => Assert.False(cut.Find("button.meeting-headings-check").HasAttribute("disabled")), Wait);
        await StaleClick.ClickAsync(cut, ".settings-panel button.close");
        string link = $"[[{Meeting}#Weekly 2026-10-22]]";
        Assert.Equal($"See {link}\n", js.MountedText());
        int scrolls = js.RegionScrolls().Count;

        await cut.InvokeAsync(() => js.Page().OnLink(link, false));

        cut.WaitForAssertion(() => Assert.Equal(Meeting, js.MountedName()), Wait);
        cut.WaitForAssertion(() => Assert.True(js.RegionScrolls().Count > scrolls), Wait);
        Assert.Equal(0d, js.RegionScrolls()[^1]);
        Assert.DoesNotContain("has no heading", cut.Markup, StringComparison.Ordinal);
    }

    private async Task<IRenderedComponent<NoteEditor>> Render(
        string name, Action<ComponentParameterCollectionBuilder<NoteEditor>> parameters)
    {
        await data.RefreshAsync();
        IRenderedComponent<NoteEditor> cut = data.Bunit.Render<NoteEditor>(p =>
        {
            p.Add(e => e.Name, name);
            parameters(p);
        });
        cut.WaitForAssertion(() => Assert.True(cut.Instance.IsReady), Wait);
        return cut;
    }

    private static async Task Open(IRenderedComponent<Main> cut, EditorJs js, string name)
    {
        int mounts = js.Calls("ContextEditor.mount").Count;
        await NoteOpener.OpenAsync(cut, name);
        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Find(".links-panel").TextContent, StringComparison.Ordinal), Wait);
    }
}
