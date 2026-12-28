using System.Text.Json;

namespace Context.Tests;

// Job 587 AC-1 to AC-7, AC-9 (the editor's part) and AC-10: collapsing bullet list items in the bundled editor.js, run
// in Jint (no browser, no DOM) through the collapseJson and listItemViewTest hooks; and AC-7's .NET filter in
// EditorInterop.OnCollapsed.
public sealed class CollapseBundleTests : IClassFixture<EditorBundle>
{
    private const string Plan = "- a⟦\n  - b\n  - c\n- d\n";

    private readonly EditorBundle bundle;

    public CollapseBundleTests(EditorBundle bundle)
    {
        this.bundle = bundle;
    }

    private sealed record Result(
        bool[] Handled, string Markdown, string[] Collapsed, string[] Parents, string Caret, bool Dirty, int Changes,
        string[] Reported, bool Hidden);

    // Runs keys on markdown (⟦ marks the caret, ⟧ the selection's end) opened with the collapsed paths.
    private Result Run(string markdown, string[] collapsed, string[] keys, bool outline = false)
    {
        string call = "ContextEditor.collapseJson(" + JsonSerializer.Serialize(markdown) + ", " + JsonSerializer.Serialize(collapsed)
            + ", " + JsonSerializer.Serialize(keys) + ", " + (outline ? "true" : "false") + ")";
        using JsonDocument outer = JsonDocument.Parse(bundle.Json(call));
        using JsonDocument doc = JsonDocument.Parse(outer.RootElement.GetString()!);
        JsonElement root = doc.RootElement;
        string[] Strings(string name) => root.GetProperty(name).EnumerateArray().Select(e => e.GetString()!).ToArray();
        return new Result(
            root.GetProperty("handled").EnumerateArray().Select(e => e.GetBoolean()).ToArray(),
            root.GetProperty("markdown").GetString()!,
            Strings("collapsed"),
            Strings("parents"),
            root.GetProperty("caret").GetString()!,
            root.GetProperty("dirty").GetBoolean(),
            root.GetProperty("changes").GetInt32(),
            Strings("reported"),
            root.GetProperty("hidden").GetBoolean());
    }

    // AC-1: only an item of a bullet list that holds a nested list has sub-items (a parent); a task item counts, an
    // ordered list's item and a leaf don't.
    [Theory]
    [InlineData("- a⟦\n  - b\n- d\n", "0.0")]
    [InlineData("- a\n  - b\n    - c⟦\n", "0.0,0.0.1.0")]
    [InlineData("- [ ] a⟦\n  - b\n", "0.0")]
    [InlineData("- a⟦\n  1. b\n", "0.0")]
    [InlineData("1. a⟦\n   - b\n", "")]
    [InlineData("- a⟦\n- d\n", "")]
    public void Parents_AreBulletItemsWithSubItems(string markdown, string parents)
    {
        Result result = Run(markdown, [], []);

        Assert.Equal(parents.Length == 0 ? [] : parents.Split(','), result.Parents);
    }

    // AC-1, AC-2, AC-3: Mod-ArrowUp collapses the item holding the caret, Mod-ArrowDown expands it; the Markdown stays
    // byte-identical, the editor clean, and neither is an undo step (Mod-z then finds nothing to undo).
    [Fact]
    public void ModArrow_CollapsesAndExpands_DocumentUnchanged_NoUndoStep()
    {
        Result collapsed = Run(Plan, [], ["Mod-ArrowUp"]);
        Assert.Equal([true], collapsed.Handled);
        Assert.Equal(["0.0"], collapsed.Collapsed);
        Assert.Equal("- a\n  - b\n  - c\n- d\n", collapsed.Markdown);
        Assert.False(collapsed.Dirty);
        Assert.Equal(0, collapsed.Changes);

        Result expanded = Run(Plan, [], ["Mod-ArrowUp", "Mod-ArrowDown", "Mod-z"]);
        Assert.Equal([true, true, false], expanded.Handled);
        Assert.Empty(expanded.Collapsed);
        Assert.Equal("- a\n  - b\n  - c\n- d\n", expanded.Markdown);
        Assert.False(expanded.Dirty);
        Assert.Equal(0, expanded.Changes);
    }

