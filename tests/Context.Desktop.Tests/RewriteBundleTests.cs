using System.Text.Json;

namespace Context.Tests;

// Job 1116: the rewrite popup and the replacement of a passage in the bundled editor.js, run in Jint (no browser) through
// the rewrittenJson and rewritePopupTest hooks. ⟦ ⟧ mark the selection.
public sealed class RewriteBundleTests : IClassFixture<EditorBundle>
{
    private const string Selected = "One ⟦two⟧ three\n";

    // A document with just what the popup uses; listening() counts the listeners that are left. The popup is 30px high, and
    // the note's column shows the page from 100 to 600.
    private const string FakeDocument = """
        const region = {
          clientLeft: 0, clientWidth: 800,
          getBoundingClientRect() { return { left: 0, top: 100, right: 800, bottom: 600, width: 800, height: 500 }; },
        };
        const element = tag => ({
          tagName: tag.toUpperCase(), className: "", textContent: "", tabIndex: 0, style: {}, children: [],
          attributes: {}, listeners: {}, parentNode: null, offsetParent: null, offsetHeight: 30,
          setAttribute(name, value) { this.attributes[name] = value; },
          appendChild(child) { this.children.push(child); child.parentNode = this; return child; },
          remove() { this.parentNode.children.splice(this.parentNode.children.indexOf(this), 1); this.parentNode = null; },
          contains(other) {
            for (let node = other; node; node = node.parentNode) { if (node === this) { return true; } }
            return false;
          },
          focus() { document.activeElement = this; },
          closest(selector) { return selector === ".current-region" ? region : null; },
          getBoundingClientRect() { return { left: 0, top: 0, right: 0, bottom: 0, width: 0, height: 0 }; },
          addEventListener(type, listener) { (this.listeners[type] ??= []).push(listener); },
          fire(type, event) { for (const listener of this.listeners[type] ?? []) { listener(event); } },
        });
        const listeners = {};
        const events = {
          addEventListener(type, listener) { (listeners[type] ??= []).push(listener); },
          removeEventListener(type, listener) { listeners[type] = (listeners[type] ?? []).filter(l => l !== listener); },
          fire(type, event) { for (const listener of [...(listeners[type] ?? [])]) { listener(event); } },
          listening() { return Object.values(listeners).reduce((sum, l) => sum + l.length, 0); },
        };
        globalThis.document = { ...events, activeElement: null, body: element("body"), createElement: element, defaultView: events };
        """;

    private readonly EditorBundle bundle;

    public RewriteBundleTests(EditorBundle bundle)
    {
        this.bundle = bundle;
    }

    private sealed record Step(bool Shown, string Focus, string? Role, string? Label, string[] Buttons, string[] Titles, string[] Shortcuts, string? Top, int Calls, string[]? Last, bool Handled, string Markdown, int Undo);

    private sealed record PopupRun(Step[] Steps, int Listening);

    private sealed record Result(string? Passage, bool Replaced, string Markdown, bool Outline, string? Typed, string? Undone, string? Again);

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    // The hooks return JSON text, which bundle.Json gives as a JSON string.
    private T Run<T>(string script) => JsonSerializer.Deserialize<T>(JsonSerializer.Deserialize<string>(bundle.Json(script))!, Web)!;

    private Step[] Popup(string markdown, params string[] steps)
    {
        PopupRun run = Run<PopupRun>(
            "(() => {\n" + FakeDocument + "\ntry { return ContextEditor.rewritePopupTest(" + JsonSerializer.Serialize(markdown) + ", "
            + JsonSerializer.Serialize(steps) + "); } finally { delete globalThis.document; }\n})()");

        // A removed editor leaves no listener behind, and no step changes the text or adds an undo step.
        Assert.Equal(0, run.Listening);
        Assert.All(run.Steps, s => Assert.Equal((run.Steps[0].Markdown, 0), (s.Markdown, s.Undo)));
        return run.Steps;
    }

