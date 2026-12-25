using System.Text;
using System.Text.Json;
using Jint;

namespace Context.Tests;

/// <summary>
/// Job 912: a drawn Mermaid diagram is an <c>&lt;img&gt;</c> from a base64 <c>data:image/svg+xml</c> URL (no blob: URL),
/// and a change of the app theme or the OS colour scheme redraws each diagram with the matching Mermaid theme, keeping
/// the old picture and the note's scroll place. Each test runs the Mermaid node view in its own engine with the
/// committed bundle over a fake document, frame, matchMedia and URL, so the module's one frame and block list start
/// empty; the frame's load and replies are delivered synchronously.
/// </summary>
public sealed class MermaidViewBundleTests
{
    private const string DataPrefix = "data:image/svg+xml;base64,";

    // The fakes, set before the bundle loads: a recording document and root element, an iframe whose contentWindow
    // records messages, the window's listeners, a matchMedia whose matches the test sets, and counting URL stubs.
    private const string Fakes = """
        var fake = { created: [], listeners: [], urls: { create: 0, revoke: 0 }, media: { matches: false, handlers: [] },
          blocks: [] };
        fake.element = function (tag) {
          var e = {
            tagName: tag.toUpperCase(), className: "", textContent: "", hidden: false, children: [], listeners: {},
            attrs: {}, classes: {}, onReplace: null, region: null,
            appendChild: function (child) { this.children.push(child); return child; },
            replaceChildren: function () {
              this.children = Array.prototype.slice.call(arguments);
              if (this.onReplace) { this.onReplace(); }
            },
            addEventListener: function (type, handler) {
              if (!this.listeners[type]) { this.listeners[type] = []; }
              this.listeners[type].push(handler);
            },
            setAttribute: function (name, value) { this.attrs[name] = String(value); },
            contains: function () { return false; },
            closest: function (selector) { return selector === ".current-region" ? this.region : null; },
          };
          e.classList = {
            add: function (c) { e.classes[c] = true; },
            remove: function (c) { delete e.classes[c]; },
            contains: function (c) { return e.classes[c] === true; },
          };
          if (tag === "iframe") {
            e.contentWindow = { posted: [], postMessage: function (message) { this.posted.push(message); } };
          }
          fake.created.push(e);
          return e;
        };
        fake.rootAttrs = {};
        globalThis.document = {
          createElement: fake.element,
          body: { appendChild: function (child) { return child; } },
          documentElement: {
            style: {},
            getAttribute: function (name) { return Object.prototype.hasOwnProperty.call(fake.rootAttrs, name) ? fake.rootAttrs[name] : null; },
            setAttribute: function (name, value) { fake.rootAttrs[name] = String(value); },
            removeAttribute: function (name) { delete fake.rootAttrs[name]; },
          },
        };
        globalThis.addEventListener = function (type, handler) { fake.listeners.push([type, handler]); };
        globalThis.matchMedia = function () {
          return {
            get matches() { return fake.media.matches; },
            addEventListener: function (type, handler) { if (type === "change") { fake.media.handlers.push(handler); } },
          };
        };
        globalThis.URL = {
          createObjectURL: function () { fake.urls.create++; return "blob:fake"; },
          revokeObjectURL: function () { fake.urls.revoke++; },
        };
        fake.frame = function () { return fake.created.filter(function (e) { return e.tagName === "IFRAME"; })[0]; };
        fake.posted = function () { var f = fake.frame(); return f ? f.contentWindow.posted : []; };
        fake.load = function () { fake.frame().listeners.load.forEach(function (h) { h({}); }); };
        fake.reply = function (data) {
          var source = fake.frame().contentWindow;
          fake.listeners.filter(function (l) { return l[0] === "message"; })
            .forEach(function (l) { l[1]({ source: source, data: data }); });
        };
        fake.changeMedia = function () { fake.media.handlers.forEach(function (h) { h({}); }); };
        fake.mount = function (text) {
          var node = { type: "code_block", attrs: { params: "mermaid" }, textContent: text };
          var view = ContextEditor.mermaidViewTest(node, { dispatch: function () {}, focus: function () {} }, function () { return 0; });
          fake.blocks.push(view);
          return fake.blocks.length - 1;
        };
        fake.describe = function (index) {
          var view = fake.blocks[index];
          var dom = view.dom;
          var hint = dom.children[1];
          var picture = dom.children[2];
          return {
            drawn: dom.classList.contains("drawn"), hint: hint.hidden ? null : hint.textContent,
            images: picture.children.map(function (img) { return { tag: img.tagName, src: img.src, alt: img.alt }; }),
          };
        };
        """;

