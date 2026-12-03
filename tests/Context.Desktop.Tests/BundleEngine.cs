using Jint;

namespace Context.Tests;

/// <summary>
/// Makes the Jint engine every editor-bundle test runs <c>editor.js</c> in. A script that runs away is stopped by a
/// count of statements, not by the clock, so a busy or stalled machine (other test runs, a load average of 20) can't
/// make a sound script fail. Regular expressions still need a clock limit (.NET checks no count for them); it stays
/// below the 60 s hang timeout, so a regex that really backtracks without end still fails its own test by name.
/// </summary>
public static class BundleEngine
{
    /// <summary>
    /// The most statements one <c>Execute</c> or <c>Evaluate</c> may run (Jint counts from 0 again on each call).
    /// Measured: loading the bundle runs under 150,000 and the largest call (highlighting 20,000 chars of C#,
    /// <c>CodeBlockBundleTests.Tokens_OverTheLimit_Empty</c>) between 400,000 and 500,000, so this leaves 20 times room.
    /// </summary>
    public const int MaxStatements = 10_000_000;

    /// <summary>How long one regular expression match may take before Jint stops it.</summary>
    public static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(45);

    /// <summary>A new engine with the limits above; nothing is loaded into it yet.</summary>
    public static Engine Create() =>
        new Engine(options => options.MaxStatements(MaxStatements).RegexTimeoutInterval(RegexTimeout));
}
