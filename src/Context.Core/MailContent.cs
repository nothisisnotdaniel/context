namespace Context;

/// <summary>
/// One mail as a parser read it (job 1002), parser-neutral so an <c>.eml</c> and (later) an Outlook <c>.msg</c> fill the
/// same record and <see cref="MailNote"/> builds the note from it alone. All its text is raw outside text (never cleaned
/// or escaped), and it never holds a mail address: a person is kept by display name only.
/// </summary>
internal sealed record MailContent
{
    public MailContent(
        string subject,
        MailPerson? sender,
        IReadOnlyList<MailPerson> to,
        IReadOnlyList<MailPerson> cc,
        DateTimeOffset? sent,
        string body,
        bool bodyIsHtml,
        IReadOnlyList<MailAttachment> attachments)
    {
        Subject = subject;
        Sender = sender;
        To = to;
        Cc = cc;
        Sent = sent;
        Body = body;
        BodyIsHtml = bodyIsHtml;
        Attachments = attachments;
    }

    /// <summary>The decoded subject; empty when the mail has none.</summary>
    public string Subject { get; }

    /// <summary>The first <c>From</c> person; <c>null</c> when the mail has no <c>From</c>.</summary>
    public MailPerson? Sender { get; }

    public IReadOnlyList<MailPerson> To { get; }

    public IReadOnlyList<MailPerson> Cc { get; }

    /// <summary>The <c>Date</c> header; <c>null</c> when it is missing or can't be read.</summary>
    public DateTimeOffset? Sent { get; }

    /// <summary>The body text, line ends as <c>\n</c>: plain text, or HTML when <see cref="BodyIsHtml"/>.</summary>
    public string Body { get; }

    public bool BodyIsHtml { get; }

    public IReadOnlyList<MailAttachment> Attachments { get; }

    /// <summary>Only the type name, so the raw text never leaks through formatting.</summary>
    public override string ToString() => nameof(MailContent);
}

/// <summary>A sender or recipient: the display name only (raw), <c>null</c> when the mail gives none.</summary>
internal sealed record MailPerson
{
    public MailPerson(string? name)
    {
        Name = name;
    }

    public string? Name { get; }

    /// <summary>Only the type name, so the raw name never leaks through formatting.</summary>
    public override string ToString() => nameof(MailPerson);
}

/// <summary>One attached file: its raw file name and decoded bytes.</summary>
internal sealed record MailAttachment
{
    public MailAttachment(string fileName, byte[] bytes)
    {
        FileName = fileName;
        Bytes = bytes;
    }

    public string FileName { get; }

    public byte[] Bytes { get; }

    /// <summary>Only the type name, so the raw name and bytes never leak through formatting.</summary>
    public override string ToString() => nameof(MailAttachment);
}
