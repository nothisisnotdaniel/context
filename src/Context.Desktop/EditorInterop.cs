using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Context;

/// <summary>
/// One file dropped onto the page's editor: its name as the OS gives it (raw, untrusted), its size and its bytes
/// (<c>null</c> for a file over <see cref="NoteAttachments.MaxBytes"/>, which the page never reads).
/// </summary>
public sealed record DroppedFile
{
    public DroppedFile(string name, long size, byte[]? bytes)
    {
        Name = name;
        Size = size;
        Bytes = bytes;
    }

    public string Name { get; }

    public long Size { get; }

    public byte[]? Bytes { get; }

    /// <summary>Only the type name, so the raw name and bytes never leak through formatting.</summary>
    public override string ToString() => nameof(DroppedFile);
}

/// <summary>
/// One drop: how many files were dropped and the files themselves (empty when <see cref="Count"/> is over
/// <see cref="NoteAttachments.MaxFilesPerDrop"/>).
/// </summary>
public sealed record DroppedFiles
{
    public DroppedFiles(int count, IReadOnlyList<DroppedFile> files)
    {
        Count = count;
        Files = files;
    }

    public int Count { get; }

    public IReadOnlyList<DroppedFile> Files { get; }

    /// <summary>Only the type name, so the raw names never leak through formatting.</summary>
    public override string ToString() => nameof(DroppedFiles);
}

/// <summary>An image the page's editor shows inline: its link source, MIME type and base64 bytes (checked by .NET).</summary>
public sealed record InlineImage
{
    public InlineImage(string src, string mime, string base64)
    {
        Src = src;
        Mime = mime;
        Base64 = base64;
    }

    public string Src { get; }

    public string Mime { get; }

    public string Base64 { get; }

    /// <summary>Only the type name, so the bytes never leak through formatting.</summary>
    public override string ToString() => nameof(InlineImage);
}

/// <summary>
/// The only bridge to JavaScript: calls the bundled editor (<c>wwwroot/editor/editor.js</c>, global
/// <c>ContextEditor</c>) for one host element and passes its tag, link and mention clicks and its dirty flips back as
/// events. It never changes data: its <see cref="JSInvokableAttribute"/> methods only raise <see cref="TagClicked"/>,
/// <see cref="LinkClicked"/>, <see cref="PersonClicked"/>, <see cref="DirtyChanged"/>, <see cref="FilesDropped"/>,
/// <see cref="ImagesPasted"/>, <see cref="AttachmentClicked"/>, <see cref="ImageDeleteAsked"/>,
/// <see cref="WebLinkClicked"/>, <see cref="LinkPasted"/>, <see cref="DecisionClicked"/>, <see cref="CollapseChanged"/>,
/// <see cref="Changed"/>, (job 836) <see cref="ViewportWidthChanged"/>, (job 1012) <see cref="WorkItemHovered"/>,
/// (job 1116) <see cref="RewritePicked"/>, (job 1182) <see cref="HabitToggled"/> and (job 583, from
/// <c>wwwroot/titlebar/titlebar.js</c>) <see cref="TitleBarChanged"/>, and the component decides what to open, show or
/// store.
/// </summary>
internal sealed class EditorInterop
{
    private readonly IJSRuntime js;
    private DotNetObjectReference<EditorInterop>? self;
    private ElementReference? host;

    private DotNetObjectReference<EditorInterop> CallbackReference => self ??= DotNetObjectReference.Create(this);

    public event Func<Task>? JournalBottom;

    [JSInvokable]
    public Task OnJournalBottom() => JournalBottom?.Invoke() ?? Task.CompletedTask;

    public ValueTask WatchJournal(ElementReference marker) =>
        js.InvokeVoidAsync("ContextJournal.watch", marker, CallbackReference, marker.Id);

    public async ValueTask StopJournal(ElementReference marker)
    {
        try
        {
            await js.InvokeVoidAsync("ContextJournal.stop", marker.Id);
        }
        catch (Exception e) when (e is JSDisconnectedException or JSException or TaskCanceledException or InvalidOperationException)
        {
            // The window may already have closed.
        }
        finally
        {
            self?.Dispose();
            self = null;
        }
    }

    /// <summary>
    /// Job 948: the browser's default (scrolling the page) is prevented for exactly <paramref name="keys"/> on
    /// <paramref name="element"/> (<c>wwwroot/keys.js</c>); every other key keeps it, and Blazor's handlers still run.
    /// </summary>
    public ValueTask PreventKeys(ElementReference element, IReadOnlyList<string> keys) =>
        js.InvokeVoidAsync("ContextKeys.prevent", element, element.Id, keys);

    /// <summary>Job 948: removes the listener <see cref="PreventKeys"/> put on <paramref name="element"/>.</summary>
    public async ValueTask ReleaseKeys(ElementReference element)
    {
        try
        {
            await js.InvokeVoidAsync("ContextKeys.release", element.Id);
        }
        catch (Exception e) when (e is JSDisconnectedException or JSException or TaskCanceledException or InvalidOperationException)
        {
            // The window may already have closed.
        }
    }

    /// <summary>
    /// Job 1130: puts the open More actions <paramref name="menu"/> under its <paramref name="button"/>, inside the
    /// window, and keeps it there on resize and scroll (<c>wwwroot/pagemenu.js</c>).
    /// </summary>
    public ValueTask PlacePageMenu(ElementReference button, ElementReference menu) =>
        js.InvokeVoidAsync("ContextPageMenu.place", button, menu, menu.Id);

