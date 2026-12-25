using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Context;

/// <summary>
/// The one Azure DevOps address of the desktop's work item status (job 992): a cloud organization, optionally with a
/// project, over HTTPS only.
/// </summary>
internal static class DevOpsUrl
{
    /// <summary>The longest URL that is accepted.</summary>
    public const int MaxLength = 400;

    private const string Scheme = "https://";
    private const string AzureHost = "dev.azure.com";
    private const string VisualStudioSuffix = ".visualstudio.com";

    /// <summary>
    /// True for <c>https://dev.azure.com/&lt;org&gt;[/&lt;project&gt;]</c> (host exactly <c>dev.azure.com</c>) and
    /// <c>https://&lt;org&gt;.visualstudio.com[/&lt;project&gt;]</c>, ASCII case ignored in the scheme and the host, at
    /// most <see cref="MaxLength"/> characters of printable ASCII (other characters of a project name come
    /// percent-encoded, as a browser copies them), without whitespace, user info, a port, a query, a fragment or a dot
    /// segment, and with at most one trailing <c>/</c>. <paramref name="url"/> is then the address without the trailing
    /// <c>/</c> and with the host in lower case; otherwise it is <c>null</c>.
    /// </summary>
    public static bool TryParse(string? text, out Uri url)
    {
        // Null on every false path; a true return always sets it (no nullable attribute, so Core names no
        // diagnostics namespace, as CLAUDE.md's Launcher rule asks).
        url = null!;
        if (string.IsNullOrEmpty(text)
            || text.Length > MaxLength
            || !text.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase)
            || text.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c > '~')
            || text.Contains('?', StringComparison.Ordinal)
            || text.Contains('#', StringComparison.Ordinal)
            || text.Contains('\\', StringComparison.Ordinal)
            || text.Contains('@', StringComparison.Ordinal))
        {
            return false;
        }

        string rest = text[Scheme.Length..];
        int slash = rest.IndexOf('/', StringComparison.Ordinal);
        string host = (slash < 0 ? rest : rest[..slash]).ToLowerInvariant();
        string path = slash < 0 ? string.Empty : rest[slash..];
        if (!host.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '.'))
        {
            return false;
        }

        int maxSegments;
        if (host == AzureHost)
        {
            maxSegments = 2;
        }
        else if (host.EndsWith(VisualStudioSuffix, StringComparison.Ordinal)
            && IsLabel(host[..^VisualStudioSuffix.Length]))
        {
            maxSegments = 1;
        }
        else
        {
            return false;
        }

        if (path.EndsWith('/'))
        {
            path = path[..^1];
        }

        string[] segments = path.Length == 0 ? [] : path[1..].Split('/');
        int minSegments = host == AzureHost ? 1 : 0;
        if (segments.Length < minSegments || segments.Length > maxSegments || !segments.All(IsSegment))
        {
            return false;
        }

        string built = Scheme + host + string.Concat(segments.Select(s => "/" + s));
        if (!Uri.TryCreate(built, UriKind.Absolute, out Uri? parsed)
            || parsed.Scheme != Uri.UriSchemeHttps
            || parsed.HostNameType != UriHostNameType.Dns
            || !string.Equals(parsed.Host, host, StringComparison.Ordinal)
            || !parsed.IsDefaultPort
            || parsed.UserInfo.Length != 0
            || parsed.Query.Length != 0
            || parsed.Fragment.Length != 0)
        {
            return false;
        }

        url = parsed;
        return true;
    }

    // One DNS label: 1 to 63 of a-z, 0-9 and '-', not starting or ending with '-'.
    private static bool IsLabel(string label) =>
        label.Length is > 0 and <= 63
        && label[0] != '-'
        && label[^1] != '-'
        && label.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-');

    // A non-empty path segment that is no dot segment, also when it is percent-encoded, and holds no encoded slash.
    private static bool IsSegment(string segment)
    {
        if (segment.Length == 0)
        {
            return false;
        }

        string decoded;
        try
        {
            decoded = Uri.UnescapeDataString(segment);
        }
        catch (UriFormatException)
        {
            return false;
        }

        return decoded is not ("." or "..")
            && !decoded.Contains('/', StringComparison.Ordinal)
            && !decoded.Contains('\\', StringComparison.Ordinal)
            && !decoded.Any(char.IsControl);
    }
}

/// <summary>How a work item status lookup ended (job 992).</summary>
internal enum DevOpsStatusKind
{
    /// <summary>The work item was found: its title, state and assignee are set.</summary>
    Found,

    /// <summary>The Azure DevOps setting is off (or unreadable): nothing was read or asked.</summary>
    Off,

