namespace Context;

/// <summary>Which exceptions from a parser of untrusted text a caller may catch and treat as unreadable input.</summary>
internal static class ParserFailure
{
    /// <summary>
    /// False for the exceptions .NET treats as corrupting the process (<see cref="OutOfMemoryException"/>,
    /// <see cref="StackOverflowException"/>, <see cref="AccessViolationException"/>), which must propagate; true
    /// for every other one.
    /// </summary>
    public static bool IsRecoverable(Exception exception) =>
        exception is not (OutOfMemoryException or StackOverflowException or AccessViolationException);
}