    // AC-2: the innermost item holding the caret is the one: in a leaf item, or one already in that state, the key is
    // handled and nothing changes; outside a list it is not handled.
    [Theory]
    [InlineData("- a\n  - b⟦\n- d\n", "", "Mod-ArrowUp", true, "")]
    [InlineData("- a\n  - b⟦\n- d\n", "0.0", "Mod-ArrowDown", true, "0.0")]
    [InlineData("- a⟦\n  - b\n- d\n", "0.0", "Mod-ArrowUp", true, "0.0")]
    [InlineData("- a⟦\n  - b\n- d\n", "", "Mod-ArrowDown", true, "")]
    [InlineData("- a\n  - b\n    - c⟦\n", "", "Mod-ArrowUp", true, "")]
    [InlineData("- a\n  - b⟦\n    - c\n", "", "Mod-ArrowUp", true, "0.0.1.0")]
    [InlineData("para⟦\n", "", "Mod-ArrowUp", false, "")]
    [InlineData("para⟦\n", "", "Mod-ArrowDown", false, "")]
    public void ModArrow_InnermostItem(string markdown, string opened, string key, bool handled, string after)
    {
        Result result = Run(markdown, Paths(opened), [key]);

        Assert.Equal([handled], result.Handled);
        Assert.Equal(Paths(after), result.Collapsed);
        Assert.False(result.Dirty);
        Assert.Equal(Paths(opened).SequenceEqual(Paths(after)) ? [] : ["OnCollapsed " + JsonSerializer.Serialize(Paths(after))], result.Reported);
    }

    // AC-4: collapsing an item (its toggle) while the caret is in its sub-items moves the caret to the end of the
    // item's first paragraph; with the caret elsewhere it stays.
    [Fact]
    public void Collapse_WithCaretInSubItems_MovesCaretToItem()
    {
        Result inside = Run("- a\n  - b⟦\n- d\n", [], ["toggle:0.0"]);
        Assert.Equal("- a⟦\n  - b\n- d\n", inside.Caret);
        Assert.Equal(["0.0"], inside.Collapsed);

        Result outside = Run("- a\n  - b\n- d⟦\n", [], ["toggle:0.0"]);
        Assert.Equal("- a\n  - b\n- d⟦\n", outside.Caret);
        Assert.Equal(["0.0"], outside.Collapsed);
    }

    // AC-5: Enter at the end of a collapsed item's first paragraph adds the new sibling after the item; its sub-items
    // stay inside it and it stays collapsed, in prose and in outline mode.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Enter_OnCollapsedItem_AddsSiblingAfter(bool outline)
    {
        Result result = Run(Plan, ["0.0"], ["Enter", "type:x"], outline);

        Assert.Equal([true, true], result.Handled);
        Assert.Equal("- a\n  - b\n  - c\n- x\n- d\n", result.Markdown);
        Assert.Equal("- a\n  - b\n  - c\n- x⟦\n- d\n", result.Caret);
        Assert.Equal(["0.0"], result.Collapsed);
        Assert.Empty(result.Reported);
    }