    /// <summary>The stored URL is not a cloud Azure DevOps address: nothing was asked.</summary>
    BadUrl,

    /// <summary>No token is stored.</summary>
    NoToken,

    /// <summary>
    /// The stored token was saved for another URL than the one in the setting: nothing was asked, so the token never
    /// reaches an organization it was not saved for.
    /// </summary>
    TokenOtherUrl,

    /// <summary>This system has no key store for the token.</summary>
    NoKeyStore,

    /// <summary>The key store could not be read.</summary>
    TokenUnreadable,

    /// <summary>Azure DevOps did not answer within the timeout.</summary>
    Timeout,

    /// <summary>Azure DevOps answered 401 or 403.</summary>
    Refused,

    /// <summary>Azure DevOps answered 404.</summary>
    NotFound,

    /// <summary>Anything else: another status, a redirect, a body that is not JSON or too large, a network error.</summary>
    Failed,
}

/// <summary>
/// A work item's Azure DevOps status (job 992): the kind and, for <see cref="DevOpsStatusKind.Found"/>, the raw title,
/// state and assignee (each at most <see cref="MaxFieldLength"/> characters, never cleaned or encoded).
/// </summary>
internal sealed record DevOpsStatus
{
    /// <summary>The most characters kept of the title, the state and the assignee.</summary>
    public const int MaxFieldLength = 500;

    /// <summary>The assignee of a found work item that has none.</summary>
    public const string Unassigned = "Unassigned";

    public DevOpsStatus(DevOpsStatusKind kind, int item, string title = "", string state = "", string assignee = "")
    {
        Kind = kind;
        Item = item;
        Title = Cap(title);
        State = Cap(state);
        Assignee = Cap(assignee);
    }

    public DevOpsStatusKind Kind { get; }

    /// <summary>The work item number that was looked up.</summary>
    public int Item { get; }

    public string Title { get; }

    public string State { get; }

    public string Assignee { get; }

    /// <summary>Only the type name, so the raw text never leaks through formatting.</summary>
    public override string ToString() => nameof(DevOpsStatus);

    private static string Cap(string text)
    {
        if (text.Length <= MaxFieldLength)
        {
            return text;
        }

        int cut = char.IsHighSurrogate(text[MaxFieldLength - 1]) ? MaxFieldLength - 1 : MaxFieldLength;
        return text[..cut];
    }
}

/// <summary>The key store item of the Azure DevOps personal access token (job 992).</summary>
internal static class DevOpsTokenNames
{
    /// <summary>The macOS Keychain service of the generic password that holds the token.</summary>
    public const string MacService = "Context Azure DevOps token";

    /// <summary>The Windows Credential Manager target that holds the token.</summary>
    public const string WindowsTarget = "Context/AzureDevOpsToken";
}

/// <summary>
/// The key store entry of the Azure DevOps token (job 992): the canonical URL it was saved for, one space, the token.
/// Neither a <see cref="DevOpsUrl"/> address nor a stored token holds whitespace, so the first space splits them. A
/// token is sent only to the URL it was saved with, so a graph folder whose <c>settings.json</c> names another
/// organization never gets it.
/// </summary>
internal static class DevOpsTokenEntry
{
    /// <summary>The entry that binds <paramref name="token"/> to <paramref name="url"/> (a <see cref="DevOpsUrl"/> address).</summary>
    public static string Format(Uri url, string token) => url.AbsoluteUri + " " + token;

    /// <summary>
    /// The token of <paramref name="stored"/> when it was saved for <paramref name="url"/> (compared as canonical
    /// <see cref="DevOpsUrl"/> addresses, ordinal), otherwise <c>null</c>: another URL, a bare token without a URL, or
    /// any other shape.
    /// </summary>
    public static string? TokenFor(string? stored, Uri url)
    {
        if (string.IsNullOrEmpty(stored))
        {
            return null;
        }

        int space = stored.IndexOf(' ', StringComparison.Ordinal);
        if (space <= 0 || space == stored.Length - 1)
        {
            return null;
        }

        string token = stored[(space + 1)..];
        if (token.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))
            || !DevOpsUrl.TryParse(stored[..space], out Uri saved)
            || !DevOpsUrl.TryParse(url.OriginalString, out Uri asked)
            || !string.Equals(saved.AbsoluteUri, asked.AbsoluteUri, StringComparison.Ordinal))
        {
            return null;
        }

        return token;
    }
}

