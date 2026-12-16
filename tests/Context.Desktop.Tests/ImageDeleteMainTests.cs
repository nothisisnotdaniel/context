using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components.Web;

namespace Context.Tests;

/// <summary>
/// Job 691 (page side): the editor's image delete asks first; Cancel or Esc changes nothing; on confirm the image
/// leaves the editor, the note is saved, and only then the action deletes the stored file when nothing uses it.
/// </summary>
public sealed class ImageDeleteMainTests : IDisposable
{
    private const string Src = ".attachments/shot.png";
    private const string Linked = "# Plan\n\n![shot](.attachments/shot.png)\n";
    private const string Unlinked = "# Plan\n";
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);
    private static readonly string[] BackgroundPanels = [".person-panel", ".item-panel", ".history-panel"];
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    // AC-3/AC-4/AC-6: the question names the image and says what happens; confirming removes the image at its
    // position, saves the note without the link and deletes the sole-used file, with the grey Done text.
    // A version without the link kept just now means the save keeps no version with it (an automatic save keeps
    // one only AutoVersionGap after the newest).
    [Fact]
    public async Task Confirm_RemovesSavesDeletes_GreyLine()
    {
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenPlan(keptUnlinked: true);
        js.AfterImageRemoved = Unlinked;

        await Ask(cut, js);
        Assert.Equal("Delete image shot.png?", cut.Find("[role=dialog] .question").TextContent);
        Assert.Equal(Main.ImageDeleteNote, cut.Find("[role=dialog] .image-delete-note").TextContent);
        Assert.Equal("Delete", cut.Find("[role=dialog] button.confirm").TextContent);
        Assert.Empty(js.RemovedImages());
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        cut.WaitForAssertion(() => Assert.Equal("Deleted shot.png.", cut.Find(".main-status").TextContent), Wait);
        Assert.True(cut.Find(".main-status").ClassList.Contains("grey"));
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal([(Src, 12)], js.RemovedImages());
        Assert.Equal(Unlinked, File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.False(File.Exists(Path.Combine(data.Root, ".attachments", "shot.png")));
    }

    // AC-6: the save keeps the previous text (with the link) as a version, which still uses the file: it stays.
    [Fact]
    public async Task Confirm_OwnNewVersionUses_FileStays()
    {
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenPlan();
        js.AfterImageRemoved = Unlinked;

        await Ask(cut, js);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        cut.WaitForAssertion(
            () => Assert.Equal(DesktopActions.ImageFileInUseText, cut.Find(".main-status").TextContent), Wait);
        Assert.Equal(Unlinked, File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.Equal(Png, File.ReadAllBytes(Path.Combine(data.Root, ".attachments", "shot.png")));
    }

    // AC-6: a sibling that links the image keeps the file; the link still leaves the note, with the grey Done text.
    [Fact]
    public async Task Confirm_SiblingUses_FileStays()
    {
        data.WriteNote("Other", "![s](.attachments/shot.png)\n");
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenPlan();
        js.AfterImageRemoved = Unlinked;

        await Ask(cut, js);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        cut.WaitForAssertion(
            () => Assert.Equal(DesktopActions.ImageFileInUseText, cut.Find(".main-status").TextContent), Wait);
        Assert.True(cut.Find(".main-status").ClassList.Contains("grey"));
        Assert.Equal(Unlinked, File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.Equal(Png, File.ReadAllBytes(Path.Combine(data.Root, ".attachments", "shot.png")));
    }

    // AC-3: Cancel or Esc closes the question; nothing is removed, saved or deleted.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancelOrEsc_ChangesNothing(bool esc)
    {
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenPlan();
        js.AfterImageRemoved = Unlinked;
        SortedDictionary<string, string> before = Files();

        await Ask(cut, js);
        if (esc)
        {
            await StaleClick.KeyDownAsync(cut, "[role=dialog]", new KeyboardEventArgs { Key = "Escape" });
        }
        else
        {
            await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");
        }

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[role=dialog]")), Wait);
        Assert.Empty(js.RemovedImages());
        Assert.False(js.Dirty);
        Assert.Equal(before, Files());
    }

    // AC-4: when the image changed before the confirm, the red line says nothing was deleted; no save, no delete.
    [Fact]
    public async Task ImageChanged_RedLine_NothingDeleted()
    {
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenPlan();
        SortedDictionary<string, string> before = Files();

        await Ask(cut, js);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        cut.WaitForAssertion(() => Assert.Equal(Main.ImageChangedText, cut.Find(".main-status").TextContent), Wait);
        Assert.True(cut.Find(".main-status").ClassList.Contains("red"));
        Assert.Single(js.RemovedImages());
        Assert.Equal(before, Files());
    }

    // AC-4: a failed save keeps the file and calls no delete.
    [Fact]
    public async Task SaveFails_FileStays()
    {
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenPlan();
        js.AfterImageRemoved = Unlinked + new string('x', (int)DesktopActions.MaxNoteBytes + 1);
        SortedDictionary<string, string> before = Files();

        await Ask(cut, js);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[role=dialog]")), Wait);
        Assert.Single(js.RemovedImages());
        Assert.Equal(before, Files());
        Assert.DoesNotContain("Deleted", cut.Find(".main-status").TextContent, StringComparison.Ordinal);
    }

    private async Task<(IRenderedComponent<Main> Cut, EditorJs Js)> OpenPlan(bool keptUnlinked = false)
    {
        data.WriteNote("Plan", Linked);
        if (keptUnlinked)
        {
            NoteHistory history = new(new NoteStore(data.Root), () => data.UtcNow);
            Assert.NotNull(history.Keep(Path.Combine(data.Root, "Plan.md"), System.Text.Encoding.UTF8.GetBytes(Unlinked)));
        }

        Directory.CreateDirectory(Path.Combine(data.Root, ".attachments"));
        File.WriteAllBytes(Path.Combine(data.Root, ".attachments", "shot.png"), Png);
        EditorJs js = new EditorJs(data.Bunit, markdown: Linked);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        return (cut, js);
    }

    // The editor asks to delete the image (its button or Delete on it) and the question shows.
    private static async Task Ask(IRenderedComponent<Main> cut, EditorJs js)
    {
        await cut.InvokeAsync(() => js.Page().OnDeleteImage(Src, 12));
        cut.WaitForElement("[role=dialog] .question", Wait);
    }

    private static async Task Open(IRenderedComponent<Main> cut, EditorJs js, string name)
    {
        int mounts = js.Calls("ContextEditor.mount").Count;
        await NoteOpener.OpenAsync(cut, name);
        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);

        // The note area's panels and the Sources box load behind Task.Run; wait until every one on the page is in.
        cut.WaitForAssertion(
            () =>
            {
                IReadOnlyList<IElement> links = cut.FindAll(".links-panel");
                Assert.NotEmpty(links);
                Assert.All(links, p => Assert.DoesNotContain("Loading…", p.TextContent, StringComparison.Ordinal));
            },
            Wait);
        foreach (string panel in BackgroundPanels)
        {
            cut.WaitForAssertion(
                () => Assert.All(cut.FindAll(panel), p => Assert.DoesNotContain("Loading…", p.TextContent, StringComparison.Ordinal)),
                Wait);
        }

        cut.WaitForAssertion(() => Assert.All(cut.FindAll(".sources-panel"), p => Assert.False(p.HasAttribute("aria-busy"))), Wait);
    }

    private SortedDictionary<string, string> Files() => FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);
}
