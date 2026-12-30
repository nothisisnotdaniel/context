using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace Context.Tests;

/// <summary>
/// Job 1116 (page side): a pick in the rewrite popup shows the preview of its AI request, then the original beside the
/// rewrite, which Accept hands to the note's editor. Every reply is canned; no request leaves the test.
/// </summary>
public sealed class NoteRewriteTests : IDisposable
{
    private const string Text = "# Plan\n\nWir liefern am Montag.\n\nAnna ruft Bob an.\n";
    private const string Passage = "Wir liefern am **Montag**.";
    private const string Unselected = "Anna ruft Bob an.";
    private const string Reply = "Montag wird geliefert.";

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);
    private static readonly string[] BackgroundPanels = [".links-panel", ".person-panel", ".item-panel", ".history-panel"];

    private readonly DesktopFixture data = new();
    private EditorJs js = null!;

    public void Dispose() => data.Dispose();

    // AC-4, AC-5, AC-10, AC-11: the preview shows the text that is then sent, once, and it holds nothing of the note but
    // the selection. Then the original beside the rewrite, read-only, with Accept only now.
    [Theory]
    [InlineData("clearer", "Rewrite: clearer")]
    [InlineData("shorter", "Rewrite: shorter")]
    [InlineData("formal", "Rewrite: more formal")]
    public async Task Pick_PreviewThenSideBySide(string kind, string title)
    {
        FakeHttpHandler http = Answer(Reply);
        IRenderedComponent<Main> cut = await OpenPlan(http);

        await Ask(cut, kind);
        Assert.Equal("Feature: Rewrite", cut.Find(".ai-request-feature").TextContent);
        Assert.Equal(["Plan"], cut.FindAll(".ai-request-notes li").Select(l => l.TextContent));
        string shown = cut.Find(".ai-request-text").TextContent;
        Assert.Equal(AiRewrite.Instructions(AiRewrite.KindOf(kind)!.Value) + "\n\n" + Passage, shown);
        Assert.Equal(0, http.Requests);

        await Send(cut);
        WaitRewrite(cut);

        Assert.Equal(1, http.Requests);
        using JsonDocument body = JsonDocument.Parse(http.Bodies[0]!);
        Assert.Equal(AiRewrite.MaxReplyTokens, body.RootElement.GetProperty("max_tokens").GetInt32());
        string[] sent = Strings(body.RootElement).ToArray();
        Assert.Contains(shown, sent);
        Assert.DoesNotContain(sent, s => s.Contains(Unselected, StringComparison.Ordinal) || s.Contains("Plan", StringComparison.Ordinal));

        Assert.Equal(title, cut.Find("#rewrite-title").TextContent);
        Assert.Equal(RewriteDialog.ReadyText, cut.Find("[role=dialog] [role=status]").TextContent);
        Assert.Equal(Passage, cut.Find(".ai-rewrite-text.original").TextContent);
        Assert.Equal(Reply, cut.Find(".ai-rewrite-text.result").TextContent);
        Assert.Equal(["Original", "Rewrite"], cut.FindAll(".ai-rewrite-text").Select(
            t => cut.Find("#" + t.GetAttribute("aria-labelledby")).TextContent));
        Assert.All(cut.FindAll(".ai-rewrite-text"), t => Assert.Equal(("region", "0"), (t.GetAttribute("role"), t.GetAttribute("tabindex"))));
        Assert.Equal(["Accept", "Cancel"], cut.FindAll("[role=dialog] button").Select(b => b.TextContent));
        Assert.Empty(cut.FindAll("[role=dialog] input, [role=dialog] textarea, [role=dialog] [contenteditable]"));
        AssertNothingReplaced();
    }

    // AC-11: both texts are shown as text, whatever they hold.
    [Fact]
    public async Task Texts_AreEncoded()
    {
        IRenderedComponent<Main> cut = await OpenPlan(Answer("<b>x</b> <img src=x>"));
        js.Passage("<i>y</i>");
        await AskAndSend(cut);

        Assert.Equal("<i>y</i>", cut.Find(".ai-rewrite-text.original").TextContent);
        Assert.Equal("<b>x</b> <img src=x>", cut.Find(".ai-rewrite-text.result").TextContent);
        Assert.Empty(cut.FindAll(".ai-rewrite-text *"));
    }

    // AC-12, AC-14: Accept hands the passage and the cleaned rewrite to the editor once, closes the dialog and gives the
    // focus back to the text. It writes no file itself.
    [Fact]
    public async Task Accept_ReplacesInTheEditor()
    {
        IRenderedComponent<Main> cut = await OpenPlan(Answer("- LATER " + Reply + " #private\u0007\n"));
        await AskAndSend(cut);
        string shown = cut.Find(".ai-rewrite-text.result").TextContent;
        Assert.Equal(AiRewrite.Read("- LATER " + Reply + " #private\u0007\n", Passage), shown);
        Assert.StartsWith("- " + Reply + " private", shown, StringComparison.Ordinal);
        int focused = Focused();

        await StaleClick.ClickAsync(cut, "[role=dialog] button.accept");

        WaitClosed(cut);
        Assert.Equal((Passage, shown), Assert.Single(js.Replacements()));
        await cut.InvokeAsync(() => { });
        Assert.True(Focused() > focused);
        Assert.Equal(Text, File.ReadAllText(PlanPath));
    }

    // AC-13: the editor refuses: the dialog stays and says why.
    [Fact]
    public async Task Accept_Refused_SaysWhy()
    {
        IRenderedComponent<Main> cut = await OpenPlan(Answer(Reply));
        data.Bunit.JSInterop.Setup<bool>("ContextEditor.replaceSelection", _ => true).SetResult(false);
        await AskAndSend(cut);

        await StaleClick.ClickAsync(cut, "[role=dialog] button.accept");

        cut.WaitForAssertion(() => Assert.Equal(Main.RewriteNotReplacedText, cut.Find("[role=dialog] [role=alert]").TextContent), Wait);
        Assert.Equal(Reply, cut.Find(".ai-rewrite-text.result").TextContent);
        Assert.Equal(Text, File.ReadAllText(PlanPath));
    }

    // AC-13: with another note open by then, Accept changes nothing and says so.
    [Fact]
    public async Task Accept_OtherNoteOpen_SaysSo()
    {
        data.WriteNote("Other", "other\n");
        data.WriteRecent("Other");
        TaskCompletionSource<string> held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IRenderedComponent<Main> cut = await OpenPlan(Held(held));
        await Ask(cut);
        Task click = Send(cut);
        cut.WaitForElement("[role=dialog] .ai-rewrite-writing", Wait);
        await StaleClick.ClickAsync(cut, "li.note button.name[title='Other']");
        cut.WaitForAssertion(() => Assert.Equal("Other", js.MountedName()), Wait);
        Settled(cut);
        held.SetResult(ReplyJson(Reply));
        await click.WaitAsync(Wait);
        WaitRewrite(cut);

        await StaleClick.ClickAsync(cut, "[role=dialog] button.accept");

        cut.WaitForAssertion(
            () => Assert.Equal(
                "Plan is no longer the open note, so nothing was replaced. To keep the rewrite, copy it from here.",
                cut.Find("[role=dialog] [role=alert]").TextContent),
            Wait);
        AssertNothingReplaced();
    }

    // AC-11: Cancel and Esc, in the preview and with the rewrite there, change nothing; the editor has the focus again.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Cancel_ChangesNothing(bool sent, bool esc)
    {
        FakeHttpHandler http = Answer(Reply);
        IRenderedComponent<Main> cut = await OpenPlan(http);
        await Ask(cut);
        if (sent)
        {
            await Send(cut);
            WaitRewrite(cut);
        }

        int focused = Focused();
        await CancelDialog(cut, esc);

        WaitClosed(cut);
        await cut.InvokeAsync(() => { });
        Assert.True(Focused() > focused);
        Assert.Equal(sent ? 1 : 0, http.Requests);
        Assert.Equal(string.Empty, cut.Find(".main-status").TextContent);
        AssertNothingReplaced();
    }

    // AC-10, AC-11: while Claude writes there is only Cancel, with the focus; the reply that comes later is dropped.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelWhileWriting_DropsTheReply(bool esc)
    {
        TaskCompletionSource<string> held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IRenderedComponent<Main> cut = await OpenPlan(Held(held));
        await Ask(cut);
        Task click = Send(cut);
        cut.WaitForAssertion(
            () => Assert.Equal(RewriteDialog.WritingText, cut.Find("[role=dialog] .ai-rewrite-writing").TextContent), Wait);
        Assert.Equal("Cancel", Assert.Single(cut.FindAll("[role=dialog] button")).TextContent);
        Assert.Empty(cut.FindAll(".ai-rewrite-text.result"));
        string cancel = ElementRefs.Id<RewriteDialog, Main>(cut, "cancelButton");
        cut.WaitForAssertion(
            () => Assert.Contains(
                data.JsCalls("Blazor._internal.domWrapper.focus"), i => i.Arguments[0] is ElementReference r && r.Id == cancel),
            Wait);

        await CancelDialog(cut, esc);
        WaitClosed(cut);
        held.SetResult(ReplyJson(Reply));
        await click.WaitAsync(Wait);
        await cut.Instance.RewriteSend.WaitAsync(Wait);

        WaitClosed(cut);
        Assert.Equal(string.Empty, cut.Find(".main-status").TextContent);
        AssertNothingReplaced();
    }

    // AC-11: the same when the window is gone before the reply: nothing throws.
    [Fact]
    public async Task WindowGoneWhileWriting_NothingHappens()
    {
        TaskCompletionSource<string> held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IRenderedComponent<Main> cut = await OpenPlan(Held(held));
        await Ask(cut);
        Task click = Send(cut);
        cut.WaitForElement("[role=dialog] .ai-rewrite-writing", Wait);
        Task sent = cut.Instance.RewriteSend;

        await data.Bunit.DisposeComponentsAsync();
        held.SetResult(ReplyJson(Reply));
        await click.WaitAsync(Wait);
        await sent.WaitAsync(Wait);

        AssertNothingReplaced();
    }

    // AC-14: a failed request, or a reply with nothing in it, closes the dialog and says why in red.
    [Theory]
    [InlineData(true, "Claude has a problem or is overloaded. Try again later.")]
    [InlineData(false, Main.RewriteUnreadableText)]
    public async Task Failed_ShowsWhy(bool http500, string reason)
    {
        FakeHttpHandler http = http500 ? FakeHttpHandler.Status(HttpStatusCode.InternalServerError) : Answer(" \n- \n");
        IRenderedComponent<Main> cut = await OpenPlan(http);
        await Ask(cut);

        await Send(cut);

        WaitStatus(cut, reason);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        AssertNothingReplaced();
    }

    // AC-6, AC-7, AC-9: each reason shows in red in the status bar, with no preview and nothing sent.
    [Theory]
    [InlineData("private-passage", "The text contains #private. Nothing was sent.")]
    [InlineData("private-elsewhere", "A #private note, or a page under one, is never sent to AI. Nothing was sent.")]
    [InlineData("private-unsaved", "A #private note, or a page under one, is never sent to AI. Nothing was sent.")]
    [InlineData("under-private", "A #private note, or a page under one, is never sent to AI. Nothing was sent.")]
    [InlineData("off", "AI is off in this graph. Turn it on in Settings.")]
    [InlineData("budget", "of this month's $5.00 AI budget is left. Nothing was sent.")]
    [InlineData("too-long", Main.RewriteTooLongText)]
    [InlineData("nothing", Main.RewriteNoSelectionText)]
    public async Task Refused_ShowsWhy_SendsNothing(string why, string reason)
    {
        FakeHttpHandler http = Answer(Reply);
        data.WriteNote("Secret", "#private\n");
        Directory.CreateDirectory(Path.Combine(data.Root, "Secret"));
        IRenderedComponent<Main> cut = await OpenPlan(
            http, why == "under-private" ? "Secret/Plan" : "Plan", why == "private-elsewhere" ? Text + "\n#private\n" : Text, on: why != "off");
        js.Passage(why switch
        {
            "private-passage" => Passage + " #private",
            "too-long" => new string('x', AiRewrite.MaxPassageLength + 1),
            "nothing" => string.Empty,
            _ => Passage,
        });
        if (why == "private-unsaved")
        {
            js.Edit(Text + "\n#private\n");
        }
        else if (why == "budget")
        {
            AiCostEntry spent = new AiCostEntry(data.UtcNow, "Rewrite", "claude-opus-5-6", 1, 1, 4.999m, false);
            File.AppendAllText(Path.Combine(data.Root, AiCosts.FileName), Encoding.UTF8.GetString(spent.ToLine()));
        }

        await Pick(cut, "clearer");

        cut.WaitForAssertion(() => Assert.EndsWith(reason, cut.Find(".main-status").TextContent, StringComparison.Ordinal), Wait);
        Assert.Contains("red", cut.Find(".main-status").ClassList);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(0, http.Requests);
        Assert.Empty(js.Replacements());
    }

    // AC-9: the text names the limit the code has.
    [Fact]
    public void TooLongText_NamesTheLimit() =>
        Assert.Contains($" {AiRewrite.MaxPassageLength.ToString("N0", CultureInfo.InvariantCulture)} ", Main.RewriteTooLongText, StringComparison.Ordinal);

    // AC-9: exactly the limit is asked about.
    [Fact]
    public async Task LongestPassage_IsAsked()
    {
        IRenderedComponent<Main> cut = await OpenPlan(Answer(Reply));
        js.Passage(new string('x', AiRewrite.MaxPassageLength));

        await Ask(cut);

        Assert.EndsWith("\n\n" + new string('x', AiRewrite.MaxPassageLength), cut.Find(".ai-request-text").TextContent, StringComparison.Ordinal);
    }

    // AC-6: a sensitive note is refused by its source; neither its text nor the selection is read from the editor.
    [Fact]
    public async Task Sensitive_Refused_NothingRead()
    {
        FakeHttpHandler http = Answer(Reply);
        data.Keys = FakeKeyStore.Ready();
        Arrange(http, on: true);
        data.WriteSensitive("Plan", "# Plan\n\nSecret-1116\n");
        js = new EditorJs(data.Bunit, markdown: "# Plan\n\nSecret-1116\n");
        js.Passage("Secret-1116");
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, "Plan");
        int reads = js.Calls("ContextEditor.getMarkdown").Count;

        await Pick(cut, "shorter");

        WaitStatus(cut, "A sensitive note is never sent to AI. Nothing was sent.");
        Assert.Equal(reads, js.Calls("ContextEditor.getMarkdown").Count);
        Assert.Empty(js.Calls("ContextEditor.rewriteSelection"));
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(0, http.Requests);
        AssertNoReplacement();
    }

    // Only the kinds the popup has reach the page.
    [Theory]
    [InlineData("clearer", 1)]
    [InlineData("shorter", 1)]
    [InlineData("formal", 1)]
    [InlineData("Clearer", 0)]
    [InlineData("", 0)]
    [InlineData(null, 0)]
    public async Task OnRewrite_RaisesOnlyForKinds(string? kind, int raised)
    {
        EditorInterop interop = new EditorInterop(null!);
        List<string> picks = [];
        interop.RewritePicked += k =>
        {
            picks.Add(k);
            return Task.CompletedTask;
        };

        await interop.OnRewrite(kind!);

        Assert.Equal(Enumerable.Repeat(kind, raised), picks);
    }

    // AC-7, AC-8: a mounted editor is told whether AI is on; settings.json that can't be read counts as off.
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task Mount_TellsWhetherAiIsOn(bool on, bool broken)
    {
        data.WriteNote("Plan", Text);
        Arrange(Answer(Reply), on);
        if (broken)
        {
            File.WriteAllText(Path.Combine(data.Root, SettingsStore.FileName), "{ broken");
        }

        js = new EditorJs(data.Bunit, markdown: Text);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, "Plan");

        cut.WaitForAssertion(() => Assert.Equal(on && !broken, Assert.Single(js.Rewrites()).On), Wait);
    }

    // AC-8: AI switched in Settings reaches both editors when Settings is left, by Close or for another page, without a new
    // mount.
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task SettingsLeft_BothPanesFollowTheSwitch(bool on, bool close)
    {
        data.WriteNote("Other", "other\n");
        IRenderedComponent<Main> cut = await OpenPlan(Answer(Reply), on: !on);
        await Split(cut, "Other");

        // Splitting mounts the first note's editor again, so the two panes are the last two mounts.
        IReadOnlyList<JSRuntimeInvocation> mounted = js.Calls("ContextEditor.mount");
        int mounts = mounted.Count;
        string[] hosts = mounted.TakeLast(2).Select(m => ((ElementReference)m.Arguments[0]!).Id).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["Other", "Plan"], mounted.TakeLast(2).Select(m => (string)m.Arguments[4]!).Order(StringComparer.Ordinal));
        cut.WaitForAssertion(() => Assert.Equal(mounts, js.Rewrites().Count), Wait);
        Assert.All(js.Rewrites(), r => Assert.Equal(!on, r.On));

        await RunPalette(cut, "/settings");
        cut.WaitForElement("input.ai-enabled:not([disabled])", Wait);
        await StaleClick.ChangeAsync(cut, "input.ai-enabled", new ChangeEventArgs { Value = on });
        cut.WaitForAssertion(() => Assert.Equal(on, cut.Find("input.ai-enabled").HasAttribute("checked")), Wait);
        cut.WaitForElement("input.ai-enabled:not([disabled])", Wait);
        Assert.Equal(on, new SettingsStore(data.Root).ReadAi().Enabled);
        Assert.Equal(mounts, js.Rewrites().Count);

        if (close)
        {
            await StaleClick.ClickAsync(cut, ".settings-panel button.close");
        }
        else
        {
            await RunPalette(cut, "/tasks");
        }

        // The calls come after the render without Settings, and no render follows them.
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".settings-panel")), Wait);
        await cut.InvokeAsync(() => { });
        await cut.Instance.RewriteSwitch.WaitAsync(Wait);
        Assert.Equal(mounts + 2, js.Rewrites().Count);
        Assert.All(js.Rewrites().Skip(mounts), r => Assert.Equal(on, r.On));
        Assert.Equal(hosts, js.Rewrites().Skip(mounts).Select(r => r.Editor).Order(StringComparer.Ordinal));
        Assert.Equal(mounts, js.Calls("ContextEditor.mount").Count);
    }

    private string PlanPath => Path.Combine(data.Root, "Plan.md");

    // Every string value in a JSON body.
    private static IEnumerable<string> Strings(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => [element.GetString()!],
        JsonValueKind.Array => element.EnumerateArray().SelectMany(Strings),
        JsonValueKind.Object => element.EnumerateObject().SelectMany(p => Strings(p.Value)),
        _ => [],
    };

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
        js.Passage(Passage);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, name);
        return cut;
    }

    private async Task Open(IRenderedComponent<Main> cut, string name)
    {
        int mounts = js.Calls("ContextEditor.mount").Count;
        await NoteOpener.OpenAsync(cut, name);
        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        Settled(cut);
    }

    // Every editor is ready and every panel that loads behind Task.Run is in.
    private static void Settled(IRenderedComponent<Main> cut)
    {
        cut.WaitForAssertion(() => Assert.All(cut.FindComponents<NoteEditor>(), e => Assert.True(e.Instance.IsReady)), Wait);
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".links-panel")), Wait);
        foreach (string panel in BackgroundPanels)
        {
            cut.WaitForAssertion(
                () => Assert.All(cut.FindAll(panel), p => Assert.DoesNotContain("Loading…", p.TextContent, StringComparison.Ordinal)),
                Wait);
        }

        cut.WaitForAssertion(() => Assert.All(cut.FindAll(".sources-panel"), p => Assert.False(p.HasAttribute("aria-busy"))), Wait);
    }

    private async Task Split(IRenderedComponent<Main> cut, string name)
    {
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        await StaleClick.ClickAsync(cut, ".top-bar button.split-open");
        cut.WaitForElement(".switcher-input", Wait);
        await StaleClick.InputAsync(cut, ".switcher-input", new ChangeEventArgs { Value = name });
        await StaleClick.KeyDownAsync(cut, ".switcher-input", new KeyboardEventArgs { Key = "Enter" });
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".note-pane").Count), Wait);
        cut.WaitForAssertion(() => Assert.Contains(js.Calls("ContextEditor.mount"), c => (string?)c.Arguments[4] == name), Wait);
        Settled(cut);
    }

    private static async Task RunPalette(IRenderedComponent<Main> cut, string line)
    {
        await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "K", CtrlKey = true });
        await StaleClick.InputAsync(cut, ".palette-input", new ChangeEventArgs { Value = line });
        await StaleClick.KeyDownAsync(cut, ".palette-input", new KeyboardEventArgs { Key = "Enter" });
    }

    // What the popup's button does in the page.
    private Task Pick(IRenderedComponent<Main> cut, string kind)
    {
        EditorInterop page = js.Page();
        return cut.InvokeAsync(() => page.OnRewrite(kind));
    }

    private async Task Ask(IRenderedComponent<Main> cut, string kind = "clearer")
    {
        await Pick(cut, kind);
        cut.WaitForElement("[role=dialog] .ai-request", Wait);
    }

    // The click ends only with the reply, so a test that holds the reply awaits it later.
    private static Task Send(IRenderedComponent<Main> cut) => StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

    private static void WaitRewrite(IRenderedComponent<Main> cut) => cut.WaitForElement("[role=dialog] .ai-rewrite-text.result", Wait);

    private static void WaitClosed(IRenderedComponent<Main> cut) =>
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[role=dialog]")), Wait);

    private async Task AskAndSend(IRenderedComponent<Main> cut)
    {
        await Ask(cut);
        await Send(cut);
        WaitRewrite(cut);
    }

    private static Task CancelDialog(IRenderedComponent<Main> cut, bool esc) => esc
        ? StaleClick.KeyDownAsync(cut, "[role=dialog]", new KeyboardEventArgs { Key = "Escape" })
        : StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");

    private int Focused() => js.Calls("ContextEditor.focus").Count;

    private static void WaitStatus(IRenderedComponent<Main> cut, string text)
    {
        cut.WaitForAssertion(() => Assert.Equal(text, cut.Find(".main-status").TextContent), Wait);
        Assert.Contains("red", cut.Find(".main-status").ClassList);
    }

    private void AssertNoReplacement() => Assert.Empty(js.Replacements());

    // The note's file is as it was, and nothing went into the editor.
    private void AssertNothingReplaced()
    {
        Assert.Equal(Text, File.ReadAllText(PlanPath));
        AssertNoReplacement();
    }
}