    // 727 AC-1: Enter at the end of a collapsed task of any kind adds a plain sibling after the item, which stays
    // collapsed; in the middle the second half is plain. 727 AC-8: at the start of the text the same split runs (an
    // empty task above, the text below as a plain item). Prose and outline mode alike.
    [Theory]
    [InlineData("LATER", false)]
    [InlineData("NOW", false)]
    [InlineData("DONE", false)]
    [InlineData("GLATER", false)]
    [InlineData("GNOW", false)]
    [InlineData("GDONE", false)]
    [InlineData("[>]", false)]
    [InlineData("LATER", true)]
    [InlineData("GDONE", true)]
    [InlineData("[>]", true)]
    public void Enter_OnCollapsedTask_GivesPlainItem(string keyword, bool outline)
    {
        Result end = Run($"- {keyword} a⟦\n  - b\n- d\n", ["0.0"], ["Enter", "type:x"], outline);
        Assert.Equal([true, true], end.Handled);
        Assert.Equal($"- {keyword} a\n  - b\n- x\n- d\n", end.Markdown);
        Assert.Equal(["0.0"], end.Collapsed);

        Result middle = Run($"- {keyword} a⟦c\n  - b\n- d\n", ["0.0"], ["Enter"], outline);
        Assert.Equal([true], middle.Handled);
        Assert.Equal($"- {keyword} a\n- c\n  - b\n- d\n", middle.Markdown);

        Result start = Run($"- {keyword} ⟦a\n  - b\n- d\n", ["0.0"], ["Enter"], outline);
        Assert.Equal([true], start.Handled);
        Assert.Equal($"- {keyword} \n- a\n  - b\n- d\n", start.Markdown);
    }

    // 727 AC-2, AC-9: Alt-Enter at the end of a collapsed task adds an unchecked task of the same kind after it (done
    // to open, carried to local), the item staying collapsed; in the middle it splits into two tasks, a done one's
    // second half staying done.
    [Theory]
    [InlineData("- DONE a⟦\n  - b\n- d\n", "- DONE a\n  - b\n- LATER x\n- d\n", false)]
    [InlineData("- GNOW a⟦\n  - b\n- d\n", "- GNOW a\n  - b\n- GLATER x\n- d\n", false)]
    [InlineData("- [>] a⟦\n  - b\n- d\n", "- [>] a\n  - b\n- LATER x\n- d\n", true)]
    [InlineData("- GDONE a⟦\n  - b\n- d\n", "- GDONE a\n  - b\n- GLATER x\n- d\n", true)]
    public void AltEnter_OnCollapsedTask_AddsTaskAfter(string markdown, string expected, bool outline)
    {
        Result result = Run(markdown, ["0.0"], ["Alt-Enter", "type:x"], outline);

        Assert.Equal([true, true], result.Handled);
        Assert.Equal(expected, result.Markdown);
        Assert.Equal(["0.0"], result.Collapsed);
    }

    // 727 AC-2, AC-9: Alt-Enter in the middle of a collapsed task splits it into two tasks.
    [Theory]
    [InlineData("- GDONE a⟦c\n  - b\n- d\n", "- GDONE a\n- GDONE c\n  - b\n- d\n", false)]
    [InlineData("- NOW a⟦c\n  - b\n- d\n", "- NOW a\n- LATER c\n  - b\n- d\n", true)]
    public void AltEnter_InCollapsedTask_SplitsIntoTasks(string markdown, string expected, bool outline)
    {
        Result result = Run(markdown, ["0.0"], ["Alt-Enter"], outline);

        Assert.Equal([true], result.Handled);
        Assert.Equal(expected, result.Markdown);
    }

    // 727 AC-2, AC-4, AC-6: Enter on a collapsed task with an empty first paragraph adds a task after it, as before job
    // 727 (recorded from the bundle before the change); Alt-Enter there does the same; on a collapsed plain item
    // Alt-Enter is Enter.
    [Theory]
    [InlineData("- LATER ⟦\n  - b\n- d\n", "- LATER \n  - b\n- LATER x\n- d\n", false)]
    [InlineData("- LATER ⟦\n  - b\n- d\n", "- LATER \n  - b\n- LATER x\n- d\n", true)]
    [InlineData("- a⟦\n  - b\n- d\n", "- a\n  - b\n- x\n- d\n", false)]
    [InlineData("- a⟦\n  - b\n- d\n", "- a\n  - b\n- x\n- d\n", true)]
    public void EmptyOrPlainCollapsedItem_EnterAndAltEnter_AsBefore(string markdown, string expected, bool outline)
    {
        Result enter = Run(markdown, ["0.0"], ["Enter", "type:x"], outline);
        Result alt = Run(markdown, ["0.0"], ["Alt-Enter", "type:x"], outline);

        Assert.Equal(expected, enter.Markdown);
        Assert.Equal(expected, alt.Markdown);
        Assert.Equal(["0.0"], alt.Collapsed);
    }

