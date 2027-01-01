using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Context.Tests;

// Job 1182 AC-5, AC-6, AC-11 (job 1184 AC-3, AC-4: the title, the frame and the todo-style box): the habits widget
// in the bundled editor.js, run in Jint (no browser, no DOM) through the habitsJson and habitsWidgetTest hooks, and
// the sources and built files it needs.
public sealed class HabitsBundleTests : IClassFixture<EditorBundle>
{
    private const string Habits =
        "{\"habits\":[{\"id\":\"h1\",\"name\":\"Walk\",\"ticked\":true},{\"id\":\"h2\",\"name\":\"<b>x</b>\",\"ticked\":false}]}";

    private const string Daily = "# Thursday⟦\n\n{{habits}}\n\nNotes\n";

    private readonly EditorBundle bundle;

    public HabitsBundleTests(EditorBundle bundle)
    {
        this.bundle = bundle;
    }

    private sealed record Applied(string Shown, string? Text, bool Accepted, string Markdown, bool SameDoc, int UndoBefore, int UndoAfter, bool Changed);

    // habitsJson types " x" at the document's end first, so each markdown ends in a line other than the one under test.
    private Applied Apply(string markdown, string? json)
    {
        string call = "ContextEditor.habitsJson(" + JsonSerializer.Serialize(markdown) + ", "
            + (json is null ? "null" : JsonSerializer.Serialize(json)) + ")";
        using JsonDocument outer = JsonDocument.Parse(bundle.Json(call));
        using JsonDocument doc = JsonDocument.Parse(outer.RootElement.GetString()!);
        JsonElement root = doc.RootElement;
        JsonElement text = root.GetProperty("text");
        return new Applied(
            root.GetProperty("shown").GetString()!,
            text.ValueKind == JsonValueKind.Null ? null : text.GetString(),
            root.GetProperty("accepted").GetBoolean(),
            root.GetProperty("markdown").GetString()!,
            root.GetProperty("sameDoc").GetBoolean(),
            root.GetProperty("undoBefore").GetInt32(),
            root.GetProperty("undoAfter").GetInt32(),
            root.GetProperty("changed").GetBoolean());
    }

    // The habitsWidgetTest result for markdown and json against a fake document, as a cloned JSON element.
    private JsonElement Widget(string markdown, string json, string? again = null)
    {
        string result = bundle.Json("""
            (() => {
              const element = tag => ({
                tagName: tag.toUpperCase(), className: "", contentEditable: "inherit", textContent: "", children: [],
                listeners: [], attributes: {},
                appendChild(child) { this.children.push(child); return child; },
                addEventListener(type, listener) { this.listeners.push({ type, listener }); },
                setAttribute(name, value) { this.attributes[name] = String(value); },
              });
              globalThis.document = { createElement: element };
              try {
                return ContextEditor.habitsWidgetTest(
            """ + JsonSerializer.Serialize(markdown) + ", " + JsonSerializer.Serialize(json) + ", "
            + (again is null ? "null" : JsonSerializer.Serialize(again)) + """
            );
              } finally {
                delete globalThis.document;
              }
            })()
            """);
        using JsonDocument outer = JsonDocument.Parse(result);
        using JsonDocument doc = JsonDocument.Parse(outer.RootElement.GetString()!);
        return doc.RootElement.Clone();
    }

    private static string[] Strings(JsonElement array) => array.EnumerateArray().Select(e => e.GetString()!).ToArray();

    // AC-5: the habits draw over the {{habits}} line without changing the document, the Markdown or the undo history;
    // the line stays in the saved text.
    [Fact]
    public void SetHabits_DrawsWidget_DocAndUndoUnchanged()
    {
        Applied applied = Apply(Daily, Habits);

        Assert.Equal("widget", applied.Shown);
        Assert.Equal("{{habits}}", applied.Text);
        Assert.True(applied.Accepted);
        Assert.True(applied.SameDoc);
        Assert.False(applied.Changed);
        Assert.Equal(applied.UndoBefore, applied.UndoAfter);
        Assert.True(applied.UndoBefore > 0);
        Assert.Contains("\n{{habits}}\n", applied.Markdown, StringComparison.Ordinal);
        Assert.Equal("# Thursday\n\n{{habits}}\n\nNotes x\n", applied.Markdown);
    }

