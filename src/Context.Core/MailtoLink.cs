namespace Context;

/// <summary>
/// Job 918: what of a <c>mailto:</c> link is kept before it reaches the mail app or a shared page. A note's link could
/// otherwise make the mail app attach a local file (<c>attach=/path</c>) or set other headers, so only the RFC 6068
/// fields <c>to</c>, <c>cc</c>, <c>bcc</c>, <c>subject</c> and <c>body</c> stay.
/// </summary>
internal static class MailtoLink
{
    private const string Scheme = "mailto:";

    private static readonly string[] Kept = ["to", "cc", "bcc", "subject", "body"];

    /// <summary>
    /// Returns <paramref name="href"/> unchanged unless it starts with <c>mailto:</c> (any case). For a mailto href the
    /// scheme and address (the text before the first <c>?</c>) stay as written; of the query only the pairs with a
    /// <c>=</c> whose name (percent-decoded) is one of the kept fields (any case) stay, in their order and encoding,
    /// joined with <c>&amp;</c>. With nothing kept the <c>?</c> goes too. A <c>#</c> and all after it are dropped.
    /// </summary>
    public static string Clean(string href)
    {
        if (!href.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase))
        {
            return href;
        }

        // RFC 6068 defines no fragment for mailto; a loose mail client could read hidden fields after a "#".
        int hash = href.IndexOf('#', StringComparison.Ordinal);
        string link = hash < 0 ? href : href[..hash];
        int question = link.IndexOf('?', StringComparison.Ordinal);
        if (question < 0)
        {
            return link;
        }

        List<string> pairs = [];
        foreach (string pair in link[(question + 1)..].Split('&'))
        {
            if (IsKept(pair))
            {
                pairs.Add(pair);
            }
        }

        string address = link[..question];
        return pairs.Count == 0 ? address : address + "?" + string.Join('&', pairs);
    }

    private static bool IsKept(string pair)
    {
        int equals = pair.IndexOf('=', StringComparison.Ordinal);
        if (equals < 0)
        {
            return false;
        }

        string name = Uri.UnescapeDataString(pair[..equals]);
        return Kept.Contains(name, StringComparer.OrdinalIgnoreCase);
    }
}