    private Result Replace(string markdown, string rewrite, string? sent = null, bool outline = false, string mode = "")
    {
        string arguments = string.Join(", ", new object?[] { markdown, rewrite, sent, outline, mode }.Select(a => JsonSerializer.Serialize(a)));
        return Run<Result>("ContextEditor.rewrittenJson(" + arguments + ")");
    }

    // AC-1, AC-2, AC-3: a labelled toolbar of three real buttons, only while something is selected; showing it moves no focus.
    [Fact]
    public void Popup_ShowsForASelection()
    {
        Step[] steps = Popup(Selected, "on", "caret", "select");

        Assert.Equal([true, false, true], steps.Select(s => s.Shown));
        Assert.Equal(("toolbar", "Rewrite with AI"), (steps[0].Role, steps[0].Label));
        Assert.Equal(["BUTTON:button:Clearer", "BUTTON:button:Shorter", "BUTTON:button:More formal"], steps[0].Buttons);
        Assert.All(steps, s => Assert.Equal(("editor", 0), (s.Focus, s.Calls)));
    }

    // AC-7, AC-8: off after a mount; setRewrite shows and hides it with the same editor.
    [Fact]
    public void Popup_OnlyWhileAiIsOn()
    {
        Step[] steps = Popup(Selected, "select", "key:Mod-Alt-r", "on", "off", "key:Mod-Alt-r");

        Assert.Equal([false, false, true, false, false], steps.Select(s => s.Shown));
        Assert.All(steps, s => Assert.Equal((false, "editor", 0), (s.Handled, s.Focus, s.Calls)));
    }

    // AC-2: a selection of nothing but spaces has nothing to rewrite.
    [Fact]
    public void Popup_BlankSelection_NotShown() => Assert.False(Popup("One ⟦   ⟧ three\n", "on")[0].Shown);

    // AC-2: it goes with the focus and comes back with it; moving into the popup keeps it.
    [Fact]
    public void Popup_GoesWithTheFocus()
    {
        Assert.Equal([true, false, true], Popup(Selected, "on", "blur", "focus").Select(s => s.Shown));
        Assert.Equal([true, true, false], Popup(Selected, "on", "key:Mod-Alt-r", "away").Select(s => s.Shown));
    }

    // AC-2: while the mouse still selects, the popup waits for the button to be let go.
    [Fact]
    public void Popup_WaitsForTheMouse() =>
        Assert.Equal([true, false, false, false, true], Popup(Selected, "on", "caret", "down", "select", "up").Select(s => s.Shown));

    // AC-1, AC-3: the key goes to the first button, the arrows go round, Enter and Space pick, Esc goes back.
    [Fact]
    public void Popup_Keys()
    {
        Step[] steps = Popup(
            Selected, "on", "key:Mod-Alt-r", "key:ArrowRight", "key: ", "key:ArrowLeft", "key:Enter", "key:ArrowLeft", "key:Enter",
            "key:x", "key:Escape");

        Assert.Equal(
            ["editor", "Clearer", "Shorter", "Shorter", "Clearer", "Clearer", "More formal", "More formal", "More formal", "editor"],
            steps.Select(s => s.Focus));
        Assert.Equal([0, 0, 0, 1, 1, 2, 2, 3, 3, 3], steps.Select(s => s.Calls));
        Assert.Equal(["OnRewrite", "shorter"], steps[3].Last!);
        Assert.Equal(["OnRewrite", "clearer"], steps[5].Last!);
        Assert.Equal(["OnRewrite", "formal"], steps[7].Last!);
        Assert.False(steps[8].Handled);
        Assert.All(steps.Where((_, i) => i is not (0 or 8)), s => Assert.True(s.Handled));
        Assert.True(steps[^1].Shown);
    }

