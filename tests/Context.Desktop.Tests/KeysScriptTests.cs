using Jint;

namespace Context.Tests;

// 948 AC-5: wwwroot/keys.js in Jint, each test on its own Engine with a fake element that records its keydown
// listeners and fake events that count preventDefault and stopPropagation.
public sealed class KeysScriptTests
{
    private static Engine Load()
    {
        Engine engine = new();
        engine.Execute("""
            const window = globalThis;
            function makeElement() {
                return {
                    listeners: [],
                    addEventListener(type, fn) { this.listeners.push({ type, fn }); },
                    removeEventListener(type, fn) { this.listeners = this.listeners.filter(l => !(l.type === type && l.fn === fn)); },
                };
            }
            function press(element, key) {
                const event = { key, prevented: 0, stopped: 0,
                    preventDefault() { this.prevented++; }, stopPropagation() { this.stopped++; } };
                for (const l of element.listeners.filter(l => l.type === 'keydown')) { l.fn(event); }
                return event;
            }
            const el = makeElement();
            """);
        engine.Execute(File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "keys.js")));
        return engine;
    }

    private static (int Prevented, int Stopped) Press(Engine engine, string key)
    {
        engine.SetValue("pressed", key);
        return ((int)engine.Evaluate("press(el, pressed).prevented").AsNumber(),
            (int)engine.Evaluate("press(el, pressed).stopped").AsNumber());
    }

    private static void PreventDayKeys(Engine engine) =>
        engine.Execute("ContextKeys.prevent(el, 'grid', ['ArrowLeft', 'ArrowRight', 'ArrowUp', 'ArrowDown', 'PageUp', 'PageDown'])");

    private static int Listeners(Engine engine) => (int)engine.Evaluate("el.listeners.filter(l => l.type === 'keydown').length").AsNumber();

    [Fact]
    public void Script_SetsAFrozenContextKeys()
    {
        Engine engine = Load();
        Assert.True(engine.Evaluate("Object.isFrozen(window.ContextKeys)").AsBoolean());
        Assert.Equal("function", engine.Evaluate("typeof ContextKeys.prevent").AsString());
        Assert.Equal("function", engine.Evaluate("typeof ContextKeys.release").AsString());
    }

    [Theory]
    [InlineData("ArrowLeft")]
    [InlineData("ArrowRight")]
    [InlineData("ArrowUp")]
    [InlineData("ArrowDown")]
    [InlineData("PageUp")]
    [InlineData("PageDown")]
    public void ListedKey_PreventedOnce_NotStopped(string key)
    {
        Engine engine = Load();
        PreventDayKeys(engine);

        Assert.Equal((1, 0), Press(engine, key));
    }

    [Theory]
    [InlineData("Tab")]
    [InlineData("Enter")]
    [InlineData("Escape")]
    [InlineData("a")]
    [InlineData("Home")]
    [InlineData("End")]
    [InlineData(" ")]
    public void OtherKey_NeitherPreventedNorStopped(string key)
    {
        Engine engine = Load();
        PreventDayKeys(engine);

        Assert.Equal((0, 0), Press(engine, key));
    }

    [Fact]
    public void ChangingThePassedArray_ChangesNothing()
    {
        Engine engine = Load();
        engine.Execute("const keys = ['ArrowUp', 'ArrowDown']; ContextKeys.prevent(el, 'results', keys); keys.push('Tab'); keys.splice(0, 1);");

        Assert.Equal((1, 0), Press(engine, "ArrowUp"));
        Assert.Equal((1, 0), Press(engine, "ArrowDown"));
        Assert.Equal((0, 0), Press(engine, "Tab"));
    }

    [Fact]
    public void SecondPrevent_SameId_LeavesOneListener()
    {
        Engine engine = Load();
        PreventDayKeys(engine);
        engine.Execute("ContextKeys.prevent(el, 'grid', ['ArrowUp'])");

        Assert.Equal(1, Listeners(engine));
        Assert.Equal((1, 0), Press(engine, "ArrowUp"));
        Assert.Equal((0, 0), Press(engine, "PageDown"));
    }

    [Fact]
    public void Release_RemovesTheListener_UnknownIdDoesNothing()
    {
        Engine engine = Load();
        PreventDayKeys(engine);

        engine.Execute("ContextKeys.release('nothing'); ContextKeys.release(null); ContextKeys.release(undefined);");
        Assert.Equal(1, Listeners(engine));
        engine.Execute("ContextKeys.release('grid')");

        Assert.Equal(0, Listeners(engine));
        Assert.Equal((0, 0), Press(engine, "ArrowDown"));
        engine.Execute("ContextKeys.release('grid')");
        Assert.Equal(0, Listeners(engine));
    }
}
