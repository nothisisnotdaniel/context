using Bunit;

namespace Context.Tests;

// 957 AC-10, AC-11: the [[ note link picker's .NET side (EditorInterop.NoteLinkPicks, DesktopState.NoteLinkPicks) and
// a click on an escaped link, with the page's editor mocked through bunit's JS interop (EditorJs). The editor is
// rendered alone, so no links panel loads next to it.
public sealed class NoteLinkPicksTests : IDisposable
{
    // Reads run behind Task.Run; every wait passes this bounded timeout.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    // AC-11: no source, a 104-char query and a source that throws all give [].
    [Fact]
    public async Task NoteLinkPicks_NoSourceLongQueryOrThrow_Empty()
    {
        EditorInterop interop = new EditorInterop(null!);
        Assert.Equal("[]", await interop.NoteLinkPicks("pl"));

        List<string> asked = [];
        interop.NoteLinkPicksSource = q =>
        {
            asked.Add(q);
            return Task.FromResult<IReadOnlyList<string>>(["Plan"]);
        };
        Assert.Equal("[]", await interop.NoteLinkPicks(new string('a', 104)));
        Assert.Equal("[\"Plan\"]", await interop.NoteLinkPicks(new string('a', 103)));
        Assert.Equal([new string('a', 103)], asked);

        interop.NoteLinkPicksSource = _ => throw new IOException("boom");
        Assert.Equal("[]", await interop.NoteLinkPicks("pl"));
        interop.NoteLinkPicksSource = _ => Task.FromException<IReadOnlyList<string>>(new IOException("boom"));
        Assert.Equal("[]", await interop.NoteLinkPicks("pl"));
    }

    // AC-11: the JSON keeps one-line names of at most 103 chars, at most 20 of them.
    [Fact]
    public void NoteLinkPicksJson_OneLineNamesAtMost20()
    {
        Assert.Equal("[]", EditorInterop.NoteLinkPicksJson(["a\nb", new string('x', 104), ""]));
        Assert.Equal("[\"Plan [draft]\"]", EditorInterop.NoteLinkPicksJson(["Plan [draft]"]));
        string[] many = Enumerable.Range(0, 30).Select(i => $"n{i:00}").ToArray();
        Assert.Equal(20, System.Text.Json.JsonDocument.Parse(EditorInterop.NoteLinkPicksJson(many)).RootElement.GetArrayLength());
    }

    // AC-11: the state lists matching plain notes in ordinal order, at most 20, never a sensitive note's name.
    [Fact]
    public async Task State_NoteLinkPicks_FiltersOrdersAndHidesSensitive()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteNote("Plan [draft]", "x\n");
        data.WriteNote("plan", "x\n");
        data.WriteNote("Other", "x\n");
        data.WriteSensitive("Secret plan", "# Secret plan\n");
        for (int i = 0; i < 25; i++)
        {
            data.WriteNote($"Item {i:00}", "x\n");
        }

        await data.RefreshAsync();

        Assert.Equal(["Plan [draft]", "plan"], await data.State!.NoteLinkPicks(" PLAN "));
        IReadOnlyList<string> all = await data.State.NoteLinkPicks("");
        Assert.Equal(DesktopState.MaxNoteLinkPicks, all.Count);
        Assert.Equal(all.Order(StringComparer.Ordinal), all);
        Assert.DoesNotContain("Secret plan", all);
        Assert.Empty(await data.State.NoteLinkPicks("secret"));
    }

    // AC-11: a plain note's editor answers through the state; a sensitive note's editor sets no source.
    [Fact]
    public async Task Editor_PlainHasSource_SensitiveHasNone()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteNote("Plan [draft]", "x\n");
        data.WriteNote("Plan", "# Plan\n");
        data.WriteSensitive("Secret", "# Secret\n");
        EditorJs js = new EditorJs(data.Bunit);
        await data.RefreshAsync();

        IRenderedComponent<NoteEditor> plain = data.Bunit.Render<NoteEditor>(p => p.Add(e => e.Name, "Plan"));
        plain.WaitForAssertion(() => Assert.True(plain.Instance.IsReady), Wait);
        EditorInterop plainPage = js.Page();
        Assert.Equal("[\"Plan [draft]\"]", await plain.InvokeAsync(() => plainPage.NoteLinkPicks("draft")));

        IRenderedComponent<NoteEditor> sensitive = data.Bunit.Render<NoteEditor>(p => p
            .Add(e => e.Name, "Secret")
            .Add(e => e.Sensitive, true));
        sensitive.WaitForAssertion(() => Assert.True(sensitive.Instance.IsReady), Wait);
        EditorInterop sensitivePage = js.Page();
        Assert.NotSame(plainPage, sensitivePage);
        Assert.Null(sensitivePage.NoteLinkPicksSource);
        Assert.Equal("[]", await sensitive.InvokeAsync(() => sensitivePage.NoteLinkPicks("draft")));
    }

    // AC-10: clicking "[[Plan \[draft\]]]" opens the note "Plan [draft]".
    [Fact]
    public async Task LinkClick_EscapedLink_OpensBracketNote()
    {
        data.WriteNote("Plan", "See [[Plan \\[draft\\]]]\n");
        data.WriteNote("Plan [draft]", "x\n");
        EditorJs js = new EditorJs(data.Bunit);
        List<string> opened = [];
        await data.RefreshAsync();
        IRenderedComponent<NoteEditor> cut = data.Bunit.Render<NoteEditor>(p => p
            .Add(e => e.Name, "Plan")
            .Add(e => e.OnOpenNote, (string name) => opened.Add(name)));
        cut.WaitForAssertion(() => Assert.True(cut.Instance.IsReady), Wait);
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup, StringComparison.Ordinal), Wait);

        await cut.InvokeAsync(() => js.Page().OnLink("[[Plan \\[draft\\]]]", false));

        Assert.Equal(["Plan [draft]"], opened);
    }
}
