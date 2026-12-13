using System.Text.Json;

namespace Context.Tests;

/// <summary>The command bar's message handler with a recording Context hook and a held close pause (job 282).</summary>
public sealed class CommandBarHostTests
{
    // The bound on every await of work the test holds; it passes at once when the code is right.
    private static readonly TimeSpan HeldWorkTimeout = TimeSpan.FromSeconds(30);

    private readonly CommandBarContext context = new CommandBarContext();
    private readonly List<string> sent = [];
    private readonly List<string> calls = [];
    private readonly TaskCompletionSource pause = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CommandBarHost host;
    private int closeRequests;
    private int pauses;
    private TimeSpan pauseAsked;

    public CommandBarHostTests()
    {
        host = new CommandBarHost(context, Delay);
        host.Send += json =>
        {
            lock (sent)
            {
                sent.Add(json);
            }
        };
        host.CloseRequested += () => Interlocked.Increment(ref closeRequests);
    }

    // What the recording hook answers.
    private CommandBarResult HookResult { get; set; } = CommandBarResult.Done("Added: x");

    // When set, the recording hook waits for it before it answers.
    private Task? HookHold { get; set; }

    private List<string> Sent
    {
        get
        {
            lock (sent)
            {
                return sent.ToList();
            }
        }
    }

    private List<string> Calls
    {
        get
        {
            lock (calls)
            {
                return calls.ToList();
            }
        }
    }

    // Registers the hook that records every line it gets and answers HookResult.
    private void RegisterHook() => context.Register(async line =>
    {
        lock (calls)
        {
            calls.Add(line);
        }

        if (HookHold is { } hold)
        {
            await hold.ConfigureAwait(false);
        }

        return HookResult;
    });

    private Task Delay(TimeSpan span)
    {
        pauseAsked = span;
        Interlocked.Increment(ref pauses);
        return pause.Task;
    }

    private static string Run(string line) => JsonSerializer.Serialize(new { type = "run", line });

    private static string Complete(string line) => JsonSerializer.Serialize(new { type = "complete", line });

    private static (string Type, string Kind, string Text) Parse(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        string type = root.GetProperty("type").GetString()!;
        string kind = root.TryGetProperty("kind", out JsonElement k) ? k.GetString()! : string.Empty;
        string text = root.TryGetProperty("text", out JsonElement t) ? t.GetString()! : string.Empty;
        return (type, kind, text);
    }

    // AC-7: an ok result shows, and the bar closes only after the pause the test completes.
    [Fact]
    public async Task Run_Ok_ClosesAfterThePause()
    {
        RegisterHook();
        HookResult = CommandBarResult.Done("Added: x\nmore");

        Task running = host.Receive(Run("todo today x"));

        Assert.Equal([("result", "ok", "Added: x more")], Sent.Select(Parse));
        Assert.False(running.IsCompleted);
        Assert.Equal(0, Volatile.Read(ref closeRequests));
        Assert.Equal(CommandBarHost.CloseDelay, pauseAsked);
        Assert.Equal(TimeSpan.FromSeconds(1.5), pauseAsked);

        pause.SetResult();
        await running.WaitAsync(HeldWorkTimeout);

        Assert.Equal("close", Parse(Sent[^1]).Type);
        Assert.Equal(1, Volatile.Read(ref closeRequests));
        Assert.Equal(1, host.Runs);
    }

    // AC-7: an error stays: no pause, no close.
    [Fact]
    public async Task Run_Error_StaysOpen()
    {
        RegisterHook();
        HookResult = CommandBarResult.Error("Can't add the todo.");

        await host.Receive(Run("todo today x"));

        Assert.Equal([("result", "error", "Can't add the todo.")], Sent.Select(Parse));
        Assert.Equal(0, Volatile.Read(ref pauses));
        Assert.Equal(0, Volatile.Read(ref closeRequests));
    }

