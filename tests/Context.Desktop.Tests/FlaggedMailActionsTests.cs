namespace Context.Tests;

// 1004 AC-1, AC-2, AC-4, AC-7: DesktopActions.AutoFlaggedMail, SetFlaggedMailEnabled and the outlook: link of
// OpenWebLink, against real files, FakeOutlookSource (never COM) and the fixture's fixed clocks (local 2026-10-29 10:05,
// zone UTC+1).
public sealed class FlaggedMailActionsTests : IDisposable
{
    private const string Stamp = "2026-10-29 10:05";
    private const string IdA = "00AB01";
    private const string IdB = "00AB02";

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    // 23:30 UTC is 00:30 the next day in the fixture's UTC+1 zone, so the line says 2026-10-28.
    private static readonly DateTime Older = new(2026, 10, 27, 23, 30, 0, DateTimeKind.Utc);
    private static readonly DateTime Newer = new(2026, 10, 28, 12, 0, 0, DateTimeKind.Utc);

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    private string InboxPath => Path.Combine(data.Root, "inbox.md");

    private string IdsPath => Path.Combine(data.Root, FlaggedMailIds.FileName);

    private static string LineA => $"- {Stamp} Mail from Anna: Budget (received 2026-10-28) [Open in Outlook](outlook:{IdA})\n";

    private static string LineB => $"- {Stamp} Mail from Ben: Plan (received 2026-10-28) [Open in Outlook](outlook:{IdB})\n";

    private void TurnOn()
    {
        SettingsStore store = new SettingsStore(data.Root);
        store.SaveOutlook(true);
        store.SaveFlaggedMail(true);
    }

    // The source answers newest first, as Outlook's sorted read does.
    private static void FlagBoth(FakeOutlookSource outlook)
    {
        outlook.Flagged.Add(new FlaggedMail(IdB, "Ben", "Plan", Newer));
        outlook.Flagged.Add(new FlaggedMail(IdA, "Anna", "Budget", Older));
    }

    // AC-1, AC-7: the first tick adds every flagged mail once, oldest received first, and remembers both ids; the
    // second tick adds nothing.
    [Fact]
    public async Task AutoFlaggedMail_TwoMails_AddsEachOnceOldestFirst()
    {
        TurnOn();
        FlagBoth(data.Outlook);
        data.CreateState();

        ActionResult first = await data.Actions!.AutoFlaggedMail().WaitAsync(Wait);
        ActionResult second = await data.Actions.AutoFlaggedMail().WaitAsync(Wait);

        Assert.Equal((ActionKind.Done, ActionReason.None), (first.Kind, first.Reason));
        Assert.Equal((ActionKind.Done, ActionReason.Unchanged), (second.Kind, second.Reason));
        Assert.Equal("# inbox\n" + LineA + LineB, File.ReadAllText(InboxPath));
        Assert.Equal([IdA, IdB], new FlaggedMailIds(data.Root).Read());
        Assert.Equal([DesktopState.FlaggedMailMax, DesktopState.FlaggedMailMax], data.Outlook.FlaggedArguments);
        Assert.Equal(200, DesktopState.FlaggedMailMax);
    }

    // AC-1: after a restart (a new app over the same folder) the mails are not added again, also once triage removed
    // their lines from the inbox while they are still flagged.
    [Fact]
    public async Task AutoFlaggedMail_AfterRestartAndTriage_NotAddedAgain()
    {
        TurnOn();
        FlagBoth(data.Outlook);
        data.CreateState();
        await data.Actions!.AutoFlaggedMail().WaitAsync(Wait);

        using DesktopFixture restarted = new DesktopFixture(data);
        FlagBoth(restarted.Outlook);
        restarted.CreateState();
        ActionResult again = await restarted.Actions!.AutoFlaggedMail().WaitAsync(Wait);

        Assert.Equal(ActionReason.Unchanged, again.Reason);
        Assert.Equal("# inbox\n" + LineA + LineB, File.ReadAllText(InboxPath));
        Assert.Equal(1, restarted.Outlook.FlaggedCalls);

        File.WriteAllText(InboxPath, "# inbox\n");
        await restarted.Actions.AutoFlaggedMail().WaitAsync(Wait);

        Assert.Equal("# inbox\n", File.ReadAllText(InboxPath));
        Assert.Equal([IdA, IdB], new FlaggedMailIds(data.Root).Read());
    }