    // AC-1: a drawn diagram's one IMG has a data:image/svg+xml;base64 src and alt "Diagram"; no blob: URL is made or
    // revoked for it, also after a second reply and destroy.
    [Fact]
    public void Rendered_ShowsDataUrl_NoBlobUrl()
    {
        Engine engine = Load();
        engine.Execute("""
            fake.rootAttrs["data-theme"] = "light";
            fake.mount("graph TD; A-->B");
            fake.load();
            fake.reply({ type: "rendered", id: fake.posted()[0].id, svg: "<svg><text>A</text></svg>" });
            """);

        using JsonDocument first = Describe(engine, 0);
        JsonElement image = Assert.Single(first.RootElement.GetProperty("images").EnumerateArray());
        Assert.Equal("IMG", image.GetProperty("tag").GetString());
        Assert.StartsWith(DataPrefix, image.GetProperty("src").GetString(), StringComparison.Ordinal);
        Assert.Equal(DataUrl("<svg><text>A</text></svg>"), image.GetProperty("src").GetString());
        Assert.Equal("Diagram", image.GetProperty("alt").GetString());
        Assert.True(first.RootElement.GetProperty("drawn").GetBoolean());

        engine.Execute("""
            fake.blocks[0].update({ type: "code_block", attrs: { params: "mermaid" }, textContent: "graph TD; A-->C" });
            fake.reply({ type: "rendered", id: fake.posted()[1].id, svg: "<svg><text>C</text></svg>" });
            """);
        using JsonDocument second = Describe(engine, 0);
        JsonElement redrawn = Assert.Single(second.RootElement.GetProperty("images").EnumerateArray());
        Assert.Equal(DataUrl("<svg><text>C</text></svg>"), redrawn.GetProperty("src").GetString());

        engine.Execute("fake.blocks[0].destroy();");
        Assert.Equal(0, engine.Evaluate("fake.urls.create").AsNumber());
        Assert.Equal(0, engine.Evaluate("fake.urls.revoke").AsNumber());
        Assert.Equal(0, engine.Evaluate("fake.blocks[0].dom.children[2].children.length").AsNumber());
    }

    // AC-3, AC-10: from light, setTheme("dark") sends one dark request per live block; until the reply each keeps its
    // old IMG and "drawn" class with no hint; a block destroyed before the change gets no request; the replies show the
    // new SVGs.
    [Fact]
    public void ThemeChange_LightToDark_RedrawsEachDiagram()
    {
        Engine engine = Load();
        engine.Execute("""
            ContextEditor.setTheme("light");
            fake.mount("graph TD; A-->B");
            fake.mount("graph TD; X-->Y");
            fake.mount("graph TD; P-->Q");
            fake.load();
            fake.posted().slice(0).forEach(function (m, i) { fake.reply({ type: "rendered", id: m.id, svg: "<svg>old" + i + "</svg>" }); });
            fake.blocks[2].destroy();
            ContextEditor.setTheme("dark");
            """);

        using JsonDocument posted = Json(engine, "fake.posted().slice(3)");
        JsonElement[] requests = posted.RootElement.EnumerateArray().ToArray();
        Assert.Equal(2, requests.Length);
        Assert.All(requests, r => Assert.Equal("dark", r.GetProperty("theme").GetString()));
        Assert.Equal(new string?[] { "graph TD; A-->B", "graph TD; X-->Y" }, requests.Select(r => r.GetProperty("text").GetString()).ToArray());
        using JsonDocument firstRequests = Json(engine, "fake.posted().slice(0, 3)");
        Assert.All(firstRequests.RootElement.EnumerateArray(), r => Assert.Equal("default", r.GetProperty("theme").GetString()));

        for (int i = 0; i < 2; i++)
        {
            using JsonDocument waiting = Describe(engine, i);
            JsonElement old = Assert.Single(waiting.RootElement.GetProperty("images").EnumerateArray());
            Assert.Equal(DataUrl("<svg>old" + i + "</svg>"), old.GetProperty("src").GetString());
            Assert.True(waiting.RootElement.GetProperty("drawn").GetBoolean());
            Assert.Equal(JsonValueKind.Null, waiting.RootElement.GetProperty("hint").ValueKind);
        }

        engine.Execute("""
            fake.posted().slice(3).forEach(function (m, i) { fake.reply({ type: "rendered", id: m.id, svg: "<svg>new" + i + "</svg>" }); });
            """);
        for (int i = 0; i < 2; i++)
        {
            using JsonDocument shown = Describe(engine, i);
            JsonElement image = Assert.Single(shown.RootElement.GetProperty("images").EnumerateArray());
            Assert.Equal(DataUrl("<svg>new" + i + "</svg>"), image.GetProperty("src").GetString());
        }

        Assert.Equal(5, engine.Evaluate("fake.posted().length").AsNumber());
    }

