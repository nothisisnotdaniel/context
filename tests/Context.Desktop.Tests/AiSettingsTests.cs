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
            .. Enum.GetValues<AiRefusal>().Select(DesktopText.AiRefusalText),
            .. Enum.GetValues<AiFailure>().Select(DesktopText.AiFailureText),
        ];
        Assert.Equal(texts.Length, texts.Distinct().Count());
    }

    // docs/ai.md says what the section and the log do, by the names the app uses.
    [Fact]
    public void Docs_NameTheSettingAndTheLog()
    {
        string doc = File.ReadAllText(Path.Combine(RepoFiles.Root(), "docs", "ai.md"));

        Assert.All(
            new[] { SettingsPanel.AiLabel, AiLog.FileName, "Send test request", "ANTHROPIC_CUSTOM_HEADERS", "30-day" },
            t => Assert.Contains(t, doc, StringComparison.Ordinal));
        Assert.All(AiModels.All, m => Assert.Contains(m.Id, doc, StringComparison.Ordinal));
    }
}