    // AC-7: a second run while one is running is ignored.
    [Fact]
    public async Task Run_WhileRunning_IsIgnored()
    {
        TaskCompletionSource held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        RegisterHook();
        HookHold = held.Task;
        HookResult = CommandBarResult.Error("bad");

        Task first = host.Receive(Run("note a"));
        await host.Receive(Run("note b")).WaitAsync(HeldWorkTimeout);

        Assert.Equal(["note a"], Calls);
        held.SetResult();
        await first.WaitAsync(HeldWorkTimeout);

        Assert.Equal(["note a"], Calls);
        Assert.Single(Sent);

        await host.Receive(Run("note b"));
        Assert.Equal(["note a", "note b"], Calls);
    }

    // AC-7: the close pause counts as running too.
    [Fact]
    public async Task Run_DuringThePause_IsIgnored()
    {
        RegisterHook();

        Task first = host.Receive(Run("note a"));
        await host.Receive(Run("note b")).WaitAsync(HeldWorkTimeout);

        Assert.Equal(["note a"], Calls);
        pause.SetResult();
        await first.WaitAsync(HeldWorkTimeout);
    }

    // AC-7: close (Esc or blur) runs nothing and closes.
    [Fact]
    public async Task Close_RunsNothing()
    {
        RegisterHook();

        await host.Receive("{\"type\":\"close\"}");

        Assert.Empty(Calls);
        Assert.Equal([("close", "", "")], Sent.Select(Parse));
        Assert.Equal(1, Volatile.Read(ref closeRequests));
    }

    // AC-1 and 632 AC-10: a refused line shows its text and runs nothing; a line that is no Context command is
    // refused with the unknown text.
    [Theory]
    [InlineData("   ", CommandBarRouter.EmptyText)]
    [InlineData("tm a", CommandBarRouter.UnknownText)]
    [InlineData("status", CommandBarRouter.UnknownText)]
    [InlineData("cp 1 x", CommandBarRouter.UnknownText)]
    [InlineData("a", CommandBarRouter.UnknownText)]
    public async Task Run_RefusedLine_ShowsError(string line, string text)
    {
        RegisterHook();

        await host.Receive(Run(line));

        Assert.Empty(Calls);
        Assert.Equal([("result", "error", text)], Sent.Select(Parse));
        Assert.Equal(0, Volatile.Read(ref pauses));
    }

    [Fact]
    public async Task Run_TooLong_ShowsError()
    {
        RegisterHook();

        await host.Receive(Run("note " + new string('x', CommandBarRouter.MaxLineLength)));

        Assert.Empty(Calls);
        Assert.Equal([("result", "error", CommandBarRouter.TooLongText)], Sent.Select(Parse));
    }

    [Fact]
    public void Shorten_NeverSplitsASurrogatePair()
    {
        string text = new string('x', CommandBarHost.MaxResultLength - 1) + "\U0001F600" + "tail";

        Assert.Equal(new string('x', CommandBarHost.MaxResultLength - 1) + "…", CommandBarHost.Shorten(text));
    }

    // AC-5: with no hook the bar says Context isn't ready.
    [Fact]
    public async Task Run_ContextLine_NoHook_IsNotReady()
    {
        await host.Receive(Run("todo today x"));

        Assert.Equal([("result", "error", "Context isn't ready yet.")], Sent.Select(Parse));
    }

    [Fact]
    public async Task Run_ContextLine_GoesToTheHook()
    {
        RegisterHook();
        HookResult = CommandBarResult.Error("Added:\nx " + new string('y', 300));

        await host.Receive(Run("  note hello  "));

        Assert.Equal(["note hello"], Calls);
        (string type, string kind, string text) = Parse(Assert.Single(Sent));
        Assert.Equal(("result", "error"), (type, kind));
        Assert.StartsWith("Added: x y", text, StringComparison.Ordinal);
        Assert.Equal(CommandBarHost.MaxResultLength + 1, text.Length);
    }

    [Fact]
    public async Task Run_ContextHookThrows_IsNotReady()
    {
        context.Register(_ => throw new InvalidOperationException("gone"));

        await host.Receive(Run("capture x"));

        Assert.Equal([("result", "error", CommandBarContext.NotReadyText)], Sent.Select(Parse));
    }

