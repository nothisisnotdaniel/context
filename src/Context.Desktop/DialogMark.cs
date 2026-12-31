using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace Context;

/// <summary>
/// Stands inside every dialog's markup and counts it in <see cref="OpenDialogs"/> while it is shown (job 1150); it renders
/// nothing.
/// </summary>
public sealed class DialogMark : ComponentBase, IDisposable
{
    private IDisposable? opened;

    [Inject]
    internal OpenDialogs Dialogs { get; set; } = null!;

    public void Dispose() => opened?.Dispose();

    protected override void OnInitialized() => opened = Dialogs.Open();

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
    }
}
