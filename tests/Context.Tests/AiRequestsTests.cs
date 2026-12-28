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

    public AiRequestsTests()
    {
        Directory.CreateDirectory(root);
        new SettingsStore(root).SaveAiEnabled(true);
    }

    public void Dispose() => Directory.Delete(root, recursive: true);

    private AiRequests Layer(HttpMessageHandler handler, TimeSpan? timeout = null) =>
        new AiRequests(
            new NoteStore(root), new SettingsStore(root), store, handler, timeout ?? TimeSpan.FromMinutes(2), logged.Add);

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
            new NoteStore(root), new SettingsStore(root), store, FakeHttpHandler.Throw(), Wait, _ => throw new IOException("log"));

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
