using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Messages;

namespace Context;

/// <summary>
/// The one place that talks to the Claude API (job 1087), through Anthropic's own package, which no other file names.
/// One call sends one request to <see cref="Address"/>: the package's retries and telemetry are off, and the address is
/// fixed because the package would take another one from an environment variable. Its exceptions hold the server's
/// text, so they become an <see cref="AiFailure"/> here and go no further.
/// </summary>
internal sealed class ClaudeClient
{
    /// <summary>The only host the key and a text ever go to.</summary>
    public const string Address = "https://api.anthropic.com";

    private readonly HttpMessageHandler handler;
    private readonly TimeSpan timeout;

    public ClaudeClient(HttpMessageHandler handler, TimeSpan timeout)
    {
        this.handler = handler;
        this.timeout = timeout;
    }

    /// <summary>
    /// The app's handler: <see cref="DevOpsLookup.CreateHandler()"/>'s rules (no redirects, cookies, credentials or
    /// proxy, and the guarded connect step), so the key never goes to another host.
    /// </summary>
    public static SocketsHttpHandler CreateHandler() => DevOpsLookup.CreateHandler();

    /// <summary>The package's client for one request. Every option it would read from the environment is set.</summary>
    internal static AnthropicClient CreateClient(HttpMessageHandler handler, string key, TimeSpan timeout) =>
        new AnthropicClient
        {
            HttpClient = new HttpClient(handler, disposeHandler: false) { Timeout = System.Threading.Timeout.InfiniteTimeSpan },
            ApiKey = key,
            BaseUrl = Address,
            MaxRetries = 0,
            OpenTelemetry = false,
            Timeout = timeout,
        };

    /// <summary>
    /// Sends <paramref name="text"/> as the one user message to <paramref name="model"/>, without a system prompt.
    /// Never throws.
    /// </summary>
    public async Task<AiReply> SendAsync(string key, AiModel model, string text, int maxReplyTokens)
    {
        // The package's timeout may end with the headers; this one covers the body too.
        using CancellationTokenSource limit = new CancellationTokenSource(timeout);
        try
        {
            using AnthropicClient client = CreateClient(handler, key, timeout);
            MessageCreateParams parameters = new MessageCreateParams
            {
                Model = model.Id,
                MaxTokens = maxReplyTokens,
                Messages = [new UserMessageParam(text)],
            };
            Message message = await client.Messages.Create(parameters, limit.Token).ConfigureAwait(false);
            return ReplyOf(message);
        }
        catch (Exception) when (limit.IsCancellationRequested)
        {
            return new AiReply(AiFailure.Timeout);
        }
        catch (Exception e)
        {
            return new AiReply(FailureOf(e));
        }
    }

    // Only a finished reply with text is a success.
    private static AiReply ReplyOf(Message message)
    {
        switch (message.StopReason?.Raw())
        {
            case "refusal":
                return new AiReply(AiFailure.Declined);
            case "max_tokens":
            case "model_context_window_exceeded":
                return new AiReply(AiFailure.CutOff);
            case "end_turn":
                break;
            default:
                return new AiReply(AiFailure.Failed);
        }

        List<string> parts = [];
        foreach (ContentBlock block in message.Content)
        {
            if (block.TryPickText(out TextBlock? part))
            {
                parts.Add(part.Text);
            }
        }

        string text = string.Concat(parts);
        return string.IsNullOrWhiteSpace(text) ? new AiReply(AiFailure.Failed) : new AiReply(text);
    }

    private static AiFailure FailureOf(Exception exception) => exception switch
    {
        AnthropicApiException api => FailureOf((int)api.StatusCode),
        OperationCanceledException or TimeoutException => AiFailure.Timeout,
        AnthropicIOException or HttpRequestException or IOException => AiFailure.NoConnection,
        _ => AiFailure.Failed,
    };

    private static AiFailure FailureOf(int status) => status switch
    {
        400 => AiFailure.BadRequest,
        401 => AiFailure.KeyRejected,
        402 => AiFailure.Payment,
        403 => AiFailure.Forbidden,
        404 => AiFailure.NotFound,
        413 => AiFailure.TooLarge,
        429 => AiFailure.RateLimited,
        >= 500 and <= 599 => AiFailure.ServerError,
        _ => AiFailure.Failed,
    };
}
