using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Context;

/// <summary>
/// The budget and prices of one graph (job 1094). Either is <c>null</c> when what is stored is not valid: then no
/// request goes out until the user saves it again.
/// </summary>
internal sealed class AiCostSetting
{
    /// <summary>The budget of a graph that has not set one, in US dollars a month.</summary>
    public const decimal DefaultBudget = 5;

    /// <summary>The highest budget that can be set.</summary>
    public const decimal MaxBudget = 10_000;

    /// <summary>The most decimals of a budget.</summary>
    public const int MaxBudgetDecimals = 2;

    /// <summary>
    /// <paramref name="amounts"/> holds the input, then the output price of each row of
    /// <see cref="AiPriceList.Defaults"/>, <c>null</c> for one that is not valid.
    /// </summary>
    public AiCostSetting(decimal? budget, IReadOnlyList<decimal?> amounts)
    {
        Budget = budget;
        Amounts = [.. amounts];
        Prices = amounts.All(a => a is not null) ? AiPriceList.Of([.. amounts.Select(a => a!.Value)]) : null;
    }

    /// <summary>US dollars a month.</summary>
    public decimal? Budget { get; }

    /// <summary>The price of each field of Settings, <c>null</c> for one that is not valid.</summary>
    public IReadOnlyList<decimal?> Amounts { get; }

    /// <summary>The prices, or <c>null</c> when one of <see cref="Amounts"/> is not valid.</summary>
    public AiPriceList? Prices { get; }

    /// <summary>From 0 to <see cref="MaxBudget"/>, with at most <see cref="MaxBudgetDecimals"/> decimals.</summary>
    public static bool IsBudget(decimal budget) =>
        budget >= 0 && budget <= MaxBudget && decimal.Round(budget, MaxBudgetDecimals) == budget;

    /// <summary>
    /// The amount the user typed: digits with at most one <c>.</c> or <c>,</c> as the decimal sign and at most
    /// <paramref name="decimals"/> digits after it. Anything else, such as a sign or a thousands separator, gives
    /// <c>null</c>. The range is not checked.
    /// </summary>
    public static decimal? ParseAmount(string text, int decimals)
    {
        string typed = text.Trim().Replace(',', '.');
        int point = typed.IndexOf('.', StringComparison.Ordinal);
        string fraction = point < 0 ? string.Empty : typed[(point + 1)..];
        if (typed.Length > 20
            || (point >= 0 && fraction.Length == 0)
            || fraction.Length > decimals
            || !(point < 0 ? typed : typed[..point] + fraction).All(char.IsAsciiDigit))
        {
            return null;
        }

        return decimal.TryParse(typed, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal amount)
            ? amount
            : null;
    }
}

/// <summary>One line of the cost log (job 1094). It never holds note text, a note name, a reply or the key.</summary>
internal sealed record AiCostEntry
{
    private const string DateFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";
    private const decimal MaxCost = 1_000_000_000;

    // A name given twice, such as two costs, makes a line damaged.
    private static readonly JsonDocumentOptions Strict = new JsonDocumentOptions { AllowDuplicateProperties = false };

    public AiCostEntry(
        DateTime utc, string feature, string model, long inputTokens, long outputTokens, decimal cost, bool estimated)
    {
        Date = utc.ToString(DateFormat, CultureInfo.InvariantCulture);
        Year = utc.Year;
        Month = utc.Month;
        Feature = feature;
        Model = model;
        InputTokens = inputTokens;
        OutputTokens = outputTokens;
        Cost = cost;
        Estimated = estimated;
    }

    /// <summary>The UTC time of the check before sending, as written in the log.</summary>
    public string Date { get; }

    public int Year { get; }

    public int Month { get; }

    /// <summary>The feature's name, a fixed text of the app.</summary>
    public string Feature { get; }

    /// <summary>The model id.</summary>
    public string Model { get; }

    public long InputTokens { get; }

    public long OutputTokens { get; }