    // AC-6: typed text and items added above keep the same item collapsed (its path follows); an item that loses its
    // last sub-item, or is deleted, is no longer collapsed.
    [Theory]
    [InlineData("x⟦\n\n- a\n  - b\n", "1.0", "type:y", "1.0", false)]
    [InlineData("x⟦\n\n- a\n  - b\n", "1.0", "Enter", "2.0", true)]
    [InlineData("- z⟦\n- a\n  - b\n", "0.1", "Enter", "0.2", true)]
    [InlineData("- a\n  - b⟦\n- d\n", "0.0", "Shift-Tab", "", true)]
    [InlineData("x⟦\n\n- a\n  - b\n\ny⟧\n", "1.0", "Backspace", "", true)]
    public void Collapsed_FollowsEdits(string markdown, string opened, string key, string after, bool reported)
    {
        Result result = Run(markdown, Paths(opened), [key]);

        Assert.True(result.Dirty);
        Assert.Equal(Paths(after), result.Collapsed);
        Assert.Equal(after.Length == 0 ? [] : Paths(after), result.Parents.Intersect(Paths(after)));
        Assert.Equal(reported ? ["OnCollapsed " + JsonSerializer.Serialize(Paths(after))] : [], result.Reported);
    }

    // 1072 AC-3, AC-5: in an outline note a collapsed task bullet that Backspace makes plain stays collapsed, and so does
    // the bullet after an empty first one that Backspace removes (its path moves up).
    [Theory]
    [InlineData("- LATER ⟦a\n  - LATER c\n", "0.0", "- a\n  - LATER c\n", "- ⟦a\n  - LATER c\n", "0.0")]
    [InlineData("- ⟦\n- LATER b\n  - c\n", "0.1", "- LATER b\n  - c\n", "- LATER ⟦b\n  - c\n", "0.0")]
    public void Backspace_InOutline_KeepsCollapsed(string markdown, string opened, string expected, string caret, string after)
    {
        Result result = Run(markdown, [opened], ["Backspace"], true);

        Assert.Equal([true], result.Handled);
        Assert.Equal(expected, result.Markdown);
        Assert.Equal(caret, result.Caret);
        Assert.Equal([after], result.Collapsed);
    }

    // AC-7: one OnCollapsed per transaction that changes the list, each the whole sorted list; none when it doesn't.
    [Fact]
    public void OnCollapsed_OncePerChange_Sorted()
    {
        Result result = Run("- a\n  - b\n- c⟦\n  - d\n", [], ["Mod-ArrowUp", "toggle:0.0", "Mod-ArrowUp", "toggle:0.0"]);

        Assert.Equal(["OnCollapsed [\"0.1\"]", "OnCollapsed [\"0.0\",\"0.1\"]", "OnCollapsed [\"0.1\"]"], result.Reported);
        Assert.Equal(["0.1"], result.Collapsed);
    }

    // AC-9: stored paths open collapsed; a path that names no bullet item with sub-items, or isn't a path, is ignored.
    [Fact]
    public void Mount_InvalidPaths_Ignored()
    {
        Result result = Run("- z\n- a\n  - b\n\npara⟦\n", ["0.1", "1", "0.0", "0.9", "x", "0..1"], []);

        Assert.Equal(["0.1"], result.Collapsed);
        Assert.Empty(result.Reported);
    }

