using System.Text.Json;

namespace Context.Tests;

/// <summary>
/// Job 691: an attachment image in the editor carries a "Delete image" button shown while it is selected; the button
/// and Delete on the node-selected image only ask .NET, and removeImage takes the node out only while it is unchanged.
/// </summary>
public sealed class ImageDeleteBundleTests : IClassFixture<EditorBundle>
{
    private const string Shot = ".attachments/shot.png";

    private readonly EditorBundle bundle;

    public ImageDeleteBundleTests(EditorBundle bundle)
    {
        this.bundle = bundle;
    }

    // AC-1/AC-2: an attachment image with a URL is span.image holding the img and a "Delete image" button
    // (type button, aria-label from the alt, not editable); selectNode and deselectNode toggle "selected"; the click
    // only asks .NET with the source and position, dispatching nothing.
    [Theory]
    [InlineData("Shot", "Delete Shot")]
    [InlineData("", "Delete image")]
    public void NodeView_AttachmentImage_HasDeleteButton(string alt, string label)
    {
        JsonElement root = View(Shot, alt, true);
        JsonElement dom = root.GetProperty("dom");
        Assert.Equal(("SPAN", "image"), (Text(dom, "tag"), Text(dom, "cls")));
        JsonElement[] children = root.GetProperty("children").EnumerateArray().ToArray();
        Assert.Equal(2, children.Length);
        Assert.Equal(("IMG", "blob:image", alt), (Text(children[0], "tag"), Text(children[0], "src"), Text(children[0], "alt")));
        JsonElement button = children[1];
        Assert.Equal(("BUTTON", "image-delete", "Delete image", "button", "false"),
            (Text(button, "tag"), Text(button, "cls"), Text(button, "text"), Text(button, "type"), Text(button, "editable")));
        Assert.Equal(label, Text(button, "label"));
        Assert.Equal(("image selected", "image"), (Text(root, "selected"), Text(root, "deselected")));
        Assert.Equal((1, 1), (root.GetProperty("prevented").GetInt32(), root.GetProperty("stopped").GetInt32()));
        Assert.True(root.GetProperty("stopsButton").GetBoolean());
        Assert.False(root.GetProperty("stopsImage").GetBoolean());
        Assert.Equal(0, root.GetProperty("dispatches").GetInt32());
        JsonElement call = Assert.Single(root.GetProperty("calls").EnumerateArray());
        Assert.Equal(("OnDeleteImage", Shot, 7), (call[0].GetString(), call[1].GetString(), call[2].GetInt32()));
    }

    // AC-1: a placeholder (no URL) stays the grey placeholder, a drawing keeps its Open button, any other image is the
    // plain img: none gets a delete button.
    [Theory]
    [InlineData(Shot, false, "SPAN", "image-placeholder grey")]
    [InlineData(".attachments/d.excalidraw", true, "SPAN", "drawing")]
    [InlineData("pics/a.png", true, "IMG", "")]
    [InlineData("https://example.com/a.png", true, "IMG", "")]
    [InlineData(".attachments/sub/a.png", true, "IMG", "")]
    [InlineData("../.attachments/a.png", true, "IMG", "")]
    public void NodeView_OtherImages_NoDeleteButton(string src, bool hasUrl, string tag, string cls)
    {
        JsonElement root = View(src, "Shot", hasUrl);
        JsonElement dom = root.GetProperty("dom");
        Assert.Equal((tag, cls), (Text(dom, "tag"), Text(dom, "cls")));
        Assert.DoesNotContain(root.GetProperty("children").EnumerateArray(), c => Text(c, "cls") == "image-delete");
        Assert.Empty(root.GetProperty("calls").EnumerateArray());
    }

    // AC-2: Delete on a node-selected attachment image with a URL asks .NET once with its source and position and
    // changes nothing.
    [Fact]
    public void Delete_OnSelectedImage_OnlyAsks()
    {
        string markdown = "Text ![Shot](.attachments/shot.png) after\n";
        JsonElement result = Key("Text ⟦![Shot](.attachments/shot.png) after\n", "Delete", true, [Shot]);
        Assert.True(result.GetProperty("handled").GetBoolean());
        Assert.Equal(markdown, Text(result, "markdown"));
        JsonElement call = Assert.Single(result.GetProperty("calls").EnumerateArray());
        Assert.Equal(("OnDeleteImage", Shot, result.GetProperty("at").GetInt32()),
            (call[0].GetString(), call[1].GetString(), call[2].GetInt32()));
    }

    // AC-2: Delete without a node selection, on a placeholder, on a drawing, and Backspace on the image keep their
    // old behaviour and never ask .NET.
    [Theory]
    [InlineData("Text ⟦![Shot](.attachments/shot.png) after\n", "Delete", false, true)]
    [InlineData("Text ⟦![Shot](.attachments/shot.png) after\n", "Delete", true, false)]
    [InlineData("Text ⟦![D](.attachments/d.excalidraw) after\n", "Delete", true, true)]
    [InlineData("Text ⟦![Shot](.attachments/shot.png) after\n", "Backspace", true, true)]
    [InlineData("Text ⟦![Shot](pics/shot.png) after\n", "Delete", true, true)]
    public void OtherKeys_NeverAsk(string markdown, string key, bool nodeSelected, bool hasUrl)
    {
        string src = markdown.Contains("excalidraw", StringComparison.Ordinal) ? ".attachments/d.excalidraw"
            : markdown.Contains("pics/", StringComparison.Ordinal) ? "pics/shot.png" : Shot;
        JsonElement result = Key(markdown, key, nodeSelected, hasUrl ? [src] : []);
        Assert.Empty(result.GetProperty("calls").EnumerateArray());
    }