    // AC-2: unflagging a mail leaves its line; a mail flagged later is added after it.
    [Fact]
    public async Task AutoFlaggedMail_Unflagged_LineStays()
    {
        TurnOn();
        data.Outlook.Flagged.Add(new FlaggedMail(IdA, "Anna", "Budget", Older));
        data.CreateState();
        await data.Actions!.AutoFlaggedMail().WaitAsync(Wait);

        data.Outlook.Flagged.Clear();
        await data.Actions.AutoFlaggedMail().WaitAsync(Wait);
        Assert.Equal("# inbox\n" + LineA, File.ReadAllText(InboxPath));

        data.Outlook.Flagged.Add(new FlaggedMail(IdB, "Ben", "Plan", Newer));
        await data.Actions.AutoFlaggedMail().WaitAsync(Wait);
        Assert.Equal("# inbox\n" + LineA + LineB, File.ReadAllText(InboxPath));
    }

    // AC-2: with the setting off, Outlook off, Outlook not readable here (another OS) or no setting at all, the source
    // is never asked and neither the inbox nor flagged-mail.json is written.
    [Theory]
    [InlineData(false, true, "Available")]
    [InlineData(true, false, "Available")]
    [InlineData(true, true, "Unsupported")]
    [InlineData(true, true, "NotInstalled")]
    public async Task AutoFlaggedMail_Off_AsksNothingWritesNothing(bool flagged, bool outlook, string availabilityName)
    {
        OutlookAvailability availability = Enum.Parse<OutlookAvailability>(availabilityName);
        SettingsStore store = new SettingsStore(data.Root);
        store.SaveOutlook(outlook);
        store.SaveFlaggedMail(flagged);
        data.Outlook.Available = availability;
        FlagBoth(data.Outlook);
        DesktopState state = data.CreateState();

        ActionResult result = await data.Actions!.AutoFlaggedMail().WaitAsync(Wait);

        Assert.Equal(ActionReason.Unchanged, result.Reason);
        Assert.False(await state.FlaggedMailOn().WaitAsync(Wait));
        Assert.Equal(OutlookStatus.Off, (await state.FlaggedMail().WaitAsync(Wait)).Status);
        Assert.Equal(0, data.Outlook.FlaggedCalls);
        Assert.False(File.Exists(InboxPath));
        Assert.False(File.Exists(IdsPath));
    }

    // AC-2: off by default (no settings.json) and with a broken settings.json.
    [Fact]
    public async Task AutoFlaggedMail_DefaultOrBrokenSettings_Off()
    {
        FlagBoth(data.Outlook);
        DesktopState state = data.CreateState();
        await data.Actions!.AutoFlaggedMail().WaitAsync(Wait);
        Assert.False(await state.FlaggedMailOn().WaitAsync(Wait));

        data.WriteFile(SettingsStore.FileName, "not json");
        await data.Actions.AutoFlaggedMail().WaitAsync(Wait);

        Assert.Equal(0, data.Outlook.FlaggedCalls);
        Assert.False(File.Exists(InboxPath));
        Assert.False(File.Exists(IdsPath));
    }

    // AC-7: a mail with an invalid EntryID is skipped; the valid one is added.
    [Theory]
    [InlineData("")]
    [InlineData("xyz")]
    [InlineData("0AB")]
    [InlineData("00 AB")]
    public async Task AutoFlaggedMail_InvalidEntryId_Skipped(string bad)
    {
        TurnOn();
        data.Outlook.Flagged.Add(new FlaggedMail(bad, "Mallory", "Bad", Older.AddHours(-1)));
        data.Outlook.Flagged.Add(new FlaggedMail(IdA, "Anna", "Budget", Older));
        data.CreateState();

        await data.Actions!.AutoFlaggedMail().WaitAsync(Wait);

        Assert.Equal("# inbox\n" + LineA, File.ReadAllText(InboxPath));
        Assert.Equal([IdA], new FlaggedMailIds(data.Root).Read());
    }

    // AC-7: a broken flagged-mail.json adds nothing and is left as it is.
    [Fact]
    public async Task AutoFlaggedMail_BrokenIdFile_AddsNothing()
    {
        TurnOn();
        FlagBoth(data.Outlook);
        data.WriteFile(FlaggedMailIds.FileName, "{\"ids\":[\"nothex\"]}");
        data.CreateState();

        ActionResult result = await data.Actions!.AutoFlaggedMail().WaitAsync(Wait);

        Assert.NotEqual(ActionKind.Done, result.Kind);
        Assert.False(File.Exists(InboxPath));
        Assert.Equal("{\"ids\":[\"nothex\"]}", File.ReadAllText(IdsPath));
    }

