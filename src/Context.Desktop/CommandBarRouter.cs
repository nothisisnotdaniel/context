namespace Context;

/// <summary>Where a command bar line goes (job 282).</summary>
internal enum CommandBarTarget
{
    /// <summary>Nothing runs; <see cref="CommandBarRoute.Error"/> says why.</summary>
    None,

    /// <summary>Context's own commands (<c>todo</c>, <c>note</c>, <c>capture</c>), with <see cref="CommandBarRoute.ContextLine"/>.</summary>
    Context,
}

/// <summary>What <see cref="CommandBarRouter.Route"/> made of a line.</summary>
internal sealed class CommandBarRoute
{
    public CommandBarRoute(CommandBarTarget target, string contextLine, string error)
    {
        Target = target;
        ContextLine = contextLine;
        Error = error;
    }

    public CommandBarTarget Target { get; }

    /// <summary>The trimmed line for Context's hook (Context only, else empty).</summary>
    public string ContextLine { get; }

    /// <summary>The fixed text shown when nothing runs (None only, else empty).</summary>
    public string Error { get; }

    public override string ToString() => nameof(CommandBarRoute);
}

/// <summary>One completion row of the command bar: the whole line it puts in the input, and what the row shows.</summary>
internal sealed class CommandBarSuggestion
{
    public CommandBarSuggestion(string line, string label, string detail)
    {
        Line = line;
        Label = label;
        Detail = detail;
    }

    /// <summary>The line the input holds after Tab, ending in a space.</summary>
    public string Line { get; }

    public string Label { get; }

    public string Detail { get; }

    public override string ToString() => nameof(CommandBarSuggestion);
}

/// <summary>A command the bar suggests: its name and a short description.</summary>
internal sealed class CommandBarCommand
{
    public CommandBarCommand(string name, string description)
    {
        Name = name;
        Description = description;
    }

    public string Name { get; }

    public string Description { get; }

    public override string ToString() => nameof(CommandBarCommand);
}

/// <summary>
/// The command bar's rules (job 282), pure: whether a line runs (<see cref="Route"/>) and what the bar suggests while
/// typing (<see cref="Suggest"/>). It reads no file.
/// </summary>
internal static class CommandBarRouter
{
    /// <summary>The longest line (trimmed) that runs.</summary>
    public const int MaxLineLength = 300;

    /// <summary>The most suggestions shown.</summary>
    public const int MaxSuggestions = 6;

    public const string EmptyText = "Type a command.";

    public const string TooLongText = "The command is too long.";

    /// <summary>The answer to a line whose first word is not one of <see cref="ContextCommands"/>.</summary>
    public const string UnknownText = "Type todo, note or capture.";

    /// <summary>Context's own commands in the bar, the only ones it runs.</summary>
    public static readonly IReadOnlyList<CommandBarCommand> ContextCommands =
    [
        new CommandBarCommand("todo", "Add a todo: <date|today|tomorrow|every …> [HH:mm] <text>"),
        new CommandBarCommand("note", "Add a line to today's note"),
        new CommandBarCommand("capture", "Capture text to the inbox"),
    ];

    private static readonly char[] Whitespace = [' ', '\t', '\r', '\n', '\v', '\f'];

    /// <summary>
    /// Routes a line: trimmed; over <see cref="MaxLineLength"/> is <see cref="TooLongText"/>; empty is
    /// <see cref="EmptyText"/>; a first word <c>todo</c>, <c>note</c> or <c>capture</c> (ignoring case) goes to
    /// Context; any other line is <see cref="UnknownText"/> and nothing runs.
    /// </summary>
    public static CommandBarRoute Route(string? line)
    {
        string trimmed = (line ?? string.Empty).Trim();
        if (trimmed.Length > MaxLineLength)
        {
            return Refused(TooLongText);
        }

        string[] words = trimmed.Split(Whitespace, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            return Refused(EmptyText);
        }

        if (IsContextCommand(words[0]))
        {
            return new CommandBarRoute(CommandBarTarget.Context, trimmed, string.Empty);
        }

        return Refused(UnknownText);
    }

    /// <summary>
    /// The suggestions for a line as typed, at most <see cref="MaxSuggestions"/>: while no whitespace follows the
    /// command word, the names of <see cref="ContextCommands"/> ranked by <see cref="CommandMatcher"/>, an exact name
    /// first. Anything else suggests nothing.
    /// </summary>
    public static IReadOnlyList<CommandBarSuggestion> Suggest(string? line)
    {
        string text = (line ?? string.Empty).TrimStart();
        if (text.Length > MaxLineLength)
        {
            return [];
        }

        string word = FirstWord(text);
        if (word.Length == 0 || word.Length != text.Length)
        {
            return [];
        }

        // An exact name first, then the matcher's order; each command once.
        IEnumerable<CommandBarCommand> exact = ContextCommands
            .Where(c => string.Equals(c.Name, word, StringComparison.OrdinalIgnoreCase));
        IEnumerable<CommandBarCommand> matched = CommandMatcher.Match(ContextCommands, c => c.Name, word);
        return exact.Concat(matched)
            .Distinct()
            .Take(MaxSuggestions)
            .Select(c => new CommandBarSuggestion(c.Name + " ", c.Name, c.Description))
            .ToList();
    }

    private static CommandBarRoute Refused(string text) => new CommandBarRoute(CommandBarTarget.None, string.Empty, text);

    private static string FirstWord(string text)
    {
        int end = 0;
        while (end < text.Length && !char.IsWhiteSpace(text[end]))
        {
            end++;
        }

        return text[..end];
    }

    private static bool IsContextCommand(string word) =>
        ContextCommands.Any(c => string.Equals(c.Name, word, StringComparison.OrdinalIgnoreCase));
}
