namespace Context;

/// <summary>
/// The suggestions <c>TodoSuggestionsDialog</c> starts with (job 1101). Public only because a component parameter
/// carries them, like <see cref="ShownAiSummary"/>; nothing outside this assembly can create or read one.
/// </summary>
public sealed class ShownTodoSuggestions
{
    internal ShownTodoSuggestions(IReadOnlyList<AiTodoSuggestion> suggestions)
    {
        Suggestions = suggestions;
    }

    internal IReadOnlyList<AiTodoSuggestion> Suggestions { get; }

    public override string ToString() => nameof(ShownTodoSuggestions);
}