    /// <summary>US dollars, not rounded.</summary>
    public decimal Cost { get; }

    /// <summary>True when the real tokens are not known and the highest possible ones stand in.</summary>
    public bool Estimated { get; }

    /// <summary>True when both are about the same request, whatever their tokens.</summary>
    public bool IsSameRequest(AiCostEntry other) => Date == other.Date && Feature == other.Feature && Model == other.Model;

    /// <summary>The line as UTF-8, with its line break.</summary>
    public byte[] ToLine()
    {
        ArrayBufferWriter<byte> buffer = new ArrayBufferWriter<byte>();
        using (Utf8JsonWriter writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("date", Date);
            writer.WriteString("feature", Feature);
            writer.WriteString("model", Model);
            writer.WriteNumber("inputTokens", InputTokens);
            writer.WriteNumber("outputTokens", OutputTokens);
            writer.WriteNumber("cost", Cost);
            if (Estimated)
            {
                writer.WriteBoolean("estimated", true);
            }

            writer.WriteEndObject();
        }

        return [.. buffer.WrittenSpan, (byte)'\n'];
    }

    /// <summary>
    /// The entry of <paramref name="line"/>, or <c>null</c> when it is no valid one. Names this version doesn't know
    /// are ignored.
    /// </summary>
    public static AiCostEntry? Parse(ReadOnlyMemory<byte> line)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(line, Strict);
            JsonElement root = document.RootElement;
            if (!DateTime.TryParseExact(
                    root.GetProperty("date").GetString(),
                    DateFormat,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out DateTime utc))
            {
                return null;
            }

            string? feature = root.GetProperty("feature").GetString();
            string? model = root.GetProperty("model").GetString();
            long input = root.GetProperty("inputTokens").GetInt64();
            long output = root.GetProperty("outputTokens").GetInt64();
            decimal cost = root.GetProperty("cost").GetDecimal();
            bool estimated = root.TryGetProperty("estimated", out JsonElement mark) && mark.GetBoolean();
            if (string.IsNullOrWhiteSpace(feature) || string.IsNullOrWhiteSpace(model)
                || input < 0 || output < 0 || cost < 0 || cost > MaxCost)
            {
                return null;
            }

            return new AiCostEntry(utc, feature, model, input, output, cost, estimated);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }
}

/// <summary>What the cost log says about one month (job 1094): the sum, or why it can't be told.</summary>
internal sealed class AiMonth
{
    public AiMonth(decimal spent)
    {
        Spent = spent;
    }

    public AiMonth(AiRefusal problem, AiCostDetail? detail = null)
    {
        Problem = problem;
        Detail = detail;
    }

    /// <summary>The month's costs in US dollars, not rounded; 0 when there is a <see cref="Problem"/>.</summary>
    public decimal Spent { get; }

    /// <summary>
    /// <see cref="AiRefusal.CostLogUnusable"/> or <see cref="AiRefusal.CostLogDamaged"/>, or <c>null</c>.
    /// </summary>
    public AiRefusal? Problem { get; }

    /// <summary>The damaged line, or <c>null</c>.</summary>
    public AiCostDetail? Detail { get; }
}

/// <summary>
/// The AI costs of one graph (job 1094). <c>ai-costs.jsonl</c> has one line per request that was sent; Context only
/// ever adds to it. <c>.ai-costs.lock</c> is held while a request runs, so that two can't spend the same money, and
/// holds the running request's line with its highest cost, so that a crash doesn't lose it. All sums are
/// <see cref="decimal"/>.
/// </summary>
internal sealed class AiCosts
{
    /// <summary>The log's name in the data folder.</summary>
    public const string FileName = "ai-costs.jsonl";

    /// <summary>The name of the lock file, which also holds the line of the running request.</summary>
    public const string LockFileName = ".ai-costs.lock";

    /// <summary>Counted on top of a text's bytes, for what the API adds around it.</summary>
    public const int ExtraInputTokens = 1000;

