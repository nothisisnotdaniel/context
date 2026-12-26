using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace Context;

/// <summary>Where a pasted link's page title comes from (job 244); <see cref="PageTitleFetcher"/> in the app.</summary>
internal interface IPageTitleSource
{
    /// <summary>The page title of <paramref name="url"/>, or <c>null</c> when there is none. Never throws.</summary>
    public Task<string?> FetchAsync(string url, CancellationToken cancellationToken);
}

/// <summary>
/// Which addresses a page-title fetch never connects to (job 907): loopback, link-local, private, CGNAT, unspecified,
/// multicast and broadcast. An IPv4-mapped IPv6 address is checked as the IPv4 address it holds.
/// </summary>
internal static class TitleAddress
{
    /// <summary>
    /// True for 0.0.0.0/8, 10/8, 100.64/10, 127/8, 169.254/16, 172.16/12, 192.168/16, 224/4 and 255.255.255.255, and
    /// for <c>::</c>, <c>::1</c>, fe80::/10, fc00::/7 and ff00::/8; false for every other address.
    /// </summary>
    public static bool IsRefused(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        byte[] b = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return b[0] == 0
                || b[0] == 10
                || (b[0] == 100 && (b[1] & 0xC0) == 64)
                || b[0] == 127
                || (b[0] == 169 && b[1] == 254)
                || (b[0] == 172 && (b[1] & 0xF0) == 16)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] & 0xF0) == 224
                || (b[0] == 255 && b[1] == 255 && b[2] == 255 && b[3] == 255);
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            bool zeroHead = true;
            for (int i = 0; i < 15; i++)
            {
                if (b[i] != 0)
                {
                    zeroHead = false;
                    break;
                }
            }

            return (zeroHead && (b[15] == 0 || b[15] == 1))
                || (b[0] == 0xFE && (b[1] & 0xC0) == 0x80)
                || (b[0] & 0xFE) == 0xFC
                || b[0] == 0xFF;
        }

        return false;
    }
}

/// <summary>
/// Reads the <c>&lt;title&gt;</c> of a web page: one GET without cookies or credentials (the handler is the caller's;
/// the app's comes from <see cref="CreateHandler()"/>), at most <see cref="MaxBodyBytes"/> of the body read, at most
/// <see cref="MaxConcurrent"/> fetches at once, all within the timeout (a wait for a free slot counts in it). The title
/// is plain text: HTML-decoded, control characters and whitespace runs made one space, trimmed, cut to
/// <see cref="MaxTitleLength"/>. Every failure gives <c>null</c>; the URL is never logged.
/// </summary>
internal sealed class PageTitleFetcher : IPageTitleSource
{
    /// <summary>The most bytes of a page that are read when looking for its title (256 KiB).</summary>
    public const int MaxBodyBytes = 256 * 1024;

    /// <summary>The most characters of a title that are kept.</summary>
    public const int MaxTitleLength = 200;

    /// <summary>The longest URL that is fetched.</summary>
    public const int MaxUrlLength = 2048;

    /// <summary>The most fetches of one fetcher that run at once; a further one waits for a free slot.</summary>
    public const int MaxConcurrent = 3;

    private static readonly Regex TitleTag = new(
        @"<title\b[^>]*>(.*?)</title\s*>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    private static readonly Regex Blank = new(
        @"[\s\p{Cc}]+", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    // Bidi marks, embeddings, overrides and isolates: removed, so a title can't make its text read differently.
    private static readonly Regex Bidi = new(
        @"[\u200E\u200F\u202A-\u202E\u2066-\u2069]", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private readonly HttpClient client;
    private readonly TimeSpan timeout;
    private readonly SemaphoreSlim slots = new SemaphoreSlim(MaxConcurrent, MaxConcurrent);

    public PageTitleFetcher(HttpMessageHandler handler, TimeSpan timeout)
    {
        client = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
        this.timeout = timeout;
    }

    /// <summary>
    /// The app's handler for title fetches (job 907): no cookies, no credentials, never the system proxy, at most 5
    /// redirects, and a connect step that resolves the host itself and connects only to an address
    /// <see cref="TitleAddress.IsRefused"/> allows. It runs for the first hop and every redirect hop, on the address
    /// actually connected to, so DNS rebinding can't slip past it.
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
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5,
            ConnectCallback = (context, token) => Connect(context.DnsEndPoint, refused, token),
        };

    // Every resolved address the check allows, in order; the first that accepts gives the stream. The error texts name
    // no host or URL. Job 992: the Azure DevOps handler (DevOpsLookup.CreateHandler) connects through it too.
    internal static async ValueTask<Stream> Connect(
        DnsEndPoint target, Func<IPEndPoint, bool> refused, CancellationToken token)
    {
        string host = target.Host;
        if (host.Length > 1 && host[0] == '[' && host[^1] == ']')
        {
            host = host[1..^1];
        }

        IPAddress[] addresses = IPAddress.TryParse(host, out IPAddress? literal)
            ? [literal]
            : await Dns.GetHostAddressesAsync(host, token).ConfigureAwait(false);
        Exception? last = null;
        foreach (IPAddress address in addresses)
        {
            IPEndPoint endPoint = new IPEndPoint(address, target.Port);
            if (refused(endPoint))
            {
                continue;
            }

            Socket socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(endPoint, token).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception error)
            {
                socket.Dispose();
                last = error;
                token.ThrowIfCancellationRequested();
            }
        }

        throw last is null
            ? new HttpRequestException("No allowed address for the page title.")
            : new HttpRequestException("The page title's address could not be reached.");
    }