    // AC-7: a sensitive inbox is never opened: nothing is added and flagged-mail.json is not written.
    [Fact]
    public async Task AutoFlaggedMail_SensitiveInbox_AddsNothing()
    {
        TurnOn();
        FlagBoth(data.Outlook);
        data.Keys.Dispose();
        data.Keys = FakeKeyStore.Ready();
        data.WriteSensitive(Inbox.NoteName, "# inbox\n");
        data.CreateState();

        ActionResult result = await data.Actions!.AutoFlaggedMail().WaitAsync(Wait);

        Assert.NotEqual(ActionKind.Done, result.Kind);
        Assert.False(File.Exists(InboxPath));
        Assert.False(File.Exists(IdsPath));
    }

    // AC-7: a read that is not Ok (not running, failed, throwing) adds nothing and writes no id file.
    [Theory]
    [InlineData("NotRunning", false)]
    [InlineData("Failed", false)]
    [InlineData("Ok", true)]
    public async Task AutoFlaggedMail_ReadNotOk_AddsNothing(string kindName, bool throws)
    {
        OutlookReadKind kind = Enum.Parse<OutlookReadKind>(kindName);
        TurnOn();
        FlagBoth(data.Outlook);
        data.Outlook.FlaggedKind = kind;
        data.Outlook.Throws = throws ? new InvalidOperationException("boom") : null;
        data.CreateState();

        ActionResult result = await data.Actions!.AutoFlaggedMail().WaitAsync(Wait);

        Assert.NotEqual(ActionKind.Done, result.Kind);
        Assert.Equal(1, data.Outlook.FlaggedCalls);
        Assert.False(File.Exists(InboxPath));
        Assert.False(File.Exists(IdsPath));
    }

    // AC-7: while another tracked Outlook read runs (a day read that timed out and still hangs), the tick asks nothing.
    [Fact]
    public async Task AutoFlaggedMail_WhileAnotherOutlookReadRuns_AsksNothing()
    {
        TurnOn();
        FlagBoth(data.Outlook);
        data.OutlookTimeout = TimeSpan.FromMilliseconds(100);
        DesktopState state = data.CreateState();
        data.Outlook.BlockAppointments();
        await state.DayAppointments(DesktopFixture.Today).WaitAsync(Wait);
        await data.Outlook.AppointmentsEntered.Task.WaitAsync(Wait);
        Assert.True(state.OutlookBusy);

        ActionResult result = await data.Actions!.AutoFlaggedMail().WaitAsync(Wait);

        Assert.NotEqual(ActionKind.Done, result.Kind);
        Assert.Equal(0, data.Outlook.FlaggedCalls);
        Assert.False(File.Exists(InboxPath));

        data.Outlook.Release();
        await state.OutlookSettled().WaitAsync(Wait);
        await data.Actions.AutoFlaggedMail().WaitAsync(Wait);
        Assert.Equal(1, data.Outlook.FlaggedCalls);
        Assert.Equal("# inbox\n" + LineA + LineB, File.ReadAllText(InboxPath));
    }

    // AC-1: a mail whose link is already in the inbox (an earlier id save failed) is not added again, but remembered.
    [Fact]
    public async Task AutoFlaggedMail_LinkAlreadyInInbox_RememberedNotAdded()
    {
        TurnOn();
        FlagBoth(data.Outlook);
        data.WriteNote(Inbox.NoteName, "# inbox\n" + LineA);
        data.CreateState();

        await data.Actions!.AutoFlaggedMail().WaitAsync(Wait);

        Assert.Equal("# inbox\n" + LineA + LineB, File.ReadAllText(InboxPath));
        Assert.Equal([IdA, IdB], new FlaggedMailIds(data.Root).Read());
    }

    // AC-6: the line is cleaned before it reaches the inbox: no mail address, tag or second link.
    [Fact]
    public async Task AutoFlaggedMail_OutsideText_IsInert()
    {
        TurnOn();
        data.Outlook.Flagged.Add(new FlaggedMail(IdA, "anna@example.com", "#urgent [x](https://evil.example)", Older));
        data.CreateState();

        await data.Actions!.AutoFlaggedMail().WaitAsync(Wait);

        string text = File.ReadAllText(InboxPath);
        Assert.Equal(
            $"# inbox\n- {Stamp} Mail from …: \uFF03urgent \uFF3Bx\uFF3D(https://evil.example) (received 2026-10-28) [Open in Outlook](outlook:{IdA})\n",
            text);
        Assert.Empty(TagParser.Parse(text));
    }