    /// <summary>Job 1130: removes the window listeners <see cref="PlacePageMenu"/> added for <paramref name="menu"/>.</summary>
    public async ValueTask ReleasePageMenu(ElementReference menu)
    {
        try
        {
            await js.InvokeVoidAsync("ContextPageMenu.release", menu.Id);
        }
        catch (Exception e) when (e is JSDisconnectedException or JSException or TaskCanceledException or InvalidOperationException)
        {
            // The window may already have closed.
        }
    }

    public EditorInterop(IJSRuntime js)
    {
        this.js = js;
    }

    /// <summary>Raised with the raw text of a clicked tag, as written (<c>#tag</c> or <c>#[tag with spaces]</c>).</summary>
    public event Func<string, Task>? TagClicked;

    /// <summary>Raised with the raw text of a clicked note link, as written (<c>[[Note]]</c>).</summary>
    public event Func<string, Task>? LinkClicked;

    /// <summary>Raised with the raw text of a clicked person mention, as written (<c>@[Anna Schmidt]</c>).</summary>
    public event Func<string, Task>? PersonClicked;

    /// <summary>
    /// Raised when the page's editor went from saved to changed (<c>true</c>) or back (<c>false</c>). For display
    /// only: decisions that protect data ask <see cref="IsDirtyAsync"/>.
    /// </summary>
    public event Func<bool, Task>? DirtyChanged;

    /// <summary>
    /// Raised on every change of the editor's text (once per changing transaction); the component restarts its
    /// auto-save pause. Nothing is read or written here.
    /// </summary>
    public event Func<Task>? Changed;

    /// <summary>
    /// Raised with the index paths of the editor's collapsed bullets (job 587) each time they change, checked by
    /// <see cref="OnCollapsed"/>; the component decides whether to store them.
    /// </summary>
    public event Func<IReadOnlyList<string>, Task>? CollapseChanged;

    /// <summary>Raised once per drop of files onto the editor.</summary>
    public event Func<DroppedFiles, Task>? FilesDropped;

    /// <summary>Raised once per paste of pictures into the editor (job 435; raw, untrusted: .NET sniffs the bytes).</summary>
    public event Func<DroppedFiles, Task>? ImagesPasted;

    /// <summary>Raised with the href of a clicked attachment PDF link, as written (<c>.attachments/x.pdf</c>).</summary>
    public event Func<string, Task>? AttachmentClicked;

    /// <summary>
    /// Raised with the source and document position of an attachment image whose <c>Delete image</c> button was
    /// clicked or that was node-selected when Delete was pressed (job 691; raw, untrusted: the component asks first and
    /// the action checks the source again).
    /// </summary>
    public event Func<string, int, Task>? ImageDeleteAsked;

    /// <summary>
    /// Raised with the href of a web link Cmd/Ctrl+clicked in the editor (job 354; raw, untrusted: the editor's
    /// <c>webHref</c> passed it, and the app's open action checks it again).
    /// </summary>
    public event Func<string, Task>? WebLinkClicked;

    /// <summary>
    /// Raised with the URL of a lone link just pasted into the editor as plain text (raw, untrusted); the component
    /// decides whether to look up its page title.
    /// </summary>
    public event Func<string, Task>? LinkPasted;

    /// <summary>
    /// Raised with a clicked decision reference (<c>#!d1234</c> or <c>#!dab12-1234</c>, jobs 343 and 349), checked
    /// through <see cref="DecisionParser.TryParseReference"/>; the component decides where to jump.
    /// </summary>
    public event Func<DecisionRef, Task>? DecisionClicked;

    /// <summary>
    /// Raised with the reference a note's Copy reference button just copied (job 349), checked like
    /// <see cref="DecisionClicked"/>; the component shows <c>Copied #!d&lt;ref&gt;.</c>
    /// </summary>
    public event Func<DecisionRef, Task>? DecisionCopied;

    /// <summary>
    /// Raised with the number of a work item reference (<c>#1234</c>, <c>AB#1234</c>) the pointer just went onto in the
    /// editor (job 1012), only for 1 to 999999999; the component looks up its Azure DevOps status for the tip.
    /// </summary>
    public event Func<int, Task>? WorkItemHovered;

    /// <summary>
    /// Raised with the kind picked in the rewrite popup (job 1116), only for the names <see cref="AiRewrite.KindOf"/>
    /// knows; the component asks about the request.
    /// </summary>
    public event Func<string, Task>? RewritePicked;

    /// <summary>
    /// Raised with the habit id and its new tick when a checkbox of a daily note's habits widget changed (job 1182),
    /// only for an id of the form <c>h&lt;n&gt;</c>; the component hands it on to the page, which keeps it in
    /// <c>habits.json</c>.
    /// </summary>
    public event Func<string, bool, Task>? HabitToggled;

    /// <summary>
    /// Answers the picker's query (job 349): the matching decisions as (label, reference, headline, open). Set by the
    /// component; without it the picker shows no rows.
    /// </summary>
    public Func<string, Task<IReadOnlyList<(string Label, string Reference, string Headline, bool Open)>>>? DecisionPicksSource { get; set; }

    /// <summary>
    /// Answers the move picker's query (job 599): the target names (<c>@next</c>, <c>&lt;part&gt;@next</c>, note
    /// names), in order. Set by the component; without it the picker shows no rows.
    /// </summary>
    public Func<string, Task<IReadOnlyList<string>>>? MoveTargetsSource { get; set; }

    /// <summary>
    /// Answers the <c>[[</c> note link picker's query (job 957): the matching note names, in order. Set by the component
    /// (<c>null</c> for a sensitive note's editor); without it the picker shows no rows.
    /// </summary>
    public Func<string, Task<IReadOnlyList<string>>>? NoteLinkPicksSource { get; set; }

