using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Microsoft.JSInterop.Infrastructure;

namespace Context.Tests;

/// <summary>
/// Plans bunit's strict JS interop for the bundled editor (<c>ContextEditor.*</c>): mount, focus, markClean,
/// insertAttachment and destroy do nothing; headings returns <c>[]</c> (or what <see cref="SetHeadings"/> sets) and
/// scrollToHeading and (job 683) scrollToLine true; isDirty and getMarkdown return what the test sets; isLossless
/// (no longer called by the desktop since job 210) returns true, so a test can check it is never asked. markClean
/// makes the editor clean; markCleanIf does so only when its Markdown is the editor's current one, and returns that.
/// attributes returns <c>[]</c> (or what <see cref="SetAttributeRows"/> sets); setAttributes makes the editor dirty and
/// returns true. setLinkTitle (job 244) returns true and is recorded (<see cref="LinkTitles"/>). selectedText (job 681)
/// returns <see cref="Selected"/>. removeImage (job 691) answers true and makes <see cref="AfterImageRemoved"/> the
/// editor's text when that is set, else false. appendSummary (job 1096) answers true and is recorded
/// (<see cref="Summaries"/>); it changes no text here. addTodoLine (job 1102) is the same
/// (<see cref="TodoLines"/>). setWorkItemHover and setWorkItemTip (job 1012) return true and are recorded
/// (<see cref="WorkItemHovers"/>, <see cref="WorkItemTips"/>). setRewrite (job 1116) returns true and is recorded
/// (<see cref="Rewrites"/>); rewriteSelection answers <see cref="Passage"/>; replaceSelection returns true and is
/// recorded (<see cref="Replacements"/>); it changes no text here.
/// </summary>
internal sealed class EditorJs
{
    private readonly BunitJSInterop js;

    private readonly BunitContext context;

    public EditorJs(BunitContext context, bool dirty = false, string markdown = "")
    {
        this.context = context;
        js = context.JSInterop;
        js.SetupVoid("ContextEditor.mount", _ => Mounted()).SetVoidResult();
        js.SetupVoid("ContextEditor.focus", _ => true).SetVoidResult();
        js.SetupVoid("ContextEditor.toggleInlineCode", _ => true).SetVoidResult();
        js.SetupVoid("ContextEditor.toggleCodeBlock", _ => true).SetVoidResult();
        js.SetupVoid("ContextEditor.markClean", _ => MarkClean()).SetVoidResult();
        js.Setup<bool>("ContextEditor.markCleanIf", i => CleanIf(i)).SetResult(true);
        js.Setup<bool>("ContextEditor.markCleanIf", i => !Same(i)).SetResult(false);
        js.SetupVoid("ContextEditor.destroy", _ => true).SetVoidResult();
        js.SetupVoid("ContextEditor.insertAttachment", _ => true).SetVoidResult();
        js.Setup<bool>("ContextEditor.removeImage", _ => AfterImageRemoved is null).SetResult(false);
        js.Setup<bool>("ContextEditor.removeImage", _ => RemoveImage()).SetResult(true);
        js.Setup<bool>("ContextEditor.appendSummary", _ => true).SetResult(true);
        js.Setup<bool>("ContextEditor.addTodoLine", _ => true).SetResult(true);
        Dirty = dirty;
        Markdown = markdown;
        js.Setup<bool>("ContextEditor.isLossless", _ => true).SetResult(true);
        js.Setup<bool>("ContextEditor.isDirty", _ => Dirty).SetResult(true);
        js.Setup<bool>("ContextEditor.isDirty", _ => !Dirty).SetResult(false);
        js.Setup<string>("ContextEditor.getMarkdown", _ => true).SetResult(markdown);
        js.Setup<string>("ContextEditor.headings", _ => true).SetResult("[]");
        js.Setup<bool>("ContextEditor.scrollToHeading", _ => true).SetResult(true);
        js.Setup<bool>("ContextEditor.scrollToLine", _ => true).SetResult(true);
        js.Setup<string>("ContextEditor.attributes", _ => true).SetResult("[]");
        js.Setup<bool>("ContextEditor.setAttributes", _ => SetAttributes()).SetResult(true);
        js.Setup<bool>("ContextEditor.setLinkTitle", _ => true).SetResult(true);
        js.Setup<bool>("ContextEditor.applyDecisionEdits", i => ApplyDecisionEdits(i)).SetResult(true);
        js.Setup<bool>("ContextEditor.applyDecisionEdits", _ => TypedDuringSave).SetResult(false);
        js.Setup<bool>("ContextEditor.applyTodoMoves", i => ApplyDecisionEdits(i)).SetResult(true);
        js.Setup<bool>("ContextEditor.applyTodoMoves", _ => TypedDuringSave).SetResult(false);
        js.Setup<string>("ContextEditor.decisionReferencesIn", _ => true).SetResult("[]");
        js.Setup<bool>("ContextEditor.setDecisionTitles", _ => true).SetResult(true);
        js.Setup<bool>("ContextEditor.scrollToDecision", _ => true).SetResult(false);
        js.Setup<bool>("ContextEditor.setDecisionPrefixes", _ => true).SetResult(true);
        js.Setup<string>("ContextEditor.copyToClipboard", _ => true).SetResult("Copied");
        js.Setup<bool>("ContextEditor.setGlossary", _ => true).SetResult(true);
        js.Setup<bool>("ContextEditor.setHabits", _ => true).SetResult(true);
        js.Setup<bool>("ContextEditor.setWorkItemHover", _ => true).SetResult(true);
        js.Setup<bool>("ContextEditor.setRewrite", _ => true).SetResult(true);
        js.Setup<bool>("ContextEditor.replaceSelection", _ => true).SetResult(true);
        Passage(string.Empty);
        js.Setup<bool>("ContextEditor.setWorkItemTip", _ => true).SetResult(true);
        Selected = string.Empty;
        FocusLost = false;
        EscapeCleanup = NothingToClean;
    }

