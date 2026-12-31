using Jint;

namespace Context.Tests;

// 1130 AC-3, AC-10: wwwroot/pagemenu.js in Jint, each test on its own Engine with a fake window (size and listeners), a
// fake status bar, and a pill and a menu whose sizes the test sets.
public sealed class PageMenuScriptTests
{
    private static Engine Load(int width = 1200, int height = 800, int statusBar = 24)
    {
        Engine engine = new();
        engine.SetValue("barHeight", statusBar);
        engine.SetValue("startWidth", width);
        engine.SetValue("startHeight", height);
        engine.Execute("""
            const window = globalThis;
            window.innerWidth = startWidth;
            window.innerHeight = startHeight;
            let listeners = [];
            window.addEventListener = (type, fn, capture) => { listeners.push({ type, fn, capture: capture === true }); };
            window.removeEventListener = (type, fn, capture) => {
                listeners = listeners.filter(l => !(l.type === type && l.fn === fn && l.capture === (capture === true)));
            };
            function fire(type) { for (const l of listeners.filter(l => l.type === type)) { l.fn({ type }); } }
            const document = { querySelector: selector => selector === '.status-bar' && barHeight >= 0
                ? { getBoundingClientRect: () => ({ top: window.innerHeight - barHeight, height: barHeight }) } : null };
            let observed = [];
            window.ResizeObserver = class {
                constructor(fn) { this.fn = fn; }
                observe(target) { observed.push({ target, fn: this.fn, owner: this }); }
                disconnect() { observed = observed.filter(o => o.owner !== this); }
            };
            const bar = {};
            const pill = { box: { right: 0, bottom: 0 }, getBoundingClientRect() { return this.box; },
                closest: selector => selector === '.editor-bar' ? bar : null };
            const menu = { offsetWidth: 200, style: {} };
            function pillAt(right, bottom) { pill.box = { right, bottom }; }
            """);
        engine.Execute(File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "pagemenu.js")));
        return engine;
    }

    private static string Style(Engine engine, string name) => engine.Evaluate($"String(menu.style.{name})").AsString();

    private static (string Left, string Top, string MaxHeight) Placed(Engine engine)
    {
        Assert.Equal("visible", Style(engine, "visibility"));
        return (Style(engine, "left"), Style(engine, "top"), Style(engine, "maxHeight"));
    }

    private static int Listeners(Engine engine) => (int)engine.Evaluate("listeners.length").AsNumber();

    private static int Observed(Engine engine) => (int)engine.Evaluate("observed.length").AsNumber();

    [Fact]
    public void Script_SetsAFrozenContextPageMenu()
    {
        Engine engine = Load();
        Assert.True(engine.Evaluate("Object.isFrozen(window.ContextPageMenu)").AsBoolean());
        Assert.Equal("function", engine.Evaluate("typeof ContextPageMenu.place").AsString());
        Assert.Equal("function", engine.Evaluate("typeof ContextPageMenu.release").AsString());
    }

    // Under the pill (4px gap), right edges aligned, at most down to 8px above the status bar; near an edge the menu
    // moves inside, and with less than 160px below it moves up until it has 160px.
    [Theory]
    [InlineData(1200, 800, 24, 900, 90, "700px", "94px", "674px")] // a normal window
    [InlineData(1200, 800, 24, 1198, 90, "992px", "94px", "674px")] // 8px from the right edge
    [InlineData(1200, 800, 24, 120, 90, "8px", "94px", "674px")] // a pill near the left edge (a narrow left pane)
    [InlineData(480, 360, 24, 470, 90, "270px", "94px", "234px")] // the smallest window
    [InlineData(480, 360, 24, 470, 250, "270px", "168px", "160px")] // the bar pushed down by banners
    [InlineData(480, 100, 24, 470, 90, "270px", "8px", "60px")] // never above the window's top edge
    [InlineData(1200, 800, 0, 900, 90, "700px", "94px", "698px")] // the status bar is hidden (focus mode)
    [InlineData(1200, 800, -1, 900, 90, "700px", "94px", "698px")] // no status bar at all
    public void Place_KeepsTheMenuInTheWindow(
        int width, int height, int statusBar, int right, int bottom, string left, string top, string maxHeight)
    {
        Engine engine = Load(width, height, statusBar);

        engine.Execute($"pillAt({right}, {bottom}); ContextPageMenu.place(pill, menu, 'm');");

        Assert.Equal((left, top, maxHeight), Placed(engine));
    }

    // A resize or a scroll while the menu is open places it again; after release neither does.
    [Fact]
    public void ResizeAndScroll_PlaceAgain_UntilReleased()
    {
        Engine engine = Load();
        engine.Execute("pillAt(900, 90); ContextPageMenu.place(pill, menu, 'm');");
        Assert.Equal(2, Listeners(engine));
        Assert.True(engine.Evaluate("listeners.find(l => l.type === 'scroll').capture").AsBoolean());

        engine.Execute("window.innerWidth = 480; window.innerHeight = 360; pillAt(470, 90); fire('resize');");
        Assert.Equal(("270px", "94px", "234px"), Placed(engine));

        engine.Execute("pillAt(470, 60); fire('scroll');");
        Assert.Equal(("270px", "64px", "264px"), Placed(engine));

        engine.Execute("ContextPageMenu.release('m'); pillAt(300, 200); fire('resize'); fire('scroll');");
        Assert.Equal(0, Listeners(engine));
        Assert.Equal(("270px", "64px", "264px"), Placed(engine));
    }

    // A fixed box shrinks to the room right of its left edge: the menu is measured at 0, so one wider than its minimum
    // still ends at the pill after the window narrows.
    [Fact]
    public void Place_MeasuresTheMenuWhereItHasRoom()
    {
        Engine engine = Load();
        engine.Execute("""
            Object.defineProperty(menu, 'offsetWidth', {
                get: () => Math.min(300, Math.max(200, window.innerWidth - parseFloat(menu.style.left || '0')))
            });
            pillAt(900, 90);
            ContextPageMenu.place(pill, menu, 'm');
            window.innerWidth = 480;
            pillAt(470, 90);
            fire('resize');
            """);

        Assert.Equal("170px", Placed(engine).Left);
    }

    // The sidebars fold or open after the window's resize event, which moves the pill: the header's own size change places
    // the menu again, until it is released.
    [Fact]
    public void HeaderSizeChange_PlacesAgain_UntilReleased()
    {
        Engine engine = Load();
        engine.Execute("pillAt(900, 90); ContextPageMenu.place(pill, menu, 'm');");
        Assert.Equal(1, Observed(engine));
        Assert.True(engine.Evaluate("observed[0].target === bar").AsBoolean());

        engine.Execute("pillAt(1100, 90); observed[0].fn();");
        Assert.Equal(("900px", "94px", "674px"), Placed(engine));

        engine.Execute("ContextPageMenu.release('m');");
        Assert.Equal(0, Observed(engine));
    }

    // Placing the same menu again keeps one pair of listeners; an unknown id or a missing element does nothing.
    [Fact]
    public void PlaceTwice_OnePair_UnknownOrMissing_Nothing()
    {
        Engine engine = Load();
        engine.Execute("ContextPageMenu.release('none'); ContextPageMenu.place(null, menu, 'm'); ContextPageMenu.place(pill, null, 'm');");
        Assert.Equal(0, Listeners(engine));
        Assert.Equal("undefined", Style(engine, "top"));

        engine.Execute("ContextPageMenu.place(pill, menu, 'm'); ContextPageMenu.place(pill, menu, 'm'); ContextPageMenu.release('other');");
        Assert.Equal(2, Listeners(engine));
        Assert.Equal(1, Observed(engine));
        engine.Execute("ContextPageMenu.release('m'); ContextPageMenu.release('m');");
        Assert.Equal(0, Listeners(engine));
    }
}