    // AC-3: light and cream both draw with Mermaid's "default" theme, so a change between them sends nothing.
    [Fact]
    public void ThemeChange_LightAndCream_NoRedraw()
    {
        Engine engine = Load();
        engine.Execute("""
            ContextEditor.setTheme("light");
            fake.mount("graph TD; A-->B");
            fake.load();
            fake.reply({ type: "rendered", id: fake.posted()[0].id, svg: "<svg/>" });
            ContextEditor.setTheme("cream");
            ContextEditor.setTheme("light");
            """);

        Assert.Equal(1, engine.Evaluate("fake.posted().length").AsNumber());
    }

    // AC-3: with no app theme, an OS change to dark redraws each diagram with "dark"; firing again unchanged sends
    // nothing.
    [Fact]
    public void ColourSchemeChange_NoAppTheme_Redraws()
    {
        Engine engine = Load();
        engine.Execute("""
            ContextEditor.setTheme("system");
            fake.mount("graph TD; A-->B");
            fake.mount("graph TD; X-->Y");
            fake.load();
            fake.posted().slice(0).forEach(function (m) { fake.reply({ type: "rendered", id: m.id, svg: "<svg/>" }); });
            fake.media.matches = true;
            fake.changeMedia();
            """);

        Assert.Equal(1, engine.Evaluate("fake.media.handlers.length").AsNumber());
        using JsonDocument posted = Json(engine, "fake.posted().slice(2)");
        JsonElement[] requests = posted.RootElement.EnumerateArray().ToArray();
        Assert.Equal(2, requests.Length);
        Assert.All(requests, r => Assert.Equal("dark", r.GetProperty("theme").GetString()));

        engine.Execute("""
            fake.posted().slice(2).forEach(function (m) { fake.reply({ type: "rendered", id: m.id, svg: "<svg/>" }); });
            fake.changeMedia();
            """);
        Assert.Equal(4, engine.Evaluate("fake.posted().length").AsNumber());
    }

    // AC-3: a theme change while a block's first request is in flight sends nothing at once; the reply with the old
    // theme then sends one request with the new theme.
    [Fact]
    public void ThemeChange_RequestInFlight_RedrawnByItsReply()
    {
        Engine engine = Load();
        engine.Execute("""
            ContextEditor.setTheme("light");
            fake.mount("graph TD; A-->B");
            fake.load();
            ContextEditor.setTheme("dark");
            """);
        Assert.Equal(1, engine.Evaluate("fake.posted().length").AsNumber());

        engine.Execute("fake.reply({ type: \"rendered\", id: fake.posted()[0].id, svg: \"<svg/>\" });");
        using JsonDocument posted = Json(engine, "fake.posted()");
        JsonElement[] requests = posted.RootElement.EnumerateArray().ToArray();
        Assert.Equal(2, requests.Length);
        Assert.Equal("dark", requests[1].GetProperty("theme").GetString());
    }

    // AC-4: the picture swap of a redraw collapses the layout (the region's scroll top drops to 0), and show gives the
    // .current-region its scroll top back.
    [Fact]
    public void Redraw_KeepsTheRegionScrollTop()
    {
        Engine engine = Load();
        engine.Execute("""
            ContextEditor.setTheme("light");
            fake.mount("graph TD; A-->B");
            fake.load();
            fake.reply({ type: "rendered", id: fake.posted()[0].id, svg: "<svg/>" });
            var region = { scrollTop: 240 };
            fake.blocks[0].dom.region = region;
            fake.blocks[0].dom.children[2].onReplace = function () { region.scrollTop = 0; };
            ContextEditor.setTheme("dark");
            fake.reply({ type: "rendered", id: fake.posted()[1].id, svg: "<svg>dark</svg>" });
            """);

        Assert.Equal(240, engine.Evaluate("region.scrollTop").AsNumber());
        Assert.Equal(DataUrl("<svg>dark</svg>"), engine.Evaluate("fake.blocks[0].dom.children[2].children[0].src").AsString());
    }

