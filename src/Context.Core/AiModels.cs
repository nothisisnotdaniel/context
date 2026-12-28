namespace Context;

/// <summary>One Claude model an AI request can go to (job 1087): the API's model id and the name people know.</summary>
internal sealed record AiModel
{
    public AiModel(string id, string name)
    {
        Id = id;
        Name = name;
    }

    /// <summary>The model id of the Claude API, as stored in <c>settings.json</c> and sent in a request.</summary>
    public string Id { get; }

    /// <summary>The name shown to the user.</summary>
    public string Name { get; }
}

/// <summary>The models a graph can choose from (job 1087); no other id is ever sent.</summary>
internal static class AiModels
{
    public static readonly AiModel Sonnet = new AiModel("claude-sonnet-5-6", "Sonnet 5.6");

    public static readonly AiModel Opus = new AiModel("claude-opus-5-6", "Opus 5.6");

    public static readonly AiModel Haiku = new AiModel("claude-haiku-5-5", "Haiku 5.5");

    /// <summary>Every model, in the order Settings shows them.</summary>
    public static IReadOnlyList<AiModel> All { get; } = [Sonnet, Opus, Haiku];

    /// <summary>The model of a graph that has not chosen one.</summary>
    public static AiModel Default => Sonnet;

    /// <summary>The model with exactly the id <paramref name="id"/>, or <c>null</c>.</summary>
    public static AiModel? Find(string? id) => All.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.Ordinal));
}

/// <summary>
/// One row of prices (job 1094), in US dollars per million tokens: a model's normal prices, or those for a request
/// with more input tokens than <see cref="OverTokens"/>.
/// </summary>
internal sealed record AiPrice
{
    public AiPrice(string key, string name, AiModel model, int overTokens, decimal input, decimal output)
    {
        Key = key;
        Name = name;
        Model = model;
        OverTokens = overTokens;
        Input = input;
        Output = output;
    }

    /// <summary>The row's name in <c>settings.json</c>.</summary>
    public string Key { get; }

    /// <summary>The name shown to the user.</summary>
    public string Name { get; }

    public AiModel Model { get; }

    /// <summary>The row counts only for more input tokens than this; 0 for a model's normal prices.</summary>
    public int OverTokens { get; }

    public decimal Input { get; }

    public decimal Output { get; }

    /// <summary>The same row with other prices.</summary>
    public AiPrice With(decimal input, decimal output) => new AiPrice(Key, Name, Model, OverTokens, input, output);
}

/// <summary>The prices of one graph (job 1094): every row of <see cref="Defaults"/>, in that order.</summary>
internal sealed class AiPriceList
{
    /// <summary>The highest price that can be set.</summary>
    public const decimal MaxPrice = 1000;

    /// <summary>The most decimals of a price.</summary>
    public const int MaxDecimals = 4;

    private const decimal Million = 1_000_000;

    public AiPriceList(IReadOnlyList<AiPrice> rows)
    {
        if (!rows.Select(r => r.Key).SequenceEqual(Defaults.Select(r => r.Key), StringComparer.Ordinal)
            || rows.Any(r => !IsPrice(r.Input) || !IsPrice(r.Output)))
        {
            throw new ArgumentException("Not a full list of valid prices.", nameof(rows));
        }

        Rows = [.. rows];
    }

    /// <summary>The filled-in prices, as published by Anthropic on 2026-12-28.</summary>
    public static IReadOnlyList<AiPrice> Defaults { get; } =
    [
        new AiPrice(AiModels.Sonnet.Id, AiModels.Sonnet.Name, AiModels.Sonnet, 0, 2m, 10m),
        new AiPrice(AiModels.Opus.Id, AiModels.Opus.Name, AiModels.Opus, 0, 4m, 20m),
        new AiPrice(AiModels.Haiku.Id, AiModels.Haiku.Name, AiModels.Haiku, 0, 0.10m, 0.50m),
        new AiPrice(
            AiModels.Haiku.Id + "-over-100000", AiModels.Haiku.Name + " over 100,000 input tokens", AiModels.Haiku, 100_000, 0.50m, 2.50m),
    ];

    /// <summary>
    /// The list with <paramref name="amounts"/>: the input, then the output price of each row of <see cref="Defaults"/>.
    /// Throws <see cref="ArgumentException"/> when one is no <see cref="IsPrice"/> or their number is wrong.
    /// </summary>
    public static AiPriceList Of(IReadOnlyList<decimal> amounts) => amounts.Count == 2 * Defaults.Count
        ? new AiPriceList([.. Defaults.Select((row, i) => row.With(amounts[2 * i], amounts[(2 * i) + 1]))])
        : throw new ArgumentException("Not a price for every field.", nameof(amounts));

    /// <summary>The rows, in the order Settings shows them.</summary>
    public IReadOnlyList<AiPrice> Rows { get; }

    /// <summary>More than 0, at most <see cref="MaxPrice"/>, with at most <see cref="MaxDecimals"/> decimals.</summary>
    public static bool IsPrice(decimal price) =>
        price > 0 && price <= MaxPrice && decimal.Round(price, MaxDecimals) == price;

    /// <summary>What a request with exactly these tokens cost, in US dollars, not rounded.</summary>
    public decimal CostOf(AiModel model, long inputTokens, long outputTokens)
    {
        AiPrice row = RowsFor(model, inputTokens).MaxBy(r => r.OverTokens)!;
        return Cost(inputTokens, row.Input, outputTokens, row.Output);
    }

    /// <summary>
    /// The most a request with at most these tokens can cost. Fewer input tokens may turn out to count by another row,
    /// so the highest price of every row that could apply is taken.
    /// </summary>
    public decimal HighestCostOf(AiModel model, long inputTokens, long outputTokens)
    {
        List<AiPrice> rows = [.. RowsFor(model, inputTokens)];
        return Cost(inputTokens, rows.Max(r => r.Input), outputTokens, rows.Max(r => r.Output));
    }

    private IEnumerable<AiPrice> RowsFor(AiModel model, long inputTokens) =>
        Rows.Where(r => r.Model == model && (r.OverTokens == 0 || inputTokens > r.OverTokens));

    private static decimal Cost(long inputTokens, decimal input, long outputTokens, decimal output) =>
        ((inputTokens * input) + (outputTokens * output)) / Million;
}