    // AC-3: the buttons name the key, and the one it goes to has it for screen readers (Jint has no navigator, so not a Mac).
    [Fact]
    public void Popup_NamesItsKey()
    {
        Step step = Popup(Selected, "on")[0];

        Assert.Equal(Enumerable.Repeat("Press Ctrl+Alt+R in the text to get to these buttons", 3), step.Titles);
        Assert.Equal(["Control+Alt+R", string.Empty, string.Empty], step.Shortcuts);

        string view = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "editor", "src", "view.js"));
        Assert.Contains("const rewriteKeyTitle = onMac ? \"Cmd+Option+R\" : \"Ctrl+Alt+R\";", view, StringComparison.Ordinal);
        Assert.Contains("const rewriteKeyAria = onMac ? \"Meta+Alt+R\" : \"Control+Alt+R\";", view, StringComparison.Ordinal);
    }

    // It stands 4px below the selection's end; without room there (the column ends at 600) 4px above its start, so it covers
    // no selected line. Its place stays inside the column, below the editor bar.
    [Theory]
    [InlineData("200:300", "304px")]
    [InlineData("200:558", "562px")]
    [InlineData("200:559", "166px")]
    [InlineData("200:900", "166px")]
    [InlineData("560:590", "526px")]
    [InlineData("700:800", "562px")]
    [InlineData("20:60", "153px")]
    [InlineData("160:590", "562px")]
    [InlineData("0:900", "562px")]
    public void Popup_BelowTheSelectionElseAbove(string at, string top) =>
        Assert.Equal(top, Popup(Selected, "at:" + at, "on")[^1].Top);

    // It follows the selection while it is shown, with the focus where it was; without a popup nothing happens.
    [Theory]
    [InlineData("scroll")]
    [InlineData("resize")]
    public void Popup_PlacedAgain(string moved)
    {
        Step[] steps = Popup(
            Selected, "at:200:300", "on", "at:250:350", moved, "key:Mod-Alt-r", "at:200:590", moved, "key:Escape", "caret", moved);

        Assert.Equal(
            [null, "304px", "304px", "354px", "354px", "354px", "166px", "166px", null, null], steps.Select(s => s.Top));
        Assert.Equal(("Clearer", true), (steps[6].Focus, steps[6].Shown));
        Assert.False(steps[^1].Shown);
    }

    // AC-3: with no popup the key is the page's.
    [Fact]
    public void Key_NoSelection_NotHandled()
    {
        Step last = Popup(Selected, "on", "caret", "key:Mod-Alt-r")[^1];

        Assert.Equal((false, "editor"), (last.Handled, last.Focus));
    }

    // AC-4, AC-12: the selection as Markdown is the passage; the rewrite takes its place and nothing else changes. Undo
    // brings the passage back, redo the rewrite, and what is typed next is an undo step of its own.
    [Theory]
    [InlineData("One ⟦two three ⟧four\n", "2 3", "two three", "One 2 3 four\n")]
    [InlineData("One **bo⟦ld⟧** x\n", "**LD**", "**ld**", "One **boLD** x\n")]
    [InlineData("A ⟦**b** [l](http://a.b) #tag⟧ c\n", "B [l](http://a.b) #tag", "**b** [l](http://a.b) #tag", "A B [l](http://a.b) #tag c\n")]
    [InlineData("Pre\n\n⟦One.\n\nTwo.⟧\n\nPost\n", "Just one.", "One.\n\nTwo.", "Pre\n\nJust one.\n\nPost\n")]
    [InlineData("Pre\n\nHead ⟦One.\n\nTwo.⟧ tail\n", "A.\n\nB.", "One.\n\nTwo.", "Pre\n\nHead A.\n\nB. tail\n")]
    [InlineData("## He⟦ading⟧\n\nx\n", "- y", "ading", "## He- y\n\nx\n")]
    [InlineData("- a\n- ⟦b\n- c⟧\n- d\n", "- B\n- C", "- b\n- c", "- a\n- B\n- C\n- d\n")]
    [InlineData("- LATER ⟦send it⟧\n- d\n", "send", "send it", "- LATER send\n- d\n")]
    [InlineData("- LATER ⟦send it\n- DONE d⟧\n", "- LATER send\n- DONE D", "- LATER send it\n- DONE d", "- LATER send\n- DONE D\n")]
    [InlineData("1. ⟦a\n2. b⟧\n3. c\n", "1. A\n2. B", "1. a\n2. b", "1. A\n2. B\n3. c\n")]
    [InlineData("```js\nlet ⟦a = 1;\nlet b⟧ = 2;\n```\n", "**x**\n\n- y", "a = 1;\nlet b", "```js\nlet **x**\n\n- y = 2;\n```\n")]
    public void Replace_OnlyTheSelection_OneUndoStep(string markdown, string rewrite, string passage, string expected)
    {
        string before = markdown.Replace("⟦", string.Empty, StringComparison.Ordinal).Replace("⟧", string.Empty, StringComparison.Ordinal);

        Result result = Replace(markdown, rewrite);

        Assert.Equal((passage, true, expected), (result.Passage, result.Replaced, result.Markdown));
        Assert.Equal((before, expected), (result.Undone, result.Again));
        Assert.Equal(expected.Length + 1, result.Typed!.Length);
    }

    // AC-2, AC-12: select all is the whole note.
    [Fact]
    public void Replace_SelectAll()
    {
        Result result = Replace("⟦O⟧ne\n\n- a\n- b\n", "p", mode: "all");

        Assert.Equal(("One\n\n- a\n- b", "p\n"), (result.Passage, result.Markdown));
    }

    // AC-12: an outline note is one afterwards too, also when Claude left out the bullets.
    [Theory]
    [InlineData("- a\n- ⟦b\n- c⟧\n  - k\n- d\n", "- B\n- C", "- a\n- B\n- C\n  - k\n- d\n")]
    [InlineData("- a\n  - ⟦b\n  - c⟧\n- d\n", "- B\n- C", "- a\n  - B\n  - C\n- d\n")]
    [InlineData("- a\n- ⟦b\n- c⟧\n- d\n", "BC", "- a\n- BC\n- d\n")]
    public void Replace_Outline_StaysAnOutline(string markdown, string rewrite, string expected)
    {
        Result result = Replace(markdown, rewrite, outline: true);

        Assert.Equal((true, expected, true), (result.Replaced, result.Markdown, result.Outline));
    }

    // AC-2: a selected chip or image has no passage.
    [Theory]
    [InlineData("⟦x⟧ #tag y\n")]
    [InlineData("⟦x⟧ ![p](a.png) y\n")]
    public void Node_NoPassage(string markdown)
    {
        Result result = Replace(markdown, "p", mode: "node");

        Assert.Null(result.Passage);
        Assert.False(result.Replaced);
    }

    // AC-13: another text selected than the one sent, or a rewrite that would change text outside: nothing changes.
    [Theory]
    [InlineData("⟦One⟧ two\n", "p", "Une", false)]
    [InlineData("⟦One⟧ two\n", "- a", null, false)]
    [InlineData("a\n⟦b⟧\n", "---", null, false)]
    [InlineData("- a\n  - ⟦b\n- c⟧ x\n- d\n", "- B\n- C", null, true)]
    public void Replace_Refused_NothingChanges(string markdown, string rewrite, string? sent, bool outline)
    {
        Result result = Replace(markdown, rewrite, sent, outline);

        Assert.False(result.Replaced);
        Assert.Equal(
            markdown.Replace("⟦", string.Empty, StringComparison.Ordinal).Replace("⟧", string.Empty, StringComparison.Ordinal),
            result.Markdown);
    }

    // The page calls these three.
    [Theory]
    [InlineData("setRewrite")]
    [InlineData("rewriteSelection")]
    [InlineData("replaceSelection")]
    public void Bundle_HasTheCalls(string name) =>
        Assert.Equal("function", bundle.Json("typeof ContextEditor." + name).Trim('"'));
}
