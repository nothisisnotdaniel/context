using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;

namespace Context.Tests;

// 1130: the note header's More actions pill and its menu, rendered on their own (job 200's tests, moved here from
// TopBarTests when the menu left the top bar). Everything here renders synchronously, so nothing waits.
public sealed class PageMenuTests : IDisposable
{
    private readonly BunitContext context = new();
    private readonly List<string> chosen = [];
    private int opens;
    private int escapes;

    public PageMenuTests()
    {
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddTransient<EditorInterop>();
    }

    public void Dispose() => context.Dispose();

    private static IReadOnlyList<PageAction> Actions() =>
    [
        new PageAction("rename", "Rename"),
        new PageAction("history", "History", false),
        new PageAction("delete", "Delete"),
    ];

    private IRenderedComponent<PageMenu> Render(IReadOnlyList<PageAction> actions, bool disabled = false) =>
        context.Render<PageMenu>(p => p
            .Add(c => c.PageActions, actions)
            .Add(c => c.PageActionsDisabled, disabled)
            .Add(c => c.OnPageAction, EventCallback.Factory.Create<string>(this, id => chosen.Add(id)))
            .Add(c => c.OnOpen, EventCallback.Factory.Create(this, () => opens++))
            .Add(c => c.OnEscape, EventCallback.Factory.Create(this, () => escapes++)));

    private static void ClickPill(IRenderedComponent<PageMenu> cut) =>
        StaleClick.Fire(() => cut.Find("button.page-menu-open"), e => e.ClickAsync(new MouseEventArgs()));

    private static void MenuKey(IRenderedComponent<PageMenu> cut, string key) =>
        StaleClick.Fire(() => cut.Find(".page-menu"), e => e.KeyDownAsync(new KeyboardEventArgs { Key = key }));

    private static string Ref(IRenderedComponent<PageMenu> cut, string path) => ElementRefs.Id<PageMenu, PageMenu>(cut, path);

    private static void AssertClosed(IRenderedComponent<PageMenu> cut)
    {
        Assert.Empty(cut.FindAll(".page-menu"));
        Assert.Empty(cut.FindAll(".page-menu-backdrop"));
        Assert.Equal("false", cut.Find("button.page-menu-open").GetAttribute("aria-expanded"));
    }

    // The calls with this identifier, read on the renderer's dispatcher, where they are recorded (job 491).
    private IReadOnlyList<JSRuntimeInvocation> Calls(string identifier) =>
        AllCalls().Where(i => i.Identifier == identifier).ToList();

    private IReadOnlyList<JSRuntimeInvocation> AllCalls() =>
        BoundedWait.Result(
            context.Renderer.Dispatcher.InvokeAsync(() => context.JSInterop.Invocations.ToList()),
            BoundedWait.Dispatcher,
            "PageMenuTests.AllCalls on the renderer's dispatcher");

    private string? LastFocusId()
    {
        IReadOnlyList<JSRuntimeInvocation> calls = Calls("Blazor._internal.domWrapper.focus");
        return calls.Count == 0 ? null : Assert.IsType<ElementReference>(calls[^1].Arguments[0]).Id;
    }

    // AC-4: one closed icon pill, a real button in Tab order; a click opens the menu, a second click closes it.
    [Fact]
    public void Render_Pill_ClickOpensMenu()
    {
        IRenderedComponent<PageMenu> cut = Render(Actions());

        IElement open = Assert.Single(cut.FindAll("div.page-actions > button.page-menu-open"));
        Assert.Equal("button", open.GetAttribute("type"));
        Assert.Equal("More actions", open.GetAttribute("aria-label"));
        Assert.Equal("More actions", open.GetAttribute("title"));
        Assert.Equal("menu", open.GetAttribute("aria-haspopup"));
        Assert.Equal("false", open.GetAttribute("aria-expanded"));
        Assert.False(open.HasAttribute("disabled"));
        Assert.False(open.HasAttribute("tabindex"));
        Assert.Equal("true", Assert.Single(open.QuerySelectorAll("svg")).GetAttribute("aria-hidden"));
        Assert.Equal(string.Empty, open.TextContent.Trim());
        Assert.Empty(cut.FindAll(".page-menu"));

        ClickPill(cut);

        Assert.Equal(1, opens);
        Assert.Equal("true", cut.Find("button.page-menu-open").GetAttribute("aria-expanded"));
        IElement menu = cut.Find("div.page-menu[role=menu]");
        Assert.Equal("More actions", menu.GetAttribute("aria-label"));
        IReadOnlyList<IElement> items = cut.FindAll(".page-menu button");
        Assert.Equal(["Rename", "History", "Delete"], items.Select(b => b.TextContent).ToArray());
        Assert.Equal(["rename", "history", "delete"], items.Select(b => b.ClassName ?? string.Empty).ToArray());
        Assert.Equal(["menuitem", "menuitemcheckbox", "menuitem"], items.Select(b => b.GetAttribute("role") ?? string.Empty).ToArray());
        Assert.Equal("false", items[1].GetAttribute("aria-checked"));
        Assert.All(items, b => Assert.Equal("button", b.GetAttribute("type")));
        Assert.All(items, b => Assert.Equal("-1", b.GetAttribute("tabindex")));

        ClickPill(cut);

        AssertClosed(cut);
        Assert.Equal(1, opens);
    }

