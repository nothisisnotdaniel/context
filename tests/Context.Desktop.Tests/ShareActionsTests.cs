using System.Security.Cryptography;
using System.Text;

namespace Context.Tests;

// 250 AC-8, AC-9: DesktopActions.ShareNote writes the note as an HTML page outside the data folder, refusing like
// ExportNote; a sensitive note is refused as Export refuses it.
public sealed class ShareActionsTests : IDisposable
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];

    private readonly DesktopFixture data = new();

    public ShareActionsTests()
    {
        data.Keys = FakeKeyStore.Ready();
    }

    public void Dispose() => data.Dispose();

    // AC-8: a plain note is written as a page; its image attachment is embedded; the data folder is unchanged.
    [Fact]
    public async Task ShareNote_PlainNote_WritesPage()
    {
        data.WriteNote("Plan", "# Plan\n\nText #work\n\nsecret #private\n");
        AttachmentAdd added = new NoteAttachments(new NoteStore(data.Root)).Add("Plan", "shot.png", Png);
        File.AppendAllText(Path.Combine(data.Root, "Plan.md"), $"\n![shot]({added.Src})\n");
        string target = data.Outside("Plan.html");
        await data.RefreshAsync();
        SortedDictionary<string, string> before = Files();
        int builds = data.State!.Builds;

        ActionResult result = await data.Actions!.ShareNote("plan", target, leaveOutPrivate: true);

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Equal($"Shared Plan as HTML: {target}", result.Text);
        string html = File.ReadAllText(target, Encoding.UTF8);
        Assert.Contains("<title>Plan</title>", html, StringComparison.Ordinal);
        Assert.Contains("<h1>Plan</h1>", html, StringComparison.Ordinal);
        Assert.Contains("<p>Text #work</p>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", html, StringComparison.Ordinal);
        Assert.Contains($"src=\"data:image/png;base64,{Convert.ToBase64String(Png)}\"", html, StringComparison.Ordinal);
        Assert.Equal(before, Files());
        Assert.Equal(builds, data.State.Builds);
    }

    // 910 AC-3, AC-9: one 9 MiB image written three times: the third occurrence would go over the 25 MiB total, so it
    // is left out and the Done line says so in the singular.
    [Fact]
    public async Task ShareNote_OneImageOverTotalCap_SaysOneLeftOut()
    {
        data.WriteNote("Plan", "# Plan\n");
        AttachmentAdd added = new NoteAttachments(new NoteStore(data.Root)).Add("Plan", "big.png", NinePng(1));
        File.AppendAllText(
            Path.Combine(data.Root, "Plan.md"),
            $"\n![a]({added.Src})\n\n![b]({added.Src})\n\n![c]({added.Src})\n");
        string target = data.Outside("Plan.html");
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.ShareNote("plan", target, leaveOutPrivate: true);

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Equal(DesktopActions.SharedText("Plan", target, 1), result.Text);
        Assert.Equal($"Shared Plan as HTML: {target} (1 image left out: over 25 MB in total)", result.Text);
        string html = File.ReadAllText(target, Encoding.UTF8);
        Assert.Contains("<img alt=\"a\"", html, StringComparison.Ordinal);
        Assert.Contains("<img alt=\"b\"", html, StringComparison.Ordinal);
        Assert.Contains("[image: c]", html, StringComparison.Ordinal);
    }

    // 910 AC-3: two 9 MiB attachments plus the first twice more (four occurrences, 36 MiB): two are left out, and the
    // Done line counts them in the plural; with none left out the line is the plain one.
    [Fact]
    public async Task ShareNote_TwoImagesOverTotalCap_SaysCount()
    {
        data.WriteNote("Plan", "# Plan\n");
        NoteAttachments attachments = new NoteAttachments(new NoteStore(data.Root));
        AttachmentAdd first = attachments.Add("Plan", "one.png", NinePng(1));
        AttachmentAdd second = attachments.Add("Plan", "two.png", NinePng(2));
        File.AppendAllText(
            Path.Combine(data.Root, "Plan.md"),
            $"\n![a]({first.Src})\n\n![b]({second.Src})\n\n![c]({first.Src})\n\n![d]({first.Src})\n");
        string target = data.Outside("Plan.html");
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.ShareNote("plan", target, leaveOutPrivate: true);

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Equal($"Shared Plan as HTML: {target} (2 images left out: over 25 MB in total)", result.Text);
        Assert.Equal(DesktopActions.SharedText("Plan", target, 2), result.Text);
        Assert.Equal($"Shared Plan as HTML: {target}", DesktopActions.SharedText("Plan", target, 0));
        string html = File.ReadAllText(target, Encoding.UTF8);
        Assert.Contains("[image: c]", html, StringComparison.Ordinal);
        Assert.Contains("[image: d]", html, StringComparison.Ordinal);
    }

    // A 9 MiB PNG (signature first); marker makes two of them differ.
    private static byte[] NinePng(byte marker)
    {
        byte[] bytes = new byte[9 * 1024 * 1024];
        Png.AsSpan(0, 8).CopyTo(bytes);
        bytes[8] = marker;
        return bytes;
    }

    // AC-8: without leaving out, the #private line is kept as text.
    [Fact]
    public async Task ShareNote_KeepPrivate_KeepsLine()
    {
        data.WriteNote("Plan", "secret #private\n");
        string target = data.Outside("Plan.html");
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.ShareNote("Plan", target, leaveOutPrivate: false);

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Contains("<p>secret #private</p>", File.ReadAllText(target), StringComparison.Ordinal);
    }

    // AC-8: a path that is not fully qualified.
    [Theory]
    [InlineData("Plan.html")]
    [InlineData("../Plan.html")]
    [InlineData("")]
    public async Task ShareNote_RelativePath_Refused(string path)
    {
        data.WriteNote("Plan", "text\n");
        await data.RefreshAsync();
        ActionResult exported = await data.Actions!.ExportNote("Plan", path);

        ActionResult shared = await Refused("Plan", path, exported.Text);

        Assert.Equal(exported.Reason, shared.Reason);
    }

    // AC-8: a path inside the data folder, also in another case.
    [Fact]
    public async Task ShareNote_InsideTheFolder_Refused()
    {
        data.WriteNote("Plan", "text\n");

        await Refused("Plan", Path.Combine(data.Root, "Plan.html"), "Export to a path outside the Context folder. Nothing was written.");
        // 298: another case is the same folder only on a file system that ignores case; fake that one.
        data.Notes!.IgnoresCase = _ => true;
        await Refused(
            "Plan", Path.Combine(data.Root.ToUpperInvariant(), "sub", "Plan.html"), "Export to a path outside the Context folder. Nothing was written.");
        Assert.False(File.Exists(Path.Combine(data.Root, "Plan.html")));
    }

    // AC-8: an existing file or directory is never overwritten.
    [Fact]
    public async Task ShareNote_TargetExists_RefusedUnchanged()
    {
        data.WriteNote("Plan", "text\n");
        string file = data.Outside("Plan.html");
        File.WriteAllText(file, "theirs\n");
        string folder = data.Outside("Folder.html");
        Directory.CreateDirectory(folder);
        SortedDictionary<string, string> outside = FileSnapshot.Take(data.Outside(string.Empty), "Context/");

        await Refused("Plan", file, "That file already exists; choose a new name: " + file);
        await Refused("Plan", folder, "That file already exists; choose a new name: " + folder);

        Assert.Equal(outside, FileSnapshot.Take(data.Outside(string.Empty), "Context/"));
    }

    // AC-8: a note that is gone.
    [Fact]
    public async Task ShareNote_UnknownNote_Refused()
    {
        data.WriteNote("Plan", "text\n");
        string target = data.Outside("Ghost.html");

        await Refused("Ghost", target, "Ghost no longer exists. Nothing was done.");
    }

    // AC-8: a note over 5 MB can't be read.
    [Fact]
    public async Task ShareNote_NoteOver5Mb_Failed()
    {
        Directory.CreateDirectory(data.Root);
        File.WriteAllBytes(Path.Combine(data.Root, "Big.md"), new byte[NoteStore.MaxEditBytes + 1]);

        await Refused("Big", data.Outside("Big.html"), "Can't read Big.", ActionKind.Failed);
    }

    // AC-8: a target that can't be written.
    [Fact]
    public async Task ShareNote_UnwritableTarget_Failed()
    {
        data.WriteNote("Plan", "text\n");
        string target = data.Outside(Path.Combine("missing", "Plan.html"));
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.ShareNote("Plan", target, leaveOutPrivate: true);

        Assert.Equal(ActionKind.Failed, result.Kind);
        Assert.Equal($"Can't write {target}.", result.Text);
        Assert.False(File.Exists(target));
    }

    // AC-9: a sensitive note is refused with Export's text, locked or open, without asking for the key; nothing is
    // written and the .ctxs file and context.db stay unchanged.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShareNote_Sensitive_RefusedWithoutAgree(bool open)
    {
        data.WriteSensitive("Secret", "# Secret\n\nsealed text\n");
        await data.RefreshAsync();
        if (open)
        {
            Assert.NotNull(await data.State!.ReadSensitive("Secret"));
        }

        string sealedPath = Path.Combine(data.Root, "Secret" + NoteStore.SensitiveExtension);
        byte[] sealedBytes = File.ReadAllBytes(sealedPath);
        string? db = DbHash();
        int agrees = data.Keys.Agrees;
        string target = data.Outside("Secret.html");

        ActionResult result = await Refused("secret", target, "Secret is sensitive. Make it plain to export it.");

        Assert.Equal(ActionReason.Locked, result.Reason);
        Assert.Equal(agrees, data.Keys.Agrees);
        Assert.False(File.Exists(target));
        Assert.Equal(sealedBytes, File.ReadAllBytes(sealedPath));
        Assert.Equal(db, DbHash());
    }

    private async Task<ActionResult> Refused(
        string name, string path, string text, ActionKind kind = ActionKind.Refused)
    {
        await data.RefreshAsync();
        SortedDictionary<string, string> before = Files();
        bool existed = Path.IsPathFullyQualified(path) && (File.Exists(path) || Directory.Exists(path));

        ActionResult result = await data.Actions!.ShareNote(name, path, leaveOutPrivate: true);

        Assert.Equal(kind, result.Kind);
        Assert.Equal(text, result.Text);
        Assert.Equal(before, Files());
        if (Path.IsPathFullyQualified(path) && !existed)
        {
            Assert.False(File.Exists(path) || Directory.Exists(path));
        }

        return result;
    }

    private string? DbHash()
    {
        string path = Path.Combine(data.Root, TagIndex.FileName);
        return File.Exists(path) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) : null;
    }

    private SortedDictionary<string, string> Files() => FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);

    // Job 1065 AC-2, AC-8, AC-9: a shared meeting note, old or new, has title and date as <title> and as its first h1;
    // no file of the folder changes.
    [Theory]
    [InlineData("# 2026-10-29\n\nText\n")]
    [InlineData("# Weekly sync 2026-10-29\n\nText\n")]
    public async Task ShareNote_MeetingNote_TitleAndDate(string text)
    {
        data.WriteMeeting("Weekly sync", "2026-10-29", text);
        string target = data.Outside("Weekly.html");
        await data.RefreshAsync();
        SortedDictionary<string, string> before = Files();

        ActionResult result = await data.Actions!.ShareNote("Meetings/Weekly sync/2026-10-29", target, leaveOutPrivate: true);

        Assert.Equal(ActionKind.Done, result.Kind);
        string html = File.ReadAllText(target, Encoding.UTF8);
        Assert.Contains("<title>Weekly sync 2026-10-29</title>", html, StringComparison.Ordinal);
        Assert.Contains("<h1>Weekly sync 2026-10-29</h1>", html, StringComparison.Ordinal);
        Assert.Equal(2, html.Split("<h1").Length);
        Assert.Equal(before, Files());
    }

    // Job 1065 AC-12: a title that looks like markup is encoded in the shared page's <title> and h1.
    [Fact]
    public async Task ShareNote_MeetingNote_OddTitle_Encoded()
    {
        data.WriteMeeting(DesktopFixture.OddMeeting, "2026-10-29", "# 2026-10-29\n\nText\n");
        string target = data.Outside("Odd.html");
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.ShareNote(
            $"Meetings/{DesktopFixture.OddMeeting}/2026-10-29", target, leaveOutPrivate: true);

        Assert.Equal(ActionKind.Done, result.Kind);
        string html = File.ReadAllText(target, Encoding.UTF8);
        Assert.Contains("<title>&amp;lt;b&amp;gt; x", html, StringComparison.Ordinal);
        Assert.Contains("<h1>&amp;lt;b&amp;gt; x", html, StringComparison.Ordinal);
    }
}