    /// <summary>Job 970: the bundle's oldEscapeCleanupJson answer for a note with nothing to clean.</summary>
    public const string NothingToClean = "{\"text\":\"\",\"removed\":0,\"lines\":[],\"capped\":false}";

    /// <summary>
    /// Job 970: what every later <c>ContextEditor.oldEscapeCleanupJson</c> call returns (the escape cleanup's JSON
    /// answer); <see cref="NothingToClean"/> at first.
    /// </summary>
    public string EscapeCleanup
    {
        get => escapeCleanup;
        set
        {
            escapeCleanup = value;
            js.Setup<string>("ContextEditor.oldEscapeCleanupJson", _ => true).SetResult(value);
        }
    }

    private string escapeCleanup = string.Empty;

    /// <summary>
    /// Job 681: what every later <c>ContextEditor.selectedText</c> call returns (the editor's selected text); empty at
    /// first.
    /// </summary>
    public string Selected
    {
        get => selected;
        set
        {
            selected = value;
            js.Setup<string>("ContextEditor.selectedText", _ => true).SetResult(value);
        }
    }

    private string selected = string.Empty;

    /// <summary>
    /// Job 1144: what every later <c>ContextEditor.focusLost</c> call returns (no element holds the focus); false at first.
    /// </summary>
    public bool FocusLost
    {
        set => js.Setup<bool>("ContextEditor.focusLost", _ => true).SetResult(value);
    }

    /// <summary>
    /// Job 343: when true, <c>ContextEditor.applyDecisionEdits</c> (and, job 599, <c>applyTodoMoves</c>) answers
    /// false (text was typed during the save, so the page stays dirty); else it takes the saved text as the editor's,
    /// makes the editor clean and answers true.
    /// </summary>
    public bool TypedDuringSave { get; set; }

    private bool ApplyDecisionEdits(JSRuntimeInvocation call)
    {
        if (TypedDuringSave)
        {
            return false;
        }

        Markdown = (string)call.Arguments[2]!;
        js.Setup<string>("ContextEditor.getMarkdown", _ => true).SetResult(Markdown);
        Dirty = false;
        return true;
    }

    /// <summary>Makes every later <c>ContextEditor.decisionReferencesIn</c> call return <paramref name="json"/>.</summary>
    public void SetDecisionReferences(string json) =>
        js.Setup<string>("ContextEditor.decisionReferencesIn", _ => true).SetResult(json);

