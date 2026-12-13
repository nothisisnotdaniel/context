using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace Context.Tests;

// Job 666 AC-10/AC-11: Settings' Graphs section through DesktopActions, with FakeFileDialog and the fixture's close guard.
public sealed class GraphsPanelTests : IDisposable
{
    // The settings page loads behind Task.Run; every wait passes this bounded timeout.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private readonly DesktopFixture data = new();
    private readonly string graphs;

    public GraphsPanelTests()
    {
        graphs = Path.GetFullPath(Path.Combine(data.Root, "..", "graphs"));
        PrivateFile.CreateFolder(graphs);
    }

    public void Dispose() => data.Dispose();

    private GraphRegistry Registry => data.Graphs!;

    private string Folder(string name)
    {
        string folder = Path.Combine(graphs, name);
        PrivateFile.CreateFolder(folder);
        return folder;
    }

    // Graphs a, b and c registered, b saved, a open.
    private (string A, string B, string C) ThreeGraphs()
    {
        string a = Folder("a");
        string b = Folder("b");
        string c = Folder("c");
        Assert.Equal(GraphChangeKind.Done, Registry.Register("a", a).Kind);
        Assert.Equal(GraphChangeKind.Done, Registry.Register("b", b).Kind);
        Assert.Equal(GraphChangeKind.Done, Registry.Register("c", c).Kind);
        Assert.Equal(GraphChangeKind.Done, Registry.SaveChoice("b").Kind);
        data.ActiveGraph = "a";
        return (a, b, c);
    }

