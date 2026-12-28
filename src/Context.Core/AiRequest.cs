namespace Context;

/// <summary>
/// What a feature wants to ask Claude (job 1087): its name, the whole text, the most tokens of the reply and the notes
/// the text came from. <see cref="AiRequests.Prepare"/> checks those notes, so a feature hands over every one of them;
/// a request without notes says so through <see cref="WithoutNotes"/>.
/// </summary>
internal sealed class AiRequest
{
    /// <summary>
    /// A request whose text came from <paramref name="sources"/>. Throws <see cref="ArgumentException"/> when there is
    /// none, when <paramref name="feature"/> is blank, or when <paramref name="maxReplyTokens"/> is not positive.
    /// </summary>
    public AiRequest(string feature, string text, int maxReplyTokens, IReadOnlyList<NoteInfo> sources)
        : this(feature, text, maxReplyTokens, sources, allowNone: false)
    {
    }

    private AiRequest(string feature, string text, int maxReplyTokens, IReadOnlyList<NoteInfo> sources, bool allowNone)
    {
        if (string.IsNullOrWhiteSpace(feature))
        {
            throw new ArgumentException("A request needs a feature name.", nameof(feature));
        }

        if (maxReplyTokens <= 0)
        {
            throw new ArgumentException("A request needs a positive number of reply tokens.", nameof(maxReplyTokens));
        }

        if (sources.Count == 0 && !allowNone)
        {
            throw new ArgumentException("A request without notes is made by WithoutNotes.", nameof(sources));
        }

        Feature = feature;
        Text = text;
        MaxReplyTokens = maxReplyTokens;
        Sources = [.. sources];
    }

    /// <summary>The feature's name, a fixed text of the app.</summary>
    public string Feature { get; }

    /// <summary>The whole text, not cleaned yet.</summary>
    public string Text { get; }

    /// <summary>The most tokens of the reply; a model's thinking counts too.</summary>
    public int MaxReplyTokens { get; }

    /// <summary>The notes the text came from; empty only through <see cref="WithoutNotes"/>.</summary>
    public IReadOnlyList<NoteInfo> Sources { get; }

    /// <summary>A request whose text holds nothing from any note.</summary>
    public static AiRequest WithoutNotes(string feature, string text, int maxReplyTokens) =>
        new AiRequest(feature, text, maxReplyTokens, [], allowNone: true);

    /// <summary>Only the type name, so the text never leaks through formatting.</summary>
    public override string ToString() => nameof(AiRequest);
}

/// <summary>Why the layer did not send a request (job 1087); nothing left the computer.</summary>
internal enum AiRefusal
{
    /// <summary>AI is off in this graph.</summary>
    Off,

    /// <summary><c>settings.json</c> can't be read, so nobody knows whether AI is on.</summary>
    SettingsUnreadable,

    /// <summary>This system has no key store.</summary>
    NoKeyStore,

    /// <summary>The key store can't be read, or holds something that is no key.</summary>
    KeyUnreadable,

    /// <summary>No key is stored.</summary>
    NoKey,

    /// <summary>The cleaned text is blank.</summary>
    Blank,

    /// <summary>The cleaned text is longer than <see cref="AiText.MaxLength"/>.</summary>
    TooLong,

    /// <summary>A source is a sealed note.</summary>
    SealedSource,

    /// <summary>A source, or a note above it, is <c>#private</c>.</summary>
    PrivateSource,

    /// <summary>A source, or a note above it, is gone or can't be read.</summary>
    UnreadableSource,

    /// <summary>The text itself holds <c>#private</c>.</summary>
    PrivateText,

    /// <summary>The user has not agreed.</summary>
    NotConfirmed,

    /// <summary>This preview was sent or refused before, or this layer did not make it.</summary>
    Used,

    /// <summary>The request could cost more than this month's budget has left (job 1094).</summary>
    OverBudget,

    /// <summary>The cost log can't be opened for reading or writing, or is no regular file.</summary>
    CostLogUnusable,

    /// <summary>The cost log holds a line that is no valid entry.</summary>
    CostLogDamaged,

    /// <summary>The cost log's lock file can't be opened or written, or is no regular file.</summary>
    CostLockUnusable,

    /// <summary>Another AI request of this graph is still running, in this or another window.</summary>
    Running,

    /// <summary>The stored budget is not valid.</summary>
    BudgetInvalid,

    /// <summary>A stored price is not valid.</summary>
    PriceInvalid,
}

/// <summary>
/// The numbers of a refusal about costs (job 1094): the amounts of <see cref="AiRefusal.OverBudget"/>, exact and in US
/// dollars, or the line of <see cref="AiRefusal.CostLogDamaged"/>.
/// </summary>
internal sealed record AiCostDetail
{
    public AiCostDetail(decimal highest, decimal left, decimal budget)
    {
        Highest = highest;
        Left = left;
        Budget = budget;
    }

    public AiCostDetail(int line)
    {
        Line = line;
    }

    /// <summary>The most the request could cost.</summary>
    public decimal Highest { get; }

    /// <summary>What is left of the month's budget; below 0 when more was spent.</summary>
    public decimal Left { get; }

    public decimal Budget { get; }

    /// <summary>The damaged line, from 1; 0 for any other refusal.</summary>
    public int Line { get; }
}

/// <summary>Why a request that was sent brought no usable reply (job 1087).</summary>
internal enum AiFailure
{
    NoConnection,
    Timeout,