    // A longer line is no entry of Context.
    private const int MaxLineBytes = 16 * 1024;

    private readonly string logPath;
    private readonly string lockPath;

    public AiCosts(string root)
    {
        logPath = Path.Combine(root, FileName);
        lockPath = Path.Combine(root, LockFileName);
    }

    /// <summary>
    /// The line of <paramref name="preview"/> at its highest cost, worked out without a request: a token is never
    /// shorter than one byte, so the text's UTF-8 bytes and <see cref="ExtraInputTokens"/> are the most input tokens.
    /// </summary>
    public static AiCostEntry Highest(AiPreview preview, AiPriceList prices, DateTime utc)
    {
        long input = Encoding.UTF8.GetByteCount(preview.Text) + (long)ExtraInputTokens;
        decimal cost = prices.HighestCostOf(preview.Model, input, preview.MaxReplyTokens);
        return new AiCostEntry(utc, preview.Feature, preview.Model.Id, input, preview.MaxReplyTokens, cost, estimated: true);
    }

    /// <summary>
    /// The costs in the UTC month of <paramref name="utc"/>. A missing log has none. Reads the whole log, so that a
    /// damaged line of any month is found, and writes nothing.
    /// </summary>
    public AiMonth Month(DateTime utc) => Read(utc, null, out _);

    /// <summary>
    /// Takes the graph's lock and adds a line that a crash left in it to the log. Gives why that failed, or
    /// <c>null</c> with <paramref name="run"/>, which the caller disposes.
    /// </summary>
    public AiMonth? Begin(DateTime utc, out Run? run)
    {
        run = null;
        FileStream held;
        try
        {
            held = PrivateFile.OpenLock(lockPath);
        }
        catch (IOException e) when (RegularFile.IsInUse(e))
        {
            return new AiMonth(AiRefusal.Running);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new AiMonth(AiRefusal.CostLockUnusable);
        }

        Run taken = new Run(this, held);
        AiMonth? problem = null;
        try
        {
            problem = AddWaiting(taken, utc);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problem = new AiMonth(AiRefusal.CostLockUnusable);
        }
        finally
        {
            if (problem is not null)
            {
                taken.Dispose();
            }
        }

        run = problem is null ? taken : null;
        return problem;
    }

    private AiMonth? AddWaiting(Run run, DateTime utc)
    {
        if (run.Waiting() is not { } waiting)
        {
            return null;
        }

        AiMonth month = Read(utc, waiting, out bool logged);
        if (month.Problem is not null)
        {
            return month;
        }

        if (!logged && !TryAdd(waiting))
        {
            return new AiMonth(AiRefusal.CostLogUnusable);
        }

        run.Clear();
        return null;
    }

    // The month's sum, and whether the log has a line of the request of wanted.
    private AiMonth Read(DateTime utc, AiCostEntry? wanted, out bool found)
    {
        found = false;
        decimal spent = 0;
        int number = 0;
        try
        {
            // One that can't be written refuses as well, before the user is asked; it is not created here.
            using (RegularFile.Open(logPath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite, null))
            {
            }

            using FileStream log = RegularFile.Open(
                logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, null);
            foreach (ReadOnlyMemory<byte>? line in Lines(log))
            {
                number++;
                if (line is { } text && IsBlank(text.Span))
                {
                    continue;
                }

                if (line is not { } bytes || AiCostEntry.Parse(bytes) is not { } entry)
                {
                    return new AiMonth(AiRefusal.CostLogDamaged, new AiCostDetail(number));
                }

                found |= wanted is not null && entry.IsSameRequest(wanted);
                if (entry.Year == utc.Year && entry.Month == utc.Month)
                {
                    spent += entry.Cost;
                }
            }

            return new AiMonth(spent);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return new AiMonth(0m);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new AiMonth(AiRefusal.CostLogUnusable);
        }
    }