    /// <summary>
    /// Raised with each layout <c>titlebar.js</c> reports (job 583), checked by <see cref="TitleBarLayout.TryParse"/>;
    /// the component turns it into a caption plan. Nothing is read or written here.
    /// </summary>
    public event Func<TitleBarLayout, Task>? TitleBarChanged;

    /// <summary>
    /// Opens <paramref name="markdown"/> in a new editor inside <paramref name="element"/>, showing the
    /// <paramref name="images"/> (already checked by <see cref="NoteAttachments.TryResolve"/>) inline. A first line
    /// <c># &lt;title&gt;</c> matching <paramref name="name"/> is not shown and is saved back unchanged. With
    /// <paramref name="outline"/> (job 584) a body that the editor's <c>isOutlineBody</c> accepts opens in outline
    /// mode; any other body opens as prose. The bullets at the index paths <paramref name="collapsed"/> (job 587) open
    /// collapsed; a path that names no bullet with sub-items is ignored.
    /// </summary>
    public async Task MountAsync(
        ElementReference element,
        string markdown,
        IReadOnlyList<InlineImage> images,
        string name,
        bool outline,
        IReadOnlyList<string> collapsed)
    {
        host = element;
        await js.InvokeVoidAsync("ContextEditor.mount", element, markdown, CallbackReference, images, name, outline, collapsed);
    }

    /// <summary>
    /// Inserts the link to a stored attachment at the editor's drop position (which then moves past it):
    /// an image node (alt = <paramref name="name"/>, shown from <paramref name="base64"/>) or a PDF link.
    /// </summary>
    public ValueTask InsertAttachmentAsync(
        ElementReference element, string src, string name, bool isImage, string mime, string? base64) =>
        js.InvokeVoidAsync("ContextEditor.insertAttachment", element, src, name, isImage, mime, base64);

    /// <summary>
    /// Job 691: removes the image node at <paramref name="pos"/> in one transaction, only while it is still an image
    /// with source <paramref name="src"/>; <c>false</c> when it is not (nothing changed).
    /// </summary>
    public ValueTask<bool> RemoveImageAsync(ElementReference element, string src, int pos) =>
        js.InvokeAsync<bool>("ContextEditor.removeImage", element, src, pos);

    /// <summary>
    /// Job 1096: adds the summary section of <paramref name="json"/> (<see cref="AiSummary.SectionJson"/>) at the end of the
    /// text as one undo step; <c>false</c> when there is no editor (nothing changed).
    /// </summary>
    public ValueTask<bool> AppendSummaryAsync(ElementReference element, string json) =>
        js.InvokeAsync<bool>("ContextEditor.appendSummary", element, json);

    /// <summary>
    /// Job 1102: adds the Markdown line <paramref name="todo"/> right below <paramref name="line"/> (1-based) of
    /// <paramref name="markdown"/> as one undo step. False, changing nothing, when the editor's text is no longer
    /// <paramref name="markdown"/> or the line can't go there.
    /// </summary>
    public ValueTask<bool> AddTodoLineAsync(ElementReference element, string markdown, int line, string todo) =>
        js.InvokeAsync<bool>("ContextEditor.addTodoLine", element, markdown, line, todo);

    /// <summary>The editor's text as Markdown.</summary>
    public ValueTask<string> GetMarkdownAsync(ElementReference element) =>
        js.InvokeAsync<string>("ContextEditor.getMarkdown", element);

    /// <summary>True when the text changed since it was opened or last saved.</summary>
    public ValueTask<bool> IsDirtyAsync(ElementReference element) => js.InvokeAsync<bool>("ContextEditor.isDirty", element);

    /// <summary>
    /// Job 681: the editor's selected text (block breaks as spaces) while the editor has the focus, else <c>""</c>.
    /// </summary>
    public ValueTask<string> SelectedTextAsync(ElementReference element) =>
        js.InvokeAsync<string>("ContextEditor.selectedText", element);

    /// <summary>Marks the editor's current text as saved.</summary>
    public ValueTask MarkCleanAsync(ElementReference element) => js.InvokeVoidAsync("ContextEditor.markClean", element);

    /// <summary>
    /// Marks the editor's text as saved only when its Markdown still equals <paramref name="markdown"/> (the text a
    /// save just wrote), compared and marked in one JavaScript turn. False when it was edited since, so it stays dirty.
    /// </summary>
    public ValueTask<bool> MarkCleanIfAsync(ElementReference element, string markdown) =>
        js.InvokeAsync<bool>("ContextEditor.markCleanIf", element, markdown);

    /// <summary>Whether no element of the page holds the focus, as after the focused one was removed.</summary>
    public ValueTask<bool> FocusLostAsync() => js.InvokeAsync<bool>("ContextEditor.focusLost");

    /// <summary>Puts the cursor in the editor.</summary>
    public ValueTask FocusAsync(ElementReference element) => js.InvokeVoidAsync("ContextEditor.focus", element);

    /// <summary>Toggles inline code on the selection (or for the next typed text) and puts the cursor back in the editor.</summary>
    public ValueTask ToggleInlineCodeAsync(ElementReference element) => js.InvokeVoidAsync("ContextEditor.toggleInlineCode", element);

    /// <summary>Makes the selected blocks one code block, or a code block paragraphs again, and puts the cursor back in the editor.</summary>
    public ValueTask ToggleCodeBlockAsync(ElementReference element) => js.InvokeVoidAsync("ContextEditor.toggleCodeBlock", element);

    /// <summary>The live document's headings, as JSON <c>[{level,text}]</c> (read with <see cref="OutlineHeading.Parse"/>).</summary>
    public ValueTask<string> HeadingsAsync(ElementReference element) =>
        js.InvokeAsync<string>("ContextEditor.headings", element);