    // AC-4: no actions, nothing rendered.
    [Fact]
    public void Render_NoActions_Nothing()
    {
        Assert.Equal(string.Empty, Render([]).Markup.Trim());
    }

    // AC-7: disabled while busy, and an open menu closes when the parent disables it.
    [Fact]
    public void Disabled_ButtonDisabled_OpenMenuHidden()
    {
        IRenderedComponent<PageMenu> cut = Render(Actions(), disabled: true);
        Assert.True(cut.Find("button.page-menu-open").HasAttribute("disabled"));

        IRenderedComponent<PageMenu> other = Render(Actions());
        ClickPill(other);
        Assert.Single(other.FindAll(".page-menu"));
        other.Render(p => p.Add(c => c.PageActionsDisabled, true));

        AssertClosed(other);
        Assert.True(other.Find("button.page-menu-open").HasAttribute("disabled"));
        Assert.Empty(chosen);
    }

    // A menu hidden by an empty list or by disabling stays closed when the actions come back.
    [Fact]
    public void HiddenMenu_StaysClosed_WhenActionsReturn()
    {
        IRenderedComponent<PageMenu> cut = Render(Actions());

        ClickPill(cut);
        cut.Render(p => p.Add(c => c.PageActions, []));
        Assert.Empty(cut.FindAll("button.page-menu-open"));
        cut.Render(p => p.Add(c => c.PageActions, Actions()));
        AssertClosed(cut);

        ClickPill(cut);
        cut.Render(p => p.Add(c => c.PageActionsDisabled, true));
        cut.Render(p => p.Add(c => c.PageActionsDisabled, false));
        AssertClosed(cut);
        Assert.Empty(chosen);
    }

    // AC-5: opening focuses the first item; arrows move and wrap; Return or Space runs the focused item once and closes
    // the menu.
    [Theory]
    [InlineData("Enter")]
    [InlineData(" ")]
    public void Keys_ArrowsWrap_RunKeyRunsFocusedItem(string run)
    {
        IRenderedComponent<PageMenu> cut = Render(Actions());

        ClickPill(cut);
        string first = Ref(cut, "items[0]");
        string second = Ref(cut, "items[1]");
        string last = Ref(cut, "items[^1]");
        Assert.Equal(first, LastFocusId());

        MenuKey(cut, "ArrowDown");
        Assert.Equal(second, LastFocusId());

        MenuKey(cut, "ArrowDown");
        MenuKey(cut, "ArrowDown");
        Assert.Equal(first, LastFocusId());

        MenuKey(cut, "ArrowUp");
        Assert.Equal(last, LastFocusId());
        Assert.Empty(chosen);

        MenuKey(cut, run);

        Assert.Equal(["delete"], chosen);
        AssertClosed(cut);
    }

    // AC-5: Esc or Tab closes the menu, runs nothing and gives the focus back to the pill.
    [Theory]
    [InlineData("Escape", 1)]
    [InlineData("Tab", 0)]
    public void Keys_CloseKey_ClosesAndFocusesThePill(string key, int raisedEscapes)
    {
        IRenderedComponent<PageMenu> cut = Render(Actions());
        string button = Ref(cut, "menuButton");

        ClickPill(cut);
        MenuKey(cut, "ArrowDown");
        MenuKey(cut, key);

        AssertClosed(cut);
        Assert.Empty(chosen);
        Assert.Equal(button, LastFocusId());
        Assert.Equal(raisedEscapes, escapes);
    }

