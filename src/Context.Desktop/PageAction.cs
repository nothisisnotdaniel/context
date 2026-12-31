namespace Context;

/// <summary>
/// An action of the shown page in its More actions menu (PageMenu): its id (also the item's class), its label and,
/// for an on/off action such as History, whether it is on (null for a plain action). Public because it is the type of
/// a component parameter (PageMenu.PageActions), which must be public. An optional title becomes the item's tooltip.
/// </summary>
public sealed record PageAction
{
    public PageAction(string id, string label, bool? @checked = null, string? title = null)
    {
        Id = id;
        Label = label;
        Checked = @checked;
        Title = title;
    }

    public string Id { get; }

    public string Label { get; }

    public bool? Checked { get; }

    public string? Title { get; }
}
