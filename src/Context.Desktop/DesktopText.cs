using System.Globalization;

namespace Context;

/// <summary>Text helpers for the desktop components.</summary>
internal static class DesktopText
{
    /// <summary>The date format of every date the desktop shows.</summary>
    public const string DateFormat = "yyyy-MM-dd";

    /// <summary>
    /// Outside text made safe for one line: <see cref="SafeText.Clean"/> (each control and invisible character shows as
    /// <see cref="SafeText.Placeholder"/>), then every <c>\n</c> becomes a space. Blazor still encodes the result when
    /// it renders it; this only replaces control and invisible characters and line breaks.
    /// </summary>
    public static string OneLine(string raw) => SafeText.Clean(raw).Replace('\n', ' ');

    /// <summary>
    /// How a question stands in Verdict (job 1136), the same on its page and in its row; empty when it was never sent.
    /// Only fixed words, numbers and the deadline's day in <paramref name="zone"/>.
    /// </summary>
    public static string VerdictStatusText(VerdictStanding standing, TimeZoneInfo zone) => standing.Kind switch
    {
        VerdictStandingKind.Waiting => "Sent, waiting for Verdict",
        VerdictStandingKind.Draft => "Draft in Verdict, not sent to anyone yet",
        VerdictStandingKind.Open => FormattableString.Invariant(
            $"Open in Verdict: {standing.Given} of {standing.Needed} verdicts{DueText(standing.Due, zone)}"),
        VerdictStandingKind.Decided => "Decided in Verdict",
        VerdictStandingKind.Undecided => "Undecided in Verdict: the deadline passed without a decision",
        VerdictStandingKind.Withdrawn => "Withdrawn in Verdict",
        VerdictStandingKind.Discarded => "Discarded in Verdict: the draft was never sent",
        VerdictStandingKind.NoStatus => "No status from Verdict. Check its drafts before sending again.",
        _ => string.Empty,
    };

    private static string DueText(DateTimeOffset? due, TimeZoneInfo zone) => due is { } day
        ? ", due " + TimeZoneInfo.ConvertTime(day, zone).ToString(DateFormat, CultureInfo.InvariantCulture)
        : ", no due date";

    /// <summary>
    /// What to do in Verdict before a question can be decided in Context (job 1136); empty when nothing blocks it.
    /// </summary>
    public static string VerdictBlockedText(VerdictStanding standing) => standing.Kind switch
    {
        VerdictStandingKind.Waiting => "Verdict has this question. Open Verdict to see it there.",
        VerdictStandingKind.Draft => "Verdict has this question as a draft. Discard the draft in Verdict to decide it here.",
        VerdictStandingKind.Open => "This question is open in Verdict. Withdraw it in Verdict first to decide it here.",
        _ => string.Empty,
    };

    /// <summary>Shown in place of the offers when what they need can't be read (job 1138).</summary>
    internal const string VerdictDecisionsUnreadableText = "Can't read the decisions from Verdict.";

    /// <summary>
    /// Why a decision of Verdict can't be brought into its note (job 1138); empty when it can. Where the user has
    /// something left to do, it says what. The note's name is the only text in it that isn't fixed.
    /// </summary>
    public static string VerdictOfferProblem(VerdictOffer offer)
    {
        string note = offer.Place is { } place ? OneLine(place.Note) : string.Empty;
        return offer.Kind switch
        {
            VerdictOfferKind.Changed =>
                $"The question in {note} is not the one decided in Verdict any more. Decide it by hand, then dismiss this.",
            VerdictOfferKind.Removed when offer.Key is null =>
                "The decision this one replaces is in no note any more. If you need this one, write it into a note, then dismiss this.",
            VerdictOfferKind.Removed =>
                "This question is in no note any more. If you need the decision, write it into a note, then dismiss this.",
            VerdictOfferKind.DecidedHere => $"This question was already decided in {note}.",
            VerdictOfferKind.Edited => $"The decision in {note} was edited since it came from Verdict.",
            _ => string.Empty,
        };
    }

    /// <summary>
    /// The one line for the files of Verdict that can't be used (job 1138), with their number and the reasons, never a
    /// text of a file; empty when there are none.
    /// </summary>
    public static string VerdictRefusedText(IReadOnlyDictionary<VerdictRefusal, int> refused)
    {
        if (refused.ContainsKey(VerdictRefusal.LinkedFolder))
        {
            return "Verdict's folder for decisions is a link, so nothing is read from it.";
        }

        int count = refused.Values.Sum();
        string reasons = string.Join(", ", refused.OrderBy(r => r.Key).Select(r =>
            $"{r.Value.ToString(CultureInfo.InvariantCulture)} {VerdictRefusalText(r.Key)}"));
        return count switch
        {
            0 => string.Empty,
            1 => $"1 file from Verdict can't be used: {reasons}.",
            _ => $"{count.ToString(CultureInfo.InvariantCulture)} files from Verdict can't be used: {reasons}.",
        };
    }

