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
