using System.Runtime.CompilerServices;

namespace Context;

/// <summary>
/// The one way an AI request leaves the computer (job 1087), one per graph. <see cref="Prepare"/> sends nothing: it
/// checks the switch, the key, the text and the source notes and gives the exact text and model to ask the user about.
/// <see cref="SendAsync"/> sends such a preview once, after checking the switch and the notes again. Neither throws,
/// and neither reads the key store or a note while AI is off. The desktop asks the user in between.
/// </summary>
internal sealed class AiRequests
{
    private readonly NoteStore notes;
    private readonly SettingsStore settings;
    private readonly ILicenceStore key;
    private readonly ClaudeClient client;
    private readonly Action<AiFailure> log;

    // The previews that may still be sent, each with its request; a preview nobody holds any more drops out by itself.
    private readonly ConditionalWeakTable<AiPreview, AiRequest> open = [];

    /// <summary>
    /// The layer of the graph of <paramref name="notes"/> and <paramref name="settings"/>. <paramref name="log"/> gets
    /// the reason of every request that was sent and failed, and nothing else.
    /// </summary>
    public AiRequests(
        NoteStore notes,
        SettingsStore settings,
        ILicenceStore key,
        HttpMessageHandler handler,
        TimeSpan timeout,
        Action<AiFailure> log)
    {
        this.notes = notes;
        this.settings = settings;
        this.key = key;
        this.log = log;
        client = new ClaudeClient(handler, timeout);
    }

    /// <summary>The preview of <paramref name="request"/>, or why it can't be sent. Sends nothing, never throws.</summary>
    public AiPrepared Prepare(AiRequest request)
    {
        try
        {
            if (Switch(out AiModel model) is { } off)
            {
                return new AiPrepared(off);
            }

            string text = AiText.Clean(request.Text);
            if ((TextRefusal(request.Text, text) ?? KeyRefusal(out _) ?? SourceRefusal(request.Sources)) is { } refusal)
            {
                return new AiPrepared(refusal);
            }

            AiPreview preview = new AiPreview(request, text, model);
            open.Add(preview, request);
            return new AiPrepared(preview);
        }
        catch (Exception)
        {
            return new AiPrepared(AiRefusal.UnreadableSource);
        }
    }

    /// <summary>
    /// Sends <paramref name="preview"/>, which the user just agreed to: exactly one HTTP request, never repeated. It is
    /// used up by the first call, also when that one refuses, so a second call sends nothing. A failed request goes to
    /// the log. Never throws.
    /// </summary>
    public async Task<AiResult> SendAsync(AiPreview preview)
    {
        // Only one caller gets the request out of the table, also when two come at the same time.
        if (!open.TryGetValue(preview, out AiRequest? request) || !open.Remove(preview))
        {
            return new AiResult(AiRefusal.Used);
        }

        (AiRefusal? refusal, string stored) = await Task.Run(() => Recheck(request)).ConfigureAwait(false);
        if (refusal is { } reason)
        {
            return new AiResult(reason);
        }

        AiReply reply = await client
            .SendAsync(stored, preview.Model, preview.Text, preview.MaxReplyTokens)
            .ConfigureAwait(false);
        if (reply.Failure is { } failure)
        {
            try
            {
                log(failure);
            }
            catch (Exception)
            {
                // The log is best effort.
            }
        }

        return new AiResult(reply);
    }

    // What may have changed while the user read the preview: the switch, the notes and the key.
    private (AiRefusal? Refusal, string Key) Recheck(AiRequest request)
    {
        try
        {
            AiRefusal? refusal = Switch(out _) ?? SourceRefusal(request.Sources);
            if (refusal is not null)
            {
                return (refusal, string.Empty);
            }

            return (KeyRefusal(out string stored), stored);
        }
        catch (Exception)
        {
            return (AiRefusal.UnreadableSource, string.Empty);
        }
    }

    private AiRefusal? Switch(out AiModel model)
    {
        model = AiModels.Default;
        try
        {
            (bool enabled, model) = settings.ReadAi();
            return enabled ? null : AiRefusal.Off;
        }
        catch (Exception)
        {
            return AiRefusal.SettingsUnreadable;
        }
    }

    // The tag counts in the text as given and as cleaned: a hidden character inside "#private" is gone once cleaned.
    private static AiRefusal? TextRefusal(string raw, string cleaned)
    {
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return AiRefusal.Blank;
        }

        if (cleaned.Length > AiText.MaxLength)
        {
            return AiRefusal.TooLong;
        }

        return IsPrivate(raw) || IsPrivate(cleaned) ? AiRefusal.PrivateText : null;
    }

    private static bool IsPrivate(string text) => PrivateText.IsPrivateNote(text) || PrivateText.HasPrivateLine(text);

    private AiRefusal? KeyRefusal(out string stored)
    {
        stored = string.Empty;
        try
        {
            if (!key.IsSupported)
            {
                return AiRefusal.NoKeyStore;
            }

            string? read = key.Read();
            if (string.IsNullOrEmpty(read))
            {
                return AiRefusal.NoKey;
            }

            if (!AiKeyNames.IsValidKey(read))
            {
                return AiRefusal.KeyUnreadable;
            }

            stored = read;
            return null;
        }
        catch (Exception)
        {
            return AiRefusal.KeyUnreadable;
        }
    }

    // Every source must still be a listed note. It and each note above it is read now; one that can't be read refuses,
    // because it could be private.
    private AiRefusal? SourceRefusal(IReadOnlyList<NoteInfo> sources)
    {
        if (sources.Count == 0)
        {
            return null;
        }

        if (sources.Any(s => s.Path.EndsWith(NoteStore.SensitiveExtension, StringComparison.OrdinalIgnoreCase)))
        {
            return AiRefusal.SealedSource;
        }

        Dictionary<string, bool> known = new(StringComparer.Ordinal);
        try
        {
            IReadOnlyList<NoteInfo> listed = notes.List();
            foreach (NoteInfo source in sources)
            {
                if (!listed.Any(n => n.Name == source.Name && n.Path == source.Path))
                {
                    return AiRefusal.UnreadableSource;
                }

                foreach (NoteInfo note in listed.Where(n => IsSameOrAbove(n.Name, source.Name)))
                {
                    if (!known.TryGetValue(note.Path, out bool isPrivate))
                    {
                        isPrivate = PrivateText.IsPrivateNote(notes.Read(note));
                        known[note.Path] = isPrivate;
                    }

                    if (isPrivate)
                    {
                        return AiRefusal.PrivateSource;
                    }
                }
            }

            return null;
        }
        catch (Exception)
        {
            return AiRefusal.UnreadableSource;
        }
    }

    private static bool IsSameOrAbove(string name, string source) =>
        source.StartsWith(name, StringComparison.Ordinal)
        && (source.Length == name.Length || source[name.Length] == '/');
}