    private static string VerdictRefusalText(VerdictRefusal reason) => reason switch
    {
        VerdictRefusal.Unreadable => "not readable",
        VerdictRefusal.NotAFile => "not a regular file",
        VerdictRefusal.TooLarge => "too large",
        VerdictRefusal.Damaged => "damaged",
        VerdictRefusal.OtherVersion => "of a version Context doesn't know",
        VerdictRefusal.WrongName => "with a wrong name",
        VerdictRefusal.TooMany => "more than Context reads at once",
        VerdictRefusal.UnknownQuestion => "for a question Context doesn't know",
        VerdictRefusal.Future => "dated in the future",
        _ => "not usable",
    };

    /// <summary>
    /// A note's name for the note editor (job 235): <see cref="OneLine"/>, which already shows every bidi embedding,
    /// override or isolate control (U+202A to U+202E, U+2066 to U+2069, all Format characters) as one
    /// <see cref="SafeText.Placeholder"/>; the bidi check here stays as a second guard, so a name can't reorder the text
    /// shown around it.
    /// </summary>
    public static string NoteName(string raw)
    {
        string line = OneLine(raw);
        if (!line.Any(IsBidiControl))
        {
            return line;
        }

        return new string(line.Select(c => IsBidiControl(c) ? SafeText.Placeholder : c).ToArray());
    }

    private static bool IsBidiControl(char c) => c is >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069';

    /// <summary>
    /// A todo's due date as typed in the palette, like the console's <c>/todo</c>: <c>today</c>, <c>tomorrow</c>
    /// (ignoring case, from <paramref name="today"/>) or <c>yyyy-MM-dd</c>.
    /// </summary>
    public static bool TryParseDue(string token, DateOnly today, out DateOnly due)
    {
        if (string.Equals(token, "today", StringComparison.OrdinalIgnoreCase))
        {
            due = today;
            return true;
        }

        if (string.Equals(token, "tomorrow", StringComparison.OrdinalIgnoreCase))
        {
            due = today.AddDays(1);
            return true;
        }

        return DateOnly.TryParseExact(token, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out due);
    }

    // Context Pro (job 367): the Settings section, its results and the locked hint. Raw text; the panel cleans names.

    /// <summary>The Settings heading of the Context Pro section.</summary>
    public const string ProHeading = "Context Pro";

    public const string ProNoneText = "No Pro licence activated.";

    public const string ProUnsupportedText = "Context Pro needs macOS or Windows.";

    public const string ProUnreadableText = "Can't read the licence store.";

    public const string ProNoBuildDateText = "This build has no build date, so Pro stays locked in it.";

    public const string ProEmptyKeyText = "Paste your licence key first.";

    public const string ProStoreFailedText = "Can't save the licence. Nothing was stored.";

    public const string ProFileFailedText = "Can't write the activation file. Nothing was stored.";

    public const string ProFileFailedKeyLeftText =
        "Can't write the activation file, and the stored key could not be removed. Click Remove licence.";

    public const string ProRemoveQuestion = "Remove the Context Pro licence from this computer?";

    public const string ProRemovedText = "Context Pro licence removed from this computer.";

    public const string ProNothingToRemoveText = "No Pro licence was activated.";

    public const string ProFileLeftText = "The licence key was removed, but the activation file could not be deleted.";

    public const string ProRemoveFailedText = "Can't remove the licence. Nothing was changed.";

    public const string ProActivateLabel = "Activate";

    public const string ProRemoveLabel = "Remove licence";

    public const string ProOpenSettingsLabel = "Open Settings";

    /// <summary>The accent state line of an active licence.</summary>
    public static string ProActiveText(string name, DateOnly until) =>
        $"Context Pro: {name} · updates until {Date(until)}.";

    /// <summary>The grey state line when only <c>activation.json</c> names a licensee.</summary>
    public static string ProFileOnlyText(string licensee) =>
        $"No Pro licence activated. activation.json names {licensee}, but no key is stored on this computer.";

    /// <summary>The red state line of a stored key that does not verify.</summary>
    public static string ProInvalidText(string reason) => $"The stored licence key cannot be used: {reason}. Pro stays locked.";

    /// <summary>The yellow state line of a licence whose updates end before this build.</summary>
    public static string ProNotCoveredText(DateOnly until, DateOnly buildDate) =>
        $"Your licence covers updates until {Date(until)}; this build is from {Date(buildDate)}, so Pro stays locked in it.";

    /// <summary>The refusal of a typed key that does not verify.</summary>
    public static string ProKeyRefusedText(string reason) => $"This licence key cannot be used: {reason}. Nothing was stored.";

