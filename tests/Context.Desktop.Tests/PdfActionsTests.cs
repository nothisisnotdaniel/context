using System.Text;

namespace Context.Tests;

// #339 AC-2, AC-3, AC-7 to AC-10: DesktopActions.SharePdf renders the page ShareNote writes and saves the PDF outside the
// data folder, with ShareNote's refusals; the renderer is FakePdfRenderer.
public sealed class PdfActionsTests : IDisposable
{
    // The bound of every wait for work behind Task.Run.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];

    private readonly DesktopFixture data = new();

    public PdfActionsTests()
    {
        data.Keys = FakeKeyStore.Ready();
    }

    public void Dispose() => data.Dispose();

    // AC-2, AC-8: the renderer gets ForPdf of exactly the page ShareNote writes, and its bytes become the file.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SharePdf_PlainNote_RendersTheSharedPage(bool leaveOutPrivate)
    {
        data.WriteNote("Plan", "# Plan\n\nText #work\n\nsecret #private\n");
        AttachmentAdd added = new NoteAttachments(new NoteStore(data.Root)).Add("Plan", "shot.png", Png);
        File.AppendAllText(Path.Combine(data.Root, "Plan.md"), $"\n![shot]({added.Src})\n");
        await data.RefreshAsync();
        SortedDictionary<string, string> before = Files();
        int builds = data.State!.Builds;
        string page = data.Outside("Plan.html");
        string target = data.Outside("Plan.pdf");
        Assert.Equal(ActionKind.Done, (await data.Actions!.ShareNote("Plan", page, leaveOutPrivate)).Kind);

        ActionResult result = await data.Actions.SharePdf("plan", target, leaveOutPrivate);

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Equal($"Shared Plan as PDF: {target}", result.Text);
        string html = File.ReadAllText(page, Encoding.UTF8);
        Assert.Equal([NoteHtml.ForPdf(html)], data.PdfRenderer.Pages);
        Assert.Contains("src=\"data:image/png;base64,", html, StringComparison.Ordinal);
        Assert.Equal(leaveOutPrivate, !html.Contains("secret", StringComparison.Ordinal));
        Assert.Equal(data.PdfRenderer.Pdf, File.ReadAllBytes(target));
        Assert.Equal(["Plan.html", "Plan.pdf"], FileSnapshot.Take(data.Outside(string.Empty), "Context/").Keys);
        Assert.Equal(before, Files());
        Assert.Equal(builds, data.State.Builds);
    }

    // AC-8: images over the total are counted at the end of the Done line, as for the page.
    [Fact]
    public async Task SharePdf_ImageOverTotalCap_SaysLeftOut()
    {
        data.WriteNote("Plan", "# Plan\n");
        byte[] big = new byte[9 * 1024 * 1024];
        Png.AsSpan(0, 8).CopyTo(big);
        AttachmentAdd added = new NoteAttachments(new NoteStore(data.Root)).Add("Plan", "big.png", big);
        File.AppendAllText(
            Path.Combine(data.Root, "Plan.md"), $"\n![a]({added.Src})\n\n![b]({added.Src})\n\n![c]({added.Src})\n");
        string target = data.Outside("Plan.pdf");
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.SharePdf("Plan", target, leaveOutPrivate: true);

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Equal($"Shared Plan as PDF: {target} (1 image left out: over 25 MB in total)", result.Text);
        Assert.Equal(
            $"Shared Plan as PDF: {target} (2 images left out: over 25 MB in total)", DesktopActions.SharedPdfText("Plan", target, 2));
    }

