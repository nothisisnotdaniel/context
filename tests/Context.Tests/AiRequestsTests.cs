using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Anthropic;

namespace Context.Tests;

// 1087: the layer every AI request goes through, over FakeHttpHandler and FakeLicenceStore, no network and no real key.
// Each test has its own temp folder. Every wait on a request is bounded by Wait.
public sealed class AiRequestsTests : IDisposable
{
    private const string Key = "sk-ant-test-keyTok8b2f6c";

    // In every server body; it may appear nowhere but in a successful reply.
    private const string Marker = "serverTok3e7d1a";

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private readonly string root = Path.Combine(Path.GetTempPath(), "context-ai-" + Guid.NewGuid().ToString("N"));
    private readonly FakeLicenceStore store = new FakeLicenceStore(stored: Key);
    private readonly List<AiFailure> logged = [];

    // The clock of the layers; a test moves it.
    private DateTime now = new DateTime(2026, 12, 28, 13, 25, 1, 123, DateTimeKind.Utc);

    public AiRequestsTests()
    {
        Directory.CreateDirectory(root);
        new SettingsStore(root).SaveAiEnabled(true);
    }

    public void Dispose() => Directory.Delete(root, recursive: true);

    private AiRequests Layer(HttpMessageHandler handler, TimeSpan? timeout = null) =>
        new AiRequests(
            new NoteStore(root), new SettingsStore(root), store, handler, timeout ?? TimeSpan.FromMinutes(2), logged.Add,
            () => now);

    private static string ReplyJson(string? stopReason, string content) =>
        "{\"id\":\"msg_1\",\"type\":\"message\",\"role\":\"assistant\",\"model\":\"claude-sonnet-5-6\",\"content\":[" + content
        + "],\"stop_reason\":" + (stopReason is null ? "null" : "\"" + stopReason + "\"")
        + ",\"stop_sequence\":null,\"usage\":{\"input_tokens\":1,\"output_tokens\":1}}";

    private static string TextBlock(string text) => "{\"type\":\"text\",\"text\":\"" + text + "\",\"citations\":null}";

    private static FakeHttpHandler Ok() => FakeHttpHandler.Json(ReplyJson("end_turn", TextBlock("OK")));

    private static AiRequest Test(string text = "Reply with the word OK.") =>
        AiRequest.WithoutNotes("Test request", text, 1024);

    private NoteInfo Note(string name, string text)
    {
        string path = Path.Combine(root, name.Replace('/', Path.DirectorySeparatorChar) + ".md");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return Assert.Single(new NoteStore(root).List(), n => n.Name == name);
    }

    private static AiRequest From(params NoteInfo[] notes) => new AiRequest("Summary", "The plan.", 500, notes);