    // AC-10: an item with sub-items draws span.bullet-toggle first (not editable, a button with aria-expanded, a label
    // and a title naming the shortcut); a mousedown on it is kept from the editor; an item without sub-items has none,
    // and the toggle goes when the decorations say the item has no sub-items any more.
    [Fact]
    public void ListItemView_Toggle_Attributes()
    {
        string json = bundle.Json("""
            (() => {
              const element = tag => ({
                tagName: tag.toUpperCase(), className: "", children: [], listeners: [], attrs: {},
                appendChild(child) { this.children.push(child); return child; },
                insertBefore(child, before) {
                  const at = this.children.indexOf(before);
                  this.children.splice(at < 0 ? this.children.length : at, 0, child);
                  return child;
                },
                removeChild(child) { this.children.splice(this.children.indexOf(child), 1); return child; },
                get firstChild() { return this.children[0] ?? null; },
                addEventListener(type, listener) { this.listeners.push({ type, listener }); },
                setAttribute(name, value) { this.attrs[name] = String(value); },
                removeAttribute(name) { delete this.attrs[name]; },
              });
              globalThis.document = { createElement: element };
              const type = {};
              const node = { type, attrs: { checked: null, kind: null } };
              const deco = collapsed => [{ spec: { bulletParent: true, collapsed } }];
              const dispatches = [];
              const view = { state: null, dispatch(tr) { dispatches.push(tr); } };
              const describe = v => {
                const t = v.dom.children.find(c => c.className === "bullet-toggle");
                return { cls: v.dom.className, first: v.dom.children[0].className,
                  toggle: t ? { tag: t.tagName, editable: t.contentEditable, attrs: { ...t.attrs }, title: t.title,
                    listeners: t.listeners.map(l => l.type), stops: v.stopEvent({ target: t }) } : null };
              };
              try {
                const open = ContextEditor.listItemViewTest(node, view, () => undefined, deco(false));
                const result = { open: describe(open) };
                const t = open.dom.children[0];
                const event = { prevented: 0, preventDefault() { this.prevented++; } };
                t.listeners.find(l => l.type === "mousedown").listener(event);
                result.prevented = event.prevented;
                result.updated = open.update(node, deco(true));
                result.closed = describe(open);
                open.update(node, []);
                result.gone = describe(open);
                result.leaf = describe(ContextEditor.listItemViewTest(node, view, () => undefined, []));
                result.dispatches = dispatches.length;
                return result;
              } finally {
                delete globalThis.document;
              }
            })()
            """);

        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        JsonElement open = root.GetProperty("open");
        Assert.Equal("has-children", open.GetProperty("cls").GetString());
        Assert.Equal("bullet-toggle", open.GetProperty("first").GetString());
        JsonElement toggle = open.GetProperty("toggle");
        Assert.Equal("SPAN", toggle.GetProperty("tag").GetString());
        Assert.Equal("false", toggle.GetProperty("editable").GetString());
        Assert.Equal("button", toggle.GetProperty("attrs").GetProperty("role").GetString());
        Assert.Equal("true", toggle.GetProperty("attrs").GetProperty("aria-expanded").GetString());
        Assert.Equal("Collapse", toggle.GetProperty("attrs").GetProperty("aria-label").GetString());
        Assert.Matches(@"^Collapse \((Cmd|Ctrl)\+Up\)$", toggle.GetProperty("title").GetString());
        Assert.Equal(["mousedown"], toggle.GetProperty("listeners").EnumerateArray().Select(e => e.GetString()));
        Assert.True(toggle.GetProperty("stops").GetBoolean());
        Assert.Equal(1, root.GetProperty("prevented").GetInt32());
        Assert.Equal(0, root.GetProperty("dispatches").GetInt32());

        Assert.True(root.GetProperty("updated").GetBoolean());
        JsonElement closed = root.GetProperty("closed");
        Assert.Equal("has-children collapsed", closed.GetProperty("cls").GetString());
        Assert.Equal("false", closed.GetProperty("toggle").GetProperty("attrs").GetProperty("aria-expanded").GetString());
        Assert.Equal("Expand", closed.GetProperty("toggle").GetProperty("attrs").GetProperty("aria-label").GetString());
        Assert.Matches(@"^Expand \((Cmd|Ctrl)\+Down\)$", closed.GetProperty("toggle").GetProperty("title").GetString());

        Assert.Equal(JsonValueKind.Null, root.GetProperty("gone").GetProperty("toggle").ValueKind);
        Assert.Equal(string.Empty, root.GetProperty("gone").GetProperty("cls").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("leaf").GetProperty("toggle").ValueKind);
        Assert.Equal("\"undefined\"", bundle.Json("typeof document"));
    }