    private async Task<IRenderedComponent<SettingsPanel>> RenderAsync()
    {
        await data.RefreshAsync();
        IRenderedComponent<SettingsPanel> cut = data.Bunit.Render<SettingsPanel>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup, StringComparison.Ordinal), Wait);
        return cut;
    }

    private static string[] Names(IRenderedComponent<SettingsPanel> cut) =>
        [.. cut.FindAll(".graph-row .graph-name").Select(n => n.TextContent)];

    private static AngleSharp.Dom.IElement Row(IRenderedComponent<SettingsPanel> cut, string name) =>
        cut.FindAll(".graph-row").Single(r => r.QuerySelector(".graph-name")!.TextContent == name);

    // AC-10: default first, then the registered graphs in order; the open and the saved one are marked; the folder is
    // cut by CSS with its full text in title; Remove only on registered graphs neither open nor saved.
    [Fact]
    public async Task ListsGraphs_MarksOpenAndSaved_RemoveOnlyWhereAllowed()
    {
        (string a, _, _) = ThreeGraphs();

        IRenderedComponent<SettingsPanel> cut = await RenderAsync();

        Assert.Equal(["default", "a", "b", "c"], Names(cut));
        Assert.Equal("Graphs", cut.Find(".graph-list").GetAttribute("aria-label"));
        AngleSharp.Dom.IElement folder = Row(cut, "a").QuerySelector(".graph-folder")!;
        Assert.Equal((a, a), (folder.TextContent, folder.GetAttribute("title")));
        Assert.Contains("cut", folder.ClassList);
        Assert.Equal(["a"], cut.FindAll(".graph-row").Where(r => r.QuerySelector(".graph-open") is not null)
            .Select(r => r.QuerySelector(".graph-name")!.TextContent));
        Assert.Equal(["b"], cut.FindAll(".graph-row").Where(r => r.QuerySelector(".graph-saved") is not null)
            .Select(r => r.QuerySelector(".graph-name")!.TextContent));
        Assert.Equal(["c"], cut.FindAll(".graph-row").Where(r => r.QuerySelector(".graph-remove") is not null)
            .Select(r => r.QuerySelector(".graph-name")!.TextContent));
        Assert.Null(Row(cut, "a").QuerySelector(".graph-switch"));
        Assert.Equal(3, cut.FindAll(".graph-switch").Count);
    }

    // AC-10: Add graph takes the typed name and the folder from Choose folder…; it lists the new graph.
    [Fact]
    public async Task AddGraph_ThroughTheFolderDialog()
    {
        IRenderedComponent<SettingsPanel> cut = await RenderAsync();
        string work = Folder("work");
        data.Dialog.Folder = work;

        await cut.InvokeAsync(() => cut.Find("input.graph-name-field").InputAsync(new ChangeEventArgs { Value = "work" }));
        await cut.InvokeAsync(() => cut.Find("button.graph-choose").ClickAsync(new MouseEventArgs()));
        cut.WaitForAssertion(() => Assert.Equal("Folder: " + work, cut.Find(".graph-chosen").TextContent), Wait);
        await cut.InvokeAsync(() => cut.Find("button.graph-add").ClickAsync(new MouseEventArgs()));

        cut.WaitForAssertion(() => Assert.Equal(["default", "work"], Names(cut)), Wait);
        Assert.Equal(("Added graph work.", "accent"), (data.StatusBar.Text, data.StatusBar.Css));
        Assert.Equal(1, data.Dialog.FolderOpens);
        Assert.Empty(cut.FindAll(".graph-chosen"));
        Assert.Equal([("work", work)], Registry.Read().Graphs.Select(g => (g.Name, g.Path)).ToArray());
    }

    // AC-10: each refusal is a red status line and nothing is written.
    [Fact]
    public async Task AddGraph_Refusals_RedLines()
    {
        string a = Folder("a");
        Assert.Equal(GraphChangeKind.Done, Registry.Register("a", a).Kind);
        IRenderedComponent<SettingsPanel> cut = await RenderAsync();
        byte[] before = File.ReadAllBytes(Registry.FilePath);
        string link = Path.Combine(graphs, "link");
        Directory.CreateSymbolicLink(link, Folder("target"));
        PrivateFile.CreateFolder(Path.Combine(a, "inside"));

        // No folder chosen yet.
        await cut.InvokeAsync(() => cut.Find("input.graph-name-field").InputAsync(new ChangeEventArgs { Value = "x" }));
        await cut.InvokeAsync(() => cut.Find("button.graph-add").ClickAsync(new MouseEventArgs()));
        cut.WaitForAssertion(() => Assert.Equal((SettingsPanel.GraphNoFolderText, "red"), (data.StatusBar.Text, data.StatusBar.Css)), Wait);

        (string Name, string Folder, string Text)[] cases =
        [
            ("a", Folder("free"), GraphRegistry.DuplicateNameText),
            ("default", Folder("free"), GraphRegistry.ReservedNameText),
            ("bad name", Folder("free"), GraphRegistry.InvalidNameText),
            ("x", link, GraphRegistry.LinkText),
            ("x", Path.Combine(a, "inside"), GraphRegistry.OverlapText),
            ("x", data.Root, GraphRegistry.OverlapText),
        ];
        foreach ((string name, string folder, string text) in cases)
        {
            data.Dialog.Folder = folder;
            await cut.InvokeAsync(() => cut.Find("input.graph-name-field").InputAsync(new ChangeEventArgs { Value = name }));
            await cut.InvokeAsync(() => cut.Find("button.graph-choose").ClickAsync(new MouseEventArgs()));
            await cut.InvokeAsync(() => cut.Find("button.graph-add").ClickAsync(new MouseEventArgs()));

            cut.WaitForAssertion(() => Assert.Equal((text, "red"), (data.StatusBar.Text, data.StatusBar.Css)), Wait);
        }

        Assert.Equal(before, File.ReadAllBytes(Registry.FilePath));
        Assert.Equal(["default", "a"], Names(cut));
    }

    // Feedback (review-security 2): a folder that is open to others or not the user's is a red line with its fixed
    // text and nothing is written; the section names the rule in a grey hint.
    [Fact]
    public async Task AddGraph_FolderNotPrivate_RedLine_HintShown()
    {
        IRenderedComponent<SettingsPanel> cut = await RenderAsync();
        IElement hint = cut.Find("p.graph-hint");
        Assert.Equal(SettingsPanel.GraphHintText, hint.TextContent);
        Assert.Contains("grey", hint.ClassList);
        string folder = Folder("shared");

        (GraphFolderAccess Access, string Text)[] cases =
        [
            (GraphFolderAccess.OpenToOthers, GraphRegistry.OpenToOthersText),
            (GraphFolderAccess.NotOwned, GraphRegistry.NotOwnedText),
        ];
        foreach ((GraphFolderAccess access, string text) in cases)
        {
            Registry.Access = _ => access;
            data.Dialog.Folder = folder;
            await cut.InvokeAsync(() => cut.Find("input.graph-name-field").InputAsync(new ChangeEventArgs { Value = "shared" }));
            await cut.InvokeAsync(() => cut.Find("button.graph-choose").ClickAsync(new MouseEventArgs()));
            await cut.InvokeAsync(() => cut.Find("button.graph-add").ClickAsync(new MouseEventArgs()));

            cut.WaitForAssertion(() => Assert.Equal((text, "red"), (data.StatusBar.Text, data.StatusBar.Css)), Wait);
        }

        Assert.False(File.Exists(Registry.FilePath));
        Assert.Equal(["default"], Names(cut));
    }

    // AC-10: Remove drops the registry entry only; the graph's folder and files stay.
    [Fact]
    public async Task Remove_DropsTheEntryOnly()
    {
        (_, _, string c) = ThreeGraphs();
        File.WriteAllText(Path.Combine(c, "Keep.md"), "keep");
        IRenderedComponent<SettingsPanel> cut = await RenderAsync();

        await cut.InvokeAsync(() => Row(cut, "c").QuerySelector("button.graph-remove")!.ClickAsync(new MouseEventArgs()));

        cut.WaitForAssertion(() => Assert.Equal(["default", "a", "b"], Names(cut)), Wait);
        Assert.Equal(("Removed graph c. Its folder was not touched.", "accent"), (data.StatusBar.Text, data.StatusBar.Css));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(c, "Keep.md")));
    }

    // AC-10: the open graph can't be removed through the actions either.
    [Fact]
    public async Task UnregisterOpenGraph_Refused()
    {
        ThreeGraphs();
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.UnregisterGraph("A");

        Assert.Equal((ActionKind.Refused, DesktopActions.GraphOpenText), (result.Kind, result.Text));
        Assert.Equal(["a", "b", "c"], Registry.Read().Graphs.Select(g => g.Name).ToArray());
    }

    // AC-11: Switch and close saves the choice and closes the window through the close guard once.
    [Fact]
    public async Task SwitchAndClose_SavesTheChoice_ClosesOnce()
    {
        ThreeGraphs();
        IRenderedComponent<SettingsPanel> cut = await RenderAsync();

        await cut.InvokeAsync(() => Row(cut, "c").QuerySelector("button.graph-switch")!.ClickAsync(new MouseEventArgs()));

        await data.Closed.WaitAsync(Wait);
        Assert.Equal(1, data.CloseCalls);
        Assert.Equal("c", Registry.Read().Saved);
        Assert.Equal("Context opens graph c next time.", data.StatusBar.Text);
    }

    // AC-11: a refused switch (graphs.json changed to unreadable meanwhile) is red and does not close the window.
    [Fact]
    public async Task SwitchAndClose_Refused_StaysOpen()
    {
        ThreeGraphs();
        IRenderedComponent<SettingsPanel> cut = await RenderAsync();
        File.WriteAllText(Registry.FilePath, "{broken");

        await cut.InvokeAsync(() => Row(cut, "c").QuerySelector("button.graph-switch")!.ClickAsync(new MouseEventArgs()));

        cut.WaitForAssertion(() => Assert.Equal((GraphRegistry.UnreadableText, "red"), (data.StatusBar.Text, data.StatusBar.Css)), Wait);
        cut.WaitForAssertion(() => Assert.Equal(GraphRegistry.UnreadableText, cut.Find(".graph-state").TextContent), Wait);
        Assert.Equal(0, data.CloseCalls);
        Assert.Equal("{broken", File.ReadAllText(Registry.FilePath));
    }
}
