namespace Context;

/// <summary>
/// The priority of a todo from <c>todos.json</c> (job 657). A todo without one (<c>null</c>) has normal priority. It
/// is stored as the <c>priority</c> string <c>high</c> or <c>low</c> (lower case, exactly; see
/// <see cref="TodoPriorities.TryParseStored"/>).
/// </summary>
internal enum TodoPriority
{
    /// <summary>Shown before the normal todos.</summary>
    High,

    /// <summary>Shown after the normal todos.</summary>
    Low,
}

/// <summary>The stored and shown forms of <see cref="TodoPriority"/>.</summary>
internal static class TodoPriorities
{
    /// <summary>The stored form: <c>high</c> or <c>low</c>.</summary>
    public static string Stored(this TodoPriority priority) => priority switch
    {
        TodoPriority.High => "high",
        TodoPriority.Low => "low",
        _ => throw new ArgumentOutOfRangeException(nameof(priority)),
    };

    /// <summary>The text shown for it: <c>High</c> or <c>Low</c> (English).</summary>
    public static string Label(this TodoPriority priority) => priority switch
    {
        TodoPriority.High => "High",
        TodoPriority.Low => "Low",
        _ => throw new ArgumentOutOfRangeException(nameof(priority)),
    };

    /// <summary>
    /// Reads a stored priority: exactly <c>high</c> or <c>low</c>; anything else (other case, <c>normal</c>) is
    /// <c>false</c>.
    /// </summary>
    public static bool TryParseStored(string? stored, out TodoPriority priority)
    {
        switch (stored)
        {
            case "high":
                priority = TodoPriority.High;
                return true;
            case "low":
                priority = TodoPriority.Low;
                return true;
            default:
                priority = default;
                return false;
        }
    }
}