    // Each line without its line break; null for one that is too long, after which nothing more is read. A byte order
    // mark, which some editors add when the user corrects a line, is skipped.
    private static IEnumerable<ReadOnlyMemory<byte>?> Lines(Stream log)
    {
        using BufferedStream buffered = new BufferedStream(log, 64 * 1024);
        byte[] line = new byte[MaxLineBytes];
        int length = 0;
        bool first = true;
        while (true)
        {
            int next = buffered.ReadByte();
            if (next is -1 or '\n')
            {
                if (next == -1 && length == 0)
                {
                    yield break;
                }

                int start = first && line.AsSpan(0, length).StartsWith("\uFEFF"u8) ? 3 : 0;
                yield return line.AsMemory(start, length - start);
                if (next == -1)
                {
                    yield break;
                }

                first = false;
                length = 0;
                continue;
            }

            if (length == MaxLineBytes)
            {
                yield return null;
                yield break;
            }

            line[length] = (byte)next;
            length++;
        }
    }

    private static bool IsBlank(ReadOnlySpan<byte> line) => line.IndexOfAnyExcept(" \t\r"u8) < 0;

    // Adds the line at the end, on its own line also when the last one has no line break, and waits for the disk.
    private bool TryAdd(AiCostEntry entry)
    {
        try
        {
            using FileStream log = PrivateFile.OpenAppend(logPath);
            byte[] line = entry.ToLine();
            if (log.Length > 0)
            {
                log.Seek(-1, SeekOrigin.End);
                if (log.ReadByte() != '\n')
                {
                    line = [(byte)'\n', .. line];
                }
            }

            log.Write(line);
            log.Flush(flushToDisk: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The held lock of one request, from its check until its line is in the log.</summary>
    internal sealed class Run : IDisposable
    {
        private readonly AiCosts costs;
        private readonly FileStream held;

        public Run(AiCosts costs, FileStream held)
        {
            this.costs = costs;
            this.held = held;
        }

        /// <summary>
        /// Keeps <paramref name="highest"/> in the lock file in case Context ends before <see cref="Finish"/>, after
        /// making sure the log can be written. Gives why it can't be sent, or <c>null</c>.
        /// </summary>
        public AiRefusal? Keep(AiCostEntry highest)
        {
            try
            {
                using FileStream log = PrivateFile.OpenAppend(costs.logPath);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return AiRefusal.CostLogUnusable;
            }

            try
            {
                held.SetLength(0);
                held.Write(highest.ToLine());
                held.Flush(flushToDisk: true);
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Nothing is sent, so nothing may wait there.
                Clear();
                return AiRefusal.CostLockUnusable;
            }
        }

        /// <summary>
        /// Adds <paramref name="entry"/> to the log. When that fails, the line of <see cref="Keep"/> stays in the lock
        /// file and the next request adds it.
        /// </summary>
        public void Finish(AiCostEntry entry)
        {
            if (costs.TryAdd(entry))
            {
                Clear();
            }
        }

        /// <summary>Frees the lock.</summary>
        public void Dispose()
        {
            try
            {
                held.Dispose();
            }
            catch (IOException)
            {
                // A last flush that failed; the file is closed all the same.
            }
        }

        /// <summary>
        /// The line left by a request that did not finish, or <c>null</c>. Anything but one complete line was written
        /// before a request went out, so it doesn't count.
        /// </summary>
        internal AiCostEntry? Waiting()
        {
            if (held.Length is 0 or > MaxLineBytes)
            {
                return null;
            }

            byte[] content = new byte[held.Length];
            held.Seek(0, SeekOrigin.Begin);
            held.ReadExactly(content);
            return content[^1] == '\n' ? AiCostEntry.Parse(content) : null;
        }

        /// <summary>Empties the lock file; one that stays full is no harm, because its line is in the log.</summary>
        internal void Clear()
        {
            try
            {
                held.SetLength(0);
                held.Flush(flushToDisk: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The next request finds the line in the log and doesn't add it again.
            }
        }
    }
}