    // AC-7: every check of ShareNote answers with the same kind, reason and text, before anything is rendered.
    [Theory]
    [InlineData("relative")]
    [InlineData("empty")]
    [InlineData("inside")]
    [InlineData("missing")]
    [InlineData("unreadable")]
    [InlineData("sensitive")]
    [InlineData("file")]
    [InlineData("folder")]
    public async Task SharePdf_Refusals_AreShareNotes_NothingRendered(string refusal)
    {
        data.WriteNote("Plan", "text\n");
        data.WriteSensitive("Secret", "# Secret\n\nsealed text\n");
        File.WriteAllBytes(Path.Combine(data.Root, "Big.md"), new byte[NoteStore.MaxEditBytes + 1]);
        File.WriteAllText(data.Outside("Taken.pdf"), "theirs\n");
        Directory.CreateDirectory(data.Outside("Folder.pdf"));
        (string name, string path) = refusal switch
        {
            "relative" => ("Plan", "Plan.pdf"),
            "empty" => ("Plan", string.Empty),
            "inside" => ("Plan", Path.Combine(data.Root, "Plan.pdf")),
            "missing" => ("Ghost", data.Outside("New.pdf")),
            "unreadable" => ("Big", data.Outside("New.pdf")),
            "sensitive" => ("Secret", data.Outside("New.pdf")),
            "file" => ("Plan", data.Outside("Taken.pdf")),
            _ => ("Plan", data.Outside("Folder.pdf")),
        };
        await data.RefreshAsync();
        SortedDictionary<string, string> before = Files();
        SortedDictionary<string, string> outside = Outside();
        int agrees = data.Keys.Agrees;

        ActionResult shared = await data.Actions!.ShareNote(name, path, leaveOutPrivate: true);
        ActionResult result = await data.Actions.SharePdf(name, path, leaveOutPrivate: true);

        Assert.NotEqual(ActionKind.Done, result.Kind);
        Assert.Equal((shared.Kind, shared.Reason, shared.Text), (result.Kind, result.Reason, result.Text));
        Assert.Empty(data.PdfRenderer.Pages);
        Assert.Equal(agrees, data.Keys.Agrees);
        Assert.Equal(before, Files());
        Assert.Equal(outside, Outside());
    }

    // AC-3, AC-8: a render that fails, runs out of time or gives no PDF is one fixed text, without the exception's, and
    // leaves no file.
    [Theory]
    [InlineData("throws")]
    [InlineData("timeout")]
    [InlineData("not a PDF")]
    [InlineData("empty")]
    [InlineData("unavailable")]
    public async Task SharePdf_NoPdf_FailedNothingWritten(string failure)
    {
        data.WriteNote("Plan", "text\n");
        FakePdfRenderer renderer = data.PdfRenderer;
        renderer.Throws = failure switch
        {
            "throws" => new InvalidOperationException("inner details"),
            "timeout" => new TimeoutException("inner details"),
            _ => null,
        };
        renderer.Pdf = failure == "not a PDF" ? "<html>"u8.ToArray() : [];
        renderer.Available = failure != "unavailable";
        await data.RefreshAsync();
        SortedDictionary<string, string> outside = Outside();

        ActionResult result = await data.Actions!.SharePdf("Plan", data.Outside("Plan.pdf"), leaveOutPrivate: true);

        Assert.Equal(ActionKind.Failed, result.Kind);
        Assert.Equal("Can't make a PDF of Plan.", result.Text);
        Assert.Equal(outside, Outside());
        Assert.Equal(renderer.Available, data.Actions.CanSharePdf);
    }

    // AC-8: a target that can't be written.
    [Fact]
    public async Task SharePdf_UnwritableTarget_Failed()
    {
        data.WriteNote("Plan", "text\n");
        string target = data.Outside(Path.Combine("missing", "Plan.pdf"));
        await data.RefreshAsync();
        SortedDictionary<string, string> outside = Outside();

        ActionResult result = await data.Actions!.SharePdf("Plan", target, leaveOutPrivate: true);

        Assert.Equal(ActionKind.Failed, result.Kind);
        Assert.Equal($"Can't write {target}.", result.Text);
        Assert.Equal(outside, Outside());
    }

