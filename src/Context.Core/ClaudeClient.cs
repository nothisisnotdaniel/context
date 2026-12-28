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

    /// <summary>
    /// The most bytes of an answer that are read (4 MiB), error answers too; a longer one is
    /// <see cref="AiFailure.Failed"/>. The longest reply of a model takes far less.
    /// </summary>
    public const int MaxBodyBytes = 4 * 1024 * 1024;

    // A token count above this is no real one.
    private const long MaxTokens = 100_000_000;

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

    /// <summary>
    /// The package's client for one request. Every option it would read from the environment is set, except
    /// <c>ANTHROPIC_CUSTOM_HEADERS</c>: that variable can still add headers, but change neither host nor body.
    /// </summary>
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
    /// Never throws. Only <see cref="AiRequests"/> calls it, after its budget check (job 1094).
    /// </summary>
    public async Task<AiSent> SendAsync(string key, AiModel model, string text, int maxReplyTokens)
    {
        // The package's timeout may end with the headers; this one covers the body too.
        using CancellationTokenSource limit = new CancellationTokenSource(timeout);
        CappedHandler capped = new CappedHandler(handler);
        AiUsage? usage = null;
        try
        {
            using AnthropicClient client = CreateClient(capped, key, timeout);
            MessageCreateParams parameters = new MessageCreateParams
            {
                Model = model.Id,
                MaxTokens = maxReplyTokens,
                Messages = [new UserMessageParam(text)],
            };
            Message message = await client.Messages.Create(parameters, limit.Token).ConfigureAwait(false);
            usage = UsageOf(message);
            return Sent(ReplyOf(message));
        }
        catch (Exception) when (capped.Exceeded)
        {
            return Sent(new AiReply(AiFailure.Failed));
        }
        catch (Exception e) when (limit.IsCancellationRequested)
        {
            return Sent(new AiReply(AiFailure.Timeout), e);
        }
        catch (Exception e)
        {
            return Sent(new AiReply(FailureOf(e)), e);
        }

        // The status decides first: an error or redirect cost nothing, whatever became of its body.
        AiSent Sent(AiReply reply, Exception? error = null)
        {
            bool free = capped.Status is { } status ? status is < 200 or > 299 : NeverConnected(error);
            return new AiSent(reply, free ? AiUsage.None : usage);
        }
    }

    // True when the request can't have reached the server, because no connection was made.
    private static bool NeverConnected(Exception? error)
    {
        for (Exception? e = error; e is not null; e = e.InnerException)
        {
            if (e is HttpRequestException
                {
                    HttpRequestError: HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError
                        or HttpRequestError.SecureConnectionError,
                })
            {
                return true;
            }
        }

        return false;
    }

    // The tokens of the reply, or null when they are missing or no sensible numbers (the package throws for some).
    private static AiUsage? UsageOf(Message message)
    {
        try
        {
            Usage usage = message.Usage;
            long[] input = [usage.InputTokens, usage.CacheCreationInputTokens ?? 0, usage.CacheReadInputTokens ?? 0];
            return input.Append(usage.OutputTokens).All(t => t is >= 0 and <= MaxTokens)
                ? new AiUsage(input.Sum(), usage.OutputTokens)
                : null;
        }
        catch (Exception)
        {
            return null;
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

    /// <summary>
    /// Reads each answer itself, at most <see cref="MaxBodyBytes"/> of it, before the package sees it, because the
    /// package reads a body of any size. A longer one throws and sets <see cref="Exceeded"/>. Made for one request and
    /// never disposed, since that would dispose the app's handler too.
    /// </summary>
    private sealed class CappedHandler : DelegatingHandler
    {
        public CappedHandler(HttpMessageHandler inner)
            : base(inner)
        {
        }

        /// <summary>True once an answer was longer than allowed.</summary>
        public bool Exceeded { get; private set; }

        /// <summary>The status of the answer, set before its body is read; <c>null</c> while there is none.</summary>
        public int? Status { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            HttpResponseMessage response = await base.SendAsync(request, cancel).ConfigureAwait(false);
            Status = (int)response.StatusCode;
            try
            {
                using HttpContent content = response.Content;
                ByteArrayContent read = new ByteArrayContent(await ReadBody(content, cancel).ConfigureAwait(false));
                read.Headers.ContentType = content.Headers.ContentType;
                response.Content = read;
                return response;
            }
            catch (Exception)
            {
                response.Dispose();
                throw;
            }
        }

        private async Task<byte[]> ReadBody(HttpContent content, CancellationToken cancel)
        {
            await using Stream stream = await content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
            using MemoryStream body = new MemoryStream();
            byte[] buffer = new byte[16 * 1024];
            int read;
            while ((read = await stream.ReadAsync(buffer, cancel).ConfigureAwait(false)) > 0)
            {
                if (body.Length + read > MaxBodyBytes)
                {
                    Exceeded = true;
                    throw new InvalidDataException("The answer is too long.");
                }

                body.Write(buffer, 0, read);
            }

            return body.ToArray();
        }
    }
}