    /// <summary>The accent result of a successful activation.</summary>
    public static string ProActivatedText(string name, DateOnly until) =>
        $"Context Pro activated for {name} · updates until {Date(until)}.";

    // Job 1087: the AI texts, all fixed: none holds the key, a note name, a request, a reply or a server text.
    public const string AiNoKeyStoreText = "This system has no key store for the Claude API key, so AI stays off.";
    public const string AiKeyUnreadableText = "Can't read the Claude API key from the key store.";

    /// <summary>
    /// Why an AI request was not sent (job 1087); <paramref name="detail"/> gives the amounts or the damaged line of a
    /// refusal about costs (job 1094).
    /// </summary>
    public static string AiRefusalText(AiRefusal refusal, AiCostDetail? detail = null) => refusal switch
    {
        AiRefusal.OverBudget => detail is null
            ? "This request could cost more than this month's AI budget has left. Nothing was sent."
            : $"This request could cost up to {DollarsUp(detail.Highest)}, but only {DollarsDown(detail.Left)} of this month's "
                + $"{DollarsDown(detail.Budget)} AI budget is left. Nothing was sent.",
        AiRefusal.Running => "Another AI request of this graph is still running. Nothing was sent.",
        AiRefusal.CostLogUnusable or AiRefusal.CostLogDamaged or AiRefusal.CostLockUnusable or AiRefusal.BudgetInvalid
            or AiRefusal.PriceInvalid => AiCostProblemText(refusal, detail) + " Nothing was sent.",
        AiRefusal.Off => "AI is off in this graph. Turn it on in Settings.",
        AiRefusal.SettingsUnreadable => "Can't read settings.json. Nothing was sent.",
        AiRefusal.NoKeyStore => AiNoKeyStoreText,
        AiRefusal.KeyUnreadable => AiKeyUnreadableText,
        AiRefusal.NoKey => "No Claude API key is stored. Save one in Settings.",
        AiRefusal.Blank => "There is no text to send.",
        AiRefusal.TooLong => "The text is longer than 200,000 characters. Nothing was sent.",
        AiRefusal.SealedSource => "A sensitive note is never sent to AI. Nothing was sent.",
        AiRefusal.PrivateSource => "A #private note, or a page under one, is never sent to AI. Nothing was sent.",
        AiRefusal.UnreadableSource => "Can't read one of the notes. Nothing was sent.",
        AiRefusal.PrivateText => "The text contains #private. Nothing was sent.",
        AiRefusal.NotConfirmed => "Not confirmed. Nothing was sent.",
        _ => "This request was already used. Start it again.",
    };

    /// <summary>What keeps the AI costs from being counted (job 1094), also shown in Settings.</summary>
    public static string AiCostProblemText(AiRefusal problem, AiCostDetail? detail) => problem switch
    {
        AiRefusal.CostLogDamaged when detail is not null =>
            $"Line {detail.Line.ToString(CultureInfo.InvariantCulture)} of ai-costs.jsonl is damaged. Correct or remove it.",
        AiRefusal.CostLogDamaged => "A line of ai-costs.jsonl is damaged. Correct or remove it.",
        AiRefusal.CostLockUnusable => "Can't use .ai-costs.lock in the graph's folder.",
        AiRefusal.BudgetInvalid => "The stored AI budget is not valid. Save it again in Settings.",
        AiRefusal.PriceInvalid => "A stored AI price is not valid. Save the prices again in Settings.",
        _ => "Can't read or write ai-costs.jsonl, the log of the AI costs.",
    };

    /// <summary>What is left of the month's AI budget (job 1094).</summary>
    public static string AiMonthText(decimal left, decimal budget) =>
        $"{DollarsDown(left)} of {DollarsDown(budget)} left this month.";

    // A cost is rounded up and what is left down, so the texts never promise more than there is.
    private static string DollarsUp(decimal amount) =>
        "$" + decimal.Round(amount, 2, MidpointRounding.ToPositiveInfinity).ToString("0.00", CultureInfo.InvariantCulture);

    private static string DollarsDown(decimal amount) =>
        "$" + decimal.Round(Math.Max(amount, 0), 2, MidpointRounding.ToZero).ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>Why a sent AI request failed (job 1087); also the reason in <see cref="AiLog"/>.</summary>
    public static string AiFailureText(AiFailure failure) => failure switch
    {
        AiFailure.NoConnection => "Can't connect to Claude.",
        AiFailure.Timeout => "Claude didn't answer in time.",
        AiFailure.BadRequest => "Claude rejected the request as invalid.",
        AiFailure.KeyRejected => "Claude rejected the API key.",
        AiFailure.Payment => "There is a billing problem with the Claude account.",
        AiFailure.Forbidden => "The API key isn't allowed to do this.",
        AiFailure.NotFound => "Claude doesn't offer this model to the API key.",
        AiFailure.TooLarge => "The request is too large for Claude.",
        AiFailure.RateLimited => "The Claude account's rate limit is reached. Try again later.",
        AiFailure.ServerError => "Claude has a problem or is overloaded. Try again later.",
        AiFailure.Declined => "Claude declined to answer this request.",
        AiFailure.CutOff => "Claude's reply was cut off because it was too long.",
        _ => "The request to Claude failed.",
    };

