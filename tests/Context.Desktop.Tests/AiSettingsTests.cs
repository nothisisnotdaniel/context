using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace Context.Tests;

// 1087: the AI section of Settings, the dialog that asks before each request and the AI actions, over a fake handler and
// a fake key store: no network, no real key. Every wait passes the bounded timeout Wait.
public sealed class AiSettingsTests : IDisposable
{
    private const string Key = "sk-ant-test-keyTok8b2f6c";

    // In every server body; it may never be shown or stored.
    private const string Marker = "serverTok3e7d1a";

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private readonly DesktopFixture data = new();

    private IRenderedComponent<StatusBarView>? bar;

    public void Dispose() => data.Dispose();

    // Feedback goes to the status bar, which Main renders; tests render the bar next to the panel.
    private IRenderedComponent<StatusBarView> Bar => bar ??= data.Bunit.Render<StatusBarView>();

    private SettingsStore Settings => new SettingsStore(data.Root);

    private static FakeHttpHandler Reply(string text = "OK") => FakeHttpHandler.Json(ReplyJson(text));

    private static string ReplyJson(string text) =>
        "{\"id\":\"msg_1\",\"type\":\"message\",\"role\":\"assistant\",\"model\":\"claude-sonnet-5-6\",\"content\":["
        + "{\"type\":\"text\",\"text\":\"" + text + "\",\"citations\":null}],\"stop_reason\":\"end_turn\","
        + "\"stop_sequence\":null,\"usage\":{\"input_tokens\":1,\"output_tokens\":1}}";

    // AI on and a key stored, over handler.
    private void Arrange(HttpMessageHandler handler)
    {
        data.AiHttp = handler;
        data.ClaudeKey.Stored = Key;
        Settings.SaveAiEnabled(true);
        data.CreateState();
    }