    // AC-7: EditorInterop.OnCollapsed raises CollapseChanged with the sorted, distinct paths, and drops anything that
    // is not a JSON array of at most 1000 valid paths.
    [Theory]
    [InlineData("[\"0.1\",\"0.0\",\"0.1\"]", "0.0,0.1")]
    [InlineData("[]", "")]
    [InlineData("not json", null)]
    [InlineData("{\"a\":1}", null)]
    [InlineData("[1]", null)]
    [InlineData("[null]", null)]
    [InlineData("[\"0..1\"]", null)]
    [InlineData("[\"../x\"]", null)]
    [InlineData("many", null)]
    [InlineData("long", null)]
    public async Task Interop_OnCollapsed_FiltersInput(string json, string? expected)
    {
        string text = json switch
        {
            "many" => JsonSerializer.Serialize(Enumerable.Range(0, 1001).Select(i => "0." + i)),
            "long" => JsonSerializer.Serialize(new[] { new string('1', 65) }),
            _ => json,
        };
        EditorInterop interop = new EditorInterop(null!);
        List<IReadOnlyList<string>> raised = [];
        interop.CollapseChanged += paths =>
        {
            raised.Add(paths);
            return Task.CompletedTask;
        };

        await interop.OnCollapsed(text);

        if (expected is null)
        {
            Assert.Empty(raised);
        }
        else
        {
            Assert.Equal(Paths(expected), Assert.Single(raised));
        }
    }

    // Job 693 tests: Plan opened with 0.0 collapsed; paths 0.0.0 is "a", 0.0.1.0.0 "b", 0.0.1.1.0 "c", 0.1.0 "d".

    // Job 693 AC-1: a caret move forward into hidden sub-items skips them to the next visible text.
    [Fact]
    public void CaretForward_IntoHiddenItems_SkipsThem()
    {
        Result result = Run(Plan, ["0.0"], ["caret:0.0.1.0.0"]);

        Assert.Equal([true], result.Handled);
        Assert.Equal("- a\n  - b\n  - c\n- ⟦d\n", result.Caret);
        Assert.False(result.Hidden);
        Assert.Equal(["0.0"], result.Collapsed);
        Assert.False(result.Dirty);
        Assert.Empty(result.Reported);
    }

    // Job 693 AC-2: a caret move backward into hidden sub-items lands at the end of the collapsed item's text.
    [Fact]
    public void CaretBackward_IntoHiddenItems_LandsAtItem()
    {
        Result result = Run("- a\n  - b\n  - c\n- ⟦d\n", ["0.0"], ["caretEnd:0.0.1.1.0"]);

        Assert.Equal([true], result.Handled);
        Assert.Equal("- a⟦\n  - b\n  - c\n- d\n", result.Caret);
        Assert.False(result.Hidden);
        Assert.Equal(["0.0"], result.Collapsed);
        Assert.Empty(result.Reported);
    }

    // Job 693 AC-3: with no visible text after the collapsed item, a forward move goes to the item.
    [Fact]
    public void CaretForward_NothingAfter_LandsAtItem()
    {
        Result result = Run("- a⟦\n  - b\n", ["0.0"], ["caret:0.0.1.0.0"]);

        Assert.Equal("- a⟦\n  - b\n", result.Caret);
        Assert.False(result.Hidden);
        Assert.Equal(["0.0"], result.Collapsed);
    }

    // Job 693 AC-4: nested collapsed items skip as the outermost one; both stay collapsed.
    [Fact]
    public void CaretForward_NestedCollapsed_UsesOutermost()
    {
        Result result = Run("- a⟦\n  - b\n    - c\n- d\n", ["0.0", "0.0.1.0"], ["caret:0.0.1.0.1.0.0"]);

        Assert.Equal("- a\n  - b\n    - c\n- ⟦d\n", result.Caret);
        Assert.False(result.Hidden);
        Assert.Equal(["0.0", "0.0.1.0"], result.Collapsed);
        Assert.Empty(result.Reported);
    }