/// <summary>
/// Reads one Azure DevOps work item's title, state and assignee (job 992): one GET of the work item API with the
/// personal access token from the key store as Basic auth, read at lookup time only. Nothing is ever written to Azure
/// DevOps. At most <see cref="MaxBodyBytes"/> of the body are read, every lookup ends within the timeout, and found
/// items are kept for <see cref="CacheTime"/> (failures never). Concurrent lookups of one item share one request. No
/// result, error or log ever holds the token or a server text.
/// </summary>
internal sealed class DevOpsLookup
{
    /// <summary>The most bytes of an answer that are read (64 KiB).</summary>
    public const int MaxBodyBytes = 64 * 1024;

    /// <summary>How long a found item is kept.</summary>
    public static readonly TimeSpan CacheTime = TimeSpan.FromMinutes(5);

    private const string Fields = "System.Title,System.State,System.AssignedTo";

    private readonly HttpClient client;
    private readonly ILicenceStore token;
    private readonly Func<DateTime> utcNow;
    private readonly TimeSpan timeout;
    private readonly object gate = new();
    private readonly Dictionary<(string Base, int Item), (DevOpsStatus Status, DateTime At)> cache = [];
    private readonly Dictionary<(string Base, int Item), Task<DevOpsStatus>> running = [];
    private long generation;

    public DevOpsLookup(HttpMessageHandler handler, ILicenceStore token, Func<DateTime> utcNow, TimeSpan timeout)
    {
        client = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
        this.token = token;
        this.utcNow = utcNow;
        this.timeout = timeout;
    }

    /// <summary>
    /// The app's handler for the lookup: no cookies, no credentials, never the system proxy, no pre-authentication and
    /// no redirects (a 3xx is <see cref="DevOpsStatusKind.Failed"/>, so the token never follows one), and
    /// <see cref="PageTitleFetcher"/>'s connect step, which connects only to an address
    /// <see cref="TitleAddress.IsRefused"/> allows.
    /// </summary>
    public static SocketsHttpHandler CreateHandler() =>
        CreateHandler(endPoint => TitleAddress.IsRefused(endPoint.Address));

    /// <summary><see cref="CreateHandler()"/> with the check <paramref name="refused"/> (tests let one port through).</summary>
    internal static SocketsHttpHandler CreateHandler(Func<IPEndPoint, bool> refused) =>
        new SocketsHttpHandler
        {
            UseCookies = false,
            Credentials = null,
            UseProxy = false,
            PreAuthenticate = false,
            AllowAutoRedirect = false,
            ConnectCallback = (context, cancel) => PageTitleFetcher.Connect(context.DnsEndPoint, refused, cancel),
        };

    /// <summary>Forgets every kept item, so the next lookup asks again (after a token or URL change).</summary>
    public void ClearCache()
    {
        lock (gate)
        {
            generation++;
            cache.Clear();
            running.Clear();
        }
    }

    /// <summary>
    /// The status of work item <paramref name="item"/> at <paramref name="baseUrl"/> (a <see cref="DevOpsUrl"/>
    /// address): a kept found item younger than <see cref="CacheTime"/>, else the key store is read
    /// (<see cref="DevOpsStatusKind.NoKeyStore"/>, <see cref="DevOpsStatusKind.TokenUnreadable"/>,
    /// <see cref="DevOpsStatusKind.NoToken"/>, and <see cref="DevOpsStatusKind.TokenOtherUrl"/> when the stored token was
    /// saved for another URL, see <see cref="DevOpsTokenEntry"/>) and one GET is sent. Never throws.
    /// </summary>
    public async Task<DevOpsStatus> LookupAsync(Uri baseUrl, int item, CancellationToken cancellationToken)
    {
        try
        {
            if (item <= 0)
            {
                return new DevOpsStatus(DevOpsStatusKind.Failed, item);
            }

            if (!DevOpsUrl.TryParse(baseUrl.OriginalString, out Uri? checkedUrl))
            {
                return new DevOpsStatus(DevOpsStatusKind.BadUrl, item);
            }

            (string, int) key = (checkedUrl.AbsoluteUri, item);
            Task<DevOpsStatus> shared;
            lock (gate)
            {
                if (cache.TryGetValue(key, out (DevOpsStatus Status, DateTime At) kept))
                {
                    if (utcNow() - kept.At < CacheTime)
                    {
                        return kept.Status;
                    }

                    cache.Remove(key);
                }

                if (!running.TryGetValue(key, out Task<DevOpsStatus>? started))
                {
                    long mine = generation;
                    // The result is kept before the shared task completes, so a lookup right after it finds it.
                    started = Task.Run(async () =>
                    {
                        DevOpsStatus status = await Fetch(checkedUrl, item).ConfigureAwait(false);
                        Finish(key, mine, status);
                        return status;
                    });
                    running[key] = started;
                }

                shared = started;
            }

            return await shared.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return new DevOpsStatus(DevOpsStatusKind.Failed, item);
        }
    }