    /// <summary>The rows of the editor's attribute block, as JSON <c>[{key,value}]</c> (read with <see cref="NoteAttribute.Parse"/>).</summary>
    public ValueTask<string> AttributesAsync(ElementReference element) =>
        js.InvokeAsync<string>("ContextEditor.attributes", element);

    /// <summary>
    /// Replaces the editor's attribute block by <paramref name="editsJson"/> (<c>[{line,key,value}]</c> in the new order,
    /// built by .NET); <c>false</c> when the editor refused the edits.
    /// </summary>
    public ValueTask<bool> SetAttributesAsync(ElementReference element, string editsJson) =>
        js.InvokeAsync<bool>("ContextEditor.setAttributes", element, editsJson);

    /// <summary>
    /// Turns the link pasted as <paramref name="url"/> into <paramref name="title"/> (plain text) with a link mark to the
    /// URL, but only while its text is still exactly the unmarked pasted text (the placeholder <c>[](&lt;url&gt;)</c>, or
    /// a bare URL) on the same mount; <c>false</c> when it was not.
    /// </summary>
    public ValueTask<bool> SetLinkTitleAsync(ElementReference element, string url, string title) =>
        js.InvokeAsync<bool>("ContextEditor.setLinkTitle", element, url, title);

    /// <summary>Puts the cursor at the index-th heading (0-based) and scrolls to it; <c>false</c> if out of range.</summary>
    public ValueTask<bool> ScrollToHeadingAsync(ElementReference element, int index) =>
        js.InvokeAsync<bool>("ContextEditor.scrollToHeading", element, index);

    /// <summary>
    /// Job 683: puts the cursor at the start of the first textblock that starts on or after the 1-based
    /// <paramref name="line"/> of the editor's Markdown (<c>getMarkdown</c>) and scrolls to it; <c>false</c> when there
    /// is no such block.
    /// </summary>
    public ValueTask<bool> ScrollToLineAsync(ElementReference element, int line) =>
        js.InvokeAsync<bool>("ContextEditor.scrollToLine", element, line);

    /// <summary>
    /// Replays a save's decision edits (<paramref name="editsJson"/>, <c>{"set":[[k, old or null, new]…],
    /// "decide":[[k, token]…],"folder":guid or null}</c>, built by .NET from validated tokens)
    /// on the live document, out of the undo history, then marks the editor clean when its text equals
    /// <paramref name="saved"/> (the text the save wrote). <c>true</c> when it is clean; <c>false</c> when it was edited
    /// during the save and stays dirty.
    /// </summary>
    public ValueTask<bool> ApplyDecisionEditsAsync(ElementReference element, string editsJson, string saved) =>
        js.InvokeAsync<bool>("ContextEditor.applyDecisionEdits", element, editsJson, saved);

    /// <summary>The references of the live document (<c>1234</c>, <c>ab12-1234</c>), as a JSON array of strings (at most 500).</summary>
    public ValueTask<string> DecisionReferencesAsync(ElementReference element) =>
        js.InvokeAsync<string>("ContextEditor.decisionReferencesIn", element);

    /// <summary>
    /// Draws the references from <paramref name="titlesJson"/> (<c>[[ref, headline or null], …]</c>, built by .NET; null
    /// for a reference with no decision); <c>false</c> when the editor refused it.
    /// </summary>
    public ValueTask<bool> SetDecisionTitlesAsync(ElementReference element, string titlesJson) =>
        js.InvokeAsync<bool>("ContextEditor.setDecisionTitles", element, titlesJson);

    /// <summary>
    /// Sets the glossary terms the editor decorates (job 380): each term (one line, already cleaned) with its hover title
    /// (its meanings, one per line), sent as the JSON array <c>[[term, title], ...]</c>. Draws only: no text, dirty state
    /// or undo step changes.
    /// </summary>
    public ValueTask<bool> SetGlossaryAsync(ElementReference element, IReadOnlyList<(string Term, string Title)> terms) =>
        js.InvokeAsync<bool>(
            "ContextEditor.setGlossary",
            element,
            System.Text.Json.JsonSerializer.Serialize(terms.Select(t => new[] { t.Term, t.Title }).ToList()));

    /// <summary>
    /// Sets the habits the editor draws at a daily note's <c>{{habits}}</c> line (job 1182): <paramref name="json"/> as
    /// <see cref="HabitsView.WidgetJson"/> builds it. Draws only: no text, dirty state or undo step changes;
    /// <c>false</c> when the editor refused it.
    /// </summary>
    public ValueTask<bool> SetHabitsAsync(ElementReference element, string json) =>
        js.InvokeAsync<bool>("ContextEditor.setHabits", element, json);

    /// <summary>
    /// Turns the editor's rewrite popup on or off (job 1116); a new editor starts with it off. Draws only: no text, dirty
    /// state or undo step changes.
    /// </summary>
    public ValueTask<bool> SetRewriteAsync(ElementReference element, bool on) =>
        js.InvokeAsync<bool>("ContextEditor.setRewrite", element, on);

    /// <summary>The selected passage as Markdown, unsaved edits included (job 1116); empty when there is none.</summary>
    public ValueTask<string> RewriteSelectionAsync(ElementReference element) =>
        js.InvokeAsync<string>("ContextEditor.rewriteSelection", element);

    /// <summary>
    /// Job 1116: replaces the selected passage with the Markdown <paramref name="rewrite"/> as one undo step. False,
    /// changing nothing, when the passage is no longer <paramref name="passage"/> or text outside it would change.
    /// </summary>
    public ValueTask<bool> ReplaceSelectionAsync(ElementReference element, string passage, string rewrite) =>
        js.InvokeAsync<bool>("ContextEditor.replaceSelection", element, passage, rewrite);