    /// <summary>Makes every later <c>ContextEditor.scrollToDecision</c> call for <paramref name="token"/> answer true.</summary>
    public void HasDecision(string token) =>
        js.Setup<bool>("ContextEditor.scrollToDecision", i => (string)i.Arguments[1]! == token).SetResult(true);

    /// <summary>The (own, alias) pairs passed to <c>ContextEditor.setDecisionPrefixes</c> so far (job 349).</summary>
    public IReadOnlyList<string> DecisionPrefixes() =>
        Calls("ContextEditor.setDecisionPrefixes").Select(c => (string)c.Arguments[1]!).ToList();

    /// <summary>The (edits JSON, saved text) pairs passed to <c>ContextEditor.applyDecisionEdits</c> so far.</summary>
    public IReadOnlyList<(string Edits, string Saved)> DecisionEdits() =>
        Calls("ContextEditor.applyDecisionEdits").Select(c => ((string)c.Arguments[1]!, (string)c.Arguments[2]!)).ToList();

    /// <summary>The (moves JSON, saved text) pairs passed to <c>ContextEditor.applyTodoMoves</c> so far (job 599).</summary>
    public IReadOnlyList<(string Moves, string Saved)> TodoMoves() =>
        Calls("ContextEditor.applyTodoMoves").Select(c => ((string)c.Arguments[1]!, (string)c.Arguments[2]!)).ToList();

    /// <summary>The titles JSON passed to <c>ContextEditor.setDecisionTitles</c> so far.</summary>
    public IReadOnlyList<string> DecisionTitles() =>
        Calls("ContextEditor.setDecisionTitles").Select(c => (string)c.Arguments[1]!).ToList();

    /// <summary>The values passed to <c>ContextEditor.setWorkItemHover</c> so far, in order (job 1012).</summary>
    public IReadOnlyList<bool> WorkItemHovers() =>
        Calls("ContextEditor.setWorkItemHover").Select(c => (bool)c.Arguments[1]!).ToList();

    /// <summary>The (editor element id, on) of each <c>ContextEditor.setRewrite</c> so far, in order (job 1116).</summary>
    public IReadOnlyList<(string Editor, bool On)> Rewrites() =>
        Calls("ContextEditor.setRewrite").Select(c => (((ElementReference)c.Arguments[0]!).Id, (bool)c.Arguments[1]!)).ToList();

    /// <summary>What <c>ContextEditor.rewriteSelection</c> answers from now on (job 1116).</summary>
    public void Passage(string markdown) =>
        js.Setup<string>("ContextEditor.rewriteSelection", _ => true).SetResult(markdown);

    /// <summary>The (passage, rewrite) passed to <c>ContextEditor.replaceSelection</c> so far (job 1116).</summary>
    public IReadOnlyList<(string Passage, string Rewrite)> Replacements() =>
        Calls("ContextEditor.replaceSelection").Select(c => ((string)c.Arguments[1]!, (string)c.Arguments[2]!)).ToList();

    /// <summary>The (item, text, failed) tips passed to <c>ContextEditor.setWorkItemTip</c> so far, in order (job 1012).</summary>
    public IReadOnlyList<(int Item, string Text, bool Failed)> WorkItemTips() =>
        Calls("ContextEditor.setWorkItemTip")
            .Select(c => ((int)c.Arguments[1]!, (string)c.Arguments[2]!, (bool)c.Arguments[3]!))
            .ToList();

    /// <summary>The habits JSON passed to <c>ContextEditor.setHabits</c> so far (job 1182), oldest first.</summary>
    public IReadOnlyList<string> Habits() =>
        Calls("ContextEditor.setHabits").Select(c => (string)c.Arguments[1]!).ToList();

    /// <summary>The terms JSON passed to <c>ContextEditor.setGlossary</c> so far (job 380).</summary>
    public IReadOnlyList<string> Glossary() =>
        Calls("ContextEditor.setGlossary").Select(c => (string)c.Arguments[1]!).ToList();