    private IRenderedComponent<SettingsPanel> Show()
    {
        data.CreateState();
        _ = Bar;
        IRenderedComponent<SettingsPanel> cut = data.Bunit.Render<SettingsPanel>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup, StringComparison.Ordinal), Wait);
        return cut;
    }

    private void WaitBar(IRenderedComponent<SettingsPanel> cut, string text) =>
        cut.WaitForAssertion(() => Assert.Equal(text, data.StatusBar.Text), Wait);

    private static async Task OpenDialog(IRenderedComponent<SettingsPanel> cut)
    {
        await StaleClick.ClickAsync(cut, "button.ai-test");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[role=dialog] .ai-request")), Wait);
    }

    // Every file under the temp data folder (settings.json and .logs/ included), its name and its text.
    private string AllFiles() =>
        string.Join("\n", Directory.EnumerateFiles(data.Root, "*", SearchOption.AllDirectories).Select(Text));

    private static string Text(string path)
    {
        using FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using StreamReader reader = new StreamReader(stream);
        return path + "\n" + reader.ReadToEnd();
    }

    private string LogPath => Path.Combine(data.Root, CrashLog.FolderName, AiLog.FileName);

    // The component's own copy of the typed key.
    private static string TypedKey(IRenderedComponent<SettingsPanel> cut) =>
        (string)typeof(SettingsPanel)
            .GetField("typedAiKey", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(cut.Instance)!;

    // AC-4, AC-11, AC-12: off at first; the checkbox, the model and the key each save; the key is never shown or in a file.
    [Fact]
    public async Task Section_SetsAll_KeyNeverShown()
    {
        IRenderedComponent<SettingsPanel> cut = Show();
        IElement box = cut.Find("input.ai-enabled");
        Assert.Equal("checkbox", box.GetAttribute("type"));
        Assert.False(box.HasAttribute("checked"));
        IElement field = cut.Find("input.ai-key");
        Assert.Equal("password", field.GetAttribute("type"));
        Assert.Equal("off", field.GetAttribute("autocomplete"));
        Assert.Equal("Claude API key", field.GetAttribute("aria-label"));
        Assert.False(field.HasAttribute("value"));
        Assert.Equal(SettingsPanel.AiNoKeyStoredText, cut.Find("p.ai-key-state").TextContent);
        Assert.Empty(cut.FindAll("button.ai-key-remove"));
        IElement group = cut.Find("[role=group].ai-model-choice");
        Assert.Equal("Model for this graph", cut.Find("#" + group.GetAttribute("aria-labelledby")).TextContent);
        Assert.Equal(["Sonnet 5.6", "Opus 5.6", "Haiku 5.5"], cut.FindAll("button.ai-model").Select(b => b.TextContent));
        Assert.Equal(["true", "false", "false"], cut.FindAll("button.ai-model").Select(b => b.GetAttribute("aria-pressed")!));

        await StaleClick.ChangeAsync(cut, "input.ai-enabled", new ChangeEventArgs { Value = true });
        WaitBar(cut, DesktopActions.AiOnText);
        Assert.True(Settings.ReadAi().Enabled);
        cut.WaitForAssertion(() => Assert.True(cut.Find("input.ai-enabled").HasAttribute("checked")), Wait);

        await StaleClick.ClickAsync(cut, "button.ai-model:nth-child(2)");
        WaitBar(cut, DesktopActions.AiModelText(AiModels.Opus));
        Assert.Equal((true, AiModels.Opus), Settings.ReadAi());
        cut.WaitForAssertion(
            () => Assert.Equal(["false", "true", "false"], cut.FindAll("button.ai-model").Select(b => b.GetAttribute("aria-pressed")!)),
            Wait);

        await StaleClick.InputAsync(cut, "input.ai-key", new ChangeEventArgs { Value = Key });
        await StaleClick.KeyDownAsync(cut, "input.ai-key", new KeyboardEventArgs { Key = "Enter" });
        WaitBar(cut, DesktopActions.AiKeySavedText);
        cut.WaitForAssertion(() => Assert.Equal(SettingsPanel.AiKeyStoredText, cut.Find("p.ai-key-state").TextContent), Wait);
        Assert.Equal([Key], data.ClaudeKey.Writes);
        Assert.False(cut.Find("input.ai-key").HasAttribute("value"));
        Assert.Equal(string.Empty, TypedKey(cut));
        Assert.DoesNotContain(Key, cut.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain(Key, Bar.Markup, StringComparison.Ordinal);

        await StaleClick.ClickAsync(cut, "button.ai-key-remove");
        Assert.Equal(SettingsPanel.AiRemoveQuestion, cut.Find("[role=dialog] .question").TextContent);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");
        Assert.Equal(Key, data.ClaudeKey.Stored);
        await StaleClick.ClickAsync(cut, "button.ai-key-remove");
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        cut.WaitForAssertion(() => Assert.Equal(SettingsPanel.AiNoKeyStoredText, cut.Find("p.ai-key-state").TextContent), Wait);
        Assert.Null(data.ClaudeKey.Stored);
        Assert.DoesNotContain(Key, AllFiles(), StringComparison.Ordinal);
    }

    // AC-3, AC-11: without a key store AI is off and says why, even when settings.json says on.
    [Fact]
    public async Task NoKeyStore_AllDisabled_SaysWhy()
    {
        data.ClaudeKey.IsSupported = false;
        Settings.SaveAiEnabled(true);

        IRenderedComponent<SettingsPanel> cut = Show();

        Assert.False(cut.Find("input.ai-enabled").HasAttribute("checked"));
        Assert.True(cut.Find("input.ai-enabled").HasAttribute("disabled"));
        Assert.True(cut.Find("input.ai-key").HasAttribute("disabled"));
        Assert.True(cut.Find("button.ai-key-save").HasAttribute("disabled"));
        Assert.True(cut.Find("button.ai-test").HasAttribute("disabled"));
        Assert.All(
            cut.FindAll("input.ai-budget, button.ai-budget-save, input.ai-price, button.ai-price-save"),
            e => Assert.True(e.HasAttribute("disabled")));
        Assert.Equal(DesktopText.AiNoKeyStoreText, cut.Find("p.ai-key-state").TextContent);
        Assert.Contains("red", cut.Find("p.ai-key-state").ClassList);
        Assert.Equal(AiRefusal.NoKeyStore, (await data.State!.PrepareAi(AiRequest.WithoutNotes("x", "y", 1)).WaitAsync(Wait)).Refusal);
        Assert.Equal(DesktopText.AiNoKeyStoreText, (await data.Actions!.SetAi(true)).Text);
        Assert.Equal(DesktopText.AiNoKeyStoreText, (await data.Actions.SaveAiKey(Key)).Text);
        Assert.Equal(DesktopText.AiNoKeyStoreText, (await data.Actions.RemoveAiKey(new Confirmation())).Text);
        Assert.Equal(ActionKind.Done, (await data.Actions.SetAi(false)).Kind);
    }

    // An unreadable settings.json or key store is said in red.
    [Fact]
    public void Unreadable_SaysSo()
    {
        Directory.CreateDirectory(data.Root);
        File.WriteAllText(Path.Combine(data.Root, "settings.json"), "not json");
        data.ClaudeKey.ReadThrows = true;

        IRenderedComponent<SettingsPanel> cut = Show();

        Assert.Equal("Can't read settings.json.", cut.Find("p.ai-setting-state.red").TextContent);
        Assert.Equal(DesktopText.AiKeyUnreadableText, cut.Find("p.ai-key-state.red").TextContent);
        Assert.False(cut.Find("input.ai-enabled").HasAttribute("checked"));
    }

    // AC-11: what can't be a key is refused without repeating it, and nothing reaches the store.
    [Theory]
    [InlineData("")]
    [InlineData("two words")]
    [InlineData("kéy")]
    [InlineData(null)]
    public async Task SaveKey_Invalid_RefusedWithoutEcho(string? typed)
    {
        string key = typed ?? new string('x', 257);
        data.CreateState();

        ActionResult result = await data.Actions!.SaveAiKey(key);

        Assert.Equal(ActionKind.Refused, result.Kind);
        Assert.Equal(DesktopActions.AiKeyRefusedText, result.Text);
        Assert.Empty(data.ClaudeKey.Writes);
    }

    // AC-11: a store that refuses writes (the Mac through dotnet) and one that fails each give a fixed text.
    [Fact]
    public async Task SaveAndRemoveKey_StoreFails_FixedText()
    {
        data.CreateState();
        data.ClaudeKey.WriteRefusal = Marker;
        Assert.Equal(DesktopActions.AiSharedHostText, (await data.Actions!.SaveAiKey(Key)).Text);
        Assert.Empty(data.ClaudeKey.Writes);

        data.ClaudeKey.WriteRefusal = null;
        data.ClaudeKey.Throws = true;
        ActionResult saved = await data.Actions.SaveAiKey(Key);
        ActionResult removed = await data.Actions.RemoveAiKey(new Confirmation());

        Assert.Equal((ActionKind.Failed, DesktopActions.AiKeyNotSavedText), (saved.Kind, saved.Text));
        Assert.Equal((ActionKind.Failed, DesktopActions.AiKeyNotRemovedText), (removed.Kind, removed.Text));
    }

    // AC-1, AC-11: no removal and no request without the user's yes.
    [Fact]
    public async Task WithoutConfirmation_Refused()
    {
        FakeHttpHandler http = Reply();
        Arrange(http);
        AiPreview preview = (await data.State!.PrepareAi(AiRequest.WithoutNotes("x", "y", 1)).WaitAsync(Wait)).Preview!;

        Assert.Equal(AiRefusal.NotConfirmed, (await data.Actions!.SendAiRequest(null, preview)).Refusal);
        Assert.Equal(ActionReason.NotConfirmed, (await data.Actions.RemoveAiKey(null)).Reason);

        Assert.Equal(0, http.Requests);
        Assert.Equal(Key, data.ClaudeKey.Stored);
    }

    // AC-5, AC-7, AC-16: the test request is shown first and sent as shown, once; success is said, nothing is logged.
    [Fact]
    public async Task TestRequest_AsksThenSends_Success()
    {
        FakeHttpHandler http = Reply(Marker);
        Arrange(http);
        Settings.SaveAiModel(AiModels.Haiku);
        IRenderedComponent<SettingsPanel> cut = Show();

        await OpenDialog(cut);

        Assert.Equal(0, http.Requests);
        Assert.Equal(AiRequestDialog.QuestionText, cut.Find("[role=dialog] .question").TextContent);
        Assert.Equal("Feature: Test request", cut.Find(".ai-request-feature").TextContent);
        Assert.Equal("Model: Haiku 5.5 (claude-haiku-5-5)", cut.Find(".ai-request-model").TextContent);
        Assert.Equal(AiRequestDialog.NoNotesText, cut.Find(".ai-request-no-notes").TextContent);
        Assert.Equal("Reply with the word OK.", cut.Find(".ai-request-text").TextContent);

        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        WaitBar(cut, SettingsPanel.AiTestDoneText);

        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(1, http.Requests);
        string body = Assert.Single(http.Bodies)!;
        Assert.Contains("Reply with the word OK.", body, StringComparison.Ordinal);
        Assert.Contains("claude-haiku-5-5", body, StringComparison.Ordinal);
        Assert.Matches("\"max_tokens\":\\s*1024\\b", body);
        Assert.False(File.Exists(LogPath));
        Assert.DoesNotContain(Marker, cut.Markup + Bar.Markup + AllFiles(), StringComparison.Ordinal);
    }

    // AC-1, AC-6: Cancel and Esc send nothing and log nothing; the next click asks again.
    [Fact]
    public async Task TestRequest_CancelAndEsc_SendNothing()
    {
        FakeHttpHandler http = Reply();
        Arrange(http);
        IRenderedComponent<SettingsPanel> cut = Show();

        await OpenDialog(cut);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");
        Assert.Empty(cut.FindAll("[role=dialog]"));
        await OpenDialog(cut);
        await StaleClick.KeyDownAsync(cut, "[role=dialog]", new KeyboardEventArgs { Key = "Escape" });
        Assert.Empty(cut.FindAll("[role=dialog]"));

        Assert.Equal(0, http.Requests);
        Assert.False(File.Exists(LogPath));
    }

    // AC-10: with AI off, or without a key, the button says why and no dialog opens.
    [Theory]
    [InlineData(false, true, AiRefusal.Off)]
    [InlineData(true, false, AiRefusal.NoKey)]
    public async Task TestRequest_Refused_SaysWhy(bool on, bool key, object refusal)
    {
        FakeHttpHandler http = Reply();
        Arrange(http);
        Settings.SaveAiEnabled(on);
        data.ClaudeKey.Stored = key ? Key : null;
        IRenderedComponent<SettingsPanel> cut = Show();

        await StaleClick.ClickAsync(cut, "button.ai-test");
        WaitBar(cut, DesktopText.AiRefusalText((AiRefusal)refusal));

        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(0, http.Requests);
        Assert.False(File.Exists(LogPath));
    }

    // AC-5, AC-14, AC-15: a failure shows its fixed text and adds exactly one line of time and reason; no server text,
    // key or request text anywhere.
    [Fact]
    public async Task TestRequest_Fails_FixedTextAndOneLogLine()
    {
        FakeHttpHandler http = new FakeHttpHandler((request, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                RequestMessage = request,
                Content = new StringContent("{\"error\":{\"message\":\"" + Marker + "\"}}", Encoding.UTF8, "application/json"),
            }));
        Arrange(http);
        IRenderedComponent<SettingsPanel> cut = Show();

        await OpenDialog(cut);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        WaitBar(cut, "Claude rejected the API key.");

        Assert.Equal(1, http.Requests);
        string line = Assert.Single(File.ReadAllLines(LogPath));
        Assert.Equal(
            data.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture)
                + " Claude rejected the API key.",
            line);
        string everything = cut.Markup + Bar.Markup + AllFiles();
        Assert.DoesNotContain(Marker, everything, StringComparison.Ordinal);
        Assert.DoesNotContain(Key, everything, StringComparison.Ordinal);
        Assert.DoesNotContain("Reply with", everything, StringComparison.Ordinal);
    }

    // AC-16: while a request runs Settings says so and its button is disabled, but other actions work; the answer ends it.
    [Fact]
    public async Task TestRequest_Running_WaitingLine_OthersWork()
    {
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<HttpResponseMessage> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Arrange(Held(started, answer));
        IRenderedComponent<SettingsPanel> cut = Show();
        await OpenDialog(cut);

        Task click = StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        await started.Task.WaitAsync(Wait);
        cut.WaitForAssertion(() => Assert.Equal(SettingsPanel.AiWaitingText, cut.Find("p.ai-waiting[role=status]").TextContent), Wait);
        Assert.True(cut.Find("button.ai-test").HasAttribute("disabled"));
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(ActionKind.Done, (await data.Actions!.SetAiModel(AiModels.Opus).WaitAsync(Wait)).Kind);

        answer.SetResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(ReplyJson("OK"), Encoding.UTF8, "application/json"),
        });
        await click.WaitAsync(Wait);
        WaitBar(cut, SettingsPanel.AiTestDoneText);
        cut.WaitForAssertion(() => Assert.Equal(string.Empty, cut.Find("p.ai-waiting").TextContent), Wait);
        Assert.False(cut.Find("button.ai-test").HasAttribute("disabled"));
    }

    // AC-5, AC-16: Settings closed while a request runs throws nothing; opened again it shows the request still runs, and
    // the status bar says how it ended.
    [Fact]
    public async Task TestRequest_PanelClosedMeanwhile_ReopenedShowsItRunning()
    {
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<HttpResponseMessage> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Arrange(Held(started, answer));
        IRenderedComponent<SettingsPanel> cut = Show();
        await StaleClick.InputAsync(cut, "input.ai-key", new ChangeEventArgs { Value = "typed-not-saved" });
        await OpenDialog(cut);
        Task click = StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        await started.Task.WaitAsync(Wait);
        Assert.Equal("typed-not-saved", TypedKey(cut));

        cut.Instance.Dispose();
        Assert.Equal(string.Empty, TypedKey(cut));
        IRenderedComponent<SettingsPanel> again = data.Bunit.Render<SettingsPanel>();
        again.WaitForAssertion(() => Assert.Equal(SettingsPanel.AiWaitingText, again.Find("p.ai-waiting").TextContent), Wait);
        Assert.True(again.Find("button.ai-test").HasAttribute("disabled"));

        answer.SetResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        await click.WaitAsync(Wait);

        Assert.Equal(DesktopText.AiFailureText(AiFailure.ServerError), data.StatusBar.Text);
        again.WaitForAssertion(() => Assert.Equal(string.Empty, again.Find("p.ai-waiting").TextContent), Wait);
        Assert.False(again.Find("button.ai-test").HasAttribute("disabled"));
    }

    private static FakeHttpHandler Held(TaskCompletionSource started, TaskCompletionSource<HttpResponseMessage> answer) =>
        new FakeHttpHandler((_, token) =>
        {
            started.TrySetResult();
            return answer.Task.WaitAsync(token);
        });

    // AC-7: the dialog shows the note names as one line each and the text as sent, encoded, in a focusable read-only
    // region; focus starts on Cancel.
    [Fact]
    public async Task Dialog_NotesAndWholeText_FocusOnCancel()
    {
        Arrange(Reply());
        data.WriteNote("Plan", "# Plan\n");
        data.WriteNote("Team", "# Team\n");
        string text = "first <b>line</b>\n  second\n\n" + string.Concat(Enumerable.Repeat("more text\n", 5000));
        AiPrepared prepared = await data.State!
            .PrepareAi(new AiRequest("Summary", text, 100, data.Notes!.List()))
            .WaitAsync(Wait);

        IRenderedComponent<AiRequestDialog> cut = data.Bunit.Render<AiRequestDialog>(
            p => p.Add(c => c.Request, new AskedAiRequest(prepared.Preview!)));

        Assert.Equal(["Plan", "Team"], cut.FindAll(".ai-request-notes li").Select(l => l.TextContent));
        IElement region = cut.Find(".ai-request-text");
        Assert.Equal(text, region.TextContent);
        Assert.Empty(region.Children);
        Assert.Equal("region", region.GetAttribute("role"));
        Assert.Equal("0", region.GetAttribute("tabindex"));
        Assert.NotNull(cut.Find("#" + region.GetAttribute("aria-labelledby")));
        Assert.Equal(["Send", "Cancel"], cut.FindAll("button").Select(b => b.TextContent));
        data.Bunit.JSInterop.VerifyFocusAsyncInvoke().Arguments[0].ShouldBeElementReferenceTo(cut.Find("button.cancel"));
    }

    // AC-7: the text keeps its line breaks and scrolls in its own box, so the buttons below stay visible.
    [Fact]
    public void Css_TextScrollsInItsBox()
    {
        string css = File.ReadAllText(Path.Combine(RepoFiles.Root(), "src", "Context.Desktop", "wwwroot", "app.css"))
            .ReplaceLineEndings("\n");
        string shared = Rule(css, ".dialog .ai-request-notes,\n.dialog .ai-request-text");
        string text = Rule(css, ".dialog .ai-request-text");

        Assert.Contains("overflow: auto;", shared, StringComparison.Ordinal);
        Assert.Contains("max-height: 35vh;", text, StringComparison.Ordinal);
        Assert.Contains("white-space: pre-wrap;", text, StringComparison.Ordinal);
        Assert.Contains("min-height: 0;", text, StringComparison.Ordinal);
        Assert.Contains("max-height: calc(100vh - 16px);", Rule(css, ".dialog:has(> .ai-request)", "*/\n"), StringComparison.Ordinal);
        Assert.Contains("max-height: 12vh;", Rule(css, ".dialog .ai-request-notes"), StringComparison.Ordinal);
    }

    private static string Rule(string css, string selector, string before = "\n\n")
    {
        Match match = Regex.Match(css, "(?<=" + Regex.Escape(before) + ")" + Regex.Escape(selector) + @" \{\n(.*?)\n\}", RegexOptions.Singleline);
        Assert.True(match.Success, selector);
        return match.Groups[1].Value;
    }

    // AC-2: a sealed or #private source is refused with its reason; AC-14: every reason has its own fixed text.
    [Fact]
    public async Task Refusals_HaveTheirOwnTexts()
    {
        Arrange(Reply());
        data.WriteNote("Secret", "#private\n");
        File.WriteAllText(Path.Combine(data.Root, "Sealed.ctxs"), "x");
        AiPrepared secret = await data.State!.PrepareAi(new AiRequest("x", "y", 1, data.Notes!.List())).WaitAsync(Wait);
        AiPrepared sealedNote = await data.State
            .PrepareAi(new AiRequest("x", "y", 1, data.Notes.ListSensitive()))
            .WaitAsync(Wait);

        Assert.Contains("#private note", DesktopText.AiRefusalText(secret.Refusal!.Value), StringComparison.Ordinal);
        Assert.Contains("sensitive note", DesktopText.AiRefusalText(sealedNote.Refusal!.Value), StringComparison.Ordinal);
        string[] texts =
        [
            .. Enum.GetValues<AiRefusal>().Select(r => DesktopText.AiRefusalText(r)),
            .. Enum.GetValues<AiFailure>().Select(DesktopText.AiFailureText),
        ];
        Assert.Equal(texts.Length, texts.Distinct().Count());
    }

    // 1094: every amount in the section, as shown.
    private static string[] Amounts(IRenderedComponent<SettingsPanel> cut, string selector) =>
        [.. cut.FindAll(selector).Select(f => f.GetAttribute("value")!)];

    private string CostPath => Path.Combine(data.Root, AiCosts.FileName);

    private void Spend(decimal cost)
    {
        Directory.CreateDirectory(data.Root);
        AiCostEntry entry = new AiCostEntry(data.UtcNow, "Summary", "claude-opus-5-6", 1, 1, cost, false);
        File.AppendAllText(CostPath, Encoding.UTF8.GetString(entry.ToLine()));
    }

    private void WaitMonth(IRenderedComponent<SettingsPanel> cut, string text) =>
        cut.WaitForAssertion(() => Assert.Equal(text, cut.Find("p.ai-month").TextContent), Wait);

    // 1094 AC-13, AC-14, AC-16: with AI off and nothing stored the section shows $5 and the filled-in prices, between the
    // model and the key, each field labelled, and writes nothing.
    [Fact]
    public void Costs_Off_ShowsDefaults()
    {
        IRenderedComponent<SettingsPanel> cut = Show();

        Assert.False(Settings.ReadAi().Enabled);
        Assert.Equal(["5.00"], Amounts(cut, "input.ai-budget"));
        Assert.Equal("$5.00 of $5.00 left this month.", cut.Find("p.ai-month.grey").TextContent);
        Assert.Equal(["2.00", "10.00", "4.00", "20.00", "0.10", "0.50", "0.50", "2.50"], Amounts(cut, "input.ai-price"));
        Assert.Equal(
            ["Sonnet 5.6", "Opus 5.6", "Haiku 5.5", "Haiku 5.5 over 100,000 input tokens"],
            cut.FindAll(".ai-price-row[role=group]").Select(r => r.GetAttribute("aria-label")));
        Assert.All(cut.FindAll("input.ai-budget, input.ai-price"), f => Assert.NotNull(f.Closest("label")));
        Assert.Equal(
            ["ai-model", "ai-budget", "ai-month", "ai-price", "ai-key"],
            cut.FindAll("button.ai-model, input.ai-budget, p.ai-month, input.ai-price, input.ai-key")
                .Select(e => e.ClassList[0]!).Distinct());
        Assert.False(File.Exists(Path.Combine(data.Root, "settings.json")));
        Assert.False(File.Exists(CostPath));
    }

    // 1094 AC-2: turning AI on stores $5, which the user can change; the line follows. What is no amount stays in the
    // field and is not saved.
    [Fact]
    public async Task Budget_OnStores5_UserChangesIt()
    {
        Spend(0.12m);
        IRenderedComponent<SettingsPanel> cut = Show();
        await StaleClick.ChangeAsync(cut, "input.ai-enabled", new ChangeEventArgs { Value = true });
        WaitBar(cut, DesktopActions.AiOnText);
        Assert.Contains("budget", File.ReadAllText(Path.Combine(data.Root, "settings.json")), StringComparison.Ordinal);
        WaitMonth(cut, "$4.88 of $5.00 left this month.");

        await StaleClick.InputAsync(cut, "input.ai-budget", new ChangeEventArgs { Value = "7,5" });
        await StaleClick.ClickAsync(cut, "button.ai-budget-save");
        WaitBar(cut, "AI budget of this graph: $7.50 a month.");
        WaitMonth(cut, "$7.38 of $7.50 left this month.");
        Assert.Equal(7.5m, Settings.ReadAiCosts().Budget);
        Assert.Equal(["7.50"], Amounts(cut, "input.ai-budget"));

        await StaleClick.InputAsync(cut, "input.ai-budget", new ChangeEventArgs { Value = "10000.01" });
        await StaleClick.KeyDownAsync(cut, "input.ai-budget", new KeyboardEventArgs { Key = "Enter" });
        WaitBar(cut, DesktopActions.AiBudgetRefusedText);
        Assert.Equal(["10000.01"], Amounts(cut, "input.ai-budget"));
        Assert.Equal(7.5m, Settings.ReadAiCosts().Budget);
    }

    // 1094 AC-4, AC-14: Save prices saves all or none, and changes no line of the log.
    [Fact]
    public async Task Prices_AllOrNone_LogStays()
    {
        Spend(1m);
        byte[] log = File.ReadAllBytes(CostPath);
        IRenderedComponent<SettingsPanel> cut = Show();

        await StaleClick.InputAsync(cut, ".ai-price-row:nth-child(1) input.ai-price-input", new ChangeEventArgs { Value = "3" });
        await StaleClick.InputAsync(cut, ".ai-price-row:nth-child(2) input.ai-price-output", new ChangeEventArgs { Value = "0" });
        await StaleClick.ClickAsync(cut, "button.ai-price-save");
        WaitBar(cut, DesktopActions.AiPricesRefusedText);
        Assert.Equal(2m, Settings.ReadAiCosts().Prices!.Rows[0].Input);
        cut.WaitForAssertion(
            () => Assert.Equal("0", Assert.Single(cut.FindAll("input.ai-price[aria-invalid=true]")).GetAttribute("value")),
            Wait);
        Assert.Equal("Filled-in price: 2.00", cut.Find("input.ai-price-input").GetAttribute("title"));

        await StaleClick.InputAsync(cut, ".ai-price-row:nth-child(2) input.ai-price-output", new ChangeEventArgs { Value = "0,1234" });
        await StaleClick.KeyDownAsync(
            cut, ".ai-price-row:nth-child(2) input.ai-price-output", new KeyboardEventArgs { Key = "Enter" });
        WaitBar(cut, DesktopActions.AiPricesSavedText);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("input.ai-price[aria-invalid]")), Wait);

        cut.WaitForAssertion(
            () => Assert.Equal(["3.00", "10.00", "4.00", "0.1234", "0.10", "0.50", "0.50", "2.50"], Amounts(cut, "input.ai-price")), Wait);
        AiPriceList saved = Settings.ReadAiCosts().Prices!;
        Assert.Equal((3m, 0.1234m), (saved.Rows[0].Input, saved.Rows[1].Output));
        Assert.Equal(log, File.ReadAllBytes(CostPath));
    }

    // 1094 AC-1, AC-6: over the budget the status bar names what is left, and no dialog opens.
    [Fact]
    public async Task TestRequest_OverBudget_NamesWhatIsLeft()
    {
        FakeHttpHandler http = Reply();
        Arrange(http);
        Spend(4.995m);
        IRenderedComponent<SettingsPanel> cut = Show();

        await StaleClick.ClickAsync(cut, "button.ai-test");

        WaitBar(
            cut,
            "This request could cost up to $0.02, but only $0.00 of this month's $5.00 AI budget is left. Nothing was sent.");
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(0, http.Requests);
    }

    // 1094 AC-3, AC-16: a test request adds its line and the section shows what is left then.
    [Fact]
    public async Task TestRequest_LogsItsCost_LineFollows()
    {
        Arrange(FakeHttpHandler.Json(ReplyJson("OK").Replace("\"output_tokens\":1", "\"output_tokens\":100000")));
        IRenderedComponent<SettingsPanel> cut = Show();

        await OpenDialog(cut);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        WaitBar(cut, SettingsPanel.AiTestDoneText);
        WaitMonth(cut, "$3.99 of $5.00 left this month.");
        Assert.Contains("\"feature\":\"Test request\"", Assert.Single(File.ReadAllLines(CostPath)), StringComparison.Ordinal);
    }

    // 1094 AC-12, AC-15, AC-16: what stops requests is said in red, an invalid amount's field is empty, and it is refused
    // with the same words.
    [Theory]
    [InlineData("log", "Line 1 of ai-costs.jsonl is damaged. Correct or remove it.")]
    [InlineData("budget", "The stored AI budget is not valid. Save it again in Settings.")]
    [InlineData("prices", "A stored AI price is not valid. Save the prices again in Settings.")]
    public async Task Costs_Problem_InRed(string problem, string text)
    {
        Arrange(Reply());
        string settings = Path.Combine(data.Root, "settings.json");
        if (problem == "log")
        {
            File.WriteAllText(CostPath, "x\n");
        }
        else
        {
            string stored = problem == "budget" ? "-1" : "{\"claude-opus-5-6\":{\"input\":0}}";
            File.WriteAllText(settings, "{\"ai\":{\"enabled\":true,\"" + problem + "\":" + stored + "}}");
        }

        IRenderedComponent<SettingsPanel> cut = Show();

        Assert.Equal(text, cut.Find("p.ai-month.red").TextContent);
        Assert.Equal(problem == "budget" ? "" : "5.00", cut.Find("input.ai-budget").GetAttribute("value"));
        Assert.Equal(problem == "prices" ? "" : "4.00", cut.FindAll("input.ai-price")[2].GetAttribute("value"));
        await StaleClick.ClickAsync(cut, "button.ai-test");
        WaitBar(cut, text + " Nothing was sent.");
    }

    // 1094 AC-1, AC-5, AC-10, AC-12: the texts about costs, the cost rounded up and what is left down, never below $0.
    [Fact]
    public void CostTexts()
    {
        Assert.Equal(
            "This request could cost up to $0.41, but only $0.12 of this month's $5.00 AI budget is left. Nothing was sent.",
            DesktopText.AiRefusalText(AiRefusal.OverBudget, new AiCostDetail(0.400001m, 0.129999m, 5m)));
        Assert.Contains(
            "only $0.00 of", DesktopText.AiRefusalText(AiRefusal.OverBudget, new AiCostDetail(1m, -3m, 5m)), StringComparison.Ordinal);
        Assert.Equal(
            "Another AI request of this graph is still running. Nothing was sent.", DesktopText.AiRefusalText(AiRefusal.Running));
        Assert.Equal(
            "Line 12 of ai-costs.jsonl is damaged. Correct or remove it. Nothing was sent.",
            DesktopText.AiRefusalText(AiRefusal.CostLogDamaged, new AiCostDetail(12)));
        Assert.Contains(AiCosts.FileName, DesktopText.AiRefusalText(AiRefusal.CostLogUnusable), StringComparison.Ordinal);
        Assert.Contains(AiCosts.LockFileName, DesktopText.AiRefusalText(AiRefusal.CostLockUnusable), StringComparison.Ordinal);
    }

    // docs/ai.md says what the section and the log do, by the names the app uses.
    [Fact]
    public void Docs_NameTheSettingAndTheLog()
    {
        string doc = File.ReadAllText(Path.Combine(RepoFiles.Root(), "docs", "ai.md"));

        Assert.All(
            new[]
            {
                SettingsPanel.AiLabel, AiLog.FileName, AiCosts.FileName, AiCosts.LockFileName, "Send test request",
                "ANTHROPIC_CUSTOM_HEADERS", "30-day",
            },
            t => Assert.Contains(t, doc, StringComparison.Ordinal));
        Assert.All(AiModels.All, m => Assert.Contains(m.Id, doc, StringComparison.Ordinal));
    }
}
