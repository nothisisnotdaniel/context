using System.Diagnostics;

namespace Context.Tests;

/// <summary>
/// Checks that code runs in linear time on a busy machine (other test runs, a load average of 20) without letting a
/// slow one through. The code may take its fixed bound or, when the machine is slower than that allows,
/// <c>limit</c> times a plain reference loop over the same text, timed just before it on the same thread. It gets up
/// to <see cref="Runs"/> tries, interleaved with the reference, and passes on the first one within the bound, so a
/// stall during one try fails nothing. Code that turns quadratic on these long inputs misses both bounds by far on
/// every try.
/// </summary>
internal static class ScaledTiming
{
    /// <summary>The most tries of the code, each after a run of the reference loop.</summary>
    public const int Runs = 5;

    /// <summary>How many passes the reference loop makes over the text, so its time is well above timer noise.</summary>
    public const int ReferencePasses = 2;

    /// <summary>After this long in all, no further try starts (a regression fails here, before the hang timeout).</summary>
    public static readonly TimeSpan GiveUpAfter = TimeSpan.FromSeconds(30);

    // 525: what the parser tests' hostile parses (PersonParserTests, TagParserTests, NoteLinkParserTests) may take:
    // HostileBound (the fixed bound these tests always had) or, on a machine slower than that allows, HostileLimit times
    // the reference loop. Measured (Apple silicon): at most 4.5 times idle, up to 13 times in a full run next to two
    // Desktop runs (load 37); a parse that rescans to the end of the line from every opener takes seconds and hundreds
    // of times the reference on these lines.

    /// <summary>The fixed bound of a hostile parse in the parser tests.</summary>
    public static readonly TimeSpan HostileBound = TimeSpan.FromSeconds(2);

    /// <summary>How many times the reference loop a hostile parse in the parser tests may take.</summary>
    public const double HostileLimit = 25;

    private static int sink;

    /// <summary>
    /// Asserts that <paramref name="work"/> takes at most <paramref name="bound"/>, or at most <paramref name="limit"/>
    /// times the reference loop over <paramref name="text"/> when that is longer, in at least one of its tries.
    /// </summary>
    public static void AssertWithin(TimeSpan bound, double limit, string text, Action work)
    {
        Stopwatch total = Stopwatch.StartNew();
        TimeSpan workBest = TimeSpan.MaxValue;
        TimeSpan referenceBest = TimeSpan.MaxValue;
        int tries = 0;
        while (tries < Runs && total.Elapsed < GiveUpAfter)
        {
            tries++;
            Stopwatch watch = Stopwatch.StartNew();
            Reference(text);
            watch.Stop();
            referenceBest = watch.Elapsed < referenceBest ? watch.Elapsed : referenceBest;

            watch.Restart();
            work();
            watch.Stop();
            workBest = watch.Elapsed < workBest ? watch.Elapsed : workBest;
            if (watch.Elapsed <= Allowed(bound, limit, referenceBest))
            {
                return;
            }
        }

        Assert.Fail(
            $"best of {tries} tries took {workBest.TotalMilliseconds:F1} ms, over the bound of {bound.TotalMilliseconds:F0} ms "
            + $"and over {limit} times the reference loop over the same {text.Length} chars "
            + $"({referenceBest.TotalMilliseconds:F1} ms)");
    }

    private static TimeSpan Allowed(TimeSpan bound, double limit, TimeSpan reference)
    {
        TimeSpan scaled = TimeSpan.FromTicks((long)(reference.Ticks * limit));
        return scaled > bound ? scaled : bound;
    }

    // One step per char that the JIT can't turn into a vector search: about what a hand-written scanner does per char.
    private static void Reference(string text)
    {
        int hash = 0;
        for (int pass = 0; pass < ReferencePasses; pass++)
        {
            foreach (char c in text)
            {
                hash = (hash * 31) + c;
                if (c == '[' || c == '`')
                {
                    hash ^= pass;
                }
            }
        }

        Volatile.Write(ref sink, hash);
    }
}
