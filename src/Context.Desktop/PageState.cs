using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Components;

namespace Context;

/// <summary>
/// What a page keeps on its trail entry for the next Back or Forward (job 1150), besides the scroll place: chosen filters
/// and text typed into its fields. In memory only, never written, and no note text and no rows except the mail digest's.
/// The Settings page has none, so none of its fields (tokens, keys, links) is ever kept.
/// </summary>
internal abstract class PageState
{
    /// <summary>
    /// The most chars kept per field of a question's page: its fields have no limit of their own, and a decision's line
    /// takes far fewer.
    /// </summary>
    internal const int MaxDraftLength = 10_000;

    /// <summary>The type name only: the texts are the user's own.</summary>
    public sealed override string ToString() => GetType().Name;

    /// <summary>The text, cut to the length its field allows.</summary>
    protected static string Clip(string text, int max)
    {
        if (text.Length <= max)
        {
            return text;
        }

        return text[..(char.IsHighSurrogate(text[max - 1]) ? max - 1 : max)];
    }
}

/// <summary>Where a page finds its kept state when it is shown, and leaves it when it goes; one per trail entry.</summary>
public sealed class PageSlot
{
    internal PageState? State { get; set; }

    /// <summary>The type name only, as for <see cref="PageState"/>.</summary>
    public override string ToString() => nameof(PageSlot);
}

/// <summary>The Search page: what it searched, what stands in its fields and the open save field.</summary>
internal sealed class SearchState : PageState
{
    public SearchState(string searched, string typed, DateOnly? from, DateOnly? to, string? saveName, int maxText, int maxName)
    {
        Searched = Clip(searched, maxText);
        Typed = Clip(typed, maxText);
        From = from;
        To = to;
        SaveName = saveName is null ? null : Clip(saveName, maxName);
    }

    public string Searched { get; }

    public string Typed { get; }

    public DateOnly? From { get; }

    public DateOnly? To { get; }

    /// <summary>The name typed so far while the save field is open, else null.</summary>
    public string? SaveName { get; }
}

/// <summary>The glossary's typed filter.</summary>
internal sealed class GlossaryState : PageState
{
    public GlossaryState(string typed)
    {
        Typed = Clip(typed, GlossaryView.MaxFilterLength);
    }

    public string Typed { get; }
}

/// <summary>The People page's two filters, as value keys (blank: All).</summary>
internal sealed class PeopleState : PageState
{
    public PeopleState(string affiliation, string role)
    {
        Affiliation = affiliation;
        Role = role;
    }

    public string Affiliation { get; }

    public string Role { get; }
}

/// <summary>The Decisions view's expanded rows; its tag is the trail entry's.</summary>
internal sealed class DecisionsState : PageState
{
    public DecisionsState(IEnumerable<(string Note, int Line)> expanded)
    {
        Expanded = expanded.ToList();
    }

    public IReadOnlyList<(string Note, int Line)> Expanded { get; }
}

/// <summary>A question's page: the choice, what was typed, and a fingerprint of what the choice was made in.</summary>
internal sealed class QuestionState : PageState
{
    public QuestionState(string? chosen, string reason, bool adding, string title, string pros, string cons, string optionReason, byte[]? asked)
    {
        Chosen = chosen;
        Reason = Clip(reason, MaxDraftLength);
        Adding = adding;
        Title = Clip(title, MaxDraftLength);
        Pros = Clip(pros, MaxDraftLength);
        Cons = Clip(cons, MaxDraftLength);
        OptionReason = Clip(optionReason, MaxDraftLength);
        Asked = asked;
    }

    public string? Chosen { get; }

    public string Reason { get; }

    public bool Adding { get; }

    public string Title { get; }

    public string Pros { get; }

    public string Cons { get; }

    public string OptionReason { get; }

    /// <summary>The <see cref="Fingerprint"/> of the question last shown open; null when none was.</summary>
    public byte[]? Asked { get; }

    /// <summary>
    /// A hash over the question and its options, of a fixed size and without their text: equal exactly when
    /// <see cref="DecisionQuestion.SameAs"/> holds.
    /// </summary>
    public static byte[] Fingerprint(DecisionQuestion question)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Add(hash, TagParser.CollapseWhitespace(question.Asked));
        Add(hash, question.Options.More ? "more" : "all");
        AddAll(hash, question.Options.Options.Select(o => o.Text).ToList());
        foreach (DecisionOption option in question.Options.Options)
        {
            AddAll(hash, option.Pros);
            AddAll(hash, option.Cons);
        }

        AddAll(hash, question.Places.Texts.Select(t => TagParser.CollapseWhitespace(t)).ToList());
        return hash.GetHashAndReset();
    }

    private static void AddAll(IncrementalHash hash, IReadOnlyCollection<string> texts)
    {
        hash.AppendData(BitConverter.GetBytes(texts.Count));
        foreach (string text in texts)
        {
            Add(hash, text);
        }
    }

    // Each text after its length, so no two different lists give the same bytes.
    private static void Add(IncrementalHash hash, string text)
    {
        byte[] bytes = Encoding.Unicode.GetBytes(text);
        hash.AppendData(BitConverter.GetBytes(bytes.Length));
        hash.AppendData(bytes);
    }
}

/// <summary>Inbox triage: the open form, its fields and the inbox line it was opened for.</summary>
internal sealed class TriageState : PageState
{
    public TriageState(int form, InboxItem item, string title, string todo, string date, string name, string person, string later, int maxTodo)
    {
        Form = form;
        Item = item;
        Title = Clip(title, NoteStore.MaxNameLength);
        Todo = Clip(todo, maxTodo);
        Date = Clip(date, 10);
        Name = Clip(name, NoteStore.MaxNameLength);
        Person = Clip(person, NoteStore.MaxTitleLength);
        Later = Clip(later, 10);
    }

    public int Form { get; }

    public InboxItem Item { get; }

    public string Title { get; }

    public string Todo { get; }

    public string Date { get; }

    public string Name { get; }

    public string Person { get; }

    public string Later { get; }
}

/// <summary>The appointment page's typed note title.</summary>
internal sealed class AppointmentState : PageState
{
    /// <summary>The most chars the title's field takes.</summary>
    internal const int MaxTitleLength = 200;

    public AppointmentState(string title)
    {
        Title = Clip(title, MaxTitleLength);
    }

    public string Title { get; }
}

/// <summary>
/// The mail digest's rows as last read, so a step reads no mail; without those accepted or dismissed. The page works on
/// this object itself, so a page shown again while a read or an Accept still runs sees it run and gets its result.
/// </summary>
internal sealed class MailState : PageState
{
    /// <summary>A read or an Accept ended after its page was left; the page shown now renders again.</summary>
    public event Action? Ended;

    public OutlookStatus? Status { get; set; }

    public List<MailRow> Rows { get; set; } = [];

    public bool Reading { get; set; }

    public bool Running { get; set; }

    public void End() => Ended?.Invoke();
}

/// <summary>One shown suggestion of the mail digest and its Accept button.</summary>
internal sealed class MailRow
{
    public MailRow(MailSuggestion suggestion)
    {
        Suggestion = suggestion;
    }

    public MailSuggestion Suggestion { get; }

    public ElementReference AcceptButton { get; set; }

    /// <summary>The type name only, as for <see cref="PageState"/>.</summary>
    public override string ToString() => nameof(MailRow);
}

/// <summary>How far back the Journal was loaded.</summary>
internal sealed class JournalState : PageState
{
    public JournalState(DateOnly oldest)
    {
        Oldest = oldest;
    }

    public DateOnly Oldest { get; }
}
