using System.Text.Json;

namespace Context.Tests;

// Job 730 AC-2, AC-9: the bundled editor.js draws a task item (run in Jint with a fake DOM through the listItemViewTest
// hook) with no extra accent dot: a global item's li holds only its toggle (when any), its box and its content, as a
// local one's does, and the box still names the kind.
public sealed class TaskBulletBundleTests : IClassFixture<EditorBundle>
{
    private readonly EditorBundle bundle;

    public TaskBulletBundleTests(EditorBundle bundle)
    {
        this.bundle = bundle;
    }

    // The li's children (class names) and the box's aria-label for a task item of the kind, with or without sub-items.
    private (string[] Children, string? Label) Draw(string kind, bool parent)
    {
        string call = """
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
              const node = { type: {}, attrs: { checked: false, kind: KIND } };
              const decorations = PARENT ? [{ spec: { bulletParent: true, collapsed: false } }] : [];
              const view = { state: null, dispatch() {} };
              try {
                const v = ContextEditor.listItemViewTest(node, view, () => undefined, decorations);
                const box = v.dom.children.find(c => c.className === "task-box");
                return { children: v.dom.children.map(c => c.className), label: box ? box.attrs["aria-label"] : null };
              } finally {
                delete globalThis.document;
              }
            })()
            """.Replace("KIND", JsonSerializer.Serialize(kind)).Replace("PARENT", parent ? "true" : "false");
        using JsonDocument doc = JsonDocument.Parse(bundle.Json(call));
        JsonElement root = doc.RootElement;
        string[] children = root.GetProperty("children").EnumerateArray().Select(e => e.GetString() ?? "").ToArray();
        return (children, root.GetProperty("label").GetString());
    }

    [Theory]
    [InlineData("global", "Todo")]
    [InlineData("local", "Checkbox")]
    public void TaskItem_NoMarker_BoxNamesKind(string kind, string label)
    {
        (string[] children, string? named) = Draw(kind, parent: false);
        Assert.Equal(["task-box", "task-body"], children);
        Assert.Equal(label, named);

        (string[] withToggle, string? namedWithToggle) = Draw(kind, parent: true);
        Assert.Equal(["bullet-toggle", "task-box", "task-body"], withToggle);
        Assert.Equal(label, namedWithToggle);
        Assert.Equal("\"undefined\"", bundle.Json("typeof document"));
    }
}
