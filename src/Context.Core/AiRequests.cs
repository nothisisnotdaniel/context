using System.Runtime.CompilerServices;

namespace Context;

/// <summary>
/// The one way an AI request leaves the computer (job 1087), one per graph. <see cref="Prepare"/> sends nothing: it
/// checks the switch, the key, the text, the source notes and the month's budget and gives the exact text and model to
/// ask the user about. <see cref="SendAsync"/> sends such a preview once, after checking the switch, the notes and the
/// budget again, and adds its cost to the graph's log (<see cref="AiCosts"/>, job 1094). Neither throws, and neither
/// reads the key store or a note while AI is off. The desktop asks the user in between.
/// </summary>
internal sealed class AiRequests
{
    private readonly NoteStore notes;
    private readonly SettingsStore settings;
    private readonly ILicenceStore key;
    private readonly ClaudeClient client;
    private readonly Action<AiFailure> log;
    private readonly Func<DateTime> utcNow;
    private readonly AiCosts costs;

    // The previews that may still be sent, each with its request; a preview nobody holds any more drops out by itself.
    private readonly ConditionalWeakTable<AiPreview, AiRequest> open = [];

    /// <summary>
    /// The layer of the graph of <paramref name="notes"/> and <paramref name="settings"/>. <paramref name="log"/> gets
    /// the reason of every request that was sent and failed, and nothing else. <paramref name="utcNow"/> gives the UTC
    /// time, which decides the month of the budget and the date of a cost.
    /// </summary>
    public AiRequests(
        NoteStore notes,
        SettingsStore settings,
        ILicenceStore key,
        HttpMessageHandler handler,
        TimeSpan timeout,
        Action<AiFailure> log,
        Func<DateTime> utcNow)
    {
        this.notes = notes;
        this.settings = settings;
        this.key = key;
        this.log = log;
        this.utcNow = utcNow;
        costs = new AiCosts(notes.Root);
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
            DateTime now = utcNow();
            if (BudgetRefusal(preview, now, out _, out _) is { } costly)
            {
                return new AiPrepared(costly.Refusal!.Value, costly.Detail);
            }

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

        (AiResult? refused, PaidRun? run) = await Task.Run(() => Reserve(preview)).ConfigureAwait(false);
        if (run is null)
        {
            return refused ?? new AiResult(AiRefusal.CostLockUnusable);
        }

        AiReply reply;
        try
        {
            AiSent sent = await client
                .SendAsync(stored, preview.Model, preview.Text, preview.MaxReplyTokens)
                .ConfigureAwait(false);
            reply = sent.Reply;
            await Task.Run(() => run.Finish(preview.Model, sent.Usage)).ConfigureAwait(false);
        }
        finally
        {
            run.Dispose();
        }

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

    // Takes the graph's lock, checks the budget as it is now and keeps the highest cost in the lock file. The request
    // may go out only with the run this gives.
    private (AiResult? Refused, PaidRun? Run) Reserve(AiPreview preview)
    {
        AiCosts.Run? run = null;
        bool reserved = false;
        try
        {
            DateTime now = utcNow();
            if (costs.Begin(now, out run) is { } problem)
            {
                return (new AiResult(problem.Problem!.Value, problem.Detail), null);
            }

            if (BudgetRefusal(preview, now, out AiCostEntry? highest, out AiPriceList? prices) is { } costly)
            {
                return (costly, null);
            }

            if (run!.Keep(highest!) is { } unusable)
            {
                return (new AiResult(unusable), null);
            }

            reserved = true;
            return (null, new PaidRun(run, highest!, prices!, now));
        }
        catch (Exception)
        {
            return (new AiResult(AiRefusal.CostLockUnusable), null);
        }
        finally
        {
            if (!reserved)
            {
                run?.Dispose();
            }
        }
    }

    // Why the preview may not be paid for at now, or null with its highest cost and the prices that gave it.
    private AiResult? BudgetRefusal(AiPreview preview, DateTime now, out AiCostEntry? highest, out AiPriceList? prices)
    {
        highest = null;
        prices = null;
        AiCostSetting setting;
        try
        {
            setting = settings.ReadAiCosts();
        }
        catch (Exception)
        {
            return new AiResult(AiRefusal.SettingsUnreadable);
        }

        if (setting.Budget is not { } budget)
        {
            return new AiResult(AiRefusal.BudgetInvalid);
        }

        if (setting.Prices is not { } valid)
        {
            return new AiResult(AiRefusal.PriceInvalid);
        }

        AiMonth month = costs.Month(now);
        if (month.Problem is { } problem)
        {
            return new AiResult(problem, month.Detail);
        }

        prices = valid;
        highest = AiCosts.Highest(preview, valid, now);
        decimal left = budget - month.Spent;
        return highest.Cost > left
            ? new AiResult(AiRefusal.OverBudget, new AiCostDetail(highest.Cost, left, budget))
            : null;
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

        try
        {
            IReadOnlyList<NoteInfo> listed = notes.List();
            Dictionary<string, bool> known = new(StringComparer.Ordinal);
            bool IsPrivateName(string name)
            {
                if (!known.TryGetValue(name, out bool isPrivate))
                {
                    isPrivate = listed.Where(n => n.Name == name).Any(n => PrivateText.IsPrivateNote(notes.Read(n)));
                    known[name] = isPrivate;
                }

                return isPrivate;
            }

            foreach (NoteInfo source in sources)
            {
                if (!listed.Any(n => n.Name == source.Name && n.Path == source.Path))
                {
                    return AiRefusal.UnreadableSource;
                }

                if (PrivateText.IsPrivateName(source.Name, IsPrivateName))
                {
                    return AiRefusal.PrivateSource;
                }
            }

            return null;
        }
        catch (Exception)
        {
            return AiRefusal.UnreadableSource;
        }
    }

    // One request the budget has room for, with what is needed to log its real cost.
    private sealed class PaidRun : IDisposable
    {
        private readonly AiCosts.Run run;
        private readonly AiCostEntry highest;
        private readonly AiPriceList prices;
        private readonly DateTime date;

        public PaidRun(AiCosts.Run run, AiCostEntry highest, AiPriceList prices, DateTime date)
        {
            this.run = run;
            this.highest = highest;
            this.prices = prices;
            this.date = date;
        }

        // Logs the real cost, or the highest one when nobody knows the tokens.
        public void Finish(AiModel model, AiUsage? usage) =>
            run.Finish(usage is null
                ? highest
                : new AiCostEntry(
                    date,
                    highest.Feature,
                    highest.Model,
                    usage.InputTokens,
                    usage.OutputTokens,
                    prices.CostOf(model, usage.InputTokens, usage.OutputTokens),
                    estimated: false));

        public void Dispose() => run.Dispose();
    }
}
