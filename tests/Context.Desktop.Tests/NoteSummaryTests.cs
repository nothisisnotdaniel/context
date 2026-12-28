using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace Context.Tests;

/// <summary>
/// Job 1096 (page side): Summarize shows the preview of its AI request, then the summary, which Insert hands to the note's
/// editor and Copy to the clipboard. Every reply is canned; no request leaves the test.
/// </summary>
public sealed class NoteSummaryTests : IDisposable
{
    private const string Text = "# Plan\n\nWir liefern am Montag. Anna ruft Bob an.\n";
    private const string Reply = "Es geht um die Lieferung. Sie ist am Montag.\n\n### Entscheidungen\n- Lieferung am Montag\n\n"
        + "### Nächste Schritte\n- Anna ruft Bob an";

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);
    private static readonly string[] BackgroundPanels = [".links-panel", ".person-panel", ".item-panel", ".history-panel"];

    private readonly DesktopFixture data = new();
    private EditorJs js = null!;

    public void Dispose() => data.Dispose();

    // AC-1, AC-5: the preview names the note and shows the text that is then sent; the reply shows with its own labels.
    // The dialog is read-only and starts on Close.
    [Fact]
    public async Task Summarize_PreviewThenSummary()
    {
        FakeHttpHandler http = Answer(Reply);
        IRenderedComponent<Main> cut = await OpenPlan(http);

        await Ask(cut);
        Assert.Equal("Feature: Note summary", cut.Find(".ai-request-feature").TextContent);
        Assert.Equal(["Plan"], cut.FindAll(".ai-request-notes li").Select(l => l.TextContent));
        string shown = cut.Find(".ai-request-text").TextContent;
        Assert.Equal(Lf(AiSummary.Instructions) + "\n\n" + Text, shown);
        Assert.Equal(0, http.Requests);

        await Send(cut);
        WaitSummary(cut);

        Assert.Equal(1, http.Requests);
        using JsonDocument body = JsonDocument.Parse(http.Bodies[0]!);
        Assert.Contains(JsonSerializer.Serialize(shown, Relaxed), JsonSerializer.Serialize(body.RootElement, Relaxed), StringComparison.Ordinal);
        Assert.Equal(AiSummary.MaxReplyTokens, body.RootElement.GetProperty("max_tokens").GetInt32());
        Assert.Equal(SummaryDialog.ReadyText, cut.Find("[role=dialog] [role=status]").TextContent);
        Assert.Equal("Summary of Plan", cut.Find("#summary-title").TextContent);
        Assert.Equal("Es geht um die Lieferung. Sie ist am Montag.", cut.Find(".ai-summary-lines").TextContent);
        Assert.Equal(["Entscheidungen", "Nächste Schritte"], cut.FindAll(".ai-summary-label").Select(l => l.TextContent));
        Assert.Equal(["Lieferung am Montag", "Anna ruft Bob an"], cut.FindAll(".ai-summary-text li").Select(l => l.TextContent));
        Assert.Equal(["Insert", "Copy", "Close"], cut.FindAll("[role=dialog] button").Select(b => b.TextContent));
        Assert.Empty(cut.FindAll("[role=dialog] input, [role=dialog] textarea, [role=dialog] [contenteditable]"));
        AssertNothingWritten();
    }

    // AC-2, AC-7: Insert hands both forms of the section, with today's date, to the note's editor once and closes the
    // dialog; it writes no file itself.
    [Fact]
    public async Task Insert_AppendsInTheEditor()
    {
        IRenderedComponent<Main> cut = await OpenPlan(Answer(Reply));
        await AskAndSend(cut);

        await StaleClick.ClickAsync(cut, "[role=dialog] button.insert");

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[role=dialog]")), Wait);
        Assert.Equal(AiSummary.Read(Reply)!.SectionJson(DesktopFixture.Today), Assert.Single(js.Summaries()));
        Assert.Contains("*Written by Claude on 2026-10-29*", js.Summaries()[0], StringComparison.Ordinal);
        Assert.Empty(js.Calls("ContextEditor.copyToClipboard"));
        Assert.Equal(Text, File.ReadAllText(PlanPath));
    }

    // AC-3: a second Summarize and Insert is a second append.
    [Fact]
    public async Task Insert_Twice_AppendsTwice()
    {
        IRenderedComponent<Main> cut = await OpenPlan(Answer(Reply));
        for (int i = 1; i <= 2; i++)
        {
            await AskAndSend(cut);
            await StaleClick.ClickAsync(cut, "[role=dialog] button.insert");
            cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[role=dialog]")), Wait);
            Assert.Equal(i, js.Summaries().Count);
        }
    }

    // An Insert the editor could not do says so, not to open the note that is open; the dialog and Copy stay.
    [Fact]
    public async Task Insert_Fails_SaysSo_DialogStays()
    {
        IRenderedComponent<Main> cut = await OpenPlan(Answer(Reply));
        data.Bunit.JSInterop.Setup<bool>("ContextEditor.appendSummary", _ => true).SetResult(false);
        await AskAndSend(cut);

        await StaleClick.ClickAsync(cut, "[role=dialog] button.insert");

        cut.WaitForAssertion(
            () => Assert.Equal(Main.SummaryNotInsertedText, cut.Find("[role=dialog] .ai-summary-problem").TextContent), Wait);
        Assert.Single(cut.FindAll("[role=dialog] button.copy"));
        Assert.Equal(Text, File.ReadAllText(PlanPath));
    }

    // AC-2, AC-10: Copy puts the plain text on the clipboard, says so and leaves the dialog open.
    [Fact]
    public async Task Copy_TextOnTheClipboard_DialogStays()
    {
        IRenderedComponent<Main> cut = await OpenPlan(Answer(Reply));
        await AskAndSend(cut);

        await StaleClick.ClickAsync(cut, "[role=dialog] button.copy");

        WaitStatus(cut, "Copied the summary.", "accent");
        Assert.Equal(
            "Es geht um die Lieferung. Sie ist am Montag.\n\nEntscheidungen\n\n- Lieferung am Montag\n\nNächste Schritte\n\n- Anna ruft Bob an",
            Assert.Single(js.Calls("ContextEditor.copyToClipboard")).Arguments[0]);
        Assert.Single(cut.FindAll("[role=dialog] .ai-summary-text"));
        Assert.Empty(js.Summaries());
        Assert.Equal(Text, File.ReadAllText(PlanPath));
    }

    [Fact]
    public async Task Copy_Fails_RedStatus_DialogStays()
    {
        IRenderedComponent<Main> cut = await OpenPlan(Answer(Reply));
        data.Bunit.JSInterop.Setup<string>("ContextEditor.copyToClipboard", _ => true).SetResult("Can't copy");
        await AskAndSend(cut);

        await StaleClick.ClickAsync(cut, "[role=dialog] button.copy");

        WaitStatus(cut, "Can't copy the summary.", "red");
        Assert.Single(cut.FindAll("[role=dialog] .ai-summary-text"));
    }

    // AC-2, AC-11: Close and Esc change nothing; Cancel in the preview sends nothing.
    [Theory]
    [InlineData("close")]
    [InlineData("esc")]
    [InlineData("cancel")]
    public async Task Closing_ChangesNothing(string how)
    {
        FakeHttpHandler http = Answer(Reply);
        IRenderedComponent<Main> cut = await OpenPlan(http);
        await Ask(cut);
        if (how == "cancel")
        {
            await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");
        }
        else
        {
            await Send(cut);
            WaitSummary(cut);
            if (how == "esc")
            {
                await StaleClick.KeyDownAsync(cut, "[role=dialog]", new KeyboardEventArgs { Key = "Escape" });
            }
            else
            {
                await StaleClick.ClickAsync(cut, "[role=dialog] button.close");
            }
        }

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[role=dialog]")), Wait);
        Assert.Equal(how == "cancel" ? 0 : 1, http.Requests);
        Assert.Equal(string.Empty, cut.Find(".main-status").TextContent);
        AssertNothingWritten();
    }

    // AC-4: each reason shows in red in the status bar; nothing is sent and the note stays as it is.
    [Theory]
    [InlineData("private", "The text contains #private. Nothing was sent.")]
    [InlineData("under-private", "A #private note, or a page under one, is never sent to AI. Nothing was sent.")]
    [InlineData("off", "AI is off in this graph. Turn it on in Settings.")]
    [InlineData("budget", "of this month's $5.00 AI budget is left. Nothing was sent.")]
    [InlineData("title-only", "There is no text to send.")]
    public async Task Refused_ShowsWhy_SendsNothing(string why, string reason)
    {
        FakeHttpHandler http = Answer(Reply);
        string name = why == "under-private" ? "Secret/Plan" : "Plan";
        string text = why switch
        {
            "private" => "# Plan\n\n#private\n\nHello\n",
            "title-only" => "# Plan\n",
            _ => Text,
        };
        data.WriteNote("Secret", "#private\n");
        Directory.CreateDirectory(Path.Combine(data.Root, "Secret"));
        IRenderedComponent<Main> cut = await OpenPlan(http, name, text, on: why != "off");
        if (why == "budget")
        {
            AiCostEntry spent = new AiCostEntry(data.UtcNow, "Note summary", "claude-opus-5-6", 1, 1, 4.999m, false);
            File.AppendAllText(Path.Combine(data.Root, AiCosts.FileName), Encoding.UTF8.GetString(spent.ToLine()));
        }

        await MainTests.ChooseAsync(cut, "summarize");

        WaitStatusEnd(cut, reason);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(0, http.Requests);
        Assert.Empty(js.Summaries());
        Assert.Equal(text, File.ReadAllText(Path.Combine(data.Root, name.Replace('/', Path.DirectorySeparatorChar) + ".md")));
    }

    // AC-4, AC-5: a sensitive note is refused by its source, and its text is never read from the editor for it.
    [Fact]
    public async Task Sensitive_Refused_TextNeverRead()
    {
        FakeHttpHandler http = Answer(Reply);
        data.Keys = FakeKeyStore.Ready();
        Arrange(http, on: true);
        data.WriteSensitive("Plan", "# Plan\n\nSecret-1096\n");
        byte[] before = File.ReadAllBytes(Path.Combine(data.Root, "Plan.ctxs"));
        js = new EditorJs(data.Bunit, markdown: "# Plan\n\nSecret-1096\n");
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, "Plan");
        int reads = js.Calls("ContextEditor.getMarkdown").Count;

        await MainTests.ChooseAsync(cut, "summarize");

        WaitStatus(cut, "A sensitive note is never sent to AI. Nothing was sent.", "red");
        Assert.Equal(reads, js.Calls("ContextEditor.getMarkdown").Count);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(0, http.Requests);
        Assert.Empty(js.Summaries());
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(data.Root, "Plan.ctxs")));
    }

    // AC-4, AC-6: a failed request, or a reply that is no summary, closes the dialog and says why in red.
    [Theory]
    [InlineData(true, "Claude has a problem or is overloaded. Try again later.")]
    [InlineData(false, Main.SummaryUnreadableText)]
    public async Task Failed_ShowsWhy(bool http500, string reason)
    {
        FakeHttpHandler http = http500 ? FakeHttpHandler.Status(HttpStatusCode.InternalServerError) : Answer("### Decisions\n- a");
        IRenderedComponent<Main> cut = await OpenPlan(http);

        await Ask(cut);
        await Send(cut);

        WaitStatus(cut, reason, "red");
        Assert.Empty(cut.FindAll("[role=dialog]"));
        AssertNothingWritten();
    }

    // AC-5: the request holds the editor's text, not the file's, and a summary that is already there.
    [Fact]
    public async Task UnsavedText_IsWhatIsSent()
    {
        const string Unsaved = "# Plan\n\nNoch nicht gespeichert.\n\n## Summary\n\nAlt.\n";
        IRenderedComponent<Main> cut = await OpenPlan(Answer(Reply));
        js.Edit(Unsaved);

        await Ask(cut);

        Assert.EndsWith("\n\n" + Unsaved, cut.Find(".ai-request-text").TextContent, StringComparison.Ordinal);
        AssertNothingWritten();
    }

    // AC-11: while Claude writes there is only Close, with the focus; closing drops the reply when it arrives.
    [Fact]
    public async Task CloseWhileWriting_DropsTheReply()
    {
        TaskCompletionSource<string> held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IRenderedComponent<Main> cut = await OpenPlan(Held(held));
        await Ask(cut);
        Task click = Send(cut);
        cut.WaitForAssertion(
            () => Assert.Equal(SummaryDialog.WritingText, cut.Find("[role=dialog] .ai-summary-writing").TextContent), Wait);
        Assert.Equal("Close", Assert.Single(cut.FindAll("[role=dialog] button")).TextContent);
        string close = ElementRefs.Id<SummaryDialog, Main>(cut, "closeButton");
        cut.WaitForAssertion(
            () => Assert.Contains(
                data.JsCalls("Blazor._internal.domWrapper.focus"), i => i.Arguments[0] is ElementReference r && r.Id == close),
            Wait);

        await StaleClick.ClickAsync(cut, "[role=dialog] button.close");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[role=dialog]")), Wait);
        held.SetResult(ReplyJson(Reply));
        await click.WaitAsync(Wait);
        await cut.Instance.SummarySend.WaitAsync(Wait);

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[role=dialog]")), Wait);
        Assert.Equal(string.Empty, cut.Find(".main-status").TextContent);
        AssertNothingWritten();
    }

    // AC-11: the same when the window is gone before the reply: nothing throws.
    [Fact]
    public async Task WindowGoneWhileWriting_NothingHappens()
    {
        TaskCompletionSource<string> held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IRenderedComponent<Main> cut = await OpenPlan(Held(held));
        await Ask(cut);
        Task click = Send(cut);
        cut.WaitForElement("[role=dialog] .ai-summary-writing", Wait);
        Task sent = cut.Instance.SummarySend;

        await data.Bunit.DisposeComponentsAsync();
        held.SetResult(ReplyJson(Reply));
        await click.WaitAsync(Wait);
        await sent.WaitAsync(Wait);

        AssertNothingWritten();
    }

    // AC-11: with another note open by the time the reply is there, Insert changes nothing and says which note to open;
    // Copy still works.
    [Fact]
    public async Task OtherNoteOpen_InsertSaysWhichToOpen()
    {
        data.WriteNote("Other", "other\n");
        data.WriteRecent("Other");
        TaskCompletionSource<string> held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IRenderedComponent<Main> cut = await OpenPlan(Held(held));
        await Ask(cut);
        Task click = Send(cut);
        cut.WaitForElement("[role=dialog] .ai-summary-writing", Wait);
        await StaleClick.ClickAsync(cut, "li.note button.name[title='Other']");
        cut.WaitForAssertion(() => Assert.Equal("Other", js.MountedName()), Wait);
        await Settled(cut);
        held.SetResult(ReplyJson(Reply));
        await click.WaitAsync(Wait);
        WaitSummary(cut);

        await StaleClick.ClickAsync(cut, "[role=dialog] button.insert");

        cut.WaitForAssertion(
            () => Assert.Equal("Open Plan to insert the summary.", cut.Find("[role=dialog] .ai-summary-problem").TextContent), Wait);
        AssertNothingWritten();
        await StaleClick.ClickAsync(cut, "[role=dialog] button.copy");
        WaitStatus(cut, "Copied the summary.", "accent");
    }

    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private string PlanPath => Path.Combine(data.Root, "Plan.md");

    private static string Lf(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string ReplyJson(string text) =>
        "{\"id\":\"msg_1\",\"type\":\"message\",\"role\":\"assistant\",\"model\":\"claude-sonnet-5-6\",\"content\":["
        + "{\"type\":\"text\",\"text\":" + JsonSerializer.Serialize(text) + ",\"citations\":null}],\"stop_reason\":\"end_turn\","
        + "\"stop_sequence\":null,\"usage\":{\"input_tokens\":1,\"output_tokens\":1}}";

    private static FakeHttpHandler Answer(string reply) => FakeHttpHandler.Json(ReplyJson(reply));

    // Answers only once the test hands over the reply.
    private static FakeHttpHandler Held(TaskCompletionSource<string> reply) => new(
        async (request, token) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(await reply.Task.WaitAsync(token), Encoding.UTF8, "application/json"),
            RequestMessage = request,
        });

    private void Arrange(HttpMessageHandler http, bool on)
    {
        data.AiHttp = http;
        data.ClaudeKey.Stored = "sk-ant-test-keyTok8b2f6c";
        new SettingsStore(data.Root).SaveAiEnabled(on);
        data.CreateState();
    }

    private async Task<IRenderedComponent<Main>> OpenPlan(
        HttpMessageHandler http, string name = "Plan", string text = Text, bool on = true)
    {
        data.WriteNote(name, text);
        Arrange(http, on);
        js = new EditorJs(data.Bunit, markdown: text);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, name);
        return cut;
    }

    private async Task Open(IRenderedComponent<Main> cut, string name)
    {
        int mounts = js.Calls("ContextEditor.mount").Count;
        await NoteOpener.OpenAsync(cut, name);
        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        await Settled(cut);
    }

    // The editor is ready and every panel that loads behind Task.Run is in.
    private static Task Settled(IRenderedComponent<Main> cut)
    {
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".links-panel")), Wait);
        foreach (string panel in BackgroundPanels)
        {
            cut.WaitForAssertion(
                () => Assert.All(cut.FindAll(panel), p => Assert.DoesNotContain("Loading…", p.TextContent, StringComparison.Ordinal)),
                Wait);
        }

        cut.WaitForAssertion(() => Assert.All(cut.FindAll(".sources-panel"), p => Assert.False(p.HasAttribute("aria-busy"))), Wait);
        return Task.CompletedTask;
    }

    // More actions > Summarize, until the preview shows.
    private static async Task Ask(IRenderedComponent<Main> cut)
    {
        await MainTests.ChooseAsync(cut, "summarize");
        cut.WaitForElement("[role=dialog] .ai-request", Wait);
    }

    // The click ends only with the reply, so a test that holds the reply awaits it later.
    private static Task Send(IRenderedComponent<Main> cut) => StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

    private static void WaitSummary(IRenderedComponent<Main> cut) => cut.WaitForElement("[role=dialog] .ai-summary-text", Wait);

    private static async Task AskAndSend(IRenderedComponent<Main> cut)
    {
        await Ask(cut);
        await Send(cut);
        WaitSummary(cut);
    }

    private static void WaitStatus(IRenderedComponent<Main> cut, string text, string kind)
    {
        cut.WaitForAssertion(() => Assert.Equal(text, cut.Find(".main-status").TextContent), Wait);
        Assert.Contains(kind, cut.Find(".main-status").ClassList);
    }

    private static void WaitStatusEnd(IRenderedComponent<Main> cut, string end)
    {
        cut.WaitForAssertion(() => Assert.EndsWith(end, cut.Find(".main-status").TextContent, StringComparison.Ordinal), Wait);
        Assert.Contains("red", cut.Find(".main-status").ClassList);
    }

    // The note's file is as it was, and nothing went into the editor.
    private void AssertNothingWritten()
    {
        Assert.Equal(Text, File.ReadAllText(PlanPath));
        Assert.Empty(js.Summaries());
    }
}