    /// <summary>The grey line while the Azure DevOps status of a work item loads (job 992).</summary>
    public const string DevOpsLoadingText = "Loading Azure DevOps status…";

    public const string DevOpsNoTokenText = "Set an Azure DevOps token in Settings to see this item's status.";
    public const string DevOpsTokenOtherUrlText =
        "The Azure DevOps token in Settings was saved for another URL. Save the token again for this URL.";
    public const string DevOpsNoKeyStoreText = "No key store on this system for the Azure DevOps token.";
    public const string DevOpsTokenUnreadableText = "Can't read the Azure DevOps token from the key store.";
    public const string DevOpsTimeoutText = "Azure DevOps didn't answer within 5 seconds.";
    public const string DevOpsRefusedText = "Azure DevOps refused the token.";
    public const string DevOpsBadUrlText =
        "The Azure DevOps URL in Settings is not a dev.azure.com or visualstudio.com address.";
    public const string DevOpsFailedText = "Can't read the status from Azure DevOps.";

    /// <summary>The grey line of a lookup that failed; never a server or exception text.</summary>
    public static string DevOpsNotFoundText(int item) =>
        $"Azure DevOps has no work item #{item.ToString(CultureInfo.InvariantCulture)}.";

    /// <summary>
    /// The one fixed grey line of a failed Azure DevOps lookup (job 992), or <c>null</c> for
    /// <see cref="DevOpsStatusKind.Found"/> and <see cref="DevOpsStatusKind.Off"/>, which show no such line.
    /// </summary>
    public static string? DevOpsFailureText(DevOpsStatusKind kind, int item) => kind switch
    {
        DevOpsStatusKind.NoToken => DevOpsNoTokenText,
        DevOpsStatusKind.TokenOtherUrl => DevOpsTokenOtherUrlText,
        DevOpsStatusKind.NoKeyStore => DevOpsNoKeyStoreText,
        DevOpsStatusKind.TokenUnreadable => DevOpsTokenUnreadableText,
        DevOpsStatusKind.Timeout => DevOpsTimeoutText,
        DevOpsStatusKind.Refused => DevOpsRefusedText,
        DevOpsStatusKind.NotFound => DevOpsNotFoundText(item),
        DevOpsStatusKind.BadUrl => DevOpsBadUrlText,
        DevOpsStatusKind.Failed => DevOpsFailedText,
        _ => null,
    };

    /// <summary>
    /// The editor's hover tip of a work item reference (job 1012): for <see cref="DevOpsStatusKind.Found"/>
    /// <c>#&lt;n&gt; &lt;Title&gt; — &lt;State&gt; — &lt;Assignee&gt;</c> (each field one line, an empty assignee
    /// <see cref="DevOpsStatus.Unassigned"/>) and not failed; for a failed lookup its fixed grey line
    /// (<see cref="DevOpsFailureText"/>) and failed; <c>null</c> for <see cref="DevOpsStatusKind.Off"/>, which shows none.
    /// </summary>
    public static (string Text, bool Failed)? DevOpsHoverTip(DevOpsStatus status)
    {
        if (status.Kind == DevOpsStatusKind.Found)
        {
            string assignee = status.Assignee.Length == 0 ? DevOpsStatus.Unassigned : status.Assignee;
            return (
                CutHoverTip(
                    $"#{status.Item.ToString(CultureInfo.InvariantCulture)} {OneLine(status.Title)} — {OneLine(status.State)} — {OneLine(assignee)}"),
                false);
        }

        return DevOpsFailureText(status.Kind, status.Item) is { } why ? (why, true) : null;
    }

    /// <summary>The longest tip the editor takes (<c>maxTipLength</c> in <c>editor/src/workitems.js</c>).</summary>
    public const int MaxHoverTipLength = 2000;

    // A longer line is cut to the limit, ending in an ellipsis, never inside a surrogate pair.
    private static string CutHoverTip(string line)
    {
        if (line.Length <= MaxHoverTipLength)
        {
            return line;
        }

        int end = MaxHoverTipLength - 1;
        if (char.IsHighSurrogate(line[end - 1]))
        {
            end--;
        }

        return line[..end] + "…";
    }

    private static string Date(DateOnly date) => date.ToString(DateFormat, CultureInfo.InvariantCulture);
}