    // AC-6: without habits (null) or with a caret on the line the source shows as text; malformed JSON is refused.
    [Fact]
    public void SetHabits_NullCaretOrMalformed_SourceShown()
    {
        Assert.Equal("source", Apply(Daily, null).Shown);
        Assert.Equal("source", Apply("# Thursday\n\n{{hab⟦its}}\n\nEnd\n", Habits).Shown);

        foreach (string bad in new[] { "[]", "{\"habits\":[{\"id\":\"x1\",\"name\":\"A\",\"ticked\":true}]}",
            "{\"habits\":[{\"id\":\"h1\",\"name\":\"\",\"ticked\":true}]}", "{\"habits\":[{\"id\":\"h1\",\"name\":\"A\",\"ticked\":1}]}",
            "{\"habits\":[{\"id\":\"h1\",\"name\":\"" + new string('a', 61) + "\",\"ticked\":true}]}", "not json" })
        {
            Applied refused = Apply(Daily, bad);
            Assert.False(refused.Accepted);
            Assert.Equal("source", refused.Shown);
            Assert.True(refused.SameDoc);
        }
    }

    // AC-6: a {{habits}} line in a code block, or with other text on it, stays plain text; no line means no widget.
    [Fact]
    public void SetHabits_CodeBlockOrOtherText_NoWidget()
    {
        Applied code = Apply("# Day⟦\n\n```\n{{habits}}\n```\n\nEnd\n", Habits);
        Assert.Equal("none", code.Shown);
        Assert.Contains("```\n{{habits}}\n```", code.Markdown, StringComparison.Ordinal);

        Assert.Equal("none", Apply("# Day⟦\n\nSee {{habits}} here\n", Habits).Shown);
        Assert.Equal("none", Apply("# Day⟦\n\nNotes\n", Habits).Shown);
        Applied spaced = Apply("# Day⟦\n\n  {{habits}}  \n\nEnd\n", Habits);
        Assert.Equal("widget", spaced.Shown);
        Assert.True(spaced.SameDoc);
    }

    // AC-5, AC-11: one checkbox per habit, names as textContent (<b>x</b> shows those characters, no child element); a
    // change calls OnHabitToggled with the id and the new tick, and never changes the document or marks it dirty.
    // Job 1184 AC-3: the small Habits title comes first, then the labels, each still a real checkbox.
    [Fact]
    public void Widget_CheckboxesCallOnHabitToggled_DocUnchanged()
    {
        JsonElement root = Widget(Daily, Habits);

        JsonElement div = root.GetProperty("dom");
        Assert.Equal("DIV", div.GetProperty("tag").GetString());
        Assert.Equal("habits", div.GetProperty("className").GetString());
        Assert.Equal("false", div.GetProperty("contentEditable").GetString());
        Assert.Equal(["mousedown"], Strings(div.GetProperty("listeners")));
        JsonElement[] children = div.GetProperty("children").EnumerateArray().ToArray();
        Assert.Equal(3, children.Length);
        AssertTitle(children[0]);
        JsonElement[] labels = children[1..];
        Assert.All(labels, l => Assert.Equal("habit", l.GetProperty("className").GetString()));
        Assert.All(labels, l => Assert.Equal("LABEL", l.GetProperty("tag").GetString()));
        JsonElement[] boxes = labels.Select(l => l.GetProperty("children")[0]).ToArray();
        Assert.All(boxes, b => Assert.Equal("checkbox", b.GetProperty("type").GetString()));
        Assert.Equal([true, false], boxes.Select(b => b.GetProperty("checked").GetBoolean()));
        Assert.Equal(["h1", "h2"], boxes.Select(b => b.GetProperty("attributes").GetProperty("data-id").GetString()));
        Assert.All(boxes, b => Assert.Equal(["change"], Strings(b.GetProperty("listeners"))));
        JsonElement[] names = labels.Select(l => l.GetProperty("children")[1]).ToArray();
        Assert.Equal(["Walk", "<b>x</b>"], names.Select(n => n.GetProperty("textContent").GetString()));
        Assert.All(names, n => Assert.Empty(n.GetProperty("children").EnumerateArray()));
        Assert.All(names, n => Assert.Equal("habit-name", n.GetProperty("className").GetString()));

        Assert.Equal(
            [["OnHabitToggled", "h1", "False"], ["OnHabitToggled", "h2", "True"]],
            root.GetProperty("calls").EnumerateArray().Select(c => c.EnumerateArray().Select(a => a.ToString()).ToArray()).ToArray());
        Assert.False(root.GetProperty("dirty").GetBoolean());
        Assert.Equal("# Thursday\n\n{{habits}}\n\nNotes\n", root.GetProperty("markdown").GetString());
    }

