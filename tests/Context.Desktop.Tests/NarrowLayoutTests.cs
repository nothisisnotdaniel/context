using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace Context.Tests;

// 836: the narrow view: below their widths Main shows the right sidebar, then the left one, collapsed for the view
// only, brings them back when the window widens and never saves; Capture keeps working there.
public sealed class NarrowLayoutTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private const string SavedLayout =
        "{\"sidebars\":{\"left\":{\"width\":240,\"collapsed\":false},\"right\":{\"width\":280,\"collapsed\":false}}}";

    private readonly DesktopFixture data = new();
    private int saves;

    public void Dispose() => data.Dispose();

    private string SettingsPath => Path.Combine(data.Root, SettingsStore.FileName);

    // Renders Main and waits until the saved layout is applied, the width reports are heard and every load the page
    // starts by itself has rendered; from then on, every DesktopActions write is counted.
    private async Task<IRenderedComponent<Main>> RenderSettledAsync()
    {
        data.WriteNote("Plan", "# Plan\n");
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        Assert.True(await data.SidebarsSet.WaitAsync(Wait));
        Assert.True(await data.WidthWatched.WaitAsync(Wait));
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup, StringComparison.Ordinal), Wait);
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        await cut.InvokeAsync(() => { });
        data.Actions!.BeforeWrite = () => Interlocked.Increment(ref saves);
        return cut;
    }

    private static async Task WidthAsync(IRenderedComponent<Main> cut, int width, string layoutClass)
    {
        await DesktopFixture.ReportWidthAsync(cut, width);
        cut.WaitForAssertion(() => Assert.Equal(layoutClass, cut.Find(".layout").ClassName), Wait);
    }

    // The sidebar markup without Blazor's event handler ids, which a render may renumber.
    private static string SidebarMarkup(IRenderedComponent<Main> cut) =>
        Regex.Replace(
            cut.Find(".activity-strip").OuterHtml + cut.Find(".todos-region .sidebar-head").OuterHtml
            + string.Join("|", cut.FindAll(".sidebar-resizer").Select(r => r.ClassName))
            + string.Join("|", cut.FindAll(".sidebar-panels").Select(p => p.HasAttribute("hidden"))),
            @"blazor:on\w+=""\d+""",
            string.Empty);

    private static void AssertToggle(IRenderedComponent<Main> cut, string side, bool collapsed)
    {
        IElement toggle = cut.Find($".{side}-toggle");
        string text = (collapsed ? "Expand " : "Collapse ") + side + " sidebar";
        Assert.Equal(text, toggle.GetAttribute("aria-label"));
        Assert.Equal(text, toggle.GetAttribute("title"));
        Assert.Equal(collapsed ? "false" : "true", toggle.GetAttribute("aria-expanded"));
        string region = side == "left" ? ".notes-region" : ".todos-region";
        Assert.Equal(collapsed, cut.Find($"{region} .sidebar-panels").HasAttribute("hidden"));
        Assert.Equal(collapsed, cut.FindAll($".{side}-resizer").Count == 0);
    }

    // 836 AC-3, AC-7: 900 collapses the right side, 600 both, 1084 neither; the toggles say Expand while collapsed,
    // settings.json keeps its bytes and nothing is saved.
    [Fact]
    public async Task Widths_CollapseRightThenLeft_AndComeBack_NothingSaved()
    {
        data.WriteFile(SettingsStore.FileName, SavedLayout);
        byte[] before = File.ReadAllBytes(SettingsPath);
        IRenderedComponent<Main> cut = await RenderSettledAsync();

        await WidthAsync(cut, 900, "layout right-collapsed narrow");
        AssertToggle(cut, "left", false);
        AssertToggle(cut, "right", true);

        await WidthAsync(cut, 600, "layout left-collapsed right-collapsed narrow");
        AssertToggle(cut, "left", true);
        AssertToggle(cut, "right", true);

        await WidthAsync(cut, 1084, "layout");
        AssertToggle(cut, "left", false);
        AssertToggle(cut, "right", false);

        await WidthAsync(cut, 400, "layout left-collapsed right-collapsed narrow");
        await WidthAsync(cut, 956, "layout");

        Assert.Equal(before, File.ReadAllBytes(SettingsPath));
        Assert.Equal(0, saves);
        Assert.Equal([(240, 280)], data.Sidebars());
    }

    // 836 AC-3: a side saved collapsed stays collapsed at every width; the narrow class follows the width (below 956)
    // and is gone at 2000; nothing is saved.
    [Fact]
    public async Task SavedCollapsedSide_StaysCollapsed_NothingSaved()
    {
        data.WriteFile(
            SettingsStore.FileName,
            "{\"sidebars\":{\"left\":{\"width\":240,\"collapsed\":false},\"right\":{\"width\":280,\"collapsed\":true}}}");
        byte[] before = File.ReadAllBytes(SettingsPath);
        IRenderedComponent<Main> cut = await RenderSettledAsync();
        cut.WaitForAssertion(() => Assert.Equal("layout right-collapsed", cut.Find(".layout").ClassName), Wait);

        await WidthAsync(cut, 701, "layout left-collapsed right-collapsed narrow");
        await WidthAsync(cut, 702, "layout right-collapsed narrow");
        await WidthAsync(cut, 2000, "layout right-collapsed");

        Assert.Equal(before, File.ReadAllBytes(SettingsPath));
        Assert.Equal(0, saves);
    }

    // 836 AC-8: with no width reported, and at 1084, the layout's class and the sidebar markup are today's.
    [Fact]
    public async Task NoWidthOr1084_LayoutIsToday()
    {
        IRenderedComponent<Main> cut = await RenderSettledAsync();
        Assert.Equal("layout", cut.Find(".layout").ClassName);
        string today = SidebarMarkup(cut);
        AssertToggle(cut, "left", false);
        AssertToggle(cut, "right", false);

        await WidthAsync(cut, 1084, "layout");
        cut.Render();

        Assert.Equal(today, SidebarMarkup(cut));
        Assert.Equal(0, saves);
    }

    // 836 AC-1 (round 2): with both sides saved collapsed the narrow view collapses nothing, yet at 480 and 400 the
    // top bar still takes its narrow form, and at 956 its full one again; Capture works there; nothing is saved.
    [Fact]
    public async Task BothSavedCollapsed_NarrowWindow_GetsTheNarrowTopBar()
    {
        data.WriteFile(
            SettingsStore.FileName,
            "{\"sidebars\":{\"left\":{\"width\":240,\"collapsed\":true},\"right\":{\"width\":280,\"collapsed\":true}}}");
        byte[] before = File.ReadAllBytes(SettingsPath);
        IRenderedComponent<Main> cut = await RenderSettledAsync();
        cut.WaitForAssertion(
            () => Assert.Equal("layout left-collapsed right-collapsed", cut.Find(".layout").ClassName),
            Wait);

        await WidthAsync(cut, 480, "layout left-collapsed right-collapsed narrow");
        await WidthAsync(cut, 400, "layout left-collapsed right-collapsed narrow");
        await StaleClick.ClickAsync(cut, "button.capture-open");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".capture-pop")), Wait);
        await StaleClick.InputAsync(cut, ".capture-pop input", new ChangeEventArgs { Value = "buy milk" });
        await StaleClick.KeyDownAsync(cut, ".capture-pop input", new KeyboardEventArgs { Key = "Enter" });
        cut.WaitForAssertion(() => Assert.Equal("Captured.", cut.Find(".main-status").TextContent), Wait);
        Assert.Equal("# inbox\n- 2026-10-29 10:05 buy milk\n", File.ReadAllText(Path.Combine(data.Root, "inbox.md")));

        await WidthAsync(cut, 955, "layout left-collapsed right-collapsed narrow");
        await WidthAsync(cut, 956, "layout left-collapsed right-collapsed");

        Assert.Equal(before, File.ReadAllBytes(SettingsPath));
    }

    // 836 AC-11: a width of 0, below 0 or over 100000 is ignored: the view stays as the last good report left it.
    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(100001)]
    [InlineData(int.MaxValue)]
    public async Task BadWidth_IsIgnored(int width)
    {
        IRenderedComponent<Main> cut = await RenderSettledAsync();
        await WidthAsync(cut, 600, "layout left-collapsed right-collapsed narrow");

        await DesktopFixture.ReportWidthAsync(cut, width);
        cut.Render();

        Assert.Equal("layout left-collapsed right-collapsed narrow", cut.Find(".layout").ClassName);
        await WidthAsync(cut, 100000, "layout");
    }

    // 836 AC-1, AC-9: at 600 (both sides shown collapsed) Capture opens its popover with the focus in its field, and
    // Return appends the typed line to the inbox exactly once.
    [Fact]
    public async Task Narrow_Capture_OpensFocusesAndAppendsOnce()
    {
        IRenderedComponent<Main> cut = await RenderSettledAsync();
        await WidthAsync(cut, 600, "layout left-collapsed right-collapsed narrow");

        await StaleClick.ClickAsync(cut, "button.capture-open");

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".capture-pop")), Wait);
        cut.WaitForAssertion(
            () => Assert.Contains(
                data.JsCalls().Where(i => i.Identifier == "Blazor._internal.domWrapper.focus"),
                i => i.Arguments[0] is ElementReference r && r.Id == ElementRefs.Id<TopBar, Main>(cut, "captureField")),
            Wait);
        await StaleClick.InputAsync(cut, ".capture-pop input", new ChangeEventArgs { Value = "buy milk" });
        await StaleClick.KeyDownAsync(cut, ".capture-pop input", new KeyboardEventArgs { Key = "Enter" });

        cut.WaitForAssertion(() => Assert.Equal("Captured.", cut.Find(".main-status").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".capture-pop")), Wait);
        Assert.Equal("# inbox\n- 2026-10-29 10:05 buy milk\n", File.ReadAllText(Path.Combine(data.Root, "inbox.md")));
        Assert.Equal("layout left-collapsed right-collapsed narrow", cut.Find(".layout").ClassName);
    }

    // 836 AC-2: at 400 the Tags and Settings pages open in the main column with their headings.
    [Theory]
    [InlineData("tags-open", "Tags")]
    [InlineData("settings-open", "Settings")]
    public async Task Narrow_TagsAndSettings_ShowTheirHeadings(string button, string heading)
    {
        IRenderedComponent<Main> cut = await RenderSettledAsync();
        await WidthAsync(cut, 400, "layout left-collapsed right-collapsed narrow");

        await StaleClick.ClickAsync(cut, "button." + button);

        cut.WaitForAssertion(
            () => Assert.Contains(cut.FindAll(".current-region h2"), h => h.TextContent == heading),
            Wait);
        Assert.Contains("narrow", cut.Find(".layout").ClassList);
    }

    // 836 open decision 2: a side's toggle opens a narrow-collapsed side for the view only and closes it again, with no
    // save; crossing that side's width drops the view-only open.
    [Fact]
    public async Task Toggle_NarrowCollapsedSide_OpensForTheViewOnly_UntilTheWidthIsCrossed()
    {
        data.WriteFile(SettingsStore.FileName, SavedLayout);
        byte[] before = File.ReadAllBytes(SettingsPath);
        IRenderedComponent<Main> cut = await RenderSettledAsync();
        await WidthAsync(cut, 900, "layout right-collapsed narrow");

        await StaleClick.ClickAsync(cut, ".right-toggle");
        cut.WaitForAssertion(() => Assert.Equal("layout narrow", cut.Find(".layout").ClassName), Wait);
        AssertToggle(cut, "right", false);

        await StaleClick.ClickAsync(cut, ".right-toggle");
        cut.WaitForAssertion(() => Assert.Equal("layout right-collapsed narrow", cut.Find(".layout").ClassName), Wait);
        AssertToggle(cut, "right", true);

        await StaleClick.ClickAsync(cut, ".right-toggle");
        cut.WaitForAssertion(() => Assert.Equal("layout narrow", cut.Find(".layout").ClassName), Wait);
        await WidthAsync(cut, 910, "layout narrow");
        await WidthAsync(cut, 1000, "layout");
        await WidthAsync(cut, 900, "layout right-collapsed narrow");

        Assert.Equal(before, File.ReadAllBytes(SettingsPath));
        Assert.Equal(0, saves);
    }

    // 836 open decision 2: expanding a side that is saved collapsed saves it open and shows it open, also in a window
    // that would collapse it.
    [Fact]
    public async Task Toggle_SavedCollapsedSide_InNarrowWindow_SavesAndShowsOpen()
    {
        data.WriteFile(
            SettingsStore.FileName,
            "{\"sidebars\":{\"left\":{\"width\":240,\"collapsed\":false},\"right\":{\"width\":280,\"collapsed\":true}}}");
        IRenderedComponent<Main> cut = await RenderSettledAsync();
        await WidthAsync(cut, 900, "layout right-collapsed narrow");

        await StaleClick.ClickAsync(cut, ".right-toggle");

        cut.WaitForAssertion(() => Assert.Equal("layout narrow", cut.Find(".layout").ClassName), Wait);
        AssertToggle(cut, "right", false);
        Assert.Equal(1, saves);
        Assert.False(new SettingsStore(data.Root).ReadSidebars().RightCollapsed);
    }
}