    // AC-2: Backspace on the node-selected image still deletes it as before (an ordinary edit).
    [Fact]
    public void Backspace_OnSelectedImage_DeletesAsBefore()
    {
        JsonElement result = Key("Text ⟦![Shot](.attachments/shot.png) after\n", "Backspace", true, [Shot]);
        Assert.True(result.GetProperty("handled").GetBoolean());
        Assert.DoesNotContain("shot.png", Text(result, "markdown"), StringComparison.Ordinal);
    }

    // AC-2/AC-4: removeImage takes out the image at the position when it is still that image (one undo step brings it
    // back) and returns false, changing nothing, when the source or position no longer match.
    [Theory]
    [InlineData(Shot, 6, true)]
    [InlineData(".attachments/other.png", 6, false)]
    [InlineData(Shot, 5, false)]
    [InlineData(Shot, 7, false)]
    [InlineData(Shot, 999, false)]
    [InlineData(Shot, -1, false)]
    public void RemovedImage_OnlyWhileUnchanged(string src, int pos, bool removed)
    {
        string markdown = "Text ![Shot](.attachments/shot.png) after\n";
        JsonElement at = Key("Text ⟦![Shot](.attachments/shot.png) after\n", "x", true, [Shot]);
        Assert.Equal(6, at.GetProperty("at").GetInt32());

        string json = JsonSerializer.Deserialize<string>(bundle.Json(
            $"ContextEditor.removedImageJson({Js(markdown)}, {Js(src)}, {pos})"))!;
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement result = doc.RootElement.Clone();
        Assert.Equal(removed, result.GetProperty("removed").GetBoolean());
        Assert.Equal(removed ? "Text  after\n" : markdown, Text(result, "markdown"));
        Assert.Equal(markdown, Text(result, "undone"));
    }

    // AC-2: the page function exists in the bundle.
    [Fact]
    public void Bundle_HasRemoveImage()
    {
        Assert.Equal("\"function\"", bundle.Json("typeof ContextEditor.removeImage"));
    }

    private JsonElement Key(string markdown, string key, bool nodeSelected, string[] srcs)
    {
        string json = JsonSerializer.Deserialize<string>(bundle.Json(
            $"ContextEditor.imageKeyJson({Js(markdown)}, {Js(key)}, {(nodeSelected ? "true" : "false")}, {JsonSerializer.Serialize(srcs)})"))!;
        using JsonDocument doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    // Builds the node view for an image with a fake document and editor, selects, deselects and clicks its delete
    // button when it has one, and describes the result.
    private JsonElement View(string src, string alt, bool hasUrl)
    {
        string json = bundle.Json($$"""
            (() => {
              const element = tag => ({
                tagName: tag.toUpperCase(), className: "", textContent: "", children: [], listeners: [],
                appendChild(child) { this.children.push(child); return child; },
                addEventListener(type, listener) { this.listeners.push({ type, listener }); },
                setAttribute(name, value) { this.attrs = { ...(this.attrs || {}), [name]: String(value) }; },
              });
              globalThis.document = { createElement: element };
              const calls = [];
              const dispatches = [];
              const images = new Map();
              if ({{(hasUrl ? "true" : "false")}}) images.set({{Js(src)}}, "blob:image");
              const editor = {
                images,
                dotnet: { invokeMethodAsync(...args) { calls.push(args); return Promise.resolve(); } },
                view: { dispatch(tr) { dispatches.push(tr); } },
              };
              try {
                const view = ContextEditor.imageViewTest(editor)(
                  { attrs: { src: {{Js(src)}}, alt: {{Js(alt)}} } }, editor.view, () => 7);
                const dom = view.dom;
                const describe = e => ({ tag: e.tagName, cls: e.className, text: e.textContent, alt: e.alt ?? null,
                  src: e.src ?? null, type: e.type ?? null, label: (e.attrs || {})["aria-label"] ?? null,
                  editable: e.contentEditable ?? null });
                const result = { dom: describe(dom), children: (dom.children || []).map(describe) };
                const button = (dom.children || []).find(c => c.className === "image-delete");
                if (button) {
                  view.selectNode();
                  result.selected = dom.className;
                  view.deselectNode();
                  result.deselected = dom.className;
                  const event = { target: button, prevented: 0, stopped: 0,
                    preventDefault() { this.prevented++; }, stopPropagation() { this.stopped++; } };
                  button.listeners.find(l => l.type === "click").listener(event);
                  result.prevented = event.prevented;
                  result.stopped = event.stopped;
                  result.stopsButton = view.stopEvent({ target: button });
                  result.stopsImage = view.stopEvent({ target: dom.children[0] });
                }
                result.calls = calls;
                result.dispatches = dispatches.length;
                return result;
              } finally {
                delete globalThis.document;
              }
            })()
            """);
        using JsonDocument doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static string? Text(JsonElement element, string name) => element.GetProperty(name).GetString();

    private static string Js(string text) => JsonSerializer.Serialize(text);
}
