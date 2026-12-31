using System.Text;

namespace Context.Tests;

// 1138: DesktopState.VerdictDecisions and the actions PrepareVerdictDecision, TakeVerdictDecision and
// DismissVerdictDecision on real files in temp folders: what is offered, the bytes written, and every refusal.
public sealed class VerdictDecisionActionsTests : IDisposable
{
    private const string End = "Decided by ana (because cheap to run), ben on 2026-12-30. Verdict request A.";

    private static readonly string Line = DesktopFixture.DecisionFolderLine;

    private static readonly string Plan = $"# Plan\r\n{Line}\r\n\r\n?d ab12-42 Which\r\none?\r\n\r\n- Red\r\n- Blue\r\n\r\n?d ab12-43 When?\r\n";

    private readonly DesktopFixture data = new();

    public VerdictDecisionActionsTests()
    {
        data.UtcNow = VerdictFiles.AfterDecisions.UtcDateTime;
        data.WriteDecisionFolder();
        VerdictFiles.Make(Verdict);
    }

    public void Dispose() => data.Dispose();

    private string Verdict => data.VerdictFolder!;

    private string RecordPath => Path.Combine(data.Root, VerdictTaken.FileName);

    // AC-1, AC-2, AC-6, AC-9, AC-14: nothing changes until the user confirms; then the paragraph shown stands in the note
    // shown, every other byte stays, the old bytes are a version, the number counts as decided, and nothing in Verdict's
    // folder changed.
    [Fact]
    public async Task Answer_WritesExactlyWhatWasShown()
    {
        VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision("A"));
        string[] theirs = VerdictFiles.Snapshot(Verdict);
        await Note(Plan);

        VerdictOffer offer = await Offer(VerdictOfferKind.Answer);
        VerdictPreview preview = await Prepared(offer);

        Assert.Equal(Plan, Read("Plan"));
        Assert.Equal(("Plan", $"!d ab12-42 Which one? Red. {End}"), (preview.Note, preview.Edit.Paragraph));
        ActionResult refused = await data.Actions!.TakeVerdictDecision(preview, null);
        Assert.Equal((ActionKind.Refused, ActionReason.NotConfirmed), (refused.Kind, refused.Reason));
        Assert.Equal(Plan, Read("Plan"));
        Assert.False(File.Exists(RecordPath));

        ActionResult result = await data.Actions.TakeVerdictDecision(preview, new Confirmation());