    /// <summary>
    /// The first <c>&lt;title&gt;</c> of the page at <paramref name="url"/>, or <c>null</c>: for a URL that is not an
    /// absolute http(s) address with a host and no user info, a timeout, cancellation, a network error, a non-2xx status,
    /// a final address that is not http(s), a Content-Type other than HTML, no non-empty title in the first
    /// <see cref="MaxBodyBytes"/>, an address the handler refuses, or no free slot of the <see cref="MaxConcurrent"/>
    /// before the timeout (the slot is held through the body read). Never throws.
    /// </summary>
    public async Task<string?> FetchAsync(string url, CancellationToken cancellationToken)
    {
        Uri? uri = Address(url);
        if (uri is null)
        {
            return null;
        }

        bool taken = false;
        try
        {
            using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(timeout);
            await slots.WaitAsync(limit.Token).ConfigureAwait(false);
            taken = true;
            using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Accept.ParseAdd("text/html");
            request.Headers.Accept.ParseAdd("application/xhtml+xml");
            using HttpResponseMessage response = await client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode || !IsWeb(response.RequestMessage?.RequestUri))
            {
                return null;
            }

            string? mediaType = response.Content.Headers.ContentType?.MediaType;
            if (mediaType is not null
                && !string.Equals(mediaType, "text/html", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(mediaType, "application/xhtml+xml", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            byte[] body = await ReadHead(response.Content, limit.Token).ConfigureAwait(false);
            return TitleOf(Decode(body, response.Content.Headers.ContentType?.CharSet));
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            if (taken)
            {
                slots.Release();
            }
        }
    }

    /// <summary>
    /// The title in <paramref name="html"/> as it is inserted: the first <c>&lt;title&gt;</c>'s text, HTML-decoded,
    /// bidi controls removed, control characters and whitespace runs made one space, trimmed, cut to
    /// <see cref="MaxTitleLength"/> (never inside a surrogate pair); <c>null</c> for none or an empty one.
    /// </summary>
    public static string? TitleOf(string html)
    {
        Match match = TitleTag.Match(html);
        if (!match.Success)
        {
            return null;
        }

        string title = Blank.Replace(Bidi.Replace(WebUtility.HtmlDecode(match.Groups[1].Value), ""), " ").Trim();
        if (title.Length > MaxTitleLength)
        {
            int cut = char.IsHighSurrogate(title[MaxTitleLength - 1]) ? MaxTitleLength - 1 : MaxTitleLength;
            title = title[..cut].TrimEnd();
        }

        return title.Length == 0 ? null : title;
    }

    // An absolute http(s) URI with a host and no user info, at most MaxUrlLength characters; null otherwise.
    private static Uri? Address(string? url)
    {
        if (url is null || url.Length > MaxUrlLength || url.Trim().Length != url.Length)
        {
            return null;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
            || !IsWeb(uri)
            || string.IsNullOrEmpty(uri.Host)
            || uri.UserInfo.Length != 0)
        {
            return null;
        }

        return uri;
    }

    private static bool IsWeb(Uri? uri) =>
        uri is not null && uri.IsAbsoluteUri && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    // At most MaxBodyBytes of the body; the rest is never read.
    private static async Task<byte[]> ReadHead(HttpContent content, CancellationToken token)
    {
        await using Stream stream = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
        byte[] buffer = new byte[MaxBodyBytes];
        int filled = 0;
        while (filled < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(filled), token).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            filled += read;
        }

        return buffer[..filled];
    }

    // The body in its declared charset when .NET knows it, else UTF-8 (bad bytes become U+FFFD).
    private static string Decode(byte[] body, string? charset)
    {
        Encoding encoding = Encoding.UTF8;
        if (!string.IsNullOrWhiteSpace(charset))
        {
            try
            {
                encoding = Encoding.GetEncoding(charset.Trim('"', ' '));
            }
            catch (ArgumentException)
            {
                encoding = Encoding.UTF8;
            }
        }

        return encoding.GetString(body);
    }
}
