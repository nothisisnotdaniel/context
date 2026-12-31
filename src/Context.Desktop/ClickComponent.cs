using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace Context;

/// <summary>
/// Base of the components with buttons that open a note or a page (job 1144): it handles events as
/// <see cref="ComponentBase"/> does and hands a click's modifier keys to <see cref="PaneClick"/>, where Main reads them.
/// </summary>
public abstract class ClickComponent : ComponentBase, IHandleEvent
{
    Task IHandleEvent.HandleEventAsync(EventCallbackWorkItem callback, object? arg)
    {
        Task task = RunEvent(callback, arg);
        bool pending = task.Status is not (TaskStatus.RanToCompletion or TaskStatus.Canceled);
        StateHasChanged();
        return pending ? RenderAfterAsync(task) : Task.CompletedTask;
    }

    /// <summary>Runs an event's handler; a mouse event's modifier keys go along.</summary>
    private protected static Task RunEvent(EventCallbackWorkItem callback, object? arg) =>
        arg is MouseEventArgs mouse
            ? PaneClick.During(mouse.CtrlKey, mouse.MetaKey, () => callback.InvokeAsync(arg))
            : callback.InvokeAsync(arg);

    private async Task RenderAfterAsync(Task task)
    {
        try
        {
            await task;
        }
        catch
        {
            if (task.IsCanceled)
            {
                return;
            }

            throw;
        }

        StateHasChanged();
    }
}
