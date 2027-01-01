using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;

namespace Context.Tests;

public sealed class ConfirmDialogTests : IDisposable
{
    private readonly BunitContext context = new();
    private readonly List<Confirmation> confirmed = [];
    private int cancelled;

    public ConfirmDialogTests() => context.Services.AddSingleton<OpenDialogs>();

    public void Dispose() => context.Dispose();

    // AC-6: an in-window modal dialog with the one-line question, a confirm button and Cancel; focus on Cancel.
    [Fact]
    public void Render_DialogWithQuestionAndButtons_FocusOnCancel()
    {
        IRenderedComponent<ConfirmDialog> cut = Render("Mark this todo done? a\nb <b>c</b>\u0001");

        IElement dialog = cut.Find("[role=dialog]");
        Assert.Equal("true", dialog.GetAttribute("aria-modal"));
        Assert.Equal("Mark this todo done? a b <b>c</b>�", cut.Find(".question").TextContent);
        Assert.Empty(cut.FindAll(".question b"));
        IReadOnlyList<IElement> buttons = cut.FindAll("button");
        Assert.Equal(["Mark done", "Cancel"], buttons.Select(b => b.TextContent).ToArray());
        Assert.All(buttons, b => Assert.Equal("button", b.GetAttribute("type")));
        JSRuntimeInvocation focus = context.JSInterop.VerifyFocusAsyncInvoke();
        ElementReference target = Assert.IsType<ElementReference>(focus.Arguments[0]);
        Assert.Equal(ElementRefs.Id<ConfirmDialog, ConfirmDialog>(cut, "cancelButton"), target.Id);
    }

    // AC-6: confirm hands a confirmation to the parent; Cancel and Esc only cancel.
    [Fact]
    public void Buttons_ConfirmCancelEsc()
    {
        IRenderedComponent<ConfirmDialog> cut = Render("Sure?");

        StaleClick.Fire(() => cut.Find("button.cancel"), e => e.ClickAsync(new MouseEventArgs()));
        StaleClick.Fire(() => cut.Find("[role=dialog]"), e => e.KeyDownAsync(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Escape" }));
        StaleClick.Fire(() => cut.Find("[role=dialog]"), e => e.KeyDownAsync(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Enter" }));
        Assert.Equal(2, cancelled);
        Assert.Empty(confirmed);

        StaleClick.Fire(() => cut.Find("button.confirm"), e => e.ClickAsync(new MouseEventArgs()));
        Assert.Single(confirmed);
        Assert.Equal(2, cancelled);
    }

    // AC-6: while busy both buttons are disabled and Esc does nothing.
    [Fact]
    public void Busy_ButtonsDisabled_EscIgnored()
    {
        IRenderedComponent<ConfirmDialog> cut = Render("Sure?", busy: true);

        Assert.All(cut.FindAll("button"), b => Assert.True(b.HasAttribute("disabled")));
        StaleClick.Fire(() => cut.Find("[role=dialog]"), e => e.KeyDownAsync(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Escape" }));
        Assert.Equal(0, cancelled);
        Assert.Empty(confirmed);
    }

    // 1170 AC-6: a second confirm button stands between the first and Cancel and has its own callback; focus stays on
    // Cancel, and only a dialog that asks for it wraps its button texts.
    [Fact]
    public void SecondButton_BetweenConfirmAndCancel_HasItsOwnCallback()
    {
        List<Confirmation> second = [];
        IRenderedComponent<ConfirmDialog> cut = RenderSecond(second, busy: false);

        Assert.Equal(["First", "Second <b>", "Cancel"], cut.FindAll("button").Select(b => b.TextContent).ToArray());
        Assert.All(cut.FindAll("button"), b => Assert.Equal("button", b.GetAttribute("type")));
        Assert.Single(cut.FindAll(".dialog-buttons.wrap-labels"));
        ElementReference target = Assert.IsType<ElementReference>(context.JSInterop.VerifyFocusAsyncInvoke().Arguments[0]);
        Assert.Equal(ElementRefs.Id<ConfirmDialog, ConfirmDialog>(cut, "cancelButton"), target.Id);

        StaleClick.Fire(() => cut.Find("button.second"), e => e.ClickAsync(new MouseEventArgs()));

        Assert.Single(second);
        Assert.Empty(confirmed);
        Assert.Equal(0, cancelled);
        Assert.Empty(Render("Sure?").FindAll(".wrap-labels, button.second"));
    }

    // 1170: Busy disables the second button too.
    [Fact]
    public void SecondButton_Busy_Disabled()
    {
        IRenderedComponent<ConfirmDialog> cut = RenderSecond([], busy: true);

        Assert.Equal(3, cut.FindAll("button").Count);
        Assert.All(cut.FindAll("button"), b => Assert.True(b.HasAttribute("disabled")));
    }

    private IRenderedComponent<ConfirmDialog> RenderSecond(List<Confirmation> second, bool busy) =>
        context.Render<ConfirmDialog>(p => p
            .Add(d => d.Question, "Which?")
            .Add(d => d.ConfirmLabel, "First")
            .Add(d => d.SecondLabel, "Second <b>")
            .Add(d => d.WrapLabels, true)
            .Add(d => d.Busy, busy)
            .Add(d => d.OnConfirm, (Confirmation c) => confirmed.Add(c))
            .Add(d => d.OnSecond, (Confirmation c) => second.Add(c))
            .Add(d => d.OnCancel, () => cancelled++));

    private IRenderedComponent<ConfirmDialog> Render(string question, bool busy = false) =>
        context.Render<ConfirmDialog>(p => p
            .Add(d => d.Question, question)
            .Add(d => d.ConfirmLabel, "Mark done")
            .Add(d => d.Busy, busy)
            .Add(d => d.OnConfirm, (Confirmation c) => confirmed.Add(c))
            .Add(d => d.OnCancel, () => cancelled++));
}
