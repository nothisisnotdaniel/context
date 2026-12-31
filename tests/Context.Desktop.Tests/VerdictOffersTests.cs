using Bunit;
using Microsoft.AspNetCore.Components;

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

    // 1144 AC-12: the note's unsaved text can't be saved, when the dialog should open or when its button writes: the offer
    // is not written and the page says why.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Write_HeldBack_SaysWhy_WritesNothing(int heldAt)
    {
        VerdictFiles.Make(data.VerdictFolder!);
        VerdictFiles.WriteDecision(data.VerdictFolder!, VerdictFiles.Decision("A"));
        List<string> guarded = [];
        IRenderedComponent<DecisionsPanel> cut = await Page();
        cut.Render(p => p.Add(c => c.Guard, (string name) =>
        {
            guarded.Add(name);
            return Task.FromResult(guarded.Count == heldAt ? $"Save {name} first." : null);
        }));
        Offers(cut, 1);

        await StaleClick.ClickAsync(cut, "button.verdict-take");
        if (heldAt == 2)
        {
            cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".verdict-paragraph")), Wait);
            await Confirm(cut);
        }

        cut.WaitForAssertion(() => Assert.Contains("Save Plan first.", cut.Markup, StringComparison.Ordinal), Wait);
        Assert.Equal(Enumerable.Repeat("Plan", heldAt), guarded);
        Assert.Empty(written);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(Plan, Note());
        Offers(cut, 1);
    }

    // 1144 AC-12: the note's unsaved text is saved before the dialog opens, and the offer is then written below it.
    [Fact]
    public async Task Write_SavesFirst_ThenWrites()
    {
        VerdictFiles.Make(data.VerdictFolder!);
        VerdictFiles.WriteDecision(data.VerdictFolder!, VerdictFiles.Decision("A"));
        string typed = Plan + "\nTyped\n";
        IRenderedComponent<DecisionsPanel> cut = await Page();
        cut.Render(p => p.Add(c => c.Guard, (string name) =>
        {
            data.WriteNote(name, typed);
            return Task.FromResult<string?>(null);
        }));
        Offers(cut, 1);

        await StaleClick.ClickAsync(cut, "button.verdict-take");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".verdict-paragraph")), Wait);
        string shown = cut.Find(".verdict-paragraph").TextContent;
        await Confirm(cut);

        cut.WaitForAssertion(() => Assert.Equal(["Plan"], written), Wait);
        Assert.Equal(typed.Replace("?d ab12-42 Which one?", shown, StringComparison.Ordinal), Note());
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

    // PR #210: after Cancel and after a refusal the focus is back on the button that opened the dialog.
    [Fact]
    public async Task Focus_CancelAndRefusal_BackOnButton()
    {
        VerdictFiles.Make(data.VerdictFolder!);
        VerdictFiles.WriteDecision(data.VerdictFolder!, VerdictFiles.Decision("A"));
        IRenderedComponent<DecisionsPanel> cut = await Page();
        Offers(cut, 1);
        string hash = await Hash("A");
        await StaleClick.ClickAsync(cut, "button.verdict-take");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".verdict-paragraph")), Wait);

        await cut.InvokeAsync(() => cut.FindComponent<ConfirmDialog>().Instance.OnCancel.InvokeAsync());
        Focused(cut, $"takeButtons['{hash}']");

        // The dialog has the focus again first, so that the check below can't be met by the Cancel above.
        await StaleClick.ClickAsync(cut, "button.verdict-take");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".verdict-paragraph")), Wait);
        cut.WaitForAssertion(() => Assert.NotEqual(ElementRefs.Id<VerdictOffers, DecisionsPanel>(cut, $"takeButtons['{hash}']"), LastFocus()), Wait);
        data.WriteNote("Plan", "\n" + Plan.Replace("?d ab12-43 When?\n", string.Empty, StringComparison.Ordinal));
        await Confirm(cut);

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".verdict-offer-problem")), Wait);
        Focused(cut, $"takeButtons['{hash}']");
    }

    // PR #210: after Dismiss the focus goes to the next offer, and after the last one to a line that says so.
    [Fact]
    public async Task Focus_Dismiss_NextOfferThenEnd()
    {
        VerdictFiles.Make(data.VerdictFolder!);
        VerdictFiles.WriteDecision(data.VerdictFolder!, VerdictFiles.Decision("A"));
        VerdictFiles.WriteDecision(data.VerdictFolder!, VerdictFiles.Decision("B", key: "ab12-43", question: "When?", answer: "Now"));
        IRenderedComponent<DecisionsPanel> cut = await Page();
        Offers(cut, 2);
        Assert.Empty(cut.FindAll(".verdict-offers-end"));
        VerdictInbox inbox = (await data.State!.VerdictDecisions())!;

        await StaleClick.ClickAsync(cut, "button.verdict-dismiss");
        Offers(cut, 1);
        Focused(cut, $"rows['{inbox.Offers[1].Decision.Hash}']");

        await StaleClick.ClickAsync(cut, "button.verdict-dismiss");
        cut.WaitForAssertion(() => Assert.Equal(
            "No more decisions from Verdict.", cut.Find(".verdict-offers-end").TextContent), Wait);
        Assert.Empty(cut.FindAll(".verdict-offers"));
        Focused(cut, "end");
    }

    // PR #210: after the decision is written the focus goes to the next offer.
    [Fact]
    public async Task Focus_Written_NextOffer()
    {
        VerdictFiles.Make(data.VerdictFolder!);
        VerdictFiles.WriteDecision(data.VerdictFolder!, VerdictFiles.Decision("A"));
        VerdictFiles.WriteDecision(data.VerdictFolder!, VerdictFiles.Decision("B", key: "ab12-43", question: "When?", answer: "Now"));
        IRenderedComponent<DecisionsPanel> cut = await Page();
        Offers(cut, 2);
        VerdictInbox inbox = (await data.State!.VerdictDecisions())!;
        await StaleClick.ClickAsync(cut, "button.verdict-take");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".verdict-paragraph")), Wait);

        await Confirm(cut);

        cut.WaitForAssertion(() => Assert.Equal(["Plan"], written), Wait);
        Offers(cut, 1);
        Focused(cut, $"rows['{inbox.Offers[1].Decision.Hash}']");
    }

    // PR #210: when a note can't be read, a fixed line stands in place of the offers, without the exception's text;
    // the offers come back with the next read that works.
    [Fact]
    public async Task Unreadable_FixedLine_ThenOffersAgain()
    {
        VerdictFiles.Make(data.VerdictFolder!);
        VerdictFiles.WriteDecision(data.VerdictFolder!, VerdictFiles.Decision("A"));
        IRenderedComponent<DecisionsPanel> cut = await Page();
        Offers(cut, 1);

        // Held by another program: the index is fine, so the page still shows its questions.
        using (new FileStream(Path.Combine(data.Root, "Plan.md"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await cut.InvokeAsync(() => data.State!.RaiseChanged());
            cut.WaitForAssertion(() => Assert.Equal(
                "Can't read the decisions from Verdict.", cut.Find(".verdict-notice.red[role=status]").TextContent), Wait);
            Assert.Empty(cut.FindAll(".verdict-offers li"));
            Assert.Equal(2, cut.FindAll(".question-rows > li").Count);
            Assert.DoesNotContain("Plan.md", cut.Markup, StringComparison.Ordinal);
        }

        await cut.InvokeAsync(() => data.State!.RaiseChanged());
        Offers(cut, 1);
        Assert.Empty(cut.FindAll(".verdict-notice"));
    }

    // PR #210: a refusal stays over the change that caused it, and goes once the offers are others.
    [Fact]
    public async Task Refusal_StaysUntilOffersChange()
    {
        VerdictFiles.Make(data.VerdictFolder!);
        VerdictFiles.WriteDecision(data.VerdictFolder!, VerdictFiles.Decision("A"));
        IRenderedComponent<DecisionsPanel> cut = await Page();
        Offers(cut, 1);
        await StaleClick.ClickAsync(cut, "button.verdict-take");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".verdict-paragraph")), Wait);
        data.WriteNote("Plan", Plan.Replace("Which one?", "Which two?", StringComparison.Ordinal));
        await Confirm(cut);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".verdict-offer-problem")), Wait);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".verdict-offer-reason")), Wait);

        await cut.InvokeAsync(() => data.State!.Refresh());
        await cut.InvokeAsync(() => data.State!.RaiseChanged());
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        Assert.Single(cut.FindAll(".verdict-offer-problem"));

        data.WriteNote("Plan", Plan);
        await cut.InvokeAsync(() => data.State!.Refresh());
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".verdict-offer-problem")), Wait);
        Offers(cut, 1);
    }

    // PR #210: a refusal is still there when the question, and this part of its page with it, is gone.
    [Fact]
    public async Task QuestionPage_RefusalStaysWhenQuestionGone()
    {
        VerdictFiles.Make(data.VerdictFolder!);
        VerdictFiles.WriteDecision(data.VerdictFolder!, VerdictFiles.Decision("A"));
        await data.RefreshAsync();
        IRenderedComponent<DecisionPanel> cut = data.Bunit.Render<DecisionPanel>(p => p.Add(c => c.Question, "42"));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("button.verdict-take")), Wait);
        await StaleClick.ClickAsync(cut, "button.verdict-take");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".verdict-paragraph")), Wait);
        data.WriteNote("Plan", "# Plan\n");
        await Confirm(cut);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".verdict-offer-problem")), Wait);

        await cut.InvokeAsync(() => data.State!.Refresh());

        cut.WaitForAssertion(() => Assert.Equal("This question is no longer open.", cut.Find("p.question-gone").TextContent), Wait);
        Assert.Equal(DesktopActions.VerdictDecisionChangedText, Assert.Single(cut.FindAll("p.red[role=alert]")).TextContent);
    }

    private async Task<string> Hash(string request) =>
        (await data.State!.VerdictDecisions())!.Offers.Single(o => o.Decision.Request == request).Decision.Hash;

    // Waits until the last focus call went to the element the section keeps at this path.
    private void Focused(IRenderedComponent<DecisionsPanel> cut, string path) =>
        cut.WaitForAssertion(() => Assert.Equal(ElementRefs.Id<VerdictOffers, DecisionsPanel>(cut, path), LastFocus()), Wait);

    private string? LastFocus() => data.JsCalls("Blazor._internal.domWrapper.focus")
        .Select(i => ((ElementReference)i.Arguments[0]!).Id)
        .LastOrDefault();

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
        where T : IComponent =>
        StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

    private string Note() => File.ReadAllText(Path.Combine(data.Root, "Plan.md"));
}