    /// <summary>400.</summary>
    BadRequest,

    /// <summary>401.</summary>
    KeyRejected,

    /// <summary>402.</summary>
    Payment,

    /// <summary>403.</summary>
    Forbidden,

    /// <summary>404.</summary>
    NotFound,

    /// <summary>413.</summary>
    TooLarge,

    /// <summary>429.</summary>
    RateLimited,

    /// <summary>Any 5xx, 529 (overloaded) included.</summary>
    ServerError,

    /// <summary>The model declined to answer (stop reason <c>refusal</c>).</summary>
    Declined,

    /// <summary>The reply was cut off (stop reason <c>max_tokens</c> or <c>model_context_window_exceeded</c>).</summary>
    CutOff,

    /// <summary>
    /// Anything else: a redirect, another status or stop reason, a bad or too long body, a reply without text.
    /// </summary>
    Failed,
}

/// <summary>
/// The exact request the user is asked about (job 1087): the cleaned text, the model, the feature and the names of the
/// source notes. <see cref="AiRequests.SendAsync"/> sends only a preview its own <see cref="AiRequests.Prepare"/>
/// gave, and only once, so a preview made anywhere else sends nothing.
/// </summary>
internal sealed class AiPreview
{
    public AiPreview(AiRequest request, string text, AiModel model)
    {
        Feature = request.Feature;
        MaxReplyTokens = request.MaxReplyTokens;
        SourceNames = [.. request.Sources.Select(s => s.Name)];
        Text = text;
        Model = model;
    }

    public string Feature { get; }

    /// <summary>The cleaned text, character by character what is sent.</summary>
    public string Text { get; }

    public AiModel Model { get; }

    public int MaxReplyTokens { get; }

    /// <summary>The full names of the source notes (outside text, not cleaned).</summary>
    public IReadOnlyList<string> SourceNames { get; }

    /// <summary>Only the type name, so the text never leaks through formatting.</summary>
    public override string ToString() => nameof(AiPreview);
}

/// <summary>What <see cref="AiRequests.Prepare"/> gives (job 1087): a preview to ask about, or why there is none.</summary>
internal sealed class AiPrepared
{
    public AiPrepared(AiPreview preview)
    {
        Preview = preview;
    }

    public AiPrepared(AiRefusal refusal, AiCostDetail? detail = null)
    {
        Refusal = refusal;
        Detail = detail;
    }

    /// <summary>The preview, or <c>null</c> when the request was refused.</summary>
    public AiPreview? Preview { get; }

    /// <summary>The reason, or <c>null</c> when there is a preview.</summary>
    public AiRefusal? Refusal { get; }

    /// <summary>The numbers of a refusal about costs, or <c>null</c>.</summary>
    public AiCostDetail? Detail { get; }
}

/// <summary>
/// How a sent request ended (job 1087): the reply's text, or the failure. The text comes from outside: whoever shows
/// or stores it cleans it first.
/// </summary>
internal sealed class AiReply
{
    public AiReply(string text)
    {
        Text = text;
    }

    public AiReply(AiFailure failure)
    {
        Failure = failure;
    }

    /// <summary>The whole reply, or <c>null</c> when there is a <see cref="Failure"/>.</summary>
    public string? Text { get; }

    public AiFailure? Failure { get; }

    /// <summary>Only the type name, so the text never leaks through formatting.</summary>
    public override string ToString() => nameof(AiReply);
}

/// <summary>The tokens a reply was billed for (job 1094); input tokens include those written to or read from a cache.</summary>
internal sealed record AiUsage
{
    public AiUsage(long inputTokens, long outputTokens)
    {
        InputTokens = inputTokens;
        OutputTokens = outputTokens;
    }

    /// <summary>The request cost nothing.</summary>
    public static AiUsage None { get; } = new AiUsage(0, 0);

    public long InputTokens { get; }

    public long OutputTokens { get; }
}

/// <summary>What <see cref="ClaudeClient.SendAsync"/> gives (job 1094): how the request ended and what it used.</summary>
internal sealed class AiSent
{
    public AiSent(AiReply reply, AiUsage? usage)
    {
        Reply = reply;
        Usage = usage;
    }

    public AiReply Reply { get; }

    /// <summary>The tokens to pay for, or <c>null</c> when nobody knows them.</summary>
    public AiUsage? Usage { get; }

    /// <summary>Only the type name, so the text never leaks through formatting.</summary>
    public override string ToString() => nameof(AiSent);
}

/// <summary>What <see cref="AiRequests.SendAsync"/> gives (job 1087): a refusal (nothing was sent), or the reply.</summary>
internal sealed class AiResult
{
    public AiResult(AiRefusal refusal, AiCostDetail? detail = null)
    {
        Refusal = refusal;
        Detail = detail;
    }

    public AiResult(AiReply reply)
    {
        Reply = reply;
    }

    /// <summary>Why nothing was sent, or <c>null</c> when the request went out.</summary>
    public AiRefusal? Refusal { get; }

    /// <summary>The numbers of a refusal about costs, or <c>null</c>.</summary>
    public AiCostDetail? Detail { get; }

    /// <summary>How the request that went out ended, or <c>null</c> when nothing was sent.</summary>
    public AiReply? Reply { get; }

    /// <summary>Only the type name, so the text never leaks through formatting.</summary>
    public override string ToString() => nameof(AiResult);
}
