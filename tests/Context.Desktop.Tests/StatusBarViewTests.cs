using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace Context.Tests;

// 455 AC-1, AC-2, AC-4, AC-7: the status bar in Main, its view, and its CSS.
public sealed class StatusBarViewTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    private static void AssertOneEmptyBar(IRenderedComponent<Main> cut)
    {
        Assert.Single(cut.FindAll("footer.status-bar"));
        IElement status = Assert.Single(cut.FindAll("p.main-status"));
        // The parent by selector, not by instance: a render the page starts by itself between two FindAll calls
        // gives new element instances (job 491).
        Assert.True(status.ParentElement!.Matches("footer.status-bar"));
        Assert.True(status.ClassList.Contains("cut"));
        Assert.Equal("status", status.GetAttribute("role"));
        Assert.Equal(string.Empty, status.TextContent);
        Assert.Null(status.ParentElement!.Closest(".layout"));
    }

    // AC-1: while the first snapshot loads, Main shows Loading… and the one empty bar.
    [Fact]
    public void Main_WhileLoading_HasOneEmptyBar()
    {
        data.CreateState();

        IRenderedComponent<Main> cut = data.Bunit.Render<Main>();

        Assert.NotEmpty(cut.FindAll(".loading"));
        AssertOneEmptyBar(cut);
    }

    // AC-1: a failed load keeps the bar.
    [Fact]
    public async Task Main_FailedLoad_HasOneEmptyBar()
    {
        data.SaveLink(FakeHttpHandler.Link);
        data.FeedClockThrows = new InvalidOperationException("boom");

        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        Assert.Equal("Can't read the data folder.", cut.Find(".failed").TextContent);
        AssertOneEmptyBar(cut);
    }

    // AC-1: with the layout shown, the bar sits outside .layout, exactly once.
    [Fact]
    public async Task Main_WithLayout_HasOneEmptyBarOutsideTheLayout()
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".layout")), Wait);
        cut.WaitForAssertion(() => AssertOneEmptyBar(cut), Wait);
    }

    // AC-1, AC-4: with a note open, there is still exactly one bar, and a save's text shows in it.
    [Fact]
    public async Task Main_WithNoteOpen_OneBarShowsTheSave()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await NoteOpener.OpenAsync(cut, "Plan");
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
        AssertOneEmptyBar(cut);
        js.Edit("# Plan\n\nMore\n");

        await StaleClick.KeyDownAsync(cut, ".note-editor", new KeyboardEventArgs { Key = "s", CtrlKey = true });

        cut.WaitForAssertion(() => Assert.Equal("Saved Plan.", cut.Find("footer.status-bar p.main-status").TextContent), Wait);
        Assert.Single(cut.FindAll("p.main-status"));
        Assert.True(cut.Find("p.main-status").ClassList.Contains("accent"));
        Assert.Equal("Saved Plan.", cut.Find("p.main-status").GetAttribute("title"));
        Assert.Empty(cut.FindAll(".note-editor p.status"));
    }

    // AC-2: the view shows the bar's text, class and title, and follows each change.
    [Fact]
    public void View_FollowsTheBar()
    {
        data.CreateState();
        IRenderedComponent<StatusBarView> bar = data.Bunit.Render<StatusBarView>();

        long id = data.StatusBar.Show("Can't save.", "red");

        bar.WaitForAssertion(() => Assert.Equal("Can't save.", bar.Find("p.main-status").TextContent), Wait);
        Assert.Equal(["main-status", "cut", "red"], bar.Find("p.main-status").ClassList.ToArray());
        Assert.Equal("Can't save.", bar.Find("p.main-status").GetAttribute("title"));

        data.StatusBar.Clear(id);

        bar.WaitForAssertion(() => Assert.Equal(string.Empty, bar.Find("p.main-status").TextContent), Wait);
    }

    // AC-4: a multi-line message is one span.line.cut per line, each with its class and title.
    [Fact]
    public void View_MultiLine_OneSpanPerLine()
    {
        data.CreateState();
        IRenderedComponent<StatusBarView> bar = data.Bunit.Render<StatusBarView>();

        data.StatusBar.Show([("Attached a.png", "accent"), ("Can't attach b.exe", "red")]);

        bar.WaitForAssertion(() => Assert.Equal(2, bar.FindAll("p.main-status span.line").Count), Wait);
        IReadOnlyList<IElement> lines = bar.FindAll("p.main-status span.line.cut");
        Assert.Equal(["Attached a.png", "Can't attach b.exe"], lines.Select(l => l.TextContent).ToArray());
        Assert.True(lines[0].ClassList.Contains("accent"));
        Assert.True(lines[1].ClassList.Contains("red"));
        Assert.Equal("Can't attach b.exe", lines[1].GetAttribute("title"));
    }

    // A recovery warning wraps in full, can be focused, and lists its paths; a later message shows below it (1148).
    [Fact]
    public async Task View_Recovery_WrapsAndListsThePaths()
    {
        data.CreateState();
        IRenderedComponent<StatusBarView> bar = data.Bunit.Render<StatusBarView>();
        string odd = "C:\\notes\\a\nb.md";

        long id = data.StatusBar.ShowRecovery("Marked Plan sensitive, but readable history may remain.", "red",
            new RecoveryPathList(["C:\\notes\\Plan.md", odd]));

        bar.WaitForAssertion(() => Assert.Single(bar.FindAll("footer.status-bar.recovery")), Wait);
        IElement status = bar.Find("p.main-status");
        Assert.Equal(["main-status", "recovery-status", "red"], status.ClassList.ToArray());
        Assert.Equal("0", status.GetAttribute("tabindex"));
        Assert.Null(status.GetAttribute("title"));
        Assert.Null(status.GetAttribute("role"));
        string summary = Assert.IsType<string>(status.GetAttribute("aria-describedby"));
        Assert.Equal("Recovery paths", bar.Find("#" + summary).TextContent);
        Assert.Equal("Marked Plan sensitive, but readable history may remain.", status.TextContent);
        IReadOnlyList<IElement> inputs = bar.FindAll("details.recovery-paths input[readonly]");
        Assert.Equal(["C:\\notes\\Plan.md", "\"C:\\\\notes\\\\a\\nb.md\""], inputs.Select(i => i.GetAttribute("value") ?? string.Empty).ToArray());
        Assert.Equal("Recovery path 1 of 2", inputs[0].GetAttribute("aria-label"));
        Assert.Equal("Recovery path 2 of 2, with special characters (JSON string)",
            bar.Find("details.recovery-paths label").TextContent.Trim());

        data.StatusBar.Update(id, "Saved.", "accent");

        bar.WaitForAssertion(() => Assert.Equal("Saved.", bar.Find("p.main-status.cut").TextContent), Wait);
        Assert.Single(bar.FindAll("footer.status-bar.recovery details.recovery-paths"));

        await StaleClick.ClickAsync(bar, "button.recovery-close");

        bar.WaitForAssertion(() => Assert.Empty(bar.FindAll("footer.status-bar.recovery")), Wait);
        Assert.Empty(bar.FindAll("details.recovery-paths"));
        Assert.Equal("Saved.", bar.Find("p.main-status.cut").TextContent);
    }

    // 1148 AC-1, AC-6: newest first above the ordinary line, with ids of their own. Closing one leaves the others and the
    // ordinary message; the focus goes to the x of the next older one, else to the one above, else to the layout.
    [Fact]
    public async Task View_Warnings_NewestFirst_CloseMovesTheFocus()
    {
        data.CreateState();
        int gone = 0, focusCalls = 0;
        IRenderedComponent<StatusBarView> bar = data.Bunit.Render<StatusBarView>(p => p.Add(v => v.OnButtonGone, () => gone++));
        RecoveryPathList paths = new(["/notes/a\nb.md"], ["/notes/c.md"]);
        foreach (string text in new[] { "First", "Second", "Third", "Fourth" })
        {
            data.StatusBar.ShowRecovery(text, "red", paths);
        }
        data.StatusBar.Show("Saved.", "accent");
        bar.WaitForAssertion(() => Assert.Equal(["Fourth", "Third", "Second", "First", "Saved."], Texts()), Wait);
        string[] ids = bar.FindAll("footer [id]").Select(e => e.Id!).ToArray();
        Assert.Equal(ids.Length, ids.Distinct(StringComparer.Ordinal).Count());
        Assert.All(bar.FindAll("footer [aria-describedby]"), e =>
            Assert.All(e.GetAttribute("aria-describedby")!.Split(' '), id => Assert.Contains(id, ids)));
        Assert.All(bar.FindAll("button.recovery-close"), x =>
        {
            Assert.Equal("button", x.GetAttribute("type"));
            Assert.Equal(StatusBarView.CloseText, x.GetAttribute("aria-label"));
        });
        // The description tells the x of one warning from the others.
        Assert.Equal(["Fourth", "Third", "Second", "First"], bar.FindAll("button.recovery-close")
            .Select(x => bar.Find("#" + x.GetAttribute("aria-describedby")).TextContent).ToArray());

        // A middle one: the next older one gets the focus.
        await AssertCloseFocuses("Third", "Second", ["Fourth", "Second", "First", "Saved."]);
        // The oldest one: the one above it.
        await AssertCloseFocuses("First", "Second", ["Fourth", "Second", "Saved."]);
        await AssertCloseFocuses("Fourth", "Second", ["Second", "Saved."]);
        Assert.Equal(0, gone);

        // The last one: Main puts the focus on the layout.
        await Close("Second");
        bar.WaitForAssertion(() => Assert.Equal(["Saved."], Texts()), Wait);
        bar.WaitForAssertion(() => Assert.Equal(1, gone), Wait);

        string[] Texts() => bar.FindAll("footer p.main-status").Select(p => p.TextContent).ToArray();

        IElement CloseButton(string text) => bar.FindAll(".recovery-warning")
            .Single(w => w.QuerySelector("p.main-status")!.TextContent == text).QuerySelector("button.recovery-close")!;

        Task Close(string text) => StaleClick.FireAsync(bar, () => CloseButton(text), x => x.ClickAsync(new MouseEventArgs()));

        async Task AssertCloseFocuses(string text, string next, string[] left)
        {
            await Close(text);
            bar.WaitForAssertion(() => Assert.Equal(left, Texts()), Wait);
            long id = data.StatusBar.Shown.Warnings.Single(w => w.Text == next).Id;
            focusCalls++;
            bar.WaitForAssertion(() =>
            {
                string[] focused = data.JsCalls("Blazor._internal.domWrapper.focus")
                    .Select(call => Assert.IsType<ElementReference>(call.Arguments[0]).Id).ToArray();
                Assert.Equal(focusCalls, focused.Length);
                Assert.Equal(bar.Instance.CloseButtons[id].Id, focused[^1]);
            }, Wait);
        }
    }

    // 1148 AC-2, AC-9: the warnings' live region is there before any warning; it, the ordinary line and the Undo
    // announcement are the only ones. Each warning adds one element, an equal text too; nothing else adds one.
    [Fact]
    public void View_Warnings_AnnouncedOnceInTheirOwnRegion()
    {
        data.CreateState();
        IRenderedComponent<StatusBarView> bar = data.Bunit.Render<StatusBarView>();
        AssertRegions();
        Assert.Empty(bar.FindAll(".recovery-announcement p"));

        data.StatusBar.ShowRecovery("Same text", "red", RecoveryPathList.Empty);
        bar.WaitForAssertion(() => Assert.Equal(["Same text"], Announced()), Wait);
        AssertRegions();

        long second = data.StatusBar.ShowRecovery("Same text", "red", RecoveryPathList.Empty);
        bar.WaitForAssertion(() => Assert.Equal(["Same text", "Same text"], Announced()), Wait);

        data.StatusBar.Show("Saved.", "accent");
        bar.WaitForAssertion(() => Assert.Equal("Saved.", bar.Find("p.main-status.cut").TextContent), Wait);
        Assert.Equal(["Same text", "Same text"], Announced());

        data.StatusBar.CloseWarning(second);
        bar.WaitForAssertion(() => Assert.Equal(["Same text"], Announced()), Wait);

        string[] Announced() => bar.FindAll(".recovery-announcement p").Select(p => p.TextContent).ToArray();

        void AssertRegions()
        {
            Assert.Equal(["main-status", "visually-hidden", "visually-hidden"],
                bar.FindAll("[role=status]").Select(e => e.ClassList[0]).ToArray());
            IElement region = bar.Find(".recovery-announcement");
            Assert.Null(region.Closest("footer"));
            Assert.Equal("false", region.GetAttribute("aria-atomic"));
            Assert.Single(bar.FindAll("p.undo-announcement[role=status]"));
        }
    }

    // 1148 AC-3, AC-10: a coded path shows hidden and direction characters as codes and the rest readable, decodes to
    // the exact path, and names its help.
    [Theory]
    [InlineData("/n/M\u00FCller's & Co\n.md", "\"/n/M\u00FCller's & Co\\n.md\"")]
    [InlineData("/n/a\"b\\c\u202Egpj.md", "\"/n/a\\\"b\\\\c\\u202Egpj.md\"")]
    [InlineData("/n/\u2066d\u200Be.md", "\"/n/\\u2066d\\u200Be.md\"")]
    [InlineData("/n/a\tb\r\b\f.md", "\"/n/a\\u0009b\\u000D\\u0008\\u000C.md\"")]
    [InlineData("/n/\U0001F600\n.md", "\"/n/\\uD83D\\uDE00\\n.md\"")]
    public void RecoveryPaths_CodedPath_ReadableAndReversible(string path, string shown)
    {
        IRenderedComponent<RecoveryPaths> paths = data.Bunit.Render<RecoveryPaths>(p => p
            .Add(c => c.Id, 7).Add(c => c.Paths, new RecoveryPathList([path])));

        IElement input = paths.Find("label input[readonly]");
        string value = Assert.IsType<string>(input.GetAttribute("value"));
        Assert.Equal(shown, value);
        Assert.Equal(path, System.Text.Json.JsonSerializer.Deserialize<string>(value));
        IElement help = paths.Find("#" + input.GetAttribute("aria-describedby"));
        Assert.Null(help.Closest("label"));
        Assert.Equal(RecoveryPaths.HelpText, help.TextContent);
        foreach (string part in new[] { "outer quotes", @"\\ is", @"\n is", @"\uXXXX is" })
        {
            Assert.Contains(part, help.TextContent, StringComparison.Ordinal);
        }
    }

    // 1148 AC-10: half of a surrogate pair, which a Windows file name can hold, shows as its own code, not as U+FFFD.
    [Fact]
    public void Coded_LoneSurrogates_KeepTheirCodes()
    {
        string path = "C:\\n\\" + (char)0xD83D + "a" + (char)0xDE00 + ".md";

        Assert.False(RecoveryPathList.IsLiteral(path));
        Assert.Equal(@"""C:\\n\\\uD83Da\uDE00.md""", RecoveryPathList.Coded(path));
    }

    // 1148 AC-3: a readable path with an umlaut, ' and & shows as it is, without help.
    [Fact]
    public void RecoveryPaths_LiteralPath_ShownAsItIs()
    {
        const string Path = "/n/M\u00FCller's & Co.md";
        IRenderedComponent<RecoveryPaths> paths = data.Bunit.Render<RecoveryPaths>(p => p
            .Add(c => c.Paths, new RecoveryPathList([Path])));

        Assert.Equal(Path, paths.Find("input[readonly]").GetAttribute("value"));
        Assert.Null(paths.Find("input[readonly]").GetAttribute("aria-describedby"));
        Assert.Empty(paths.FindAll("label, .recovery-help, .recovery-mark"));
    }

    // 1148 AC-4, AC-13: both marks, each tied to its own field; a coded field names its mark and its help.
    [Fact]
    public void RecoveryPaths_MarksChangedAndNotChecked()
    {
        IRenderedComponent<RecoveryPaths> paths = data.Bunit.Render<RecoveryPaths>(p => p.Add(c => c.Paths,
            new RecoveryPathList(["/n/ok.md", "/n/a\nb.md"], ["/n/refused.tmp", "/n/ok.md"], ["/n/a\nb.md"])));

        Assert.Equal(["", RecoveryPaths.ChangedText + "|" + RecoveryPaths.HelpText, RecoveryPaths.NotCheckedText],
            paths.FindAll("input").Select(input => string.Join('|', (input.GetAttribute("aria-describedby") ?? string.Empty)
                .Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(id => paths.Find("#" + id).TextContent))).ToArray());
        Assert.Equal("Recovery path 3 of 3", paths.FindAll("input")[2].GetAttribute("aria-label"));
        Assert.Empty(paths.FindAll("label .recovery-mark"));
    }

    // 1077 AC-10, AC-11: the button reads Undo next to the Done's own message and names the todo next to another one;
    // hostile text is one encoded line.
    [Fact]
    public void View_Offer_NamesTheTodoNextToAnotherMessage()
    {
        data.CreateState();
        IRenderedComponent<StatusBarView> bar = data.Bunit.Render<StatusBarView>();
        const string Raw = "<b>call</b>\nAnna";
        string shown = DesktopText.OneLine(Raw);
        TodoItem done = new TodoItem(Guid.NewGuid(), Raw, DesktopFixture.Today, DateTime.UnixEpoch);

        data.StatusBar.ShowDone("Done: x", "accent", DoneUndo.ForStored(done, false, null, null));

        bar.WaitForAssertion(() => Assert.Equal("Undo", bar.Find("button.undo-done").TextContent), Wait);
        data.StatusBar.Show("Saved.", "accent");
        bar.WaitForAssertion(() => Assert.Equal("Undo: " + shown, bar.Find("button.undo-done").TextContent), Wait);
        Assert.Equal("Undo: " + shown, bar.Find("button.undo-done").GetAttribute("aria-label"));
        Assert.Equal(": " + shown, bar.Find("button.undo-done span.cut").TextContent);
        Assert.Empty(bar.FindAll("b"));
        Assert.Equal("Saved.", bar.Find("p.main-status").TextContent);
    }

    // 618 AC-3: the recovery warning's text keeps two adjacent spaces, with nothing before or after it.
    [Fact]
    public void View_Recovery_KeepsConsecutiveSpaces()
    {
        data.CreateState();
        IRenderedComponent<StatusBarView> bar = data.Bunit.Render<StatusBarView>();
        string text = "Readable history may remain: /tmp/Notes  store/.history/Plan/x.md";

        data.StatusBar.ShowRecovery(text, "red", RecoveryPathList.Empty);

        bar.WaitForAssertion(() => Assert.Single(bar.FindAll("footer.status-bar.recovery")), Wait);
        string shown = bar.Find("p.main-status.recovery-status").TextContent;
        Assert.Equal(text, shown);
        Assert.Contains("/tmp/Notes  store/.history/Plan/x.md", shown, StringComparison.Ordinal);
    }

    // 618 AC-1, AC-2: the recovery warning keeps every space (pre-wrap) and still wraps long paths; no rule whose
    // selector names recovery-status sets white-space to anything else (rules inside @media included).
    [Fact]
    public void AppCss_RecoveryStatus_KeepsSpacesAndWraps()
    {
        string css = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "app.css"));

        string block = Block(css, "\n.status-bar .recovery-status {");
        Assert.Contains("white-space: pre-wrap;", block, StringComparison.Ordinal);
        Assert.Contains("overflow-wrap: anywhere;", block, StringComparison.Ordinal);
        Assert.DoesNotContain("white-space: normal;", block, StringComparison.Ordinal);

        int rules = 0;
        int start = 0;
        for (int open = css.IndexOf('{'); open >= 0; open = css.IndexOf('{', open + 1))
        {
            // The selector runs from the previous brace (or comment end) to this one; the body to the next brace.
            string selector = css[start..open];
            int comment = selector.LastIndexOf("*/", StringComparison.Ordinal);
            selector = comment >= 0 ? selector[(comment + 2)..] : selector;
            int next = css.IndexOfAny(['{', '}'], open + 1);
            string body = css[(open + 1)..(next < 0 ? css.Length : next)];
            if (selector.Contains("recovery-status", StringComparison.Ordinal))
            {
                rules++;
                foreach (string declaration in body.Split(';'))
                {
                    string[] parts = declaration.Split(':', 2);
                    if (parts.Length == 2 && parts[0].Trim() == "white-space")
                    {
                        Assert.Equal("pre-wrap", parts[1].Trim());
                    }
                }
            }

            // After a nested '{' (an @media block) the next selector starts right after this brace.
            start = next < 0 || css[next] == '{' ? open + 1 : next + 1;
        }

        Assert.True(rules >= 1);
    }

    // AC-7, 1148 AC-2, AC-8: the window is a column. The layout takes what the bar leaves; the bar is at least one line
    // high and at most half the window, where the warnings scroll above the ordinary line.
    [Fact]
    public void AppCss_ColumnLayout_BarTakesOnlyItsHeight()
    {
        string css = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "app.css"));

        string bar = Block(css, "\n.status-bar {");
        Assert.DoesNotContain("position: fixed;", bar, StringComparison.Ordinal);
        Assert.Contains("flex: none;", bar, StringComparison.Ordinal);
        Assert.Contains("min-height: var(--status-bar-height);", bar, StringComparison.Ordinal);
        string app = Block(css, "\napp {");
        Assert.Contains("display: flex;", app, StringComparison.Ordinal);
        Assert.Contains("flex-direction: column;", app, StringComparison.Ordinal);
        string layout = Block(css, "\n.layout {");
        Assert.Contains("flex: 1 1 0;", layout, StringComparison.Ordinal);
        Assert.Contains("min-height: 0;", layout, StringComparison.Ordinal);
        Assert.DoesNotContain("padding-bottom: 50vh", css, StringComparison.Ordinal);
        Assert.Contains("max-height: 50vh;", Block(css, "\n.status-bar.recovery {"), StringComparison.Ordinal);
        string warnings = Block(css, "\n.recovery-warnings {");
        Assert.Contains("max-height: calc(50vh - var(--status-bar-height));", warnings, StringComparison.Ordinal);
        Assert.Contains("overflow-y: auto;", warnings, StringComparison.Ordinal);
        Assert.Contains("--status-bar-height:", css, StringComparison.Ordinal);
    }

    // AC-3: no component keeps a result line of its own; only StatusBarView draws p.main-status.
    [Fact]
    public void Razor_MovedLinesAreGone_OnlyTheBarDrawsMainStatus()
    {
        string folder = Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder);
        string[] moved =
        [
            "triage-status", "saved-search-result", "pinned-result", "sensitive-result", "note-entry-result",
            "board-result", "topic-result", "create-note-result", "add-result", "meeting-todo-result", "decision-copied",
            "similar-result", "review-result", "digest-result", "search-save-result", "times-result", "theme-result",
            "settings-result", "outlook-result", "fetch-titles-result", "screenshot-result", "repository-result",
            "pro-result", "class=\"result", "class=\"status ", "class=\"status\"",
        ];
        foreach (string file in Directory.GetFiles(folder, "*.razor"))
        {
            string razor = File.ReadAllText(file);
            foreach (string name in moved)
            {
                Assert.False(razor.Contains(name, StringComparison.Ordinal), Path.GetFileName(file) + ": " + name);
            }

            Assert.Equal(
                Path.GetFileName(file) == "StatusBarView.razor",
                razor.Contains("main-status", StringComparison.Ordinal));
        }
    }

    // AC-6: the lines the spec keeps stay in their panels.
    [Theory]
    [InlineData("NotesPanel.razor", "import-result")]
    [InlineData("SettingsPanel.razor", "update-mode")]
    [InlineData("SettingsPanel.razor", "update-last")]
    [InlineData("SettingsPanel.razor", "pro-state")]
    [InlineData("Main.razor", "decision-clash")]
    [InlineData("Main.razor", "<CrashHintBar")]
    [InlineData("Main.razor", "Loading…")]
    [InlineData("BoardPanel.razor", "Loading…")]
    public void Razor_KeptLinesStayInTheirPanels(string file, string text)
    {
        string razor = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, file));

        Assert.Contains(text, razor, StringComparison.Ordinal);
    }

    // AC-6: Loading… renders in its place, not in the bar.
    [Fact]
    public void Main_WhileLoading_LoadingLineStaysOutOfTheBar()
    {
        data.CreateState();

        IRenderedComponent<Main> cut = data.Bunit.Render<Main>();

        Assert.Equal("Loading…", cut.Find("p.loading").TextContent);
        Assert.Null(cut.Find("p.loading").Closest("footer"));
        Assert.Equal(string.Empty, data.StatusBar.Text);
    }

    private static string Block(string css, string start)
    {
        int at = css.IndexOf(start, StringComparison.Ordinal);
        Assert.True(at >= 0, start);
        return css[at..css.IndexOf('}', at)];
    }
}