    // AC-1, AC-6, AC-13: the preview holds the cleaned text and the model; sending it posts exactly that, once.
    [Fact]
    public async Task Send_OneRequest_BodyIsThePreview()
    {
        new SettingsStore(root).SaveAiModel(AiModels.Opus);
        FakeHttpHandler http = Ok();
        AiRequests layer = Layer(http);

        AiPreview preview = layer.Prepare(new AiRequest("Summary", "one\r\n\ttwo\u200B", 500, [Note("Plan", "# Plan\n")])).Preview!;

        Assert.Equal(0, http.Requests);
        Assert.Equal("one\n    two", preview.Text);
        Assert.Equal(AiModels.Opus, preview.Model);
        Assert.Equal("Summary", preview.Feature);
        Assert.Equal(["Plan"], preview.SourceNames);

        // The model saved after the preview doesn't change what was agreed to.
        new SettingsStore(root).SaveAiModel(AiModels.Haiku);
        AiResult result = await layer.SendAsync(preview).WaitAsync(Wait);

        Assert.Null(result.Refusal);
        Assert.Equal("OK", result.Reply!.Text);
        Assert.Null(result.Reply.Failure);
        Assert.Equal(1, http.Requests);
        Assert.Equal([HttpMethod.Post], http.Methods);
        Assert.Equal("https://api.anthropic.com/v1/messages", Assert.Single(http.Uris)!.AbsoluteUri);
        using JsonDocument body = JsonDocument.Parse(Assert.Single(http.Bodies)!);
        JsonElement sent = body.RootElement;
        Assert.Equal(["max_tokens", "messages", "model"], sent.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal("claude-opus-5-6", sent.GetProperty("model").GetString());
        Assert.Equal(500, sent.GetProperty("max_tokens").GetInt32());
        JsonElement message = Assert.Single(sent.GetProperty("messages").EnumerateArray());
        Assert.Equal("user", message.GetProperty("role").GetString());
        Assert.Equal("one\n    two", message.GetProperty("content").GetString());
        Assert.Empty(logged);
    }

    // AC-6: a preview is good for one send, also when two come at once; one the layer didn't make is never sent.
    [Fact]
    public async Task Send_SamePreviewAgain_SendsNothing()
    {
        FakeHttpHandler http = Ok();
        AiRequests layer = Layer(http);
        AiPreview preview = layer.Prepare(Test()).Preview!;

        AiResult[] results = await Task
            .WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => layer.SendAsync(preview))))
            .WaitAsync(Wait);
        AiResult later = await layer.SendAsync(preview).WaitAsync(Wait);
        AiResult foreign = await layer.SendAsync(new AiPreview(Test(), "x", AiModels.Default)).WaitAsync(Wait);

        Assert.Single(results, r => r.Reply is not null);
        Assert.Equal(7, results.Count(r => r.Refusal == AiRefusal.Used));
        Assert.Equal(AiRefusal.Used, later.Refusal);
        Assert.Equal(AiRefusal.Used, foreign.Refusal);
        Assert.Equal(1, http.Requests);
    }

    // AC-8: nothing to send, or more than anybody can check, is refused and never cut.
    [Theory]
    [InlineData(0, AiRefusal.Blank)]
    [InlineData(200_000, null)]
    [InlineData(200_001, AiRefusal.TooLong)]
    public void Prepare_TextLength(int length, object? refusal)
    {
        AiPrepared prepared = Layer(Ok()).Prepare(Test(length == 0 ? " \n\u200B\t" : new string('x', length)));

        Assert.Equal((AiRefusal?)refusal, prepared.Refusal);
        Assert.Equal(refusal is null ? length : null, prepared.Preview?.Text.Length);
    }

    // AC-2, AC-9: a private line in the text refuses, also one a hidden character splits.
    [Theory]
    [InlineData("ok\nsecret #private\n")]
    [InlineData("#private")]
    [InlineData("secret #pri\u200Bvate")]
    public void Prepare_PrivateLineInText_Refused(string text)
    {
        Assert.Equal(AiRefusal.PrivateText, Layer(Ok()).Prepare(Test(text)).Refusal);
    }

    // AC-2, AC-9: sealed, private, under a private note, deleted and unreadable sources refuse the whole request, also
    // next to a public note; a public note passes.
    [Fact]
    public void Prepare_Sources()
    {
        NoteInfo open = Note("Plan", "# Plan\n");
        NoteInfo secret = Note("Secret", "# Secret\n#private\n");
        Note("Secret/Sub", "# Sub\n");
        NoteInfo child = Note("Secret/Sub/Child", "# Child\n");
        NoteInfo gone = Note("Gone", "# Gone\n");
        File.Delete(gone.Path);
        string sealedPath = Path.Combine(root, "Sealed.ctxs");
        File.WriteAllText(sealedPath, "x");
        NoteInfo sealedNote = Assert.Single(new NoteStore(root).ListSensitive());
        AiRequests layer = Layer(Ok());

        Assert.NotNull(layer.Prepare(From(open)).Preview);
        Assert.Equal(AiRefusal.PrivateSource, layer.Prepare(From(open, secret)).Refusal);
        Assert.Equal(AiRefusal.PrivateSource, layer.Prepare(From(child)).Refusal);
        Assert.Equal(AiRefusal.UnreadableSource, layer.Prepare(From(open, gone)).Refusal);
        Assert.Equal(AiRefusal.SealedSource, layer.Prepare(From(open, sealedNote)).Refusal);
        Assert.Throws<ArgumentException>(() => From());
    }

    // AC-9: what changed between the preview and Send counts; nothing is sent and the preview is used up.
    [Theory]
    [InlineData("private", AiRefusal.PrivateSource)]
    [InlineData("parent", AiRefusal.PrivateSource)]
    [InlineData("deleted", AiRefusal.UnreadableSource)]
    [InlineData("off", AiRefusal.Off)]
    [InlineData("settings", AiRefusal.SettingsUnreadable)]
    [InlineData("key", AiRefusal.NoKey)]
    public async Task Send_ChangedAfterPreview_Refused(string change, object refusal)
    {
        NoteInfo parent = Note("Work", "# Work\n");
        NoteInfo child = Note("Work/Plan", "# Plan\n");
        FakeHttpHandler http = Ok();
        AiRequests layer = Layer(http);
        AiPreview preview = layer.Prepare(From(child)).Preview!;
        switch (change)
        {
            case "private":
                File.WriteAllText(child.Path, "# Plan\n#private\n");
                break;
            case "parent":
                File.WriteAllText(parent.Path, "# Work\n#private\n");
                break;
            case "deleted":
                File.Delete(child.Path);
                break;
            case "off":
                new SettingsStore(root).SaveAiEnabled(false);
                break;
            case "settings":
                File.WriteAllText(Path.Combine(root, "settings.json"), "not json");
                break;
            default:
                store.Stored = null;
                break;
        }

        AiResult result = await layer.SendAsync(preview).WaitAsync(Wait);

        Assert.Equal((AiRefusal)refusal, result.Refusal);
        Assert.Null(result.Reply);
        Assert.Equal(AiRefusal.Used, (await layer.SendAsync(preview).WaitAsync(Wait)).Refusal);
        Assert.Equal(0, http.Requests);
        Assert.Empty(logged);
    }

    // AC-4, AC-10: off (the default) and an unreadable settings.json refuse before the key store or a note is read. The
    // source is a private note, which would refuse with another reason if it were read.
    [Theory]
    [InlineData(null, AiRefusal.Off)]
    [InlineData("{\"ai\":{\"enabled\":false}}", AiRefusal.Off)]
    [InlineData("{\"ai\":{\"enabled\":\"true\"}}", AiRefusal.Off)]
    [InlineData("not json", AiRefusal.SettingsUnreadable)]
    public void Prepare_Off_ReadsNeitherKeyNorNote(string? settings, object refusal)
    {
        NoteInfo secret = Note("Secret", "#private\n");
        string path = Path.Combine(root, "settings.json");
        File.Delete(path);
        if (settings is not null)
        {
            File.WriteAllText(path, settings);
        }

        Assert.Equal((AiRefusal)refusal, Layer(Ok()).Prepare(From(secret)).Refusal);
        Assert.Equal(0, store.Reads);
    }

    // AC-3: no store, a failing one, no key and a key that can't be one.
    [Fact]
    public void Prepare_KeyStates()
    {
        AiRequests layer = Layer(Ok());

        store.Stored = "two words";
        Assert.Equal(AiRefusal.KeyUnreadable, layer.Prepare(Test()).Refusal);
        store.Stored = null;
        Assert.Equal(AiRefusal.NoKey, layer.Prepare(Test()).Refusal);
        store.ReadThrows = true;
        Assert.Equal(AiRefusal.KeyUnreadable, layer.Prepare(Test()).Refusal);
        store.IsSupported = false;
        Assert.Equal(AiRefusal.NoKeyStore, layer.Prepare(Test()).Refusal);
    }

    // AC-13, AC-14, AC-15: every outcome that isn't a finished reply with text is one fixed failure, from exactly one
    // request, logged once; x-should-retry changes nothing.
    [Theory]
    [InlineData(400, AiFailure.BadRequest)]
    [InlineData(401, AiFailure.KeyRejected)]
    [InlineData(402, AiFailure.Payment)]
    [InlineData(403, AiFailure.Forbidden)]
    [InlineData(404, AiFailure.NotFound)]
    [InlineData(408, AiFailure.Failed)]
    [InlineData(409, AiFailure.Failed)]
    [InlineData(413, AiFailure.TooLarge)]
    [InlineData(418, AiFailure.Failed)]
    [InlineData(422, AiFailure.Failed)]
    [InlineData(429, AiFailure.RateLimited)]
    [InlineData(500, AiFailure.ServerError)]
    [InlineData(503, AiFailure.ServerError)]
    [InlineData(529, AiFailure.ServerError)]
    [InlineData(302, AiFailure.Failed)]
    public async Task Send_Status_OneRequestOneFixedFailure(int status, object failure)
    {
        FakeHttpHandler http = new FakeHttpHandler((request, _) =>
        {
            HttpResponseMessage response = new HttpResponseMessage((HttpStatusCode)status)
            {
                RequestMessage = request,
                Content = new StringContent(
                    "{\"type\":\"error\",\"error\":{\"type\":\"x\",\"message\":\"" + Marker + "\"}}", Encoding.UTF8, "application/json"),
            };
            response.Headers.Add("x-should-retry", "true");
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.Zero);
            return Task.FromResult(response);
        });

        await AssertFails(http, (AiFailure)failure);
    }

    [Theory]
    [InlineData("refusal", true, AiFailure.Declined)]
    [InlineData("max_tokens", true, AiFailure.CutOff)]
    [InlineData("model_context_window_exceeded", true, AiFailure.CutOff)]
    [InlineData("tool_use", true, AiFailure.Failed)]
    [InlineData("pause_turn", true, AiFailure.Failed)]
    [InlineData("something_new", true, AiFailure.Failed)]
    [InlineData(null, true, AiFailure.Failed)]
    [InlineData("end_turn", false, AiFailure.Failed)]
    public async Task Send_StopReason_FixedFailure(string? stopReason, bool withText, object failure)
    {
        await AssertFails(
            FakeHttpHandler.Json(ReplyJson(stopReason, withText ? TextBlock(Marker) : string.Empty)), (AiFailure)failure);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json " + Marker)]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"content\":\"" + Marker + "\",\"stop_reason\":\"end_turn\"}")]
    [InlineData("{\"content\":[{\"type\":\"text\",\"text\":5}],\"stop_reason\":\"end_turn\"}")]
    public async Task Send_BadBody_GeneralFailure(string body)
    {
        await AssertFails(FakeHttpHandler.Json(body), AiFailure.Failed);
    }

    // A body without an end, a success and an error: reading stops at the limit and it is the general failure.
    [Theory]
    [InlineData(200)]
    [InlineData(500)]
    public async Task Send_OversizedBody_StopsAtTheLimit(int status)
    {
        EndlessStream body = new EndlessStream();
        FakeHttpHandler http = new FakeHttpHandler((request, _) => Task.FromResult(
            new HttpResponseMessage((HttpStatusCode)status) { RequestMessage = request, Content = new StreamContent(body) }));

        await AssertFails(http, AiFailure.Failed);

        Assert.InRange(body.Given, ClaudeClient.MaxBodyBytes + 1, ClaudeClient.MaxBodyBytes + (1024 * 1024));
    }

    // The limit itself still passes; one byte more doesn't.
    [Theory]
    [InlineData(0, null)]
    [InlineData(1, AiFailure.Failed)]
    public async Task Send_BodyAtTheLimit(int more, object? failure)
    {
        string json = ReplyJson("end_turn", TextBlock("OK")).PadRight(ClaudeClient.MaxBodyBytes + more);
        AiRequests layer = Layer(FakeHttpHandler.Json(json));

        AiResult result = await layer.SendAsync(layer.Prepare(Test()).Preview!).WaitAsync(Wait);

        Assert.Equal((AiFailure?)failure, result.Reply!.Failure);
        Assert.Equal(failure is null ? "OK" : null, result.Reply.Text);
    }

    [Fact]
    public async Task Send_NoConnection_FixedFailure()
    {
        await AssertFails(FakeHttpHandler.Throw(), AiFailure.NoConnection);
    }

    // The handler never answers; and one that answers but whose body never ends.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Send_Hang_TimesOut(bool body)
    {
        FakeHttpHandler http = body
            ? new FakeHttpHandler((request, _) => Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = new StreamContent(new HangingStream()) }))
            : FakeHttpHandler.Hang();

        await AssertFails(http, AiFailure.Timeout, TimeSpan.FromMilliseconds(200));
    }

    // A log that fails changes nothing for the caller.
    [Fact]
    public async Task Send_LogThrows_ResultStays()
    {
        AiRequests layer = new AiRequests(
            new NoteStore(root), new SettingsStore(root), store, FakeHttpHandler.Throw(), Wait, _ => throw new IOException("log"),
            () => now);

        AiResult result = await layer.SendAsync(layer.Prepare(Test()).Preview!).WaitAsync(Wait);

        Assert.Equal(AiFailure.NoConnection, result.Reply!.Failure);
    }

    // AC-13: one attempt, no telemetry, the fixed address; set explicitly, so no environment variable can change them.
    [Fact]
    public void Client_OptionsAreFixed()
    {
        using AnthropicClient client = ClaudeClient.CreateClient(Ok(), Key, TimeSpan.FromSeconds(7));

        Assert.Equal(0, client.MaxRetries);
        Assert.Equal("https://api.anthropic.com", client.BaseUrl);
        Assert.Equal(Key, client.ApiKey);
        Assert.Equal(TimeSpan.FromSeconds(7), client.Timeout);
        Assert.False(client.OpenTelemetry!.Traces!.Enabled);
    }

    // AC-13: the app's handler follows no redirect and keeps no cookie or credential, so the key stays with one host.
    [Fact]
    public void Handler_NoRedirectsCookiesOrProxy()
    {
        using SocketsHttpHandler handler = ClaudeClient.CreateHandler();

        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseCookies);
        Assert.False(handler.UseProxy);
        Assert.Null(handler.Credentials);
        Assert.NotNull(handler.ConnectCallback);
    }

    // AC-4, AC-12: the setting per graph folder; each value keeps the other and everything else in settings.json.
    [Fact]
    public void Settings_PerGraph_KeepTheRest()
    {
        string other = Path.Combine(root, "other");
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "settings.json"), "{\"unknown\":[1],\"outlook\":{\"enabled\":true}}");
        SettingsStore settings = new SettingsStore(other);
        Assert.Equal((false, AiModels.Sonnet), settings.ReadAi());

        settings.SaveAiModel(AiModels.Haiku);
        Assert.Equal((false, AiModels.Haiku), settings.ReadAi());
        settings.SaveAiEnabled(true);

        Assert.Equal((true, AiModels.Haiku), settings.ReadAi());
        Assert.Equal((true, AiModels.Sonnet), new SettingsStore(root).ReadAi());
        using JsonDocument json = JsonDocument.Parse(File.ReadAllText(Path.Combine(other, "settings.json")));
        Assert.Equal(1, Assert.Single(json.RootElement.GetProperty("unknown").EnumerateArray()).GetInt32());
        Assert.True(json.RootElement.GetProperty("outlook").GetProperty("enabled").GetBoolean());

        File.WriteAllText(Path.Combine(other, "settings.json"), "{\"ai\":{\"enabled\":true,\"model\":\"gone\"}}");
        Assert.Equal((true, AiModels.Default), settings.ReadAi());
    }

    // AC-11: what can be a key.
    [Fact]
    public void Key_OneTo256PrintableAsciiWithoutSpaces()
    {
        Assert.True(AiKeyNames.IsValidKey(Key));
        Assert.True(AiKeyNames.IsValidKey(new string('x', 256)));
        Assert.All(
            new[] { null, string.Empty, " ", "a b", "a\n", "ä", "a\u007F", new string('x', 257) },
            k => Assert.False(AiKeyNames.IsValidKey(k)));
    }

    // The three models of the story, Sonnet first.
    [Fact]
    public void Models_TheThree()
    {
        Assert.Equal(["claude-sonnet-5-6", "claude-opus-5-6", "claude-haiku-5-5"], AiModels.All.Select(m => m.Id));
        Assert.Equal(AiModels.Sonnet, AiModels.Default);
    }

    // 1094, the budget and the cost log of AiRequests.

    // The highest cost of Test(): 23 bytes and 1,000 more in, 1,024 out, at Sonnet's prices.
    private const decimal TestHighest = 0.012286m;

    private const string TestLineStart =
        "{\"date\":\"2026-12-28T13:25:01.123Z\",\"feature\":\"Test request\",\"model\":\"claude-sonnet-5-6\",";

    private const string EstimatedLine =
        TestLineStart + "\"inputTokens\":1023,\"outputTokens\":1024,\"cost\":0.012286,\"estimated\":true}\n";

    private const string FreeLine = TestLineStart + "\"inputTokens\":0,\"outputTokens\":0,\"cost\":0}\n";

    // ReplyJson's one token in and one out.
    private const string RealLine = TestLineStart + "\"inputTokens\":1,\"outputTokens\":1,\"cost\":0.000012}\n";

    private string CostPath => Path.Combine(root, AiCosts.FileName);

    private string LockPath => Path.Combine(root, AiCosts.LockFileName);

    // A line of this month that cost this much.
    private void Spend(decimal cost) =>
        File.AppendAllText(
            CostPath,
            Encoding.UTF8.GetString(new AiCostEntry(now.AddDays(-1), "Summary", "claude-opus-5-6", 1, 1, cost, false).ToLine()));

    private void WriteAi(string more) =>
        File.WriteAllText(Path.Combine(root, "settings.json"), "{\"ai\":{\"enabled\":true" + more + "}}");

    private static FakeHttpHandler Answer(int status, HttpContent content) =>
        new FakeHttpHandler((request, _) => Task.FromResult(
            new HttpResponseMessage((HttpStatusCode)status) { RequestMessage = request, Content = content }));

    private static async Task<AiResult> SendTest(AiRequests layer) =>
        await layer.SendAsync(layer.Prepare(Test()).Preview!).WaitAsync(Wait);

    // 1094 AC-1, AC-6: a cost equal to what is left goes out; a millionth more is refused by Prepare, with the amounts.
    [Fact]
    public async Task Budget_ExactlyLeft_Passes_OneStepOver_Refused()
    {
        FakeHttpHandler http = Ok();
        AiRequests layer = Layer(http);
        Spend(5m - TestHighest);
        Assert.Null((await SendTest(layer)).Refusal);
        Assert.Equal(1, http.Requests);

        File.Delete(CostPath);
        Spend(5m - TestHighest + 0.000001m);
        AiPrepared refused = layer.Prepare(Test());

        Assert.Equal(AiRefusal.OverBudget, refused.Refusal);
        Assert.Null(refused.Preview);
        Assert.Equal(
            (TestHighest, TestHighest - 0.000001m, 5m), (refused.Detail!.Highest, refused.Detail.Left, refused.Detail.Budget));
        Assert.Equal(1, http.Requests);
    }

    // 1094 AC-6: Send looks at the log, the budget and the prices as they are then, not as the preview saw them.
    [Theory]
    [InlineData("log")]
    [InlineData("budget")]
    [InlineData("prices")]
    public async Task Budget_ChangedAfterPreview_SendRefuses(string change)
    {
        FakeHttpHandler http = Ok();
        AiRequests layer = Layer(http);
        AiPreview preview = layer.Prepare(Test()).Preview!;
        switch (change)
        {
            case "log":
                Spend(4.99m);
                break;
            case "budget":
                new SettingsStore(root).SaveAiBudget(0.01m);
                break;
            default:
                new SettingsStore(root).SaveAiPrices(AiPriceList.Of([1000m, 1000m, 1000m, 1000m, 1000m, 1000m, 1000m, 1000m]));
                Spend(4m);
                break;
        }

        string? before = File.Exists(CostPath) ? File.ReadAllText(CostPath) : null;
        AiResult result = await layer.SendAsync(preview).WaitAsync(Wait);

        Assert.Equal(AiRefusal.OverBudget, result.Refusal);
        Assert.NotNull(result.Detail);
        Assert.Equal(0, http.Requests);
        Assert.Equal(before, File.Exists(CostPath) ? File.ReadAllText(CostPath) : null);
        Assert.Equal(0, new FileInfo(LockPath).Length);
    }

    // 1094 AC-11: the budget is free again at the first moment of the next UTC month.
    [Fact]
    public void Budget_NextMonth_FreeAgain()
    {
        AiRequests layer = Layer(Ok());
        Spend(5m);
        now = new DateTime(2026, 12, 31, 23, 59, 59, 999, DateTimeKind.Utc);
        Assert.Equal(AiRefusal.OverBudget, layer.Prepare(Test()).Refusal);

        now = now.AddMilliseconds(1);

        Assert.NotNull(layer.Prepare(Test()).Preview);
    }

    // 1094 AC-3, AC-7: one line per request with the real tokens, those of the cache included, and nothing of the text,
    // the reply, the note or the key. AC-4: a new price counts for the next line only.
    [Fact]
    public async Task Log_OneLinePerRequest_NewPriceForLaterOnes()
    {
        string json = ReplyJson("end_turn", TextBlock(Marker)).Replace(
            "\"input_tokens\":1,\"output_tokens\":1",
            "\"input_tokens\":4,\"cache_creation_input_tokens\":3,\"cache_read_input_tokens\":7,\"output_tokens\":5");
        AiRequests layer = Layer(FakeHttpHandler.Json(json));
        const string First = TestLineStart + "\"inputTokens\":14,\"outputTokens\":5,\"cost\":0.000078}\n";

        Assert.Equal(Marker, (await SendTest(layer)).Reply!.Text);
        Assert.Equal(First, File.ReadAllText(CostPath));

        new SettingsStore(root).SaveAiPrices(AiPriceList.Of([3m, 10m, 4m, 20m, 0.10m, 0.50m, 0.50m, 2.50m]));
        now = now.AddMinutes(1);
        await layer.SendAsync(layer.Prepare(From(Note("SecretName", "# x\n"))).Preview!).WaitAsync(Wait);

        string log = File.ReadAllText(CostPath);
        Assert.Equal(
            First + "{\"date\":\"2026-12-28T13:26:01.123Z\",\"feature\":\"Summary\",\"model\":\"claude-sonnet-5-6\","
                + "\"inputTokens\":14,\"outputTokens\":5,\"cost\":0.000092}\n",
            log);
        Assert.All(
            new[] { Marker, Key, "SecretName", "The plan.", "Reply with" },
            t => Assert.DoesNotContain(t, log, StringComparison.Ordinal));
        Assert.Equal(0, new FileInfo(LockPath).Length);
    }

    // 1094 AC-8: what each end costs.
    [Theory]
    [InlineData("refusal", RealLine)]
    [InlineData("max_tokens", RealLine)]
    [InlineData("something_new", RealLine)]
    [InlineData("400", FreeLine)]
    [InlineData("302", FreeLine)]
    [InlineData("529", FreeLine)]
    [InlineData("500 endless", FreeLine)]
    [InlineData("500 hanging", FreeLine)]
    [InlineData("no name", FreeLine)]
    [InlineData("no connection", FreeLine)]
    [InlineData("no secure connection", FreeLine)]
    [InlineData("lost connection", EstimatedLine)]
    [InlineData("200 endless", EstimatedLine)]
    [InlineData("200 hanging", EstimatedLine)]
    [InlineData("200 unreadable", EstimatedLine)]
    [InlineData("200 no usage", EstimatedLine)]
    [InlineData("200 bad usage", EstimatedLine)]
    [InlineData("timeout", EstimatedLine)]
    public async Task Log_EveryEnd(string end, string line)
    {
        string reply = ReplyJson("end_turn", TextBlock("OK"));
        FakeHttpHandler http = end switch
        {
            "400" or "302" or "529" => Answer(int.Parse(end, System.Globalization.CultureInfo.InvariantCulture), new StringContent(Marker)),
            "500 endless" => Answer(500, new StreamContent(new EndlessStream())),
            "500 hanging" => Answer(500, new StreamContent(new HangingStream())),
            "no name" => Fails(HttpRequestError.NameResolutionError),
            "no connection" => Fails(HttpRequestError.ConnectionError),
            "no secure connection" => Fails(HttpRequestError.SecureConnectionError),
            "lost connection" => Fails(HttpRequestError.ResponseEnded),
            "200 endless" => Answer(200, new StreamContent(new EndlessStream())),
            "200 hanging" => Answer(200, new StreamContent(new HangingStream())),
            "200 unreadable" => FakeHttpHandler.Json("not json " + Marker),
            "200 no usage" => FakeHttpHandler.Json(reply.Replace(",\"usage\":{\"input_tokens\":1,\"output_tokens\":1}", string.Empty)),
            "200 bad usage" => FakeHttpHandler.Json(reply.Replace("\"input_tokens\":1", "\"input_tokens\":-1")),
            "timeout" => FakeHttpHandler.Hang(),
            _ => FakeHttpHandler.Json(ReplyJson(end, TextBlock("OK"))),
        };
        bool hangs = end is "500 hanging" or "200 hanging" or "timeout";

        AiResult result = await SendTest(Layer(http, hangs ? TimeSpan.FromSeconds(2) : null));

        Assert.Null(result.Refusal);
        Assert.Equal(1, http.Requests);
        Assert.Equal(line, File.ReadAllText(CostPath));
        Assert.Equal(0, new FileInfo(LockPath).Length);
    }

    private static FakeHttpHandler Fails(HttpRequestError error) =>
        new FakeHttpHandler((_, _) => throw new HttpRequestException(error, Marker));

    // 1094 AC-3, AC-8: what is refused adds no line.
    [Fact]
    public async Task Log_Refusal_NoLine()
    {
        AiRequests layer = Layer(Ok());
        AiPreview preview = layer.Prepare(Test()).Preview!;
        store.Stored = null;

        Assert.Equal(AiRefusal.NoKey, (await layer.SendAsync(preview).WaitAsync(Wait)).Refusal);

        Assert.False(File.Exists(CostPath));
    }

    // 1094 AC-5, AC-12: a log or lock that can't be used stops the request, before and after the preview.
    [Theory]
    [InlineData("log", AiRefusal.CostLogUnusable)]
    [InlineData("damaged", AiRefusal.CostLogDamaged)]
    [InlineData("lock", AiRefusal.CostLockUnusable)]
    public async Task Log_Unusable_NothingSent(string problem, object refusal)
    {
        FakeHttpHandler http = Ok();
        AiRequests layer = Layer(http);
        AiPreview preview = layer.Prepare(Test()).Preview!;
        switch (problem)
        {
            case "log":
                Directory.CreateDirectory(CostPath);
                break;
            case "damaged":
                File.WriteAllText(CostPath, RealLine + "x\n");
                break;
            default:
                Directory.CreateDirectory(LockPath);
                break;
        }

        AiResult result = await layer.SendAsync(preview).WaitAsync(Wait);

        Assert.Equal((AiRefusal)refusal, result.Refusal);
        Assert.Equal(problem == "damaged" ? 2 : null, result.Detail?.Line);
        Assert.Equal(problem == "lock" ? null : (AiRefusal)refusal, layer.Prepare(Test()).Refusal);
        Assert.Equal(0, http.Requests);
        Assert.Empty(logged);
    }

    // 1094 AC-9: while the request runs its highest cost waits in the lock file, on the disk before the request goes out.
    [Fact]
    public async Task Crash_HighestCostWaitsInTheLockFile()
    {
        long waiting = -1;
        bool hasLog = false;
        FakeHttpHandler http = new FakeHttpHandler((request, _) =>
        {
            waiting = new FileInfo(LockPath).Length;
            hasLog = File.Exists(CostPath) && new FileInfo(CostPath).Length == 0;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError) { RequestMessage = request });
        });

        await SendTest(Layer(http));

        Assert.Equal(EstimatedLine.Length, waiting);
        Assert.True(hasLog);
        Assert.Equal(FreeLine, File.ReadAllText(CostPath));
        Assert.Equal(0, new FileInfo(LockPath).Length);
    }

    // 1094 AC-9: a line a crash left is added first, with its old date, unless the log already has that request.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Crash_WaitingLine_AddedOnce(bool alreadyLogged)
    {
        File.WriteAllText(LockPath, EstimatedLine);
        if (alreadyLogged)
        {
            File.WriteAllText(CostPath, RealLine);
        }

        now = now.AddHours(1);
        Assert.Null((await SendTest(Layer(Ok()))).Refusal);

        Assert.Equal((alreadyLogged ? RealLine : EstimatedLine) + RealLine.Replace("T13:", "T14:"), File.ReadAllText(CostPath));
        Assert.Equal(0, new FileInfo(LockPath).Length);
    }

    // 1094 AC-9: the waiting line counts for the budget of the request that adds it.
    [Fact]
    public async Task Crash_WaitingLine_Counts()
    {
        FakeHttpHandler http = Ok();
        AiRequests layer = Layer(http);
        Spend(5m - TestHighest);
        AiPreview preview = layer.Prepare(Test()).Preview!;
        File.WriteAllText(LockPath, EstimatedLine);

        AiResult result = await layer.SendAsync(preview).WaitAsync(Wait);

        Assert.Equal(AiRefusal.OverBudget, result.Refusal);
        Assert.Equal(0, http.Requests);
        Assert.EndsWith(EstimatedLine, File.ReadAllText(CostPath), StringComparison.Ordinal);
    }

    // 1094 AC-9: a waiting line that can't be added stops the request and keeps waiting.
    [Fact]
    public async Task Crash_WaitingLine_NotAdded_NothingSent()
    {
        FakeHttpHandler http = Ok();
        AiRequests layer = Layer(http);
        AiPreview preview = layer.Prepare(Test()).Preview!;
        File.WriteAllText(LockPath, EstimatedLine);
        Directory.CreateDirectory(CostPath);

        Assert.Equal(AiRefusal.CostLogUnusable, (await layer.SendAsync(preview).WaitAsync(Wait)).Refusal);

        Assert.Equal(0, http.Requests);
        Assert.Equal(EstimatedLine, File.ReadAllText(LockPath));
    }

    // 1094 AC-9: what is no complete line was written before anything was sent, so it is no cost.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(40)]
    public async Task Crash_IncompleteWaitingLine_Ignored(int length)
    {
        File.WriteAllText(LockPath, length == 0 ? EstimatedLine.TrimEnd('\n') : EstimatedLine[..length] + "\n");

        Assert.Null((await SendTest(Layer(Ok()))).Refusal);

        Assert.Equal(RealLine, File.ReadAllText(CostPath));
        Assert.Equal(0, new FileInfo(LockPath).Length);
    }

    // 1094 AC-9: a log that stops being writable while the request runs loses neither the reply nor the cost.
    [Fact]
    public async Task Log_FailsAfterTheReply_ReplyStays_NextRequestAddsIt()
    {
        FakeHttpHandler http = new FakeHttpHandler((request, _) =>
        {
            File.Delete(CostPath);
            Directory.CreateDirectory(CostPath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new StringContent(ReplyJson("end_turn", TextBlock("OK")), Encoding.UTF8, "application/json"),
            });
        });

        Assert.Equal("OK", (await SendTest(Layer(http))).Reply!.Text);
        Assert.Equal(EstimatedLine, File.ReadAllText(LockPath));

        Directory.Delete(CostPath);
        now = now.AddMinutes(1);
        await SendTest(Layer(Ok()));

        Assert.Equal(EstimatedLine + RealLine.Replace("T13:25", "T13:26"), File.ReadAllText(CostPath));
    }

    // 1094 AC-10: while one request runs, a second one of the graph is refused, also from another layer on its folder, as
    // another window has; another graph's goes out.
    [Fact]
    public async Task TwoAtOnce_SecondRefused_OtherGraphNot()
    {
        string other = Path.Combine(root, "Other");
        Directory.CreateDirectory(other);
        new SettingsStore(other).SaveAiEnabled(true);
        TaskCompletionSource started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<HttpResponseMessage> answer =
            new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeHttpHandler held = new FakeHttpHandler((_, token) =>
        {
            started.TrySetResult();
            return answer.Task.WaitAsync(token);
        });
        FakeHttpHandler http = Ok();
        AiRequests window = Layer(http);
        AiRequests elsewhere = new AiRequests(
            new NoteStore(other), new SettingsStore(other), store, http, TimeSpan.FromMinutes(2), logged.Add, () => now);
        AiRequests layer = Layer(held);

        Task<AiResult> first = layer.SendAsync(layer.Prepare(Test()).Preview!);
        await started.Task.WaitAsync(Wait);
        AiResult same = await SendTest(layer);
        AiResult second = await SendTest(window);
        Assert.Equal((AiRefusal.Running, AiRefusal.Running), (same.Refusal, second.Refusal));
        Assert.Equal(0, http.Requests);
        Assert.NotNull((await SendTest(elsewhere)).Reply);

        answer.SetResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        await first.WaitAsync(Wait);

        Assert.Equal(1, held.Requests);
        Assert.NotNull((await SendTest(window)).Reply);
        Assert.Equal(FreeLine + RealLine, File.ReadAllText(CostPath));
    }

    // 1094 AC-2, AC-13: $5 without a stored budget, which reading doesn't write; on writes 5 once and keeps the user's.
    [Fact]
    public void Budget_DefaultAndTurningOn()
    {
        WriteAi(string.Empty);
        string path = Path.Combine(root, "settings.json");
        string before = File.ReadAllText(path);
        SettingsStore settings = new SettingsStore(root);
        Assert.Equal(5m, settings.ReadAiCosts().Budget);
        Assert.NotNull(Layer(Ok()).Prepare(Test()).Preview);
        Assert.Equal(before, File.ReadAllText(path));

        settings.SaveAiEnabled(false);
        Assert.DoesNotContain("budget", File.ReadAllText(path), StringComparison.Ordinal);
        settings.SaveAiEnabled(true);
        Assert.Matches("\"budget\":\\s*5\\b", File.ReadAllText(path));

        settings.SaveAiBudget(12.34m);
        settings.SaveAiEnabled(false);
        settings.SaveAiEnabled(true);
        settings.SaveAiModel(AiModels.Opus);
        Assert.Equal(12.34m, settings.ReadAiCosts().Budget);
        Assert.Throws<ArgumentOutOfRangeException>(() => settings.SaveAiBudget(0.001m));
    }

    // 1094 AC-13: with $0 every request that could cost something is refused.
    [Fact]
    public void Budget_Zero_Refuses()
    {
        new SettingsStore(root).SaveAiBudget(0m);

        Assert.Equal(AiRefusal.OverBudget, Layer(Ok()).Prepare(Test()).Refusal);
    }

    // 1094 AC-14: only prices that differ are stored; going back removes them.
    [Fact]
    public void Prices_StoresOnlyWhatDiffers()
    {
        SettingsStore settings = new SettingsStore(root);
        Assert.Equal([2m, 10m, 4m, 20m, 0.10m, 0.50m, 0.50m, 2.50m], settings.ReadAiCosts().Amounts.Select(a => a!.Value));

        settings.SaveAiPrices(AiPriceList.Of([2m, 10m, 4m, 21.5m, 0.10m, 0.50m, 0.50m, 2.50m]));

        using (JsonDocument json = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "settings.json"))))
        {
            JsonProperty row = Assert.Single(json.RootElement.GetProperty("ai").GetProperty("prices").EnumerateObject());
            JsonProperty price = Assert.Single(row.Value.EnumerateObject());
            Assert.Equal(("claude-opus-5-6", "output", 21.5m), (row.Name, price.Name, price.Value.GetDecimal()));
        }

        Assert.Equal(21.5m, settings.ReadAiCosts().Prices!.Rows[1].Output);
        settings.SaveAiPrices(new AiPriceList(AiPriceList.Defaults));
        Assert.DoesNotContain("prices", File.ReadAllText(Path.Combine(root, "settings.json")), StringComparison.Ordinal);
    }

    // 1094 AC-15: a stored amount that is not valid refuses, before and after the preview, and no default stands in.
    [Theory]
    [InlineData("\"budget\":\"5\"", AiRefusal.BudgetInvalid)]
    [InlineData("\"budget\":null", AiRefusal.BudgetInvalid)]
    [InlineData("\"budget\":-1", AiRefusal.BudgetInvalid)]
    [InlineData("\"budget\":5.001", AiRefusal.BudgetInvalid)]
    [InlineData("\"budget\":10000.01", AiRefusal.BudgetInvalid)]
    [InlineData("\"budget\":1e99", AiRefusal.BudgetInvalid)]
    [InlineData("\"prices\":5", AiRefusal.PriceInvalid)]
    [InlineData("\"prices\":null", AiRefusal.PriceInvalid)]
    [InlineData("\"prices\":{\"claude-opus-5-6\":4}", AiRefusal.PriceInvalid)]
    [InlineData("\"prices\":{\"claude-opus-5-6\":{\"input\":0}}", AiRefusal.PriceInvalid)]
    [InlineData("\"prices\":{\"claude-opus-5-6\":{\"output\":1000.01}}", AiRefusal.PriceInvalid)]
    [InlineData("\"prices\":{\"claude-opus-5-6\":{\"output\":0.00001}}", AiRefusal.PriceInvalid)]
    [InlineData("\"prices\":{\"claude-opus-5-6\":{\"output\":\"20\"}}", AiRefusal.PriceInvalid)]
    [InlineData("\"prices\":{\"gone\":4}", null)]
    public async Task StoredAmount_Invalid_Refused(string stored, object? refusal)
    {
        FakeHttpHandler http = Ok();
        AiRequests layer = Layer(http);
        AiPreview preview = layer.Prepare(Test()).Preview!;
        WriteAi("," + stored);

        Assert.Equal((AiRefusal?)refusal, layer.Prepare(Test()).Refusal);
        Assert.Equal((AiRefusal?)refusal, (await layer.SendAsync(preview).WaitAsync(Wait)).Refusal);

        Assert.Equal(refusal is null ? 1 : 0, http.Requests);
    }

    private async Task AssertFails(FakeHttpHandler http, AiFailure failure, TimeSpan? timeout = null)
    {
        AiRequests layer = Layer(http, timeout);

        AiResult result = await layer.SendAsync(layer.Prepare(Test()).Preview!).WaitAsync(Wait);

        Assert.Null(result.Refusal);
        Assert.Equal(failure, result.Reply!.Failure);
        Assert.Null(result.Reply.Text);
        Assert.Equal(1, http.Requests);
        Assert.Equal([failure], logged);
    }

    // A body without an end that counts the bytes it gave.
    private sealed class EndlessStream : ReadOnlyStream
    {
        public long Given { get; private set; }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            buffer.Span.Fill((byte)' ');
            Given += buffer.Length;
            return ValueTask.FromResult(buffer.Length);
        }
    }

    // A body like the network's: a read waits until it is cancelled.
    private sealed class HangingStream : ReadOnlyStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            await Task.Delay(Timeout.Infinite, token);
            return 0;
        }
    }

    // What the two share: no length, no seeking, asynchronous reads only.
    private abstract class ReadOnlyStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
            ReadAsync(buffer.AsMemory(offset, count), token).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
