using Bunit;

namespace Context.Tests;

// 1138 AC-1, AC-5, AC-6, AC-8, AC-9, AC-11, AC-14: "From Verdict" on the Decisions page and on a question's page, over
// real files in temp folders.
public sealed class VerdictOffersTests : IDisposable
{
    // Offers are read, and every write runs, on Task.Run; every wait passes this bounded timeout.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private const string Plan = "# Plan\n\n?d ab12-42 Which one?\n\n- Red\n- Blue\n\n?d ab12-43 When?\n";

    private readonly DesktopFixture data = new();
    private readonly List<string> written = [];

    public VerdictOffersTests()
    {
        data.UtcNow = VerdictFiles.AfterDecisions.UtcDateTime;
        data.WriteDecisionFolder();
        data.WriteNote("Plan", Plan);
    }

    public void Dispose() => data.Dispose();

    // AC-8: without a decision there is no section, nor without Verdict's folder, which is not made.
    [Fact]
    public async Task NothingArrived_NoSection()
    {
        IRenderedComponent<DecisionsPanel> cut = await Page();

        Assert.Empty(cut.FindAll(".verdict-offers"));
        Assert.False(Directory.Exists(data.VerdictFolder));
    }

    // AC-1, AC-6, AC-8, AC-9: the offer stands above the open questions; showing it, the dialog and Cancel change no note;
    // the dialog names the note and has the whole paragraph, which the button then writes.
    [Fact]
    public async Task DecisionsPage_Offer_Dialog_Cancel_Write()
    {
        VerdictFiles.Make(data.VerdictFolder!);
        VerdictFiles.WriteDecision(data.VerdictFolder!, VerdictFiles.Decision("A"));
        IRenderedComponent<DecisionsPanel> cut = await Page();
        Offers(cut, 1);
        Assert.Equal("From Verdict", cut.Find(".verdict-offers h3").TextContent);
        Assert.Equal("Question ab12-42: Which one?", cut.Find(".verdict-offer-question").TextContent.Trim());
        Assert.Equal("Red", cut.Find(".verdict-offer-answer").TextContent);
        Assert.True(cut.Markup.IndexOf("verdict-offers", StringComparison.Ordinal) < cut.Markup.IndexOf("question-rows", StringComparison.Ordinal));

        await StaleClick.ClickAsync(cut, "button.verdict-take");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".verdict-paragraph")), Wait);
        string shown = cut.Find(".verdict-paragraph").TextContent;
        Assert.Contains("Decide the question in Plan with this?", cut.Markup, StringComparison.Ordinal);
        Assert.Equal(
            "!d ab12-42 Which one? Red. Decided by ana (because cheap to run), ben on 2026-12-30. Verdict request A.", shown);
        await cut.InvokeAsync(() => cut.FindComponent<ConfirmDialog>().Instance.OnCancel.InvokeAsync());
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".verdict-paragraph")), Wait);
        Assert.Equal(Plan, Note());

        await StaleClick.ClickAsync(cut, "button.verdict-take");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".verdict-paragraph")), Wait);
        await Confirm(cut);

        cut.WaitForAssertion(() => Assert.Equal(["Plan"], written), Wait);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".verdict-offers")), Wait);
        Assert.Equal(Plan.Replace("?d ab12-42 Which one?", shown, StringComparison.Ordinal), Note());
    }

    // AC-8: Dismiss takes the offer away and changes no note and nothing of Verdict's.
    [Fact]
    public async Task Dismiss_ChangesNoNote()
    {
        VerdictFiles.Make(data.VerdictFolder!);
        VerdictFiles.WriteDecision(data.VerdictFolder!, VerdictFiles.Decision("A"));
        string[] theirs = VerdictFiles.Snapshot(data.VerdictFolder!);
        IRenderedComponent<DecisionsPanel> cut = await Page();
        Offers(cut, 1);

        await StaleClick.ClickAsync(cut, "button.verdict-dismiss");

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".verdict-offers")), Wait);
        Assert.Equal(Plan, Note());
        Assert.Equal(theirs, VerdictFiles.Snapshot(data.VerdictFolder!));
    }

    // AC-8: a decision arriving while the page is open shows without a click, also when Verdict's folder appears only now.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Arrives_WithoutAClick(bool folderLater)
    {
        if (!folderLater)
        {
            VerdictFiles.Make(data.VerdictFolder!);
        }

        IRenderedComponent<DecisionsPanel> cut = await Page();
        FakeFolderWatches watches = new();
        using VerdictWatcher watcher = new(data.VerdictFolder!, data.State!) { Watches = watches.Create };
        watcher.Start();
        VerdictFiles.Make(data.VerdictFolder!);
        VerdictFiles.WriteDecision(data.VerdictFolder!, VerdictFiles.Decision("A"));

        if (folderLater)
        {
            watcher.Look();
        }
        else
        {
            watches.Last.RaiseCreated("A.json");
        }

        Offers(cut, 1);
        Assert.Equal(Plan, Note());
    }

    // AC-5, AC-11: a question that changed has a reason and no button to write, only Dismiss.
    [Fact]
    public async Task ChangedQuestion_ReasonAndDismissOnly()
    {
        VerdictFiles.Make(data.VerdictFolder!);
        VerdictFiles.WriteDecision(data.VerdictFolder!, VerdictFiles.Decision("A", question: "Another?"));
        IRenderedComponent<DecisionsPanel> cut = await Page();
        Offers(cut, 1);

        Assert.NotEmpty(cut.Find(".verdict-offer-reason").TextContent);
        Assert.Empty(cut.FindAll("button.verdict-take"));
        Assert.Single(cut.FindAll("button.verdict-dismiss"));
    }

    // AC-9: the note changed while the dialog was open: nothing is written and the page says so.
    [Fact]
    public async Task ChangedWhileOpen_FixedText()
    {
        VerdictFiles.Make(data.VerdictFolder!);
        VerdictFiles.WriteDecision(data.VerdictFolder!, VerdictFiles.Decision("A"));
        IRenderedComponent<DecisionsPanel> cut = await Page();
        Offers(cut, 1);
        await StaleClick.ClickAsync(cut, "button.verdict-take");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".verdict-paragraph")), Wait);
        string theirs = Plan.Replace("Which one?", "Which two?", StringComparison.Ordinal);
        data.WriteNote("Plan", theirs);

        await Confirm(cut);

        cut.WaitForAssertion(() => Assert.Equal(
            DesktopActions.VerdictDecisionChangedText, cut.Find(".verdict-offer-problem[role=alert]").TextContent), Wait);
        Assert.Equal(theirs, Note());
        Assert.Empty(written);
    }

    // AC-7, AC-14: refused files are one line with a count and fixed reasons, nothing from the files.
    [Fact]
    public async Task RefusedFiles_OneLine()
    {
        VerdictFiles.Make(data.VerdictFolder!);
        string folder = VerdictFiles.Decisions(data.VerdictFolder!);
        File.WriteAllText(Path.Combine(folder, "secret.json"), "{ secret");
        Directory.CreateDirectory(Path.Combine(folder, "folder.json"));
        IRenderedComponent<DecisionsPanel> cut = await Page();

        cut.WaitForAssertion(() => Assert.Equal(
            "2 files from Verdict can't be used: 1 not a regular file, 1 damaged.", cut.Find(".verdict-notice").TextContent), Wait);
        Assert.DoesNotContain("secret", cut.Markup, StringComparison.Ordinal);
    }

    // AC-14: Verdict's texts are shown inert and encoded.
    [Fact]
    public async Task Texts_Encoded()
    {
        VerdictFiles.Make(data.VerdictFolder!);
        VerdictFiles.WriteDecision(data.VerdictFolder!, VerdictFiles.Decision("A", key: null, question: "<b>x</b>\u202E", answer: "<img src=x>"));
        IRenderedComponent<DecisionsPanel> cut = await Page();
        Offers(cut, 1);

        Assert.Empty(cut.FindAll(".verdict-offers b, .verdict-offers img"));
        Assert.DoesNotContain("\u202E", cut.Markup, StringComparison.Ordinal);
    }

    // AC-8: a question's page offers its own decision only, and writing it tells the page that the question is decided.
    [Fact]
    public async Task QuestionPage_OwnOfferOnly_Write()
    {
        VerdictFiles.Make(data.VerdictFolder!);
        VerdictFiles.WriteDecision(data.VerdictFolder!, VerdictFiles.Decision("A"));
        VerdictFiles.WriteDecision(data.VerdictFolder!, VerdictFiles.Decision("B", key: "ab12-43", question: "When?", answer: "Now"));
        VerdictFiles.WriteDecision(data.VerdictFolder!, VerdictFiles.Decision("C", key: null));
        await data.RefreshAsync();
        IRenderedComponent<DecisionPanel> cut = data.Bunit.Render<DecisionPanel>(p => p
            .Add(c => c.Question, "43")
            .Add(c => c.OnDecided, (string name) => written.Add(name)));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("h1.question")), Wait);
        cut.WaitForAssertion(() => Assert.Equal("Now", Assert.Single(cut.FindAll(".verdict-offer-answer")).TextContent), Wait);

        await StaleClick.ClickAsync(cut, "button.verdict-take");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".verdict-paragraph")), Wait);
        await Confirm(cut);

        cut.WaitForAssertion(() => Assert.Equal(["Plan"], written), Wait);
        Assert.Contains("\n!d ab12-43 When? Now. Decided by", Note(), StringComparison.Ordinal);
        Assert.Contains("?d ab12-42 Which one?\n", Note(), StringComparison.Ordinal);
    }

    private async Task<IRenderedComponent<DecisionsPanel>> Page()
    {
        await data.RefreshAsync();
        IRenderedComponent<DecisionsPanel> cut = data.Bunit.Render<DecisionsPanel>(p => p
            .Add(c => c.Tag, string.Empty)
            .Add(c => c.OnWritten, (string name) => written.Add(name)));
        cut.WaitForAssertion(() =>
        {
            Assert.Equal(2, cut.FindAll(".question-rows > li").Count);
            Assert.DoesNotContain("Loading…", cut.Markup, StringComparison.Ordinal);
            Assert.True(cut.FindComponent<VerdictOffers>().Instance.Loaded);
        }, Wait);
        return cut;
    }

    private static void Offers(IRenderedComponent<DecisionsPanel> cut, int count)
    {
        cut.WaitForAssertion(() => Assert.Equal(count, cut.FindAll(".verdict-offers li").Count), Wait);
    }

    private static Task Confirm<T>(IRenderedComponent<T> cut)
        where T : Microsoft.AspNetCore.Components.IComponent =>
        StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

    private string Note() => File.ReadAllText(Path.Combine(data.Root, "Plan.md"));
}