    // AC-5: an Escape on the closed menu's pill raises OnEscape (the note editor then leaves focus mode on); other keys
    // don't.
    [Fact]
    public void Pill_Escape_RaisesOnEscape()
    {
        IRenderedComponent<PageMenu> cut = Render(Actions());

        StaleClick.Fire(() => cut.Find("button.page-menu-open"), e => e.KeyDownAsync(new KeyboardEventArgs { Key = "a" }));
        Assert.Equal(0, escapes);
        StaleClick.Fire(() => cut.Find("button.page-menu-open"), e => e.KeyDownAsync(new KeyboardEventArgs { Key = "Escape" }));

        Assert.Equal(1, escapes);
        AssertClosed(cut);
    }

    // OnPageAction receives the clicked item's id once; the menu closes.
    [Fact]
    public void Click_Item_RaisesItsIdOnce()
    {
        IRenderedComponent<PageMenu> cut = Render(Actions());

        ClickPill(cut);
        StaleClick.Fire(() => cut.Find(".page-menu button.history"), e => e.ClickAsync(new MouseEventArgs()));

        Assert.Equal(["history"], chosen);
        AssertClosed(cut);
    }

    // The backdrop closes the menu and raises nothing.
    [Fact]
    public void Backdrop_ClosesWithoutRunning()
    {
        IRenderedComponent<PageMenu> cut = Render(Actions());

        ClickPill(cut);
        StaleClick.Fire(() => cut.Find(".page-menu-backdrop"), e => e.ClickAsync(new MouseEventArgs()));

        AssertClosed(cut);
        Assert.Empty(chosen);
    }

    // AC-7, AC-9: CloseMenu closes the menu and moves no focus; FocusMenuButton waits until the pill is enabled.
    [Fact]
    public async Task CloseMenu_KeepsFocus_FocusMenuButton_WaitsUntilEnabled()
    {
        IRenderedComponent<PageMenu> cut = Render(Actions());
        string button = Ref(cut, "menuButton");
        ClickPill(cut);
        string? item = LastFocusId();

        await cut.InvokeAsync(() => cut.Instance.CloseMenu());
        AssertClosed(cut);
        Assert.Equal(item, LastFocusId());

        cut.Render(p => p.Add(c => c.PageActionsDisabled, true));
        await cut.InvokeAsync(() => cut.Instance.FocusMenuButton());
        Assert.Equal(item, LastFocusId());
        cut.Render(p => p.Add(c => c.PageActionsDisabled, false));
        Assert.Equal(button, LastFocusId());
    }

    // AC-10: each opening places the menu once under the pill, before its first item takes the focus (it is hidden until
    // then), and moving in the menu doesn't place it again; closing releases it.
    [Fact]
    public void Open_PlacesOnceBeforeFocus_CloseReleases()
    {
        IRenderedComponent<PageMenu> cut = Render(Actions());
        Assert.Empty(Calls("ContextPageMenu.place"));

        ClickPill(cut);
        MenuKey(cut, "ArrowDown");

        JSRuntimeInvocation place = Assert.Single(Calls("ContextPageMenu.place"));
        string menu = Ref(cut, "menu");
        Assert.Equal(Ref(cut, "menuButton"), Assert.IsType<ElementReference>(place.Arguments[0]).Id);
        Assert.Equal(menu, Assert.IsType<ElementReference>(place.Arguments[1]).Id);
        Assert.Equal(menu, place.Arguments[2]);
        string[] order = AllCalls().Select(i => i.Identifier).ToArray();
        Assert.True(Array.IndexOf(order, "ContextPageMenu.place") < Array.IndexOf(order, "Blazor._internal.domWrapper.focus"));
        Assert.Empty(Calls("ContextPageMenu.release"));

        MenuKey(cut, "Escape");
        Assert.Equal(menu, Assert.Single(Calls("ContextPageMenu.release")).Arguments[0]);

        ClickPill(cut);
        Assert.Equal(2, Calls("ContextPageMenu.place").Count);
    }

    // AC-10: disposing with the menu open releases it (another note opened); with the menu closed there is nothing to do.
    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task Dispose_ReleasesAnOpenMenu(bool open, int releases)
    {
        IRenderedComponent<PageMenu> cut = Render(Actions());
        if (open)
        {
            ClickPill(cut);
        }

        await context.DisposeComponentsAsync();

        Assert.Equal(releases, Calls("ContextPageMenu.release").Count);
    }
}