    /// <summary>
    /// Turns the editor's work item hover on or off (job 1012): on draws every <c>#&lt;n&gt;</c> and <c>AB#&lt;n&gt;</c>
    /// as a hover target that reports through <see cref="OnWorkItemHover"/>; off drops every target and tip. Draws only:
    /// no text, dirty state or undo step changes.
    /// </summary>
    public ValueTask<bool> SetWorkItemHoverAsync(ElementReference element, bool on) =>
        js.InvokeAsync<bool>("ContextEditor.setWorkItemHover", element, on);

    /// <summary>
    /// Sets the native tooltip of work item <paramref name="item"/>'s references (job 1012) to <paramref name="text"/>
    /// (one line, already cleaned); <paramref name="failed"/> draws them grey. Draws only, like
    /// <see cref="SetWorkItemHoverAsync"/>; <c>false</c> when the editor refused it (the hover off, a malformed tip).
    /// </summary>
    public ValueTask<bool> SetWorkItemTipAsync(ElementReference element, int item, string text, bool failed) =>
        js.InvokeAsync<bool>("ContextEditor.setWorkItemTip", element, item, text, failed);

    /// <summary>
    /// Puts the cursor at the start of the paragraph whose marker has <paramref name="token"/> (lower case,
    /// <c>ab12-1234</c>), scrolls to it and flashes it; <c>false</c> when the note has no such decision.
    /// </summary>
    public ValueTask<bool> ScrollToDecisionAsync(ElementReference element, string token) =>
        js.InvokeAsync<bool>("ContextEditor.scrollToDecision", element, token);

    /// <summary>
    /// Sets the prefixes the Copy reference buttons are drawn with (job 349): <paramref name="own"/> (the current one)
    /// and, for a clashing foreign folder's note, the <paramref name="aliases"/> its markers with a prefix of this folder
    /// show as, by that prefix. All checked prefixes.
    /// </summary>
    public ValueTask<bool> SetDecisionPrefixesAsync(ElementReference element, string own, IReadOnlyDictionary<string, string> aliases) =>
        js.InvokeAsync<bool>(
            "ContextEditor.setDecisionPrefixes",
            element,
            System.Text.Json.JsonSerializer.Serialize(new { own, aliases = aliases.Select(a => new[] { a.Key, a.Value }) }));

    /// <summary>
    /// Copies <paramref name="text"/> (a reference built by .NET) through the editor's <c>copyText</c> (the clipboard,
    /// else a hidden selection); <c>true</c> when it was copied. Needs no mounted editor.
    /// </summary>
    public async ValueTask<bool> CopyTextAsync(string text) =>
        await js.InvokeAsync<string>("ContextEditor.copyToClipboard", text) == "Copied";

    /// <summary>
    /// Applies <paramref name="theme"/> to the page (job 341): <c>ContextEditor.setTheme</c> with one of the fixed
    /// names <c>system</c>, <c>light</c>, <c>dark</c> or <c>cream</c>. Needs no mounted editor.
    /// </summary>
    public ValueTask SetThemeAsync(AppTheme theme) =>
        js.InvokeVoidAsync("ContextEditor.setTheme", SettingsStore.ThemeName(theme));

    /// <summary>
    /// Applies a theme with colour overrides (job 579): <c>ContextEditor.setTheme</c> with the base's fixed name and
    /// <c>{"colours":{…},"cardColours":{…}}</c>, holding only keys of <see cref="ThemeColours.Keys"/> whose value is
    /// <c>#rrggbb</c> (lower-case); card colours only for Cream. With no override left this is the plain
    /// <see cref="SetThemeAsync(AppTheme)"/>, which removes the custom stylesheet. The bundle checks both again.
    /// </summary>
    public ValueTask SetThemeAsync(
        AppTheme baseTheme, IReadOnlyDictionary<string, string>? colours, IReadOnlyDictionary<string, string>? cardColours)
    {
        Dictionary<string, Dictionary<string, string>> overrides = ThemeOverrides(baseTheme, colours, cardColours);
        return overrides.Count == 0
            ? SetThemeAsync(baseTheme)
            : js.InvokeVoidAsync("ContextEditor.setTheme", SettingsStore.ThemeName(baseTheme), overrides);
    }

    /// <summary>The checked overrides sent to the page; empty when no colour is left.</summary>
    internal static Dictionary<string, Dictionary<string, string>> ThemeOverrides(
        AppTheme baseTheme, IReadOnlyDictionary<string, string>? colours, IReadOnlyDictionary<string, string>? cardColours)
    {
        Dictionary<string, Dictionary<string, string>> overrides = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        Dictionary<string, string> frame = new Dictionary<string, string>(ThemeColours.Checked(colours), StringComparer.Ordinal);
        Dictionary<string, string> card = baseTheme == AppTheme.Cream
            ? new Dictionary<string, string>(ThemeColours.Checked(cardColours), StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);
        if (frame.Count > 0)
        {
            overrides["colours"] = frame;
        }

        if (card.Count > 0)
        {
            overrides["cardColours"] = card;
        }

        return overrides;
    }

    /// <summary>
    /// Applies the sidebar widths to the page (job 490): <c>ContextEditor.setSidebars</c> with two integers, which the
    /// bundle checks again and sets as <c>--left-width</c>/<c>--right-width</c>. Needs no mounted editor.
    /// </summary>
    public ValueTask SetSidebarsAsync(int left, int right) =>
        js.InvokeVoidAsync("ContextEditor.setSidebars", left, right);