    private static bool[] CheckedAfter(JsonElement root) =>
        root.GetProperty("checkedAfter").EnumerateArray().Select(e => e.GetBoolean()).ToArray();

    // Round 2: a tick that was refused or failed sends the stored JSON again, with the same key, so ProseMirror keeps
    // the flipped boxes; setHabits puts the stored ticks back on them.
    [Fact]
    public void Widget_SameJsonAgainAfterFlip_ShowsStoredTicks()
    {
        JsonElement root = Widget(Daily, Habits);

        Assert.True(root.GetProperty("sameKey").GetBoolean());
        Assert.Equal([true, false], CheckedAfter(root));
    }

    // Round 2: a saved tick changes no key (the drawn widget and its focused box stay) and sets the boxes in place; a
    // rename or a problem changes the key, so the widget is drawn again.
    [Fact]
    public void Widget_TicksChangeNoKey_NamesDo()
    {
        const string Flipped =
            "{\"habits\":[{\"id\":\"h1\",\"name\":\"Walk\",\"ticked\":false},{\"id\":\"h2\",\"name\":\"<b>x</b>\",\"ticked\":true}]}";
        JsonElement saved = Widget(Daily, Habits, Flipped);
        Assert.True(saved.GetProperty("sameKey").GetBoolean());
        Assert.Equal([false, true], CheckedAfter(saved));

        const string Renamed =
            "{\"habits\":[{\"id\":\"h1\",\"name\":\"Run\",\"ticked\":true},{\"id\":\"h2\",\"name\":\"<b>x</b>\",\"ticked\":false}]}";
        Assert.False(Widget(Daily, Habits, Renamed).GetProperty("sameKey").GetBoolean());
        Assert.False(Widget(Daily, Habits, "{\"problem\":\"Can't read habits.json.\"}").GetProperty("sameKey").GetBoolean());
    }