    /// <summary>
    /// Job 804: makes every later <c>ContextEditor.regionScrollTop</c> call answer <paramref name="top"/> (the middle
    /// column's scroll top); the fixture's own plan answers 0. Call it after the render, which plans the fixture's.
    /// </summary>
    public void SetRegionScrollTop(double top) =>
        js.Setup<double>("ContextEditor.regionScrollTop", _ => true).SetResult(top);

    /// <summary>The scroll tops passed to <c>ContextEditor.setRegionScrollTop</c> so far, in order (job 804).</summary>
    public IReadOnlyList<double> RegionScrolls() =>
        Calls("ContextEditor.setRegionScrollTop").Select(c => (double)c.Arguments[1]!).ToList();

    /// <summary>The tokens passed to <c>ContextEditor.scrollToDecision</c> so far.</summary>
    public IReadOnlyList<string> DecisionJumps() =>
        Calls("ContextEditor.scrollToDecision").Select(c => (string)c.Arguments[1]!).ToList();

    /// <summary>The (url, title) pairs passed to <c>ContextEditor.setLinkTitle</c> so far, in order.</summary>
    public IReadOnlyList<(string Url, string Title)> LinkTitles() =>
        Calls("ContextEditor.setLinkTitle").Select(c => ((string)c.Arguments[1]!, (string)c.Arguments[2]!)).ToList();

    /// <summary>Makes every later <c>ContextEditor.attributes</c> call return <paramref name="json"/>.</summary>
    public void SetAttributeRows(string json) => js.Setup<string>("ContextEditor.attributes", _ => true).SetResult(json);

    /// <summary>The edits JSON passed to <c>ContextEditor.setAttributes</c> so far, in order.</summary>
    public IReadOnlyList<string> AttributeEdits() =>
        Calls("ContextEditor.setAttributes").Select(c => (string)c.Arguments[1]!).ToList();

    // An applied attribute edit makes the editor dirty, like the page's setAttributes.
    private bool SetAttributes()
    {
        Dirty = true;
        return true;
    }

    /// <summary>Makes every later <c>ContextEditor.headings</c> call return <paramref name="json"/>.</summary>
    public void SetHeadings(string json) => js.Setup<string>("ContextEditor.headings", _ => true).SetResult(json);

    /// <summary>
    /// Holds every later <c>ContextEditor.headings</c> call until the returned plan's <c>SetResult</c> (a newer
    /// <see cref="SetHeadings"/> answers the calls after it); <c>Asked</c> completes once such a call came in.
    /// </summary>
    public (HeldHeadings Plan, Task Asked) HoldHeadings()
    {
        HeldHeadings plan = new HeldHeadings();
        js.AddInvocationHandler(plan);
        return (plan, plan.Asked);
    }

    /// <summary>A held <c>ContextEditor.headings</c> plan.</summary>
    internal sealed class HeldHeadings : HeldCall<string>
    {
        public HeldHeadings()
            : base("ContextEditor.headings")
        {
        }
    }

    /// <summary>
    /// Job 1174: holds every later <c>ContextEditor.setAttributes</c> call until the returned plan's <c>SetResult</c>,
    /// and answers the ones after it at once.
    /// </summary>
    public HeldCall<bool> HoldSetAttributes()
    {
        HeldCall<bool> plan = new HeldCall<bool>("ContextEditor.setAttributes");
        js.AddInvocationHandler(plan);
        return plan;
    }

    /// <summary>Job 1174: makes every later <c>ContextEditor.setAttributes</c> call answer false or true at once.</summary>
    public void AnswerSetAttributes(bool applied) =>
        js.Setup<bool>("ContextEditor.setAttributes", _ => true).SetResult(applied);

    /// <summary>Job 1174: holds every later element focus (<c>ElementReference.FocusAsync</c>) until <c>SetResult</c>.</summary>
    public HeldCall<IJSVoidResult> HoldFocus()
    {
        HeldCall<IJSVoidResult> plan = new HeldCall<IJSVoidResult>("Blazor._internal.domWrapper.focus");
        js.AddInvocationHandler(plan);
        return plan;
    }