    /// <summary>
    /// Raised with the window's width in CSS pixels (job 836) each time the page reports a changed one, checked by
    /// <see cref="OnViewportWidth"/>; the component decides which sidebars the view collapses. Nothing is stored.
    /// </summary>
    public event Func<int, Task>? ViewportWidthChanged;

    /// <summary>
    /// Starts the page's width reports (job 836): <c>ContextEditor.watchWidth</c> with this object's reference, which
    /// the page calls <see cref="OnViewportWidth"/> on once at start and after each changed resize. Needs no mounted
    /// editor.
    /// </summary>
    public ValueTask WatchWidthAsync() => js.InvokeVoidAsync("ContextEditor.watchWidth", CallbackReference);

    /// <summary>
    /// Called by the bundle with the window's width in CSS pixels (job 836). A width from 1 to 100000 only raises
    /// <see cref="ViewportWidthChanged"/>; anything else is ignored.
    /// </summary>
    [JSInvokable]
    public Task OnViewportWidth(int width) =>
        width >= 1 && width <= 100000 ? ViewportWidthChanged?.Invoke(width) ?? Task.CompletedTask : Task.CompletedTask;

    /// <summary>
    /// Applies the split view's divider to the page (job 806): <c>ContextEditor.setSplit</c> with the left pane's width
    /// in percent, which the bundle checks again and sets as <c>--split-left</c>. Needs no mounted editor.
    /// </summary>
    public ValueTask SetSplitAsync(int percent) => js.InvokeVoidAsync("ContextEditor.setSplit", percent);

    /// <summary>
    /// The split note area's left edge and width in CSS pixels (job 806, <c>ContextEditor.splitBox</c>), for the
    /// divider drag; <c>[0, 0]</c> when no split shows.
    /// </summary>
    public ValueTask<double[]> SplitBoxAsync() => js.InvokeAsync<double[]>("ContextEditor.splitBox");

    /// <summary>
    /// Job 970: the old escape cleanup of <paramref name="markdown"/> (the open note's text) as the bundle's JSON
    /// answer (<c>text</c>, <c>removed</c>, <c>lines</c>, <c>capped</c>; see <see cref="EscapeCleanup"/>). Needs no
    /// mounted editor.
    /// </summary>
    public ValueTask<string> OldEscapeCleanupAsync(string markdown) =>
        js.InvokeAsync<string>("ContextEditor.oldEscapeCleanupJson", markdown);

    /// <summary>
    /// Job 804: the scroll top of the middle column (<c>.current-region</c>) around <paramref name="element"/> (or the
    /// column itself), in CSS pixels; 0 when there is none. Needs no mounted editor.
    /// </summary>
    public ValueTask<double> RegionScrollTopAsync(ElementReference element) =>
        js.InvokeAsync<double>("ContextEditor.regionScrollTop", element);

    /// <summary>
    /// Job 804: scrolls the middle column around <paramref name="element"/> to <paramref name="top"/>; the bundle
    /// ignores a non-finite or negative value. Needs no mounted editor.
    /// </summary>
    public ValueTask SetRegionScrollTopAsync(ElementReference element, double top) =>
        js.InvokeVoidAsync("ContextEditor.setRegionScrollTop", element, top);

    /// <summary>
    /// Starts the page's title bar reports (job 583): <c>ContextTitleBar.start</c> with the caption buttons' width and
    /// height in CSS pixels and this object's reference, which the page calls <see cref="OnTitleBar"/> on. Needs no
    /// mounted editor.
    /// </summary>
    public ValueTask StartTitleBarAsync(double insetDip, double heightDip) =>
        js.InvokeVoidAsync("ContextTitleBar.start", insetDip, heightDip, CallbackReference);

    /// <summary>
    /// Called by <c>titlebar.js</c> with the bar's layout as JSON (job 583). Anything
    /// <see cref="TitleBarLayout.TryParse"/> refuses is ignored; otherwise only <see cref="TitleBarChanged"/> is
    /// raised.
    /// </summary>
    [JSInvokable]
    public Task OnTitleBar(string json) =>
        TitleBarLayout.TryParse(json) is { } layout
            ? TitleBarChanged?.Invoke(layout) ?? Task.CompletedTask
            : Task.CompletedTask;

    /// <summary>Called by the editor when a tag is clicked; <paramref name="other"/>: for the other pane.</summary>
    [JSInvokable]
    public Task OnTag(string raw, bool other) =>
        PaneClick.During(other, () => TagClicked?.Invoke(raw) ?? Task.CompletedTask);

    /// <summary>Called by the editor when a note link is clicked; <paramref name="other"/>: for the other pane.</summary>
    [JSInvokable]
    public Task OnLink(string raw, bool other) =>
        PaneClick.During(other, () => LinkClicked?.Invoke(raw) ?? Task.CompletedTask);

    /// <summary>Called by the editor when a person mention is clicked; <paramref name="other"/>: for the other pane.</summary>
    [JSInvokable]
    public Task OnPerson(string raw, bool other) =>
        PaneClick.During(other, () => PersonClicked?.Invoke(raw) ?? Task.CompletedTask);

    /// <summary>Called by the editor when its text became changed or unchanged against the saved text.</summary>
    [JSInvokable]
    public Task OnDirty(bool dirty) => DirtyChanged?.Invoke(dirty) ?? Task.CompletedTask;

    /// <summary>Called by the editor once per drop of files: the number dropped and the files (none over the limit).</summary>
    [JSInvokable]
    public Task OnDrop(int count, DroppedFile[] files) =>
        FilesDropped?.Invoke(new DroppedFiles(count, files)) ?? Task.CompletedTask;