        Assert.Equal((ActionKind.Done, "Plan"), (result.Kind, result.Text));
        Assert.Equal(Plan.Replace("?d ab12-42 Which\r\none?", preview.Edit.Paragraph, StringComparison.Ordinal), Read("Plan"));
        Assert.Equal([Plan], Versions("Plan"));
        Assert.Contains(42, DecisionNumberFile.Read(data.Root)!.Decided["ab12"]);
        Assert.Empty((await Inbox()).Offers);
        Assert.Equal(theirs, VerdictFiles.Snapshot(Verdict));
    }

    // AC-3, AC-13: a decision that started in Verdict goes to the end of the note Decisions, made when missing, under a
    // new number; the next one gets the next number.
    [Fact]
    public async Task New_GoesToDecisionsNote()
    {
        VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision("A", key: null));
        await data.RefreshAsync();

        VerdictPreview first = await Take(VerdictOfferKind.New);

        Assert.Null(first.Opened);
        string text = Read("Decisions");
        Assert.StartsWith("# Decisions\n", text, StringComparison.Ordinal);
        Assert.Contains(Line, text, StringComparison.Ordinal);
        Assert.EndsWith($"\n\n{first.Edit.Paragraph}\n", text, StringComparison.Ordinal);
        Assert.Matches($@"^!d ab12-\d+ Which one\? Red\. {System.Text.RegularExpressions.Regex.Escape(End)}$", first.Edit.Paragraph);

        VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision("B", key: null, question: "Where to?"));
        VerdictPreview second = await Take(VerdictOfferKind.New);

        Assert.Equal($"{text}\n{second.Edit.Paragraph}\n", Read("Decisions"));
        Assert.Equal([text], Versions("Decisions"));
        Assert.Equal(Number(first) + 1, Number(second));
        Assert.Empty((await Inbox()).Offers);
    }

    // AC-13: a CRLF note without an end of line keeps its bytes and its line ends.
    [Fact]
    public async Task New_ExistingCrLfNote_KeepsBytes()
    {
        string before = $"# Decisions\r\n{Line}\r\n\r\ntext";
        data.WriteNote("Decisions", before);
        VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision("A", key: null));
        await data.RefreshAsync();

        VerdictPreview preview = await Take(VerdictOfferKind.New);

        Assert.Equal($"{before}\r\n\r\n{preview.Edit.Paragraph}\r\n", Read("Decisions"));
    }

    // AC-13: a sealed note of that name, or one that ends in an open code block, gets nothing.
    [Theory]
    [InlineData(true, DesktopActions.VerdictSealedTargetText)]
    [InlineData(false, DesktopActions.VerdictOpenFenceText)]
    public async Task New_SealedOrOpenFence_Refused(bool isSealed, string text)
    {
        if (isSealed)
        {
            data.Keys = FakeKeyStore.Ready();
            data.WriteSensitive("Decisions", "# Decisions\n");
        }
        else
        {
            data.WriteNote("Decisions", $"# Decisions\n{Line}\n\n```\ncode\n");
        }

        VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision("A", key: null));
        await data.RefreshAsync();
        SortedDictionary<string, string> before = Notes();

        await AssertRefused(await Offer(VerdictOfferKind.New), text);

        Assert.Equal(before, Notes());
    }

    // AC-4, AC-12: a later round with another answer, or another request for the same question, is offered and replaces
    // the text under the same number; the old text is a version.
    [Theory]
    [InlineData("A", 2, null)]
    [InlineData("B", 1, null)]
    [InlineData("B", 1, "A")]
    public async Task Later_OtherAnswer_Replaces(string request, int round, string? supersedes)
    {
        VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision("A"));
        await Note(Plan);
        await Take(VerdictOfferKind.Answer);
        string first = Read("Plan");
        VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision(
            request, answer: "Green", round: round, at: "2026-12-31T08:00:00Z", supersedes: supersedes));

        VerdictPreview preview = await Take(VerdictOfferKind.Replace);

        Assert.StartsWith("!d ab12-42 Which one? Green. Decided by", preview.Edit.Paragraph, StringComparison.Ordinal);
        Assert.Equal(first.Replace($"!d ab12-42 Which one? Red. {End}", preview.Edit.Paragraph, StringComparison.Ordinal), Read("Plan"));
        Assert.Contains(first, Versions("Plan"));
        Assert.Empty((await Inbox()).Offers);
    }

    // AC-12: the same for an entry of the note Decisions, by round and by supersedes, over a chain of requests.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Later_StartedInVerdict_ReplacesUnderItsNumber(bool chain)
    {
        VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision("A", key: null));
        await data.RefreshAsync();
        VerdictPreview first = await Take(VerdictOfferKind.New);
        if (chain)
        {
            VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision("B", key: null, answer: "Pink", at: "2026-12-30T11:00:00Z", supersedes: "A"));
            VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision("C", key: null, answer: "Green", at: "2026-12-30T12:00:00Z", supersedes: "B"));
        }
        else
        {
            VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision("A", key: null, answer: "Green", round: 2, at: "2026-12-30T12:00:00Z"));
        }

        VerdictPreview second = await Take(VerdictOfferKind.Replace);

        Assert.Equal(Number(first), Number(second));
        Assert.Contains("Which one? Green.", second.Edit.Paragraph, StringComparison.Ordinal);
        Assert.Single(DecisionParser.Markers(Read("Decisions")));
        Assert.Empty((await Inbox()).Offers);
    }

    // AC-12: a later round with the same answer, and an older decision, are not offered; before anything is taken only
    // the newest is.
    [Fact]
    public async Task OnlyNewest_SameAnswerNotOffered()
    {
        VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision("A", answer: "Blue"));
        VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision("A", round: 2, at: "2026-12-30T12:00:00Z"));
        await Note(Plan);
        Assert.Equal(2, (await Offer(VerdictOfferKind.Answer)).Decision.Round);
        await Take(VerdictOfferKind.Answer);

        VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision("A", round: 3, at: "2026-12-30T13:00:00Z"));
        VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision("Old", answer: "Green", at: "2026-12-29T13:00:00Z"));

        Assert.Empty((await Inbox()).Offers);
    }

    // AC-5, AC-11, AC-12: each case that must not overwrite has its own text, changes nothing, can be dismissed, and a
    // later decision is offered again.
    [Theory]
    [InlineData(nameof(VerdictOfferKind.Changed))]
    [InlineData(nameof(VerdictOfferKind.Removed))]
    [InlineData(nameof(VerdictOfferKind.DecidedHere))]
    [InlineData(nameof(VerdictOfferKind.Edited))]
    public async Task NotTheSameAnyMore_NothingOverwritten_CanBeDismissed(string kindName)
    {
        VerdictOfferKind kind = Enum.Parse<VerdictOfferKind>(kindName);
        VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision("A"));
        await Note(Plan);
        data.State!.VerdictSends.Save([new VerdictSentQuestion("ab12-42", data.UtcNow, [])]);
        if (kind == VerdictOfferKind.Edited)
        {
            await Take(VerdictOfferKind.Answer);
            VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision("A", answer: "Green", round: 2, at: "2026-12-31T08:00:00Z"));
        }

        await Note(kind switch
        {
            VerdictOfferKind.Changed => Plan.Replace("Which\r\none?", "Which two?", StringComparison.Ordinal),
            VerdictOfferKind.Removed => "# Plan\n",
            VerdictOfferKind.DecidedHere => Plan.Replace("?d ab12-42 Which\r\none?", "!d ab12-42 Which one? Blue", StringComparison.Ordinal),
            _ => Read("Plan").Replace("cheap to run", "cheap", StringComparison.Ordinal),
        });
        SortedDictionary<string, string> before = Notes();
        VerdictOffer offer = await Offer(kind);
        Assert.False(offer.CanTake);
        Assert.Equal(
            kind is VerdictOfferKind.Changed or VerdictOfferKind.Removed,
            DesktopText.VerdictOfferProblem(offer).EndsWith(", then dismiss this.", StringComparison.Ordinal));

        await AssertRefused(offer, $"{DesktopText.VerdictOfferProblem(offer)} Nothing was written.");
        Assert.Equal(before, Notes());
        Assert.Equal(ActionKind.Done, (await data.Actions!.DismissVerdictDecision(offer)).Kind);

        Assert.Equal(before, Notes());
        Assert.Empty((await Inbox()).Offers);
        VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision("A", answer: "Pink", round: 3, at: "2026-12-31T09:00:00Z"));
        await Offer(kind);
    }

    [Fact]
    public void Problems_EachItsOwnText()
    {
        VerdictOfferKind[] kinds = [VerdictOfferKind.Changed, VerdictOfferKind.Removed, VerdictOfferKind.DecidedHere, VerdictOfferKind.Edited];
        VerdictDecision decision = VerdictDecision.Parse(
            System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(VerdictFiles.Decision("A")), "A").Decision!;

        string[] texts = kinds.Select(k => DesktopText.VerdictOfferProblem(new VerdictOffer(decision, k, "ab12-42", null, null, null))).ToArray();

        Assert.Equal(4, texts.Distinct().Count());
        Assert.DoesNotContain(string.Empty, texts);
    }

    // AC-7, AC-14: a question that was never sent from here and is in no note is only counted.
    [Fact]
    public async Task UnknownQuestion_Refused()
    {
        VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision("A", key: "zz99-7"));
        await Note(Plan);

        VerdictInbox inbox = await Inbox();

        Assert.Empty(inbox.Offers);
        Assert.Equal([(VerdictRefusal.UnknownQuestion, 1)], inbox.Refused.Select(r => (r.Key, r.Value)));
        Assert.Equal(Plan, Read("Plan"));
        Assert.False(File.Exists(RecordPath));
    }

    // A decision whose own question Context doesn't have counts for nothing, also when it supersedes one that Context has
    // and when its key sorts first: that one is still offered, and once taken it is not replaced.
    [Theory]
    [InlineData("zz99-7")]
    [InlineData("aa00-1")]
    public async Task UnknownQuestion_SupersedingAKnownOne_CountsForNothing(string unknown)
    {
        VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision("A"));
        VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision(
            "B", key: unknown, answer: "Green", at: "2026-12-31T08:00:00Z", supersedes: "A"));
        VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision(
            "B", key: unknown, answer: "Pink", round: 2, at: "2026-12-31T09:00:00Z", supersedes: "A"));
        await Note(Plan);

        Assert.Equal("A", (await Offer(VerdictOfferKind.Answer)).Decision.Request);
        Assert.Equal([(VerdictRefusal.UnknownQuestion, 2)], (await Inbox()).Refused.Select(r => (r.Key, r.Value)));
        await Take(VerdictOfferKind.Answer);

        Assert.Empty((await Inbox()).Offers);
    }

    // Two questions stay two, whatever supersedes what, also over a decision without a question between them.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Supersedes_NeverJoinsTwoQuestions(bool between)
    {
        VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision("A"));
        if (between)
        {
            VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision("M", key: null, at: "2026-12-30T11:00:00Z", supersedes: "A"));
        }

        VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision(
            "B", key: "ab12-43", question: "When?", answer: "Now", at: "2026-12-31T08:00:00Z", supersedes: between ? "M" : "A"));
        await Note(Plan);

        IReadOnlyList<VerdictOffer> offers = (await Inbox()).Offers;

        Assert.Equal(
            [("B", "ab12-43", VerdictOfferKind.Answer), (between ? "M" : "A", "ab12-42", VerdictOfferKind.Answer)],
            offers.Select(o => (o.Decision.Request, o.Token, o.Kind)));
        VerdictPreview preview = await Prepared(offers[0]);
        Assert.Equal(ActionKind.Done, (await data.Actions!.TakeVerdictDecision(preview, new Confirmation())).Kind);
        Assert.Contains("?d ab12-42 Which\r\none?", Read("Plan"), StringComparison.Ordinal);
        await Take(VerdictOfferKind.Answer);
        Assert.Empty((await Inbox()).Offers);
    }

    // A decision that names a question belongs there, also when it supersedes one that is an entry of the note Decisions.
    [Fact]
    public async Task Supersedes_EntryOfDecisions_OwnQuestionIsAnswered()
    {
        VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision("A", key: null));
        await Note(Plan);
        await Take(VerdictOfferKind.New);
        string entry = Read("Decisions");
        VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision("B", answer: "Green", at: "2026-12-31T08:00:00Z", supersedes: "A"));

        VerdictPreview preview = await Take(VerdictOfferKind.Answer);

        Assert.Equal("Plan", preview.Note);
        Assert.Equal(entry, Read("Decisions"));
        Assert.Empty((await Inbox()).Offers);
    }

    // AC-5, AC-9: the note, its place or the decision file changed while the dialog was open: nothing is written.
    [Theory]
    [InlineData("other text")]
    [InlineData("question")]
    [InlineData("deleted")]
    [InlineData("file")]
    [InlineData("file gone")]
    [InlineData("newer")]
    public async Task ChangedWhileDialogOpen_NothingWritten(string change)
    {
        string path = VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision("A"));
        await Note(Plan);
        VerdictPreview preview = await Prepared(await Offer(VerdictOfferKind.Answer));
        string note = Path.Combine(data.Root, "Plan.md");
        switch (change)
        {
            case "other text":
                File.AppendAllText(note, "theirs\r\n");
                break;
            case "question":
                File.WriteAllText(note, Plan.Replace("one?", "two?", StringComparison.Ordinal));
                break;
            case "deleted":
                File.Delete(note);
                break;
            case "file":
                VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision("A", answer: "Green"));
                break;
            case "file gone":
                File.Delete(path);
                break;
            default:
                VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision("B", at: "2026-12-31T08:00:00Z"));
                break;
        }

        SortedDictionary<string, string> before = Notes();

        ActionResult result = await data.Actions!.TakeVerdictDecision(preview, new Confirmation());

        Assert.Equal((ActionKind.Refused, ActionReason.Changed), (result.Kind, result.Reason));
        Assert.Equal(DesktopActions.VerdictDecisionChangedText, result.Text);
        Assert.Equal(before, Notes());
        Assert.False(File.Exists(RecordPath));
    }

    // AC-9: the note Decisions appeared while the dialog said it was new.
    [Fact]
    public async Task DecisionsNoteAppeared_NothingWritten()
    {
        VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision("A", key: null));
        await data.RefreshAsync();
        VerdictPreview preview = await Prepared(await Offer(VerdictOfferKind.New));
        data.WriteNote("Decisions", "mine\n");

        ActionResult result = await data.Actions!.TakeVerdictDecision(preview, new Confirmation());

        Assert.Equal(DesktopActions.VerdictDecisionChangedText, result.Text);
        Assert.Equal("mine\n", Read("Decisions"));
    }

    // AC-16: a note that would be too large gets nothing.
    [Fact]
    public async Task NoteTooLarge_Refused()
    {
        VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision("A"));
        string text = Plan + string.Concat(Enumerable.Repeat(new string('x', 99) + "\n", ((int)DesktopActions.MaxNoteBytes - Plan.Length) / 100));
        await Note(text);

        (ActionResult result, VerdictPreview? preview) = await data.Actions!.PrepareVerdictDecision(await Offer(VerdictOfferKind.Answer));

        Assert.Null(preview);
        Assert.Equal((ActionKind.Refused, ActionReason.Invalid), (result.Kind, result.Reason));
        Assert.Equal(text, Read("Plan"));
    }

    // AC-17: while the record can't be read nothing is offered, taken or dismissed, and the file stays as it is.
    [Fact]
    public async Task RecordUnreadable_NothingTakenOrDismissed()
    {
        VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision("A"));
        await Note(Plan);
        VerdictOffer offer = await Offer(VerdictOfferKind.Answer);
        VerdictPreview preview = await Prepared(offer);
        File.WriteAllText(RecordPath, "{");

        Assert.True((await Inbox()).RecordUnreadable);
        ActionResult taken = await data.Actions!.TakeVerdictDecision(preview, new Confirmation());
        ActionResult dismissed = await data.Actions.DismissVerdictDecision(offer);

        Assert.Equal((ActionKind.Failed, DesktopActions.VerdictTakenUnreadableText), (taken.Kind, taken.Text));
        Assert.Equal((ActionKind.Failed, DesktopActions.VerdictTakenUnreadableText), (dismissed.Kind, dismissed.Text));
        Assert.Equal(Plan, Read("Plan"));
        Assert.Equal("{", File.ReadAllText(RecordPath));
    }

    // AC-17: the note was written but the record is lost: the paragraph is known by itself, and a later round replaces it.
    [Theory]
    [InlineData("ab12-42", "Which one?")]
    [InlineData("ab12-42", "Colour")]
    [InlineData("ab12-42", "Colour:")]
    [InlineData(null, "Which one?")]
    [InlineData(null, "Colour")]
    public async Task RecordLost_ParagraphRecognised(string? key, string question)
    {
        VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision("A", key: key, question: question));
        await Note(Plan.Replace("Which\r\none?", question, StringComparison.Ordinal));
        VerdictPreview first = await Take(key is null ? VerdictOfferKind.New : VerdictOfferKind.Answer);
        File.Delete(RecordPath);

        Assert.Empty((await Inbox()).Offers);
        VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision(
            "A", key: key, question: question, answer: "Green", round: 2, at: "2026-12-31T08:00:00Z"));
        VerdictPreview second = await Take(VerdictOfferKind.Replace);

        Assert.Equal(first.Note, second.Note);
        Assert.Equal(first.Edit.Paragraph[..^(End.Length + "Red. ".Length)] + "Green. "
            + End.Replace("12-30", "12-31", StringComparison.Ordinal)[..^1] + ", round 2.", second.Edit.Paragraph);
    }

    // AC-17: the note is written although the record can't be; that is done, not failed.
    [Fact]
    public async Task RecordWriteFails_NoteWritten_NotOfferedAgain()
    {
        VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision("A"));
        await Note(Plan);
        VerdictOffer offer = await Offer(VerdictOfferKind.Answer);
        VerdictPreview preview = await Prepared(offer);

        // A folder takes the record's place once the note is saved.
        data.Actions!.BeforeVerdictRecord = () => Directory.CreateDirectory(Path.Combine(RecordPath, "taken"));

        ActionResult result = await data.Actions.TakeVerdictDecision(preview, new Confirmation());

        data.Actions.BeforeVerdictRecord = null;
        Directory.Delete(RecordPath, recursive: true);
        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Contains(preview.Edit.Paragraph, Read("Plan"), StringComparison.Ordinal);
        Assert.Empty((await Inbox()).Offers);
    }

    // AC-17: the same when a later decision replaced one that is in the record; the one after that replaces it again.
    [Theory]
    [InlineData("ab12-42")]
    [InlineData(null)]
    public async Task RecordWriteFails_OnReplace_NotOfferedAgain(string? key)
    {
        VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision("A", key: key));
        await Note(Plan);
        VerdictPreview first = await Take(key is null ? VerdictOfferKind.New : VerdictOfferKind.Answer);
        byte[] record = File.ReadAllBytes(RecordPath);
        VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision("A", key: key, answer: "Green", round: 2, at: "2026-12-31T08:00:00Z"));
        data.Actions!.BeforeVerdictRecord = () => throw new IOException("private path");

        VerdictPreview second = await Take(VerdictOfferKind.Replace);

        data.Actions.BeforeVerdictRecord = null;
        Assert.Equal(record, File.ReadAllBytes(RecordPath));
        Assert.Empty((await Inbox()).Offers);
        VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision("A", key: key, answer: "Pink", round: 3, at: "2026-12-31T09:00:00Z"));
        VerdictPreview third = await Take(VerdictOfferKind.Replace);
        Assert.Equal((first.Note, Number(first)), (third.Note, Number(third)));
        Assert.DoesNotContain(second.Edit.Paragraph, Read(first.Note), StringComparison.Ordinal);
        Assert.Empty((await Inbox()).Offers);
    }

    // AC-17: a dismissal that can't be recorded says so, and the decision stays.
    [Fact]
    public async Task DismissWriteFails_StillOffered()
    {
        VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision("A"));
        await Note(Plan);
        VerdictOffer offer = await Offer(VerdictOfferKind.Answer);
        data.Actions!.BeforeVerdictRecord = () => throw new IOException("private path");

        ActionResult result = await data.Actions.DismissVerdictDecision(offer);

        Assert.Equal((ActionKind.Failed, DesktopActions.VerdictTakenWriteFailedText), (result.Kind, result.Text));
        await Offer(VerdictOfferKind.Answer);
    }

    // AC-10: markers in Verdict's texts are written as characters that look alike.
    [Fact]
    public async Task Markers_WrittenInert()
    {
        VerdictFiles.WriteDecision(Verdict, VerdictFiles.Decision(
            "A", answer: "#private [[Plan]]", verdicts: [VerdictFiles.Given("ana", "a", "!d @[Bo] https://a.de")]));
        await Note(Plan);

        VerdictPreview preview = await Take(VerdictOfferKind.Answer);

        Assert.Contains("＃private ((Plan)). Decided by ana (because !d ＠‹Bo› https∶//a.de), ben", preview.Edit.Paragraph, StringComparison.Ordinal);
        Assert.Empty(TagParser.Parse(Read("Plan")));
        Assert.Empty(PersonParser.Parse(Read("Plan")));
    }

    private async Task Note(string text)
    {
        data.WriteNote("Plan", text);
        await data.RefreshAsync();
    }

    private async Task<VerdictInbox> Inbox() => (await (data.State ?? data.CreateState()).VerdictDecisions())!;

    private async Task<VerdictOffer> Offer(VerdictOfferKind kind)
    {
        VerdictOffer offer = Assert.Single((await Inbox()).Offers);
        Assert.Equal(kind, offer.Kind);
        return offer;
    }

    private async Task<VerdictPreview> Prepared(VerdictOffer offer)
    {
        (ActionResult result, VerdictPreview? preview) = await data.Actions!.PrepareVerdictDecision(offer);
        Assert.True(preview is not null, result.Text);
        return preview!;
    }

    private async Task<VerdictPreview> Take(VerdictOfferKind kind)
    {
        VerdictPreview preview = await Prepared(await Offer(kind));
        ActionResult result = await data.Actions!.TakeVerdictDecision(preview, new Confirmation());
        Assert.True(result.Kind == ActionKind.Done, result.Text);
        Assert.Contains(preview.Edit.Paragraph, Read(preview.Note), StringComparison.Ordinal);
        return preview;
    }

    private async Task AssertRefused(VerdictOffer offer, string text)
    {
        (ActionResult result, VerdictPreview? preview) = await data.Actions!.PrepareVerdictDecision(offer);
        Assert.Null(preview);
        Assert.Equal((ActionKind.Refused, text), (result.Kind, result.Text));
    }

    private static int Number(VerdictPreview preview) => Assert.Single(DecisionParser.Markers(preview.Edit.Paragraph)).Number!.Value;

    private string Read(string note) => Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(data.Root, note + ".md")));

    // Every note's bytes: not the index, the recent notes, the numbers and the record.
    private SortedDictionary<string, string> Notes() => FileSnapshot.Take(
        data.Root, TagIndex.FileName, RecentNotesStore.FileName, DecisionNumberFile.FileName, VerdictTaken.FileName);

    private List<string> Versions(string name)
    {
        Assert.True(new NoteStore(data.Root).TryFind(name, out NoteInfo? note));
        return data.State!.HistoryStore.Versions(note!)
            .Select(v => data.State.HistoryStore.TryRead(note!, v.Id, out byte[]? bytes) ? Encoding.UTF8.GetString(bytes!) : "")
            .ToList();
    }
}