    // AC-3, AC-9: a file that appears at the target while the PDF is made stays as it is; no temp file is left.
    [Fact]
    public async Task SharePdf_TargetAppearsDuringRender_RefusedUnchanged()
    {
        data.WriteNote("Plan", "text\n");
        string target = data.Outside("Plan.pdf");
        data.PdfRenderer.BeforeAnswer = () => File.WriteAllText(target, "theirs\n");
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.SharePdf("Plan", target, leaveOutPrivate: true);

        Assert.Equal(ActionKind.Refused, result.Kind);
        Assert.Equal(ActionReason.Exists, result.Reason);
        Assert.Equal("That file already exists; choose a new name: " + target, result.Text);
        Assert.Equal("theirs\n", File.ReadAllText(target));
        Assert.Equal(["Plan.pdf"], Outside().Keys);
    }

    // AC-10: while a PDF is made another action runs, and a PDF that is ready while another action runs is written.
    [Fact]
    public async Task SharePdf_RunsBesideOtherActions()
    {
        data.WriteNote("Plan", "text\n");
        string target = data.Outside("Plan.pdf");
        TaskCompletionSource render = new(TaskCreationOptions.RunContinuationsAsynchronously);
        data.PdfRenderer.Hold = render;
        await data.RefreshAsync();
        Task<ActionResult> pdf = data.Actions!.SharePdf("Plan", target, leaveOutPrivate: true);
        await data.PdfRenderer.Started.WaitAsync(Wait);

        ActionResult during = await data.Actions.ExportNote("Plan", data.Outside("one.md")).WaitAsync(Wait);
        Assert.Equal(ActionKind.Done, during.Kind);
        Assert.False(pdf.IsCompleted);

        TaskCompletionSource inWrite = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim release = new ManualResetEventSlim();
        data.Actions.BeforeWrite = () =>
        {
            inWrite.TrySetResult();
            Assert.True(release.Wait(Wait));
        };
        Task<ActionResult> held = data.Actions.ExportNote("Plan", data.Outside("two.md"));
        try
        {
            await inWrite.Task.WaitAsync(Wait);
            render.SetResult();

            ActionResult result = await pdf.WaitAsync(Wait);

            Assert.Equal(ActionKind.Done, result.Kind);
            Assert.Equal(data.PdfRenderer.Pdf, File.ReadAllBytes(target));
            Assert.False(held.IsCompleted);
        }
        finally
        {
            release.Set();
            await held.WaitAsync(Wait);
        }

        Assert.Equal(ActionKind.Done, (await held).Kind);
    }

    private SortedDictionary<string, string> Files() => FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);

    private SortedDictionary<string, string> Outside() => FileSnapshot.Take(data.Outside(string.Empty), "Context/");

    // Job 1065 AC-8: the PDF of an old meeting note is made from the page Share writes, with title and date.
    [Fact]
    public async Task SharePdf_OldMeetingNote_SamePageWithTitleAndDate()
    {
        const string Name = "Meetings/Weekly sync/2026-10-29";
        data.WriteMeeting("Weekly sync", "2026-10-29", "# 2026-10-29\n\nText\n");
        await data.RefreshAsync();
        SortedDictionary<string, string> before = Files();
        string page = data.Outside("Weekly.html");
        Assert.Equal(ActionKind.Done, (await data.Actions!.ShareNote(Name, page, leaveOutPrivate: true)).Kind);

        ActionResult result = await data.Actions.SharePdf(Name, data.Outside("Weekly.pdf"), leaveOutPrivate: true);

        Assert.Equal(ActionKind.Done, result.Kind);
        string html = File.ReadAllText(page, Encoding.UTF8);
        Assert.Equal([NoteHtml.ForPdf(html)], data.PdfRenderer.Pages);
        Assert.Contains("<title>Weekly sync 2026-10-29</title>", html, StringComparison.Ordinal);
        Assert.Contains("<h1>Weekly sync 2026-10-29</h1>", html, StringComparison.Ordinal);
        Assert.Equal(before, Files());
    }
}