    /// <summary>Called by the editor once per paste of pictures (job 435): the number pasted and the files (none over the limit).</summary>
    [JSInvokable]
    public Task OnPasteImages(int count, DroppedFile[] files) =>
        ImagesPasted?.Invoke(new DroppedFiles(count, files)) ?? Task.CompletedTask;

    /// <summary>Called by the editor when an attachment PDF link is clicked.</summary>
    [JSInvokable]
    public Task OnAttachment(string href) => AttachmentClicked?.Invoke(href) ?? Task.CompletedTask;

    /// <summary>Called by the editor when an attachment image is to be deleted (job 691); only raises the event.</summary>
    [JSInvokable]
    public Task OnDeleteImage(string src, int pos) => ImageDeleteAsked?.Invoke(src, pos) ?? Task.CompletedTask;

    /// <summary>Called by the editor when a web link is Cmd/Ctrl+clicked (job 354).</summary>
    [JSInvokable]
    public Task OnWebLink(string href) => WebLinkClicked?.Invoke(href) ?? Task.CompletedTask;

    /// <summary>
    /// Called by the editor when the pointer went onto a work item reference (job 1012). Only raises
    /// <see cref="WorkItemHovered"/>, and only for 1 to 999999999.
    /// </summary>
    [JSInvokable]
    public Task OnWorkItemHover(int item) =>
        item >= 1 && item <= 999999999 ? WorkItemHovered?.Invoke(item) ?? Task.CompletedTask : Task.CompletedTask;

    /// <summary>
    /// Called by the editor when a button of the rewrite popup was picked (job 1116). Only raises
    /// <see cref="RewritePicked"/>, and only for a known kind.
    /// </summary>
    [JSInvokable]
    public Task OnRewrite(string kind) =>
        AiRewrite.KindOf(kind) is not null ? RewritePicked?.Invoke(kind) ?? Task.CompletedTask : Task.CompletedTask;

    /// <summary>Called by the editor on every change of its text.</summary>
    [JSInvokable]
    public Task OnChanged() => Changed?.Invoke() ?? Task.CompletedTask;

    /// <summary>
    /// Called by the editor when its collapsed bullets changed (job 587), with their index paths as a JSON array of
    /// strings. Anything else (not such an array, over <see cref="CollapsedBullets.MaxPaths"/> entries, a path that
    /// fails <see cref="CollapsedBullets.IsValidPath"/>) is ignored; otherwise only <see cref="CollapseChanged"/> is
    /// raised.
    /// </summary>
    [JSInvokable]
    public Task OnCollapsed(string json) =>
        CollapsedPaths(json) is { } paths ? CollapseChanged?.Invoke(paths) ?? Task.CompletedTask : Task.CompletedTask;

    /// <summary>The paths in <paramref name="json"/>, distinct and sorted, or null when it is not a valid list.</summary>
    internal static IReadOnlyList<string>? CollapsedPaths(string? json)
    {
        if (json is null || json.Length > CollapsedBullets.MaxPaths * (CollapsedBullets.MaxPathLength + 3) + 2)
        {
            return null;
        }

        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(json) is not System.Text.Json.Nodes.JsonArray array
                || array.Count > CollapsedBullets.MaxPaths)
            {
                return null;
            }

            if (array.Any(item => item is not System.Text.Json.Nodes.JsonValue value
                || value.GetValueKind() != System.Text.Json.JsonValueKind.String))
            {
                return null;
            }

            return CollapsedBullets.Normalize(array.Select(item => item!.GetValue<string>()));
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    /// <summary>Called by the editor when a lone link was pasted.</summary>
    [JSInvokable]
    public Task OnPasteLink(string url) => LinkPasted?.Invoke(url) ?? Task.CompletedTask;

    /// <summary>Called by the editor when a decision reference is clicked (<paramref name="other"/>: for the other
    /// pane); anything but a reference is ignored.</summary>
    [JSInvokable]
    public Task OnDecision(string reference, bool other) =>
        reference is not null && reference.Length <= 30 && DecisionParser.TryParseReference(reference, out DecisionRef parsed)
            ? PaneClick.During(other, () => DecisionClicked?.Invoke(parsed) ?? Task.CompletedTask)
            : Task.CompletedTask;

    /// <summary>
    /// Called by the editor when a habit's checkbox changed (job 1182); anything but a habit id is ignored. It only
    /// raises <see cref="HabitToggled"/>.
    /// </summary>
    [JSInvokable]
    public Task OnHabitToggled(string id, bool ticked) =>
        HabitStore.IsId(id) ? HabitToggled?.Invoke(id, ticked) ?? Task.CompletedTask : Task.CompletedTask;

    /// <summary>Called by the editor when a Copy reference button copied; anything but a reference is ignored.</summary>
    [JSInvokable]
    public Task OnCopiedDecision(string reference) =>
        reference is not null && reference.Length <= 30 && DecisionParser.TryParseReference(reference, out DecisionRef parsed)
            ? DecisionCopied?.Invoke(parsed) ?? Task.CompletedTask
            : Task.CompletedTask;

    /// <summary>
    /// Called by the picker with the text typed after <c>#!d</c> (at most 30 chars, else no rows): the matching
    /// decisions as a JSON array of <c>{label, ref, headline, open}</c>, each reference rebuilt by .NET from its parsed parts
    /// and each headline one line, cut to 200 chars. <c>[]</c> without a source or on any failure.
    /// </summary>
    [JSInvokable]
    public async Task<string> DecisionPicks(string query)
    {
        if (DecisionPicksSource is not { } source || query is null || query.Length > 30)
        {
            return "[]";
        }

        IReadOnlyList<(string Label, string Reference, string Headline, bool Open)> picks;
        try
        {
            picks = await source(query);
        }
        catch (Exception)
        {
            return "[]";
        }

        return PicksJson(picks);
    }