    // Job 693 AC-5: a jump into hidden sub-items expands the item (one OnCollapsed, no doc change); a jump to visible
    // text changes nothing.
    [Fact]
    public void Jump_IntoHiddenItems_Reveals()
    {
        Result result = Run(Plan, ["0.0"], ["reveal:0.0.1.1.0"]);

        Assert.Equal([true], result.Handled);
        Assert.Equal("- a\n  - b\n  - ⟦c\n- d\n", result.Caret);
        Assert.Empty(result.Collapsed);
        Assert.False(result.Hidden);
        Assert.Equal(["OnCollapsed []"], result.Reported);
        Assert.False(result.Dirty);

        Result visible = Run(Plan, ["0.0"], ["reveal:0.1.0"]);
        Assert.Equal("- a\n  - b\n  - c\n- ⟦d\n", visible.Caret);
        Assert.Equal(["0.0"], visible.Collapsed);
        Assert.Empty(visible.Reported);
    }

    // Job 693 AC-5: a jump into nested collapsed items expands both.
    [Fact]
    public void Jump_IntoNestedCollapsed_RevealsAll()
    {
        Result result = Run("- a⟦\n  - b\n    - c\n- d\n", ["0.0", "0.0.1.0"], ["reveal:0.0.1.0.1.0.0"]);

        Assert.Empty(result.Collapsed);
        Assert.False(result.Hidden);
        Assert.Equal(["OnCollapsed []"], result.Reported);
    }

    // Job 693 AC-6: an undo that puts the caret into hidden sub-items expands the item.
    [Fact]
    public void Undo_IntoHiddenItems_Reveals()
    {
        Result result = Run("- a\n  - b⟦\n- d\n", [], ["type:x", "caret:0.1.0", "toggle:0.0", "Mod-z"]);

        Assert.Equal([true, true, true, true], result.Handled);
        Assert.Empty(result.Collapsed);
        Assert.Equal("- a\n  - b⟦\n- d\n", result.Caret);
        Assert.False(result.Hidden);
        Assert.Equal("- a\n  - b\n- d\n", result.Markdown);
    }

    // Job 693 AC-7: a range keeps its visible anchor; its head skips the hidden sub-items.
    [Fact]
    public void Extend_IntoHiddenItems_KeepsVisibleAnchor()
    {
        Result result = Run("- ⟦a\n  - b\n  - c\n- d\n", ["0.0"], ["extend:0.0.1.0.0"]);

        Assert.Equal([true], result.Handled);
        Assert.Equal("- a\n  - b\n  - c\n- ⟦d\n", result.Caret);
        Assert.False(result.Hidden);
        Assert.Equal(["0.0"], result.Collapsed);

        // Typing over the range replaces everything from the start of "a" to the start of "d": the anchor stayed.
        Result typed = Run("- ⟦a\n  - b\n  - c\n- d\n", ["0.0"], ["extend:0.0.1.0.0", "type:z"]);
        Assert.Equal("- zd\n", typed.Markdown);
    }

    // Job 693 AC-8: select-all with collapsed items changes nothing in them; with nothing collapsed the caret goes
    // into the sub-items.
    [Fact]
    public void SelectAll_AndUncollapsed_Unchanged()
    {
        Result all = Run("- a⟦\n  - b\n", ["0.0"], ["Mod-a"]);
        Assert.Equal([true], all.Handled);
        Assert.Equal(["0.0"], all.Collapsed);
        Assert.Empty(all.Reported);

        Result open = Run(Plan, [], ["caret:0.0.1.0.0"]);
        Assert.Equal("- a\n  - ⟦b\n  - c\n- d\n", open.Caret);
        Assert.False(open.Hidden);
        Assert.Empty(open.Collapsed);
    }

    private static string[] Paths(string joined) => joined.Length == 0 ? [] : joined.Split(',');
}