    // AC-4: the line's link opens the mail by its EntryID through IOutlookSource, never through the URL launcher.
    [Fact]
    public async Task OpenWebLink_OutlookLink_OpensByEntryId()
    {
        TurnOn();
        data.CreateState();

        ActionResult result = await data.Actions!.OpenWebLink("outlook:" + IdA).WaitAsync(Wait);

        Assert.Equal((ActionKind.Done, ActionReason.None), (result.Kind, result.Reason));
        Assert.Equal([IdA], data.Outlook.OpenedIds);
        Assert.Empty(data.UrlLauncher.Opened);
    }

    // AC-4: not found, not running and failed give the existing mail texts.
    [Theory]
    [InlineData("Ok", false, "Refused", DesktopActions.MailNotFoundText)]
    [InlineData("NotRunning", true, "Refused", DesktopActions.MailNotRunningText)]
    [InlineData("Failed", true, "Failed", DesktopActions.MailFailedText)]
    public async Task OpenWebLink_OutlookLink_NotShown_SaysWhy(string kindName, bool found, string expectedName, string text)
    {
        OutlookReadKind kind = Enum.Parse<OutlookReadKind>(kindName);
        ActionKind expected = Enum.Parse<ActionKind>(expectedName);
        TurnOn();
        data.Outlook.OpenByIdKind = kind;
        data.Outlook.OpenByIdFound = found;
        data.CreateState();

        ActionResult result = await data.Actions!.OpenWebLink("outlook:" + IdA).WaitAsync(Wait);

        Assert.Equal((expected, text), (result.Kind, result.Text));
        Assert.Equal([IdA], data.Outlook.OpenedIds);
    }

    // AC-4: with Outlook off nothing is asked; a non-hex outlook: href is no mail link and never reaches Outlook.
    [Fact]
    public async Task OpenWebLink_OutlookOffOrBadId_AsksNothing()
    {
        data.CreateState();

        ActionResult off = await data.Actions!.OpenWebLink("outlook:" + IdA).WaitAsync(Wait);
        TurnOn();
        ActionResult bad = await data.Actions.OpenWebLink("outlook:xyz").WaitAsync(Wait);

        Assert.Equal((ActionKind.Refused, DesktopActions.MailOutlookOffText), (off.Kind, off.Text));
        Assert.Equal((ActionKind.Refused, DesktopActions.OpenWebLinkText), (bad.Kind, bad.Text));
        Assert.Empty(data.Outlook.OpenedIds);
        Assert.Empty(data.UrlLauncher.Opened);
    }

    // AC-5: the setting is saved as "flaggedMail":{"enabled":…}; on is refused where Outlook can't be read; a broken
    // settings.json is left as it is.
    [Fact]
    public async Task SetFlaggedMailEnabled_SavesRefusesAndFails()
    {
        data.CreateState();

        ActionResult on = await data.Actions!.SetFlaggedMailEnabled(true).WaitAsync(Wait);
        Assert.Equal((ActionKind.Done, DesktopActions.FlaggedMailOnText), (on.Kind, on.Text));
        Assert.Matches(
            @"""flaggedMail""\s*:\s*\{\s*""enabled""\s*:\s*true\s*\}",
            File.ReadAllText(Path.Combine(data.Root, SettingsStore.FileName)));
        Assert.True(new SettingsStore(data.Root).ReadFlaggedMail());

        ActionResult off = await data.Actions.SetFlaggedMailEnabled(false).WaitAsync(Wait);
        Assert.Equal((ActionKind.Done, DesktopActions.FlaggedMailOffText), (off.Kind, off.Text));
        Assert.False(new SettingsStore(data.Root).ReadFlaggedMail());

        data.Outlook.Available = OutlookAvailability.Unsupported;
        ActionResult refused = await data.Actions.SetFlaggedMailEnabled(true).WaitAsync(Wait);
        Assert.Equal((ActionKind.Refused, DesktopActions.OutlookUnavailableText), (refused.Kind, refused.Text));
        Assert.False(new SettingsStore(data.Root).ReadFlaggedMail());

        data.Outlook.Available = OutlookAvailability.Available;
        data.WriteFile(SettingsStore.FileName, "not json");
        ActionResult failed = await data.Actions.SetFlaggedMailEnabled(true).WaitAsync(Wait);
        Assert.Equal((ActionKind.Failed, "Can't read settings.json. Nothing was saved."), (failed.Kind, failed.Text));
        Assert.Equal("not json", File.ReadAllText(Path.Combine(data.Root, SettingsStore.FileName)));
    }
}