    /// <summary>
    /// A plan for one JS function whose calls wait for <see cref="SetResult"/> however long that takes.
    /// bunit's own plan without a result fails its calls with <see cref="JSRuntimeInvocationNotSetException"/> after
    /// <see cref="BunitContext.DefaultWaitTimeout"/> (1 s), which a loaded machine can reach before the test answers
    /// (job 537: <c>OutlinePanelTests.Main_StaleReportFromOldEditor_Ignored</c>).
    /// </summary>
    internal class HeldCall<T> : JSRuntimeInvocationHandlerBase<T>
    {
        private readonly TaskCompletionSource asked = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly TaskCompletionSource<T> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public HeldCall(string identifier)
            : base(i => i.Identifier == identifier, isCatchAllHandler: false)
        {
        }

        /// <summary>Completes once a call came in.</summary>
        public Task Asked => asked.Task;

        /// <summary>Answers every call this plan holds, and every later one, with <paramref name="result"/>.</summary>
        public void SetResult(T result) => answer.TrySetResult(result);

        protected override Task<T> HandleAsync(JSRuntimeInvocation invocation)
        {
            // The base records the call (for Calls); its own task fails after bunit's timeout, so it is only
            // observed here and the caller gets the held answer instead.
            _ = base.HandleAsync(invocation).ContinueWith(
                t => _ = t.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            asked.TrySetResult();
            return answer.Task;
        }
    }

    /// <summary>The heading indexes passed to <c>ContextEditor.scrollToHeading</c> so far, in order.</summary>
    public IReadOnlyList<int> Jumps() => Calls("ContextEditor.scrollToHeading").Select(c => (int)c.Arguments[1]!).ToList();

    /// <summary>The lines passed to <c>ContextEditor.scrollToLine</c> so far, in order (job 683).</summary>
    public IReadOnlyList<int> LineJumps() => Calls("ContextEditor.scrollToLine").Select(c => (int)c.Arguments[1]!).ToList();

    /// <summary>
    /// Job 691: the editor's text once <c>ContextEditor.removeImage</c> took the image out (an edit: isDirty true);
    /// while null, removeImage answers false (the image changed) and the editor stays as it is.
    /// </summary>
    public string? AfterImageRemoved { get; set; }

    /// <summary>The (src, pos) pairs passed to <c>ContextEditor.removeImage</c> so far (job 691).</summary>
    public IReadOnlyList<(string Src, int Pos)> RemovedImages() =>
        Calls("ContextEditor.removeImage").Select(c => ((string)c.Arguments[1]!, (int)c.Arguments[2]!)).ToList();

    /// <summary>The section JSON passed to <c>ContextEditor.appendSummary</c> so far (job 1096).</summary>
    public IReadOnlyList<string> Summaries() =>
        Calls("ContextEditor.appendSummary").Select(c => (string)c.Arguments[1]!).ToList();

    /// <summary>The (markdown, line, todo) passed to <c>ContextEditor.addTodoLine</c> so far (job 1102).</summary>
    public IReadOnlyList<(string Markdown, int Line, string Todo)> TodoLines() =>
        Calls("ContextEditor.addTodoLine")
            .Select(c => ((string)c.Arguments[1]!, (int)c.Arguments[2]!, (string)c.Arguments[3]!)).ToList();

    private bool RemoveImage()
    {
        if (AfterImageRemoved is null)
        {
            return false;
        }

        Edit(AfterImageRemoved);
        return true;
    }

    public bool Dirty { get; private set; }

    /// <summary>
    /// Job 958: when true, every later <c>ContextEditor.mount</c> starts clean (isDirty false), as a new editor does,
    /// so an edit made in the note left behind doesn't carry over to the next one; false (the default) keeps it.
    /// </summary>
    public bool CleanOnMount { get; set; }

    public string Markdown { get; private set; }

    /// <summary>Makes the editor report <paramref name="markdown"/> as an edit (isDirty true).</summary>
    public void Edit(string markdown)
    {
        Markdown = markdown;
        js.Setup<string>("ContextEditor.getMarkdown", _ => true).SetResult(markdown);
        Dirty = true;
    }