    [Fact]
    public async Task Run_UnregisteredHook_IsNotReady()
    {
        Func<string, Task<CommandBarResult>> hook = _ => Task.FromResult(CommandBarResult.Done("Added: x"));
        context.Register(hook);
        context.Unregister(hook);

        await host.Receive(Run("todo today x"));

        Assert.Equal([("result", "error", CommandBarContext.NotReadyText)], Sent.Select(Parse));
    }

    // AC-6 and 632 AC-10: complete answers with the router's suggestions, only the three Context commands.
    [Fact]
    public async Task Complete_SendsSuggestions()
    {
        RegisterHook();

        await host.Receive(Complete("no"));
        await host.Receive(Complete("cp 12"));

        List<string> answers = Sent;
        Assert.Equal(2, answers.Count);
        using JsonDocument document = JsonDocument.Parse(answers[0]);
        Assert.Equal("suggestions", document.RootElement.GetProperty("type").GetString());
        List<JsonElement> items = document.RootElement.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal("note ", items[0].GetProperty("line").GetString());
        Assert.Equal("note", items[0].GetProperty("label").GetString());
        Assert.All(items, i => Assert.Contains(i.GetProperty("label").GetString(), new[] { "todo", "note", "capture" }));
        Assert.Contains("\"items\":[]", answers[1], StringComparison.Ordinal);
        Assert.Empty(Calls);
    }

    [Fact]
    public void Focus_SendsFocus()
    {
        host.Focus();

        Assert.Equal([("focus", "", "")], Sent.Select(Parse));
    }

    // AC-9: malformed, unknown or oversize messages get no answer and run nothing.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    [InlineData("\"run\"")]
    [InlineData("{}")]
    [InlineData("{\"type\":1,\"line\":\"note a\"}")]
    [InlineData("{\"type\":\"run\"}")]
    [InlineData("{\"type\":\"run\",\"line\":5}")]
    [InlineData("{\"type\":\"run\",\"line\":[\"note a\"]}")]
    [InlineData("{\"type\":\"complete\",\"line\":null}")]
    [InlineData("{\"type\":\"delete\",\"line\":\"note a\"}")]
    [InlineData("{\"type\":\"RUN\",\"line\":\"note a\"}")]
    [InlineData("{\"type\":\"run\",\"line\":\"note a\"")]
    public async Task Receive_BadMessage_IsIgnored(string? json)
    {
        RegisterHook();

        await host.Receive(json);

        Assert.Empty(Sent);
        Assert.Empty(Calls);
        Assert.Equal(0, Volatile.Read(ref closeRequests));
    }

    [Fact]
    public async Task Receive_OverFourKiB_IsIgnored()
    {
        RegisterHook();
        string padding = new string(' ', CommandBarHost.MaxMessageBytes);
        string json = "{\"type\":\"run\",\"line\":\"note a\"}" + padding;

        await host.Receive(json);

        Assert.Equal(4096, CommandBarHost.MaxMessageBytes);
        Assert.Empty(Sent);
        Assert.Empty(Calls);
    }

    [Fact]
    public async Task Receive_AtFourKiB_Runs()
    {
        RegisterHook();
        HookResult = CommandBarResult.Error("x");
        string head = "{\"type\":\"run\",\"line\":\"note a\"}";
        string json = head + new string(' ', CommandBarHost.MaxMessageBytes - head.Length);

        await host.Receive(json);

        Assert.Equal(["note a"], Calls);
    }

    [Fact]
    public async Task Send_Throwing_NeverEscapes()
    {
        CommandBarHost throwing = new CommandBarHost(context, _ => Task.CompletedTask);
        throwing.Send += _ => throw new InvalidOperationException("window gone");
        throwing.CloseRequested += () => throw new InvalidOperationException("window gone");
        RegisterHook();

        await throwing.Receive(Run("note a"));
        await throwing.Receive("{\"type\":\"close\"}");

        Assert.Equal(1, throwing.Runs);
        Assert.Equal(["note a"], Calls);
    }
}