    // Round 2 nit: setHabits itself needs a real editor view, which Jint has none of, so its source is held to putting
    // the ticks on the drawn widgets (the hook above calls syncHabitBoxes on its own).
    [Fact]
    public void SetHabits_PutsTicksOnDrawnWidgets()
    {
        string view = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "editor", "src", "view.js"))
            .ReplaceLineEndings("\n");
        int start = view.IndexOf("export function setHabits(", StringComparison.Ordinal);
        Assert.True(start >= 0);
        string body = view[start..view.IndexOf("\n}\n", start, StringComparison.Ordinal)];

        Assert.Contains(
            "for (const dom of editor.view.dom.querySelectorAll(\"div.habits\")) {\n    syncHabitBoxes(dom, habits);\n  }",
            body, StringComparison.Ordinal);
    }

    // A mousedown on the widget's own box moves the caret onto the {{habits}} line (its source shows then), without
    // changing the text.
    [Fact]
    public void Widget_MouseDown_CaretToLine()
    {
        JsonElement root = Widget(Daily, Habits);

        Assert.Equal(1, root.GetProperty("prevented").GetInt32());
        Assert.Equal(1, root.GetProperty("focused").GetInt32());
        Assert.Equal("{{habits}}", root.GetProperty("caretText").GetString());
        Assert.False(root.GetProperty("dirty").GetBoolean());
    }

    // Job 1184 round 2: a mousedown on the Habits title acts as one on the frame's background; one on a habit's label
    // is left to the checkbox (no caret move), so only the box and its name tick.
    [Fact]
    public void Widget_MouseDownOnTitle_CaretToLine_OnHabitNot()
    {
        JsonElement root = Widget(Daily, Habits);

        Assert.Equal(1, root.GetProperty("titlePrevented").GetInt32());
        Assert.Equal(0, root.GetProperty("labelPrevented").GetInt32());
        Assert.Equal("{{habits}}", root.GetProperty("caretText").GetString());
        Assert.False(root.GetProperty("dirty").GetBoolean());

        JsonElement none = Widget(Daily, "{\"habits\":[]}");
        Assert.Equal(1, none.GetProperty("titlePrevented").GetInt32());
        Assert.Equal(JsonValueKind.Null, none.GetProperty("labelPrevented").ValueKind);
    }

    // Job 1184 AC-3: the widget's first child, the small Habits title (fixed text, no child element).
    private static void AssertTitle(JsonElement title)
    {
        Assert.Equal("P", title.GetProperty("tag").GetString());
        Assert.Equal("habits-title", title.GetProperty("className").GetString());
        Assert.Equal("Habits", title.GetProperty("textContent").GetString());
        Assert.Empty(title.GetProperty("children").EnumerateArray());
        Assert.Empty(title.GetProperty("listeners").EnumerateArray());
    }

    // The problem and the no-habits texts; job 1184 AC-6: with the same title (and so the same frame) as the habits.
    [Fact]
    public void Widget_ProblemAndNone()
    {
        JsonElement problem = Widget(Daily, "{\"problem\":\"Can't read habits.json.\"}").GetProperty("dom");
        Assert.Equal("habits", problem.GetProperty("className").GetString());
        JsonElement[] problemChildren = problem.GetProperty("children").EnumerateArray().ToArray();
        Assert.Equal(2, problemChildren.Length);
        AssertTitle(problemChildren[0]);
        JsonElement line = problemChildren[1];
        Assert.Equal("habits-problem red", line.GetProperty("className").GetString());
        Assert.Equal("Can't read habits.json.", line.GetProperty("textContent").GetString());

        JsonElement none = Widget(Daily, "{\"habits\":[]}").GetProperty("dom");
        Assert.Equal("habits", none.GetProperty("className").GetString());
        JsonElement[] noneChildren = none.GetProperty("children").EnumerateArray().ToArray();
        Assert.Equal(2, noneChildren.Length);
        AssertTitle(noneChildren[0]);
        JsonElement grey = noneChildren[1];
        Assert.Equal("habits-none grey", grey.GetProperty("className").GetString());
        Assert.Equal("No habits yet. Add them in Settings.", grey.GetProperty("textContent").GetString());
    }

    // The stylesheets hold the widget's rules, the bundle the hooks and setHabits; habits.js makes no markup of text.
    [Fact]
    public void Sources_HoldTheWidget()
    {
        string desktop = Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder);
        string Read(params string[] parts) => File.ReadAllText(Path.Combine([desktop, .. parts]));
        foreach (string css in new[] { Read("editor", "src", "editor.css"), Read("wwwroot", "editor", "editor.css") })
        {
            Assert.Contains(".note-editor-body .habits-source-hidden {\n  display: none;\n}", css.ReplaceLineEndings("\n"), StringComparison.Ordinal);
            Assert.Contains(".note-editor-body .habits {", css, StringComparison.Ordinal);
            Assert.Contains(".note-editor-body .habits .habits-problem {\n  color: var(--red);\n}", css.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        }

        string built = Read("wwwroot", "editor", "editor.js");
        Assert.Contains("habitsJson", built, StringComparison.Ordinal);
        Assert.Contains("setHabits", built, StringComparison.Ordinal);
        string habits = Read("editor", "src", "habits.js");
        foreach (string forbidden in new[] { "innerHTML", "outerHTML", "insertAdjacentHTML", "document.", "eval(", "new Function" })
        {
            Assert.DoesNotContain(forbidden, habits, StringComparison.Ordinal);
        }
    }

    // The rules of a stylesheet whose selector names .habits, comments left out, one after another.
    private static string HabitsRules(string css)
    {
        string bare = Regex.Replace(css, @"/\*.*?\*/", "", RegexOptions.Singleline);
        StringBuilder rules = new StringBuilder();
        foreach (Match rule in Regex.Matches(bare, @"[^{}]*\{[^{}]*\}"))
        {
            string selector = rule.Value[..rule.Value.IndexOf('{', StringComparison.Ordinal)];
            if (selector.Contains(".habits", StringComparison.Ordinal))
            {
                rules.Append(rule.Value.Trim()).Append('\n');
            }
        }

        return rules.ToString();
    }

    // Job 1184 AC-4: in both stylesheets the box is the real checkbox drawn as the todo box (appearance none, the
    // ☐ and, checked, ☑ glyphs of .task-box), the habits stand in one column in a thin theme-coloured frame, the box
    // keeps a visible focus ring, a long name wraps beside it, and no habits rule has a fixed colour.
    [Fact]
    public void Css_TodoBoxFrameColumnFocusAndThemeColoursOnly()
    {
        string desktop = Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder);
        string[] files =
        [
            Path.Combine(desktop, "editor", "src", "editor.css"),
            Path.Combine(desktop, "wwwroot", "editor", "editor.css"),
        ];
        foreach (string file in files)
        {
            string css = File.ReadAllText(file).ReplaceLineEndings("\n");
            string rules = HabitsRules(css);
            Assert.Contains(".note-editor-body .habits {\n  border: 1px solid var(--line);", rules, StringComparison.Ordinal);
            Assert.Matches(@"\.note-editor-body \.habits \{[^}]*flex-direction: column;", rules);
            Assert.Matches(@"\.note-editor-body \.habits \.habits-title \{[^}]*color: var\(--grey\);", rules);
            Assert.Matches(@"\.note-editor-body \.habits \.habit input \{[^}]*\bappearance: none;", rules);
            Assert.Matches(@"\.note-editor-body \.habits \.habit input::before \{\s*content: ""\\2610"";", rules);
            Assert.Matches(@"\.note-editor-body \.habits \.habit input:checked::before \{\s*content: ""\\2611"";", rules);
            Assert.Matches(@"\.note-editor-body \.habits \.habit input:focus-visible \{[^}]*outline: 2px solid var\(--accent-strong\);", rules);
            Assert.Matches(@"\.note-editor-body \.habits \.habit-name \{[^}]*overflow-wrap: anywhere;", rules);
            Assert.Matches(@"\.note-editor-body \.habits \.habit \{[^}]*align-items: flex-start;", rules);
            // Round 2: a row is only as wide as its box and name, and the frame keeps the block spacing below it.
            Assert.Matches(@"\.note-editor-body \.habits \.habit \{[^}]*align-self: flex-start;", rules);
            Assert.Matches(@"\.note-editor-body \.habits \{[^}]*margin: 0\.25em 0 10px;", rules);
            Assert.DoesNotMatch(@"#[0-9a-fA-F]{3,8}\b|\brgba?\(|\bhsla?\(", rules);
            // The todo box draws the same two glyphs.
            Assert.Contains(".note-editor-body .task-box::before {\n  content: \"\\2610\";\n}", css, StringComparison.Ordinal);
            Assert.Contains(".note-editor-body li.task.done > .task-box::before {\n  content: \"\\2611\";\n}", css, StringComparison.Ordinal);
        }
    }
}