    /// <summary>
    /// Makes the editor report an edit that no save can write: <paramref name="markdown"/> padded past
    /// <see cref="DesktopActions.MaxNoteBytes"/>, so the save-first before leaving the note (job 203) is refused as
    /// too large and the <c>Discard changes</c> and <c>Save &lt;name&gt; first.</c> paths show as before.
    /// </summary>
    public void EditUnsavable(string markdown) => Edit(markdown + new string('x', (int)DesktopActions.MaxNoteBytes + 1));

    /// <summary>
    /// Types <paramref name="markdown"/> into the editor of <paramref name="cut"/>: the edit (<see cref="Edit"/>), the
    /// page's dirty report and the <c>OnChanged</c> call that every change of the text makes.
    /// </summary>
    public async Task Change<T>(IRenderedComponent<T> cut, string markdown)
        where T : Microsoft.AspNetCore.Components.IComponent
    {
        Edit(markdown);
        EditorInterop page = Page();
        await cut.InvokeAsync(async () =>
        {
            await page.OnDirty(true);
            await page.OnChanged();
        });
    }

    /// <summary>Makes every later <paramref name="identifier"/> call (<c>ContextEditor.mount</c>, <c>focus</c>,
    /// <c>headings</c>, <c>scrollToHeading</c>, job 616, <c>getMarkdown</c> or, job 970, <c>oldEscapeCleanupJson</c>) fail with <paramref name="exception"/>;
    /// a later <see cref="Edit"/> or <see cref="Change{T}"/> plans getMarkdown again with a result.</summary>
    public void Fail(string identifier, Exception exception)
    {
        if (identifier == "ContextEditor.scrollToHeading")
        {
            js.Setup<bool>(identifier, _ => true).SetException(exception);
        }
        else if (identifier is "ContextEditor.headings" or "ContextEditor.getMarkdown" or "ContextEditor.oldEscapeCleanupJson")
        {
            js.Setup<string>(identifier, _ => true).SetException(exception);
        }
        else
        {
            js.SetupVoid(identifier, _ => true).SetException(exception);
        }
    }

    // Job 958: with CleanOnMount, a mount is a new editor with no edits (isDirty false).
    private bool Mounted()
    {
        if (CleanOnMount)
        {
            Dirty = false;
        }

        return true;
    }

    private bool MarkClean()
    {
        Dirty = false;
        return true;
    }

    private bool Same(JSRuntimeInvocation call) => string.Equals((string?)call.Arguments[1], Markdown, StringComparison.Ordinal);

    private bool CleanIf(JSRuntimeInvocation call)
    {
        if (!Same(call))
        {
            return false;
        }

        Dirty = false;
        return true;
    }

    /// <summary>
    /// The calls of <paramref name="identifier"/> so far, read on the renderer's dispatcher: a component's calls are
    /// recorded there, also those made after a load the page started by itself, so the list is never read mid-write.
    /// The read waits at most <see cref="BoundedWait.Dispatcher"/> for the dispatcher (job 491).
    /// </summary>
    public IReadOnlyList<JSRuntimeInvocation> Calls(string identifier) =>
        BoundedWait.Result(
            context.Renderer.Dispatcher.InvokeAsync(() => js.Invocations.Where(i => i.Identifier == identifier).ToList()),
            BoundedWait.Dispatcher,
            $"EditorJs.Calls(\"{identifier}\") on the renderer's dispatcher");

    /// <summary>The markdown passed to the latest mount.</summary>
    public string MountedText() => (string)Calls("ContextEditor.mount")[^1].Arguments[1]!;

    /// <summary>The inline images passed to the latest mount (its 4th argument).</summary>
    public IReadOnlyList<InlineImage> MountedImages() =>
        (IReadOnlyList<InlineImage>)Calls("ContextEditor.mount")[^1].Arguments[3]!;

    /// <summary>The note name passed to the latest mount (its 5th argument).</summary>
    public string MountedName() => (string)Calls("ContextEditor.mount")[^1].Arguments[4]!;

    /// <summary>The .NET object the latest mount handed to the page (what the editor calls back).</summary>
    public EditorInterop Page() =>
        ((DotNetObjectReference<EditorInterop>)Calls("ContextEditor.mount")[^1].Arguments[2]!).Value;
}