    // AC-8: an SVG of MaxSvgChars + 1 chars shows the failed hint and no IMG.
    [Fact]
    public void Rendered_OverTheSvgCap_ShowsFailedHint()
    {
        Engine engine = Load();
        engine.Execute("""
            fake.mount("graph TD; A-->B");
            fake.load();
            fake.reply({ type: "rendered", id: fake.posted()[0].id, svg: "<svg" + "a".repeat(4999997) });
            """);

        using JsonDocument state = Describe(engine, 0);
        Assert.Equal("Can't draw this diagram.", state.RootElement.GetProperty("hint").GetString());
        Assert.Empty(state.RootElement.GetProperty("images").EnumerateArray());
        Assert.False(state.RootElement.GetProperty("drawn").GetBoolean());
    }

    // AC-7: svgDataUrl is the base64 of the SVG's UTF-8 bytes, for non-ASCII text and every length mod 3.
    [Theory]
    [InlineData("<svg><text>Größe ✓</text></svg>")]
    [InlineData("<svg/>")]
    [InlineData("<svg/>a")]
    [InlineData("<svg/>ab")]
    [InlineData("<svg><text>😀 ü</text></svg>")]
    [InlineData("")]
    public void SvgDataUrl_DecodesBackToTheSvg(string svg)
    {
        Engine engine = Load();
        engine.SetValue("input", svg);
        string url = engine.Evaluate("ContextEditor.svgDataUrl(input)").AsString();

        Assert.Equal(DataUrl(svg), url);
        Assert.Equal(svg, Encoding.UTF8.GetString(Convert.FromBase64String(url[DataPrefix.Length..])));
    }

    // AC-7: the three sample lengths cover every remainder mod 3 of the UTF-8 byte count.
    [Fact]
    public void SvgDataUrl_SamplesCoverEveryRemainder()
    {
        int[] remainders = new[] { "<svg/>", "<svg/>a", "<svg/>ab" }.Select(s => Encoding.UTF8.GetByteCount(s) % 3).Order().ToArray();

        Assert.Equal([0, 1, 2], remainders);
    }

    // AC-9: mermaid.js makes no blob: URLs; view.js still makes attachment images through URL.createObjectURL.
    [Fact]
    public void Sources_MermaidHasNoBlobUrl_ViewKeepsIt()
    {
        string src = Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "editor", "src");
        string mermaid = File.ReadAllText(Path.Combine(src, "mermaid.js"));
        string view = File.ReadAllText(Path.Combine(src, "view.js"));

        Assert.DoesNotContain("createObjectURL", mermaid, StringComparison.Ordinal);
        Assert.DoesNotContain("revokeObjectURL", mermaid, StringComparison.Ordinal);
        Assert.DoesNotContain("blob:", mermaid, StringComparison.Ordinal);
        Assert.Contains("URL.createObjectURL", view, StringComparison.Ordinal);
    }

    // AC-5: the docs describe the redraw and the data: URL in the page's CSP.
    [Fact]
    public void Docs_DescribeRedrawAndDataUrl()
    {
        string docs = Path.Combine(RepoFiles.Root(), "docs");
        string editor = File.ReadAllText(Path.Combine(docs, "desktop-editor.md"));
        string features = File.ReadAllText(Path.Combine(docs, "desktop-features.md"));

        Assert.DoesNotContain("Drawn diagrams are not redrawn on a change.", editor, StringComparison.Ordinal);
        Assert.Contains("img-src 'self' blob: data:", features, StringComparison.Ordinal);
    }

    private static Engine Load()
    {
        string path = Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "editor", "editor.js");
        Engine engine = BundleEngine.Create();
        engine.Execute(Fakes);
        engine.Execute(File.ReadAllText(path));
        return engine;
    }

    private static JsonDocument Describe(Engine engine, int index) => Json(engine, "fake.describe(" + index + ")");

    private static JsonDocument Json(Engine engine, string expression) =>
        JsonDocument.Parse(engine.Evaluate("JSON.stringify(" + expression + ")").AsString());

    private static string DataUrl(string svg) => DataPrefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(svg));
}