    /// <summary>The picker's rows as JSON (see <see cref="DecisionPicks"/>); a row whose reference doesn't parse is left out.</summary>
    internal static string PicksJson(IReadOnlyList<(string Label, string Reference, string Headline, bool Open)> picks)
    {
        using MemoryStream stream = new MemoryStream();
        using (System.Text.Json.Utf8JsonWriter writer = new System.Text.Json.Utf8JsonWriter(stream))
        {
            writer.WriteStartArray();
            foreach ((string label, string reference, string headline, bool open) in picks.Take(DesktopState.MaxDecisionPicks))
            {
                if (!DecisionParser.TryParseReference(reference, out DecisionRef parsed)
                    || !DecisionParser.TryParseReference(label, out DecisionRef shown))
                {
                    continue;
                }

                string line = DesktopText.OneLine(headline);
                if (line.Length > 200)
                {
                    line = line[..(char.IsHighSurrogate(line[199]) ? 199 : 200)];
                }

                writer.WriteStartObject();
                writer.WriteString("label", shown.Text);
                writer.WriteString("ref", parsed.Text);
                writer.WriteString("headline", line);
                writer.WriteBoolean("open", open);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>
    /// Called by the move picker (job 599) with the text typed after <c>[=&gt;</c> (at most 200 chars, else no rows):
    /// the target names as a JSON array of strings, each one line, at most <see cref="DesktopState.MaxMoveTargets"/>.
    /// <c>[]</c> without a source or on any failure.
    /// </summary>
    [JSInvokable]
    public async Task<string> MoveTargets(string query)
    {
        if (MoveTargetsSource is not { } source || query is null || query.Length > TodoMoveMarker.MaxNameLength)
        {
            return "[]";
        }

        IReadOnlyList<string> targets;
        try
        {
            targets = await source(query);
        }
        catch (Exception)
        {
            return "[]";
        }

        return MoveTargetsJson(targets);
    }

    /// <summary>The longest query the <c>[[</c> note link picker sends, and the longest name it gets (job 957).</summary>
    public const int MaxNoteLinkQuery = 103;

    /// <summary>
    /// Called by the <c>[[</c> note link picker (job 957) with the text typed after <c>[[</c> (at most
    /// <see cref="MaxNoteLinkQuery"/> chars, else no rows): the note names as a JSON array of strings, each one line and
    /// at most <see cref="MaxNoteLinkQuery"/> chars (the editor's link length limit), at most
    /// <see cref="DesktopState.MaxNoteLinkPicks"/>. <c>[]</c> without a source or on any failure.
    /// </summary>
    [JSInvokable]
    public async Task<string> NoteLinkPicks(string query)
    {
        if (NoteLinkPicksSource is not { } source || query is null || query.Length > MaxNoteLinkQuery)
        {
            return "[]";
        }

        IReadOnlyList<string> names;
        try
        {
            names = await source(query);
        }
        catch (Exception)
        {
            return "[]";
        }

        return NoteLinkPicksJson(names);
    }

    /// <summary>The note link picker's rows as JSON (see <see cref="NoteLinkPicks"/>); a name that isn't one line is left out.</summary>
    internal static string NoteLinkPicksJson(IReadOnlyList<string> names)
    {
        using MemoryStream stream = new MemoryStream();
        using (System.Text.Json.Utf8JsonWriter writer = new System.Text.Json.Utf8JsonWriter(stream))
        {
            writer.WriteStartArray();
            foreach (string name in names.Take(DesktopState.MaxNoteLinkPicks))
            {
                if (name.Length == 0 || name.Length > MaxNoteLinkQuery || DesktopText.OneLine(name) != name)
                {
                    continue;
                }

                writer.WriteStringValue(name);
            }

            writer.WriteEndArray();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>The move picker's rows as JSON (see <see cref="MoveTargets"/>); a name that isn't one line is left out.</summary>
    internal static string MoveTargetsJson(IReadOnlyList<string> targets)
    {
        using MemoryStream stream = new MemoryStream();
        using (System.Text.Json.Utf8JsonWriter writer = new System.Text.Json.Utf8JsonWriter(stream))
        {
            writer.WriteStartArray();
            foreach (string target in targets.Take(DesktopState.MaxMoveTargets))
            {
                if (target.Length > TodoMoveMarker.MaxNameLength || DesktopText.OneLine(target) != target)
                {
                    continue;
                }

                writer.WriteStringValue(target);
            }

            writer.WriteEndArray();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>
    /// Removes the lines a save moved (job 599; <paramref name="movesJson"/>, <c>{"lines":[[index, line]…]}</c>, built
    /// by .NET) from the live document, out of the undo history, then marks the editor clean when its text equals
    /// <paramref name="saved"/>. <c>true</c> when it is clean; <c>false</c> when it was edited during the save.
    /// </summary>
    public ValueTask<bool> ApplyTodoMovesAsync(ElementReference element, string movesJson, string saved) =>
        js.InvokeAsync<bool>("ContextEditor.applyTodoMoves", element, movesJson, saved);

    /// <summary>Removes the editor from the page and drops the reference the page holds.</summary>
    public async Task DestroyAsync()
    {
        try
        {
            if (host is { } element)
            {
                await js.InvokeVoidAsync("ContextEditor.destroy", element);
            }
        }
        catch (Exception e) when (e is JSDisconnectedException or JSException or TaskCanceledException or InvalidOperationException)
        {
            // The page is gone or never had the editor; nothing to remove.
        }

        host = null;
        self?.Dispose();
        self = null;
    }
}
