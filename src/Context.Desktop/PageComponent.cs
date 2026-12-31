using Microsoft.AspNetCore.Components;

namespace Context;

/// <summary>
/// Base of the pages and panels a pane shows in the note's place or above it (job 1150): reports once when the first load
/// has rendered, so the pane can be scrolled back, and keeps its <see cref="PageState"/> in the trail entry's slot.
/// </summary>
public abstract class PageComponent : StateComponent
{
    private bool reported;

    /// <summary>Called once, after the render that shows the first load; not when the page went before that.</summary>
    [Parameter]
    public Func<Task>? OnShown { get; set; }

    /// <summary>The trail entry's slot; the page takes its state from it when it is made and leaves it there when it goes.</summary>
    [Parameter]
    public PageSlot? Slot { get; set; }

    /// <summary>Job 1156: the page came back beside the active pane, so it doesn't take the focus as it opens.</summary>
    [Parameter]
    public bool Quiet { get; set; }

    /// <summary>Whether the first load has ended, so a render now shows its result.</summary>
    protected abstract bool PageLoaded { get; }

    /// <summary>What to keep for the next time; null: nothing.</summary>
    private protected virtual PageState? KeepState() => null;

    /// <summary>Takes over a kept state, before the first load.</summary>
    private protected virtual void RestoreState(PageState state)
    {
    }

    protected override void OnInitialized()
    {
        base.OnInitialized();
        if (Slot?.State is { } state)
        {
            RestoreState(state);
        }
    }

    protected override void OnDisposing()
    {
        HandBack();
        base.OnDisposing();
    }

    /// <summary>Leaves the state in the slot; also called by an action that ends after the page went.</summary>
    protected void HandBack()
    {
        if (Slot is { } slot)
        {
            slot.State = KeepState();
        }
    }

    /// <summary>Reports the first load; an overriding page calls it last, after it set its focus.</summary>
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        await base.OnAfterRenderAsync(firstRender);
        if (!reported && !Disposed && PageLoaded)
        {
            reported = true;
            if (OnShown is { } shown)
            {
                await shown();
            }
        }
    }
}