    // Keeps a found result of the current generation and drops the request from the running ones.
    private void Finish((string, int) key, long mine, DevOpsStatus status)
    {
        lock (gate)
        {
            if (mine != generation)
            {
                return;
            }

            running.Remove(key);
            if (status.Kind == DevOpsStatusKind.Found)
            {
                cache[key] = (status, utcNow());
            }
        }
    }

    // Reads the token, then sends the one GET within the timeout. Never throws.
    private async Task<DevOpsStatus> Fetch(Uri baseUrl, int item)
    {
        string? pat;
        try
        {
            if (!token.IsSupported)
            {
                return new DevOpsStatus(DevOpsStatusKind.NoKeyStore, item);
            }

            pat = token.Read();
        }
        catch (Exception)
        {
            return new DevOpsStatus(DevOpsStatusKind.TokenUnreadable, item);
        }

        if (string.IsNullOrEmpty(pat))
        {
            return new DevOpsStatus(DevOpsStatusKind.NoToken, item);
        }

        // The token goes only to the URL it was saved with.
        pat = DevOpsTokenEntry.TokenFor(pat, baseUrl);
        if (pat is null)
        {
            return new DevOpsStatus(DevOpsStatusKind.TokenOtherUrl, item);
        }

        using CancellationTokenSource limit = new CancellationTokenSource(timeout);
        try
        {
            Uri uri = new Uri(
                baseUrl.AbsoluteUri.TrimEnd('/') + "/_apis/wit/workitems/"
                + item.ToString(CultureInfo.InvariantCulture)
                + "?fields=" + Fields + "&api-version=7.1",
                UriKind.Absolute);
            using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Authorization = new AuthenticationHeaderValue(
                "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(":" + pat)));
            request.Headers.Accept.ParseAdd("application/json");
            using HttpResponseMessage response = await client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token)
                .ConfigureAwait(false);
            switch (response.StatusCode)
            {
                case HttpStatusCode.Unauthorized:
                case HttpStatusCode.Forbidden:
                    return new DevOpsStatus(DevOpsStatusKind.Refused, item);
                case HttpStatusCode.NotFound:
                    return new DevOpsStatus(DevOpsStatusKind.NotFound, item);
                case HttpStatusCode.OK:
                    break;
                default:
                    return new DevOpsStatus(DevOpsStatusKind.Failed, item);
            }

            if (!string.Equals(response.Content.Headers.ContentType?.MediaType, "application/json", StringComparison.OrdinalIgnoreCase))
            {
                return new DevOpsStatus(DevOpsStatusKind.Failed, item);
            }

            byte[]? body = await ReadBody(response.Content, limit.Token).ConfigureAwait(false);
            return body is null ? new DevOpsStatus(DevOpsStatusKind.Failed, item) : Parse(body, item);
        }
        catch (Exception) when (limit.IsCancellationRequested)
        {
            return new DevOpsStatus(DevOpsStatusKind.Timeout, item);
        }
        catch (Exception)
        {
            return new DevOpsStatus(DevOpsStatusKind.Failed, item);
        }
    }

    // The whole body, or null when it is larger than MaxBodyBytes (the rest is never read).
    private static async Task<byte[]?> ReadBody(HttpContent content, CancellationToken cancel)
    {
        await using Stream stream = await content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
        byte[] buffer = new byte[MaxBodyBytes + 1];
        int filled = 0;
        while (filled < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(filled), cancel).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            filled += read;
        }

        return filled > MaxBodyBytes ? null : buffer[..filled];
    }

    // The work item's fields: a JSON object with a "fields" object; a missing title or state is empty, a missing
    // assignee Unassigned. Anything else is Failed.
    private static DevOpsStatus Parse(byte[] body, int item)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 16 });
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("fields", out JsonElement fields)
                || fields.ValueKind != JsonValueKind.Object)
            {
                return new DevOpsStatus(DevOpsStatusKind.Failed, item);
            }

            string title = StringOf(fields, "System.Title") ?? string.Empty;
            string state = StringOf(fields, "System.State") ?? string.Empty;
            string? assignee = null;
            if (fields.TryGetProperty("System.AssignedTo", out JsonElement assigned)
                && assigned.ValueKind == JsonValueKind.Object)
            {
                assignee = StringOf(assigned, "displayName");
            }

            return new DevOpsStatus(
                DevOpsStatusKind.Found, item, title, state,
                string.IsNullOrEmpty(assignee) ? DevOpsStatus.Unassigned : assignee);
        }
        catch (JsonException)
        {
            return new DevOpsStatus(DevOpsStatusKind.Failed, item);
        }
    }

    private static string? StringOf(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
