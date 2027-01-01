using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Context;

/// <summary>How a <see cref="DesktopActions"/> call ended.</summary>
internal enum ActionKind
{
    /// <summary>The change was made.</summary>
    Done,

    /// <summary>A check said no; nothing was touched.</summary>
    Refused,

    /// <summary>
    /// The change could not be made; nothing was changed, except after <see cref="ActionReason.LineKept"/>: a triage
    /// action saved its target, but the inbox line could not be removed.
    /// </summary>
    Failed,
}

/// <summary>Why a <see cref="DesktopActions"/> call ended the way it did.</summary>
internal enum ActionReason
{
    None,
    Busy,
    NotConfirmed,
    Changed,
    Unreadable,
    WriteFailed,

    /// <summary>The note's text is the same as when it was opened; nothing was written.</summary>
    Unchanged,

    /// <summary>The note's file changed on disk since it was opened.</summary>
    ChangedOnDisk,

    /// <summary>The note's file no longer exists.</summary>
    Missing,

    /// <summary>The input is empty or too long.</summary>
    Invalid,

    /// <summary>Another note already has that name (ignoring case).</summary>
    Exists,

    /// <summary>The sensitive note is not open, so its text is not known.</summary>
    Locked,

    /// <summary>The key store has no recovery key yet, or this OS has no key store.</summary>
    NoKeys,

    /// <summary>The name is an alias of more than one person, so it links to no one.</summary>
    Ambiguous,

    /// <summary>The note was marked sensitive, but its old plain versions could not be removed.</summary>
    PlainHistoryLeft,

    /// <summary>A triage action saved its target, but the line is still in the inbox (the target is kept).</summary>
    LineKept,

    /// <summary>A note was renamed, but the links in some other notes could not be updated.</summary>
    LinksLeft,

    /// <summary>A todo was done, but its line could not be added to the done log (<c>done.md</c>).</summary>
    DoneLogLeft,

    /// <summary>
    /// A merge saved the target, but the source was not removed: its last version could not be kept, it changed during
    /// the merge, or it got a subpage during the merge.
    /// </summary>
    SourceKept,

    /// <summary>
    /// A confirmed rename's links would change in other notes than the question named (job 947); nothing was written,
    /// and <see cref="ActionResult.LinkNotes"/> holds the notes it would change now.
    /// </summary>
    LinksChanged,

    /// <summary>
    /// The write, rename, move or import would give the graph a second template for daily notes (job 1181); nothing
    /// was written.
    /// </summary>
    SecondTemplate,
}

/// <summary>
/// The result of a desktop action: a kind, a reason and raw text (the todo's text or the note's name for
/// <see cref="ActionKind.Done"/>, else a fixed message, which may name the note; never an exception message, never
/// cleaned or encoded). A saved note comes back in <see cref="Note"/>, the due date of the todo a recurring todo's
/// completion added in <see cref="NextDue"/>.
/// </summary>
internal sealed record ActionResult
{
    public ActionResult(
        ActionKind kind,
        ActionReason reason,
        string text,
        EditableNote? note = null,
        DateOnly? nextDue = null,
        IReadOnlyList<AttachmentLine>? attached = null,
        string? name = null,
        DecisionEdits? decisions = null)
    {
        Name = name;
        Decisions = decisions;
        Kind = kind;
        Reason = reason;
        Text = text;
        Note = note;
        NextDue = nextDue;
        Attached = attached;
    }

    /// <summary>For <see cref="DesktopActions.RenameNote"/> when done: the note's new full name; else <c>null</c>.</summary>
    public string? Name { get; }

    internal NoteInfo? RelocatedNote { get; init; }
    internal IReadOnlyList<string> RecoveryFiles { get; init; } = [];

    /// <summary>Recovery files on disk whose check could not be done; never among <see cref="RecoveryFiles"/>.</summary>
    internal IReadOnlyList<string> NotCheckedFiles { get; init; } = [];

    /// <summary>Those of <see cref="RecoveryFiles"/> that may differ from the original.</summary>
    internal IReadOnlyList<string> ChangedFiles { get; init; } = [];
    internal string? RecoveryFolder { get; init; }
    internal bool HasRecoveryDetails { get; init; }
    internal bool RecoveryFolderNeedsDisclosure => RecoveryFolder is { } folder && DesktopText.OneLine(folder) != folder;
    internal RecoveryPathList RecoveryPaths => new(
        RecoveryFolder is { } folder && (RecoveryFiles.Count == 0 || RecoveryFolderNeedsDisclosure) ? [.. RecoveryFiles, folder] : RecoveryFiles,
        NotCheckedFiles, ChangedFiles);

    /// <summary>
    /// For a <see cref="DesktopActions.SaveNote"/> that numbered <c>!d</c> or <c>?d</c> markers or turned a <c>?d</c>
    /// back into <c>!d</c>: the edits, whose <see cref="DecisionEdits.Text"/> is what was saved; else <c>null</c>.
    /// </summary>
    public DecisionEdits? Decisions { get; }

    /// <summary>
    /// For a <see cref="DesktopActions.SaveNote"/> of a plain note whose open todos had move markers (job 599): the
    /// lines that left the note, the targets and the refusals, whose <see cref="TodoMoveEdits.Text"/> is what was
    /// finally saved; else <c>null</c>.
    /// </summary>
    public TodoMoveEdits? TodoMoves { get; init; }

    /// <summary>For <see cref="DesktopActions.AttachFiles"/>: one line per dropped file, in drop order; else <c>null</c>.</summary>
    public IReadOnlyList<AttachmentLine>? Attached { get; }

    public ActionKind Kind { get; }

    public ActionReason Reason { get; }

    public string Text { get; }

    /// <summary>The note as saved (or as opened, when nothing changed); <c>null</c> for other actions.</summary>
    public EditableNote? Note { get; init; }

    /// <summary>When a recurring todo was marked done: the due date of the new todo; <c>null</c> otherwise.</summary>
    public DateOnly? NextDue { get; }

    /// <summary>
    /// For <see cref="DesktopActions.RenameNote"/> refused with <see cref="ActionReason.LinksChanged"/>: the raw names of
    /// the notes whose links the rename would change now (the new question's count is their count); else <c>null</c>.
    /// </summary>
    public IReadOnlyList<string>? LinkNotes { get; init; }

    /// <summary>
    /// For a done <see cref="DesktopActions.DeleteNote"/> or <see cref="DesktopActions.MarkSensitive"/> (#602): the note's
    /// old plain copy in <c>.migrations/todo-logseq-backup/</c> could not be removed
    /// (<see cref="DesktopActions.BackupLeftText"/>).
    /// </summary>
    public bool BackupLeft { get; init; }

    /// <summary>
    /// For a done <see cref="DesktopActions.RenameNote"/>, <see cref="DesktopActions.MoveNote"/>,
    /// <see cref="DesktopActions.DeleteNote"/> or <see cref="DesktopActions.MergeNotes"/> (#366): the pinned list
    /// followed the note in memory, but <c>pinned.json</c> could not be written
    /// (<see cref="DesktopActions.PinnedNotSavedText"/>).
    /// </summary>
    public bool PinnedNotSaved { get; init; }

    /// <summary>
    /// For a done <see cref="DesktopActions.CompleteTodo"/> or <see cref="DesktopActions.CompleteNoteTodo"/> (job
    /// 1077): what <see cref="DesktopActions.UndoDone"/> needs to take it back; else <c>null</c>.
    /// </summary>
    public DoneUndo? Undo { get; init; }

    /// <summary>
    /// For a done <see cref="DesktopActions.UndoDone"/>: the next todo was changed or done meanwhile and
    /// stayed.
    /// </summary>
    public bool NextTodoStayed { get; init; }

    /// <summary>
    /// For a done <see cref="DesktopActions.UndoDone"/>: the done log line could not be removed and
    /// stayed.
    /// </summary>
    public bool DoneLogLineStayed { get; init; }

    /// <summary>
    /// For an action that created a daily note with the standard sections instead of the graph's template (job 1181):
    /// the raw red line that says why (<see cref="DesktopActions.DailyTemplateText"/>); else <c>null</c>.
    /// </summary>
    public string? TemplateProblem { get; init; }

    /// <summary>Only the type name, so the raw text never leaks through formatting.</summary>
    public override string ToString() => nameof(ActionResult);
}

/// <summary>
/// How one dropped file ended: <see cref="ActionKind.Done"/> with the stored attachment's link source, name, type and
/// (for an image) base64 bytes, else the fixed refusal. <see cref="Text"/> is raw (it may hold the dropped name).
/// </summary>
internal sealed record AttachmentLine
{
    public AttachmentLine(ActionKind kind, string text, string? src = null, string? name = null, bool isImage = false, string? mime = null, string? base64 = null)
    {
        Kind = kind;
        Text = text;
        Src = src;
        Name = name;
        IsImage = isImage;
        Mime = mime;
        Base64 = base64;
    }

    public ActionKind Kind { get; }

    public string Text { get; }

    public string? Src { get; }

    public string? Name { get; }

    public bool IsImage { get; }

    public string? Mime { get; }

    public string? Base64 { get; }

    /// <summary>Only the type name, so the raw text and bytes never leak through formatting.</summary>
    public override string ToString() => nameof(AttachmentLine);
}

/// <summary>
/// Job 662: the answer of <see cref="DesktopActions.PreviewLogseqImport"/>: the plan (null when refused) and its raw
/// lines for the dialog (counts, notes to create, clashes, skipped files); the front end shows each on one line.
/// </summary>
internal sealed record LogseqPreview
{
    public LogseqPreview(ActionResult result, LogseqImportPlan? plan, IReadOnlyList<string> notes,
        IReadOnlyList<string> clashes, IReadOnlyList<string> skipped)
    {
        Result = result;
        Plan = plan;
        Notes = notes;
        Clashes = clashes;
        Skipped = skipped;
    }

    /// <summary>Done with the counts line, or Refused with the refusal text.</summary>
    public ActionResult Result { get; }

    public LogseqImportPlan? Plan { get; }

    public IReadOnlyList<string> Notes { get; }

    public IReadOnlyList<string> Clashes { get; }

    public IReadOnlyList<string> Skipped { get; }

    public override string ToString() => nameof(LogseqPreview);
}

/// <summary>Job 662: the answer of <see cref="DesktopActions.ImportLogseqGraph"/>: the result line and one line per failed page.</summary>
internal sealed record LogseqImportReport
{
    public LogseqImportReport(ActionResult result, IReadOnlyList<string> failures)
    {
        Result = result;
        Failures = failures;
    }

    public ActionResult Result { get; }

    public IReadOnlyList<string> Failures { get; }

    public override string ToString() => nameof(LogseqImportReport);
}

/// <summary>
/// Job 1088: the answer of <see cref="DesktopActions.CheckBackup"/>: what the check found (null when nothing can be
/// restored; the result then says why), the raw lines for the dialog and the name the graph could get.
/// </summary>
internal sealed record RestorePreview
{
    public RestorePreview(ActionResult result, GraphRestoreCheck? check, IReadOnlyList<string> problems, string graphName)
    {
        Result = result;
        Check = check;
        Problems = problems;
        GraphName = graphName;
    }

    /// <summary>Done with the counts line, or Refused or Failed with the reason.</summary>
    public ActionResult Result { get; }

    public GraphRestoreCheck? Check { get; }

    /// <summary>The checked ZIP's raw file name; empty without a check.</summary>
    public string ZipName => Path.GetFileName(Check?.Zip) ?? string.Empty;

    /// <summary>One raw line per entry that is left out: its name and why.</summary>
    public IReadOnlyList<string> Problems { get; }

    /// <summary>A free name for the restored graph (<see cref="DesktopActions.RestoredGraphName"/>).</summary>
    public string GraphName { get; }

    public override string ToString() => nameof(RestorePreview);
}

/// <summary>
/// Job 1088: the answer of <see cref="DesktopActions.RestoreGraph"/>: the result line, and whether nothing was tried yet
/// (a refused name, or another change still running), so the dialog stays open for another try.
/// </summary>
internal sealed record RestoreReport
{
    public RestoreReport(ActionResult result, bool canRetry)
    {
        Result = result;
        CanRetry = canRetry;
    }

    public ActionResult Result { get; }

    public bool CanRetry { get; }

    public override string ToString() => nameof(RestoreReport);
}

/// <summary>Job 1092: the answer of <see cref="DesktopActions.ThinHistory"/>.</summary>
internal sealed record HistoryThinning
{
    public HistoryThinning(ActionResult result, int failedNotes = 0, HistoryThinPreview? changed = null)
    {
        Result = result;
        FailedNotes = failedNotes;
        Changed = changed;
    }

    /// <summary>Done with how many versions went, or why nothing was stored or removed.</summary>
    public ActionResult Result { get; }

    /// <summary>How many notes could not be thinned, or not completely.</summary>
    public int FailedNotes { get; }

    /// <summary>The counts now, when they are no longer the ones shown; nothing was done then.</summary>
    public HistoryThinPreview? Changed { get; }

    public override string ToString() => nameof(HistoryThinning);
}

/// <summary>
/// Job 1070: the answer of <see cref="DesktopActions.PreviewMeetingHeadings"/>: the raw names of the notes to change (for
/// <see cref="DesktopActions.ChangeMeetingHeadings"/>), the question (null when there is nothing to change) and one
/// cleaned line per note that couldn't be read.
/// </summary>
internal sealed record MeetingHeadingsPreview
{
    public MeetingHeadingsPreview(
        ActionResult result, IReadOnlyList<string> notes, string? question, IReadOnlyList<string> skipped)
    {
        Result = result;
        Notes = notes;
        Question = question;
        Skipped = skipped;
    }

    /// <summary>Done with the question or <see cref="DesktopActions.NoMeetingHeadingsText"/>, or why the check failed.</summary>
    public ActionResult Result { get; }

    public IReadOnlyList<string> Notes { get; }

    public string? Question { get; }

    public IReadOnlyList<string> Skipped { get; }

    public override string ToString() => nameof(MeetingHeadingsPreview);
}

/// <summary>
/// Job 1070: the answer of <see cref="DesktopActions.ChangeMeetingHeadings"/>: the result line and one cleaned line per
/// skipped note.
/// </summary>
internal sealed record MeetingHeadingsChange
{
    public MeetingHeadingsChange(ActionResult result, IReadOnlyList<string> skipped)
    {
        Result = result;
        Skipped = skipped;
    }

    public ActionResult Result { get; }

    public IReadOnlyList<string> Skipped { get; }

    public override string ToString() => nameof(MeetingHeadingsChange);
}

/// <summary>
/// What a <c>[[link]]</c> with a <c>#</c> to a missing note can do (job 1170, <see cref="DesktopActions.CheckLinkedNote"/>):
/// open a note that exists by now, create one of the allowed names, or nothing.
/// </summary>
internal sealed record LinkedNoteCheck
{
    public LinkedNoteCheck(NoteLinkTarget? existing, string? whole, string? part, string? problem)
    {
        Existing = existing;
        Whole = whole;
        Part = part;
        Problem = problem;
    }

    /// <summary>The note the link names by now, with the heading to open it at; else <c>null</c>.</summary>
    public NoteLinkTarget? Existing { get; }

    /// <summary>The full name the whole target would create (raw); <c>null</c> when it isn't allowed.</summary>
    public string? Whole { get; }

    /// <summary>The full name the part before the first <c>#</c> would create (raw); <c>null</c> when it isn't allowed.</summary>
    public string? Part { get; }

    /// <summary>The status line when no note exists and no name is allowed; else <c>null</c>.</summary>
    public string? Problem { get; }

    /// <summary>Returns only the type name: the names are raw note text, so formatting this record must never print them.</summary>
    public override string ToString() => nameof(LinkedNoteCheck);
}

/// <summary>
/// The only place the desktop app changes data. Every action calls the same Core stores and checks as the console,
/// never throws, runs one at a time (a call made while another runs is refused as <see cref="ActionReason.Busy"/>) and
/// refreshes <see cref="DesktopState"/> after a change. Components call it only from event handlers.
/// <see cref="SetSplit"/>, which saves the layout behind the user's back, waits for a running action's write instead of
/// being refused, and an action started meanwhile waits for it (job 1158). Not one at a time:
/// <see cref="RecordOpened"/>, and <see cref="SharePdf"/>, which writes only a new file outside the data folder (#339).
/// </summary>
internal sealed class DesktopActions
{
    public const string BusyText = "Another change is still running. Nothing was done.";
    public const string ThinCountsChangedText = "The note versions changed since this preview. Nothing was removed. These are the new counts.";
    public const string ThinPreviewFailedText = "Can't read the note versions.";
    public const string ThinDeclinedText = "Note versions are not thinned out. You can do it later in a note's History.";
    public const string ThinAgreedAlreadyText = "Note versions are already thinned out by age.";

    public const string NotConfirmedText = "Not confirmed. Nothing was done.";
    public const string NotOnBoardText = "That column is not on the board. Nothing was moved.";
    public const string TodosChangedText = "The todo list changed. Nothing was done.";
    public const string TodoChangedText = "The todo list changed. Nothing was changed.";
    public const string DoneLogLeftText = "Done, but it couldn't be added to the done log.";
    public const string TodosUnreadableText =
        "Can't read todos.json, so nothing was changed. Fix or move the file and try again.";
    public const string TodosWriteFailedText = "Can't write todos.json. Nothing was done.";
    public const string TodosNotUndoneText = "The todo list changed. Nothing was undone.";
    public const string TodosUnreadableUndoText =
        "Can't read todos.json, so nothing was undone. Fix or move the file and try again.";
    public const string TodosUndoFailedText = "Can't write todos.json. Nothing was undone.";
    public const string FailedText = "Can't make that change.";
    public const string EmptyTodoText = "Write the todo first.";
    public const string TodoEditChangedText = "This todo was changed or removed elsewhere. Nothing was saved. "
        + "Copy what you typed, then close. The list shows what is there now.";
    public const string TodoDueInvalidText = "Pick a valid due date. Nothing was saved.";
    public const string NoMeetingTodosText = "This appointment can't hold todos.";
    public const string MeetingTodosChangedText = "The todo list changed. Nothing was moved.";
    public const string CreateFailedText = "Can't create that note. Nothing was done.";
    public const string NoNoteCreatedText = "No note was created.";
    public const string ChildSensitiveText = "Only top-level notes can be sensitive.";
    public const string ParentSensitiveText = "A note with subpages can't be sensitive.";
    public const string NameTooLongText = "A note's full name can be at most 400 characters.";
    public const string MoveUnderItselfText = "A note can't move under itself or one of its subpages. Nothing was moved.";

    public const string CapturedText = "Captured.";
    public const string CaptureEmptyText = "Type something to capture.";
    public const string CaptureSensitiveText = Inbox.NoteName + " is sensitive. Nothing was captured.";
    public const string CaptureTooLargeText = Inbox.NoteName + " is too large. Nothing was captured.";
    public const string CaptureChangedText = Inbox.NoteName + " kept changing on disk. Nothing was captured.";
    public const string CaptureFailedText = "Can't write " + Inbox.NoteName + ". Nothing was captured.";

    public const string TriageSensitiveText = Inbox.NoteName + " is sensitive. Nothing to triage.";
    public const string TriageLineGoneText = "That line is no longer in the inbox. Nothing was done.";
    public const string TriageInboxTargetText = "Pick a note other than " + Inbox.NoteName + ".";
    public const string TriageDroppedText = "Dropped.";
    public const string TriagePastDayText = "Pick a day after today.";
    public const string TriageDateText = "Type a date: yyyy-MM-dd, today or tomorrow.";
    public const string TriageChangedText = Inbox.NoteName + " kept changing on disk. Nothing was done.";
    public const string TriageTooLargeText = Inbox.NoteName + " is too large. Nothing was done.";
    public const string TriageFailedText = "Can't write " + Inbox.NoteName + ". Nothing was done.";
    public const string TriageUnreadableText = "Can't read " + Inbox.NoteName + ". Nothing was done.";

    /// <summary>The longest title a triage note's title field is pre-filled with.</summary>
    public const int TriageTitleLength = 100;

    public const string UnsupportedText = "Sensitive notes need macOS or Windows.";
    public const string NoRecoveryText = "Set up recovery first.";
    public const string InboxSensitiveText = "The inbox can't be sensitive. Nothing was done.";
    public const string RecoveryExistsText = "Recovery is already set up. Nothing was done.";
    public const string PasswordTooShortText = "The password needs at least 12 characters.";

    /// <summary>Shown when the recovery password is empty or only whitespace; such a password is never used.</summary>
    public const string PasswordBlankText = "Enter a recovery password. A password of only spaces can't be used.";

    /// <summary>Shown when the recovery password holds text that has no Unicode normal form.</summary>
    public const string PasswordUnusableText = "That password can't be used.";
    public const string RecoveryPathText = "Choose a place outside the data folder for the recovery file.";
    public const string RecoveryFileExistsText = "That file already exists. Nothing was done.";
    public const string RecoveryWriteFailedText = "Can't write the recovery file. Nothing was done.";
    public const string MachineKeyFailedText = "Can't create the key on this machine. Nothing was done.";
    public const string RecoverySavedText = "Recovery file saved. Keep it and its password safe.";
    public const string RecoveryUnreadableText = "Can't read that recovery file.";

    /// <summary>The red line when the recovery file's key is not the recovery key this machine already stores.</summary>
    public const string DifferentRecoveryKeyText = "That recovery file belongs to a different recovery key. Nothing was restored.";

    /// <summary>The red line when the recovery key opens none of the sensitive notes (or there are none).</summary>
    public const string RecoveryOpensNoneText = "That recovery file opens none of your sensitive notes.";

    public const string AttachSensitiveText = "Attachments can't be added to a sensitive note.";
    public const string TooManyFilesText = "Drop at most 10 files.";

    /// <summary>Job 1002: a drop that holds an <c>.eml</c> with other files.</summary>
    public const string MailOneFileText = "Drop one .eml file on its own. Nothing was imported.";

    /// <summary>Job 1002: a dropped mail over <see cref="NoteAttachments.MaxBytes"/>.</summary>
    public const string MailTooLargeText = "That mail is over 10 MB. Nothing was imported.";

    /// <summary>Job 1002: dropped bytes that are no mail, or that can't be read.</summary>
    public const string MailUnreadableText = "Can't read that mail. Nothing was imported.";

    /// <summary>Job 1002: the top-level <c>mail</c> note is sensitive.</summary>
    public const string MailSealedText = "The mail note is sensitive. Nothing was imported.";

    /// <summary>Job 1002: the accent line after a mail note was made.</summary>
    public const string MailCreatedText = "Created a note from the mail.";

    public const string ImportInsideText = "That file is already in the Context folder. Nothing changed.";

    /// <summary>Job 1070: the check found no meeting note whose heading is only its date.</summary>
    public const string NoMeetingHeadingsText = "No meeting note headings to change.";

    /// <summary>Job 1070: the notes can't be listed, so nothing was checked or changed.</summary>
    public const string MeetingHeadingsUnreadableText = "Can't read the notes. Nothing was changed.";

    /// <summary>Job 1070: the question before the change, with the notes whose links follow.</summary>
    public static string MeetingHeadingsQuestion(int count, int linkNotes)
    {
        string question = $"Change the heading of {MeetingNotesText(count)} to title and date?";
        return linkNotes == 0 ? question : $"{question} Links in {NotesText(linkNotes)} are updated too.";
    }

    /// <summary>Job 1070: the line after a change that left every note as it was.</summary>
    public const string NoHeadingChangedText = "No heading was changed.";

    /// <summary>Job 1070: the line after the change.</summary>
    public static string MeetingHeadingsChangedText(int count, int linkNotes)
    {
        if (count == 0 && linkNotes == 0)
        {
            return NoHeadingChangedText;
        }

        string changed = $"Changed the heading of {MeetingNotesText(count)}.";
        return linkNotes == 0 ? changed : $"{changed} Updated links in {NotesText(linkNotes)}.";
    }

    /// <summary>Job 1070: the line of a note that couldn't be read, written or have its links updated.</summary>
    public static string MeetingHeadingsSkippedText(string name) => $"Skipped {DesktopText.OneLine(name)}.";

    private static string MeetingNotesText(int count) =>
        count == 1 ? "1 meeting note" : $"{count.ToString(CultureInfo.InvariantCulture)} meeting notes";

    /// <summary>Job 662: a folder with neither a real <c>pages/</c> nor a real <c>journals/</c> folder.</summary>
    public const string LogseqNotGraphText = "That folder is no LogSeq graph (no pages or journals folder).";

    /// <summary>Job 662: a graph inside the Context folder or holding it.</summary>
    public const string LogseqInsideText = "Choose a graph outside the Context folder.";

    /// <summary>Job 662: more than <see cref="LogseqImport.MaxFiles"/> page and journal files.</summary>
    public const string LogseqTooManyText = "That graph has more than 5000 pages; Context imports at most 5000.";

    /// <summary>Job 662: the import ran without a confirmation (never from the dialog).</summary>
    public const string LogseqNotConfirmedText = "Confirm the import first. Nothing was imported.";

    /// <summary>Job 662: the preview's counts line.</summary>
    public static string LogseqCountsText(int notes, int journals, int assets) =>
        $"{notes} notes, {journals} daily notes, {assets} assets";

    /// <summary>Job 662: the accent line after the import.</summary>
    public static string LogseqImportedText(int notes, int journals, int copied, int assets, string folder) =>
        $"Imported {notes} notes and {journals} daily notes, copied {copied} of {assets} assets. The graph folder is unchanged: {folder}";

    /// <summary>Job 662: the preview line of a clash or a skipped file.</summary>
    public static string LogseqSkipText(LogseqSkip skip) => skip.Kind switch
    {
        LogseqSkipKind.AlreadyInContext => $"Already in Context: {skip.Name}",
        LogseqSkipKind.SameName => $"Same name as {skip.Detail}: {skip.Name}",
        LogseqSkipKind.SecondDailyTemplate => $"{SecondTemplateText(skip.Detail ?? string.Empty)} Skipped: {skip.File}",
        LogseqSkipKind.NotJournalDate => $"Not a journal date: {skip.File}",
        LogseqSkipKind.NotMarkdown => $"Not a Markdown page: {skip.File}",
        LogseqSkipKind.NotRegular => $"Not a regular file: {skip.File}",
        LogseqSkipKind.InvalidName => $"Not a valid note name: {skip.File} ({skip.Detail})",
        LogseqSkipKind.NotUtf8 => $"Not UTF-8 text: {skip.File}",
        LogseqSkipKind.TooLarge => $"Over 5 MB: {skip.File}",
        LogseqSkipKind.ParentSensitive => $"Its parent is a sensitive note: {skip.File}",
        _ => $"Can't read {skip.File}.",
    };

    /// <summary>Job 662: the red line of a planned note the import did not create (or created without its assets).</summary>
    public static string LogseqFailureText(LogseqFailure failure) => failure.Kind switch
    {
        LogseqFailureKind.Exists => $"Not imported, already exists: {failure.Name}",
        LogseqFailureKind.Unreadable => $"Not imported, can't read its file: {failure.Name}",
        LogseqFailureKind.AssetsFailed => $"Imported without its assets: {failure.Name}",
        LogseqFailureKind.OverTotal => $"Over 200 MB in total: {failure.Name}",
        _ => $"Not imported, can't save: {failure.Name}",
    };

    public const string ExportInsideText = "Export to a path outside the Context folder. Nothing was written.";

    public const string CalendarLinkInvalidText = "The calendar link must be an https:// or webcal:// address. Type the link again.";
    public const string CalendarLinkNotSavedText =
        "Can't save the calendar link. Check that the Context folder is writable. Type the link again.";
    public const string CalendarLinkNotRemovedText =
        "Can't remove the calendar link. Check that the Context folder is writable.";
    public const string CalendarLinkRemovedText = "Calendar link removed.";
    public const string CalendarLinkNotSetText = "No calendar link set.";

    public const string SearchNameBlankText = "Type a name for the search.";
    public const string SearchNameInvalidText =
        "A search name can be at most 50 characters, without control characters.";
    public const string SearchQueryInvalidText = "Can't save that search.";
    public const string SearchesFullText = "Can't save more than 50 searches.";
    public const string SearchesUnreadableText = "Can't read settings.json. Nothing was saved.";
    public const string SearchesTooLargeText = "settings.json would be over 64 KiB. Nothing was saved.";
    public const string SearchesWriteFailedText = "Can't write settings.json. Nothing was saved.";
    public const string OutlookOnText = "Outlook on.";
    public const string OutlookOffText = "Outlook off.";
    public const string OutlookUnavailableText = "Outlook can't be read on this computer.";
    public const string MailDigestOnText = "Mail suggestions on.";
    public const string MailDigestOffText = "Mail suggestions off.";
    public const string FlaggedMailOnText = "Flagged mail on.";
    public const string FlaggedMailOffText = "Flagged mail off.";
    public const string FetchTitlesOnText = "Page titles on.";
    public const string FetchTitlesOffText = "Page titles off.";
    public const string CallNotifyOnText = "Teams call notifications on.";
    public const string CallNotifyOffText = "Teams call notifications off.";

    /// <summary>The Done text of <see cref="SaveOnThisDayBanner"/> (job 1005), with the choice's label.</summary>
    public static string OnThisDayBannerText(OnThisDayBannerChoice banner) => $"On this day banner: {OnThisDayBannerLabel(banner)}.";

    /// <summary>The label of an On this day banner choice: <c>Off</c>, <c>Once a day</c> or <c>Every start</c>.</summary>
    public static string OnThisDayBannerLabel(OnThisDayBannerChoice banner) => banner switch
    {
        OnThisDayBannerChoice.Off => "Off",
        OnThisDayBannerChoice.Always => "Every start",
        _ => "Once a day",
    };
    public const string SettingsNotSavedText = "Can't save settings.json.";

    // Job 992: the Azure DevOps status texts; none of them ever holds the token, the URL or a store message.
    public const string DevOpsOnText = "Azure DevOps status on.";
    public const string DevOpsOffText = "Azure DevOps status off.";
    public const string DevOpsUrlSavedText = "Azure DevOps URL saved.";
    public const string DevOpsUrlRefusedText =
        "Not an Azure DevOps address. Use https://dev.azure.com/<organization>[/<project>] or "
        + "https://<organization>.visualstudio.com[/<project>].";
    public const string DevOpsTokenSavedText = "Azure DevOps token saved.";
    public const string DevOpsTokenNoUrlText = "Save the Azure DevOps URL first, then the token.";
    public const string DevOpsTokenSettingsUnreadableText = "Can't read settings.json. Nothing was saved.";
    public const string DevOpsTokenRefusedText = "A token is 1 to 256 characters without spaces. Type it again.";
    public const string DevOpsNoKeyStoreText = "No key store on this system for the Azure DevOps token.";
    public const string DevOpsSharedHostText =
        "The token is stored only when Context runs as its own app, not through dotnet.";
    public const string DevOpsTokenNotSavedText = "Can't save the token in the key store.";
    public const string DevOpsTokenRemovedText = "Azure DevOps token removed.";
    public const string DevOpsNoTokenText = "No Azure DevOps token was stored.";
    public const string DevOpsTokenNotRemovedText = "Can't remove the token from the key store.";

    // Job 1087: the AI texts of Settings; none of them ever holds the key or a store message.
    public const string AiOnText = "AI on in this graph.";
    public const string AiOffText = "AI off in this graph.";
    public const string AiKeySavedText = "Claude API key saved.";
    public const string AiKeyRefusedText =
        "A Claude API key is 1 to 256 letters, digits and signs without spaces. Check it and try again.";
    public const string AiSharedHostText =
        "The key is stored only when Context runs as its own app, not through dotnet.";
    public const string AiKeyNotSavedText = "Can't save the key in the key store.";
    public const string AiKeyRemovedText = "Claude API key removed.";
    public const string AiNoKeyText = "No Claude API key was stored.";
    public const string AiKeyNotRemovedText = "Can't remove the key from the key store.";
    public const string AiBudgetRefusedText =
        "The AI budget is an amount from $0 to $10000 with at most 2 decimals. Nothing was saved.";
    public const string AiPricesSavedText = "AI prices saved. They count from the next request on.";
    public const string AiPricesRefusedText =
        "Each AI price is more than $0 and at most $1000, with at most 4 decimals. Nothing was saved.";

    /// <summary>The longest Azure DevOps token that is stored (job 992).</summary>
    public const int MaxDevOpsTokenLength = 256;

    /// <summary>The red status text when the sidebar layout couldn't be saved (job 490).</summary>
    public const string SidebarsNotSavedText = "Can't save the sidebar layout.";

    /// <summary>The red status text when the split view couldn't be saved (job 806).</summary>
    public const string SplitNotSavedText = "Can't save the split view.";

    /// <summary>The red status text when the sidebar's folded sections couldn't be saved (job 696).</summary>
    public const string SidebarFoldsNotSavedText = "Can't save the sidebar sections.";

    /// <summary>The red text when the key bindings couldn't be saved (job 688).</summary>
    public const string KeyBindingsNotSavedText = "Can't save the key bindings.";
    public const string ThemeSystemText = "Theme: System.";
    public const string ThemeLightText = "Theme: Light.";
    public const string ThemeDarkText = "Theme: Dark.";
    public const string ThemeCreamText = "Theme: Cream.";

    // Job 579: custom themes.
    public const string ThemeNameInvalidText = "A theme name must be 1 to 60 characters.";
    public const string ThemeMissingText = "That theme no longer exists.";
    public const string ThemeNotSavedText = "Can't save the theme.";
    public const string ThemeNotDeletedText = "Can't delete the theme.";
    public const string RepositoryBlankText = "Type a folder path.";
    public const string RepositoryRelativeText = "Type an absolute folder path.";
    public const string RepositoryTooLongText = "A folder path can be at most 400 characters.";
    public const string RepositoryFullText = "Can't add more than 20 repository folders.";
    public const string RepositoryUnreadableText = "Can't read settings.json. Nothing was saved.";
    public const string RepositoryGoneText = "That folder is no longer in the list. Nothing was done.";
    public const string ScreenshotAddedText = "Screenshot added to inbox.";
    public const string ScreenshotFolderSavedText = "Screenshot folder saved.";
    public const string ScreenshotFolderRemovedText = "Screenshot folder removed.";
    public const string ScreenshotFolderNotAbsoluteText = "Type the folder's full path.";
    public const string ScreenshotFolderTooLongText = "A folder path can be at most 1024 characters.";
    public const string ScreenshotFolderMissingText = "That folder doesn't exist.";
    public const string ScreenshotFolderInsideText = "Pick a folder outside the Context folder.";
    public const string ScreenshotNotSetText = "No screenshot folder is set.";

    // Job 1079: the backup.
    public const string BackupFolderSavedText = "Backup folder saved.";
    public const string BackupFolderInsideText = "Choose a folder outside the Context folder.";
    public const string BackupFolderGoneText = "The backup folder is gone. Choose another folder.";
    public const string BackupFolderInvalidText = "Can't use that folder. Choose another folder.";
    public const string BackupNoFolderText = "Choose a backup folder first.";
    public const string BackupSettingsUnreadableText = "Can't read settings.json. No backup was made.";
    public const string BackupKeptChangingText = "Files kept changing during the backup. No backup was made.";
    public const string BackupNotWrittenText = "Can't write to the backup folder. No backup was made.";
    public const string BackupRootUnreadableText = "Can't read the Context folder. No backup was made.";
    public const string BackupSealedText =
        "Your sensitive notes stay sealed: to open them on another computer you need your recovery file (.pfx) and its password.";

    // Job 1088: the restore of a backup ZIP.
    public const string RestoreNotConfirmedText = "Not restored: it was not confirmed.";
    public const string RestoreNotZipText = "Can't read that file as a ZIP. Nothing was restored.";
    public const string RestoreNothingText = "That ZIP has no file that can be restored. Nothing was restored.";
    public const string RestoreNotEmptyText =
        "That folder is not empty (hidden files count). Choose a new, empty folder.";
    public const string RestoreFolderUnreadableText = "Can't read that folder. Choose another folder.";
    public const string RestoreTooLargeText = "The backup is larger than 10 GB unpacked. Nothing was restored.";
    public const string RestoreNoRoomText = "The disk doesn't have enough room for the backup. Nothing was restored.";
    public const string RestoreChangedText = "The ZIP changed since it was checked. Nothing was restored. Try again.";
    public const string RestoreNotWrittenText = "Can't write to that folder. Nothing was restored.";
    public const string RestoreCheckFailedText = "Can't check that ZIP. Nothing was restored.";
    public const string RestoreRemainsText = "Some files are left in the folder because they couldn't be deleted.";
    public const string RestorePathsEmptiedText =
        "The folder settings for repositories, screenshots and backups were emptied: they belong to the old computer.";
    public const string RestorePathsUnreadableText =
        "The restored settings.json can't be read, so its folder paths could not be emptied.";
    public const string RestoreAddFolderText = "Add the folder under Graphs.";
    public const string ScreenshotIgnoredText = "Not a screenshot in the screenshot folder.";
    public const string ScreenshotTooLargeReason = "it is over 10 MB";
    public const string ScreenshotUnsupportedReason = "it is not a PNG, JPEG, GIF or WebP image";
    public const string ScreenshotInboxTooLargeReason = "inbox is too large";
    public const string ScreenshotChangedReason = "inbox kept changing on disk";
    public const string ScreenshotWriteFailedReason = "can't write inbox";
    public const string ScreenshotUnreadableReason = "can't read the file";
    public const string ScreenshotBusyReason = "another change is still running";
    public const string ScreenshotNoCaptureReason = "the screen can't be captured here";
    public const string SearchGoneText = "That saved search is gone. Nothing was done.";
    public const string SearchesNotRemovedText = "Can't read settings.json. Nothing was removed.";
    public const string SearchesRemoveFailedText = "Can't write settings.json. Nothing was removed.";

    /// <summary>
    /// The longest calendar link <see cref="SetCalendarLink"/> accepts, in characters as typed. Core has no such
    /// limit; the desktop field has the same <c>maxlength</c>.
    /// </summary>
    public const int MaxCalendarLinkLength = 2048;

    /// <summary>The longest todo text <see cref="AddTodo"/> accepts, as in the console.</summary>
    public const int MaxTodoLength = 200;

    /// <summary>How old a note's newest version must be before an automatic save keeps another one (5 minutes).</summary>
    public static readonly TimeSpan AutoVersionGap = TimeSpan.FromMinutes(5);

    /// <summary>The largest note text <see cref="SaveNote"/> writes (5 MB, as for imports).</summary>
    public const long MaxNoteBytes = NoteStore.MaxEditBytes;

    // What CalendarLinkView.Run takes as "remove the link and the cache".
    private const string RemoveArgument = "off";

    private readonly NoteStore notes;
    private readonly NoteAttachments attachments;
    private readonly TodoStore todos;
    private readonly DesktopState state;
    private readonly INoteLauncher launcher;
    private readonly IUrlLauncher? urlLauncher;
    private readonly IPdfRenderer? pdfRenderer;
    private readonly CalendarLink? calendarLink;
    private readonly CalendarFeed? calendarFeed;
    private readonly Func<DateTime> localNow;
    private readonly CalendarStore calendar;
    private readonly DayEnd dayEnd;
    private readonly SettingsStore settings;
    private readonly ThemeStore themes;
    private readonly RecentNotesStore recentStore;

    // One write of recent.json at a time, so the last one wins. RecordOpened's write writes the list as it is when the
    // write starts; a rename, move, merge or delete (ChangeRecent, #366) computes, writes and swaps its list under it.
    private readonly object recentWriteGate = new();

    // recent.json writes started by RecordOpened and not finished yet (job 246); only Interlocked touches it.
    private int pendingRecentWrites;

    private readonly PinnedNotesStore pinnedStore;

    // One change and write of pinned.json at a time (job 278).
    private readonly object pinnedWriteGate = new();

    private readonly OutlineNotesStore outlineStore;

    // One change and write of outline-notes.json at a time (job 584).
    private readonly object outlineWriteGate = new();

    private readonly CollapsedBulletsStore collapsedStore;

    // One change and write of collapsed-bullets.json at a time (job 587).
    private readonly object collapsedWriteGate = new();
    private readonly INotifier? notifier;
    private readonly IScreenCapture? screenCapture;
    private int running;

    // Job 1158: held around every write, so the layout's own save (SetSplit) and an action wait for each other.
    private readonly SemaphoreSlim writing = new SemaphoreSlim(1, 1);

    // Plain fields: only AutoBriefingNow touches them, and Run lets one action run at a time.
    // Set by the first AutoBriefing that runs (the start-up call); later calls are ticks.
    private bool briefingStarted;

    // The day whose briefing AutoBriefing created or found, so later ticks that day read nothing.
    private DateOnly? briefedDay;

    // Job 986: the Teams calls (title and start) already notified while Context runs, in memory only; touched only by
    // CallsNow, which Run lets run one at a time. Set to 1 when a tick offered a call, so AutoReminders refreshes once.
    private readonly HashSet<(string Title, DateTime Start)> notifiedCalls = [];
    private int callOffered;

    /// <summary>
    /// The changelog this build ships (job 1062), set once by <c>Program.cs</c> before the first call; <c>null</c> (the
    /// default) writes no changelog notes.
    /// </summary>
    public ShippedChangelog? Changelog { get; set; }

    public DesktopActions(
        NoteStore notes,
        TodoStore todos,
        DesktopState state,
        INoteLauncher launcher,
        CalendarLink? calendarLink = null,
        CalendarFeed? calendarFeed = null,
        Func<DateTime>? localNow = null,
        CalendarStore? calendar = null,
        INotifier? notifier = null,
        IScreenCapture? screenCapture = null,
        IUrlLauncher? urlLauncher = null,
        IPdfRenderer? pdfRenderer = null)
    {
        this.pdfRenderer = pdfRenderer;
        this.urlLauncher = urlLauncher;
        this.screenCapture = screenCapture;
        this.notifier = notifier;
        this.localNow = localNow ?? (() => DateTime.Now);
        this.calendar = calendar ?? new CalendarStore(notes.Root, TimeZoneInfo.Local);
        settings = new SettingsStore(notes.Root);
        themes = new ThemeStore(notes.Root);
        recentStore = new RecentNotesStore(notes.Root);
        pinnedStore = new PinnedNotesStore(notes.Root);
        outlineStore = new OutlineNotesStore(notes.Root);
        collapsedStore = new CollapsedBulletsStore(notes.Root);
        dayEnd = new DayEnd(notes, todos, this.calendar, calendarFeed, () => this.localNow());
        this.calendarLink = calendarLink;
        this.calendarFeed = calendarFeed;
        this.notes = notes;
        attachments = new NoteAttachments(notes);
        this.todos = todos;
        this.state = state;
        this.launcher = launcher;
    }

    /// <summary>The attachments store, for tests (its <see cref="NoteAttachments.BeforeMoveStep"/> hook).</summary>
    internal NoteAttachments Attachments => attachments;

    /// <summary>How often <c>Program.cs</c>'s timer calls <see cref="AutoBriefing"/>.</summary>
    public static readonly TimeSpan DayEndInterval = TimeSpan.FromSeconds(30);

    /// <summary>How often <c>Program.cs</c>'s reminder timer calls <see cref="AutoReminders"/>.</summary>
    public static readonly TimeSpan ReminderInterval = TimeSpan.FromSeconds(30);

    /// <summary>How often <c>Program.cs</c>'s flagged-mail timer calls <see cref="AutoFlaggedMail"/> (job 1004).</summary>
    public static readonly TimeSpan FlaggedMailInterval = TimeSpan.FromMinutes(5);

    /// <summary>The title of every reminder notification.</summary>
    public const string ReminderTitle = "Context";

    /// <summary>The most reminders <see cref="AutoReminders"/> shows one by one; more are one <see cref="RemindersDueText"/>.</summary>
    public const int MaxSingleReminders = 3;

    /// <summary>The body of a reminder: the todo's time and its one-line text.</summary>
    public static string ReminderText(TodoItem todo) =>
        $"{(todo.Time ?? TimeOnly.MinValue).ToString(TodoStore.StoredTimeFormat, CultureInfo.InvariantCulture)} {DesktopText.OneLine(todo.Text)}";

    /// <summary>
    /// How long after a Teams call's start <see cref="AutoReminders"/> still notifies about it (job 986), so a tick
    /// that comes late or a start inside the call still gets it.
    /// </summary>
    public static readonly TimeSpan CallWindow = TimeSpan.FromMinutes(5);

    /// <summary>The body of a Teams call notification (job 986): its start time and one-line title, on one line.</summary>
    public static string CallText(Appointment appointment)
    {
        string title = DesktopText.OneLine(appointment.Title);
        return $"Teams call {appointment.Start.ToString("HH:mm", CultureInfo.InvariantCulture)} "
            + $"{(string.IsNullOrWhiteSpace(title) ? "(no title)" : title)}. Open its note in Context.";
    }

    /// <summary>The one notification's body when more than <see cref="MaxSingleReminders"/> todos are due at once.</summary>
    public static string RemindersDueText(int count) =>
        $"{count.ToString(CultureInfo.InvariantCulture)} todos are due.";

    /// <summary>The grey line after a successful <see cref="EndDay"/>.</summary>
    public static string DayClosedText(int moved, DateOnly to) =>
        $"Day closed. Moved {moved} todo(s) to {DailyNote.NameFor(to)}.";

    /// <summary>The red line when a daily note the day's end needs is sensitive.</summary>
    public static string DayEndSensitiveText(string name) => $"{name} is sensitive. Nothing was written to it.";

    /// <summary>The red line when <c>todos.json</c> can't be read for the day's end.</summary>
    public const string DayEndTodosUnreadableText = "Can't read todos.json. No todos moved.";

    /// <summary>The red line when a file of the day's end can't be written.</summary>
    public static string DayEndWriteFailedText(string name) => $"Can't write {name}.";

    /// <summary>The grey line after a successful <see cref="WriteStandup"/>.</summary>
    public static string StandupWrittenText(DateOnly day) => $"Standup written to {DailyNote.NameFor(day)}.";

    /// <summary>The red line when the daily note for the standup is sensitive.</summary>
    public static string StandupSensitiveText(string name) => $"{name} is sensitive, so no standup can be written.";

    /// <summary>Job 343: the red line while no decision numbers are left (<see cref="DesktopState.DecisionNumbersRanOut"/>).</summary>
    public const string DecisionNumbersRanOutText =
        "No decision numbers are left, so new !d and ?d markers stay unnumbered.";

    /// <summary>
    /// Job 1110: the notice after a save turned the <c>?d</c> of decided numbers back into <c>!d</c>: the first one's
    /// <paramref name="token"/> (<c>ab12-42</c>) and how many <paramref name="more"/> there were.
    /// </summary>
    public static string DecisionReclosedText(string token, int more) =>
        more > 0
            ? $"{token} and {more} more are already decided, so they are !d again. Decisions can't be reopened; ask a new question instead."
            : $"{token} is already decided, so it is !d again. Decisions can't be reopened; ask a new question instead.";

    /// <summary>The refusal when the decision page's note is not as the page read it (job 1125).</summary>
    public static string QuestionChangedText(string name) => $"{name} changed since this page read it. Nothing was written.";

    /// <summary>The refusal when the question was decided or removed meanwhile (job 1125).</summary>
    public const string QuestionNotOpenText = "This question is no longer open. Nothing was written.";

    /// <summary>What the decision page says when Decide is clicked without a chosen option (job 1125).</summary>
    public const string ChooseOptionText = "Choose an option first.";

    /// <summary>The refusal of an option that has pros or cons but no text (job 1125).</summary>
    public const string OptionWithoutTextText = "This option has no text, so it can't be the answer. Nothing was written.";

    /// <summary>The refusal of a new option without a title (job 1125).</summary>
    public const string OptionTitleBlankText = "Type a title for the option.";

    /// <summary>The refusal of one option too many (job 1125).</summary>
    public static readonly string TooManyOptionsText =
        $"A question can have at most {DecisionOptions.MaxOptions} options. Nothing was written.";

    /// <summary>The refusal of a new option with too many pros or cons (job 1125).</summary>
    public static readonly string TooManyPointsText =
        $"An option can have at most {DecisionOptions.MaxPoints} pros and {DecisionOptions.MaxPoints} cons. Nothing was written.";

    /// <summary>The refusal of a typed text that is too long (job 1125).</summary>
    public static readonly string DecisionTextTooLongText =
        $"Each text can have at most {DecisionOptions.MaxTextLength} characters. Nothing was written.";

    /// <summary>The refusal of a text the note would read as something else, such as another marker (job 1125).</summary>
    public const string DecisionMisreadText = "The note would read this text as something else. Change it and try again. Nothing was written.";

    /// <summary>The result of a sent question (job 1136).</summary>
    public const string VerdictSentText = "Sent to Verdict.";

    /// <summary>The refusal while Verdict has no intake folder yet (job 1136).</summary>
    public const string VerdictNotSetUpText = "Open Verdict once, then send again.";

    /// <summary>The refusal when Verdict's folders are links or open to other accounts (job 1136).</summary>
    public const string VerdictUnsafeFolderText =
        "Verdict's folder is a link or open to other accounts on this computer. Nothing was sent.";

    /// <summary>The refusal while Verdict has the question or has decided it (job 1136).</summary>
    public const string VerdictAlreadyThereText = "Verdict already has this question. Nothing was sent.";

    /// <summary>The failure when <c>verdict-sent.json</c> can't be read (job 1136).</summary>
    public const string VerdictRecordUnreadableText = $"Can't read {VerdictSent.FileName}. Nothing was sent.";

    /// <summary>The failure when the file can't be written (job 1136).</summary>
    public const string VerdictWriteFailedText = "Can't write the question into Verdict's folder. Nothing was sent.";

    /// <summary>The refusal for a sealed note (job 1136).</summary>
    public const string VerdictSealedNoteText = "This note is sensitive, so its questions don't leave Context. Nothing was sent.";

    /// <summary>The refusal for a private note (job 1136).</summary>
    public const string VerdictPrivateNoteText =
        "This note is #private, or below a private note, so its questions don't leave Context. Nothing was sent.";

    /// <summary>The refusal when the note is not as it was shown (job 1136).</summary>
    public const string VerdictNoteChangedText = "The note changed since this page read it. Nothing was sent.";

    /// <summary>The refusal when the note is gone (job 1136).</summary>
    public const string VerdictNoteGoneText = "The question's note is gone. Nothing was sent.";

    /// <summary>The failure when the note can't be read (job 1136).</summary>
    public const string VerdictNoteUnreadableText = "Can't read the question's note. Nothing was sent.";

    /// <summary>The refusal when the question was decided or removed meanwhile (job 1136).</summary>
    public const string VerdictQuestionNotOpenText = "This question is no longer open. Nothing was sent.";

    /// <summary>The refusal when Context itself reads only a part of the options (job 1136).</summary>
    public const string VerdictCutText = "The options are too many or too long to be read whole. Nothing was sent.";

    /// <summary>The refusal of a question without text (job 1136).</summary>
    public const string VerdictBlankQuestionText = "The question has no text. Nothing was sent.";

    /// <summary>The refusal of an option, pro or con without text (job 1136).</summary>
    public const string VerdictBlankOptionText = "An option, pro or con has no text. Nothing was sent.";

    /// <summary>The refusal of too many options (job 1136).</summary>
    public static readonly string VerdictTooManyOptionsText =
        $"Verdict takes at most {VerdictIntake.MaxOptions} options. Nothing was sent.";

    /// <summary>The refusal of too many pros or cons (job 1136).</summary>
    public static readonly string VerdictTooManyPointsText =
        $"Verdict takes at most {VerdictIntake.MaxPoints} pros and {VerdictIntake.MaxPoints} cons per option. Nothing was sent.";

    /// <summary>The refusal of a pro or con that is too long (job 1136).</summary>
    public static readonly string VerdictPointTooLongText =
        $"Verdict takes at most {VerdictIntake.MaxPointLength} characters per pro or con. Nothing was sent.";

    /// <summary>The refusal of a question that is too large as a whole (job 1136).</summary>
    public const string VerdictTooLargeText = "The question and its options are too long for Verdict. Nothing was sent.";

    /// <summary>The refusal of a note title or question number that Verdict doesn't take (job 1136).</summary>
    public const string VerdictBadNoteText = "Verdict can't take this note's title or this question's number. Nothing was sent.";

    /// <summary>The refusal when a decision of Verdict, its note or its place there is not as it was shown (job 1138).</summary>
    public const string VerdictDecisionChangedText =
        "The decision or its note changed since this was shown. Nothing was written.";

    /// <summary>The refusal when Verdict's texts would create something in the note after all (job 1138).</summary>
    public const string VerdictDecisionMisreadText =
        "The note would read this decision as something else, such as a tag or a link. Nothing was written.";

    /// <summary>The refusal when a decision that started in Verdict gets no number (job 1138).</summary>
    public const string VerdictNoNumberText = "This decision can't get a number now. Nothing was written.";

    /// <summary>The refusal when the note for decisions that started in Verdict is sealed (job 1138).</summary>
    public const string VerdictSealedTargetText =
        $"The note {VerdictArrivals.NoteName} is sensitive, so this decision can't be written into it. Nothing was written.";

    /// <summary>The refusal when that note ends inside a code block (job 1138).</summary>
    public const string VerdictOpenFenceText =
        $"The note {VerdictArrivals.NoteName} ends in a code block that is not closed. Close it first. Nothing was written.";

    /// <summary>Shown, and refused with, while <c>verdict-decisions.json</c> can't be read (job 1138).</summary>
    public const string VerdictTakenUnreadableText =
        $"Can't read {VerdictTaken.FileName}, so no decision from Verdict can be brought into a note or dismissed.";

    /// <summary>The failure when a dismissal can't be recorded (job 1138).</summary>
    public const string VerdictTakenWriteFailedText = $"Can't write {VerdictTaken.FileName}. The decision was not dismissed.";

    /// <summary>The failure when a note can't be read for a decision of Verdict (job 1138).</summary>
    public const string VerdictTargetUnreadableText = "Can't read the note for this decision. Nothing was written.";

    /// <summary>
    /// Job 349: what a save did to the note's decision markers that the user should know, or <c>null</c>: markers left
    /// as typed because no numbers are left (<see cref="DecisionNumbersRanOutText"/>), questions that are decisions again
    /// (<see cref="DecisionReclosedText"/>), or both. Fixed texts and tokens only, never note text.
    /// </summary>
    public static string? DecisionNoticeText(DecisionEdits? decisions)
    {
        string? reclosed = decisions is { Reclosed.Count: > 0 }
            ? DecisionReclosedText(decisions.Reclosed[0].Token, decisions.Reclosed.Count - 1)
            : null;
        if (decisions is not { Unnumbered: > 0 })
        {
            return reclosed;
        }

        return reclosed is null ? DecisionNumbersRanOutText : $"{DecisionNumbersRanOutText} {reclosed}";
    }

    /// <summary>The red line when the top-level <c>briefings</c> note is sensitive.</summary>
    public const string BriefingSensitiveText = Briefing.FolderName + " is sensitive, so no briefing can be written.";

    /// <summary>The red line when a briefing can't be written.</summary>
    public static string BriefingFailedText(string name) => $"Can't write {name}.";

    /// <summary>The red line when the top-level <c>handover</c> note is sensitive (job 998).</summary>
    public const string HandoverSensitiveText = Handover.FolderName + " is sensitive, so no handover note can be written.";

    /// <summary>The red line when a handover note can't be written (job 998).</summary>
    public static string HandoverFailedText(string name) => $"Can't write {name}.";

    /// <summary>The red line when a note with that name exists (ignoring case).</summary>
    public static string ExistsText(string name) => $"Note {name} already exists.";

    /// <summary>The red line when the note to rename, delete or open is gone.</summary>
    public static string NoteMissingText(string name) => $"{name} no longer exists. Nothing was done.";

    /// <summary>
    /// The red line when the store's re-check right before a write, move or delete found the note or a folder on the way
    /// changed (<see cref="NoteChangedException"/>, job 617).
    /// </summary>
    public static string NoteChangedText(string name) => $"{name} changed on disk while Context was changing it. Check it and try again.";

    /// <summary>The red line when a rename fails.</summary>
    public static string RenameFailedText(string name) => $"Can't rename {name}. Nothing was done.";

    /// <summary>The red line when the parent typed for a move names no note.</summary>
    public static string NoParentText(string parent) => $"No note called {parent}. Nothing was moved.";

    /// <summary>The red line when a person's page can't be opened or made (invalid name, sensitive people note).</summary>
    public static string PersonRefusedText(string name) => $"Can't make a page for {name}. Nothing was done.";

    /// <summary>The refusal of <see cref="OpenItem"/> when the top-level <c>items</c> note is sensitive.</summary>
    public static string ItemSensitiveText(string name) => $"{name} is sensitive, so no work item page can be made.";

    /// <summary>The answer of <see cref="AddHabit"/> (job 1182).</summary>
    public static string HabitAddedText(string name) => $"Added the habit {DesktopText.OneLine(name)}.";

    /// <summary>The answer of <see cref="RenameHabit"/>.</summary>
    public static string HabitRenamedText(string name) => $"Renamed the habit to {DesktopText.OneLine(name)}.";

    /// <summary>The answer of <see cref="RemoveHabit"/>.</summary>
    public static string HabitRemovedText(string name) => $"Removed the habit {DesktopText.OneLine(name)}. Its earlier ticks stay.";

    /// <summary>The answer of <see cref="SetHabitTick"/>.</summary>
    public const string HabitTickSavedText = "Saved the habit tick.";

    /// <summary>
    /// The refusal of a habit name that is empty, too long or holds a control or invisible character.
    /// </summary>
    public const string HabitNameInvalidText =
        "A habit name is 1 to 60 characters, without control or invisible characters. Nothing was saved.";

    /// <summary>The refusal of a habit name that an active habit already has (ignoring case).</summary>
    public const string HabitDuplicateText = "There is already a habit of that name. Nothing was saved.";

    /// <summary>The refusal of a 31st active habit.</summary>
    public const string HabitTooManyActiveText = "A graph can have at most 30 habits. Nothing was saved.";

    /// <summary>The refusal of a 201st habit, removed ones included.</summary>
    public const string HabitTooManyText = "A graph can keep at most 200 habits, removed ones included. Nothing was saved.";

    /// <summary>The refusal of a write that would make <c>habits.json</c> larger than 1 MiB.</summary>
    public const string HabitTooLargeText = "habits.json would be over 1 MB. Nothing was saved.";

    /// <summary>The refusal for a habit that is no longer there (or was removed).</summary>
    public const string HabitMissingText = "That habit is no longer there. Nothing was saved.";

    /// <summary>The red line when <c>habits.json</c> can't be read; it is never overwritten then.</summary>
    public const string HabitUnreadableText = "Can't read habits.json. Nothing was saved.";

    /// <summary>The red line when <c>habits.json</c> can't be written.</summary>
    public const string HabitNotSavedText = "Can't save habits.json. Nothing was saved.";

    /// <summary>The refusal of <see cref="AddRepository"/> for a folder that doesn't exist.</summary>
    public static string RepositoryMissingText(string folder) => $"No such folder: {folder}.";

    /// <summary>The refusal of <see cref="AddRepository"/> for a folder already in the list.</summary>
    public static string RepositoryDuplicateText(string folder) => $"{folder} is already in the list.";

    /// <summary>The answer of <see cref="AddRepository"/>.</summary>
    public static string RepositoryAddedText(string folder) => $"Added {folder}.";

    /// <summary>The answer of <see cref="RemoveRepository"/>.</summary>
    public static string RepositoryRemovedText(string folder) => $"Removed {folder}.";

    /// <summary>The answer of <see cref="RegisterGraph"/> (job 666).</summary>
    public static string GraphAddedText(string name) => $"Added graph {DesktopText.OneLine(name)}.";

    /// <summary>The answer of <see cref="UnregisterGraph"/>; the folder stays as it is.</summary>
    public static string GraphRemovedText(string name) => $"Removed graph {DesktopText.OneLine(name)}. Its folder was not touched.";

    /// <summary>The answer of <see cref="SwitchGraph"/>.</summary>
    public static string GraphSwitchText(string name) => $"Context opens graph {DesktopText.OneLine(name)} next time.";

    /// <summary>The refusal of <see cref="UnregisterGraph"/> for the graph this window opened.</summary>
    public const string GraphOpenText = "The open graph can't be removed.";

    /// <summary>The red line when a note can't go under that parent (or can't take a subpage).</summary>
    public static string NoSubpagesText(string parent) => $"{parent} can't have subpages. Nothing was done.";

    /// <summary>The red line when a note may not go under that parent (or to the top level, for an empty one).</summary>
    public static string CantMoveText(string name, string parent) =>
        parent.Length == 0 ? $"Can't move {name} to the top level. Nothing was moved." : $"Can't move {name} under {parent}. Nothing was moved.";

    /// <summary>The red line when a move fails.</summary>
    public static string MoveFailedText(string name) => $"Can't move {name}. Nothing was moved.";

    /// <summary>The red line when the attachments of a moved note couldn't be carried along (everything was undone).</summary>
    public static string AttachmentsMoveFailedText(string name) => $"Can't move the attachments of {name}. Nothing was moved.";

    /// <summary>The accent line for a stored attachment.</summary>
    public static string AttachedText(string name) => $"Attached {name}.";

    /// <summary>The red line for a dropped file over 10 MB.</summary>
    public static string AttachTooLargeText(string name) => $"{name} is over 10 MB. Nothing was attached.";

    /// <summary>The red line for a dropped file of another type.</summary>
    public static string AttachUnsupportedText(string name) =>
        $"{name} isn't a PNG, JPEG, GIF, WebP or PDF file. Nothing was attached.";

    /// <summary>The red line when a dropped file couldn't be stored.</summary>
    public static string AttachFailedText(string name) => $"Can't attach {name}.";

    /// <summary>The red line when an attachment link can't be opened.</summary>
    public static string OpenAttachmentText(string name) => $"Can't open {name}.";

    /// <summary>Job 691: the grey line when a deleted image's stored file went too.</summary>
    public static string ImageDeletedText(string name) => $"Deleted {name}.";

    /// <summary>Job 691: the grey line when the image's link went but another note or a kept version uses its file.</summary>
    public const string ImageFileInUseText = "The image is removed. Its file stays because another note or a kept version uses it.";

    /// <summary>Job 691: the grey line when the image's link went but its file couldn't be checked, so it stays.</summary>
    public const string ImageFileKeptText = "The image is removed. Its file could not be checked, so it stays.";

    /// <summary>The red line when a web link can't be (or may not be) opened (job 354).</summary>
    public const string OpenWebLinkText = "Can't open this link.";

    /// <summary>The red line for a source that has no way to be opened (job 660, a text source).</summary>
    public const string SourceNotOpenableText = "This source can't be opened.";

    /// <summary>The red line when a mail source is opened with Outlook off (job 660).</summary>
    public const string MailOutlookOffText = "Turn on Outlook in Settings to open mail.";

    /// <summary>The red line when Outlook has no matching mail for a mail source (job 660).</summary>
    public const string MailNotFoundText = "Can't find this mail in Outlook.";

    /// <summary>The red line when Outlook isn't running for a mail source (job 660).</summary>
    public const string MailNotRunningText = "Outlook isn't running. Start it to open this mail.";

    /// <summary>The red line when Outlook refused, failed or timed out on a mail source (job 660).</summary>
    public const string MailFailedText = "Can't open this mail in Outlook.";

    /// <summary>The red line when a delete fails.</summary>
    public static string DeleteFailedText(string name) => $"Can't delete {name}.";

    /// <summary>
    /// The red line when the files of a note can't be read before the delete question (job 1148), so nothing is asked.
    /// </summary>
    public static string DeleteCaptureFailedText(string name) =>
        $"Can't prepare {name} for deletion. Nothing was deleted. Close other programs that use the note, then try again.";

    /// <summary>The red line when a delete is refused because a read attachment grew while it was being removed.</summary>
    public static string AttachmentChangedDeleteText(string name) => $"Can't delete {name}: an attachment changed while deleting. Nothing was removed.";

    /// <summary>The red line when a note can't be (or may not be) opened in another app.</summary>
    public static string OpenExternallyText(string name) => $"Can't open {name} in another app.";

    /// <summary>The red line when a note changed on disk since it was opened.</summary>
    public static string ChangedOnDiskText(string name) => $"{name} changed on disk since you opened it. Nothing was saved.";

    /// <summary>The red line when a note's file is gone.</summary>
    public static string MissingText(string name) => $"{name} no longer exists. Nothing was saved.";

    /// <summary>The red line when a note can't be written.</summary>
    public static string NoteWriteFailedText(string name) => $"Can't write {name}. Nothing was saved.";

    /// <summary>The red line when a note's text is over <see cref="MaxNoteBytes"/>.</summary>
    public static string TooLargeText(string name) => $"{name} is larger than 5 MB. Nothing was saved.";

    /// <summary>The red line when the old version of a note can't be kept, so the save writes nothing.</summary>
    public static string KeepFailedText(string name) => $"Can't keep the old version of {name}. Nothing was saved.";

    /// <summary>The red line when a kept version can't be read for a restore.</summary>
    public static string VersionUnreadableText => "Can't read this version.";

    /// <summary>The red line when a note already has the most protected versions.</summary>
    public static string ProtectedLimitText(string name) =>
        $"{name} already has {NoteHistory.MaxProtectedPerNote} protected versions. Remove a protection first.";

    /// <summary>The red line when a version to protect is gone, or its protection was changed elsewhere.</summary>
    public const string VersionChangedText = "This version no longer exists or has changed. Nothing was changed.";

    /// <summary>The red line when a version's protection can't be changed.</summary>
    public const string ProtectionFailedText = "Can't change the protection of this version. Nothing was changed.";

    /// <summary>The red line when a version's name is refused (<see cref="NoteHistory.TryCleanName"/>).</summary>
    public static string VersionNameText =>
        $"A version name has at most {NoteHistory.MaxNameLength} characters, no line breaks and no invisible characters. Nothing was changed.";

    /// <summary>The red line when a name is given for a version of a sensitive note.</summary>
    public const string SealedVersionNameText = "Versions of a sensitive note can't have a name. Nothing was changed.";

    /// <summary>The line after a version was protected; <paramref name="time"/> is its shown time.</summary>
    public static string ProtectedText(string time) => $"Protected the version from {time}.";

    /// <summary>The line after a protection was removed; <paramref name="time"/> is the version's shown time.</summary>
    public static string UnprotectedText(string time) => $"Removed the protection from the version from {time}.";

    /// <summary>The red line when the history of a note can't be sealed while marking it sensitive.</summary>
    public static string SealHistoryFailedText(string name) => $"Can't seal the history of {name}. Nothing was changed.";

    /// <summary>
    /// The sentence added to the delete and mark-sensitive status lines when the note's Logseq-notation backup copy could
    /// not be removed (#602, <see cref="ActionResult.BackupLeft"/>).
    /// </summary>
    public const string BackupLeftText = "The old plain copy in .migrations/todo-logseq-backup/ couldn't be removed.";

    /// <summary>The red line when a note was marked sensitive but its old plain versions are still on disk.</summary>
    public static string PlainHistoryLeftText(ActionResult result)
    {
        string folderText = result.RecoveryFolder switch
        {
            null => "Some recovery locations in the original store could not be verified. ",
            _ when result.RecoveryFolderNeedsDisclosure => "Check the original folder for hidden files. ",
            string folder => $"Check the original folder {folder}, including hidden files. ",
        };
        return $"Marked {result.Text} sensitive, but readable history may remain. {folderText}{RecoveryFilesText(result)}"
            + "Secure your plaintext files before removing them. Keep the .ctxs files.";
    }

    /// <summary>The red line when a sensitive note was deleted but plain versions from before it was sealed remain.</summary>
    public static string DeletedPlainHistoryLeftText(ActionResult result)
    {
        string folderText = result.RecoveryFolderNeedsDisclosure ? "Check its history folder for hidden files. "
            : $"Check its history folder {result.RecoveryFolder}, including hidden files. ";
        return $"Deleted {result.Text}, but readable history may remain. {folderText}{RecoveryFilesText(result)}"
            + "Copy anything you need, then delete these files.";
    }

    private static string RecoveryFilesText(ActionResult result)
    {
        string[] literalFiles = result.RecoveryFiles.Where(path => DesktopText.NoteName(path) == path).ToArray();
        string filesText = literalFiles.Length > 0 ? $"Readable recovery files remain at {string.Join(", ", literalFiles)}. " : string.Empty;
        string disclosure = result.RecoveryFolderNeedsDisclosure || literalFiles.Length < result.RecoveryFiles.Count
            ? "Open Recovery paths for the exact locations. " : string.Empty;
        string notChecked = result.NotCheckedFiles.Count > 0 ? NotCheckedFilesText + " " : string.Empty;
        return filesText + disclosure + notChecked;
    }

    private static ActionResult RecoveryFailed(string operation, JournalDirectory.Edit.RecoveryFailure recovery) =>
        Failed(ActionReason.WriteFailed, $"Couldn't {operation}. " + (recovery.EarlierHistory
            ? "An earlier history recovery is still pending." : "Recovery is incomplete.")
            + RecoveryLocationText(new RecoveryPathList(recovery.Locations, recovery.NotChecked, recovery.Changed)))
            with
            {
                HasRecoveryDetails = true, RecoveryFiles = recovery.Locations, NotCheckedFiles = recovery.NotChecked,
                ChangedFiles = recovery.Changed,
            };

    private const string NotCheckedFilesText =
        "Some files couldn't be checked. Open Recovery paths to see them, and look at each one before you delete it.";

    // What to look for after an incomplete recovery, and what is safe to remove. Only paths that read as one plain line
    // without bidi controls go into the sentence; the others are named only under Recovery paths. A location can be a
    // copy (of the bytes a retained file held), so the sentence never calls it the original; one that is known to have
    // changed is named again as a file that may differ. A file that was not checked is never called recovered.
    internal static string RecoveryLocationText(RecoveryPathList paths)
    {
        IReadOnlyList<string> distinct = paths.Verified;
        string notChecked = paths.NotChecked.Count > 0 ? " " + NotCheckedFilesText : string.Empty;
        if (distinct.Count == 0 && notChecked.Length > 0)
        {
            return notChecked;
        }
        if (distinct.Count == 0)
        {
            return " No recovery location could be verified. Look for hidden .tmp files next to the note, in its history "
                + "and attachments folders and at the top of the notes folder, and keep them until you have copied what you need.";
        }
        string[] literal = distinct.Where(RecoveryPathList.IsLiteral).ToArray();
        string kept = literal.Length > 0 ? $" Recovered files are kept at {string.Join(", ", literal)}." : " Recovered files are kept.";
        string disclosure = literal.Length < distinct.Count ? " Open Recovery paths for the exact locations." : string.Empty;
        return kept + disclosure + ChangedFilesText(paths.Changed)
            + " Copy back what you need; delete a kept file only once you have it." + notChecked;
    }

    private static string ChangedFilesText(IReadOnlyList<string> changed)
    {
        if (changed.Count == 0)
        {
            return string.Empty;
        }
        string[] literal = changed.Where(RecoveryPathList.IsLiteral).ToArray();
        string named = literal.Length > 0 ? $" May differ from the original: {string.Join(", ", literal)}." : string.Empty;
        string marked = literal.Length < changed.Count
            ? " Recovery paths marks each file that may differ from the original." : string.Empty;
        return named + marked + " Compare before deleting.";
    }

    /// <summary>The red line when a sensitive note must be open for the action.</summary>
    public static string UnlockFirstText(string name) => $"Unlock {name} first.";

    /// <summary>The red line when a note can't be sealed.</summary>
    public static string MarkFailedText(string name) => $"Can't mark {name} sensitive. Nothing was done.";

    /// <summary>The red line when a sensitive note can't be made plain.</summary>
    public static string MakePlainFailedText(string name) => $"Can't make {name} plain. Nothing was done.";

    /// <summary>The red line when a note is too large to seal.</summary>
    public static string TooLargeToSealText(string name) => $"{name} is larger than 5 MB. Nothing was done.";

    /// <summary>Job 970: the red line when the note changed between the escape cleanup's preview and its confirmation.</summary>
    public static string EscapesChangedText(string name) =>
        $"{name} changed since the preview. Run Clean up old escapes again.";

    /// <summary>Job 970: the red line when the cleaned text would change more than old escapes.</summary>
    public const string EscapesInvalidText = "Can't clean up this note.";

    /// <summary>The red line when a note changed on disk before a change other than a save.</summary>
    public static string ChangedText(string name) => $"{name} changed on disk. Nothing was done.";

    /// <summary>
    /// The line after a restore: how many of the sensitive notes the recovery key opened and this machine can now
    /// open, plus how many it can't when that is not all of them.
    /// </summary>
    public static string RestoredText(int restored, int total) =>
        $"Restored {restored} of {total} notes."
        + (restored < total ? $" {total - restored} can't be opened with this recovery file." : string.Empty);

    /// <summary>The line after the calendar link was saved; <paramref name="masked"/> is the link without its secret part.</summary>
    public static string CalendarLinkSavedText(string masked) => $"Calendar link saved ({masked}).";

    /// <summary>
    /// The line after an import; <paramref name="replaced"/> when it took an existing note's place. With
    /// <paramref name="images"/> local image references (job 597) it adds how many of them were copied, then (job 927)
    /// <see cref="ImportImagesOverTotalText"/> when <paramref name="overTotal"/> names images left out over the total,
    /// or <see cref="ImportImagesFailedText"/> when <paramref name="imagesFailed"/>.
    /// </summary>
    public static string ImportedText(string name, string path, bool replaced, int copied = 0, int images = 0, bool imagesFailed = false,
        IReadOnlyList<string>? overTotal = null) =>
        $"{(replaced ? "Replaced" : "Imported")} {name}. The source is unchanged; delete it if you don't need the plain copy: {path}"
        + (imagesFailed ? ImportImagesFailedText
            : images > 0 ? ImportImagesCopiedText(copied, images) + ImportImagesOverTotalText(overTotal ?? []) : string.Empty);

    /// <summary>
    /// Job 927: the end of the import line naming, in order, the leaf names of the images not copied because they would
    /// take the import over <see cref="NoteStore.MaxImportTotalBytes"/>; empty when there are none.
    /// </summary>
    public static string ImportImagesOverTotalText(IReadOnlyList<string> names) =>
        names.Count == 0 ? string.Empty : $" Over 200 MB in total, not copied: {string.Join(", ", names)}.";

    /// <summary>The end of the import line when its images were copied: <paramref name="copied"/> of <paramref name="images"/>.</summary>
    public static string ImportImagesCopiedText(int copied, int images) => $" Copied {copied} of {images} images.";

    /// <summary>The end of the import line when storing its images failed (the note keeps the source's bytes).</summary>
    public const string ImportImagesFailedText = " Couldn't copy its images.";

    /// <summary>The red line when the file's name is no valid title; <paramref name="reason"/> is the <see cref="NoteStore.ValidateTitle"/> text.</summary>
    public static string ImportTitleText(string reason) => $"{reason} Rename the file and import it again.";

    /// <summary>The red line when the file to import is missing (or is a folder).</summary>
    public static string NoSuchFileText(string path) => $"No such file: {path}";

    /// <summary>The red line when the file to import is empty or not a regular file (a FIFO, a device).</summary>
    public static string ImportSpecialText(string path) => $"Can't import an empty or special file: {path}";

    /// <summary>The red line when the file to import doesn't end in <c>.md</c> (see <see cref="NoteStore.IsImportSource"/>).</summary>
    public static string ImportNotMarkdownText(string path) => $"Can't import a file that isn't .md: {path}";

    /// <summary>The red line when the file to import is over <see cref="NoteStore.MaxImportBytes"/>.</summary>
    public static string ImportTooLargeText(string path) => $"Can't import a file over 5 MB: {path}";

    /// <summary>
    /// The red line when the file to import would be over <see cref="NoteStore.MaxEditBytes"/> once its todos are
    /// global (job 602, <see cref="TodoNotation.ToGlobal(byte[])"/>).
    /// </summary>
    public static string ImportGrowsTooLargeText(string path) =>
        $"Can't import a file over 5 MB with its todos as global todos: {path}";

    /// <summary>The red line when a file or a note can't be read.</summary>
    public static string CantReadText(string pathOrName) => $"Can't read {pathOrName}.";

    /// <summary>The red line when the file's title names a sensitive note.</summary>
    public static string ImportSensitiveText(string name) => $"{name} is sensitive. Nothing was imported.";

    /// <summary>The red line when the imported note can't be stored.</summary>
    public static string ImportSaveFailedText(string name) => $"Can't save {name}. Nothing changed.";

    /// <summary>Job 616: the red line when the save before the window close threw; the window stays open.</summary>
    public static string CloseSaveFailedText(string name) => $"Can't save {name}. The window stays open.";

    /// <summary>The line after an export.</summary>
    public static string ExportedText(string name, string path) => $"Exported {name} to {path}";

    /// <summary>
    /// The Done text of <see cref="ShareNote"/> (raw name and path). Job 910: when <paramref name="leftOut"/> images
    /// were left out over <see cref="NoteHtml.MaxTotalImageBytes"/>, it ends with how many; with none it is the plain
    /// line.
    /// </summary>
    public static string SharedText(string name, string path, int leftOut) => SharedText(name, "HTML", path, leftOut);

    /// <summary>The Done text of <see cref="SharePdf"/>: as <see cref="SharedText(string, string, int)"/>, for a PDF.</summary>
    public static string SharedPdfText(string name, string path, int leftOut) => SharedText(name, "PDF", path, leftOut);

    private static string SharedText(string name, string format, string path, int leftOut) => leftOut switch
    {
        0 => $"Shared {name} as {format}: {path}",
        1 => $"Shared {name} as {format}: {path} (1 image left out: over 25 MB in total)",
        _ => $"Shared {name} as {format}: {path} ({leftOut} images left out: over 25 MB in total)",
    };

    /// <summary>The red line when a shared note's PDF could not be made.</summary>
    public static string CantMakePdfText(string name) => $"Can't make a PDF of {name}.";

    /// <summary>The red line when the export target is already there.</summary>
    public static string ExportExistsText(string path) => $"That file already exists; choose a new name: {path}";

    /// <summary>The red line when a sensitive note is asked to be exported.</summary>
    public static string ExportSensitiveText(string name) => $"{name} is sensitive. Make it plain to export it.";

    /// <summary>The red line when the export target can't be written.</summary>
    public static string CantWriteText(string path) => $"Can't write {path}.";

    /// <summary>The red line when no template has the typed name; lists the templates there are, if any.</summary>
    public static string TemplateMissingText(string name, IReadOnlyList<string> templates) =>
        templates.Count == 0
            ? $"No template called {name}. Add one as {NoteTemplates.FolderName}/{name}.md."
            : $"No template called {name}. Templates: {string.Join(", ", templates)}.";

    /// <summary>The red line when the template is too large or can't be read.</summary>
    public static string TemplateUnreadableText(string name) => $"Can't read template {name}.";

    /// <summary>The red line when the filled template would be over <see cref="NoteStore.MaxEditBytes"/>.</summary>
    public static string TemplateTooBigText(string name) => $"Template {name} is too big.";

    /// <summary>The red line when the top-level <c>templates</c> note is sensitive.</summary>
    public const string TemplatesSensitiveText =
        NoteTemplates.FolderName + " is sensitive, so its templates can't be used.";

    /// <summary>The red line when the daily note can't be created.</summary>
    public static string DailyNoteFailedText(string name) => $"Can't write {name}. Nothing was done.";

    /// <summary>
    /// Job 1181: the red line for a daily note that got the standard sections instead of the graph's template; the
    /// names and the day raw, as everywhere in <see cref="ActionResult.Text"/>.
    /// </summary>
    public static string DailyTemplateText(DailyTemplateProblem problem)
    {
        string day = problem.Note;
        string list = NameList(problem.Names);
        bool one = problem.Names.Count == 1;
        return problem.Kind switch
        {
            DailyTemplateKind.TemplatesSensitive =>
                $"{NoteTemplates.FolderName} is sensitive, so its templates can't be used and {day} got the standard sections.",
            DailyTemplateKind.Several =>
                $"Templates {list} are {(problem.Names.Count == 2 ? "both" : "all")} for daily notes, so {day} got the standard sections.",
            DailyTemplateKind.Unreadable => one
                ? $"Can't read template {list}, so {day} got the standard sections."
                : $"Can't read templates {list}, so {day} got the standard sections.",
            _ => one
                ? $"Template {list} is for something Context doesn't know, so {day} got the standard sections."
                : $"Templates {list} are for something Context doesn't know, so {day} got the standard sections.",
        };
    }

    /// <summary>Job 1181: the refusal of a second template for daily notes, naming the first one.</summary>
    public static string SecondTemplateText(string first) =>
        $"Template {first} is already for daily notes, and a graph has only one. "
        + $"Change or remove the {DailyNoteTemplate.Key}:: {DailyNoteTemplate.DailyNotes} line.";

    // "a", "a and b", "a, b and c".
    private static string NameList(IReadOnlyList<string> names) =>
        names.Count <= 1
            ? string.Concat(names)
            : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1];

    /// <summary>The red line when a todo's text is too long.</summary>
    public static string TodoTooLongText => $"A todo can be at most {MaxTodoLength} characters. Nothing was done.";

    /// <summary>The accent line after a triage line became the note <paramref name="name"/>.</summary>
    public static string TriageCreatedText(string name) => $"Created {name}.";

    /// <summary>The accent line after a triage line became a todo.</summary>
    public static string TriageTodoText(string text) => $"Added: {text}";

    /// <summary>The red line when a delegated line has no valid person.</summary>
    public const string TriagePersonText = "Type a person's name.";

    /// <summary>The accent line after a triage line was added to the note <paramref name="name"/>.</summary>
    public static string TriageAddedText(string name) => $"Added to {name}.";

    /// <summary>The accent line after a triage line was snoozed.</summary>
    public static string TriageSnoozedText(DateOnly until) =>
        $"Snoozed until {until.ToString(DesktopText.DateFormat, CultureInfo.InvariantCulture)}.";

    /// <summary>The red line when the typed note for "Add to note" names no note.</summary>
    public static string NoNoteNamedText(string name) => $"No note named {name}.";

    /// <summary>The red line when a sensitive note can't be unlocked.</summary>
    public static string CantUnlockText(string name) => $"Can't unlock {name}.";

    /// <summary>The red line when a triage target was saved, but the line could not be removed from the inbox.</summary>
    public static string TriageKeptText(string target) => $"Saved to {target}, but the line is still in the inbox.";

    /// <summary>The red line when a capture's text is too long.</summary>
    public static string CaptureTooLongText => $"A capture can be at most {Inbox.MaxTextLength} characters.";

    /// <summary>The command bar's <c>note</c> (job 282): the red line for an empty text.</summary>
    public const string NoteEmptyText = "Type something to add to today's note.";

    /// <summary>The red line when a <c>note</c> line is too long.</summary>
    public static string NoteTooLongText => $"A note line can be at most {Inbox.MaxTextLength} characters.";

    /// <summary>The red line when today's note is sensitive.</summary>
    public static string NoteSensitiveText(string name) => $"{name} is sensitive. Nothing was added.";

    /// <summary>The Done text of a <c>note</c> line.</summary>
    public static string NoteAddedText(string name) => $"Added to {name}.";

    /// <summary>The Done text of a rename that changed no other note.</summary>
    public static string RenamedText(string name) => $"Renamed to {name}.";

    /// <summary>The Done text of a rename that updated the links in <paramref name="count"/> notes.</summary>
    public static string RenamedLinksText(string name, int count) =>
        $"Renamed to {name}. Updated links in {NotesText(count)}.";

    /// <summary>
    /// The Done/<see cref="ActionReason.LinksLeft"/> text: the note was renamed, but the links in
    /// <paramref name="left"/> couldn't be updated (at most 3 names, then <c>and &lt;m&gt; more</c>).
    /// </summary>
    public static string LinksLeftText(string name, IReadOnlyList<string> left)
    {
        string shown = string.Join(", ", left.Take(MaxLinksLeftNames));
        string more = left.Count > MaxLinksLeftNames
            ? $" and {(left.Count - MaxLinksLeftNames).ToString(CultureInfo.InvariantCulture)} more"
            : string.Empty;
        return $"Renamed to {name}, but links in {NotesText(left.Count)} couldn't be updated: {shown}{more}.";
    }

    /// <summary>The Refused/<see cref="ActionReason.Invalid"/> text when a rewritten link would not read back.</summary>
    public static string LinksInvalidText(string oldName, string newName) =>
        $"Links to {oldName} can't be written with the name {newName}. Nothing was renamed.";

    /// <summary>The Done text of a merge that changed no other note.</summary>
    public static string MergedText(string source, string target) => $"Merged {source} into {target}.";

    /// <summary>The Done text of a merge that updated the links in <paramref name="count"/> other notes.</summary>
    public static string MergedLinksText(string source, string target, int count) =>
        $"Merged {source} into {target}. Updated links in {NotesText(count)}.";

    /// <summary>
    /// The Done/<see cref="ActionReason.LinksLeft"/> text of a merge whose links in <paramref name="left"/> couldn't be
    /// updated (at most 3 names, then <c>and &lt;m&gt; more</c>).
    /// </summary>
    public static string MergeLinksLeftText(string source, string target, IReadOnlyList<string> left)
    {
        string shown = string.Join(", ", left.Take(MaxLinksLeftNames));
        string more = left.Count > MaxLinksLeftNames
            ? $" and {(left.Count - MaxLinksLeftNames).ToString(CultureInfo.InvariantCulture)} more"
            : string.Empty;
        return $"Merged {source} into {target}, but links in {NotesText(left.Count)} couldn't be updated: {shown}{more}.";
    }

    /// <summary>The Refused/<see cref="ActionReason.Invalid"/> text of a merge whose rewritten links would not read back.</summary>
    public static string MergeLinksInvalidText(string source, string target) =>
        $"Links to {source} can't be written with the name {target}. Nothing was merged.";

    /// <summary>The Refused/<see cref="ActionReason.Missing"/> text of a merge whose note is gone.</summary>
    public static string MergeMissingText(string name) => $"{name} no longer exists. Nothing was merged.";

    /// <summary>The Refused/<see cref="ActionReason.Invalid"/> text of a merge of a note into itself.</summary>
    public const string MergeSameText = "Can't merge a note into itself. Nothing was merged.";

    /// <summary>The Refused/<see cref="ActionReason.Locked"/> text of a merge with a sensitive note.</summary>
    public const string MergeSensitiveText = "Sensitive notes can't be merged.";

    /// <summary>The Refused/<see cref="ActionReason.Invalid"/> text of a merge whose source has subpages.</summary>
    public static string MergeSubpagesText(string source) =>
        $"{source} has subpages, so it can't be merged. Nothing was merged.";

    /// <summary>The Refused/<see cref="ActionReason.Invalid"/> text of a merge whose source links attachments in another folder.</summary>
    public static string MergeAttachmentsText(string source) =>
        $"{source} has attachments in another folder, so it can't be merged. Nothing was merged.";

    /// <summary>The Refused/<see cref="ActionReason.Invalid"/> text of a merge whose text would be over the edit limit.</summary>
    public const string MergeTooBigText = "The merged note would be too big. Nothing was merged.";

    /// <summary>
    /// The Failed/<see cref="ActionReason.SourceKept"/> text of a merge that saved the target, but couldn't keep the
    /// source's last version, so the source was not removed; it ends with <see cref="MergeSourceKeptTail"/>.
    /// </summary>
    public static string MergeSourceKeptText(string source, string target) =>
        $"Merged {source} into {target}, but can't keep the history of {source}, so {source} was not removed. "
        + MergeSourceKeptTail(source, target);

    /// <summary>
    /// The Failed/<see cref="ActionReason.SourceKept"/> text of a merge that saved the target, but whose source changed
    /// after it was read, so the source was not removed (job 956).
    /// </summary>
    public static string MergeSourceChangedText(string source, string target) =>
        $"{source} changed during the merge, so it was not removed. " + MergeSourceKeptTail(source, target);

    /// <summary>
    /// The Failed/<see cref="ActionReason.SourceKept"/> text of a merge that saved the target, but whose source got a
    /// subpage after the merge started, so the source was not removed (job 956).
    /// </summary>
    public static string MergeSourceSubpageText(string source, string target) =>
        $"{source} got a subpage during the merge, so it was not removed. " + MergeSourceKeptTail(source, target);

    // The tail of every SourceKept text: the target already holds the merged text, and the user removes the source.
    private static string MergeSourceKeptTail(string source, string target) =>
        $"{target} already contains the merged text; you can remove {source} by hand.";

    /// <summary>The Failed text of a merge whose source version couldn't be kept.</summary>
    public static string MergeKeepFailedText(string source) =>
        $"Can't keep the history of {source}. Nothing was merged.";

    /// <summary>The Refused/<see cref="ActionReason.ChangedOnDisk"/> text of a merge whose note changed while merging.</summary>
    public static string MergeChangedText(string name) => $"{name} changed on disk. Nothing was merged.";

    /// <summary>The Failed text of a merge that could not write the target.</summary>
    public static string MergeFailedText(string target) => $"Can't write {target}. Nothing was merged.";

    /// <summary>The merge question (both names through <see cref="DesktopText.OneLine"/>).</summary>
    public static string MergeQuestion(string source, string target, int count)
    {
        string from = DesktopText.OneLine(source);
        string into = DesktopText.OneLine(target);
        return $"Merge {from} into {into}? Its text is added to {into}, links in {NotesText(count)} are updated and {from} stays in its history.";
    }

    /// <summary>
    /// The text of <see cref="ActionReason.LinksChanged"/>: the links changed between the rename question and Confirm.
    /// </summary>
    public const string LinksChangedText = "The links changed since the question. Nothing was renamed.";

    /// <summary>The rename question when links in <paramref name="count"/> notes will change.</summary>
    public static string RenameQuestion(string oldName, string newName, int count) =>
        $"Rename {DesktopText.OneLine(oldName)} to {DesktopText.OneLine(newName)}? Links in {NotesText(count)} will be updated.";

    /// <summary><c>1 note</c> or <c>&lt;n&gt; notes</c>.</summary>
    public static string NotesText(int count) =>
        count == 1 ? "1 note" : $"{count.ToString(CultureInfo.InvariantCulture)} notes";

    /// <summary>The most note names <see cref="LinksLeftText"/> lists.</summary>
    public const int MaxLinksLeftNames = 3;

    /// <summary>How often a link update reads a note again when it changed on disk in between (tries in total).</summary>
    public const int LinkUpdateTries = 3;

    /// <summary>
    /// Test hook: runs before every save attempt of a link update in <see cref="RenameNote"/>, with the note's name
    /// (after the rename), after the note was read; job 1070: also before every save of
    /// <see cref="ChangeMeetingHeadings"/>.
    /// </summary>
    internal Action<string>? BeforeLinkSave { get; set; }

    /// <summary>Test hook: runs on the worker thread right before an action's checks and write.</summary>
    internal Action? BeforeWrite { get; set; }

    /// <summary>
    /// Test hook: runs in <see cref="BackUpNow"/> before each file is opened, with its path in the ZIP; a test changes
    /// the graph here.
    /// </summary>
    internal Action<string>? BeforeBackupRead { get; set; }

    /// <summary>Test hook: runs in <see cref="BackUpNow"/> when the ZIP is complete, before it gets its final name.</summary>
    internal Action? BeforeBackupMove { get; set; }

    /// <summary>
    /// Test hook: the limits and seams of <see cref="CheckBackup"/> and <see cref="RestoreGraph"/>; null is the app's own.
    /// </summary>
    internal GraphRestoreOptions? RestoreOptions { get; set; }

    /// <summary>Test hook: called in <see cref="NoteToday"/> after each read of today's note, before its save (the try number).</summary>
    internal Action<int>? BeforeNoteTodaySave { get; set; }

    /// <summary>Test hook: runs before every save attempt of <see cref="CaptureText"/>, after the inbox was read.</summary>
    internal Action? BeforeCaptureSave { get; set; }

    /// <summary>Test hook: runs before every save attempt of the done-log append after a completed todo.</summary>
    internal Action? BeforeDoneLogSave { get; set; }

    /// <summary>
    /// Test hook: runs before every save attempt of the inbox in a triage action (removing or snoozing the line),
    /// after the inbox was read.
    /// </summary>
    internal Action? BeforeTriageRemove { get; set; }

    /// <summary>Test hook: runs in <see cref="MarkSensitive"/> after the plain versions were sealed, before the note is.</summary>
    internal Action? AfterHistorySealed { get; set; }

    internal Action? AfterNoteSealed { get; set; }

    /// <summary>
    /// Test hook: runs in <see cref="ThinHistory"/> after the answer was stored, before the first version is removed.
    /// </summary>
    internal Action? BeforeHistoryThinning { get; set; }

    /// <summary>Test hook: gets the folder binding <see cref="ThinHistory"/> removes a plain note's versions through.</summary>
    internal Action<JournalDirectory>? BeforeNoteThinning { get; set; }

    /// <summary>
    /// Test hook: runs in <see cref="MergeNotes"/> right after the target was saved, before the source is read again
    /// and kept as a version, compared with the version read at merge start and checked for new subpages; a test
    /// edits the source or adds a subpage here to reach the SourceKept cases.
    /// </summary>
    internal Action? AfterMergeTargetSaved { get; set; }

    internal Action? BeforePlainHistoryCleanup { get; set; }

    /// <summary>
    /// Appends <paramref name="text"/> as one dated line (<c>- yyyy-MM-dd HH:mm &lt;text&gt;</c>, local time) to the
    /// <c>inbox</c> note through <see cref="Inbox.Capture(NoteStore, string, DateTime)"/>, creating the note when it
    /// is missing. The text is cleaned to one line first; empty or over <see cref="Inbox.MaxTextLength"/> characters
    /// is refused. Nothing is written either when the inbox is a sensitive note (no key-store call), would grow past
    /// <see cref="MaxNoteBytes"/>, keeps changing on disk or can't be read or written. The result's text is
    /// <see cref="CapturedText"/> when done.
    /// </summary>
    public Task<ActionResult> CaptureText(string text) => Run(() => CaptureTextNow(text));

    /// <summary>
    /// The command bar's <c>note</c> (job 282): appends <c>- HH:mm &lt;text&gt;</c> (local time) to the end of today's
    /// daily note, creating it first through <see cref="DailyNote.Ensure"/> (composed like <see cref="OpenDailyNote()"/>).
    /// The text is cleaned to one line (<see cref="Inbox.Clean"/>); empty or over <see cref="Inbox.MaxTextLength"/>
    /// characters is refused. A sensitive daily note is refused without a key-store call; a note that keeps changing on
    /// disk (<see cref="Inbox.MaxRetries"/> retries), would grow past <see cref="MaxNoteBytes"/> or can't be written is
    /// refused with nothing written. Done: <see cref="NoteAddedText"/> with the note's name in <see cref="ActionResult.Name"/>.
    /// </summary>
    public Task<ActionResult> NoteToday(string text) => Run(() => NoteTodayNow(text));

    /// <summary>
    /// Triage: creates the note <paramref name="title"/> as <c># &lt;Title&gt;\n\n&lt;text&gt;\n</c> through
    /// <see cref="NoteStore.CreateWithText"/>, then removes <paramref name="item"/>'s line from the inbox. Before the
    /// note is written the inbox must still hold the line (else <see cref="TriageLineGoneText"/>, nothing written). A bad
    /// or taken title gives the <see cref="CreateNote"/> texts and leaves the inbox as it is. When the note was created
    /// but the line can't be removed the result is <see cref="ActionKind.Failed"/>/<see cref="ActionReason.LineKept"/>.
    /// </summary>
    public Task<ActionResult> TriageToNote(InboxItem item, string title) => Run(() => TriageToNoteNow(item, title));

    /// <summary>
    /// Triage: adds the todo <paramref name="text"/> due <paramref name="due"/> (the <see cref="AddTodo"/> rules and
    /// texts), then removes the line, with the checks and results of <see cref="TriageToNote"/>.
    /// </summary>
    public Task<ActionResult> TriageToTodo(InboxItem item, string text, DateOnly due) =>
        Run(() => TriageToTodoNow(item, text, due));

    /// <summary>
    /// Triage: delegates the line. Adds the waiting-for todo <c>waiting: @[person] text</c>
    /// (<see cref="WaitingFor.Compose"/>) due on <paramref name="followUp"/> (the <see cref="AddTodo"/> rules and texts
    /// for the composed text; an empty text is <see cref="EmptyTodoText"/>), then removes the line, with the checks
    /// and results of <see cref="TriageToTodo"/>. A person <see cref="PersonParser.NormalizeTyped"/> refuses, or one that
    /// doesn't read back as the same mention (a <c>]</c>), is
    /// <see cref="TriagePersonText"/>; every refusal writes nothing and keeps the line.
    /// </summary>
    public Task<ActionResult> TriageDelegate(InboxItem item, string person, string text, DateOnly followUp) =>
        Run(() => TriageDelegateNow(item, person, text, followUp));

    /// <summary>
    /// Triage: appends <c>- &lt;text&gt;\n</c> (after a missing final newline) to the note <paramref name="name"/>,
    /// then removes the line, with the checks and results of <see cref="TriageToNote"/>. A plain note is written through
    /// <see cref="NoteStore.ReadForEdit"/> and <see cref="NoteStore.SaveIfUnchanged"/> (read again on a change on disk);
    /// a sensitive one only when <paramref name="unlocked"/> is that note as the <see cref="DesktopState.Session"/> holds
    /// it, re-sealed through the <see cref="SaveNote"/> sensitive path (no plain bytes are written). The inbox itself is
    /// refused with <see cref="TriageInboxTargetText"/>.
    /// </summary>
    public Task<ActionResult> TriageAppend(InboxItem item, string name, EditableNote? unlocked) =>
        Run(() => TriageAppendNow(item, name, unlocked));

    /// <summary>
    /// Triage: removes the first inbox line equal to <paramref name="item"/>'s line, only when the user
    /// <paramref name="confirmed"/> it (else <see cref="ActionReason.NotConfirmed"/>, nothing written).
    /// </summary>
    public Task<ActionResult> TriageDrop(InboxItem item, Confirmation? confirmed) =>
        Run(() => TriageDropNow(item, confirmed));

    /// <summary>
    /// Triage: rewrites <paramref name="item"/>'s line in place with the token <c>snooze:yyyy-MM-dd</c> for
    /// <paramref name="until"/>, which must be after today (the injected local clock; else
    /// <see cref="TriagePastDayText"/>, nothing written).
    /// </summary>
    public Task<ActionResult> TriageSnooze(InboxItem item, DateOnly until) => Run(() => TriageSnoozeNow(item, until));

    /// <summary>
    /// Marks <paramref name="todo"/> done, which removes the stored todo with the same id, text and due date
    /// through <see cref="TodoStore.Complete(TodoItem, DateOnly, out TodoItem?, out bool)"/> in one read and write,
    /// without a question (job 1077): <see cref="ActionResult.Undo"/> of the result takes it back through
    /// <see cref="UndoDone"/>. A recurring todo is added again in the same write; its due date comes back in
    /// <see cref="ActionResult.NextDue"/>. A todo that is no longer stored, or whose text or due date changed since it
    /// was shown, is refused as <see cref="ActionReason.Changed"/>.
    /// After a completion the line is appended to the done log (<see cref="DoneLog.Append(NoteStore, DateOnly, string, DateOnly?)"/>,
    /// today from the local clock, the todo's due date); when that fails the result is still Done, with
    /// <see cref="ActionReason.DoneLogLeft"/>.
    /// </summary>
    public Task<ActionResult> CompleteTodo(TodoItem todo) => Run(() => CompleteTodoNow(todo));

    /// <summary>
    /// Ticks the todo inside a note, without a question like <see cref="CompleteTodo"/>, through
    /// <see cref="NoteTodos.Complete(NoteStore, NoteTodo, NoteHistory?)"/>: only when the note's line is still the
    /// todo's line as indexed, its <c>GLATER</c> or <c>GNOW</c> becomes <c>GDONE</c> (every other byte kept, the
    /// previous bytes kept as a version). A changed line is refused as <see cref="ActionReason.Changed"/>, a gone note
    /// as <see cref="ActionReason.Missing"/>; nothing is written then. The result's text is the todo's text when done.
    /// The done log gets the line as for <see cref="CompleteTodo"/> (the note todo's due date, which may be null).
    /// </summary>
    public Task<ActionResult> CompleteNoteTodo(NoteTodo todo) => Run(() => CompleteNoteTodoNow(todo));

    /// <summary>
    /// Takes one Done back (job 1077). The todo is opened again first: a stored one through
    /// <see cref="TodoStore.Reopen"/> (which also removes the next todo the Done added, unless it changed:
    /// <see cref="ActionResult.NextTodoStayed"/>), a note todo through
    /// <see cref="NoteTodos.Reopen(NoteStore, NoteTodo, NoteHistory?)"/>. Then the line the Done added to the done log
    /// is removed (<see cref="DoneLog.RemoveLastLine(NoteStore, string)"/>); when it is no longer the last line or
    /// can't be removed the result is still Done, with <see cref="ActionResult.DoneLogLineStayed"/>. A todo that is not
    /// as the Done left it is refused (<see cref="ActionReason.Changed"/> or <see cref="ActionReason.Missing"/>) and
    /// nothing is written, the log neither. The result's text is the todo's text when done.
    /// </summary>
    public Task<ActionResult> UndoDone(DoneUndo undo) => Run(() => UndoDoneNow(undo));

    /// <summary>
    /// Ticks off a topic for the next 1:1 (job 253), only when the user <paramref name="confirmed"/> it, through
    /// <see cref="MeetingTopics.Complete(NoteStore, NoteTopic, NoteHistory?)"/>, by the rules of
    /// <see cref="CompleteNoteTodo"/>: only when the note's line is still the topic's line as indexed it becomes its
    /// done form (every other byte kept, the previous bytes kept as a version), then the state is refreshed. A changed
    /// line is refused as <see cref="ActionReason.Changed"/>, a gone note as <see cref="ActionReason.Missing"/>; nothing
    /// is written then. The result's text is the topic's text when done.
    /// </summary>
    public Task<ActionResult> CompleteTopic(NoteTopic topic, Confirmation? confirmed) =>
        Run(() => CompleteTopicNow(topic, confirmed));

    /// <summary>The Refused/<see cref="ActionReason.Invalid"/> text when a review date would move by no or too many months.</summary>
    public const string ReviewMonthsText = "Pick 3 months or 1 year.";

    /// <summary>
    /// Moves a note's review date (job 256) to today (the local clock) plus <paramref name="months"/>
    /// (<see cref="DateOnly.AddMonths"/>, 1 to 120) through
    /// <see cref="NoteReviews.Reschedule(NoteStore, NoteReview, DateOnly, NoteHistory?)"/>, by the rules of
    /// <see cref="CompleteNoteTodo"/>: only when the note's review line is still the one indexed its date changes (every
    /// other byte kept, the previous bytes kept as a version), then the state is refreshed. A changed line is refused as
    /// <see cref="ActionReason.Changed"/>, a gone note as <see cref="ActionReason.Missing"/>; nothing is written then.
    /// The result's text is the note's name when done.
    /// </summary>
    public Task<ActionResult> RescheduleReview(NoteReview review, int months) =>
        Run(() => RescheduleReviewNow(review, months));

    /// <summary>
    /// Removes a note's review line (job 256), only when the user <paramref name="confirmed"/> it, through
    /// <see cref="NoteReviews.Remove(NoteStore, NoteReview, NoteHistory?)"/>, by the rules of
    /// <see cref="RescheduleReview"/>.
    /// </summary>
    public Task<ActionResult> RemoveReview(NoteReview review, Confirmation? confirmed) =>
        Run(() => RemoveReviewNow(review, confirmed));

    /// <summary>
    /// Moves a board card (job 242) to <paramref name="column"/> through
    /// <see cref="BoardView.Move(NoteStore, BoardCard, string, NoteHistory?)"/>: only the card's
    /// <c>#status/&lt;column&gt;</c> token changes (or one is appended), every other byte is kept and the previous bytes
    /// are kept as a version. The current column is Done/<see cref="ActionReason.Unchanged"/> with nothing written; a
    /// column not on the card's board is Refused/<see cref="ActionReason.Invalid"/>; a changed token or line is
    /// Refused/<see cref="ActionReason.Changed"/>, a gone note Refused/<see cref="ActionReason.Missing"/>, a failed
    /// read or write Failed. The texts name the note through <see cref="DesktopText.OneLine"/>.
    /// </summary>
    public Task<ActionResult> MoveBoardCard(BoardCard card, string column) =>
        Run(() => MoveBoardCardNow(card, column));

    /// <summary>
    /// Job 1125: decides the open question <paramref name="prefix"/>-<paramref name="number"/> in the note as the
    /// decision page read it (<see cref="DecisionAnswer.Decide"/>): the option at <paramref name="option"/> (0-based), or
    /// <c>null</c> for <see cref="DecisionAnswer.NoLongerNeeded"/>. Changes only the question's paragraph and numbers no
    /// other marker; the previous bytes are kept as a version. When the file is not as the page read it, nothing is
    /// written (Refused/<see cref="ActionReason.Changed"/>); any other refusal is <see cref="ActionReason.Invalid"/>.
    /// Job 1136: it is refused too while Verdict has the question (<see cref="VerdictStanding.Blocks"/>).
    /// When done, the result holds the note as saved and its name as text.
    /// </summary>
    public Task<ActionResult> DecideQuestion(EditableNote opened, string prefix, int number, int? option, string reason) =>
        Run(() => AnswerNow(opened, prefix, number, DecisionAnswer.Decide(opened.Text, prefix, number, option, reason), true));

    /// <summary>
    /// Job 1125: adds an option to that open question (<see cref="DecisionAnswer.AddOption"/>; <paramref name="pros"/>
    /// and <paramref name="cons"/> one per line), with the same results as <see cref="DecideQuestion"/>.
    /// </summary>
    public Task<ActionResult> AddQuestionOption(
        EditableNote opened, string prefix, int number, string title, string pros, string cons, string reason) =>
        Run(() => AnswerNow(
            opened, prefix, number, DecisionAnswer.AddOption(opened.Text, prefix, number, title, pros, cons, reason), false));

    /// <summary>
    /// Job 1136 (docs/verdict.md): sends the open question <paramref name="prefix"/>-<paramref name="number"/> of the
    /// note as the page read it to the app Verdict, as one file in its intake folder
    /// (<see cref="VerdictIntake.SendToVerdict"/>). The note is read again first, and nothing is written when it changed,
    /// is gone, sealed, <c>#private</c> or under a private note, when the question is no longer open or doesn't fit
    /// Verdict's limits, or when Verdict already has it. Each refusal has its own fixed text. The note is never changed.
    /// </summary>
    public Task<ActionResult> SendQuestion(EditableNote opened, string prefix, int number) =>
        Run(() => SendQuestionNow(opened, prefix, number));

    /// <summary>
    /// Job 1138 (docs/verdict.md): works out what <paramref name="offer"/>, a decision of Verdict, would write and where,
    /// for the question the user confirms. Changes no note; only a decision that started in Verdict reserves its new
    /// number here, so the question can show it. The preview is <c>null</c> when it can't be written; the result's text
    /// then says why.
    /// </summary>
    public async Task<(ActionResult Result, VerdictPreview? Preview)> PrepareVerdictDecision(VerdictOffer offer)
    {
        VerdictPreview? preview = null;
        ActionResult result = await Run(() => PrepareVerdictNow(offer, out preview), refresh: false);
        return (result, result.Kind == ActionKind.Done ? preview : null);
    }

    /// <summary>
    /// Job 1138: writes exactly the paragraph of <paramref name="preview"/> into its note, only when the user
    /// <paramref name="confirmed"/> it, and records it in <c>verdict-decisions.json</c>. Writes nothing when the note, the
    /// file in Verdict's folder or the place in the note is not as it was shown. The note's previous bytes are kept as a
    /// version. The result's text is the note's name when done.
    /// </summary>
    public Task<ActionResult> TakeVerdictDecision(VerdictPreview preview, Confirmation? confirmed) =>
        Run(() => TakeVerdictNow(preview, confirmed));

    /// <summary>
    /// Job 1138: stops showing <paramref name="offer"/>, only in Context's own <c>verdict-decisions.json</c>; no note and
    /// nothing in Verdict changes. A later decision is offered again.
    /// </summary>
    public Task<ActionResult> DismissVerdictDecision(VerdictOffer offer) => Run(() => DismissVerdictNow(offer));

    /// <summary>
    /// Saves <paramref name="text"/> over the note <paramref name="opened"/> came from through
    /// <see cref="NoteStore.SaveIfUnchanged"/>, keeping its line endings and BOM. Writes nothing when the text is
    /// unchanged (<see cref="ActionReason.Unchanged"/>, done, no refresh), when the file changed on disk or is gone,
    /// or when the text is over <see cref="MaxNoteBytes"/>. The result's text is the note's name when done. An
    /// <paramref name="auto"/> save (the editor's pause after typing) keeps the previous bytes as a version only when
    /// the note has none or its newest is at least <see cref="AutoVersionGap"/> old on the history clock; every other
    /// check is the same.
    /// </summary>
    public Task<ActionResult> SaveNote(EditableNote opened, string text, bool auto = false) =>
        Run(() => SaveNoteNow(opened, text, auto));

    /// <summary>
    /// Restores the note <paramref name="name"/> to its kept version <paramref name="id"/>, only when the user
    /// <paramref name="confirmed"/> it: reads the version (<see cref="DesktopState.ReadVersionText"/>, one
    /// <see cref="IKeyStore.Agree"/> for a sealed one) and saves its text over <paramref name="opened"/> through the
    /// same path as <see cref="SaveNote"/>, so the current text is kept as a version first. A version that can't be
    /// read is <see cref="VersionUnreadableText"/>; without a confirmation nothing is read or written.
    /// </summary>
    public Task<ActionResult> RestoreVersion(string name, string id, EditableNote opened, Confirmation? confirmed) =>
        Run(() => RestoreVersionNow(name, id, opened, confirmed));

    /// <summary>
    /// Protects the kept version <paramref name="id"/> of <paramref name="note"/> from the history's limits, with an
    /// optional <paramref name="versionName"/> for a plain note (<see cref="NoteHistory.ProtectVersion"/>). A sensitive
    /// note must be open (<see cref="UnlockFirstText"/>); its key is not used. The result's text is the whole line to
    /// show; only the version's file name changes, never the note.
    /// </summary>
    public Task<ActionResult> ProtectVersion(NoteReference note, string id, string? versionName) =>
        Run(() => ChangeProtectionNow(note, id, true, versionName));

    /// <summary>
    /// Takes the protection and the name off the kept version <paramref name="id"/> of <paramref name="note"/>, like
    /// <see cref="ProtectVersion"/>. It deletes nothing: the next kept version applies the limits again.
    /// </summary>
    public Task<ActionResult> UnprotectVersion(NoteReference note, string id) =>
        Run(() => ChangeProtectionNow(note, id, false, null));

    /// <summary>
    /// Job 970: saves <paramref name="cleaned"/>, the open note's text without the old escapes it doesn't need, over
    /// <paramref name="opened"/>, only when the user <paramref name="confirmed"/> the preview
    /// (<see cref="ActionReason.NotConfirmed"/>), the note's text is still <paramref name="previewed"/>
    /// (<see cref="ActionReason.Changed"/>, <see cref="EscapesChangedText"/>) and <paramref name="cleaned"/> only removes
    /// backslashes in front of punctuation (<see cref="OldEscapes.IsEscapeRemoval"/>, else
    /// <see cref="ActionReason.Invalid"/>, <see cref="EscapesInvalidText"/>). A refusal writes nothing. The save goes
    /// through the same path as <see cref="SaveNote"/> (not automatic), so the old text is kept as a version first and
    /// line endings and BOM stay.
    /// </summary>
    public Task<ActionResult> CleanOldEscapes(EditableNote opened, string previewed, string cleaned, Confirmation? confirmed) =>
        Run(() => CleanOldEscapesNow(opened, previewed, cleaned, confirmed));

    /// <summary>
    /// Adds a todo due <paramref name="due"/> (recurring when <paramref name="repeat"/> is set) through
    /// <see cref="TodoStore.Add"/>. Blank text is refused with
    /// <see cref="EmptyTodoText"/> and text over <see cref="MaxTodoLength"/> characters is refused; both
    /// write nothing. The result's text is the todo's text when done.
    /// </summary>
    public Task<ActionResult> AddTodo(string text, DateOnly due, TodoRepeat? repeat = null, TimeOnly? time = null) =>
        Run(() => AddTodoNow(text, due, repeat, time));

    /// <summary>
    /// Adds a todo due on <paramref name="appointment"/>'s date and tied to it (<see cref="MeetingLink.For"/>, job 287)
    /// with the <see cref="AddTodo"/> text rules. An appointment without a usable Uid is refused with
    /// <see cref="NoMeetingTodosText"/>; nothing is written then. The result's text is the todo's text when done.
    /// </summary>
    public Task<ActionResult> AddMeetingTodo(Appointment appointment, string text) =>
        Run(() => AddMeetingTodoNow(appointment, text));

    /// <summary>
    /// Ties the open todo <paramref name="id"/> to <paramref name="appointment"/> (<see cref="TodoStore.Tie"/>, job 287):
    /// its due becomes the appointment's date, which is the result's <see cref="ActionResult.NextDue"/>. A todo that went
    /// away or was done is <see cref="MeetingTodosChangedText"/>, an appointment without a usable Uid
    /// <see cref="NoMeetingTodosText"/>; neither writes anything.
    /// </summary>
    public Task<ActionResult> TieTodo(Guid id, Appointment appointment) => Run(() => TieTodoNow(id, appointment));

    /// <summary>
    /// Marks the open <paramref name="todo"/> active or not (<see cref="TodoStore.SetActive"/>, job 657). A todo that
    /// went away or was done is <see cref="TodoChangedText"/> and writes nothing; an unreadable file is
    /// <see cref="TodosUnreadableText"/>, a failed or locked write <see cref="TodosWriteFailedText"/>.
    /// </summary>
    public Task<ActionResult> SetTodoActive(TodoItem todo, bool active) =>
        Run(() => ChangeTodoNow(() => todos.SetActive(todo.Id, active)));

    /// <summary>
    /// Sets the priority of the open <paramref name="todo"/> (<c>null</c>: normal; <see cref="TodoStore.SetPriority"/>,
    /// job 657), with the results of <see cref="SetTodoActive"/>.
    /// </summary>
    public Task<ActionResult> SetTodoPriority(TodoItem todo, TodoPriority? priority) =>
        Run(() => ChangeTodoNow(() => todos.SetPriority(todo.Id, priority)));

    /// <summary>
    /// Saves a new text and due date of the open todo <paramref name="shown"/>
    /// (<see cref="TodoStore.SetTextAndDue"/>, job 1089). A <paramref name="text"/> equal to the shown one is kept as it
    /// is; a changed one is trimmed and refused when empty (<see cref="EmptyTodoText"/>) or over
    /// <see cref="MaxTodoLength"/> characters (<see cref="TodoTooLongText"/>). A todo that was edited, ticked, tied or
    /// removed since it was shown is <see cref="TodoEditChangedText"/>; an unreadable file and a failed or locked write
    /// are as for <see cref="SetTodoActive"/>. Nothing is written unless it is done.
    /// </summary>
    public Task<ActionResult> EditTodo(TodoItem shown, string text, DateOnly due) => Run(() => EditTodoNow(shown, text, due));

    /// <summary>
    /// Creates the note <paramref name="title"/> through <see cref="NoteStore.Create"/>. An invalid title is refused
    /// with the <see cref="NoteStore.ValidateTitle"/> text, an existing note with <see cref="ExistsText"/>. The result's
    /// text is the new note's name when done. Job 584: the new note is added to <c>outline-notes.json</c>
    /// (<see cref="SetOutline"/>), best-effort: a failed flag write leaves it a prose note.
    /// </summary>
    public Task<ActionResult> CreateNote(string title) => Run(() => FlagCreated(CreateNoteNow(title)));

    /// <summary>
    /// Creates the top-level note <paramref name="title"/> from the template <paramref name="template"/>
    /// (<see cref="NoteTemplates.Prepare"/>, filled from the injected local clock) through
    /// <see cref="NoteStore.CreateWithText"/>. The <see cref="CreateNote"/> texts for a bad or taken title (the template
    /// is then not read), else <see cref="TemplateMissingText"/>, <see cref="TemplateUnreadableText"/>,
    /// <see cref="TemplateTooBigText"/> or <see cref="TemplatesSensitiveText"/>; none of them writes anything and none
    /// calls the key store. The result's text is the new note's name when done.
    /// </summary>
    public Task<ActionResult> CreateNoteFromTemplate(string title, string template) =>
        Run(() => CreateNoteFromTemplateNow(title, template));

    /// <summary>
    /// Renames the note <paramref name="name"/> to <paramref name="newTitle"/> through <see cref="NoteStore.Rename"/>
    /// (the file is moved, its bytes are kept) and then rewrites the <c>[[links]]</c> to it and its subpages in the
    /// plain notes (<see cref="LinkRenamePlan"/>, <see cref="NoteLinkRewriter"/>). The same name gives
    /// <see cref="ActionReason.Unchanged"/> (done, nothing written, no refresh). When a rewritten link would not read
    /// back, Refused/<see cref="ActionReason.Invalid"/> <see cref="LinksInvalidText"/>; when links in other notes would
    /// change and <paramref name="confirmed"/> is null, Refused/<see cref="ActionReason.NotConfirmed"/>; when
    /// <paramref name="confirmed"/> and <paramref name="shown"/> (the notes the question counted) are both given and
    /// the notes whose links would change now are another set (ordinal), Refused/<see cref="ActionReason.LinksChanged"/>
    /// <see cref="LinksChangedText"/> with those notes in <see cref="ActionResult.LinkNotes"/> (job 947); all three
    /// write nothing. Without <paramref name="shown"/> no set is checked. Otherwise the note is renamed first (a refused
    /// or failed rename touches no other note), then every affected note is read, rewritten and saved through
    /// <see cref="NoteStore.SaveIfUnchanged"/> with the history (its previous bytes kept as a version), up to <see cref="LinkUpdateTries"/> tries when it changed on disk. Done
    /// texts: <see cref="RenamedText"/>, <see cref="RenamedLinksText"/>, or <see cref="ActionReason.LinksLeft"/> with
    /// <see cref="LinksLeftText"/>. The result's <see cref="ActionResult.Name"/> is the new full name when done.
    /// Job 353: a first line <c># &lt;old name&gt;</c> (<see cref="NoteTitleLine.Rewrite"/>) is rewritten to the new
    /// name, a plain note in the same history save as its own links (never counted as a link update), a sensitive one
    /// in memory before it is sealed.
    /// </summary>
    public Task<ActionResult> RenameNote(
        NoteReference name, string newTitle, Confirmation? confirmed, IReadOnlyCollection<string>? shown = null) =>
        Run(() => RenameNoteNow(name, newTitle, confirmed, shown));

    /// <summary>
    /// Merges the plain note <paramref name="source"/> into the plain note <paramref name="target"/> (job 268): the
    /// target's text, with its trailing line breaks removed, then a blank line and the source's text (its byte order
    /// mark dropped), both with their links to the source rewritten to the target, is saved through
    /// <see cref="NoteStore.SaveIfUnchanged(EditableNote, string, out EditableNote?, NoteHistory?)"/> with the history
    /// (the target's CRLF and BOM kept, a target version kept). The source's current bytes are kept as a version first
    /// (<see cref="NoteHistory.Keep"/>); after the save the source is removed with its history and attachments left in
    /// place, and the links to it in the other plain notes are rewritten like <see cref="RenameNote"/>'s. Refused with
    /// nothing written: no confirmation, either note gone (<see cref="MergeMissingText"/>), the same note, either note
    /// sensitive (<see cref="MergeSensitiveText"/>, no key-store call), a source with subpages, a source that links an
    /// attachment while the notes are in different folders, a failed link round trip, a merged text over
    /// <see cref="NoteStore.MaxEditBytes"/>. Done texts: <see cref="MergedText"/>, <see cref="MergedLinksText"/>, or
    /// <see cref="ActionReason.LinksLeft"/> with <see cref="MergeLinksLeftText"/>. After the target was saved the
    /// source is read again and kept as a version once more; the source then stays on disk and the result is Failed
    /// with <see cref="ActionReason.SourceKept"/> in three cases: it can't be read or kept
    /// (<see cref="MergeSourceKeptText"/>), its bytes differ from the version read at merge start
    /// (<see cref="MergeSourceChangedText"/>, its newer text kept in the history), or it has a subpage now
    /// (<see cref="MergeSourceSubpageText"/>). The target is never rolled back, and nothing is deleted, no link is
    /// rewritten and the recent, pinned, outline and collapsed lists keep the source.
    /// The result's <see cref="ActionResult.Name"/> is the target's full name when done or source kept.
    /// </summary>
    public Task<ActionResult> MergeNotes(string target, string source, Confirmation? confirmed) =>
        Run(() => MergeNotesNow(target, source, confirmed));

    /// <summary>
    /// Creates the subpage <paramref name="title"/> of the note <paramref name="parent"/> through
    /// <see cref="NoteStore.CreateChild"/>, with the <see cref="CreateNote"/> texts. The result's text is the new
    /// note's full name when done. Job 584: the new note is an outline note, as with <see cref="CreateNote"/>.
    /// </summary>
    public Task<ActionResult> CreateSubpage(NoteReference parent, string title) =>
        Run(() => FlagCreated(CreateSubpageNow(parent, title)));

    /// <summary>
    /// Creates the note <paramref name="title"/> under the appointment page <c>Meetings/&lt;title part&gt;</c> of
    /// <paramref name="appointment"/> (job 397), the parent of its dated meeting notes. The title is checked first with
    /// the <see cref="CreateSubpage"/> rules (the <see cref="NoteStore.ValidateTitle"/> text; with a title part of at most
    /// <see cref="MeetingNote.MaxTitlePart"/> the full name stays under <see cref="NoteStore.MaxNameLength"/>, which
    /// <see cref="CreateSubpage"/>'s code still checks); a sensitive top-level <c>Meetings</c> is
    /// Refused/<see cref="ActionReason.Locked"/> with <see cref="NoSubpagesText"/>; none of these writes anything or
    /// asks for a key. Otherwise the missing <c>Meetings</c> and <c>Meetings/&lt;part&gt;</c> are created through
    /// <see cref="MeetingNote.EnsurePage"/> and the note through <see cref="CreateSubpage"/>'s code, with its texts (a
    /// sibling with that title, in any case, is Refused/<see cref="ActionReason.Exists"/>). A failed write is Failed
    /// with <see cref="CreateFailedText"/>; parents made before it stay. The result's text is the full name when done.
    /// </summary>
    public Task<ActionResult> CreateAppointmentNote(Appointment appointment, string title) =>
        Run(() => CreateAppointmentNoteNow(appointment, title));

    /// <summary>
    /// Creates the note a clicked <c>[[link]]</c> to a missing note names. The name is the note part of
    /// <paramref name="target"/> (<see cref="NoteLinkParser.Split"/>, so a heading is dropped), trimmed, with one
    /// trailing <c>.md</c> removed (ignoring case), split at <c>/</c> with each segment trimmed (and normalized like
    /// <see cref="NoteStore.NormalizeTitle"/>). Every segment must pass <see cref="NoteStore.ValidateStoredTitle"/>, every
    /// segment that names no note yet <see cref="NoteStore.ValidateTitle"/>, and the full name be at most
    /// <see cref="NoteStore.MaxNameLength"/> characters, else Refused/<see cref="ActionReason.Invalid"/> with that text;
    /// a top-level <c>calendar</c> parent is Refused/<see cref="ActionReason.Invalid"/> and a sensitive
    /// top-level parent Refused/<see cref="ActionReason.Locked"/>, both with <see cref="NoSubpagesText"/>. None of these
    /// writes anything or asks for a key. Otherwise each missing parent (<c># &lt;title&gt;\n</c>) and then the note
    /// (<c># &lt;title&gt;\n</c>) is created through <see cref="NoteStore.Create"/> and
    /// <see cref="NoteStore.CreateChild"/>; an existing parent is reused (exact case first, then ignoring case, its own
    /// spelling kept). A note that already exists is Done/<see cref="ActionReason.Unchanged"/> with its name and nothing
    /// written. A failed write is Failed with <see cref="CreateFailedText"/>; parents created before it stay. The
    /// result's text is the note's full name when done. Job 584: the note it creates (not its new parents, not an
    /// existing note) is an outline note, as with <see cref="CreateNote"/>. Job 1170: with <paramref name="whole"/> the
    /// name is the whole target, <c>#</c> included (<c>C# notes</c>), by the same rules.
    /// </summary>
    public Task<ActionResult> CreateLinkedNote(string target, bool whole = false) =>
        Run(() => FlagCreated(CreateLinkedNoteNow(target, whole)));

    /// <summary>
    /// What a clicked <c>[[link]]</c> with a <c>#</c> to a missing note can do (job 1170), by the rules of
    /// <see cref="CreateLinkedNote"/>: the note that exists by now (the whole target first, then the part before the first
    /// <c>#</c> with its heading), else the full names the two would create, each only when it is allowed, else
    /// <see cref="NoNoteCreatedText"/> with the refusal of the part before the <c>#</c>. Reads only: it writes nothing,
    /// asks for no key and is never Busy.
    /// </summary>
    public Task<LinkedNoteCheck> CheckLinkedNote(string target) => Task.Run(() =>
    {
        try
        {
            (ActionResult? wholeAnswer, _, string wholeName) = PlanLinkedNote(target, whole: true);
            if (wholeAnswer is { Kind: ActionKind.Done })
            {
                return new LinkedNoteCheck(new NoteLinkTarget(wholeAnswer.Text, null), null, null, null);
            }

            (ActionResult? partAnswer, _, string partName) = PlanLinkedNote(target, whole: false);
            if (partAnswer is { Kind: ActionKind.Done })
            {
                return new LinkedNoteCheck(
                    new NoteLinkTarget(partAnswer.Text, NoteLinkParser.Split(target).Heading), null, null, null);
            }

            return new LinkedNoteCheck(
                null,
                wholeAnswer is null ? wholeName : null,
                partAnswer is null ? partName : null,
                wholeAnswer is not null && partAnswer is not null ? $"{NoNoteCreatedText} {partAnswer.Text}" : null);
        }
        catch (Exception)
        {
            return new LinkedNoteCheck(null, null, null, CreateFailedText);
        }
    });

    /// <summary>
    /// Opens the page of the person <paramref name="name"/> (<c>Anna Schmidt</c> or <c>@[Anna Schmidt]</c>, normalized
    /// like a mention by <see cref="PersonParser.NormalizeTyped"/>): the note <c>people/&lt;Name&gt;</c>. A missing
    /// top-level <c>people</c> note is created through <see cref="NoteStore.Create"/> (an existing one is reused, in any
    /// case), and a missing person page through <see cref="NoteStore.CreateChild"/>; an existing page is reused, so a
    /// second call writes nothing (<see cref="ActionReason.Unchanged"/>, done, no refresh). An invalid name, or a
    /// sensitive top-level <c>people</c> note, is refused with <see cref="PersonRefusedText"/> and nothing written; no
    /// key is asked for. The name is resolved through the person pages' aliases (<see cref="PersonAliases.Load"/>): a
    /// person's full name or the alias of one person opens that person's page and creates no other; an alias of more than
    /// one person is refused (<see cref="ActionReason.Ambiguous"/>) with <see cref="PersonAliases.AmbiguousText"/> and
    /// nothing written. A new page is <c># &lt;Name&gt;\n</c> plus, when the type <c>person</c>
    /// (<see cref="PageTypes.Load"/>) has attributes, a blank line and one <c>&lt;attr&gt;::</c> line per attribute;
    /// an existing page is never changed. The result's text is the person page's full name when done.
    /// </summary>
    public Task<ActionResult> OpenPerson(string name) => Run(() => OpenPersonNow(name));

    /// <summary>
    /// Opens the page of work item <paramref name="item"/> (job 280): the note <c>items/&lt;n&gt;</c>, created with
    /// <see cref="WorkItems.EnsurePage"/> (a missing top-level <c>items</c> as <c># items\n</c>, the page as
    /// <c># &lt;n&gt;\n</c>) like <see cref="OpenPerson"/>; an existing page is reused
    /// (<see cref="ActionReason.Unchanged"/>, no refresh). A sensitive top-level <c>items</c> is refused
    /// (<see cref="ActionReason.Locked"/>, <see cref="ItemSensitiveText"/>) with nothing written and no key asked for.
    /// The result's text is the page's full name when done.
    /// </summary>
    public Task<ActionResult> OpenItem(int item) => Run(() => OpenItemNow(item));

    /// <summary>
    /// Opens the page of work item <paramref name="item"/> asked for by <c>context item &lt;n&gt; --open</c> (job 280,
    /// <see cref="OpenRequestWatcher"/>): <see cref="OpenItem"/>'s write, then the page is offered through
    /// <see cref="DesktopState.OfferItemPage"/>, which <c>Main</c> opens with the unsaved-changes ask. While another
    /// action runs (Busy) an existing page is still offered, since the command line made it before asking.
    /// </summary>
    public async Task<ActionResult> OpenRequestedItem(int item)
    {
        ActionResult result = await Run(() =>
        {
            ActionResult opened = OpenItemNow(item);
            if (opened.Kind == ActionKind.Done)
            {
                state.OfferItemPage(opened.Text);
            }

            return opened;
        });
        if (result.Kind == ActionKind.Refused && result.Reason == ActionReason.Busy
            && notes.TryFind(WorkItems.PageNote(item), out NoteInfo? page) && page is not null)
        {
            state.OfferItemPage(page.Name);
        }

        if (result.Reason is ActionReason.Unchanged or ActionReason.Busy)
        {
            try
            {
                await state.Refresh();
            }
            catch (Exception)
            {
                // The offer stays; the watcher or the next tick shows it.
            }
        }

        return result;
    }

    /// <summary>
    /// Adds a repository folder (job 280) to <c>"repositories"</c> in <c>settings.json</c>, every other property kept.
    /// The typed text is trimmed and checked by <see cref="Repositories.CheckAdd"/>: blank, too long, relative, missing,
    /// already listed (ignoring case) or a 21st folder are refused with fixed texts and nothing written; an unreadable
    /// file is Failed with <see cref="RepositoryUnreadableText"/> and never overwritten. Done:
    /// <see cref="RepositoryAddedText"/>.
    /// </summary>
    public Task<ActionResult> AddRepository(string folder) => Run(() => AddRepositoryNow(folder));

    /// <summary>
    /// Removes the repository folder <paramref name="folder"/> (ordinal match) from <c>settings.json</c>; one no longer
    /// listed is Refused/<see cref="ActionReason.Missing"/>. Done: <see cref="RepositoryRemovedText"/>.
    /// </summary>
    public Task<ActionResult> RemoveRepository(string folder) => Run(() => RemoveRepositoryNow(folder));

    /// <summary>
    /// Adds the habit <paramref name="name"/> to the graph's <c>habits.json</c> (job 1182,
    /// <see cref="HabitStore.AddHabit"/>); every refusal is its fixed text and writes nothing. Done:
    /// <see cref="HabitAddedText"/>.
    /// </summary>
    public Task<ActionResult> AddHabit(string name) =>
        Run(() => HabitNow(store => store.AddHabit(name, out _), () => HabitAddedText(name.Trim())));

    /// <summary>
    /// Renames the active habit <paramref name="id"/>; its earlier ticks stay under the same id. Done:
    /// <see cref="HabitRenamedText"/>; the same name is Done/<see cref="ActionReason.Unchanged"/>.
    /// </summary>
    public Task<ActionResult> RenameHabit(string id, string name) =>
        Run(() => HabitNow(store => store.RenameHabit(id, name), () => HabitRenamedText(name.Trim())));

    /// <summary>
    /// Removes the active habit <paramref name="id"/> from every daily note's widget; its ticks stay in
    /// <c>habits.json</c>. Needs <paramref name="confirmed"/>. Done: <see cref="HabitRemovedText"/>.
    /// </summary>
    public Task<ActionResult> RemoveHabit(string id, Confirmation? confirmed)
    {
        if (confirmed is null)
        {
            return Task.FromResult(Refused(ActionReason.NotConfirmed, NotConfirmedText));
        }

        return Run(() =>
        {
            string name = string.Empty;
            return HabitNow(
                store =>
                {
                    name = store.Read().Habits.FirstOrDefault(h => h.Id == id)?.Name ?? string.Empty;
                    return store.RemoveHabit(id);
                },
                () => HabitRemovedText(name));
        });
    }

    /// <summary>
    /// Ticks (<paramref name="ticked"/>) or unticks the active habit <paramref name="id"/> on <paramref name="day"/> in
    /// <c>habits.json</c>; only that day's entry for that habit changes, and never a note. Done:
    /// <see cref="HabitTickSavedText"/>; a tick that is already so is Done/<see cref="ActionReason.Unchanged"/>.
    /// </summary>
    public Task<ActionResult> SetHabitTick(DateOnly day, string id, bool ticked) =>
        Run(() => HabitNow(store => store.SetTick(day, id, ticked), () => HabitTickSavedText));

    /// <summary>
    /// Registers the graph <paramref name="name"/> at <paramref name="path"/> in <c>graphs.json</c> (job 666,
    /// <see cref="GraphRegistry.Register"/>): every refusal is its fixed text. Done: <see cref="GraphAddedText"/>. No
    /// refresh: Settings reloads its own section.
    /// </summary>
    public Task<ActionResult> RegisterGraph(string name, string path) =>
        Run(() => RegisterNow(name, path, GraphAddedText(name)), refresh: false);

    /// <summary>
    /// Removes the registered graph <paramref name="name"/> from <c>graphs.json</c> (job 666); its folder is not touched.
    /// Refused for the open graph (<see cref="GraphOpenText"/>), the saved one, <c>default</c> and an unknown name.
    /// Done: <see cref="GraphRemovedText"/>. No refresh.
    /// </summary>
    public Task<ActionResult> UnregisterGraph(string name) => Run(
        () => string.Equals(name, state.ActiveGraph, StringComparison.OrdinalIgnoreCase)
            ? Refused(ActionReason.Invalid, GraphOpenText)
            : GraphChangeNow(GraphsOrNull()?.Unregister(name), GraphRemovedText(name)),
        refresh: false);

    /// <summary>
    /// Saves <paramref name="name"/> as the graph the next start opens (job 666); the page then closes the window. Done:
    /// <see cref="GraphSwitchText"/>. No refresh.
    /// </summary>
    public Task<ActionResult> SwitchGraph(string name) =>
        Run(() => GraphChangeNow(GraphsOrNull()?.SaveChoice(name), GraphSwitchText(name)), refresh: false);

    /// <summary>
    /// Activates Context Pro (job 367): the key is trimmed, verified against this build's table and revocations, written
    /// to the licence store and then to <c>activation.json</c>. Refused with nothing stored: empty
    /// (<see cref="DesktopText.ProEmptyKeyText"/>), a key that does not verify (<see cref="DesktopText.ProKeyRefusedText"/>
    /// with the fixed reason), an OS without a store and the store's own refusal (the shared <c>dotnet</c> host). A
    /// failed file write removes the stored key again. The key never appears in a result. No refresh: Settings reloads
    /// its own line.
    /// </summary>
    public Task<ActionResult> ActivatePro(string key) => Run(() => ActivateProNow(key), refresh: false);

    /// <summary>
    /// Removes the Context Pro licence (job 367): the stored key, then (job 634) the old licence item when the state
    /// has one, so the next start's <see cref="MovePro"/> does not bring it back (a failure there is ignored and does
    /// not change the text), then <c>activation.json</c>. Needs a <see cref="Confirmation"/>. No refresh.
    /// </summary>
    public Task<ActionResult> RemovePro(Confirmation? confirmation) => Run(() => RemoveProNow(confirmation), refresh: false);

    /// <summary>
    /// The one-time move of the licence key from the old licence item to the Context Pro item (job 634), called only by
    /// <c>Program.cs</c> at start, before the todo marker conversion: <see cref="LicenceMove.Run"/> from
    /// <see cref="DesktopState.OldLicenceStore"/> into the gate's store, then <see cref="Pro.Forget"/> when a write may
    /// have happened. Done when the key moved, Done/<see cref="ActionReason.Unchanged"/> when there was nothing to move
    /// (no old store, an unsupported store, an empty old item, a key already in place),
    /// Failed/<see cref="ActionReason.WriteFailed"/> when the move failed or was refused (the old item is kept). No
    /// text, no status line. Never refreshes or throws.
    /// </summary>
    public Task<ActionResult> MovePro() => Run(MoveProNow, refresh: false);

    /// <summary>The name of today's daily note (<see cref="DailyNote.NameFor"/>), by the injected local clock.</summary>
    public string DailyNoteName() => DailyNoteName(DateOnly.FromDateTime(localNow()));

    /// <summary>The name of <paramref name="day"/>'s daily note (<see cref="DailyNote.NameFor"/>).</summary>
    public string DailyNoteName(DateOnly day) => DailyNote.NameFor(day);

    /// <summary>
    /// Makes sure the meeting note for <paramref name="appointment"/> (<see cref="MeetingNote.NameFor"/>) exists
    /// through <see cref="MeetingNote.Ensure"/>: a missing one is created with the appointment's title, time, location
    /// and attendees, then the state is refreshed. An existing plain or sensitive note is left as it is
    /// (<see cref="ActionReason.Unchanged"/>, done, nothing read or written, no key-store call, no refresh). The
    /// result's text is the note's name when done, else <see cref="MeetingNote.WriteFailedText"/>.
    /// </summary>
    public Task<ActionResult> OpenMeetingNote(Appointment appointment) => Run(() => OpenMeetingNoteNow(appointment));

    /// <summary>
    /// The appointment <c>/meeting</c> picks (job 381): <see cref="MeetingNote.Select"/> on the injected local clock, so
    /// a blank argument is the current or next appointment; <c>null</c> with the CLI's error text otherwise.
    /// </summary>
    public Appointment? SelectMeeting(IReadOnlyList<Appointment> appointments, string argument, out string? error) =>
        MeetingNote.Select(appointments, argument, localNow(), out error);

    /// <summary>
    /// Makes sure today's daily note (<see cref="DailyNoteName"/>, the day from the injected local clock) exists
    /// through <see cref="DailyNote.Ensure"/>: a missing one is created with the day's appointments (calendar files
    /// and the feed) and the due todos, then the state is refreshed. An existing plain or sensitive note is left as
    /// it is (<see cref="ActionReason.Unchanged"/>, done, nothing read or written, no key-store call, no refresh). The
    /// result's text is the note's name when done, else <see cref="DailyNoteFailedText"/>.
    /// </summary>
    public Task<ActionResult> OpenDailyNote() => OpenDailyNote(DateOnly.FromDateTime(localNow()));

    /// <summary>
    /// Like <see cref="OpenDailyNote()"/> for <paramref name="day"/> (a day picked in the top bar): makes sure its
    /// daily note (<see cref="DailyNoteName(DateOnly)"/>) exists, composed with <see cref="DailyNote.Compose"/> for that
    /// day; an existing note is left as it is (<see cref="ActionReason.Unchanged"/>). Same texts and refresh rules.
    /// </summary>
    public Task<ActionResult> OpenDailyNote(DateOnly day) => Run(() => OpenDailyNoteNow(day));

    /// <summary>
    /// Today's note at start, called only by <c>Program.cs</c> (once, after <see cref="AutoReminders"/> and before the
    /// first automatic writes): makes sure today's daily note exists like <see cref="OpenDailyNote()"/> (the day from
    /// the injected local clock; an existing plain or sensitive note is left as it is, no key-store call) and then
    /// offers it through <see cref="DesktopState.OfferStartNote"/>, for <c>Main</c> to open while nothing else is
    /// shown. A failed or refused write offers nothing. The first start of a new release (<see cref="Changelog"/>) also
    /// writes its changelog notes, after today's note and whether or not that worked, and offers the newest of them
    /// instead (<see cref="DesktopState.OfferChangelogNote"/>); the result is still today's note's. The state is
    /// refreshed after the offer, so <c>Main</c> sees it also when nothing was written. Never throws and never asks
    /// anything.
    /// </summary>
    public async Task<ActionResult> AutoOpenToday()
    {
        bool changelogOffered = false;
        ActionResult result = await Run(() =>
        {
            ActionResult daily = OpenDailyNoteNow(DateOnly.FromDateTime(localNow()));
            if (WriteChangelogNotes() is { } changelog)
            {
                state.OfferChangelogNote(changelog);
                changelogOffered = true;
            }
            else if (daily.Kind == ActionKind.Done)
            {
                state.OfferStartNote(daily.Text);
            }

            if (daily.TemplateProblem is { } problem)
            {
                // Job 1181: Program.cs drops the result, so Main shows the problem with the start note.
                state.OfferStartProblem(problem);
            }

            return daily;
        });

        // Run refreshed only when today's note was created.
        bool refreshed = result.Kind == ActionKind.Done && result.Reason != ActionReason.Unchanged;
        if (!refreshed && (result.Kind == ActionKind.Done || changelogOffered))
        {
            try
            {
                await state.Refresh();
            }
            catch (Exception)
            {
                // The offer stays; the watcher or the next tick shows it.
            }
        }

        return result;
    }

    /// <summary>
    /// The On this day banner at start (job 1005), called only by <c>Program.cs</c> (once, after
    /// <see cref="AutoOpenToday"/> and before the first automatic writes). Reads <c>settings.json</c>'s
    /// <c>onThisDay</c> and today's matches (<see cref="OnThisDay.Find(NoteStore, DateOnly)"/>, the day from the
    /// injected local clock). With <see cref="OnThisDayBannerChoice.Daily"/>, matches and no <c>lastShown</c> of today, it
    /// writes <c>lastShown</c> = today (<see cref="SettingsStore.MarkOnThisDayShown"/>) and offers the banner through
    /// <see cref="DesktopState.OfferOnThisDay"/>; a failed write still offers (Failed/<see cref="ActionReason.WriteFailed"/>).
    /// With <see cref="OnThisDayBannerChoice.Always"/> and matches it offers and writes nothing. Off, no matches, a banner
    /// already shown today or a broken <c>settings.json</c> (Failed/<see cref="ActionReason.Unreadable"/>) offer and
    /// write nothing. The state is refreshed after an offer, so <c>Main</c> sees it. Never writes a note, never throws
    /// and never asks anything; no text.
    /// </summary>
    public async Task<ActionResult> AutoOnThisDay()
    {
        bool offered = false;
        ActionResult result = await Run(
            () =>
            {
                ActionResult now = AutoOnThisDayNow(out bool offer);
                if (offer)
                {
                    state.OfferOnThisDay();
                    offered = true;
                }

                return now;
            },
            refresh: false);
        if (offered)
        {
            try
            {
                await state.Refresh();
            }
            catch (Exception)
            {
                // The offer stays; the watcher or the next tick shows it.
            }
        }

        return result;
    }

    private ActionResult AutoOnThisDayNow(out bool offer)
    {
        offer = false;
        OnThisDaySetting setting;
        try
        {
            setting = settings.ReadOnThisDay();
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return Failed(ActionReason.Unreadable, string.Empty);
        }

        DateOnly today = DateOnly.FromDateTime(localNow());
        if (setting.Banner == OnThisDayBannerChoice.Off
            || (setting.Banner == OnThisDayBannerChoice.Daily && setting.LastShown == today)
            || OnThisDay.Find(notes, today).Notes.Count == 0)
        {
            return new ActionResult(ActionKind.Done, ActionReason.Unchanged, string.Empty);
        }

        offer = true;
        if (setting.Banner == OnThisDayBannerChoice.Always)
        {
            return new ActionResult(ActionKind.Done, ActionReason.Unchanged, string.Empty);
        }

        try
        {
            settings.MarkOnThisDayShown(today);
        }
        catch (SettingsStoreException)
        {
            // A settings.json the store refuses to write (it is broken in a part this read skipped) offers nothing.
            offer = false;
            return Failed(ActionReason.Unreadable, string.Empty);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return Failed(ActionReason.WriteFailed, string.Empty);
        }

        return new ActionResult(ActionKind.Done, ActionReason.None, string.Empty);
    }

    /// <summary>
    /// Stores how often the On this day banner shows at start (job 1005, <c>"onThisDay":{"banner":…}</c> in
    /// <c>settings.json</c>, its <c>lastShown</c> and every other property kept). Done with
    /// <see cref="OnThisDayBannerText"/>; a file that can't be read is not changed: Failed with
    /// <see cref="SearchesUnreadableText"/> (too large: Refused with <see cref="SearchesTooLargeText"/>; a failed write:
    /// Failed with <see cref="SearchesWriteFailedText"/>).
    /// </summary>
    public Task<ActionResult> SaveOnThisDayBanner(OnThisDayBannerChoice banner) => Run(() => SaveOnThisDayBannerNow(banner));

    /// <summary>
    /// Job 1092: the user's yes to <paramref name="shown"/>, the preview of <see cref="DesktopState.PreviewHistoryThinning"/>.
    /// Stores the answer, then removes exactly the versions counted; from then on each kept version thins its note.
    /// When the counts are no longer the shown ones, nothing is stored or removed and the result has the new ones; when
    /// the answer can't be stored, nothing is removed. A note whose versions can't be removed doesn't stop the others.
    /// </summary>
    public async Task<HistoryThinning> ThinHistory(HistoryThinPreview shown, Confirmation? confirmed)
    {
        HistoryThinning? done = null;
        ActionResult result = await Run(() => (done = ThinHistoryNow(shown, confirmed)).Result);
        return done ?? new HistoryThinning(result);
    }

    /// <summary>
    /// Job 1092: <c>Not now</c>. Stores the answer, so the question doesn't come back by itself. An earlier yes stays.
    /// </summary>
    public Task<ActionResult> DeclineHistoryThinning() => Run(DeclineHistoryThinningNow);

    private HistoryThinning ThinHistoryNow(HistoryThinPreview shown, Confirmation? confirmed)
    {
        if (confirmed is null)
        {
            return new HistoryThinning(Refused(ActionReason.NotConfirmed, NotConfirmedText));
        }

        ThinnableHistory history = state.HistoryStore.Thinnable();
        HistoryThinPreview now = HistoryThinPreview.Of(history);
        if (!now.Notes.SequenceEqual(shown.Notes))
        {
            return new HistoryThinning(Refused(ActionReason.ChangedOnDisk, ThinCountsChangedText), changed: now);
        }

        if (SaveThinAnswer(true) is { } notSaved)
        {
            return new HistoryThinning(notSaved);
        }

        BeforeHistoryThinning?.Invoke();
        int versions = 0;
        int thinned = 0;
        int failed = 0;
        List<string> recoveryFiles = [], notCheckedFiles = [], changedFiles = [];
        foreach (ThinnableNote note in history.Notes)
        {
            int removed = 0;
            bool complete = false;
            try
            {
                complete = ThinNote(note, history.AsOfUtc, out removed);
            }
            catch (JournalDirectory.Edit.RecoveryFailure recovery)
            {
                recoveryFiles.AddRange(recovery.Locations);
                notCheckedFiles.AddRange(recovery.NotChecked);
                changedFiles.AddRange(recovery.Changed);
            }
            catch (Exception)
            {
                // Counted below; the other notes still go.
            }

            versions += removed;
            thinned += removed > 0 ? 1 : 0;
            failed += complete ? 0 : 1;
        }

        string text = ThinnedText(versions, thinned);
        bool recoveryLeft = recoveryFiles.Count + notCheckedFiles.Count > 0;
        if (recoveryLeft)
        {
            text += " " + NotThinnedText(failed)
                + RecoveryLocationText(new RecoveryPathList(recoveryFiles, notCheckedFiles, changedFiles));
        }

        ActionResult result = new ActionResult(ActionKind.Done, ActionReason.None, text)
            with
            {
                HasRecoveryDetails = recoveryLeft, RecoveryFiles = recoveryFiles, NotCheckedFiles = notCheckedFiles,
                ChangedFiles = changedFiles,
            };
        return new HistoryThinning(result, failed);
    }

    // Plain versions go through the note's file edit, as when a save prunes them; sealed ones are deleted by name.
    private bool ThinNote(ThinnableNote thinnable, DateTime asOfUtc, out int removed)
    {
        if (thinnable.Sensitive)
        {
            return state.HistoryStore.ThinByAge(thinnable.Note, asOfUtc, out removed, confirmed: thinnable.Count);
        }

        using JournalDirectory binding = JournalDirectory.Bind(notes.Root) ?? throw new IOException();
        BeforeNoteThinning?.Invoke(binding);
        using NoteFileEdit edit = NoteReference.Bound(thinnable.Note, binding).BeginEdit()!;
        return state.HistoryStore.ThinByAge(thinnable.Note, asOfUtc, out removed, edit, thinnable.Count);
    }

    private ActionResult DeclineHistoryThinningNow()
    {
        if (settings.AgreedToThinByAge())
        {
            return new ActionResult(ActionKind.Done, ActionReason.Unchanged, ThinAgreedAlreadyText);
        }

        return SaveThinAnswer(false) ?? new ActionResult(ActionKind.Done, ActionReason.None, ThinDeclinedText);
    }

    // Null when the answer is stored, else why not.
    private ActionResult? SaveThinAnswer(bool agreed)
    {
        try
        {
            settings.SaveThinByAge(agreed);
            return null;
        }
        catch (SettingsTooLargeException)
        {
            return Refused(ActionReason.Invalid, SearchesTooLargeText);
        }
        catch (SettingsStoreException)
        {
            return Failed(ActionReason.Unreadable, SearchesUnreadableText);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return Failed(ActionReason.WriteFailed, SearchesWriteFailedText);
        }
    }

    /// <summary><c>12 versions in 3 notes</c>, with the singular forms for 1.</summary>
    internal static string VersionsInNotesText(int versions, int notes) =>
        $"{VersionCountText(versions)} in {notes} {(notes == 1 ? "note" : "notes")}";

    /// <summary><c>1 version</c> or <c>12 versions</c>.</summary>
    internal static string VersionCountText(int versions) => $"{versions} {(versions == 1 ? "version" : "versions")}";

    /// <summary>The line after thinning: how many versions went.</summary>
    internal static string ThinnedText(int versions, int notes) => versions == 0
        ? "No versions were removed. Old note versions are thinned out by age from now on."
        : $"Removed {VersionsInNotesText(versions, notes)}. Old note versions are thinned out by age from now on.";

    /// <summary>The red line for the notes whose versions could not all be removed.</summary>
    internal static string NotThinnedText(int notes) => $"{notes} {(notes == 1 ? "note" : "notes")} could not be thinned out.";

    private ActionResult SaveOnThisDayBannerNow(OnThisDayBannerChoice banner)
    {
        try
        {
            settings.SaveOnThisDayBanner(banner);
        }
        catch (SettingsTooLargeException)
        {
            return Refused(ActionReason.Invalid, SearchesTooLargeText);
        }
        catch (SettingsStoreException)
        {
            return Failed(ActionReason.Unreadable, SearchesUnreadableText);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return Failed(ActionReason.WriteFailed, SearchesWriteFailedText);
        }

        return new ActionResult(ActionKind.Done, ActionReason.None, OnThisDayBannerText(banner));
    }

    /// <summary>
    /// Closes <paramref name="day"/> through <see cref="DayEnd.CloseDay"/>: its due todos moved to the next day and
    /// listed in both notes. Never reads or writes <c>settings.json</c>. The text is <see cref="DayClosedText"/> when done, else a fixed red text.
    /// </summary>
    public Task<ActionResult> EndDay(DateOnly day) => Run(() => EndDayNow(day));

    /// <summary>
    /// Writes the <c>## Standup</c> section of <paramref name="day"/>'s daily note through
    /// <see cref="DayEnd.RefreshStandup"/> (job 265), with done times read in the calendar's zone. The note is created
    /// first when missing; a sensitive note is never read or written (Refused/<see cref="ActionReason.Locked"/>,
    /// <see cref="StandupSensitiveText"/>); a failed write is Failed with <c>Can't write &lt;name&gt;.</c>. Done text
    /// <see cref="StandupWrittenText"/> (<see cref="ActionReason.Unchanged"/> when the note already held the same bytes).
    /// </summary>
    public Task<ActionResult> WriteStandup(DateOnly day) => Run(() => WriteStandupNow(day));

    /// <summary>The name of today's briefing (<see cref="Briefing.NameFor"/>, the day from the injected local clock).</summary>
    public string BriefingName() => Briefing.NameFor(DateOnly.FromDateTime(localNow()));

    /// <summary>
    /// Makes sure today's briefing (<see cref="BriefingName"/>) exists through <see cref="Briefing.Ensure"/>,
    /// whatever the weekday; a missing one is created, then the state is refreshed.
    /// An existing page is left as it is (<see cref="ActionReason.Unchanged"/>, done, no refresh). A sensitive
    /// <c>briefings</c> is Refused with <see cref="BriefingSensitiveText"/>, a failed write is Failed with
    /// <see cref="BriefingFailedText"/>. The result's text is the page's name when done.
    /// </summary>
    public Task<ActionResult> OpenBriefing() => Run(OpenBriefingNow);

    /// <summary>
    /// Makes sure the vacation handover note <c>handover/&lt;from&gt;-&lt;to&gt;</c> exists (job 998,
    /// <see cref="Handover.Ensure"/>), its text from <see cref="DesktopState.HandoverFor"/> (the calendar, the feed's
    /// cache and Outlook are only read; nothing is sent, opened or shown). A range <see cref="Handover.Check"/> refuses
    /// is Refused with its text and nothing is written; an existing note is Done/<see cref="ActionReason.Unchanged"/>
    /// and never changed; a sensitive <c>handover</c> is Refused with <see cref="HandoverSensitiveText"/>; a failed
    /// write is Failed with <see cref="HandoverFailedText"/>. The result's text is the page's name when done.
    /// </summary>
    public Task<ActionResult> CreateHandover(DateOnly from, DateOnly to) => Run(() => CreateHandoverNow(from, to));

    /// <summary>
    /// The automatic briefing, called only by <c>Program.cs</c> (at start and on its timer, every
    /// <see cref="DayEndInterval"/>): creates today's briefing when <see cref="Briefing.ShouldCreate"/> holds (the first call that
    /// runs counts as the start) and then offers it through <see cref="DesktopState.OfferBriefing"/>. An existing
    /// page is never changed or offered; a sensitive <c>briefings</c> writes and shows nothing. Refused while another
    /// action runs (the next call tries again). Never throws and never asks anything.
    /// </summary>
    public Task<ActionResult> AutoBriefing() => Run(AutoBriefingNow);

    /// <summary>
    /// The timed-todo reminders, called only by <c>Program.cs</c> (once at start, before the automatic writes, then
    /// every <see cref="ReminderInterval"/>): reads <see cref="TodoStore.DueReminders"/> with the injected local clock,
    /// marks them all notified through <see cref="TodoStore.MarkNotified"/> in one write, and then shows one
    /// notification per todo (<see cref="ReminderTitle"/>, <see cref="ReminderText"/>), or one
    /// <see cref="RemindersDueText"/> when more than <see cref="MaxSingleReminders"/> are due. Marked before shown, so
    /// a todo reminds at most once, also when a notification fails (that failure is swallowed). Nothing due, or an
    /// unreadable <c>todos.json</c>, writes and shows nothing. Refused while another action runs (the next call tries
    /// again). Never throws and never asks anything.
    /// Then (job 986), whatever the todo part gave and without changing its result, while <c>"calls":{"notify":true}</c>
    /// is set: each timed Teams call of today (<see cref="Appointment.TeamsCall"/>) whose start is at most
    /// <see cref="CallWindow"/> ago and that is not over yet raises one notification (<see cref="ReminderTitle"/>,
    /// <see cref="CallText"/>), once per title and start while Context runs, and is offered through
    /// <see cref="DesktopState.OfferCall"/>. Writes no file; the state is refreshed once only when a call was offered,
    /// so <c>Main</c> shows the offer; otherwise it never refreshes.
    /// </summary>
    public async Task<ActionResult> AutoReminders()
    {
        ActionResult result = await Run(AutoRemindersNow, refresh: false);
        if (Interlocked.Exchange(ref callOffered, 0) == 1)
        {
            try
            {
                await state.Refresh();
            }
            catch (Exception)
            {
                // The offer stays; the next refresh shows it.
            }
        }

        return result;
    }

    /// <summary>
    /// The one-off todo marker conversion (job 329), called only by <c>Program.cs</c>, once at start before the todo
    /// migrate, the watcher and the first refresh:
    /// <see cref="TodoMarkerConversion.Run(NoteStore, NoteHistory, Func{DateTime})"/> and then
    /// <see cref="TodoNotationMigration.Run(NoteStore, NoteHistory, Func{DateTime}, RealPathReader, Action{string})"/>
    /// (job 602; each backup copy's real path checked with <see cref="JournalDirectory.RealPaths"/>) with
    /// <see cref="DesktopState.HistoryStore"/>, so every converted note keeps its old bytes as a version. Nothing
    /// changed and nothing skipped (or the record already there): Done/<see cref="ActionReason.Unchanged"/> with no
    /// text and nothing offered. Otherwise the text is the report (<see cref="TodoMarkerConversion.Report"/>, then
    /// <see cref="TodoNotationMigration.Report"/>, note names through <see cref="DesktopText.OneLine"/>, lines joined by
    /// a space): Done when a line changed in either and the Logseq backup did not fail, else
    /// Failed/<see cref="ActionReason.WriteFailed"/> (only skipped notes, or the backup failed), and the result is
    /// offered to <c>Main</c> (<see cref="DesktopState.OfferConversion"/>), which shows it in its status line. Never
    /// refreshes or throws.
    /// </summary>
    public Task<ActionResult> ConvertTodoMarkers() => Run(ConvertTodoMarkersNow, refresh: false);

    /// <summary>
    /// The one-time move of job 343's <c>#!d</c> markers to <c>!d &lt;prefix&gt;-&lt;n&gt;</c> (job 349), called only by
    /// <c>Program.cs</c> at start, after the todo marker conversion and before the watcher, the first refresh and the
    /// first numbering: <see cref="DesktopState.MigrateDecisions"/> (job 1110: which first writes
    /// <c>decision-numbers.json</c>, and takes a new prefix when the counter is not known; with the history, so every
    /// rewritten note keeps its old bytes as a version). Done/<see cref="ActionReason.Unchanged"/> when the folder was
    /// migrated already or no note changed, Done when notes changed, Failed/<see cref="ActionReason.WriteFailed"/> when
    /// a note failed (the next start runs again) or a decision file can't be used. No text. Never refreshes or throws.
    /// </summary>
    public Task<ActionResult> MigrateDecisions() => Run(MigrateDecisionsNow, refresh: false);

    /// <summary>The test hook of <see cref="MigrateDecisions"/>: called with each note's name before its save.</summary>
    internal Action<string>? BeforeDecisionMigrationSave { get; set; }

    private ActionResult MigrateDecisionsNow()
    {
        if (state.MigrateDecisions(BeforeDecisionMigrationSave) is not { } result || result.Failed.Count > 0)
        {
            return new ActionResult(ActionKind.Failed, ActionReason.WriteFailed, string.Empty);
        }

        return result.Notes > 0
            ? new ActionResult(ActionKind.Done, ActionReason.None, string.Empty)
            : new ActionResult(ActionKind.Done, ActionReason.Unchanged, string.Empty);
    }

    /// <summary>
    /// Moves the note <paramref name="name"/> and its subpages under the note <paramref name="newParent"/> (matched
    /// through <see cref="NoteStore.TryFind"/> only, never a path; blank = the top level) through
    /// <see cref="NoteStore.Move"/>. Already there gives <see cref="ActionReason.Unchanged"/> (done, nothing written,
    /// no refresh). The result's text is the new full name when done.
    /// </summary>
    public Task<ActionResult> MoveNote(NoteReference name, string newParent) => Run(() => MoveNoteNow(name, newParent));

    /// <summary>
    /// Deletes the note <paramref name="name"/> and every subpage below it through <see cref="NoteStore.Delete"/>,
    /// but only when the user <paramref name="confirmed"/> it. There is no undo. The result's text is the name when
    /// done.
    /// </summary>
    public Task<ActionResult> DeleteNote(NoteReference name, Confirmation? confirmed, JournalDirectory.Edit.DeleteSelection? selection = null) =>
        Run(() => DeleteNoteNow(name, confirmed, selection));

    /// <summary>
    /// Records that the note <paramref name="name"/> (a full name) was opened (job 240): it moves to the front of
    /// <see cref="DesktopState.Recent"/> right away, then, off the calling thread, <see cref="DesktopState.Changed"/> is
    /// raised and <c>recent.json</c> is written. Runs outside the one-at-a-time gate, so it is never refused as Busy;
    /// never refreshes, never rescans the notes folder and never throws. A name that could not name a note, or a person
    /// page (job 338), is ignored.
    /// A failed write is swallowed and the in-memory list stays. The task ends after the write.
    /// </summary>
    public Task RecordOpened(string name)
    {
        try
        {
            // 338: a person page never enters the list, so opening one changes nothing and writes nothing.
            if (People.PersonOf(name) is not null || !RecentNotes.IsValidName(name))
            {
                return Task.CompletedTask;
            }

            state.ChangeRecent(list => RecentNotes.Touch(list, name));
        }
        catch (Exception)
        {
            return Task.CompletedTask;
        }

        // 246: counted before the task starts and uncounted in the task's finally, so a test can wait until the
        // write has finished; if the task cannot even start, it is uncounted here.
        Interlocked.Increment(ref pendingRecentWrites);
        try
        {
            return Task.Run(() =>
            {
                try
                {
                    state.RaiseChanged();
                    WriteRecent();
                }
                finally
                {
                    Interlocked.Decrement(ref pendingRecentWrites);
                }
            });
        }
        catch (Exception)
        {
            Interlocked.Decrement(ref pendingRecentWrites);
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// The number of <c>recent.json</c> writes started by <see cref="RecordOpened"/> that have not finished yet
    /// (job 246). Test-only state: a test waits until it is 0 before it snapshots the data folder.
    /// </summary>
    internal int PendingRecentWrites => Volatile.Read(ref pendingRecentWrites);

    // Changes the recent list after a rename, move, merge or delete (on the action's worker thread), #366: the new list
    // is written first and swapped in only when the write succeeded; a failed write leaves State.Recent as it was and
    // is swallowed (the list is only a cache). A RecordOpened touch made in between is kept: the step is applied to
    // the touched list, and the touch's own gated write follows. Never throws.
    private void ChangeRecent(Func<IReadOnlyList<string>, IReadOnlyList<string>> step)
    {
        lock (recentWriteGate)
        {
            try
            {
                IReadOnlyList<string> current = state.Recent;
                IReadOnlyList<string> next = step(current);
                recentStore.Write(next);
                state.ChangeRecent(list => ReferenceEquals(list, current) ? next : step(list));
            }
            catch (Exception)
            {
                // Not saved: the in-memory list stays as it was.
            }
        }
    }

    // Writes the current recent list; a failure is swallowed (the list is only a cache, the next write tries again).
    private void WriteRecent()
    {
        lock (recentWriteGate)
        {
            try
            {
                recentStore.Write(state.Recent);
            }
            catch (Exception)
            {
                // The in-memory list stays; the sidebar keeps showing it.
            }
        }
    }

    /// <summary>The Refused text of <see cref="SetPinned"/> for a 21st pin.</summary>
    public const string PinLimitText = "You can pin at most 20 notes.";

    /// <summary>The Failed text of <see cref="SetPinned"/> when <c>pinned.json</c> can't be written.</summary>
    public const string PinWriteFailedText = "Can't write pinned.json.";

    /// <summary>
    /// The sentence the status line adds after a done rename, move, delete or merge whose <c>pinned.json</c> save failed
    /// (#366, <see cref="ActionResult.PinnedNotSaved"/>).
    /// </summary>
    public const string PinnedNotSavedText = "Pinned list not saved.";

    /// <summary>The Refused text of <see cref="SetPinned"/> for a name that could not name a note.</summary>
    public const string PinInvalidText = "That note can't be pinned.";

    /// <summary>
    /// Pins (<paramref name="pinned"/> true: appended at the end of <see cref="DesktopState.Pinned"/>) or unpins the note
    /// <paramref name="name"/> (a full name) and writes <c>pinned.json</c> (job 278). Done with the name; Done/
    /// <see cref="ActionReason.Unchanged"/> when it already was (un)pinned, nothing written. A 21st pin is Refused
    /// (<see cref="PinLimitText"/>), a failed write Failed (<see cref="PinWriteFailedText"/>); both leave the file and the
    /// in-memory list as they were. Raises <see cref="DesktopState.Changed"/> after a change; never refreshes.
    /// </summary>
    public Task<ActionResult> SetPinned(string name, bool pinned) => Run(() => SetPinnedNow(name, pinned), refresh: false);

    private ActionResult SetPinnedNow(string name, bool pinned)
    {
        if (!PinnedNotes.IsValidName(name))
        {
            return Refused(ActionReason.Invalid, PinInvalidText);
        }

        lock (pinnedWriteGate)
        {
            IReadOnlyList<string> current = state.Pinned;
            bool listed = current.Contains(name, StringComparer.Ordinal);
            if (listed == pinned)
            {
                return new ActionResult(ActionKind.Done, ActionReason.Unchanged, name);
            }

            if (pinned && current.Count >= PinnedNotes.MaxCount)
            {
                return Refused(ActionReason.Invalid, PinLimitText);
            }

            IReadOnlyList<string> next = pinned ? PinnedNotes.Pin(current, name) : PinnedNotes.Unpin(current, name);
            try
            {
                pinnedStore.Write(next);
            }
            catch (Exception)
            {
                return Failed(ActionReason.WriteFailed, PinWriteFailedText);
            }

            state.ChangePinned(_ => next);
        }

        state.RaiseChanged();
        return new ActionResult(ActionKind.Done, ActionReason.None, name);
    }

    /// <summary>
    /// Moves the pinned note <paramref name="name"/> to the place of the pinned note <paramref name="target"/>
    /// (<see cref="PinnedNotes.Move"/>, job 451) and writes <c>pinned.json</c>. Done with the name; Done/
    /// <see cref="ActionReason.Unchanged"/> when the names are equal or either is not pinned, nothing written. A failed
    /// write is Failed (<see cref="PinWriteFailedText"/>) and leaves the in-memory order as it was (the file is written
    /// first). Raises <see cref="DesktopState.Changed"/> after a change; never refreshes.
    /// </summary>
    public Task<ActionResult> MovePinned(string name, string target) => Run(() => MovePinnedNow(name, target), refresh: false);

    private ActionResult MovePinnedNow(string name, string target)
    {
        lock (pinnedWriteGate)
        {
            IReadOnlyList<string> current = state.Pinned;
            IReadOnlyList<string> next = PinnedNotes.Move(current, name, target);
            if (next.SequenceEqual(current, StringComparer.Ordinal))
            {
                return new ActionResult(ActionKind.Done, ActionReason.Unchanged, name);
            }

            try
            {
                pinnedStore.Write(next);
            }
            catch (Exception)
            {
                return Failed(ActionReason.WriteFailed, PinWriteFailedText);
            }

            state.ChangePinned(_ => next);
        }

        state.RaiseChanged();
        return new ActionResult(ActionKind.Done, ActionReason.None, name);
    }

    /// <summary>
    /// Makes the note <paramref name="name"/> (a full name) an outline note (<paramref name="outline"/> true) or a
    /// prose note and writes <c>outline-notes.json</c> (job 584). The note's file is never written. Done with the name;
    /// Done/<see cref="ActionReason.Unchanged"/> when it already was one, nothing written. Refused with
    /// <see cref="OutlineMissingText"/> for a note that is not a plain note, with <see cref="OutlineNotEmptyText"/>
    /// when making a note with text after its title line an outline note; Failed (<see cref="OutlineWriteFailedText"/>)
    /// when the file can't be written or is broken (it is then left as it is). Raises
    /// <see cref="DesktopState.Changed"/> after a change; never refreshes.
    /// </summary>
    public Task<ActionResult> SetOutline(string name, bool outline) => Run(() => SetOutlineNow(name, outline), refresh: false);

    /// <summary>The refusal when the note to make an outline or prose note is not a plain note.</summary>
    public static string OutlineMissingText(string name) => $"{name} is not a plain note. Nothing was changed.";

    /// <summary>
    /// The refusal when a note with text is to become an outline note (existing notes are never converted).
    /// </summary>
    public static string OutlineNotEmptyText(string name) =>
        $"{name} already has text. Only an empty note can become an outline note.";

    /// <summary>The failure when <c>outline-notes.json</c> can't be written.</summary>
    public const string OutlineWriteFailedText = "Can't save the outline notes (outline-notes.json). Nothing was changed.";

    private ActionResult SetOutlineNow(string name, bool outline)
    {
        if (!RecentNotes.IsValidName(name))
        {
            return Refused(ActionReason.Invalid, OutlineMissingText(name));
        }

        try
        {
            if (!notes.TryFind(name, out NoteInfo? note) || note is null
                || !string.Equals(note.Name, name, StringComparison.Ordinal))
            {
                return Refused(ActionReason.Missing, OutlineMissingText(name));
            }

            if (outline && !OutlineNotes.IsBodyEmpty(notes.ReadForEdit(note).Text, note.Name))
            {
                return Refused(ActionReason.Invalid, OutlineNotEmptyText(name));
            }
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, OutlineWriteFailedText);
        }

        lock (outlineWriteGate)
        {
            IReadOnlyList<string> current = outlineStore.Read();
            if (current.Contains(name, StringComparer.Ordinal) == outline)
            {
                state.SetOutline(current);
                return new ActionResult(ActionKind.Done, ActionReason.Unchanged, name);
            }

            try
            {
                state.SetOutline(outlineStore.Change(
                    list => outline ? OutlineNotes.Add(list, name) : OutlineNotes.Remove(list, name)));
            }
            catch (Exception)
            {
                state.SetOutline(outlineStore.Read());
                return Failed(ActionReason.WriteFailed, OutlineWriteFailedText);
            }
        }

        state.RaiseChanged();
        return new ActionResult(ActionKind.Done, ActionReason.None, name);
    }

    /// <summary>
    /// Stores the index paths of the collapsed bullets of the note <paramref name="name"/> (a full name) in
    /// <c>collapsed-bullets.json</c> (job 587); an empty list removes its entry, and the entries of notes that are not in
    /// the note list are dropped (job 926). The note's file is never written. Done with the name;
    /// Done/<see cref="ActionReason.Unchanged"/> when the file already held them and nothing was dropped, nothing
    /// written.
    /// Refused with <see cref="CollapsedMissingText"/> for a note that is not a plain note (a sensitive or missing one)
    /// and with <see cref="CollapsedInvalidText"/> for paths that are not valid; Failed with
    /// <see cref="CollapsedWriteFailedText"/> when the file can't be written or is broken (its bytes are kept). Updates
    /// <see cref="DesktopState.CollapsedOf"/>; raises no <see cref="DesktopState.Changed"/> and never refreshes. It
    /// runs outside the one-action gate (as <see cref="RecordOpened"/>), so a collapse during a save is never refused
    /// as busy; its own lock keeps one write at a time.
    /// </summary>
    public Task<ActionResult> SetCollapsed(string name, IReadOnlyList<string> paths)
    {
        try
        {
            return Task.Run(() =>
            {
                try
                {
                    return SetCollapsedNow(name, paths);
                }
                catch (Exception)
                {
                    return Failed(ActionReason.WriteFailed, CollapsedWriteFailedText);
                }
            });
        }
        catch (Exception)
        {
            return Task.FromResult(Failed(ActionReason.WriteFailed, CollapsedWriteFailedText));
        }
    }

    /// <summary>The refusal when the note whose bullets collapsed is not a plain note (sensitive or missing).</summary>
    public static string CollapsedMissingText(string name) => $"{name} is not a plain note. Nothing was changed.";

    /// <summary>The refusal for collapsed paths that are not valid.</summary>
    public const string CollapsedInvalidText = "Those collapsed bullets can't be saved. Nothing was changed.";

    /// <summary>The failure when <c>collapsed-bullets.json</c> can't be written or is broken.</summary>
    public const string CollapsedWriteFailedText =
        "Can't save the collapsed bullets (collapsed-bullets.json). Nothing was changed.";

    private ActionResult SetCollapsedNow(string name, IReadOnlyList<string> paths)
    {
        if (name is null || !RecentNotes.IsValidName(name))
        {
            return Refused(ActionReason.Invalid, CollapsedMissingText(name ?? string.Empty));
        }

        if (CollapsedBullets.Normalize(paths) is not { } normalized)
        {
            return Refused(ActionReason.Invalid, CollapsedInvalidText);
        }

        if (!notes.TryFind(name, out NoteInfo? note) || note is null
            || !string.Equals(note.Name, name, StringComparison.Ordinal))
        {
            return Refused(ActionReason.Missing, CollapsedMissingText(name));
        }

        lock (collapsedWriteGate)
        {
            bool changed;
            try
            {
                HashSet<string> existing = notes.List().Select(n => n.Name).ToHashSet(StringComparer.Ordinal);
                changed = collapsedStore.Set(name, normalized, existing);
            }
            catch (Exception)
            {
                return Failed(ActionReason.WriteFailed, CollapsedWriteFailedText);
            }

            state.SetCollapsed(name, normalized);
            return new ActionResult(ActionKind.Done, changed ? ActionReason.None : ActionReason.Unchanged, name);
        }
    }

    // Job 584: a note New note, New subpage or a link just created (Done, no reason) becomes an outline note. A failed
    // write is swallowed: the note was created and opens as prose.
    private ActionResult FlagCreated(ActionResult created)
    {
        if (created.Kind == ActionKind.Done && created.Reason == ActionReason.None)
        {
            ChangeOutline(list => OutlineNotes.Add(list, created.Text));
        }

        return created;
    }

    // Changes outline-notes.json after a create, rename, move, merge, delete or seal (on the action's worker thread);
    // the in-memory set then follows the file. Never throws; a failed or refused write (a broken file) changes nothing.
    private void ChangeOutline(Func<IReadOnlyList<string>, IReadOnlyList<string>> step)
    {
        lock (outlineWriteGate)
        {
            try
            {
                state.SetOutline(outlineStore.Change(step));
            }
            catch (Exception)
            {
                state.SetOutline(outlineStore.Read());
            }
        }
    }

    // Changes collapsed-bullets.json after a rename, move, merge or delete (on the action's worker thread; job 926); the
    // in-memory collapse state then follows the file. Never throws; a failed or refused write (a broken file) changes
    // nothing on disk.
    private void ChangeCollapsed(Func<CollapsedBulletsStore, IReadOnlyDictionary<string, IReadOnlyList<string>>> step)
    {
        lock (collapsedWriteGate)
        {
            try
            {
                state.ReplaceCollapsed(step(collapsedStore));
            }
            catch (Exception)
            {
                state.ReplaceCollapsed(collapsedStore.Read());
            }
        }
    }

    // Changes the pinned list after a rename, move, merge or delete (on the action's worker thread): writes it when it
    // changed, then swaps it in whether or not the write succeeded, so the pin follows the note (#366 Decision 1).
    // False only when the list changed and pinned.json could not be written (the action's PinnedNotSaved); true when
    // nothing changed or the step itself threw (then the list stays as it was). Never throws.
    private bool ChangePinned(Func<IReadOnlyList<string>, IReadOnlyList<string>> step)
    {
        lock (pinnedWriteGate)
        {
            IReadOnlyList<string> next;
            try
            {
                IReadOnlyList<string> current = state.Pinned;
                next = step(current);
                if (next.SequenceEqual(current, StringComparer.Ordinal))
                {
                    return true;
                }
            }
            catch (Exception)
            {
                return true;
            }

            bool saved;
            try
            {
                pinnedStore.Write(next);
                saved = true;
            }
            catch (Exception)
            {
                // The in-memory list follows the note anyway; the next pin writes the file again.
                saved = false;
            }

            state.ChangePinned(_ => next);
            return saved;
        }
    }

    /// <summary>
    /// Opens the note <paramref name="name"/> in the OS default app through the <see cref="INoteLauncher"/>. Only a path
    /// from the note list is launched, and only when it is inside the data folder, ends in <c>.md</c> and is a regular
    /// file (no link or reparse point, no folder, seekable). Never writes and never refreshes.
    /// </summary>
    public Task<ActionResult> OpenExternally(NoteReference name) => Run(() => OpenExternallyNow(name), refresh: false);

    /// <summary>
    /// Stores the files dropped onto the plain note <paramref name="name"/> through <see cref="NoteAttachments.Add"/>,
    /// each once, in drop order, and answers one <see cref="ActionResult.Attached"/> line per file. A sensitive note
    /// (checked first, without a key-store call) and a drop of more than <see cref="NoteAttachments.MaxFilesPerDrop"/>
    /// (<paramref name="count"/>, as the page counted them) are refused and nothing is written. Never touches the note
    /// file or <c>context.db</c> and never refreshes.
    /// </summary>
    public Task<ActionResult> AttachFiles(NoteReference name, int count, IReadOnlyList<DroppedFile> files) =>
        Run(() => AttachFilesNow(name, count, files), refresh: false);

    /// <summary>
    /// Job 1002: makes a note from the one <c>.eml</c> of <paramref name="dropped"/>: <c>mail/&lt;yyyy-MM-dd&gt;
    /// &lt;subject&gt;</c> (<see cref="MailNote.TitleFor"/>, a clash numbered by <see cref="MailNote.Numbered"/>), the
    /// missing top-level <c>mail</c> note first, the attachments (at most <see cref="MailNote.MaxKept"/>) in
    /// <c>mail/.attachments/</c> through <see cref="NoteAttachments.Add"/>, the text of <see cref="MailNote.Format"/>, and
    /// the missing people pages of its mentions. Done with the note's name. Refused, writing nothing, for a drop that is
    /// not exactly one file (<see cref="MailOneFileText"/>), a file over <see cref="NoteAttachments.MaxBytes"/>
    /// (<see cref="MailTooLargeText"/>), bytes that are no mail (<see cref="MailUnreadableText"/>) and a sensitive
    /// <c>mail</c> note (<see cref="MailSealedText"/>, no key-store call). The dropped bytes are only read.
    /// </summary>
    public Task<ActionResult> ImportMail(DroppedFiles dropped) => Run(() => ImportMailNow(dropped));

    /// <summary>
    /// Stores the pictures pasted into the plain note <paramref name="name"/> (job 435) with the <see cref="AttachFiles"/>
    /// rules (sensitive or missing note, <see cref="NoteAttachments.MaxFilesPerDrop"/>, 10 MB), but under the name
    /// <c>paste-yyyyMMdd-HHmmss.&lt;ext&gt;</c> from the local clock, the extension taken from the sniffed bytes
    /// (<c>png</c>, <c>jpg</c>, <c>gif</c>, <c>webp</c>); the clipboard's name is never used. Bytes that are none of these
    /// four images are refused with <see cref="AttachUnsupportedText"/>. A clash gets <c>-2</c>.. through
    /// <see cref="NoteAttachments.Add"/>. Never touches the note file or <c>context.db</c> and never refreshes.
    /// </summary>
    public Task<ActionResult> PasteImages(NoteReference name, int count, IReadOnlyList<DroppedFile> files) =>
        Run(() => PasteImagesNow(name, count, files), refresh: false);

    /// <summary>
    /// Opens the attachment PDF the link <paramref name="src"/> of the plain note <paramref name="name"/> points to in
    /// the system viewer: <see cref="INoteLauncher.Launch"/> once, only with a path <see cref="NoteAttachments.TryResolve"/>
    /// accepted as a PDF, or (job 384) as an Excalidraw drawing that the note's own text links among its
    /// <see cref="NoteAttachments.DrawingSources"/>; anything else is Refused <c>Can't open &lt;name&gt;.</c> (Failed when
    /// the launcher throws). Never writes or refreshes.
    /// </summary>
    public Task<ActionResult> OpenAttachment(NoteReference name, string src) =>
        Run(() => OpenAttachmentNow(name, src), refresh: false);

    /// <summary>
    /// Job 691: after the user <paramref name="confirmed"/> deleting an image whose link already left the saved note
    /// <paramref name="name"/>, deletes its stored file through <see cref="NoteAttachments.DeleteUnused"/> only when
    /// nothing else uses it. Done <see cref="ImageDeletedText"/> when the file went, Done
    /// <see cref="ImageFileInUseText"/> when it stays because it is in use, Done <see cref="ImageFileKeptText"/> when it
    /// couldn't be checked (a sensitive note, a refused source, an unreadable user, an I/O failure: no key-store
    /// call). Without a confirmation it is Refused and touches no file.
    /// </summary>
    public Task<ActionResult> DeleteImage(NoteReference name, string src, Confirmation? confirmed) =>
        Run(() => DeleteImageNow(name, src, confirmed));

    /// <summary>
    /// Opens the web link <paramref name="href"/> (a Cmd/Ctrl+click in the editor, job 354) in the default browser or
    /// mail app: <see cref="IUrlLauncher.Open"/> once, only with a <see cref="Uri"/> <see cref="WebLink.TryParse"/>
    /// accepted; anything else is Refused <see cref="OpenWebLinkText"/> (Failed when the launcher throws). Job 1004: an
    /// <c>outlook:&lt;EntryID&gt;</c> href <see cref="FlaggedMailLine.TryParseLink"/> accepts never reaches the launcher:
    /// it goes to <see cref="DesktopState.OpenMailById"/> (Done with no text when shown, Refused
    /// <see cref="MailNotFoundText"/>, <see cref="MailNotRunningText"/> or <see cref="MailOutlookOffText"/>, else Failed
    /// <see cref="MailFailedText"/>). Never goes through the <see cref="INoteLauncher"/>, never writes and never
    /// refreshes.
    /// </summary>
    public Task<ActionResult> OpenWebLink(string? href) => Run(() => OpenWebLinkNow(href), refresh: false);

    /// <summary>
    /// Opens one source of the open note (job 660, the Sources box): a <see cref="NoteSourceKind.Link"/> through
    /// <see cref="OpenWebLink"/>'s path; a <see cref="NoteSourceKind.WorkItem"/> like <see cref="OpenItem"/> (the page is
    /// created when missing; Done with the page's name); a <see cref="NoteSourceKind.Mail"/> through
    /// <see cref="DesktopState.OpenMail"/> with the received time taken from the state's zone to UTC (Done with no text
    /// when shown, Refused <see cref="MailNotFoundText"/>, <see cref="MailNotRunningText"/> or, with Outlook off and
    /// nothing asked, <see cref="MailOutlookOffText"/>, else Failed <see cref="MailFailedText"/>); a
    /// <see cref="NoteSourceKind.Text"/> is Refused <see cref="SourceNotOpenableText"/>. Only the work item page is ever
    /// written; Link and Mail never refresh.
    /// </summary>
    public Task<ActionResult> OpenSource(NoteSource source) =>
        Run(() => OpenSourceNow(source), refresh: source.Kind == NoteSourceKind.WorkItem);

    /// <summary>
    /// Opens the crash folder of <paramref name="hint"/> in the OS file manager through the <see cref="INoteLauncher"/>
    /// (job 237): <see cref="CrashHint.Folder"/> is the only path given, never text from the page. False when the
    /// launcher throws, and false without a launch when the folder is not a plain folder at click time (missing, a file, a
    /// link or a reparse point), so the shell never opens whatever was put there. Never writes and never refreshes.
    /// </summary>
    public bool OpenCrashFolder(CrashHint hint)
    {
        if (!CrashLog.IsPlainFolder(hint.Folder))
        {
            return false;
        }

        try
        {
            launcher.Launch(hint.Folder);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Makes the plain note <paramref name="name"/> sensitive, only when the user <paramref name="confirmed"/> it:
    /// seals its text for this machine's key and the recovery key (both from the key store, no private-key call),
    /// writes <c>&lt;name&gt;.ctxs</c> through a private temp file and a move that never overwrites, then deletes
    /// the <c>.md</c>. Refused, with nothing written or deleted, for the inbox, without a recovery key, when the
    /// note is gone, changed, not UTF-8 or over <see cref="MaxNoteBytes"/>, and on an OS without a key store.
    /// </summary>
    public Task<ActionResult> MarkSensitive(NoteReference name, Confirmation? confirmed) =>
        Run(() => MarkSensitiveNow(name, confirmed));

    /// <summary>
    /// Makes the open sensitive note <paramref name="name"/> plain again, only when the user
    /// <paramref name="confirmed"/> it: writes <c>&lt;name&gt;.md</c> from the open text (never overwriting), then
    /// removes the sealed file through <see cref="NoteStore.DeleteSensitive"/>. No private-key call.
    /// </summary>
    public Task<ActionResult> MakePlain(NoteReference name, Confirmation? confirmed) => Run(() => MakePlainNow(name, confirmed));

    /// <summary>
    /// Sets up sensitive notes: creates this machine's key when there is none, makes the recovery key in memory,
    /// writes it to the new file <paramref name="path"/> (outside the data folder, never overwriting, owner-only off
    /// Windows) protected with <paramref name="password"/>, and only then stores the recovery public key. The
    /// password and the private key are in no result. An empty or all-whitespace password is refused first.
    /// </summary>
    public Task<ActionResult> SetUpSensitive(string password, string path) => Run(() => SetUpSensitiveNow(password, path));

    /// <summary>
    /// Makes this machine able to open the sensitive notes again from the recovery file <paramref name="path"/>:
    /// reads it (at most <see cref="RecoveryFile.MaxFileBytes"/>; the key stays in memory), creates the machine key
    /// and stores the recovery public key when missing, and adds a wrap for the machine key to every sensitive note
    /// the recovery key unwraps. A wrong password or file changes nothing. The password is tried exactly as typed,
    /// blank included, so a file sealed earlier with a password of only spaces still opens.
    /// </summary>
    public Task<ActionResult> RestoreFromRecovery(string path, string password) =>
        Run(() => RestoreFromRecoveryNow(path, password));

    /// <summary>
    /// Saves <paramref name="value"/> as the Exchange calendar link through <see cref="CalendarLinkView.Run"/>, which
    /// also deletes the cached calendar copy. The value is a bearer secret: it goes only into
    /// <c>calendar-link.txt</c>, and the result holds only the masked link. A value over
    /// <see cref="MaxCalendarLinkLength"/> characters or one <see cref="CalendarLink.Validate"/> rejects (so also
    /// <c>off</c>) is refused first; then, when a link is already stored or its file is unreadable, replacing it
    /// needs the user's <paramref name="confirmed"/>. Nothing is written in either case.
    /// </summary>
    public Task<ActionResult> SetCalendarLink(string value, Confirmation? confirmed) =>
        Run(() => SetCalendarLinkNow(value, confirmed));

    /// <summary>
    /// Removes the Exchange calendar link and the cached calendar copy through <see cref="CalendarLinkView.Run"/>,
    /// only when the user <paramref name="confirmed"/> it.
    /// </summary>
    public Task<ActionResult> RemoveCalendarLink(Confirmation? confirmed) => Run(() => RemoveCalendarLinkNow(confirmed));

    /// <summary>
    /// Stores the file at <paramref name="path"/> (fully qualified, outside the data folder, at most
    /// <see cref="NoteStore.MaxImportBytes"/>) as the note named after it, with its exact bytes, through
    /// <see cref="NoteStore.Save"/>; the source is only read. When a plain note with that title exists (ignoring case)
    /// it is replaced only when the user <paramref name="confirmed"/> it: without that the answer is Refused with
    /// <see cref="ActionReason.NotConfirmed"/> (no other answer of this action has that reason) and its text is the
    /// existing note's name, for the question. A title that names a sensitive note is always refused.
    /// </summary>
    public Task<ActionResult> ImportNote(string path, Confirmation? confirmed) => Run(() => ImportNoteNow(path, confirmed));

    /// <summary>
    /// Job 662: plans the import of the LogSeq graph folder <paramref name="path"/> (from the OS folder dialog, still
    /// unchecked) through <see cref="LogseqImport.Scan"/>, which only reads. Refused with
    /// <see cref="LogseqNotGraphText"/>, <see cref="LogseqInsideText"/> or <see cref="LogseqTooManyText"/>; else Done
    /// with the counts line and the plan. Never refreshes.
    /// </summary>
    public async Task<LogseqPreview> PreviewLogseqImport(string path)
    {
        LogseqPreview? preview = null;
        ActionResult result = await Run(() => PreviewLogseqNow(path, out preview), refresh: false);
        return preview ?? new LogseqPreview(result, null, [], [], []);
    }

    /// <summary>
    /// Job 662: creates the notes of <paramref name="plan"/> through <see cref="LogseqImport.ImportGraph"/> (create-only,
    /// so nothing in Context is replaced; the graph folder is only read), only with the user's
    /// <paramref name="confirmed"/>. Done with <see cref="LogseqImportedText"/> and one <see cref="LogseqFailureText"/>
    /// per failed note; the state refreshes once.
    /// </summary>
    public async Task<LogseqImportReport> ImportLogseqGraph(LogseqImportPlan plan, Confirmation? confirmed)
    {
        List<string> failures = [];
        ActionResult result = await Run(() => ImportLogseqNow(plan, confirmed, failures));
        return new LogseqImportReport(result, failures);
    }

    /// <summary>
    /// Job 1070: counts the meeting notes whose heading is still only their date and the notes that link to it, through
    /// <see cref="MeetingHeadings.Scan"/>, which only reads. Done/<c>Unchanged</c> with
    /// <see cref="MeetingHeadingsQuestion"/> or <see cref="NoMeetingHeadingsText"/>. Never refreshes.
    /// </summary>
    public async Task<MeetingHeadingsPreview> PreviewMeetingHeadings()
    {
        MeetingHeadingsPreview? preview = null;
        ActionResult result = await Run(() => PreviewMeetingHeadingsNow(out preview), refresh: false);
        return preview ?? new MeetingHeadingsPreview(result, [], null, []);
    }

    /// <summary>
    /// Job 1070: changes the headings of the notes <paramref name="scanned"/> (<see cref="MeetingHeadingsPreview.Notes"/>)
    /// that still qualify, and the links to them, through
    /// <see cref="MeetingHeadings.ChangeHeadings"/>, only with the user's <paramref name="confirmed"/>. Done with
    /// <see cref="MeetingHeadingsChangedText"/>; the state refreshes once when a note changed.
    /// </summary>
    public async Task<MeetingHeadingsChange> ChangeMeetingHeadings(IReadOnlyList<string> scanned, Confirmation? confirmed)
    {
        List<string> skipped = [];
        ActionResult result = await Run(() => ChangeMeetingHeadingsNow(scanned, confirmed, skipped));
        return new MeetingHeadingsChange(result, skipped);
    }

    /// <summary>
    /// Writes the saved text of the plain note <paramref name="name"/> (UTF-8, no BOM) to the new file
    /// <paramref name="path"/> (fully qualified, outside the data folder) through
    /// <see cref="NoteStore.WritePlainCopy"/>, which never overwrites. A sensitive note is refused, locked or open,
    /// without a private-key call. Changes nothing in the data folder and never refreshes.
    /// </summary>
    public Task<ActionResult> ExportNote(NoteReference name, string path) => Run(() => ExportNoteNow(name, path), refresh: false);

    /// <summary>
    /// Writes the note <paramref name="name"/> as a self-contained HTML page (<see cref="NoteHtml.Render"/>) to the new
    /// file <paramref name="path"/>, with the path, existence and <see cref="NoteStore.WritePlainCopy"/> rules and texts
    /// of <see cref="ExportNote"/>. A plain note's image attachments are embedded up to
    /// <see cref="NoteHtml.MaxTotalImageBytes"/> in total, and the Done text says how many were left out over it; with
    /// <paramref name="leaveOutPrivate"/> lines tagged <c>#private</c> are left out. A sensitive note is refused, locked or
    /// open, with <see cref="ExportSensitiveText"/> and without a private-key call: it is never written as plain text.
    /// Changes nothing in the data folder and never refreshes.
    /// </summary>
    public Task<ActionResult> ShareNote(NoteReference name, string path, bool leaveOutPrivate) =>
        Run(() => ShareNoteNow(name, path, leaveOutPrivate), refresh: false);

    /// <summary>True when <see cref="SharePdf"/> can make a PDF on this system; Share offers the format only then.</summary>
    public bool CanSharePdf => pdfRenderer?.Available == true;

    /// <summary>
    /// Writes the note <paramref name="name"/> as an A4 PDF (#339) to the new file <paramref name="path"/>: the page
    /// <see cref="ShareNote"/> would write, with its checks and texts, through <see cref="NoteHtml.ForPdf"/>, the
    /// renderer and <see cref="NoteStore.WritePlainCopyBytes"/>, which never overwrites. A PDF that can't be made is
    /// <see cref="CantMakePdfText"/>. Runs outside the one-at-a-time gate, as a render can take up to a minute: it is
    /// never refused as Busy and no other action is because of it. Changes nothing in the data folder, never refreshes
    /// and never throws.
    /// </summary>
    public async Task<ActionResult> SharePdf(NoteReference name, string path, bool leaveOutPrivate)
    {
        try
        {
            return await Task.Run(() => SharePdfNow(name, path, leaveOutPrivate));
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, FailedText);
        }
    }

    /// <summary>The Refused/<see cref="ActionReason.Exists"/> text of <see cref="SaveSearch"/> (raw name).</summary>
    public static string SearchExistsText(string name) => $"A saved search named {name} already exists.";

    /// <summary>The Done text of <see cref="SaveSearch"/> (raw name).</summary>
    public static string SearchSavedText(string name) => $"Saved search {name}.";

    /// <summary>The Done text of <see cref="RemoveSavedSearch"/> (raw name).</summary>
    public static string SearchRemovedText(string name) => $"Removed saved search {name}.";

    /// <summary>
    /// Adds the search <paramref name="query"/> (trimmed) as the last entry of <c>settings.json</c>'s
    /// <c>savedSearches</c> under <paramref name="name"/>, trimmed with whitespace runs collapsed
    /// (<see cref="SavedSearches.NormalizeName"/>). Refused, writing nothing: a blank name
    /// (<see cref="SearchNameBlankText"/>), a name over 50 characters or with a control or format character
    /// (<see cref="SearchNameInvalidText"/>), a query that can't be searched (<see cref="SearchQueryInvalidText"/>), a
    /// name already stored ignoring case (<see cref="SearchExistsText"/>), a 51st entry (<see cref="SearchesFullText"/>),
    /// a <c>settings.json</c> that would be over 64 KiB (<see cref="SearchesTooLargeText"/>). A broken <c>settings.json</c> is Failed with <see cref="SearchesUnreadableText"/> and left as it is.
    /// </summary>
    public Task<ActionResult> SaveSearch(string name, string query) => Run(() => SaveSearchNow(name, query));

    /// <summary>
    /// Removes the saved search named <paramref name="name"/> (ignoring case) from <c>settings.json</c>, keeping the
    /// others in order. A name no longer stored is Refused/<see cref="ActionReason.Missing"/>
    /// (<see cref="SearchGoneText"/>); a broken file is Failed with <see cref="SearchesNotRemovedText"/>.
    /// </summary>
    public Task<ActionResult> RemoveSavedSearch(string name) => Run(() => RemoveSavedSearchNow(name));

    /// <summary>
    /// Stores whether the Mail digest may read Outlook mail (<c>"mailDigest":{"enabled":…}</c> in
    /// <c>settings.json</c>, every other property kept; job 286). Done with <see cref="MailDigestOnText"/> or
    /// <see cref="MailDigestOffText"/>. Turning it on is Refused/<see cref="ActionReason.Invalid"/>
    /// (<see cref="OutlookUnavailableText"/>, writing nothing) when the source is not
    /// <see cref="OutlookAvailability.Available"/>. A broken <c>settings.json</c> is Failed with
    /// <see cref="SearchesUnreadableText"/> and left as it is.
    /// </summary>
    public Task<ActionResult> SetMailDigestEnabled(bool on) => Run(() => SetMailDigestEnabledNow(on));

    /// <summary>
    /// Stores whether flagged Inbox mail is added to the inbox (<c>"flaggedMail":{"enabled":…}</c> in
    /// <c>settings.json</c>, every other property kept; job 1004). Done with <see cref="FlaggedMailOnText"/> or
    /// <see cref="FlaggedMailOffText"/>. Turning it on is Refused/<see cref="ActionReason.Invalid"/>
    /// (<see cref="OutlookUnavailableText"/>, writing nothing) when the source is not
    /// <see cref="OutlookAvailability.Available"/>. A broken <c>settings.json</c> is Failed with
    /// <see cref="SearchesUnreadableText"/> and left as it is.
    /// </summary>
    public Task<ActionResult> SetFlaggedMailEnabled(bool on) => Run(() => SetFlaggedMailEnabledNow(on));

    /// <summary>
    /// The flagged-mail capture (job 1004), called only by <c>Program.cs</c> (once at start, after the other start
    /// writes, then every <see cref="FlaggedMailInterval"/>). While <see cref="DesktopState.FlaggedMailOn"/> holds it
    /// reads the flagged Inbox mail through <see cref="DesktopState.FlaggedMail"/> (a tracked read, so it asks nothing
    /// while another Outlook read runs) before it takes the action lock, then adds one inbox line
    /// (<see cref="FlaggedMailLine.Text"/>, received date in the state's zone) through
    /// <see cref="Inbox.Capture(NoteStore, string, DateTime)"/> for every mail, oldest received first, whose EntryID is
    /// valid and neither in <c>flagged-mail.json</c> (<see cref="FlaggedMailIds"/>) nor linked in the inbox text, and
    /// then saves the file once with those ids (and any linked in the inbox but missing from it) appended. A sensitive
    /// inbox, a broken <c>flagged-mail.json</c> or a read that is not Ok adds and saves nothing; an inbox that is too
    /// large or keeps changing stops and saves the ids added so far. Unflagging a mail leaves its line. Never changes
    /// Outlook, never throws and asks nothing; the state is refreshed once when a line was added.
    /// </summary>
    public async Task<ActionResult> AutoFlaggedMail()
    {
        try
        {
            if (!await state.FlaggedMailOn())
            {
                return new ActionResult(ActionKind.Done, ActionReason.Unchanged, string.Empty);
            }

            (OutlookStatus status, IReadOnlyList<FlaggedMail> mails) = await state.FlaggedMail();
            if (status != OutlookStatus.Ok)
            {
                return Refused(ActionReason.Unreadable, string.Empty);
            }

            // The read can take a while: a switch-off meanwhile adds nothing.
            if (!await state.FlaggedMailOn())
            {
                return new ActionResult(ActionKind.Done, ActionReason.Unchanged, string.Empty);
            }

            return await Run(() => AddFlaggedMailNow(mails));
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, string.Empty);
        }
    }

    /// <summary>
    /// Accepts one Mail digest suggestion (job 286): a <see cref="MailSuggestionKind.Todo"/> is added due today, a
    /// <see cref="MailSuggestionKind.FollowUp"/> due on its date, both like <see cref="AddTodo"/>;
    /// a <see cref="MailSuggestionKind.MeetingNote"/> creates the top-level note <see cref="MailSuggestion.Title"/>
    /// with <c># &lt;Title&gt;</c>, (job 660) a <c>source:: mail: &lt;sender&gt;, &lt;yyyy-MM-dd HH:mm&gt;</c> line when the
    /// sender fits one, and a line naming the sender and the mail's date; the sender is made
    /// <see cref="MailDigest.Inert"/> (job 916) in both lines. An invalid title is
    /// Refused/<see cref="ActionReason.Invalid"/> with the <see cref="NoteStore.ValidateTitle"/> text, a taken name
    /// Refused/<see cref="ActionReason.Exists"/> with <see cref="ExistsText"/>. A Done suggestion is left out of the
    /// session's later digests.
    /// </summary>
    public Task<ActionResult> AcceptSuggestion(MailSuggestion suggestion) => Run(() => AcceptSuggestionNow(suggestion));

    private ActionResult AcceptSuggestionNow(MailSuggestion suggestion)
    {
        ActionResult result = suggestion.Kind switch
        {
            MailSuggestionKind.Todo => AddTodoNow(suggestion.Text, DateOnly.FromDateTime(localNow()), null, null),
            MailSuggestionKind.FollowUp => AddTodoNow(
                suggestion.Text, suggestion.Due ?? DateOnly.FromDateTime(localNow()), null, null),
            _ => CreateMailNoteNow(suggestion),
        };
        if (result.Kind == ActionKind.Done)
        {
            state.HideMailSuggestion(suggestion);
        }

        return result;
    }

    private ActionResult CreateMailNoteNow(MailSuggestion suggestion)
    {
        string title = suggestion.Title ?? suggestion.Text;
        string? invalid = NoteStore.ValidateTitle(NoteStore.NormalizeTitle(title));
        if (invalid is not null)
        {
            return Refused(ActionReason.Invalid, invalid);
        }

        DateTime received = TimeZoneInfo.ConvertTimeFromUtc(
            DateTime.SpecifyKind(suggestion.Source.Received, DateTimeKind.Utc), state.Zone);
        // Job 916: the sender made inert once, for both lines; the title is already inert from TitleFor.
        string sender = MailDigest.Inert(DesktopText.OneLine(suggestion.Source.Sender));
        // Job 660: the mail as the note's source, when its sender fits a source line.
        string source = sender.Trim().Length == 0 || sender.Length > NoteSources.MaxSenderLength
            ? string.Empty
            : NoteSources.Key + ":: " + NoteSources.MailValue(sender, received) + "\n\n";
        string text = "# " + title + "\n\n" + source + "From mail by " + sender + ", "
            + received.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".\n";
        try
        {
            NoteInfo created = notes.CreateWithText(title, text);
            return new ActionResult(ActionKind.Done, ActionReason.None, created.Name);
        }
        catch (NoteExistsException)
        {
            return Refused(ActionReason.Exists, ExistsText(title));
        }
        catch (ArgumentException)
        {
            return Refused(ActionReason.Invalid, NoteStore.ValidateTitle(NoteStore.NormalizeTitle(title)) ?? CreateFailedText);
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, CreateFailedText);
        }
    }

    private ActionResult SetFlaggedMailEnabledNow(bool on)
    {
        if (on && state.ReadOutlookAvailability() != OutlookAvailability.Available)
        {
            return Refused(ActionReason.Invalid, OutlookUnavailableText);
        }

        try
        {
            settings.SaveFlaggedMail(on);
        }
        catch (SettingsTooLargeException)
        {
            return Refused(ActionReason.Invalid, SearchesTooLargeText);
        }
        catch (SettingsStoreException)
        {
            return Failed(ActionReason.Unreadable, SearchesUnreadableText);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return Failed(ActionReason.WriteFailed, SearchesWriteFailedText);
        }

        return new ActionResult(ActionKind.Done, ActionReason.None, on ? FlaggedMailOnText : FlaggedMailOffText);
    }

    // Job 1004, under the action lock: the inbox lines of the flagged mails not added yet (see AutoFlaggedMail). Done
    // with no text when a line was added, Done/Unchanged when none was.
    private ActionResult AddFlaggedMailNow(IReadOnlyList<FlaggedMail> mails)
    {
        // A sealed inbox is never opened: no key is asked for and nothing is written.
        if (notes.TryFindSensitive(Inbox.NoteName, out _))
        {
            return Refused(ActionReason.Exists, CaptureSensitiveText);
        }

        FlaggedMailIds store = new FlaggedMailIds(notes.Root);
        IReadOnlyList<string> known;
        string inbox;
        try
        {
            known = store.Read();
            inbox = notes.TryFind(Inbox.NoteName, out NoteInfo? note) && note is not null ? notes.Read(note) : string.Empty;
        }
        catch (Exception)
        {
            // A broken flagged-mail.json (or an unreadable inbox) adds nothing: starting over would add every mail again.
            return Failed(ActionReason.Unreadable, string.Empty);
        }

        HashSet<string> seen = new HashSet<string>(known, StringComparer.OrdinalIgnoreCase);
        List<string> remembered = [];
        int lines = 0;
        try
        {
            foreach (FlaggedMail mail in mails.OrderBy(m => m.ReceivedUtc).ThenBy(m => m.EntryId, StringComparer.Ordinal))
            {
                string id = mail.EntryId;
                if (!FlaggedMailLine.IsEntryId(id) || seen.Contains(id))
                {
                    continue;
                }

                seen.Add(id);
                if (inbox.Contains("(" + FlaggedMailLine.Scheme + id + ")", StringComparison.OrdinalIgnoreCase))
                {
                    // Already in the inbox (an earlier save may have failed): remembered, not added again.
                    remembered.Add(id);
                    continue;
                }

                DateOnly received = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(
                    DateTime.SpecifyKind(mail.ReceivedUtc, DateTimeKind.Utc), state.Zone));
                string text = FlaggedMailLine.Text(mail.Sender, mail.Subject, received, id);
                if (Inbox.Capture(notes, text, localNow(), BeforeCaptureSave) != CaptureResult.Captured)
                {
                    // Too large or changing on disk: stop; the lines added so far are remembered below.
                    break;
                }

                NumberWritten(Inbox.NoteName);
                remembered.Add(id);
                lines++;
            }
        }
        catch (Exception)
        {
            // The inbox can't be written: stop; the lines added so far are remembered below.
        }

        if (remembered.Count > 0)
        {
            try
            {
                store.Save([.. known, .. remembered]);
            }
            catch (Exception)
            {
                // The lines stay; their links keep them from being added again while they are in the inbox.
            }
        }

        return new ActionResult(ActionKind.Done, lines > 0 ? ActionReason.None : ActionReason.Unchanged, string.Empty);
    }

    private ActionResult SetMailDigestEnabledNow(bool on)
    {
        if (on && state.ReadOutlookAvailability() != OutlookAvailability.Available)
        {
            return Refused(ActionReason.Invalid, OutlookUnavailableText);
        }

        try
        {
            settings.SaveMailDigest(on);
        }
        catch (SettingsTooLargeException)
        {
            return Refused(ActionReason.Invalid, SearchesTooLargeText);
        }
        catch (SettingsStoreException)
        {
            return Failed(ActionReason.Unreadable, SearchesUnreadableText);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return Failed(ActionReason.WriteFailed, SearchesWriteFailedText);
        }

        return new ActionResult(ActionKind.Done, ActionReason.None, on ? MailDigestOnText : MailDigestOffText);
    }

    /// <summary>
    /// Stores whether Context reads Outlook (<c>"outlook":{"enabled":…}</c> in <c>settings.json</c>, every other
    /// property kept) and forgets the cached Outlook reads. Done with <see cref="OutlookOnText"/> or
    /// <see cref="OutlookOffText"/>. Turning it on is Refused/<see cref="ActionReason.Invalid"/>
    /// (<see cref="OutlookUnavailableText"/>, writing nothing) when the source is not
    /// <see cref="OutlookAvailability.Available"/>. A broken <c>settings.json</c> is Failed with
    /// <see cref="SearchesUnreadableText"/> and left as it is.
    /// </summary>
    public Task<ActionResult> SetOutlookEnabled(bool on) => Run(() => SetOutlookEnabledNow(on));

    private ActionResult SetOutlookEnabledNow(bool on)
    {
        if (on && state.ReadOutlookAvailability() != OutlookAvailability.Available)
        {
            return Refused(ActionReason.Invalid, OutlookUnavailableText);
        }

        bool disabled = false;
        try
        {
            settings.SaveOutlook(on);
            disabled = !on;
        }
        catch (SettingsTooLargeException)
        {
            return Refused(ActionReason.Invalid, SearchesTooLargeText);
        }
        catch (SettingsStoreException)
        {
            return Failed(ActionReason.Unreadable, SearchesUnreadableText);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return Failed(ActionReason.WriteFailed, SearchesWriteFailedText);
        }
        finally
        {
            state.ForgetOutlook(disabled);
        }

        return new ActionResult(ActionKind.Done, ActionReason.None, on ? OutlookOnText : OutlookOffText);
    }

    /// <summary>
    /// Stores whether a Teams call's start raises a notification (job 986, <c>"calls":{"notify":…}</c> in
    /// <c>settings.json</c>, every other property kept). Done with <see cref="CallNotifyOnText"/> or
    /// <see cref="CallNotifyOffText"/>; a file that can't be read is not changed: Failed with
    /// <see cref="SearchesUnreadableText"/> (too large: Refused with <see cref="SearchesTooLargeText"/>; a failed write:
    /// Failed with <see cref="SearchesWriteFailedText"/>).
    /// </summary>
    public Task<ActionResult> SetCallNotify(bool on) => Run(() => SetCallNotifyNow(on));

    private ActionResult SetCallNotifyNow(bool on)
    {
        try
        {
            settings.SaveCallNotify(on);
        }
        catch (SettingsTooLargeException)
        {
            return Refused(ActionReason.Invalid, SearchesTooLargeText);
        }
        catch (SettingsStoreException)
        {
            return Failed(ActionReason.Unreadable, SearchesUnreadableText);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return Failed(ActionReason.WriteFailed, SearchesWriteFailedText);
        }

        return new ActionResult(ActionKind.Done, ActionReason.None, on ? CallNotifyOnText : CallNotifyOffText);
    }

    /// <summary>
    /// Stores whether a pasted link's page may be downloaded for its title (<c>"paste":{"fetchTitles":…}</c> in
    /// <c>settings.json</c>, every other property kept). Done with <see cref="FetchTitlesOnText"/> or
    /// <see cref="FetchTitlesOffText"/>; a file that can't be read, would be too large or can't be written is not
    /// changed: Refused or Failed with <see cref="SettingsNotSavedText"/>.
    /// </summary>
    public Task<ActionResult> SetFetchTitles(bool on) => Run(() => SetFetchTitlesNow(on));

    private ActionResult SetFetchTitlesNow(bool on)
    {
        try
        {
            settings.SaveFetchTitles(on);
        }
        catch (SettingsTooLargeException)
        {
            return Refused(ActionReason.Invalid, SettingsNotSavedText);
        }
        catch (SettingsStoreException)
        {
            return Failed(ActionReason.Unreadable, SettingsNotSavedText);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return Failed(ActionReason.WriteFailed, SettingsNotSavedText);
        }

        return new ActionResult(ActionKind.Done, ActionReason.None, on ? FetchTitlesOnText : FetchTitlesOffText);
    }

    /// <summary>
    /// Turns the Azure DevOps status on or off (job 992, <c>devOps.enabled</c> in <c>settings.json</c>, the URL and every
    /// other property kept) and clears the lookup's cache. Done with <see cref="DevOpsOnText"/> or
    /// <see cref="DevOpsOffText"/>; settings errors as in <see cref="SetFetchTitles"/>.
    /// </summary>
    public Task<ActionResult> SetDevOps(bool on) => Run(() => SetDevOpsNow(on));

    private ActionResult SetDevOpsNow(bool on)
    {
        try
        {
            return SaveSetting(() => settings.SaveDevOpsEnabled(on), on ? DevOpsOnText : DevOpsOffText);
        }
        finally
        {
            state.DevOps?.ClearCache();
        }
    }

    /// <summary>
    /// Stores the Azure DevOps URL (job 992, <c>devOps.url</c>, as <see cref="DevOpsUrl.TryParse"/> gives it for the
    /// trimmed <paramref name="url"/>) and clears the lookup's cache. A URL it rejects is Refused with
    /// <see cref="DevOpsUrlRefusedText"/> and nothing is written; settings errors as in <see cref="SetFetchTitles"/>.
    /// </summary>
    public Task<ActionResult> SetDevOpsUrl(string url) => Run(() => SetDevOpsUrlNow(url));

    private ActionResult SetDevOpsUrlNow(string url)
    {
        try
        {
            string trimmed = url.Trim();
            if (!DevOpsUrl.TryParse(trimmed, out _))
            {
                return Refused(ActionReason.Invalid, DevOpsUrlRefusedText);
            }

            return SaveSetting(() => settings.SaveDevOpsUrl(trimmed), DevOpsUrlSavedText);
        }
        finally
        {
            state.DevOps?.ClearCache();
        }
    }

    /// <summary>
    /// Stores the Azure DevOps token in the key store (job 992, replacing an earlier one), bound to the URL now in the
    /// setting (<see cref="DevOpsTokenEntry"/>, so it is never sent to another organization), and clears the lookup's
    /// cache. No valid URL in the setting is Refused with <see cref="DevOpsTokenNoUrlText"/>, an unreadable
    /// <c>settings.json</c> with <see cref="DevOpsTokenSettingsUnreadableText"/>; nothing is written then. A token of 0
    /// or more than <see cref="MaxDevOpsTokenLength"/> characters, or with whitespace or a control character, is Refused with <see cref="DevOpsTokenRefusedText"/> (never echoing it); no store gives
    /// <see cref="DevOpsNoKeyStoreText"/>, a store that refuses writes in this run <see cref="DevOpsSharedHostText"/>, a
    /// failed write <see cref="DevOpsTokenNotSavedText"/>. The token is never written to a file or a log.
    /// </summary>
    public Task<ActionResult> SaveDevOpsToken(string token) => Run(() => SaveDevOpsTokenNow(token), refresh: false);

    private ActionResult SaveDevOpsTokenNow(string token)
    {
        try
        {
            if (token.Length == 0
                || token.Length > MaxDevOpsTokenLength
                || token.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
            {
                return Refused(ActionReason.Invalid, DevOpsTokenRefusedText);
            }

            string? url;
            try
            {
                url = settings.ReadDevOps().Url;
            }
            catch (Exception)
            {
                return Failed(ActionReason.Unreadable, DevOpsTokenSettingsUnreadableText);
            }

            if (!DevOpsUrl.TryParse(url, out Uri address))
            {
                return Refused(ActionReason.Invalid, DevOpsTokenNoUrlText);
            }

            if (state.DevOpsToken is not { IsSupported: true } store)
            {
                return Refused(ActionReason.NoKeys, DevOpsNoKeyStoreText);
            }

            if (store.WriteRefusal is not null)
            {
                return Refused(ActionReason.NoKeys, DevOpsSharedHostText);
            }

            try
            {
                store.Write(DevOpsTokenEntry.Format(address, token));
            }
            catch (Exception)
            {
                return Failed(ActionReason.WriteFailed, DevOpsTokenNotSavedText);
            }

            return new ActionResult(ActionKind.Done, ActionReason.None, DevOpsTokenSavedText);
        }
        finally
        {
            state.DevOps?.ClearCache();
        }
    }

    /// <summary>
    /// Removes the Azure DevOps token from the key store (job 992) once <paramref name="confirmed"/>, and clears the
    /// lookup's cache. Done with <see cref="DevOpsTokenRemovedText"/>, or Done/Unchanged with
    /// <see cref="DevOpsNoTokenText"/> when none was stored; no store gives <see cref="DevOpsNoKeyStoreText"/>, a failed
    /// delete <see cref="DevOpsTokenNotRemovedText"/>.
    /// </summary>
    public Task<ActionResult> RemoveDevOpsToken(Confirmation? confirmed) =>
        Run(() => RemoveDevOpsTokenNow(confirmed), refresh: false);

    private ActionResult RemoveDevOpsTokenNow(Confirmation? confirmed)
    {
        try
        {
            if (confirmed is null)
            {
                return Refused(ActionReason.NotConfirmed, NotConfirmedText);
            }

            if (state.DevOpsToken is not { IsSupported: true } store)
            {
                return Refused(ActionReason.NoKeys, DevOpsNoKeyStoreText);
            }

            bool removed;
            try
            {
                removed = store.Delete();
            }
            catch (Exception)
            {
                return Failed(ActionReason.WriteFailed, DevOpsTokenNotRemovedText);
            }

            return removed
                ? new ActionResult(ActionKind.Done, ActionReason.None, DevOpsTokenRemovedText)
                : new ActionResult(ActionKind.Done, ActionReason.Unchanged, DevOpsNoTokenText);
        }
        finally
        {
            state.DevOps?.ClearCache();
        }
    }

    /// <summary>
    /// Turns AI on or off in this graph (job 1087, <c>ai.enabled</c> in <c>settings.json</c>, the model and every other
    /// property kept). Done with <see cref="AiOnText"/> or <see cref="AiOffText"/>; turning it on without a key store is
    /// Refused with <see cref="DesktopText.AiNoKeyStoreText"/>; settings errors as in <see cref="SetFetchTitles"/>.
    /// </summary>
    public Task<ActionResult> SetAi(bool on) => Run(() => SetAiNow(on), refresh: false);

    private ActionResult SetAiNow(bool on)
    {
        if (on && state.ClaudeKey is not { IsSupported: true })
        {
            return Refused(ActionReason.NoKeys, DesktopText.AiNoKeyStoreText);
        }

        return SaveSetting(() => settings.SaveAiEnabled(on), on ? AiOnText : AiOffText);
    }

    /// <summary>The accent result of <see cref="SetAiModel"/>.</summary>
    public static string AiModelText(AiModel model) => $"AI requests of this graph use {model.Name}.";

    /// <summary>
    /// Stores the model of this graph's AI requests (job 1087, <c>ai.model</c>, the switch and every other property
    /// kept). Done with <see cref="AiModelText"/>; settings errors as in <see cref="SetFetchTitles"/>.
    /// </summary>
    public Task<ActionResult> SetAiModel(AiModel model) =>
        Run(() => SaveSetting(() => settings.SaveAiModel(model), AiModelText(model)), refresh: false);

    /// <summary>The accent result of <see cref="SetAiBudget"/>.</summary>
    public static string AiBudgetText(decimal budget) =>
        $"AI budget of this graph: ${budget.ToString("0.00", CultureInfo.InvariantCulture)} a month.";

    /// <summary>
    /// Stores the monthly AI budget of this graph (job 1094, <c>ai.budget</c>, every other property kept) as typed, with
    /// <c>.</c> or <c>,</c> as the decimal sign. Done with <see cref="AiBudgetText"/>; what is no valid amount is Refused
    /// with <see cref="AiBudgetRefusedText"/>; settings errors as in <see cref="SetFetchTitles"/>.
    /// </summary>
    public Task<ActionResult> SetAiBudget(string typed) => Run(() => SetAiBudgetNow(typed), refresh: false);

    private ActionResult SetAiBudgetNow(string typed) =>
        AiCostSetting.ParseAmount(typed, AiCostSetting.MaxBudgetDecimals) is { } budget && AiCostSetting.IsBudget(budget)
            ? SaveSetting(() => settings.SaveAiBudget(budget), AiBudgetText(budget))
            : Refused(ActionReason.Invalid, AiBudgetRefusedText);

    /// <summary>
    /// Stores the AI prices of this graph (job 1094, <c>ai.prices</c>, every other property kept) as typed: the input,
    /// then the output price of each row of <see cref="AiPriceList.Defaults"/>. All or none: one that is not valid is
    /// Refused with <see cref="AiPricesRefusedText"/>. Done with <see cref="AiPricesSavedText"/>; settings errors as in
    /// <see cref="SetFetchTitles"/>.
    /// </summary>
    public Task<ActionResult> SetAiPrices(IReadOnlyList<string> typed) =>
        Run(() => SetAiPricesNow(typed), refresh: false);

    /// <summary>The price typed into a field, <c>null</c> when it is no valid one.</summary>
    public static decimal? ParseAiPrice(string typed) =>
        AiCostSetting.ParseAmount(typed, AiPriceList.MaxDecimals) is { } price && AiPriceList.IsPrice(price)
            ? price
            : null;

    private ActionResult SetAiPricesNow(IReadOnlyList<string> typed)
    {
        List<decimal> amounts = [];
        foreach (string text in typed)
        {
            if (ParseAiPrice(text) is not { } price)
            {
                return Refused(ActionReason.Invalid, AiPricesRefusedText);
            }

            amounts.Add(price);
        }

        return SaveSetting(() => settings.SaveAiPrices(AiPriceList.Of(amounts)), AiPricesSavedText);
    }

    /// <summary>
    /// Stores the Claude API key in the key store (job 1087, replacing an earlier one). What
    /// <see cref="AiKeyNames.IsValidKey"/> rejects is Refused with <see cref="AiKeyRefusedText"/> (never echoing it); no
    /// store gives <see cref="DesktopText.AiNoKeyStoreText"/>, a store that refuses writes in this run
    /// <see cref="AiSharedHostText"/>, a failed write <see cref="AiKeyNotSavedText"/>. The key is never written to a file
    /// or a log.
    /// </summary>
    public Task<ActionResult> SaveAiKey(string key) => Run(() => SaveAiKeyNow(key), refresh: false);

    private ActionResult SaveAiKeyNow(string key)
    {
        if (state.ClaudeKey is not { IsSupported: true } store)
        {
            return Refused(ActionReason.NoKeys, DesktopText.AiNoKeyStoreText);
        }

        if (!AiKeyNames.IsValidKey(key))
        {
            return Refused(ActionReason.Invalid, AiKeyRefusedText);
        }

        if (store.WriteRefusal is not null)
        {
            return Refused(ActionReason.NoKeys, AiSharedHostText);
        }

        try
        {
            store.Write(key);
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, AiKeyNotSavedText);
        }

        return new ActionResult(ActionKind.Done, ActionReason.None, AiKeySavedText);
    }

    /// <summary>
    /// Removes the Claude API key from the key store (job 1087) once <paramref name="confirmed"/>. Done with
    /// <see cref="AiKeyRemovedText"/>, or Done/Unchanged with <see cref="AiNoKeyText"/> when none was stored; no store
    /// gives <see cref="DesktopText.AiNoKeyStoreText"/>, a failed delete <see cref="AiKeyNotRemovedText"/>.
    /// </summary>
    public Task<ActionResult> RemoveAiKey(Confirmation? confirmed) =>
        Run(() => RemoveAiKeyNow(confirmed), refresh: false);

    private ActionResult RemoveAiKeyNow(Confirmation? confirmed)
    {
        if (confirmed is null)
        {
            return Refused(ActionReason.NotConfirmed, NotConfirmedText);
        }

        if (state.ClaudeKey is not { IsSupported: true } store)
        {
            return Refused(ActionReason.NoKeys, DesktopText.AiNoKeyStoreText);
        }

        bool removed;
        try
        {
            removed = store.Delete();
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, AiKeyNotRemovedText);
        }

        return removed
            ? new ActionResult(ActionKind.Done, ActionReason.None, AiKeyRemovedText)
            : new ActionResult(ActionKind.Done, ActionReason.Unchanged, AiNoKeyText);
    }

    /// <summary>
    /// Sends the AI request the user just agreed to in <c>AiRequestDialog</c> (job 1087): <paramref name="preview"/> as
    /// it was shown, once. Without a <paramref name="confirmed"/> nothing is sent. It can take minutes, so it doesn't
    /// hold the busy flag of the other actions. Never throws.
    /// </summary>
    public async Task<AiResult> SendAiRequest(Confirmation? confirmed, AiPreview preview)
    {
        if (confirmed is null)
        {
            return new AiResult(AiRefusal.NotConfirmed);
        }

        if (state.Ai is not { } ai)
        {
            return new AiResult(AiRefusal.Off);
        }

        return await ai.SendAsync(preview);
    }

    // One settings.json write: Done with doneText, or the settings errors of SetFetchTitles.
    private static ActionResult SaveSetting(Action save, string doneText)
    {
        try
        {
            save();
        }
        catch (SettingsTooLargeException)
        {
            return Refused(ActionReason.Invalid, SettingsNotSavedText);
        }
        catch (SettingsStoreException)
        {
            return Failed(ActionReason.Unreadable, SettingsNotSavedText);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return Failed(ActionReason.WriteFailed, SettingsNotSavedText);
        }

        return new ActionResult(ActionKind.Done, ActionReason.None, doneText);
    }

    /// <summary>
    /// Stores the theme (job 341, <c>"appearance":{"theme":…}</c> in <c>settings.json</c>, every other property kept).
    /// Done with <see cref="ThemeSystemText"/>, <see cref="ThemeLightText"/>, <see cref="ThemeDarkText"/> or
    /// <see cref="ThemeCreamText"/>; a file that can't be read, would be too large or can't be written is not changed:
    /// Refused or Failed with <see cref="SettingsNotSavedText"/>.
    /// </summary>
    public Task<ActionResult> SetTheme(AppTheme theme) => Run(() => SetThemeNow(theme));

    private ActionResult SetThemeNow(AppTheme theme)
    {
        try
        {
            settings.SaveTheme(theme);
        }
        catch (SettingsTooLargeException)
        {
            return Refused(ActionReason.Invalid, SettingsNotSavedText);
        }
        catch (SettingsStoreException)
        {
            return Failed(ActionReason.Unreadable, SettingsNotSavedText);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return Failed(ActionReason.WriteFailed, SettingsNotSavedText);
        }

        return new ActionResult(ActionKind.Done, ActionReason.None, ThemeText(theme));
    }

    /// <summary>
    /// Stores the theme choice (job 579): a built-in one as <see cref="SetTheme(AppTheme)"/>, a custom one as
    /// <c>custom:&lt;slug&gt;</c> once its file can be read (else Refused/<see cref="ActionReason.Missing"/> with
    /// <see cref="ThemeMissingText"/>, nothing written), and (job 580) a preset as <c>preset:&lt;slug&gt;</c> once the
    /// app ships it (else the same Refused answer; nothing is written under <c>themes/</c>). Done with
    /// <see cref="CustomThemeText"/>; settings that can't be saved are Refused or Failed with
    /// <see cref="SettingsNotSavedText"/>.
    /// </summary>
    public Task<ActionResult> SetTheme(ThemeChoice choice) => Run(() => SetThemeChoiceNow(choice));

    private ActionResult SetThemeChoiceNow(ThemeChoice choice)
    {
        if (choice.Slug is not { } slug)
        {
            return SetThemeNow(choice.BuiltIn);
        }

        if (choice.IsPreset)
        {
            if (ThemePresets.Find(slug) is not { } preset)
            {
                return Refused(ActionReason.Missing, ThemeMissingText);
            }

            return Choose(ThemeChoice.Preset(slug))
                ?? new ActionResult(ActionKind.Done, ActionReason.None, CustomThemeText(preset.Name), name: slug);
        }

        if (themes.Read(slug) is not { } theme)
        {
            return Refused(ActionReason.Missing, ThemeMissingText);
        }

        return ChooseSaved(theme) ?? new ActionResult(ActionKind.Done, ActionReason.None, CustomThemeText(theme.Name), name: slug);
    }

    /// <summary>
    /// Writes a new custom theme (job 579) named <paramref name="name"/> under a free slug made from it, holding only the
    /// colours that differ from <paramref name="baseTheme"/>, and makes it the chosen theme. A name that is not 1 to 60
    /// characters after trimming is Refused with <see cref="ThemeNameInvalidText"/>; an unreadable
    /// <c>settings.json</c> is Failed with <see cref="SettingsNotSavedText"/>; both write nothing. A theme that can't be
    /// written is Failed with <see cref="ThemeNotSavedText"/>. Done with <see cref="CustomThemeText"/> and the new slug
    /// as <see cref="ActionResult.Name"/>.
    /// </summary>
    public Task<ActionResult> CreateTheme(
        string name,
        AppTheme baseTheme,
        IReadOnlyDictionary<string, string> colours,
        IReadOnlyDictionary<string, string> cardColours) =>
        Run(() => CreateThemeNow(name, baseTheme, colours, cardColours));

    private ActionResult CreateThemeNow(
        string name,
        AppTheme baseTheme,
        IReadOnlyDictionary<string, string> colours,
        IReadOnlyDictionary<string, string> cardColours)
    {
        if (ThemeStore.CheckedName(name) is null)
        {
            return Refused(ActionReason.Invalid, ThemeNameInvalidText);
        }

        if (SettingsUnreadable() is { } unreadable)
        {
            return unreadable;
        }

        CustomTheme theme;
        try
        {
            theme = themes.Create(name, baseTheme, colours, cardColours);
        }
        catch (ArgumentException)
        {
            return Refused(ActionReason.Invalid, ThemeNameInvalidText);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return Failed(ActionReason.WriteFailed, ThemeNotSavedText);
        }

        return ChooseSaved(theme) ?? new ActionResult(ActionKind.Done, ActionReason.None, CustomThemeText(theme.Name), name: theme.Slug);
    }

    /// <summary>
    /// Writes the custom theme <paramref name="slug"/> (job 579) anew with <paramref name="name"/>, its base and only
    /// the colours that differ from it, and makes it the chosen theme. Refused with <see cref="ThemeNameInvalidText"/>
    /// for a bad name and with <see cref="ThemeMissingText"/> when the theme can't be read; otherwise like
    /// <see cref="CreateTheme"/>.
    /// </summary>
    public Task<ActionResult> SaveTheme(
        string slug,
        string name,
        AppTheme baseTheme,
        IReadOnlyDictionary<string, string> colours,
        IReadOnlyDictionary<string, string> cardColours) =>
        Run(() => SaveThemeNow(slug, name, baseTheme, colours, cardColours));

    private ActionResult SaveThemeNow(
        string slug,
        string name,
        AppTheme baseTheme,
        IReadOnlyDictionary<string, string> colours,
        IReadOnlyDictionary<string, string> cardColours)
    {
        if (ThemeStore.CheckedName(name) is null)
        {
            return Refused(ActionReason.Invalid, ThemeNameInvalidText);
        }

        if (themes.Read(slug) is null)
        {
            return Refused(ActionReason.Missing, ThemeMissingText);
        }

        if (SettingsUnreadable() is { } unreadable)
        {
            return unreadable;
        }

        CustomTheme theme;
        try
        {
            theme = themes.Save(slug, name, baseTheme, colours, cardColours);
        }
        catch (ArgumentException)
        {
            return Refused(ActionReason.Invalid, ThemeNameInvalidText);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return Failed(ActionReason.WriteFailed, ThemeNotSavedText);
        }

        return ChooseSaved(theme) ?? new ActionResult(ActionKind.Done, ActionReason.None, CustomThemeText(theme.Name), name: slug);
    }

    /// <summary>
    /// Renames the custom theme <paramref name="slug"/> (job 579): the name in its file changes; its slug, file, base and
    /// colours stay, and so does the chosen theme. Refused with <see cref="ThemeNameInvalidText"/> or
    /// <see cref="ThemeMissingText"/>, Failed with <see cref="ThemeNotSavedText"/>; Done with
    /// <see cref="ThemeRenamedText"/>.
    /// </summary>
    public Task<ActionResult> RenameTheme(string slug, string name) => Run(() => RenameThemeNow(slug, name));

    private ActionResult RenameThemeNow(string slug, string name)
    {
        if (ThemeStore.CheckedName(name) is null)
        {
            return Refused(ActionReason.Invalid, ThemeNameInvalidText);
        }

        CustomTheme renamed;
        try
        {
            renamed = themes.Rename(slug, name);
        }
        catch (FileNotFoundException)
        {
            return Refused(ActionReason.Missing, ThemeMissingText);
        }
        catch (ArgumentException)
        {
            return Refused(ActionReason.Invalid, ThemeNameInvalidText);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return Failed(ActionReason.WriteFailed, ThemeNotSavedText);
        }

        return new ActionResult(ActionKind.Done, ActionReason.None, ThemeRenamedText(renamed.Name), name: slug);
    }

    /// <summary>
    /// Deletes the custom theme file <paramref name="slug"/> (job 579) once the user <paramref name="confirmed"/> it
    /// (else Refused/<see cref="ActionReason.NotConfirmed"/>). <c>settings.json</c> is never written: a deleted chosen
    /// theme shows System. Refused with <see cref="ThemeMissingText"/> when there is no such theme, Failed with
    /// <see cref="ThemeNotDeletedText"/>; Done with <see cref="ThemeDeletedText"/>.
    /// </summary>
    public Task<ActionResult> DeleteTheme(string slug, Confirmation? confirmed) => Run(() => DeleteThemeNow(slug, confirmed));

    private ActionResult DeleteThemeNow(string slug, Confirmation? confirmed)
    {
        if (confirmed is null)
        {
            return Refused(ActionReason.NotConfirmed, NotConfirmedText);
        }

        string name = themes.Read(slug)?.Name ?? slug;
        try
        {
            themes.Delete(slug);
        }
        catch (Exception e) when (e is FileNotFoundException || e is ArgumentException)
        {
            return Refused(ActionReason.Missing, ThemeMissingText);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return Failed(ActionReason.WriteFailed, ThemeNotDeletedText);
        }

        return new ActionResult(ActionKind.Done, ActionReason.None, ThemeDeletedText(name), name: slug);
    }

    /// <summary>The Done text of a chosen custom theme (raw name): <c>Theme: &lt;name&gt;.</c></summary>
    public static string CustomThemeText(string name) => $"Theme: {name}.";

    /// <summary>The Done text of <see cref="RenameTheme"/> (raw name).</summary>
    public static string ThemeRenamedText(string name) => $"Renamed theme to {name}.";

    /// <summary>The Done text of <see cref="DeleteTheme"/> (raw name).</summary>
    public static string ThemeDeletedText(string name) => $"Deleted theme {name}.";

    // Null when settings.json can be read; else Failed with SettingsNotSavedText, so nothing is written.
    private ActionResult? SettingsUnreadable()
    {
        try
        {
            settings.ReadThemeChoice();
            return null;
        }
        catch (SettingsStoreException)
        {
            return Failed(ActionReason.Unreadable, SettingsNotSavedText);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return Failed(ActionReason.Unreadable, SettingsNotSavedText);
        }
    }

    // Stores the custom theme as the chosen one; null when done, else the Refused or Failed answer.
    private ActionResult? ChooseSaved(CustomTheme theme) => Choose(ThemeChoice.Custom(theme.Slug));

    // Stores the choice; null when done, else the Refused or Failed answer.
    private ActionResult? Choose(ThemeChoice choice)
    {
        try
        {
            settings.SaveThemeChoice(choice);
            return null;
        }
        catch (SettingsTooLargeException)
        {
            return Refused(ActionReason.Invalid, SettingsNotSavedText);
        }
        catch (SettingsStoreException)
        {
            return Failed(ActionReason.Unreadable, SettingsNotSavedText);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return Failed(ActionReason.WriteFailed, SettingsNotSavedText);
        }
    }

    /// <summary>
    /// Stores the sidebar layout (job 490, <c>"sidebars"</c> in <c>settings.json</c>, every other property kept) without
    /// a refresh: no note or todo changes. Done with an empty text; a width out of bounds is Refused, a file that can't be
    /// read, would be too large or can't be written is not changed: Refused or Failed, all with
    /// <see cref="SidebarsNotSavedText"/>.
    /// </summary>
    public Task<ActionResult> SetSidebars(SidebarLayout layout) => Run(() => SetSidebarsNow(layout), refresh: false);

    private ActionResult SetSidebarsNow(SidebarLayout layout)
    {
        try
        {
            settings.SaveSidebars(layout);
        }
        catch (ArgumentException)
        {
            return Refused(ActionReason.Invalid, SidebarsNotSavedText);
        }
        catch (SettingsTooLargeException)
        {
            return Refused(ActionReason.Invalid, SidebarsNotSavedText);
        }
        catch (SettingsStoreException)
        {
            return Failed(ActionReason.Unreadable, SidebarsNotSavedText);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return Failed(ActionReason.WriteFailed, SidebarsNotSavedText);
        }

        return new ActionResult(ActionKind.Done, ActionReason.None, string.Empty);
    }

    /// <summary>
    /// Stores the layout (jobs 806 and 1156, <c>"split"</c> in <c>settings.json</c>, every other property kept), or removes
    /// it for null, without a refresh: no note or todo changes. Never Busy: it waits for a running action's write, and an
    /// action started meanwhile waits for it (job 1158). Done with an empty text; an empty name, an equal pair or a pane
    /// without a note and a page is Refused, a file that can't be read, would be too large or can't be written is not
    /// changed: Refused or Failed, all with <see cref="SplitNotSavedText"/>.
    /// </summary>
    public Task<ActionResult> SetSplit(SplitLayout? layout) => Write(() => SetSplitNow(layout));

    private ActionResult SetSplitNow(SplitLayout? layout)
    {
        try
        {
            settings.SaveSplit(layout);
        }
        catch (ArgumentException)
        {
            return Refused(ActionReason.Invalid, SplitNotSavedText);
        }
        catch (SettingsTooLargeException)
        {
            return Refused(ActionReason.Invalid, SplitNotSavedText);
        }
        catch (SettingsStoreException)
        {
            return Failed(ActionReason.Unreadable, SplitNotSavedText);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return Failed(ActionReason.WriteFailed, SplitNotSavedText);
        }

        return new ActionResult(ActionKind.Done, ActionReason.None, string.Empty);
    }

    /// <summary>
    /// Stores the folded sections of the left notes sidebar (job 696, <c>"sidebarFolds"</c> in <c>settings.json</c>,
    /// every other property kept) without a refresh. Done with an empty text; a file that can't be read, would be too
    /// large or can't be written is not changed: Refused or Failed, all with <see cref="SidebarFoldsNotSavedText"/>.
    /// </summary>
    public Task<ActionResult> SetSidebarFolds(IReadOnlyCollection<SidebarSection> folded) =>
        Run(() => SetSidebarFoldsNow(folded), refresh: false);

    private ActionResult SetSidebarFoldsNow(IReadOnlyCollection<SidebarSection> folded)
    {
        try
        {
            settings.SaveSidebarFolds(folded);
        }
        catch (ArgumentException)
        {
            return Refused(ActionReason.Invalid, SidebarFoldsNotSavedText);
        }
        catch (SettingsTooLargeException)
        {
            return Refused(ActionReason.Invalid, SidebarFoldsNotSavedText);
        }
        catch (SettingsStoreException)
        {
            return Failed(ActionReason.Unreadable, SidebarFoldsNotSavedText);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return Failed(ActionReason.WriteFailed, SidebarFoldsNotSavedText);
        }

        return new ActionResult(ActionKind.Done, ActionReason.None, string.Empty);
    }

    /// <summary>
    /// Stores the key bindings (job 688, <c>"keyBindings"</c> in <c>settings.json</c>, only non-default entries, every
    /// other property kept) without a refresh: no note or todo changes. Done with an empty text; a map with a reserved
    /// key or a clash is Refused, a file that can't be read, would be too large or can't be written is not changed:
    /// Refused or Failed, all with <see cref="KeyBindingsNotSavedText"/>.
    /// </summary>
    public Task<ActionResult> SetKeyBindings(KeyBindingMap map) => Run(() => SetKeyBindingsNow(map), refresh: false);

    private ActionResult SetKeyBindingsNow(KeyBindingMap map)
    {
        try
        {
            settings.SaveKeyBindings(map);
        }
        catch (ArgumentException)
        {
            return Refused(ActionReason.Invalid, KeyBindingsNotSavedText);
        }
        catch (SettingsTooLargeException)
        {
            return Refused(ActionReason.Invalid, KeyBindingsNotSavedText);
        }
        catch (SettingsStoreException)
        {
            return Failed(ActionReason.Unreadable, KeyBindingsNotSavedText);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return Failed(ActionReason.WriteFailed, KeyBindingsNotSavedText);
        }

        return new ActionResult(ActionKind.Done, ActionReason.None, string.Empty);
    }

    /// <summary>The Done text for <paramref name="theme"/>.</summary>
    public static string ThemeText(AppTheme theme) => theme switch
    {
        AppTheme.Light => ThemeLightText,
        AppTheme.Dark => ThemeDarkText,
        AppTheme.Cream => ThemeCreamText,
        _ => ThemeSystemText,
    };

    /// <summary>The notification and result text for a screenshot that was not stored: <c>Screenshot not saved: &lt;reason&gt;.</c></summary>
    public static string ScreenshotNotSavedText(string reason) => $"Screenshot not saved: {reason}.";

    /// <summary>
    /// The screenshot hotkey (job 260): refuses a sensitive inbox first (<see cref="CaptureSensitiveText"/>, no
    /// key-store call, no area picker), then lets the user pick a screen area through <see cref="IScreenCapture"/>.
    /// Cancelled: Done/<see cref="ActionReason.Unchanged"/>, nothing written or shown. Else the PNG is stored as
    /// <c>screenshot-yyyyMMdd-HHmmss.png</c> (local clock) through <see cref="ScreenshotInbox.Add(NoteStore, NoteAttachments, string, byte[], DateTime)"/>
    /// and the result is shown as one notification: <see cref="ScreenshotAddedText"/> or
    /// <see cref="ScreenshotNotSavedText"/>. Never throws.
    /// </summary>
    public async Task<ActionResult> CaptureScreenshot()
    {
        ActionResult result;
        try
        {
            if (notes.TryFindSensitive(Inbox.NoteName, out _))
            {
                result = Refused(ActionReason.Exists, CaptureSensitiveText);
                Notify(result.Text);
                return result;
            }

            if (screenCapture is null)
            {
                result = Refused(ActionReason.Invalid, ScreenshotNotSavedText(ScreenshotNoCaptureReason));
                Notify(result.Text);
                return result;
            }

            byte[]? bytes = await screenCapture.CaptureAreaAsync().ConfigureAwait(false);
            if (bytes is null || bytes.Length == 0)
            {
                return new ActionResult(ActionKind.Done, ActionReason.Unchanged, string.Empty);
            }

            result = await Run(() => StoreScreenshotNow(ScreenshotInbox.HotkeyName(localNow()), bytes, false))
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The area picker failed (StoreScreenshotNow catches its own errors).
            result = Failed(ActionReason.WriteFailed, ScreenshotNotSavedText(ScreenshotNoCaptureReason));
        }

        if (result.Reason == ActionReason.Busy)
        {
            result = Refused(ActionReason.Busy, ScreenshotNotSavedText(ScreenshotBusyReason));
        }

        Notify(result.Text);
        return result;
    }

    /// <summary>
    /// Imports a new image from the watched screenshot folder (job 260) as an attachment of <c>inbox</c> under its
    /// <see cref="NoteAttachments.CleanName"/>, with the same inbox line as <see cref="CaptureScreenshot"/>; the source
    /// file stays. A path that is not a direct child of the saved folder, a name starting with <c>.</c>, another
    /// extension than <see cref="ScreenshotFolderWatcher.Extensions"/>, a link or a missing file is
    /// Refused/<see cref="ActionReason.Missing"/> (<see cref="ScreenshotIgnoredText"/>) and shows nothing. A file that
    /// can't be read (<see cref="ActionReason.Locked"/>), isn't a whole image (<see cref="ActionReason.Unreadable"/>) or
    /// meets another running action (<see cref="ActionReason.Busy"/>) may work later: those show their
    /// <see cref="ScreenshotNotSavedText"/> only when <paramref name="lastTry"/>. Every other result is shown.
    /// </summary>
    public async Task<ActionResult> ImportScreenshot(string path, bool lastTry = true)
    {
        ActionResult result = await Run(() => ImportScreenshotNow(path)).ConfigureAwait(false);
        if (result.Reason == ActionReason.Busy)
        {
            result = Refused(ActionReason.Busy, ScreenshotNotSavedText(ScreenshotBusyReason));
        }

        bool quiet = result.Reason == ActionReason.Missing
            || (result.Kind != ActionKind.Done && ScreenshotFolderWatcher.IsRetryable(result.Reason) && !lastTry);
        if (!quiet)
        {
            Notify(result.Text);
        }

        return result;
    }

    /// <summary>
    /// Saves the watched screenshot folder (job 260, <c>"screenshots":{"folder":…}</c>, every other property kept).
    /// The trimmed text must be a fully qualified path without control characters
    /// (<see cref="ScreenshotFolderNotAbsoluteText"/>), at most <see cref="SettingsStore.MaxScreenshotFolderLength"/>
    /// characters (<see cref="ScreenshotFolderTooLongText"/>), an existing folder (<see cref="ScreenshotFolderMissingText"/>)
    /// and not the Context folder or inside it (<see cref="ScreenshotFolderInsideText"/>); each refusal writes nothing.
    /// Done: <see cref="ScreenshotFolderSavedText"/> and a refresh, which restarts the watcher. Settings errors as in
    /// <see cref="SetFetchTitles"/>.
    /// </summary>
    public Task<ActionResult> SetScreenshotFolder(string folder) => Run(() => SetScreenshotFolderNow(folder));

    /// <summary>
    /// Removes the watched screenshot folder (every other property kept); Done with
    /// <see cref="ScreenshotFolderRemovedText"/> and a refresh, which stops the watcher. None set:
    /// Done/<see cref="ActionReason.Unchanged"/>, nothing written. Settings errors as in <see cref="SetFetchTitles"/>.
    /// </summary>
    public Task<ActionResult> ClearScreenshotFolder() => Run(ClearScreenshotFolderNow);

    private ActionResult SetScreenshotFolderNow(string folder)
    {
        string trimmed = (folder ?? string.Empty).Trim();
        if (trimmed.Length > SettingsStore.MaxScreenshotFolderLength)
        {
            return Refused(ActionReason.Invalid, ScreenshotFolderTooLongText);
        }

        if (!SettingsStore.IsValidScreenshotFolder(trimmed))
        {
            return Refused(ActionReason.Invalid, ScreenshotFolderNotAbsoluteText);
        }

        if (!Directory.Exists(trimmed))
        {
            return Refused(ActionReason.Missing, ScreenshotFolderMissingText);
        }

        try
        {
            // Contains resolves links, so a link that leads into the data folder counts as inside.
            if (notes.Contains(trimmed))
            {
                return Refused(ActionReason.Invalid, ScreenshotFolderInsideText);
            }

            settings.SaveScreenshotFolder(trimmed);
        }
        catch (SettingsTooLargeException)
        {
            return Refused(ActionReason.Invalid, SettingsNotSavedText);
        }
        catch (SettingsStoreException)
        {
            return Failed(ActionReason.Unreadable, SettingsNotSavedText);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException)
        {
            return Failed(ActionReason.WriteFailed, SettingsNotSavedText);
        }

        return new ActionResult(ActionKind.Done, ActionReason.None, ScreenshotFolderSavedText);
    }

    /// <summary>
    /// Remembers the backup folder (job 1079, <c>"backup":{"folder":…}</c>, the time of the last backup and every other
    /// property kept). It must exist (<see cref="BackupFolderGoneText"/>) and must not be the Context folder or inside
    /// it, also through a link (<see cref="BackupFolderInsideText"/>); each refusal writes nothing. Done:
    /// <see cref="BackupFolderSavedText"/>. Settings errors as in <see cref="SetFetchTitles"/>.
    /// </summary>
    public Task<ActionResult> SetBackupFolder(string folder) => Run(() => SetBackupFolderNow(folder), refresh: false);

    /// <summary>
    /// Backs up the open graph as one ZIP in the remembered folder (job 1079, <see cref="GraphBackup.WriteBackup"/>)
    /// and stores the time as the last backup. The folder is checked again first, as in <see cref="SetBackupFolder"/>,
    /// and stays remembered when it is refused. No sealed note is opened and the key store is not asked. Done with
    /// <see cref="BackedUpText"/>, which also says when the time could not be stored; otherwise no ZIP is left. No
    /// folder remembered: Refused/<see cref="ActionReason.Missing"/>.
    /// </summary>
    public Task<ActionResult> BackUpNow() => Run(BackUpGraphNow, refresh: false);

    private ActionResult SetBackupFolderNow(string folder)
    {
        if (!SettingsStore.IsValidScreenshotFolder(folder ?? string.Empty))
        {
            return Refused(ActionReason.Invalid, BackupFolderInvalidText);
        }

        if (BackupFolderRefusal(GraphBackup.CheckFolder(notes, folder!)) is { } refused)
        {
            return refused;
        }

        try
        {
            settings.SaveBackupFolder(folder!);
        }
        catch (SettingsTooLargeException)
        {
            return Refused(ActionReason.Invalid, SettingsNotSavedText);
        }
        catch (SettingsStoreException)
        {
            return Failed(ActionReason.Unreadable, SettingsNotSavedText);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return Failed(ActionReason.WriteFailed, SettingsNotSavedText);
        }

        return new ActionResult(ActionKind.Done, ActionReason.None, BackupFolderSavedText);
    }

    private static ActionResult? BackupFolderRefusal(GraphBackupKind kind) => kind switch
    {
        GraphBackupKind.FolderInside => Refused(ActionReason.Invalid, BackupFolderInsideText),
        GraphBackupKind.FolderGone => Refused(ActionReason.Missing, BackupFolderGoneText),
        _ => null,
    };

    private ActionResult BackUpGraphNow()
    {
        BackupSetting? stored;
        try
        {
            stored = settings.ReadBackup();
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return Failed(ActionReason.Unreadable, BackupSettingsUnreadableText);
        }

        if (stored is null)
        {
            return Refused(ActionReason.Missing, BackupNoFolderText);
        }

        DateTime now = localNow();
        GraphBackupResult backup = GraphBackup.WriteBackup(
            notes, stored.Folder, state.ActiveGraph, now, JournalDirectory.RealPaths, BeforeBackupRead, BeforeBackupMove);
        if (BackupFolderRefusal(backup.Kind) is { } refused)
        {
            return refused;
        }

        switch (backup.Kind)
        {
            case GraphBackupKind.Done:
                break;
            case GraphBackupKind.Unreadable:
                return Failed(ActionReason.Unreadable, backup.Unreadable.Length == 0
                    ? BackupRootUnreadableText
                    : BackupUnreadableText(backup.Unreadable));
            case GraphBackupKind.KeptChanging:
                return Failed(ActionReason.WriteFailed, BackupKeptChangingText);
            default:
                return Failed(ActionReason.WriteFailed, BackupNotWrittenText);
        }

        bool timeSaved;
        try
        {
            settings.SaveBackupTime(now.ToUniversalTime());
            timeSaved = true;
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            // The ZIP is complete and stays; the text says that the time was not stored.
            timeSaved = false;
        }

        return new ActionResult(ActionKind.Done, ActionReason.None, BackedUpText(backup, timeSaved));
    }

    /// <summary>The red text for a file or folder of the graph that can't be read; <paramref name="path"/> is raw.</summary>
    internal static string BackupUnreadableText(string path) => $"Can't read {path}. No backup was made.";

    /// <summary>What a done backup says: the file, what was left out, the sealed notes and an unsaved time.</summary>
    internal static string BackedUpText(GraphBackupResult backup, bool timeSaved)
    {
        List<string> parts = [$"Backed up {backup.Files} {(backup.Files == 1 ? "file" : "files")} to {backup.FileName}."];
        if (backup.Links > 0)
        {
            parts.Add(backup.Links == 1 ? "1 link was left out." : $"{backup.Links} links were left out.");
        }

        if (backup.RecoveryFiles > 0)
        {
            parts.Add(backup.RecoveryFiles == 1
                ? "1 recovery file was left out: it can hold the plain text of a sensitive note."
                : $"{backup.RecoveryFiles} recovery files were left out: they can hold the plain text of a sensitive note.");
        }

        if (backup.HasSealed)
        {
            parts.Add(BackupSealedText);
        }

        if (!timeSaved)
        {
            parts.Add(SettingsNotSavedText);
        }

        return string.Join(' ', parts);
    }

    /// <summary>
    /// Checks the backup <paramref name="zip"/> for a restore into <paramref name="folder"/> (job 1088,
    /// <see cref="GraphRestore.Check"/>): reads the whole ZIP and writes nothing. Done/<c>Unchanged</c> with
    /// <see cref="RestoreCountsText"/>, else the reason and no check. Runs outside the one-at-a-time gate, as a large ZIP
    /// takes a while: no other action, such as a save, is refused because of it. Never refreshes and never throws.
    /// </summary>
    public async Task<RestorePreview> CheckBackup(string zip, string folder)
    {
        try
        {
            return await Task.Run(() => CheckBackupNow(zip, folder));
        }
        catch (Exception)
        {
            return new RestorePreview(Failed(ActionReason.Unreadable, RestoreCheckFailedText), null, [], string.Empty);
        }
    }

    /// <summary>
    /// Restores the files <paramref name="check"/> found into its folder (job 1088,
    /// <see cref="GraphRestore.RestoreBackup"/>) and registers it as the graph <paramref name="name"/>, only with the
    /// user's <paramref name="confirmed"/>. The open graph and the saved choice stay as they are. Done with
    /// <see cref="RestoredText"/>; otherwise nothing is left in the folder, except when only the registration failed:
    /// the text then says to add the folder under Graphs. No refresh: Settings reloads its own sections.
    /// </summary>
    public async Task<RestoreReport> RestoreGraph(GraphRestoreCheck check, string name, Confirmation? confirmed)
    {
        bool nameRefused = false;
        ActionResult result = await Run(() => RestoreGraphNow(check, name, confirmed, out nameRefused), refresh: false);
        return new RestoreReport(result, nameRefused || result.Reason == ActionReason.Busy);
    }

    private RestorePreview CheckBackupNow(string zip, string folder)
    {
        if (GraphsOrNull() is not { } graphs)
        {
            return new RestorePreview(Refused(ActionReason.Unreadable, GraphRegistry.UnreadableText), null, [], string.Empty);
        }

        GraphRestoreCheck check = GraphRestore.Check(zip, folder, graphs, RestoreOptions);
        if (check.Kind != GraphRestoreKind.Done)
        {
            return new RestorePreview(RestoreRefusal(check.Kind, check.Refusal), null, [], string.Empty);
        }

        return new RestorePreview(
            new ActionResult(ActionKind.Done, ActionReason.Unchanged, RestoreCountsText(check.Files, check.Bytes)),
            check,
            [.. check.Problems.Select(RestoreProblemText)],
            RestoredGraphName(zip, graphs.Read()));
    }

    private ActionResult RestoreGraphNow(GraphRestoreCheck check, string name, Confirmation? confirmed, out bool nameRefused)
    {
        nameRefused = false;
        if (confirmed is null)
        {
            return Refused(ActionReason.NotConfirmed, RestoreNotConfirmedText);
        }

        if (GraphsOrNull() is not { } graphs)
        {
            return Refused(ActionReason.Unreadable, GraphRegistry.UnreadableText);
        }

        GraphRestoreResult restored = GraphRestore.RestoreBackup(check, name, graphs, RestoreOptions);
        nameRefused = restored.Kind == GraphRestoreKind.NameRefused;
        if (restored.Kind != GraphRestoreKind.Done)
        {
            ActionResult refused = RestoreRefusal(restored.Kind, restored.Refusal);
            return restored.Remains
                ? new ActionResult(refused.Kind, refused.Reason, $"{refused.Text} {RestoreRemainsText}")
                : refused;
        }

        ActionResult registered = RegisterNow(name, check.Folder, RestoredText(restored, name));
        return registered.Kind == ActionKind.Done
            ? registered
            : Failed(ActionReason.WriteFailed, RestoredText(restored, name, registered.Text));
    }

    // Why nothing was restored; refusal is the registry's own text.
    private static ActionResult RestoreRefusal(GraphRestoreKind kind, string refusal) => kind switch
    {
        GraphRestoreKind.NotZip => Refused(ActionReason.Unreadable, RestoreNotZipText),
        GraphRestoreKind.NothingToRestore => Refused(ActionReason.Invalid, RestoreNothingText),
        GraphRestoreKind.NameRefused or GraphRestoreKind.FolderRefused => Refused(ActionReason.Invalid, refusal),
        GraphRestoreKind.FolderNotEmpty => Refused(ActionReason.Invalid, RestoreNotEmptyText),
        GraphRestoreKind.FolderUnreadable => Refused(ActionReason.Unreadable, RestoreFolderUnreadableText),
        GraphRestoreKind.TooLarge => Refused(ActionReason.Invalid, RestoreTooLargeText),
        GraphRestoreKind.NoRoom => Failed(ActionReason.WriteFailed, RestoreNoRoomText),
        GraphRestoreKind.Changed => Refused(ActionReason.ChangedOnDisk, RestoreChangedText),
        _ => Failed(ActionReason.WriteFailed, RestoreNotWrittenText),
    };

    /// <summary><c>12 files, 3.4 MB unpacked</c>.</summary>
    internal static string RestoreCountsText(int files, long bytes)
    {
        string[] units = ["KB", "MB", "GB"];
        double size = bytes;
        int unit = -1;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        string shown = unit < 0
            ? (bytes == 1 ? "1 byte" : $"{bytes.ToString(CultureInfo.InvariantCulture)} bytes")
            : $"{size.ToString("0.0", CultureInfo.InvariantCulture)} {units[unit]}";
        return $"{FilesText(files)}, {shown} unpacked";
    }

    private static string FilesText(int files) => files == 1 ? "1 file" : $"{files.ToString(CultureInfo.InvariantCulture)} files";

    /// <summary>The line of an entry that is left out; its name is raw.</summary>
    internal static string RestoreProblemText(RestoreProblem problem)
    {
        string reason = problem.Kind switch
        {
            RestoreProblemKind.Name => "the name is not allowed",
            RestoreProblemKind.Special => "it is a link or another special file",
            RestoreProblemKind.Excluded => "a backup never holds this file",
            RestoreProblemKind.Duplicate => "an earlier file has the same place",
            _ => "it is damaged",
        };
        return $"{(problem.Name.Length == 0 ? "(no name)" : problem.Name)}: {reason}";
    }

    /// <summary>
    /// What a done restore says: the files, what was left out, the emptied folder settings and the sealed notes;
    /// <paramref name="notAdded"/> is the registry's text when the folder could not be registered.
    /// </summary>
    internal static string RestoredText(GraphRestoreResult restored, string name, string? notAdded = null)
    {
        List<string> parts = notAdded is null
            ? [$"Restored {FilesText(restored.Files)} as graph {name}."]
            : [$"Restored {FilesText(restored.Files)}, but graph {name} was not added: {notAdded} {RestoreAddFolderText}"];
        if (restored.LeftOut > 0)
        {
            parts.Add($"{FilesText(restored.LeftOut)} {(restored.LeftOut == 1 ? "was" : "were")} left out.");
        }

        if (restored.Paths != RestoredPaths.None)
        {
            parts.Add(restored.Paths == RestoredPaths.Emptied ? RestorePathsEmptiedText : RestorePathsUnreadableText);
        }

        if (restored.HasSealed)
        {
            parts.Add(BackupSealedText);
        }

        return string.Join(' ', parts);
    }

    /// <summary>
    /// A free name for the graph restored from <paramref name="zip"/> (job 1088): <c>&lt;graph&gt;-restored</c> when the
    /// file is named as <see cref="GraphBackup.WriteBackup"/> names it, else <c>restored</c>; while <paramref name="graphs"/>
    /// has it (ignoring case) <c>-2</c>, <c>-3</c> and so on follows. <c>&lt;graph&gt;</c> is cut so the name fits.
    /// </summary>
    internal static string RestoredGraphName(string zip, GraphFile graphs)
    {
        Match backup = BackupZipName.Match(Path.GetFileName(zip));
        string graph = backup.Success ? backup.Groups[1].Value : string.Empty;
        for (int number = 1; ; number++)
        {
            string ending = (graph.Length > 0 ? "-restored" : "restored")
                + (number == 1 ? string.Empty : "-" + number.ToString(CultureInfo.InvariantCulture));
            string name = graph[..Math.Min(graph.Length, GraphRegistry.MaxNameLength - ending.Length)] + ending;
            if (graphs.Find(name) is null)
            {
                return name;
            }
        }
    }

    // Context-<graph>-<yyyy-MM-dd>-<HHmm>.zip, or with -2, -3 and so on before .zip; the graph part is a valid graph name.
    private static readonly Regex BackupZipName = new(
        @"\AContext-([A-Za-z0-9_-]{1,32})-[0-9]{4}-[0-9]{2}-[0-9]{2}-[0-9]{4}(?:-(?:[2-9]|[1-9][0-9]+))?\.zip\z",
        RegexOptions.CultureInvariant);

    private ActionResult ClearScreenshotFolderNow()
    {
        try
        {
            if (!settings.RemoveScreenshotFolder())
            {
                return new ActionResult(ActionKind.Done, ActionReason.Unchanged, ScreenshotNotSetText);
            }
        }
        catch (SettingsTooLargeException)
        {
            return Refused(ActionReason.Invalid, SettingsNotSavedText);
        }
        catch (SettingsStoreException)
        {
            return Failed(ActionReason.Unreadable, SettingsNotSavedText);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return Failed(ActionReason.WriteFailed, SettingsNotSavedText);
        }

        return new ActionResult(ActionKind.Done, ActionReason.None, ScreenshotFolderRemovedText);
    }

    private ActionResult ImportScreenshotNow(string path)
    {
        string? folder;
        try
        {
            folder = settings.ReadScreenshotFolder();
        }
        catch (SettingsStoreException)
        {
            return Refused(ActionReason.Missing, ScreenshotIgnoredText);
        }

        byte[] bytes;
        string name;
        try
        {
            // The setting may be edited by hand: a folder inside the data folder is never imported from.
            if (folder is null || !Path.IsPathFullyQualified(path) || notes.Contains(folder))
            {
                return Refused(ActionReason.Missing, ScreenshotIgnoredText);
            }

            string full = Path.GetFullPath(path);
            name = Path.GetFileName(full);
            string? parent = Path.GetDirectoryName(full);
            if (parent is null
                || !string.Equals(
                    Path.TrimEndingDirectorySeparator(parent),
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)),
                    StringComparison.Ordinal)
                || name.Length == 0
                || name.StartsWith('.')
                || !ScreenshotFolderWatcher.HasImageExtension(name))
            {
                return Refused(ActionReason.Missing, ScreenshotIgnoredText);
            }

            FileInfo info = new FileInfo(full);
            if (!info.Exists
                || info.LinkTarget is not null
                || (info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            {
                return Refused(ActionReason.Missing, ScreenshotIgnoredText);
            }

            if (info.Length > NoteAttachments.MaxBytes)
            {
                return Refused(ActionReason.Invalid, ScreenshotNotSavedText(ScreenshotTooLargeReason));
            }

            bytes = BoundedFile.Read(full, NoteAttachments.MaxBytes);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException
            || e is NotSupportedException)
        {
            return Failed(ActionReason.Locked, ScreenshotNotSavedText(ScreenshotUnreadableReason));
        }

        return StoreScreenshotNow(name, bytes, true);
    }

    // The shared store step: ScreenshotInbox.Add with the local clock and the capture hook, mapped to a result.
    private ActionResult StoreScreenshotNow(string fileName, byte[] bytes, bool imported)
    {
        try
        {
            ScreenshotAdd added = ScreenshotInbox.Add(notes, attachments, fileName, bytes, localNow(), BeforeCaptureSave);
            return added.Kind switch
            {
                ScreenshotAddKind.Added => new ActionResult(ActionKind.Done, ActionReason.None, ScreenshotAddedText),
                ScreenshotAddKind.Sensitive => Refused(ActionReason.Exists, CaptureSensitiveText),
                ScreenshotAddKind.TooLarge => Refused(ActionReason.Invalid, ScreenshotNotSavedText(ScreenshotTooLargeReason)),
                ScreenshotAddKind.Unsupported => Refused(
                    imported ? ActionReason.Unreadable : ActionReason.Invalid,
                    ScreenshotNotSavedText(ScreenshotUnsupportedReason)),
                ScreenshotAddKind.InboxTooLarge => Refused(
                    ActionReason.Invalid, ScreenshotNotSavedText(ScreenshotInboxTooLargeReason)),
                ScreenshotAddKind.ChangedOnDisk => Refused(
                    ActionReason.ChangedOnDisk, ScreenshotNotSavedText(ScreenshotChangedReason)),
                _ => Failed(ActionReason.WriteFailed, ScreenshotNotSavedText(ScreenshotWriteFailedReason)),
            };
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, ScreenshotNotSavedText(ScreenshotWriteFailedReason));
        }
    }

    private static ActionResult Refused(ActionReason reason, string text) => new(ActionKind.Refused, reason, text);

    private static ActionResult Failed(ActionReason reason, string text) => new(ActionKind.Failed, reason, text);

    // Runs one write off the calling thread, after the one that runs now.
    private async Task<ActionResult> Write(Func<ActionResult> action)
    {
        await writing.WaitAsync();
        try
        {
            return await Task.Run(() =>
            {
                BeforeWrite?.Invoke();
                return action();
            });
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, FailedText);
        }
        finally
        {
            writing.Release();
        }
    }

    private async Task<ActionResult> Run(Func<ActionResult> action, bool refresh = true)
    {
        if (Interlocked.CompareExchange(ref running, 1, 0) != 0)
        {
            return Refused(ActionReason.Busy, BusyText);
        }

        try
        {
            ActionResult result = await Write(action);
            bool changed = (result.Kind == ActionKind.Done && result.Reason != ActionReason.Unchanged)
                || result.Reason == ActionReason.LineKept;
            if (refresh && changed)
            {
                try
                {
                    await state.Refresh();
                }
                catch (Exception)
                {
                    // The change is made; the watcher or the next tick shows it.
                }
            }

            return result;
        }
        finally
        {
            Volatile.Write(ref running, 0);
        }
    }

    // The checks on the input come first, so a bad name or query gets the same answer whatever the file holds.
    private ActionResult SaveSearchNow(string name, string query)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return Refused(ActionReason.Invalid, SearchNameBlankText);
        }

        if (SavedSearches.NormalizeName(name) is not { } normalized)
        {
            return Refused(ActionReason.Invalid, SearchNameInvalidText);
        }

        string trimmed = query.Trim();
        if (!SavedSearches.IsValidQuery(trimmed))
        {
            return Refused(ActionReason.Invalid, SearchQueryInvalidText);
        }

        IReadOnlyList<SavedSearch> stored;
        try
        {
            stored = settings.ReadSavedSearches();
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return Failed(ActionReason.Unreadable, SearchesUnreadableText);
        }

        if (stored.Any(s => string.Equals(s.Name, normalized, StringComparison.OrdinalIgnoreCase)))
        {
            return Refused(ActionReason.Exists, SearchExistsText(normalized));
        }

        if (stored.Count >= SavedSearches.MaxCount)
        {
            return Refused(ActionReason.Invalid, SearchesFullText);
        }

        try
        {
            settings.SaveSavedSearches([.. stored, new SavedSearch(normalized, trimmed)]);
        }
        catch (SettingsTooLargeException)
        {
            return Refused(ActionReason.Invalid, SearchesTooLargeText);
        }
        catch (SettingsStoreException)
        {
            return Failed(ActionReason.Unreadable, SearchesUnreadableText);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return Failed(ActionReason.WriteFailed, SearchesWriteFailedText);
        }

        return new ActionResult(ActionKind.Done, ActionReason.None, SearchSavedText(normalized));
    }

    private ActionResult RemoveSavedSearchNow(string name)
    {
        IReadOnlyList<SavedSearch> stored;
        try
        {
            stored = settings.ReadSavedSearches();
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return Failed(ActionReason.Unreadable, SearchesNotRemovedText);
        }

        // A name that can't be normalized can't be stored, so it is gone rather than matched raw.
        if (SavedSearches.NormalizeName(name) is not { } key
            || stored.FirstOrDefault(s => string.Equals(s.Name, key, StringComparison.OrdinalIgnoreCase)) is not { } found)
        {
            return Refused(ActionReason.Missing, SearchGoneText);
        }

        try
        {
            settings.SaveSavedSearches(stored.Where(s => !ReferenceEquals(s, found)).ToList());
        }
        catch (SettingsStoreException)
        {
            return Failed(ActionReason.Unreadable, SearchesNotRemovedText);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return Failed(ActionReason.WriteFailed, SearchesRemoveFailedText);
        }

        return new ActionResult(ActionKind.Done, ActionReason.None, SearchRemovedText(found.Name));
    }

    // The checks on the value come first, so a bad value gets the same answer whether or not a link is stored.
    private ActionResult SetCalendarLinkNow(string? value, Confirmation? confirmed)
    {
        if (value is null || value.Length > MaxCalendarLinkLength || CalendarLink.Validate(value) is null)
        {
            return Refused(ActionReason.Invalid, CalendarLinkInvalidText);
        }

        if (calendarLink is null || calendarFeed is null)
        {
            return Failed(ActionReason.WriteFailed, CalendarLinkNotSavedText);
        }

        try
        {
            // Replacing a link (or an unreadable link file) also drops the downloaded copy: only when confirmed.
            if (confirmed is null && CalendarLinkView.Show(calendarLink, calendarFeed).Kind != CalendarLinkViewKind.NotSet)
            {
                return Refused(ActionReason.NotConfirmed, NotConfirmedText);
            }

            CalendarLinkView saved = CalendarLinkView.Run(calendarLink, calendarFeed, value);
            return saved.Kind switch
            {
                CalendarLinkViewKind.Saved =>
                    new ActionResult(ActionKind.Done, ActionReason.None, CalendarLinkSavedText(saved.Masked ?? string.Empty)),
                CalendarLinkViewKind.Invalid => Refused(ActionReason.Invalid, CalendarLinkInvalidText),
                _ => Failed(ActionReason.WriteFailed, CalendarLinkNotSavedText),
            };
        }
        catch (Exception)
        {
            // Never the exception's message: it could hold the link.
            return Failed(ActionReason.WriteFailed, CalendarLinkNotSavedText);
        }
    }

    private ActionResult RemoveCalendarLinkNow(Confirmation? confirmed)
    {
        if (confirmed is null)
        {
            return Refused(ActionReason.NotConfirmed, NotConfirmedText);
        }

        if (calendarLink is null || calendarFeed is null)
        {
            return Failed(ActionReason.WriteFailed, CalendarLinkNotRemovedText);
        }

        try
        {
            CalendarLinkView removed = CalendarLinkView.Run(calendarLink, calendarFeed, RemoveArgument);
            return removed.Kind switch
            {
                CalendarLinkViewKind.Removed => new ActionResult(ActionKind.Done, ActionReason.None, CalendarLinkRemovedText),

                // Nothing was stored (any leftover copy is gone now).
                CalendarLinkViewKind.NotSet => new ActionResult(ActionKind.Done, ActionReason.None, CalendarLinkNotSetText),
                _ => Failed(ActionReason.WriteFailed, CalendarLinkNotRemovedText),
            };
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, CalendarLinkNotRemovedText);
        }
    }

    private ActionResult CompleteTodoNow(TodoItem? todo)
    {
        if (todo is null)
        {
            return Refused(ActionReason.Changed, TodosChangedText);
        }

        try
        {
            DateOnly day = DateOnly.FromDateTime(localNow());
            TodoItem? done = todos.Complete(todo, day, out TodoItem? next, out bool wasActive);
            if (done is null)
            {
                return Refused(ActionReason.Changed, TodosChangedText);
            }

            ActionReason logged = LogDone(day, done.Text, done.Due);
            string? logLine = logged == ActionReason.None ? DoneLog.Line(day, done.Text, done.Due) : null;
            return new ActionResult(ActionKind.Done, logged, done.Text, nextDue: next?.Due)
            {
                Undo = DoneUndo.ForStored(done, wasActive, next, logLine),
            };
        }
        catch (TodoStoreException)
        {
            return Failed(ActionReason.Unreadable, TodosUnreadableText);
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, TodosWriteFailedText);
        }
    }

    private ActionResult CompleteNoteTodoNow(NoteTodo todo)
    {
        // The note name comes from a file name: one safe line, as the CLI shows it.
        string note = DesktopText.OneLine(todo.Note);
        return NoteTodos.Complete(notes, todo, state.HistoryStore) switch
        {
            NoteTodoResult.Done => LogClosedNoteTodo(todo),
            NoteTodoResult.Missing => Refused(ActionReason.Missing, NoteTodos.MissingText(note)),
            NoteTodoResult.Failed => Failed(ActionReason.WriteFailed, NoteTodos.FailedText(note)),
            _ => Refused(ActionReason.Changed, NoteTodos.ChangedText(note)),
        };
    }

    // Job 683: appends a ticked note todo to the done log like LogDone; only when that line was added, the state
    // remembers the todo's note and line with it, so the last closed tasks open the note there. Returns the tick's
    // result.
    private ActionResult LogClosedNoteTodo(NoteTodo todo)
    {
        DateOnly day = DateOnly.FromDateTime(localNow());
        ActionReason logged = LogDone(day, todo.Text, todo.Due);
        ClosedNoteSource? closed = null;
        if (logged == ActionReason.None)
        {
            closed = new ClosedNoteSource(todo.Note, todo.Line, DoneLog.Line(day, todo.Text, todo.Due));
            state.RecordClosedNote(closed);
        }

        return new ActionResult(ActionKind.Done, logged, todo.Text) { Undo = DoneUndo.ForNote(todo, closed) };
    }

    private ActionResult UndoDoneNow(DoneUndo undo)
    {
        ActionResult reopened = undo.Note is { } note ? ReopenNoteTodo(note) : ReopenStored(undo);
        if (reopened.Kind != ActionKind.Done || undo.LogLine is not { } line)
        {
            return reopened;
        }

        if (!DoneLog.RemoveLastLine(notes, line, BeforeDoneLogSave))
        {
            return reopened with { DoneLogLineStayed = true };
        }

        if (undo.Closed is { } closed)
        {
            state.ForgetClosedNote(closed);
        }

        return reopened;
    }

    private ActionResult ReopenStored(DoneUndo undo)
    {
        if (undo.Stored is not { } done)
        {
            return Refused(ActionReason.Changed, TodosNotUndoneText);
        }

        try
        {
            TodoReopenResult result = todos.Reopen(done, undo.WasActive, undo.Next);
            return result == TodoReopenResult.NotFound
                ? Refused(ActionReason.Changed, TodosNotUndoneText)
                : new ActionResult(ActionKind.Done, ActionReason.None, done.Text)
                {
                    NextTodoStayed = result == TodoReopenResult.NextStayed,
                };
        }
        catch (TodoStoreException)
        {
            return Failed(ActionReason.Unreadable, TodosUnreadableUndoText);
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, TodosUndoFailedText);
        }
    }

    private ActionResult ReopenNoteTodo(NoteTodo todo)
    {
        string note = DesktopText.OneLine(todo.Note);
        return NoteTodos.Reopen(notes, todo, state.HistoryStore) switch
        {
            NoteTodoResult.Done => new ActionResult(ActionKind.Done, ActionReason.None, todo.Text),
            NoteTodoResult.Missing => Refused(ActionReason.Missing, $"{note} no longer exists. Nothing was undone."),
            NoteTodoResult.Failed => Failed(ActionReason.WriteFailed, $"Can't write {note}. Nothing was undone."),
            _ => Refused(ActionReason.Changed, $"The todo's line in {note} changed. Nothing was undone."),
        };
    }

    // Appends a completed todo to the done log (never throws): None when it was added, else DoneLogLeft.
    private ActionReason LogDone(DateOnly day, string text, DateOnly? due) =>
        DoneLog.Append(notes, day, text, due, BeforeDoneLogSave) == DoneLogResult.Appended
            ? ActionReason.None
            : ActionReason.DoneLogLeft;

    private ActionResult CompleteTopicNow(NoteTopic topic, Confirmation? confirmed)
    {
        if (confirmed is null)
        {
            return Refused(ActionReason.NotConfirmed, NotConfirmedText);
        }

        string note = DesktopText.OneLine(topic.Note);
        return MeetingTopics.Complete(notes, topic, state.HistoryStore) switch
        {
            NoteTodoResult.Done => new ActionResult(ActionKind.Done, ActionReason.None, topic.Text),
            NoteTodoResult.Missing => Refused(ActionReason.Missing, NoteTodos.MissingText(note)),
            NoteTodoResult.Failed => Failed(ActionReason.WriteFailed, NoteTodos.FailedText(note)),
            _ => Refused(ActionReason.Changed, NoteTodos.ChangedText(note)),
        };
    }

    private ActionResult RescheduleReviewNow(NoteReview review, int months)
    {
        if (months is < 1 or > 120)
        {
            return Refused(ActionReason.Invalid, ReviewMonthsText);
        }

        DateOnly day = DateOnly.FromDateTime(localNow()).AddMonths(months);
        return ReviewResult(review, NoteReviews.Reschedule(notes, review, day, state.HistoryStore));
    }

    private ActionResult RemoveReviewNow(NoteReview review, Confirmation? confirmed)
    {
        if (confirmed is null)
        {
            return Refused(ActionReason.NotConfirmed, NotConfirmedText);
        }

        return ReviewResult(review, NoteReviews.Remove(notes, review, state.HistoryStore));
    }

    private static ActionResult ReviewResult(NoteReview review, NoteTodoResult result)
    {
        string note = DesktopText.OneLine(review.Note);
        return result switch
        {
            NoteTodoResult.Done => new ActionResult(ActionKind.Done, ActionReason.None, note),
            NoteTodoResult.Missing => Refused(ActionReason.Missing, NoteTodos.MissingText(note)),
            NoteTodoResult.Failed => Failed(ActionReason.WriteFailed, NoteTodos.FailedText(note)),
            _ => Refused(ActionReason.Changed, NoteTodos.ChangedText(note)),
        };
    }

    private ActionResult MoveBoardCardNow(BoardCard card, string column)
    {
        if (!card.Columns.Contains(column, StringComparer.Ordinal))
        {
            return Refused(ActionReason.Invalid, NotOnBoardText);
        }

        string note = DesktopText.OneLine(card.Note);
        return BoardView.Move(notes, card, column, state.HistoryStore) switch
        {
            BoardMoveResult.Done => new ActionResult(ActionKind.Done, ActionReason.None, note),
            BoardMoveResult.Unchanged => new ActionResult(ActionKind.Done, ActionReason.Unchanged, note),
            BoardMoveResult.Missing => Refused(ActionReason.Missing, BoardView.MissingText(note)),
            BoardMoveResult.Failed => Failed(ActionReason.WriteFailed, BoardView.FailedText(note)),
            _ => Refused(ActionReason.Changed, BoardView.ChangedText(note)),
        };
    }

    // Job 1125: writes the edit of a question into its note, or gives the refusal's text. Never throws.
    private ActionResult AnswerNow(
        EditableNote opened, string prefix, int number, (DecisionAnswerKind Kind, TextEdit? Edit) answer, bool decided)
    {
        if (IsSealedPath(opened.Path))
        {
            return Refused(ActionReason.Invalid, QuestionNotOpenText);
        }

        if (answer.Edit is not { } edit)
        {
            return Refused(ActionReason.Invalid, answer.Kind switch
            {
                DecisionAnswerKind.NoOption => ChooseOptionText,
                DecisionAnswerKind.OptionWithoutText => OptionWithoutTextText,
                DecisionAnswerKind.BlankTitle => OptionTitleBlankText,
                DecisionAnswerKind.TooManyOptions => TooManyOptionsText,
                DecisionAnswerKind.TooManyPoints => TooManyPointsText,
                DecisionAnswerKind.TooLong => DecisionTextTooLongText,
                DecisionAnswerKind.Misread => DecisionMisreadText,
                _ => QuestionNotOpenText,
            });
        }

        string text = edit.Apply(opened.Text);
        if (System.Text.Encoding.UTF8.GetByteCount(text) > MaxNoteBytes)
        {
            return Refused(ActionReason.Invalid, TooLargeText(opened.Name));
        }

        // Job 1136: Verdict may have got the question, or opened it, since the page was read.
        if (decided && state.VerdictStandingOf(DecisionParser.Label(prefix, number)) is { Blocks: true } standing)
        {
            return Refused(ActionReason.Invalid, $"{DesktopText.VerdictBlockedText(standing)} Nothing was written.");
        }

        try
        {
            NoteSaveResult result = notes.SaveIfUnchanged(
                LineEndings.WithEdit(opened, edit), text, out EditableNote? saved, state.HistoryStore, inLines: true);
            if (result == NoteSaveResult.Saved && decided)
            {
                state.RecordSavedDecisions(text);
            }

            return result switch
            {
                NoteSaveResult.Saved => new ActionResult(ActionKind.Done, ActionReason.None, opened.Name, saved),
                NoteSaveResult.TooLarge => Refused(ActionReason.Invalid, TooLargeText(opened.Name)),
                _ => Refused(ActionReason.Changed, QuestionChangedText(opened.Name)),
            };
        }
        catch (JournalDirectory.Edit.RecoveryFailure recovery)
        {
            return RecoveryFailed($"save {opened.Name}", recovery);
        }
        catch (NoteHistoryException)
        {
            return Failed(ActionReason.WriteFailed, KeepFailedText(opened.Name));
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, NoteWriteFailedText(opened.Name));
        }
    }

    // Job 1136: every check is made here, on the note as it is on disk now, whatever the page showed.
    private ActionResult SendQuestionNow(EditableNote opened, string prefix, int number)
    {
        if (state.VerdictFolder is not string verdict)
        {
            return Refused(ActionReason.Invalid, VerdictNotSetUpText);
        }

        if (IsSealedPath(opened.Path))
        {
            return Refused(ActionReason.Invalid, VerdictSealedNoteText);
        }

        IReadOnlyList<NoteInfo> listed;
        IReadOnlyList<NoteInfo> hidden;
        EditableNote note;
        try
        {
            listed = notes.List();
            hidden = notes.ListSensitive();
            if (listed.FirstOrDefault(n => n.Name == opened.Name && n.Path == opened.Path) is not { } found)
            {
                return hidden.Any(n => n.Name == opened.Name)
                    ? Refused(ActionReason.Invalid, VerdictSealedNoteText)
                    : Refused(ActionReason.Missing, VerdictNoteGoneText);
            }

            note = notes.ReadForEdit(found);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return Failed(ActionReason.Unreadable, VerdictNoteUnreadableText);
        }

        // A note above it that can't be read counts as private.
        Func<string, bool> tagged = PrivateText.TaggedInStore(notes, listed);
        if (PrivateText.IsPrivateNote(note.Text) || PrivateText.IsPrivateName(note.Name, tagged))
        {
            return Refused(ActionReason.Invalid, VerdictPrivateNoteText);
        }

        if (note.Version != opened.Version)
        {
            return Refused(ActionReason.Changed, VerdictNoteChangedText);
        }

        if (DecisionAnswer.Find(note.Text, prefix, number) is not { } question)
        {
            return Refused(ActionReason.Invalid, VerdictQuestionNotOpenText);
        }

        string key = DecisionParser.Label(prefix, number);
        (VerdictFit fit, byte[]? bytes) = VerdictIntake.Build(
            question.Asked, MeetingNote.ShownTitle(note.Name), key, question.Options,
            DesktopState.PrivateLinks(listed, hidden, tagged));
        if (bytes is null)
        {
            return Refused(ActionReason.Invalid, fit switch
            {
                VerdictFit.Cut => VerdictCutText,
                VerdictFit.BlankQuestion => VerdictBlankQuestionText,
                VerdictFit.BlankOption => VerdictBlankOptionText,
                VerdictFit.TooManyOptions => VerdictTooManyOptionsText,
                VerdictFit.TooManyPoints => VerdictTooManyPointsText,
                VerdictFit.PointTooLong => VerdictPointTooLongText,
                VerdictFit.TooLarge => VerdictTooLargeText,
                _ => VerdictBadNoteText,
            });
        }

        return VerdictIntake.SendToVerdict(verdict, state.VerdictSends, key, bytes, state.UtcNow) switch
        {
            VerdictSendKind.Sent => new ActionResult(ActionKind.Done, ActionReason.None, VerdictSentText),
            VerdictSendKind.NotSetUp => Refused(ActionReason.Missing, VerdictNotSetUpText),
            VerdictSendKind.UnsafeFolder => Refused(ActionReason.Invalid, VerdictUnsafeFolderText),
            VerdictSendKind.AlreadyThere => Refused(ActionReason.Exists, VerdictAlreadyThereText),
            VerdictSendKind.RecordUnreadable => Failed(ActionReason.Unreadable, VerdictRecordUnreadableText),
            _ => Failed(ActionReason.WriteFailed, VerdictWriteFailedText),
        };
    }

    // The offer as it is now when it is still the one shown, else the refusal.
    private (VerdictInbox? Inbox, VerdictOffer? Offer, ActionResult? Refusal) CurrentVerdictOffer(VerdictOffer shown)
    {
        VerdictInbox? inbox;
        try
        {
            inbox = state.ReadVerdictInbox();
        }
        catch (Exception)
        {
            return (null, null, Failed(ActionReason.Unreadable, VerdictTargetUnreadableText));
        }

        if (inbox is { RecordUnreadable: true })
        {
            return (inbox, null, Failed(ActionReason.Unreadable, VerdictTakenUnreadableText));
        }

        return inbox?.Offers.FirstOrDefault(shown.StillIs) is { } offer
            ? (inbox, offer, null)
            : (inbox, null, Refused(ActionReason.Changed, VerdictDecisionChangedText));
    }

    private ActionResult PrepareVerdictNow(VerdictOffer shown, out VerdictPreview? preview)
    {
        preview = null;
        (VerdictInbox? inbox, VerdictOffer? offer, ActionResult? refusal) = CurrentVerdictOffer(shown);
        if (refusal is not null || inbox?.Names is not { } names || offer is null)
        {
            return refusal ?? Refused(ActionReason.Changed, VerdictDecisionChangedText);
        }

        if (!offer.CanTake)
        {
            return Refused(ActionReason.Invalid, $"{DesktopText.VerdictOfferProblem(offer)} Nothing was written.");
        }

        string name = offer.Place?.Note ?? VerdictArrivals.NoteName;
        EditableNote? opened;
        try
        {
            opened = notes.TryFind(name, out NoteInfo? found) ? notes.ReadForEdit(found!) : null;
            if (opened is null && offer.Kind == VerdictOfferKind.New
                && notes.ListSensitive().Any(n => string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                return Refused(ActionReason.Invalid, VerdictSealedTargetText);
            }
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return Failed(ActionReason.Unreadable, VerdictTargetUnreadableText);
        }

        VerdictEdit edit;
        if (offer.Place is { } place)
        {
            if (opened is null || opened.Text != place.Markdown)
            {
                return Refused(ActionReason.Changed, VerdictDecisionChangedText);
            }

            edit = VerdictEdit.ReplaceDecision(offer, names, state.Zone);
        }
        else
        {
            string before = opened?.Text ?? VerdictEdit.NewNote;
            if (NewVerdictNumber(before) is not { } number)
            {
                return Refused(ActionReason.Invalid, state.DecisionNumbersRanOut ? DecisionNumbersRanOutText : VerdictNoNumberText);
            }

            edit = VerdictEdit.AppendDecision(before, number.Folder, number.Token, offer.Decision, names, state.Zone);
        }

        if (edit.Kind != VerdictEditKind.Done)
        {
            return Refused(ActionReason.Invalid, edit.Kind == VerdictEditKind.OpenFence ? VerdictOpenFenceText : VerdictDecisionMisreadText);
        }

        if (System.Text.Encoding.UTF8.GetByteCount(edit.Text) > MaxNoteBytes)
        {
            return Refused(ActionReason.Invalid, TooLargeText(name));
        }

        preview = new VerdictPreview(offer, opened?.Name ?? name, opened, edit);
        return new ActionResult(ActionKind.Done, ActionReason.None, preview.Note);
    }

    // The next number for a decision in the note with this text, reserved in decision-numbers.json, and the folder id when
    // the note still needs its line. Only the note's own folder line goes along: its other markers keep what they have.
    private (string Token, Guid? Folder)? NewVerdictNumber(string note)
    {
        string line = DecisionFolder.NoteGuid(note) is Guid guid ? $"{DecisionFolder.AttributeKey}:: {guid:D}\n\n" : string.Empty;
        return state.NumberDecisions(VerdictArrivals.NoteName, $"{line}{DecisionParser.Marker} {VerdictArrivals.NoteName}") is
            { Set: [{ New: string token }] } edits
            ? (token, edits.Folder)
            : null;
    }

    private ActionResult TakeVerdictNow(VerdictPreview preview, Confirmation? confirmed)
    {
        if (confirmed is null)
        {
            return Refused(ActionReason.NotConfirmed, NotConfirmedText);
        }

        (VerdictInbox? inbox, VerdictOffer? offer, ActionResult? refusal) = CurrentVerdictOffer(preview.Offer);
        if (refusal is not null || inbox?.Arrivals is not { } arrivals || offer is null)
        {
            return refusal ?? Refused(ActionReason.Changed, VerdictDecisionChangedText);
        }

        VerdictEdit edit = preview.Edit;
        EditableNote? saved = null;
        try
        {
            NoteSaveResult result = NoteSaveResult.Saved;
            if (preview.Opened is { } opened)
            {
                result = notes.SaveIfUnchanged(
                    LineEndings.WithEdit(opened, edit.Edits), edit.Text, out saved, state.HistoryStore, inLines: true);
            }
            else
            {
                notes.CreateWithText(preview.Note, edit.Text);
            }

            if (result != NoteSaveResult.Saved)
            {
                return result == NoteSaveResult.TooLarge
                    ? Refused(ActionReason.Invalid, TooLargeText(preview.Note))
                    : Refused(ActionReason.Changed, VerdictDecisionChangedText);
            }
        }
        catch (NoteExistsException)
        {
            return Refused(ActionReason.Changed, VerdictDecisionChangedText);
        }
        catch (JournalDirectory.Edit.RecoveryFailure recovery)
        {
            return RecoveryFailed($"save {preview.Note}", recovery);
        }
        catch (NoteHistoryException)
        {
            return Failed(ActionReason.WriteFailed, KeepFailedText(preview.Note));
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, NoteWriteFailedText(preview.Note));
        }

        state.RecordSavedDecisions(edit.Text);

        // The note is written, so this is done also when the record can't be: the next read then knows the paragraph.
        SaveVerdictRecord(arrivals.With(offer.Decision, edit.Written));
        return new ActionResult(ActionKind.Done, ActionReason.None, preview.Note, saved);
    }

    private ActionResult DismissVerdictNow(VerdictOffer shown)
    {
        (VerdictInbox? inbox, VerdictOffer? offer, ActionResult? refusal) = CurrentVerdictOffer(shown);
        if (refusal is not null || inbox?.Arrivals is not { } arrivals || offer is null)
        {
            return refusal ?? Refused(ActionReason.Changed, VerdictDecisionChangedText);
        }

        return SaveVerdictRecord(arrivals.With(offer.Decision, null))
            ? new ActionResult(ActionKind.Done, ActionReason.None, string.Empty)
            : Failed(ActionReason.WriteFailed, VerdictTakenWriteFailedText);
    }

    /// <summary>
    /// Test hook (job 1138): runs just before <c>verdict-decisions.json</c> is written, so a test can make that fail.
    /// </summary>
    internal Action? BeforeVerdictRecord { get; set; }

    private bool SaveVerdictRecord(IReadOnlyList<VerdictTakenDecision> decisions)
    {
        try
        {
            BeforeVerdictRecord?.Invoke();
            state.VerdictTakenDecisions.Save(decisions);
            return true;
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return false;
        }
    }

    private ActionResult SaveNoteNow(EditableNote opened, string text, bool auto = false, (string Id, byte[] Bytes)? restore = null)
    {
        if (IsSealedPath(opened.Path))
        {
            try
            {
                return SaveSensitiveNow(opened, text, auto);
            }
            catch (NoteHistoryException)
            {
                return Failed(ActionReason.WriteFailed, KeepFailedText(opened.Name));
            }
            catch (Exception)
            {
                return Failed(ActionReason.WriteFailed, NoteWriteFailedText(opened.Name));
            }
        }

        if ((restore?.Bytes.LongLength ?? System.Text.Encoding.UTF8.GetByteCount(text)) > MaxNoteBytes)
        {
            return Refused(ActionReason.Invalid, TooLargeText(opened.Name));
        }

        try
        {
            // Job 1181: a save or restore never gives the graph a second template for daily notes.
            if (SecondTemplateRefused(DailyNoteTemplate.SecondTemplate(notes, [(opened.Name, text)], [])) is { } second)
            {
                return second;
            }

            // Jobs 349, 1110: !d and ?d markers get their numbers (reserved before the write, so a failed write only
            // leaves a gap); an unreadable index saves the text as typed.
            DecisionEdits? decisions = state.NumberDecisions(opened.Name, text);
            if (restore is null && decisions is not null && System.Text.Encoding.UTF8.GetByteCount(decisions.Text) > MaxNoteBytes)
            {
                decisions = null;
            }

            NoteHistory? history = KeepsVersion(opened, auto) ? state.HistoryStore : null;
            NoteSaveResult saved = notes.SaveIfUnchanged(opened, decisions?.Text ?? text, out EditableNote? savedNote, history, restore);
            if (saved == NoteSaveResult.TooLarge && restore is not null && decisions is { Changed: true })
            {
                decisions = null;
                saved = notes.SaveIfUnchanged(opened, text, out savedNote, history, restore);
            }

            if (saved == NoteSaveResult.Saved)
            {
                state.RecordSavedDecisions(decisions?.Text ?? text);
            }

            TodoMoveEdits? moves = null;
            if (saved == NoteSaveResult.Saved && restore is null && savedNote is not null)
            {
                // Job 599: the marked todos move only after the text as typed was saved.
                moves = MoveTodos(savedNote, out EditableNote final);
                savedNote = final;
            }

            return saved switch
            {
                NoteSaveResult.Saved => new ActionResult(
                    ActionKind.Done, ActionReason.None, opened.Name, savedNote, decisions: decisions) { TodoMoves = moves },
                // Job 1110: only !d became ?d, which is !d again: nothing to write, but the editor still needs the edits.
                NoteSaveResult.Unchanged => new ActionResult(
                    ActionKind.Done, ActionReason.Unchanged, opened.Name, opened,
                    decisions: decisions is { Reclosed.Count: > 0 } ? decisions : null),
                NoteSaveResult.ChangedOnDisk => Refused(ActionReason.ChangedOnDisk, ChangedOnDiskText(opened.Name)),
                NoteSaveResult.TooLarge => Refused(ActionReason.Invalid, TooLargeText(opened.Name)),
                _ => Refused(ActionReason.Missing, MissingText(opened.Name)),
            };
        }
        catch (JournalDirectory.Edit.RecoveryFailure recovery)
        {
            return RecoveryFailed($"save {opened.Name}", recovery);
        }
        catch (NoteHistoryException)
        {
            return Failed(ActionReason.WriteFailed, KeepFailedText(opened.Name));
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, NoteWriteFailedText(opened.Name));
        }
    }

    // Job 599: moves the marked open checkboxes of the plain note just saved (as typed) to their targets, at most
    // TodoMove.MaxMoves, each with its block (job 685). Each target is written (or its meeting note created) first;
    // then the note is saved once more without the lines that went (each todo and its block), without a new version.
    // A line leaves only after its target was written, so a todo is never lost. Null when the note has no marked todo.
    // Never throws.
    private TodoMoveEdits? MoveTodos(EditableNote source, out EditableNote final)
    {
        final = source;
        IReadOnlyList<TodoMoveLine> marked = TodoMove.Find(source.Text);
        if (marked.Count == 0)
        {
            return null;
        }

        List<TodoMoveLine> moved = [];
        List<string> targets = [];
        List<string> refusals = [];
        Lazy<CalendarFeedResult> feed = new Lazy<CalendarFeedResult>(() => CurrentView.Fetch(calendarFeed));
        foreach (TodoMoveLine line in marked)
        {
            string? target = null;
            string? refusal;
            try
            {
                // Job 685: a block over the cap is refused before anything is written.
                refusal = line.Children.Count > TodoMove.MaxChildLines
                    ? TodoMove.TooManyLinesText(line.Target.Name)
                    : MoveTodo(source.Name, line, marked, feed, out target);
            }
            catch (Exception)
            {
                refusal = TodoMove.WriteFailedText(target ?? line.Target.Name);
            }

            if (refusal is null && target is not null)
            {
                moved.Add(line);
                targets.Add(target);
            }
            else if (refusal is not null)
            {
                refusals.Add(refusal);
            }
        }

        if (moved.Count == 0)
        {
            return new TodoMoveEdits(source.Text, [], [], refusals);
        }

        string text = TodoMove.Without(source.Text, moved.SelectMany(m => m.Indexes));
        try
        {
            if (notes.SaveIfUnchanged(source, text, out EditableNote? saved) == NoteSaveResult.Saved && saved is not null)
            {
                final = saved;
                return new TodoMoveEdits(text, moved, targets, refusals);
            }
        }
        catch (Exception)
        {
            // The targets hold the todos and the note still does: nothing is lost.
        }

        return new TodoMoveEdits(source.Text, [], [], [.. refusals.Prepend(TodoMove.WriteFailedText(source.Name))]);
    }

    // One move: writes the line and its block to its target and gives null with the target's name, or the refusal text.
    private string? MoveTodo(
        string source, TodoMoveLine line, IReadOnlyList<TodoMoveLine> marked, Lazy<CalendarFeedResult> feed, out string? target)
    {
        target = null;
        IReadOnlyList<NoteInfo> list = notes.List();
        NoteInfo? note;
        TodoMoveTarget marker = line.Target;
        if (marker.Kind == TodoMoveKind.Page)
        {
            note = TodoMove.FindPage(list, marker.Name);
            if (note is null)
            {
                return notes.TryFindSensitive(marker.Name, out NoteInfo? sensitive) && sensitive is not null
                    ? TodoMove.SensitiveText(sensitive.Name)
                    : TodoMove.NoPageText(marker.Name);
            }
        }
        else
        {
            bool occurrence = TodoMove.TryOccurrence(source, out string sourcePart, out DateOnly sourceDate);
            string part;
            DateOnly from;
            if (marker.Kind == TodoMoveKind.CurrentMeeting)
            {
                if (!occurrence)
                {
                    return TodoMove.NotMeetingNoteText;
                }

                part = sourcePart;
                from = sourceDate.AddDays(1);
            }
            else
            {
                part = TodoMove.MeetingPart(marker.Name);
                if (part.Length == 0)
                {
                    return TodoMove.NoMeetingText(marker.Name);
                }

                if (TodoMove.FindMeetingPage(list, part) is { } page)
                {
                    part = page.Name[(MeetingNote.FolderName.Length + 1)..];
                }

                from = occurrence && string.Equals(sourcePart, part, StringComparison.OrdinalIgnoreCase)
                    ? sourceDate.AddDays(1)
                    : DateOnly.FromDateTime(localNow());
            }

            MeetingInstance? next = TodoMove.Next(
                list, calendar, day => CurrentView.FeedEvents(feed.Value, calendar.Zone, day), part, from);
            if (next is null)
            {
                return marker.Kind == TodoMoveKind.NamedMeeting && TodoMove.FindMeetingPage(list, part) is null
                    ? TodoMove.NoMeetingText(marker.Name)
                    : TodoMove.NoNextText(part);
            }

            note = next.Note;
            if (note is null && next.Appointment is { } appointment)
            {
                // Created early, exactly as OpenMeetingNote creates it; the todos this save moves are not carried.
                string name = MeetingNote.NameFor(appointment);
                target = name;
                IReadOnlyList<NoteTopic> topics = notes.TryFind(name, out _) ? [] : state.TopicsFor(appointment.Attendees);
                MeetingNoteResult created = MeetingNote.Ensure(
                    notes, appointment, topics: topics, keepCarried: TodoMove.CarryFilter(marked));
                if (created.Kind == MeetingNoteKind.Sensitive)
                {
                    return TodoMove.SensitiveText(created.Name);
                }

                if (!notes.TryFind(created.Name, out note) || note is null)
                {
                    return TodoMove.WriteFailedText(created.Name);
                }
            }

            if (note is null)
            {
                return TodoMove.WriteFailedText(target ?? part);
            }
        }

        target = note.Name;
        if (string.Equals(note.Name, source, StringComparison.OrdinalIgnoreCase))
        {
            return TodoMove.SameNoteText(note.Name);
        }

        EditableNote opened = notes.ReadForEdit(note);
        string text = TodoMove.Appended(opened.Text, line.Moved, line.Children);
        state.JoinPastedDecisions(note.Name, text);
        if (System.Text.Encoding.UTF8.GetByteCount(text) > MaxNoteBytes
            || notes.SaveIfUnchanged(opened, text, out _, state.HistoryStore) != NoteSaveResult.Saved)
        {
            return TodoMove.WriteFailedText(note.Name);
        }

        NumberWritten(note.Name);
        return null;
    }

    private ActionResult RestoreVersionNow(string name, string id, EditableNote opened, Confirmation? confirmed)
    {
        if (confirmed is null)
        {
            return Refused(ActionReason.NotConfirmed, NotConfirmedText);
        }

        if (name != opened.Name)
        {
            return Failed(ActionReason.Unreadable, VersionUnreadableText);
        }
        if (!IsSealedPath(opened.Path))
        {
            try
            {
                if (notes.TryFind(opened.Target, out NoteInfo? note) && note is not null)
                {
                    using JournalDirectory? binding = opened.Target.Source is null ? JournalDirectory.Bind(notes.Root) ?? throw new IOException() : null;
                    NoteReference target = binding is null ? opened.Target : NoteReference.Bound(note, binding);
                    using NoteFileEdit edit = target.BeginEdit()!;
                    if (state.HistoryStore.TryRead(note, id, out byte[]? bytes, edit) && bytes is not null)
                    {
                        string plain = NoteStore.DecodeText(bytes).Replace("\r\n", "\n", StringComparison.Ordinal);
                        ActionResult result = SaveNoteNow(opened with { Target = target }, plain, restore: (id, bytes));
                        return binding is not null && result.Note is { } saved
                            ? result with { Note = saved with { Target = opened.Target } } : result;
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The selected version must still be readable.
            }
            return Failed(ActionReason.Unreadable, VersionUnreadableText);
        }
        string? text = state.ReadVersionText(opened.Target, id);
        if (text is null)
        {
            return Failed(ActionReason.Unreadable, VersionUnreadableText);
        }

        return SaveNoteNow(opened, text);
    }

    private ActionResult ChangeProtectionNow(NoteReference reference, string id, bool protect, string? versionName)
    {
        try
        {
            if (notes.TryFind(reference, out NoteInfo? plain) && plain is not null)
            {
                using JournalDirectory? binding = reference.Source is null ? JournalDirectory.Bind(notes.Root) ?? throw new IOException() : null;
                NoteReference target = binding is null ? reference : NoteReference.Bound(plain, binding);
                using NoteFileEdit edit = target.BeginEdit()!;
                return ChangeProtection(plain, id, protect, versionName, edit);
            }

            if (!notes.TryFindSensitive(reference, out NoteInfo? found) || found is null)
            {
                return Refused(ActionReason.Missing, NoteMissingText(reference.Name));
            }

            if (OpenSensitive(found) is null)
            {
                return Refused(ActionReason.Locked, UnlockFirstText(found.Name));
            }

            if (!string.IsNullOrWhiteSpace(versionName))
            {
                return Refused(ActionReason.Invalid, SealedVersionNameText);
            }

            return ChangeProtection(found, id, protect, null, null);
        }
        catch (JournalDirectory.Edit.RecoveryFailure recovery)
        {
            return RecoveryFailed($"change the protection of a version of {reference.Name}", recovery);
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, ProtectionFailedText);
        }
    }

    private ActionResult ChangeProtection(NoteInfo note, string id, bool protect, string? versionName, NoteFileEdit? edit)
    {
        NoteVersion? version;
        VersionChange change = protect
            ? state.HistoryStore.ProtectVersion(note, id, versionName, out version, edit)
            : state.HistoryStore.UnprotectVersion(note, id, out version, edit);
        if (change == VersionChange.Done && version is not null)
        {
            string time = HistoryPanel.TimeText(version.SavedUtc, state.Zone);
            return new ActionResult(ActionKind.Done, ActionReason.None, protect ? ProtectedText(time) : UnprotectedText(time));
        }

        return change switch
        {
            VersionChange.LimitReached => Refused(ActionReason.Invalid, ProtectedLimitText(note.Name)),
            VersionChange.InvalidName => Refused(ActionReason.Invalid, VersionNameText),
            _ => Refused(ActionReason.Missing, VersionChangedText),
        };
    }

    private ActionResult CleanOldEscapesNow(EditableNote opened, string previewed, string cleaned, Confirmation? confirmed)
    {
        if (confirmed is null)
        {
            return Refused(ActionReason.NotConfirmed, NotConfirmedText);
        }

        if (!string.Equals(opened.Text, previewed, StringComparison.Ordinal))
        {
            return Refused(ActionReason.Changed, EscapesChangedText(opened.Name));
        }

        if (!OldEscapes.IsEscapeRemoval(previewed, cleaned))
        {
            return Refused(ActionReason.Invalid, EscapesInvalidText);
        }

        return SaveNoteNow(opened, cleaned, auto: false);
    }

    private ActionResult AddMeetingTodoNow(Appointment appointment, string text)
    {
        if (MeetingLink.For(appointment) is not { } link)
        {
            return Refused(ActionReason.Invalid, NoMeetingTodosText);
        }

        string trimmed = text.Trim();
        if (trimmed.Length == 0)
        {
            return Refused(ActionReason.Invalid, EmptyTodoText);
        }

        if (trimmed.Length > MaxTodoLength)
        {
            return Refused(ActionReason.Invalid, TodoTooLongText);
        }

        try
        {
            TodoItem added = todos.Add(trimmed, link.Day, null, null, link);
            return new ActionResult(ActionKind.Done, ActionReason.None, added.Text, nextDue: added.Due);
        }
        catch (TodoStoreException)
        {
            return Failed(ActionReason.Unreadable, TodosUnreadableText);
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, TodosWriteFailedText);
        }
    }

    private ActionResult TieTodoNow(Guid id, Appointment appointment)
    {
        if (MeetingLink.For(appointment) is not { } link)
        {
            return Refused(ActionReason.Invalid, NoMeetingTodosText);
        }

        try
        {
            return todos.Tie(id, link) is { } tied
                ? new ActionResult(ActionKind.Done, ActionReason.None, tied.Text, nextDue: tied.Due)
                : Refused(ActionReason.Changed, MeetingTodosChangedText);
        }
        catch (TodoStoreException)
        {
            return Failed(ActionReason.Unreadable, TodosUnreadableText);
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, TodosWriteFailedText);
        }
    }

    private ActionResult EditTodoNow(TodoItem shown, string text, DateOnly due)
    {
        string edited = string.Equals(text, shown.Text, StringComparison.Ordinal) ? text : text.Trim();
        if (string.IsNullOrWhiteSpace(edited))
        {
            return Refused(ActionReason.Invalid, EmptyTodoText);
        }

        // An older or hand-written todo may be longer; its text is only checked when it changes.
        if (edited.Length > MaxTodoLength && !string.Equals(edited, shown.Text, StringComparison.Ordinal))
        {
            return Refused(ActionReason.Invalid, TodoTooLongText);
        }

        return ChangeTodoNow(() => todos.SetTextAndDue(shown, edited, due), TodoEditChangedText);
    }

    // Runs one change of an open todo; null from it means the todo went away or changed, refused with changedText.
    private static ActionResult ChangeTodoNow(Func<TodoItem?> change, string changedText = TodoChangedText)
    {
        try
        {
            return change() is { } changed
                ? new ActionResult(ActionKind.Done, ActionReason.None, changed.Text)
                : Refused(ActionReason.Changed, changedText);
        }
        catch (TodoStoreException)
        {
            return Failed(ActionReason.Unreadable, TodosUnreadableText);
        }
        catch (Exception)
        {
            // A locked file (TodoStoreBusyException) counts as a failed write too.
            return Failed(ActionReason.WriteFailed, TodosWriteFailedText);
        }
    }

    private ActionResult AddTodoNow(string text, DateOnly due, TodoRepeat? repeat, TimeOnly? time)
    {
        string trimmed = text.Trim();
        if (trimmed.Length == 0)
        {
            return Refused(ActionReason.Invalid, EmptyTodoText);
        }

        if (trimmed.Length > MaxTodoLength)
        {
            return Refused(ActionReason.Invalid, TodoTooLongText);
        }

        try
        {
            TodoItem added = todos.Add(trimmed, due, repeat, time);
            return new ActionResult(ActionKind.Done, ActionReason.None, added.Text);
        }
        catch (TodoStoreException)
        {
            return Failed(ActionReason.Unreadable, TodosUnreadableText);
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, TodosWriteFailedText);
        }
    }

    private ActionResult CaptureTextNow(string? text)
    {
        string cleaned = Inbox.Clean(text ?? string.Empty);
        if (cleaned.Length == 0)
        {
            return Refused(ActionReason.Invalid, CaptureEmptyText);
        }

        if (cleaned.Length > Inbox.MaxTextLength)
        {
            return Refused(ActionReason.Invalid, CaptureTooLongText);
        }

        try
        {
            // A sealed inbox is never opened for a capture: no key is asked for and nothing is written.
            if (notes.TryFindSensitive(Inbox.NoteName, out _))
            {
                return Refused(ActionReason.Exists, CaptureSensitiveText);
            }

            CaptureResult captured = Inbox.Capture(notes, cleaned, localNow(), BeforeCaptureSave);
            if (captured == CaptureResult.Captured)
            {
                NumberWritten(Inbox.NoteName);
            }

            return captured switch
            {
                CaptureResult.Captured => new ActionResult(ActionKind.Done, ActionReason.None, CapturedText),
                CaptureResult.TooLarge => Refused(ActionReason.Invalid, CaptureTooLargeText),
                _ => Refused(ActionReason.ChangedOnDisk, CaptureChangedText),
            };
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, CaptureFailedText);
        }
    }

    private ActionResult NoteTodayNow(string? text)
    {
        string cleaned = Inbox.Clean(text ?? string.Empty);
        if (cleaned.Length == 0)
        {
            return Refused(ActionReason.Invalid, NoteEmptyText);
        }

        if (cleaned.Length > Inbox.MaxTextLength)
        {
            return Refused(ActionReason.Invalid, NoteTooLongText);
        }

        DateTime now = localNow();
        DateOnly day = DateOnly.FromDateTime(now);
        string name = DailyNote.NameFor(day);
        string line = now.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture) + " " + cleaned;
        try
        {
            DailyNoteResult ensured = DailyNote.EnsureText(
                notes, day, () => DailyNote.ComposeFor(notes, todos, calendar, calendarFeed, day, now));
            state.ReloadOutline();
            string? problem = ensured.Problem is { } lookup ? DailyTemplateText(lookup) : null;
            if (ensured.Kind == DailyNoteKind.Sensitive)
            {
                return Refused(ActionReason.Locked, NoteSensitiveText(ensured.Name));
            }

            name = ensured.Name;
            for (int attempt = 0; attempt <= Inbox.MaxRetries; attempt++)
            {
                if (!notes.TryFind(name, out NoteInfo? found) || found is null)
                {
                    return Refused(ActionReason.Missing, NoNoteNamedText(name));
                }

                EditableNote opened = notes.ReadForEdit(found);
                BeforeNoteTodaySave?.Invoke(attempt);
                string numbered = Numbered(found.Name, Appended(opened.Text, line));
                NoteSaveResult result = notes.SaveIfUnchanged(opened, numbered, out _, state.HistoryStore);
                switch (result)
                {
                    case NoteSaveResult.Saved:
                        state.RecordSavedDecisions(numbered);
                        return new ActionResult(ActionKind.Done, ActionReason.None, NoteAddedText(found.Name), name: found.Name)
                        {
                            TemplateProblem = problem,
                        };
                    case NoteSaveResult.TooLarge:
                        return Refused(ActionReason.Invalid, TooLargeText(found.Name));
                    default:
                        // ChangedOnDisk or Missing: read again.
                        continue;
                }
            }

            return Refused(ActionReason.ChangedOnDisk, ChangedText(name));
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, NoteWriteFailedText(name));
        }
    }

    private ActionResult TriageToNoteNow(InboxItem item, string title)
    {
        string normalized = NoteStore.NormalizeTitle(title);
        string? invalid = NoteStore.ValidateTitle(normalized);
        if (invalid is not null)
        {
            return Refused(ActionReason.Invalid, invalid);
        }

        if (TriageCheck(item) is { } refused)
        {
            return refused;
        }

        NoteInfo created;
        try
        {
            string text = Numbered(normalized, $"# {normalized}\n\n{item.Text}\n");
            created = notes.CreateWithText(title, text);
            state.RecordSavedDecisions(text);
        }
        catch (NoteExistsException e)
        {
            return Refused(ActionReason.Exists, ExistsText(e.Name));
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, CreateFailedText);
        }

        return TriageRemove(item, created.Name, TriageCreatedText(created.Name), null);
    }

    private ActionResult TriageToTodoNow(InboxItem item, string text, DateOnly due)
    {
        if (TriageCheck(item) is { } refused)
        {
            return refused;
        }

        ActionResult added = AddTodoNow(text, due, null, null);
        return added.Kind == ActionKind.Done
            ? TriageRemove(item, TodoStore.FileName, TriageTodoText(added.Text), null)
            : added;
    }

    private ActionResult TriageDelegateNow(InboxItem item, string person, string text, DateOnly followUp)
    {
        // A name that wouldn't read back as the same mention (a ']' ends it early) is refused too.
        if (PersonParser.NormalizeTyped(person) is not { } name
            || WaitingFor.TryParse(WaitingFor.Compose(name, string.Empty))?.Person != name)
        {
            return Refused(ActionReason.Invalid, TriagePersonText);
        }

        string trimmed = text.Trim();
        if (trimmed.Length == 0)
        {
            return Refused(ActionReason.Invalid, EmptyTodoText);
        }

        if (TriageCheck(item) is { } refused)
        {
            return refused;
        }

        ActionResult added = AddTodoNow(WaitingFor.Compose(name, trimmed), followUp, null, null);
        return added.Kind == ActionKind.Done
            ? TriageRemove(item, TodoStore.FileName, TriageTodoText(added.Text), null)
            : added;
    }

    private ActionResult TriageAppendNow(InboxItem item, string name, EditableNote? unlocked)
    {
        if (string.Equals(name.Trim(), Inbox.NoteName, StringComparison.OrdinalIgnoreCase))
        {
            return Refused(ActionReason.Invalid, TriageInboxTargetText);
        }

        if (TriageCheck(item) is { } refused)
        {
            return refused;
        }

        if (unlocked is not null)
        {
            // Only the sensitive note the session holds, by its own name; SaveNoteNow re-seals it and never writes plain bytes.
            if (!IsSealedPath(unlocked.Path)
                || !string.Equals(unlocked.Name, name, StringComparison.Ordinal)
                || !ReferenceEquals(unlocked, state.Session.Note))
            {
                return Refused(ActionReason.Locked, CantUnlockText(name));
            }

            ActionResult sealedSave = SaveNoteNow(unlocked, Appended(unlocked.Text, item.Text));
            return sealedSave.Kind == ActionKind.Done
                ? TriageRemove(item, unlocked.Name, TriageAddedText(unlocked.Name), sealedSave.Note)
                : sealedSave;
        }

        try
        {
            if (notes.TryFindSensitive(name, out _))
            {
                return Refused(ActionReason.Locked, CantUnlockText(name));
            }

            for (int attempt = 0; attempt <= Inbox.MaxRetries; attempt++)
            {
                if (!notes.TryFind(name, out NoteInfo? found) || found is null)
                {
                    return Refused(ActionReason.Missing, NoNoteNamedText(name));
                }

                EditableNote opened = notes.ReadForEdit(found);
                string appended = Appended(opened.Text, item.Text);
                string text = Numbered(found.Name, appended);
                // Job 351: a numbering rewrites the user's text, so the note's previous bytes are kept first.
                NoteHistory? history = string.Equals(text, appended, StringComparison.Ordinal) ? null : state.HistoryStore;
                NoteSaveResult result = notes.SaveIfUnchanged(opened, text, out EditableNote? saved, history);
                switch (result)
                {
                    case NoteSaveResult.Saved:
                        state.RecordSavedDecisions(text);
                        return TriageRemove(item, found.Name, TriageAddedText(found.Name), saved);
                    case NoteSaveResult.TooLarge:
                        return Refused(ActionReason.Invalid, TooLargeText(found.Name));
                    default:
                        // ChangedOnDisk or Missing: read again.
                        continue;
                }
            }

            return Refused(ActionReason.ChangedOnDisk, ChangedText(name));
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, NoteWriteFailedText(name));
        }
    }

    private ActionResult TriageDropNow(InboxItem item, Confirmation? confirmed)
    {
        if (confirmed is null)
        {
            return Refused(ActionReason.NotConfirmed, NotConfirmedText);
        }

        return TriageInboxWrite(() => InboxTriage.Remove(notes, item.Line, BeforeTriageRemove), TriageDroppedText);
    }

    private ActionResult TriageSnoozeNow(InboxItem item, DateOnly until)
    {
        if (until <= DateOnly.FromDateTime(localNow()))
        {
            return Refused(ActionReason.Invalid, TriagePastDayText);
        }

        return TriageInboxWrite(() => InboxTriage.Snooze(notes, item.Line, until, BeforeTriageRemove), TriageSnoozedText(until));
    }

    // Drop and Later: the inbox is the only file written.
    private ActionResult TriageInboxWrite(Func<TriageResult> write, string doneText)
    {
        try
        {
            if (notes.TryFindSensitive(Inbox.NoteName, out _))
            {
                return Refused(ActionReason.Locked, TriageSensitiveText);
            }

            return write() switch
            {
                TriageResult.Done => new ActionResult(ActionKind.Done, ActionReason.None, doneText),
                TriageResult.Gone => Refused(ActionReason.Changed, TriageLineGoneText),
                TriageResult.TooLarge => Refused(ActionReason.Invalid, TriageTooLargeText),
                _ => Refused(ActionReason.ChangedOnDisk, TriageChangedText),
            };
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, TriageFailedText);
        }
    }

    // Before a triage target is written: the inbox is plain and still holds the exact line; else the refusal. A
    // sensitive inbox is never opened (no key-store call).
    private ActionResult? TriageCheck(InboxItem item)
    {
        try
        {
            if (notes.TryFindSensitive(Inbox.NoteName, out _))
            {
                return Refused(ActionReason.Locked, TriageSensitiveText);
            }

            if (!notes.TryFind(Inbox.NoteName, out NoteInfo? inbox)
                || inbox is null
                || !InboxTriage.Contains(notes.ReadForEdit(inbox).Text, item.Line))
            {
                return Refused(ActionReason.Changed, TriageLineGoneText);
            }

            return null;
        }
        catch (Exception)
        {
            return Failed(ActionReason.Unreadable, TriageUnreadableText);
        }
    }

    // After the target was saved: removes the line. When that fails the target is kept and the result says so.
    private ActionResult TriageRemove(InboxItem item, string target, string doneText, EditableNote? saved)
    {
        TriageResult removed;
        try
        {
            removed = InboxTriage.Remove(notes, item.Line, BeforeTriageRemove);
        }
        catch (Exception)
        {
            removed = TriageResult.ChangedOnDisk;
        }

        return removed == TriageResult.Done
            ? new ActionResult(ActionKind.Done, ActionReason.None, doneText, saved)
            : new ActionResult(ActionKind.Failed, ActionReason.LineKept, TriageKeptText(target), saved);
    }

    // Job 343, 349: the text an app write other than SaveNote puts into the plain note `name`: its !d and ?d markers
    // numbered with the folder's prefix (DesktopState.NumberDecisions). As given when nothing changes, the index can't be
    // read or the numbered text would be too large. After the write the caller records it (RecordSavedDecisions, job 1110).
    private string Numbered(string name, string text) =>
        state.NumberDecisions(name, text) is { Changed: true } edits
            && System.Text.Encoding.UTF8.GetByteCount(edits.Text) <= MaxNoteBytes
            ? edits.Text
            : text;

    // Job 343, 349: after a write in Core (capture, import, the day's end, a merge) of the plain note `name`: numbers it
    // in a second write that goes through only while the file is as it was read (else the next save numbers it). Never
    // throws; a sealed note is never found here, so it is never numbered.
    private void NumberWritten(string name) => state.NumberWritten(name);

    // The note text with "- <text>\n" appended, after a missing final newline.
    private static string Appended(string text, string line) =>
        (text.Length == 0 || text.EndsWith('\n') ? text : text + "\n") + "- " + line + "\n";

    private ActionResult OpenDailyNoteNow(DateOnly day)
    {
        try
        {
            DailyNoteResult result = DailyNote.EnsureText(
                notes, day, () => DailyNote.ComposeFor(notes, todos, calendar, calendarFeed, day, localNow()));
            state.ReloadOutline();
            return new ActionResult(
                ActionKind.Done,
                result.Kind == DailyNoteKind.Created ? ActionReason.None : ActionReason.Unchanged,
                result.Name)
            {
                TemplateProblem = result.Problem is { } problem ? DailyTemplateText(problem) : null,
            };
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, DailyNoteFailedText(DailyNote.NameFor(day)));
        }
    }

    // Job 1062: the changelog notes of the versions since the last seen one. The last seen version is saved before any
    // note, so a deleted note never comes back; without that write nothing is written. A note that can't be written is
    // skipped. Gives the newest version's note, or null when there is none to open. Never throws.
    private string? WriteChangelogNotes()
    {
        if (Changelog is not { Version: { } running } shipped)
        {
            return null;
        }

        IReadOnlyList<ChangelogSection> unseen;
        try
        {
            Version? lastSeen = settings.ReadChangelogSeen();
            if (lastSeen is not null && lastSeen >= running)
            {
                return null;
            }

            unseen = ChangelogNotes.Unseen(shipped.Text, lastSeen, running);
            settings.MarkChangelogSeen(running);
        }
        catch (Exception)
        {
            return null;
        }

        string? newest = null;
        foreach (ChangelogSection section in unseen)
        {
            try
            {
                ChangelogNoteResult result = ChangelogNotes.Ensure(notes, section);
                if (result.Kind != ChangelogNoteKind.Sensitive)
                {
                    newest = result.Name;
                }
            }
            catch (Exception)
            {
                // The other versions' notes are still written.
            }
        }

        return newest;
    }

    // The day's briefing, made with its markers numbered when it is missing; a new one's decided numbers are recorded.
    private BriefingResult EnsureBriefing(DateOnly day)
    {
        string text = string.Empty;
        BriefingResult result = Briefing.Ensure(notes, day, () => text = Numbered(Briefing.NameFor(day), ComposeBriefing(day)));
        if (result.Kind == BriefingKind.Created)
        {
            state.RecordSavedDecisions(text);
        }

        return result;
    }

    private ActionResult OpenBriefingNow()
    {
        DateOnly day = DateOnly.FromDateTime(localNow());
        try
        {
            BriefingResult result = EnsureBriefing(day);
            return result.Kind switch
            {
                BriefingKind.Created => new ActionResult(ActionKind.Done, ActionReason.None, result.Name),
                BriefingKind.Existing => new ActionResult(ActionKind.Done, ActionReason.Unchanged, result.Name),
                _ => Refused(ActionReason.Locked, BriefingSensitiveText),
            };
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, BriefingFailedText(Briefing.NameFor(day)));
        }
    }

    private ActionResult CreateHandoverNow(DateOnly from, DateOnly to)
    {
        if (Handover.Check(from, to) is { } refusal)
        {
            return Refused(ActionReason.Invalid, refusal);
        }

        try
        {
            HandoverResult result = Handover.Ensure(
                notes, from, to, () => Handover.Compose(state.HandoverFor(from, to), from, to));
            return result.Kind switch
            {
                HandoverKind.Created => new ActionResult(ActionKind.Done, ActionReason.None, result.Name),
                HandoverKind.Existing => new ActionResult(ActionKind.Done, ActionReason.Unchanged, result.Name),
                _ => Refused(ActionReason.Locked, HandoverSensitiveText),
            };
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, HandoverFailedText(Handover.NameFor(from, to)));
        }
    }

    private ActionResult AutoBriefingNow()
    {
        bool atStart = !briefingStarted;
        briefingStarted = true;
        DateOnly day = DateOnly.FromDateTime(localNow());
        if (briefedDay == day || !Briefing.ShouldCreate(day, atStart))
        {
            return new ActionResult(ActionKind.Done, ActionReason.Unchanged, Briefing.NameFor(day));
        }

        try
        {
            BriefingResult result = EnsureBriefing(day);
            switch (result.Kind)
            {
                case BriefingKind.Created:
                    briefedDay = day;
                    state.OfferBriefing(result.Name);
                    return new ActionResult(ActionKind.Done, ActionReason.None, result.Name);
                case BriefingKind.Existing:
                    briefedDay = day;
                    return new ActionResult(ActionKind.Done, ActionReason.Unchanged, result.Name);
                default:
                    return Refused(ActionReason.Locked, BriefingSensitiveText);
            }
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, BriefingFailedText(Briefing.NameFor(day)));
        }
    }

    private ActionResult ConvertTodoMarkersNow()
    {
        TodoMarkerConversionResult converted =
            TodoMarkerConversion.Run(notes, state.HistoryStore, () => localNow().ToUniversalTime());
        TodoMarkerConversionResult logseq =
            TodoNotationMigration.Run(
                notes, state.HistoryStore, () => localNow().ToUniversalTime(), JournalDirectory.RealPaths);
        List<string> report = [.. TodoMarkerConversion.Report(converted, DesktopText.OneLine)];
        report.AddRange(TodoNotationMigration.Report(logseq, DesktopText.OneLine));
        if (report.Count == 0)
        {
            return new ActionResult(ActionKind.Done, ActionReason.Unchanged, string.Empty);
        }

        string text = string.Join(' ', report);
        ActionResult result = converted.Lines + logseq.Lines > 0 && !logseq.BackupFailed
            ? new ActionResult(ActionKind.Done, ActionReason.None, text)
            : new ActionResult(ActionKind.Failed, ActionReason.WriteFailed, text);
        state.OfferConversion(result);
        return result;
    }

    // The todo reminders, then the Teams calls (job 986), which never change the todo part's result.
    private ActionResult AutoRemindersNow()
    {
        ActionResult result;
        try
        {
            result = TodoRemindersNow();
        }
        finally
        {
            CallsNow();
        }

        return result;
    }

    // Job 986: notifies and offers each Teams call that started within CallWindow and isn't over; writes nothing and
    // never throws. A call is marked before it is shown, so a failing notifier never makes it notify again.
    private void CallsNow()
    {
        try
        {
            if (!settings.ReadCallNotify())
            {
                return;
            }

            DateTime now = localNow();
            notifiedCalls.RemoveWhere(k => k.Start + CallWindow <= now);
            foreach (Appointment appointment in state.CallDay(DateOnly.FromDateTime(now)))
            {
                if (!appointment.TeamsCall || appointment.AllDay
                    || now < appointment.Start || now >= appointment.Start + CallWindow
                    || (appointment.End > appointment.Start && now >= appointment.End)
                    || !notifiedCalls.Add((appointment.Title, appointment.Start)))
                {
                    continue;
                }

                Notify(CallText(appointment));
                state.OfferCall(appointment);
                Volatile.Write(ref callOffered, 1);
            }
        }
        catch (Exception)
        {
            // An unreadable settings.json or calendar raises nothing; the next tick tries again.
        }
    }

    private ActionResult TodoRemindersNow()
    {
        IReadOnlyList<TodoItem> marked;
        try
        {
            IReadOnlyList<TodoItem> due = todos.DueReminders(localNow());
            if (due.Count == 0)
            {
                return new ActionResult(ActionKind.Done, ActionReason.Unchanged, string.Empty);
            }

            marked = todos.MarkNotified(due.Select(t => t.Id).ToList());
        }
        catch (TodoStoreException)
        {
            return Failed(ActionReason.Unreadable, TodosUnreadableText);
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, TodosWriteFailedText);
        }

        if (marked.Count == 0)
        {
            return new ActionResult(ActionKind.Done, ActionReason.Unchanged, string.Empty);
        }

        if (marked.Count > MaxSingleReminders)
        {
            Notify(RemindersDueText(marked.Count));
        }
        else
        {
            foreach (TodoItem todo in marked)
            {
                Notify(ReminderText(todo));
            }
        }

        return new ActionResult(ActionKind.Done, ActionReason.None, marked.Count.ToString(CultureInfo.InvariantCulture));
    }

    // One notification; a notifier that fails is skipped (the todo stays notified).
    private void Notify(string body)
    {
        try
        {
            notifier?.Show(ReminderTitle, body);
        }
        catch (Exception)
        {
            // Shown at most once: the todo is already marked notified.
        }
    }

    // The briefing's text; Outlook is read only here, so only when the page is created (job 605).
    private string ComposeBriefing(DateOnly day)
    {
        (OutlookStatus status, IReadOnlyList<Appointment> outlook) = state.OutlookForBriefing(day);
        return Briefing.Compose(
            todos, calendar, calendarFeed, day, state.ReviewsForBriefing(), outlook, OutlookStatusLine.Text(status));
    }

    /// <summary>
    /// Job 1181: the status text of a day's end or standup. A run that created a note with the standard sections says
    /// why: in place of the success text, after the text of a failure (the note exists then, so nothing would say it
    /// again). Else the result's text.
    /// </summary>
    internal static string DayEndStatusText(ActionResult result, bool ok) =>
        result.TemplateProblem is not { } problem ? result.Text
            : ok ? problem
            : $"{result.Text} {problem}";

    private ActionResult EndDayNow(DateOnly day)
    {
        DayEndResult result = dayEnd.CloseDay(day);
        NumberDayEnd(result);
        return DayEndAnswer(result, DayClosedText(result.Moved.Count, result.To)) with
        {
            TemplateProblem = result.TemplateProblem is { } problem ? DailyTemplateText(problem) : null,
        };
    }

    private ActionResult WriteStandupNow(DateOnly day)
    {
        DayEndResult result = dayEnd.RefreshStandup(day, calendar.Zone);
        NumberDayEnd(result);
        ActionResult answer = result.Kind switch
        {
            DayEndKind.Done => new ActionResult(
                ActionKind.Done, result.Changed ? ActionReason.None : ActionReason.Unchanged, StandupWrittenText(day)),
            DayEndKind.Sensitive => new ActionResult(
                result.Changed ? ActionKind.Done : ActionKind.Refused, ActionReason.Locked,
                StandupSensitiveText(result.Name)),
            _ => new ActionResult(
                result.Changed ? ActionKind.Done : ActionKind.Failed, ActionReason.WriteFailed,
                DayEndWriteFailedText(result.Name)),
        };

        // Job 1181: the Standup item can create the day's note too, so it shows the template problem the same way.
        return answer with
        {
            TemplateProblem = result.TemplateProblem is { } problem ? DailyTemplateText(problem) : null,
        };
    }

    // The refusal when the write would give the graph a second template for daily notes (job 1181), else null.
    private static ActionResult? SecondTemplateRefused(string? first) =>
        first is null ? null : Refused(ActionReason.SecondTemplate, SecondTemplateText(first));

    // A day's end that wrote its daily note numbers it (job 343).
    private void NumberDayEnd(DayEndResult result)
    {
        if (result.Changed && result.Kind == DayEndKind.Done)
        {
            NumberWritten(result.Name);
        }
    }

    // The answer for a day's end result; a partial write still counts as a change, so the state is refreshed.
    private static ActionResult DayEndAnswer(DayEndResult result, string doneText)
    {
        ActionKind failed = result.Changed ? ActionKind.Done : ActionKind.Failed;
        return result.Kind switch
        {
            DayEndKind.Done => new ActionResult(
                ActionKind.Done, result.Changed ? ActionReason.None : ActionReason.Unchanged, doneText),
            DayEndKind.Sensitive => new ActionResult(
                result.Changed ? ActionKind.Done : ActionKind.Refused, ActionReason.Locked,
                DayEndSensitiveText(result.Name)),
            DayEndKind.TodosUnreadable => new ActionResult(failed, ActionReason.Unreadable, DayEndTodosUnreadableText),
            _ => new ActionResult(failed, ActionReason.WriteFailed, DayEndWriteFailedText(result.Name)),
        };
    }

    private ActionResult OpenMeetingNoteNow(Appointment appointment)
    {
        string name = MeetingNote.NameFor(appointment);
        try
        {
            // Only a created note takes the attendees' topics; an index that can't be read gives none.
            IReadOnlyList<NoteTopic> topics = notes.TryFind(name, out _) ? [] : state.TopicsFor(appointment.Attendees);
            MeetingNoteResult result = MeetingNote.Ensure(notes, appointment, topics: topics);
            return new ActionResult(
                ActionKind.Done,
                result.Kind == MeetingNoteKind.Created ? ActionReason.None : ActionReason.Unchanged,
                result.Name);
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, MeetingNote.WriteFailedText(name));
        }
    }

    private ActionResult CreateNoteNow(string title)
    {
        string? invalid = NoteStore.ValidateTitle(NoteStore.NormalizeTitle(title));
        if (invalid is not null)
        {
            return Refused(ActionReason.Invalid, invalid);
        }

        try
        {
            NoteInfo created = notes.Create(title);
            return new ActionResult(ActionKind.Done, ActionReason.None, created.Name);
        }
        catch (NoteExistsException e)
        {
            return Refused(ActionReason.Exists, ExistsText(e.Name));
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, CreateFailedText);
        }
    }

    private ActionResult CreateNoteFromTemplateNow(string title, string template)
    {
        try
        {
            TemplateNote prepared = new NoteTemplates(notes).Prepare(title, template, localNow());
            switch (prepared.Kind)
            {
                case TemplateNoteKind.InvalidTitle:
                    return Refused(ActionReason.Invalid, prepared.Text);
                case TemplateNoteKind.Exists:
                    return Refused(ActionReason.Exists, ExistsText(prepared.Title));
                case TemplateNoteKind.TemplatesSensitive:
                    return Refused(ActionReason.Locked, TemplatesSensitiveText);
                case TemplateNoteKind.Missing:
                    return Refused(ActionReason.Missing, TemplateMissingText(prepared.Template, prepared.Templates));
                case TemplateNoteKind.Unreadable:
                    return Failed(ActionReason.Unreadable, TemplateUnreadableText(prepared.Template));
                case TemplateNoteKind.TooBig:
                    return Refused(ActionReason.Invalid, TemplateTooBigText(prepared.Template));
            }

            NoteInfo created = notes.CreateWithText(prepared.Title, prepared.Text);
            return new ActionResult(ActionKind.Done, ActionReason.None, created.Name);
        }
        catch (NoteExistsException e)
        {
            return Refused(ActionReason.Exists, ExistsText(e.Name));
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, CreateFailedText);
        }
    }

    private ActionResult RenameNoteNow(
        NoteReference reference, string newTitle, Confirmation? confirmed, IReadOnlyCollection<string>? shown)
    {
        string title = NoteStore.NormalizeTitle(newTitle);
        string? invalid = NoteStore.ValidateTitle(title);
        if (invalid is not null)
        {
            return Refused(ActionReason.Invalid, invalid);
        }

        try
        {
            bool plain = notes.TryFind(reference, out NoteInfo? source) && source is not null;
            if (!plain && (!notes.TryFindSensitive(reference, out source) || source is null))
            {
                return Refused(ActionReason.Missing, NoteMissingText(reference.Name));
            }

            if (string.Equals(source!.Title, title, StringComparison.Ordinal))
            {
                return new ActionResult(ActionKind.Done, ActionReason.Unchanged, source.Name);
            }

            using JournalDirectory? workspace = plain && reference.Source is null
                ? JournalDirectory.Bind(notes.Root) ?? throw new IOException() : null;
            NoteReference selected = workspace is null ? reference.Resolved(source) : NoteReference.Bound(source, workspace);
            LinkRenamePlan plan = LinkRenamePlan.For(notes, selected, title);
            if (plan.Invalid)
            {
                return Refused(ActionReason.Invalid, LinksInvalidText(plan.OldName, plan.NewName));
            }

            // Job 1181: before the question, so nothing is asked for a rename that is refused anyway.
            if (plain && SecondTemplateRefused(DailyNoteTemplate.SecondTemplateAfterMove(
                    notes, source.Name, source.Parent is { } parent ? parent + "/" + title : title)) is { } second)
            {
                return second;
            }

            if (confirmed is not null && shown is not null
                && !new HashSet<string>(shown, StringComparer.Ordinal).SetEquals(plan.Notes))
            {
                return Refused(ActionReason.LinksChanged, LinksChangedText) with { LinkNotes = plan.Notes };
            }

            if (plan.Notes.Count > 0 && confirmed is null)
            {
                return Refused(ActionReason.NotConfirmed, NotConfirmedText);
            }

            string renamedName;
            NoteInfo? relocated = null;
            if (plain)
            {
                NoteInfo? renamed = notes.Rename(selected, title);
                if (renamed is null)
                {
                    return Refused(ActionReason.Missing, NoteMissingText(reference.Name));
                }

                renamedName = renamed.Name;
                relocated = renamed;
            }
            else
            {
                ActionResult sealedResult = RenameSensitiveNow(source, title);
                if (sealedResult.Kind != ActionKind.Done || sealedResult.Reason == ActionReason.Unchanged)
                {
                    return sealedResult;
                }

                renamedName = sealedResult.Text;
            }

            bool pinnedNotSaved = false;
            if (!string.Equals(source.Name, renamedName, StringComparison.Ordinal))
            {
                string oldName = source.Name;
                ChangeRecent(list => RecentNotes.Renamed(list, oldName, renamedName));
                pinnedNotSaved = !ChangePinned(list => PinnedNotes.Renamed(list, oldName, renamedName));
                ChangeOutline(list => OutlineNotes.Renamed(list, oldName, renamedName));
                ChangeCollapsed(store => store.Renamed(oldName, renamedName));
                state.MoveDecisionOwners(oldName, renamedName);
            }

            return UpdateLinks(plan, renamedName, plain ? source.Name : null, selected.Source)
                with { RelocatedNote = relocated, PinnedNotSaved = pinnedNotSaved };
        }
        catch (NoteExistsException e)
        {
            return Refused(ActionReason.Exists, ExistsText(e.Name));
        }
        catch (ArgumentException)
        {
            // The title is valid (checked above), so the new full reference of the note or a subpage is too long, or a
            // top-level note with subpages would be called calendar.
            return Refused(ActionReason.Invalid, RenameFailedText(reference.Name));
        }
        catch (JournalDirectory.Edit.RecoveryFailure recovery)
        {
            return RecoveryFailed($"rename {reference.Name}", recovery);
        }
        catch (NoteChangedException)
        {
            return Failed(ActionReason.WriteFailed, NoteChangedText(reference.Name));
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, RenameFailedText(reference.Name));
        }
    }

    // After the rename: rewrites the links in every planned note (each under its name after the rename). Never throws;
    // a note that can't be updated is named in the LinksLeft text and the others are still updated. With titleFrom
    // (the plain note's name before the rename, job 353), the renamed note's matching "# <old name>" line is rewritten
    // in the same save as its own links, or in one save of its own when it links nowhere to itself; that save never
    // counts as a link update. A failure after relocation reports the actual name and any recovery locations.
    private ActionResult UpdateLinks(LinkRenamePlan plan, string renamedName, string? titleFrom, INoteFileSource? source)
    {
        int updated = 0;
        List<string> left = [];
        List<string> recoveryFiles = [], notCheckedFiles = [], changedFiles = [];
        bool incomplete = false, headingLeft = false;
        if (titleFrom is not null
            && !plan.Notes.Any(planned => string.Equals(
                NoteLinkRewriter.Moved(planned, plan.OldName, plan.NewName) ?? planned, renamedName, StringComparison.Ordinal)))
        {
            headingLeft = SaveRewrite(renamedName, links: false, titleFrom) is not (NoteSaveResult.Saved or NoteSaveResult.Unchanged);
        }

        foreach (string planned in plan.Notes)
        {
            string current = NoteLinkRewriter.Moved(planned, plan.OldName, plan.NewName) ?? planned;
            bool self = titleFrom is not null && string.Equals(current, renamedName, StringComparison.Ordinal);
            switch (SaveRewrite(current, links: true, self ? titleFrom : null))
            {
                case NoteSaveResult.Saved:
                    updated++;
                    break;
                case NoteSaveResult.Unchanged:
                    break;
                default:
                    left.Add(current);
                    break;
            }
        }

        if (headingLeft || incomplete || left.Count > 0)
        {
            string warning = left.Count > 0 ? LinksLeftText(renamedName, left) : RenamedText(renamedName);
            if (headingLeft)
            {
                warning += " Couldn't update its heading.";
            }
            if (incomplete)
            {
                warning += " Recovery is incomplete."
                    + RecoveryLocationText(new RecoveryPathList(recoveryFiles, notCheckedFiles, changedFiles));
            }
            return new ActionResult(ActionKind.Done, ActionReason.LinksLeft, warning, name: renamedName)
            {
                HasRecoveryDetails = incomplete, RecoveryFiles = recoveryFiles.Distinct(StringComparer.Ordinal).ToArray(),
                NotCheckedFiles = notCheckedFiles, ChangedFiles = changedFiles,
            };
        }

        string text = updated == 0 ? RenamedText(renamedName) : RenamedLinksText(renamedName, updated);
        return new ActionResult(ActionKind.Done, ActionReason.None, text, name: renamedName);

        NoteSaveResult SaveRewrite(string name, bool links, string? oldTitle)
        {
            try
            {
                return UpdateLinksIn(plan, name, links, oldTitle, renamedName, source);
            }
            catch (JournalDirectory.Edit.RecoveryFailure failure)
            {
                incomplete = true;
                recoveryFiles.AddRange(failure.Locations);
                notCheckedFiles.AddRange(failure.NotChecked);
                changedFiles.AddRange(failure.Changed);
                return NoteSaveResult.Missing;
            }
        }
    }

    private ActionResult MergeNotesNow(string target, string source, Confirmation? confirmed)
    {
        if (confirmed is null)
        {
            return Refused(ActionReason.NotConfirmed, NotConfirmedText);
        }

        if (string.Equals(target.Trim(), source.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return Refused(ActionReason.Invalid, MergeSameText);
        }

        try
        {
            // A sensitive note is never opened here: no key-store call.
            if ((notes.TryFindSensitive(target, out NoteInfo? lockedTarget) && lockedTarget is not null)
                || (notes.TryFindSensitive(source, out NoteInfo? lockedSource) && lockedSource is not null))
            {
                return Refused(ActionReason.Locked, MergeSensitiveText);
            }

            if (!notes.TryFind(target, out NoteInfo? kept) || kept is null)
            {
                return Refused(ActionReason.Missing, MergeMissingText(target));
            }

            if (!notes.TryFind(source, out NoteInfo? merged) || merged is null)
            {
                return Refused(ActionReason.Missing, MergeMissingText(source));
            }

            if (string.Equals(kept.Name, merged.Name, StringComparison.OrdinalIgnoreCase))
            {
                return Refused(ActionReason.Invalid, MergeSameText);
            }

            if (notes.Descendants(merged.Name) > 0)
            {
                return Refused(ActionReason.Invalid, MergeSubpagesText(merged.Name));
            }

            EditableNote keptText = notes.ReadForEdit(kept);
            EditableNote mergedText = notes.ReadForEdit(merged);
            if (NoteAttachments.LinkedNames(mergedText.Text).Count > 0
                && !string.Equals(Path.GetDirectoryName(kept.Path), Path.GetDirectoryName(merged.Path), StringComparison.Ordinal))
            {
                return Refused(ActionReason.Invalid, MergeAttachmentsText(merged.Name));
            }

            LinkRenamePlan plan = LinkRenamePlan.ForMerge(notes, kept.Name, merged.Name);
            if (plan.Invalid
                || !NoteLinkRewriter.TryRewrite(keptText.Text, plan.Before, plan.After, plan.OldName, plan.NewName, out string keptRewritten)
                || !NoteLinkRewriter.TryRewrite(mergedText.Text, plan.Before, plan.After, plan.OldName, plan.NewName, out string mergedRewritten))
            {
                return Refused(ActionReason.Invalid, MergeLinksInvalidText(merged.Name, kept.Name));
            }

            string combined = keptRewritten.TrimEnd('\n') + "\n\n" + mergedRewritten;
            string onDisk = keptText.HadCrlf ? combined.Replace("\n", "\r\n", StringComparison.Ordinal) : combined;
            long size = Encoding.UTF8.GetByteCount(onDisk) + (keptText.HadBom ? 3 : 0);
            if (size > NoteStore.MaxEditBytes)
            {
                return Refused(ActionReason.Invalid, MergeTooBigText);
            }

            // Job 1181: the target's merged text counts; the source, which goes, does not.
            if (SecondTemplateRefused(DailyNoteTemplate.SecondTemplate(notes, [(kept.Name, combined)], [merged.Name])) is { } second)
            {
                return second;
            }

            // The source's bytes as they were read are its last version; a file changed since then is not merged.
            byte[] sourceBytes;
            try
            {
                sourceBytes = BoundedFile.Read(merged.Path, NoteStore.MaxEditBytes);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return Refused(ActionReason.Missing, MergeMissingText(merged.Name));
            }

            if (!string.Equals(EditableNote.Hash(sourceBytes), mergedText.Version, StringComparison.Ordinal))
            {
                return Refused(ActionReason.ChangedOnDisk, MergeChangedText(merged.Name));
            }

            try
            {
                state.HistoryStore.Keep(merged.Path, sourceBytes);
            }
            catch (Exception)
            {
                return Failed(ActionReason.WriteFailed, MergeKeepFailedText(merged.Name));
            }

            // Job 1110: the source's markers of this folder stay its own in another folder's note.
            state.JoinPastedDecisions(kept.Name, combined);
            NoteSaveResult saved;
            try
            {
                saved = notes.SaveIfUnchanged(keptText, combined, out _, state.HistoryStore);
            }
            catch (Exception)
            {
                return Failed(ActionReason.WriteFailed, MergeFailedText(kept.Name));
            }

            switch (saved)
            {
                case NoteSaveResult.Saved:
                case NoteSaveResult.Unchanged:
                    break;
                case NoteSaveResult.ChangedOnDisk:
                    return Refused(ActionReason.ChangedOnDisk, MergeChangedText(kept.Name));
                case NoteSaveResult.Missing:
                    return Refused(ActionReason.Missing, MergeMissingText(kept.Name));
                case NoteSaveResult.TooLarge:
                    return Refused(ActionReason.Invalid, MergeTooBigText);
                default:
                    return Failed(ActionReason.WriteFailed, MergeFailedText(kept.Name));
            }

            AfterMergeTargetSaved?.Invoke();

            // A source edited after it was read keeps that text as a newer version. When that fails, the source stays
            // on disk, so an edit made during the merge is never lost (job 615).
            byte[] now;
            try
            {
                now = BoundedFile.Read(merged.Path, NoteStore.MaxEditBytes);
                state.HistoryStore.Keep(merged.Path, now);
            }
            catch (Exception)
            {
                return new ActionResult(
                    ActionKind.Failed, ActionReason.SourceKept, MergeSourceKeptText(merged.Name, kept.Name), name: kept.Name);
            }

            // Job 956: a source edited during the merge stays, so the edit stays in the open note too.
            if (!string.Equals(EditableNote.Hash(now), mergedText.Version, StringComparison.Ordinal))
            {
                return new ActionResult(
                    ActionKind.Failed, ActionReason.SourceKept, MergeSourceChangedText(merged.Name, kept.Name), name: kept.Name);
            }

            // Job 956: a subpage created during the merge would go with the source's subtree, so the source stays. The
            // small gap between this re-check and the Delete below is accepted.
            if (notes.Descendants(merged.Name) > 0)
            {
                return new ActionResult(
                    ActionKind.Failed, ActionReason.SourceKept, MergeSourceSubpageText(merged.Name, kept.Name), name: kept.Name);
            }

            notes.Delete(merged.Name, removeHistory: false, removeAttachments: false);
            string mergedName = merged.Name;
            ChangeRecent(list => RecentNotes.Removed(list, mergedName));
            bool pinnedNotSaved = !ChangePinned(list => PinnedNotes.Removed(list, mergedName));
            ChangeOutline(list => OutlineNotes.Removed(list, mergedName));
            ChangeCollapsed(store => store.Removed(mergedName));
            // Job 349: with the source gone its numbers pass to the kept note; new !d markers get numbers.
            NumberWritten(kept.Name);
            return UpdateMergeLinks(plan, merged.Name, kept.Name) with { PinnedNotSaved = pinnedNotSaved };
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, MergeFailedText(target));
        }
    }

    // After a merge: rewrites the links in every planned note. Never throws; a note that can't be updated is named in
    // the LinksLeft text and the others are still updated.
    private ActionResult UpdateMergeLinks(LinkRenamePlan plan, string source, string target)
    {
        int updated = 0;
        List<string> left = [];
        foreach (string planned in plan.Notes)
        {
            switch (UpdateLinksIn(plan, planned))
            {
                case NoteSaveResult.Saved:
                    updated++;
                    break;
                case NoteSaveResult.Unchanged:
                    break;
                default:
                    left.Add(planned);
                    break;
            }
        }

        if (left.Count > 0)
        {
            return new ActionResult(
                ActionKind.Done, ActionReason.LinksLeft, MergeLinksLeftText(source, target, left), name: target);
        }

        string text = updated == 0 ? MergedText(source, target) : MergedLinksText(source, target, updated);
        return new ActionResult(ActionKind.Done, ActionReason.None, text, name: target);
    }

    // One note's link update: read, rewrite, save with the history; read again when it changed on disk in between.
    // Saved or Unchanged when done; any other value (a failed check counts as Missing) means the links are left.
    // With links false only the title line is rewritten (titleFrom to titleTo, NoteTitleLine) and BeforeLinkSave is
    // not called; with titleFrom set the title line is rewritten after the links, in the same save.
    private NoteSaveResult UpdateLinksIn(LinkRenamePlan plan, string current) =>
        UpdateLinksIn(plan, current, links: true, null, null);

    private NoteSaveResult UpdateLinksIn(
        LinkRenamePlan plan, string current, bool links, string? titleFrom, string? titleTo, INoteFileSource? source = null)
    {
        try
        {
            for (int attempt = 0; attempt < LinkUpdateTries; attempt++)
            {
                if (!notes.TryFind(NoteReference.Stored(current), out NoteInfo? found) || found is null)
                {
                    return NoteSaveResult.Missing;
                }

                EditableNote opened = source is null ? notes.ReadForEdit(found)
                    : NoteStore.ReadSelectedForEdit(found, NoteReference.Bound(found, source));
                string rewritten = opened.Text;
                if (links && !NoteLinkRewriter.TryRewrite(
                    opened.Text, plan.Before, plan.After, plan.OldName, plan.NewName, out rewritten))
                {
                    return NoteSaveResult.Missing;
                }

                if (titleFrom is not null && titleTo is not null)
                {
                    rewritten = NoteTitleLine.Rewrite(rewritten, titleFrom, titleTo);
                }

                if (ReferenceEquals(rewritten, opened.Text))
                {
                    return NoteSaveResult.Unchanged;
                }

                if (links)
                {
                    BeforeLinkSave?.Invoke(current);
                }

                string text = Numbered(found.Name, rewritten);
                NoteSaveResult result = notes.SaveIfUnchanged(opened, text, out _, state.HistoryStore);
                if (result == NoteSaveResult.Saved)
                {
                    state.RecordSavedDecisions(text);
                }

                if (result != NoteSaveResult.ChangedOnDisk)
                {
                    return result;
                }
            }

            return NoteSaveResult.ChangedOnDisk;
        }
        catch (Exception e) when (e is not JournalDirectory.Edit.RecoveryFailure)
        {
            return NoteSaveResult.Missing;
        }
    }

    private ActionResult CreateSubpageNow(NoteReference parent, string title)
    {
        string normalized = NoteStore.NormalizeTitle(title);
        string? invalid = NoteStore.ValidateTitle(normalized);
        if (invalid is not null)
        {
            return Refused(ActionReason.Invalid, invalid);
        }

        try
        {
            if (!notes.TryFind(parent, out NoteInfo? owner) || owner is null)
            {
                return Refused(ActionReason.Missing, NoteMissingText(parent.Name));
            }

            if (owner.Name.Length + 1 + normalized.Length > NoteStore.MaxNameLength)
            {
                return Refused(ActionReason.Invalid, NameTooLongText);
            }

            NoteInfo created = notes.CreateChild(parent.Resolved(owner), normalized);
            return new ActionResult(ActionKind.Done, ActionReason.None, created.Name);
        }
        catch (NoteExistsException e)
        {
            return Refused(ActionReason.Exists, ExistsText(e.Name));
        }
        catch (NoteChangedException)
        {
            return Failed(ActionReason.WriteFailed, NoteChangedText(parent.Name));
        }
        catch (ArgumentException)
        {
            return Refused(ActionReason.Invalid, NoSubpagesText(parent.Name));
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, CreateFailedText);
        }
    }

    private ActionResult CreateAppointmentNoteNow(Appointment appointment, string title)
    {
        string normalized = NoteStore.NormalizeTitle(title);
        string? invalid = NoteStore.ValidateTitle(normalized);
        if (invalid is not null)
        {
            return Refused(ActionReason.Invalid, invalid);
        }

        NoteInfo parent;
        try
        {
            if (notes.TryFindSensitive(MeetingNote.FolderName, out _))
            {
                return Refused(ActionReason.Locked, NoSubpagesText(MeetingNote.FolderName));
            }

            parent = MeetingNote.EnsurePage(notes, appointment);
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, CreateFailedText);
        }

        return CreateSubpageNow(parent.Name, title);
    }

    // What a link's target names, by the one set of name rules for its check and its creation: an answer (the note exists,
    // or the refusal), or no answer with the title of each level and the full name that would be created, existing parents
    // in their own spelling. Reads only; throws when the notes can't be listed.
    private (ActionResult? Answer, string[] Segments, string Name) PlanLinkedNote(string target, bool whole)
    {
        string typed = whole ? target.Trim() : NoteLinkParser.Split(target).Note.Trim();
        if (typed.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
        {
            typed = typed[..^3];
        }

        // Each segment is checked on its own, so no "..", "\", ":" or leading "." ever reaches a path. A name already
        // on disk may hold an invisible character (made before that check); a missing one is checked below.
        string[] segments = typed.Split('/').Select(NoteStore.NormalizeTitle).ToArray();
        string full = string.Join("/", segments);
        foreach (string segment in segments)
        {
            string? invalid = NoteStore.ValidateStoredTitle(segment);
            if (invalid is not null)
            {
                return (Refused(ActionReason.Invalid, invalid), segments, full);
            }
        }

        if (full.Length > NoteStore.MaxNameLength)
        {
            return (Refused(ActionReason.Invalid, NameTooLongText), segments, full);
        }

        if (notes.TryFind(full, out NoteInfo? existing) && existing is not null)
        {
            return (new ActionResult(ActionKind.Done, ActionReason.Unchanged, existing.Name), segments, full);
        }

        if (segments.Length == 1 && notes.TryFindSensitive(full, out NoteInfo? sealedNote) && sealedNote is not null)
        {
            return (new ActionResult(ActionKind.Done, ActionReason.Unchanged, sealedNote.Name), segments, full);
        }

        if (segments.Length > 1)
        {
            // Nothing is created under the calendar note or a sealed note, and no key is asked for.
            if (string.Equals(segments[0], CalendarStore.FolderName, StringComparison.OrdinalIgnoreCase))
            {
                string shown = notes.TryFind(segments[0], out NoteInfo? calendarNote) && calendarNote is not null
                    ? calendarNote.Name
                    : segments[0];
                return (Refused(ActionReason.Invalid, NoSubpagesText(shown)), segments, full);
            }

            if (notes.TryFindSensitive(segments[0], out NoteInfo? sealedParent) && sealedParent is not null)
            {
                return (Refused(ActionReason.Locked, NoSubpagesText(sealedParent.Name)), segments, full);
            }
        }

        // Every segment from the first missing one on is a new name, so it must pass ValidateTitle before
        // anything is written.
        string? name = null;
        bool missing = false;
        foreach (string segment in segments)
        {
            string wanted = name is null ? segment : name + "/" + segment;
            if (!missing && notes.TryFind(wanted, out NoteInfo? found) && found is not null)
            {
                name = found.Name;
                continue;
            }

            missing = true;
            name = wanted;
            string? invalid = NoteStore.ValidateTitle(segment);
            if (invalid is not null)
            {
                return (Refused(ActionReason.Invalid, invalid), segments, full);
            }
        }

        return (null, segments, name ?? full);
    }

    private ActionResult CreateLinkedNoteNow(string target, bool whole)
    {
        NoteInfo? parent = null;
        string full = target;
        try
        {
            (ActionResult? answer, string[] segments, full) = PlanLinkedNote(target, whole);
            if (answer is not null)
            {
                return answer;
            }

            for (int i = 0; i < segments.Length; i++)
            {
                string wanted = parent is null ? segments[i] : parent.Name + "/" + segments[i];
                if (notes.TryFind(wanted, out NoteInfo? found) && found is not null)
                {
                    if (i == segments.Length - 1)
                    {
                        return new ActionResult(ActionKind.Done, ActionReason.Unchanged, found.Name);
                    }

                    parent = found;
                    continue;
                }

                try
                {
                    parent = parent is null ? notes.Create(segments[i]) : notes.CreateChild(parent.Name, segments[i]);
                }
                catch (NoteExistsException)
                {
                    // Created by someone else between the check and the write.
                    if (!notes.TryFind(wanted, out found) || found is null)
                    {
                        return Refused(ActionReason.Exists, ExistsText(wanted));
                    }

                    if (i == segments.Length - 1)
                    {
                        return new ActionResult(ActionKind.Done, ActionReason.Unchanged, found.Name);
                    }

                    parent = found;
                }
            }

            return new ActionResult(ActionKind.Done, ActionReason.None, parent!.Name);
        }
        catch (ArgumentException)
        {
            // A parent that can't hold subpages (below calendar, or a title that can't be a folder).
            return Refused(ActionReason.Invalid, NoSubpagesText(parent?.Name ?? full));
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, CreateFailedText);
        }
    }

    private ActionResult OpenItemNow(int item)
    {
        try
        {
            WorkItemPage page = WorkItems.EnsurePage(notes, item);
            return page.Kind switch
            {
                WorkItemPageKind.Sensitive => Refused(ActionReason.Locked, ItemSensitiveText(page.Name)),
                WorkItemPageKind.Created => new ActionResult(ActionKind.Done, ActionReason.None, page.Name),
                _ => new ActionResult(ActionKind.Done, ActionReason.Unchanged, page.Name),
            };
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, CreateFailedText);
        }
    }

    private GraphRegistry? GraphsOrNull() => state.Graphs;

    // The one place a graph is registered: Add graph and a restore (job 1088).
    private ActionResult RegisterNow(string name, string path, string done) =>
        GraphChangeNow(GraphsOrNull()?.Register(name, path), done);

    // A graph registry change as an action result: Done with done's text, a refusal or failure with the registry's
    // fixed text (never an exception's).
    private static ActionResult GraphChangeNow(GraphChange? change, string done) => change?.Kind switch
    {
        GraphChangeKind.Done => new ActionResult(ActionKind.Done, ActionReason.None, done),
        GraphChangeKind.Refused => Refused(ActionReason.Invalid, change.Text),
        GraphChangeKind.Failed => Failed(ActionReason.WriteFailed, change.Text),
        _ => Refused(ActionReason.Unreadable, GraphRegistry.UnreadableText),
    };

    private ActionResult AddRepositoryNow(string typed)
    {
        try
        {
            IReadOnlyList<string> current = settings.ReadRepositories();
            RepositoryCheck check = Repositories.CheckAdd(current, typed, out string folder);
            switch (check)
            {
                case RepositoryCheck.Blank:
                    return Refused(ActionReason.Invalid, RepositoryBlankText);
                case RepositoryCheck.TooLong:
                    return Refused(ActionReason.Invalid, RepositoryTooLongText);
                case RepositoryCheck.Relative:
                    return Refused(ActionReason.Invalid, RepositoryRelativeText);
                case RepositoryCheck.Missing:
                    return Refused(ActionReason.Missing, RepositoryMissingText(folder));
                case RepositoryCheck.Duplicate:
                    return Refused(ActionReason.Exists, RepositoryDuplicateText(folder));
                case RepositoryCheck.Full:
                    return Refused(ActionReason.Invalid, RepositoryFullText);
            }

            settings.SaveRepositories([.. current, folder]);
            return new ActionResult(ActionKind.Done, ActionReason.None, RepositoryAddedText(folder));
        }
        catch (SettingsTooLargeException)
        {
            return Refused(ActionReason.Invalid, SettingsNotSavedText);
        }
        catch (SettingsStoreException)
        {
            return Failed(ActionReason.Unreadable, RepositoryUnreadableText);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException)
        {
            return Failed(ActionReason.WriteFailed, SettingsNotSavedText);
        }
    }

    private ActionResult ActivateProNow(string key)
    {
        string trimmed = key.Trim();
        if (trimmed.Length == 0)
        {
            return Refused(ActionReason.Invalid, DesktopText.ProEmptyKeyText);
        }

        Pro pro = state.Pro;
        LicenceCheck check = pro.Check(trimmed);
        if (check.Licence is not { } licence)
        {
            return Refused(ActionReason.Invalid, DesktopText.ProKeyRefusedText(check.Problem ?? LicenceKey.Malformed));
        }

        ILicenceStore store = pro.Store;
        if (!store.IsSupported)
        {
            return Refused(ActionReason.NoKeys, DesktopText.ProUnsupportedText);
        }

        if (store.WriteRefusal is { } refusal)
        {
            return Refused(ActionReason.NoKeys, refusal);
        }

        try
        {
            store.Write(trimmed);
        }
        catch (Exception)
        {
            pro.Forget();
            return Failed(ActionReason.WriteFailed, DesktopText.ProStoreFailedText);
        }

        pro.Forget();
        try
        {
            state.ActivationFile?.Write(licence);
        }
        catch (Exception)
        {
            try
            {
                store.Delete();
            }
            catch (Exception)
            {
                return Failed(ActionReason.WriteFailed, DesktopText.ProFileFailedKeyLeftText);
            }
            finally
            {
                pro.Forget();
            }

            return Failed(ActionReason.WriteFailed, DesktopText.ProFileFailedText);
        }

        return new ActionResult(ActionKind.Done, ActionReason.None, DesktopText.ProActivatedText(licence.Name, licence.Until));
    }

    private ActionResult RemoveProNow(Confirmation? confirmation)
    {
        if (confirmation is null)
        {
            return Refused(ActionReason.NotConfirmed, NotConfirmedText);
        }

        Pro pro = state.Pro;
        ILicenceStore store = pro.Store;
        if (!store.IsSupported)
        {
            return Refused(ActionReason.NoKeys, DesktopText.ProUnsupportedText);
        }

        bool removed;
        try
        {
            removed = store.Delete();
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, DesktopText.ProRemoveFailedText);
        }
        finally
        {
            pro.Forget();
        }

        RemoveOldLicence();

        try
        {
            state.ActivationFile?.Delete();
        }
        catch (Exception)
        {
            return removed
                ? Failed(ActionReason.WriteFailed, DesktopText.ProFileLeftText)
                : Failed(ActionReason.WriteFailed, DesktopText.ProRemoveFailedText);
        }

        return removed
            ? new ActionResult(ActionKind.Done, ActionReason.None, DesktopText.ProRemovedText)
            : new ActionResult(ActionKind.Done, ActionReason.Unchanged, DesktopText.ProNothingToRemoveText);
    }

    // Job 634: also clears the old licence item, so a removed licence is not moved back at the next start. Best effort:
    // a failure leaves the old item and never changes the result.
    private void RemoveOldLicence()
    {
        try
        {
            if (state.OldLicenceStore is { IsSupported: true } old)
            {
                old.Delete();
            }
        }
        catch (Exception)
        {
            // The result is about the current item; the old one stays until the next remove.
        }
    }

    private ActionResult MoveProNow()
    {
        if (state.OldLicenceStore is not { } old)
        {
            return new ActionResult(ActionKind.Done, ActionReason.Unchanged, string.Empty);
        }

        Pro pro = state.Pro;
        LicenceMoveOutcome outcome = LicenceMove.Run(pro.Store, old);
        switch (outcome)
        {
            case LicenceMoveOutcome.Moved:
            case LicenceMoveOutcome.MovedOldKept:
                pro.Forget();
                return new ActionResult(ActionKind.Done, ActionReason.None, string.Empty);
            case LicenceMoveOutcome.Failed:
                pro.Forget();
                return new ActionResult(ActionKind.Failed, ActionReason.WriteFailed, string.Empty);
            case LicenceMoveOutcome.Refused:
                return new ActionResult(ActionKind.Failed, ActionReason.WriteFailed, string.Empty);
            default:
                return new ActionResult(ActionKind.Done, ActionReason.Unchanged, string.Empty);
        }
    }

    // One write of habits.json: the store reads first, so an unreadable file is never overwritten.
    private ActionResult HabitNow(Func<HabitStore, HabitChange> change, Func<string> doneText)
    {
        try
        {
            return change(new HabitStore(notes.Root)) switch
            {
                HabitChange.Done => new ActionResult(ActionKind.Done, ActionReason.None, doneText()),
                HabitChange.Unchanged => new ActionResult(ActionKind.Done, ActionReason.Unchanged, doneText()),
                HabitChange.BadName => Refused(ActionReason.Invalid, HabitNameInvalidText),
                HabitChange.Duplicate => Refused(ActionReason.Exists, HabitDuplicateText),
                HabitChange.TooManyActive => Refused(ActionReason.Invalid, HabitTooManyActiveText),
                HabitChange.TooMany => Refused(ActionReason.Invalid, HabitTooManyText),
                HabitChange.TooLarge => Refused(ActionReason.Invalid, HabitTooLargeText),
                _ => Refused(ActionReason.Missing, HabitMissingText),
            };
        }
        catch (HabitFileException)
        {
            return Failed(ActionReason.Unreadable, HabitUnreadableText);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException)
        {
            return Failed(ActionReason.WriteFailed, HabitNotSavedText);
        }
    }

    private ActionResult RemoveRepositoryNow(string folder)
    {
        try
        {
            IReadOnlyList<string> current = settings.ReadRepositories();
            if (!current.Contains(folder, StringComparer.Ordinal))
            {
                return Refused(ActionReason.Missing, RepositoryGoneText);
            }

            settings.SaveRepositories([.. current.Where(f => !string.Equals(f, folder, StringComparison.Ordinal))]);
            return new ActionResult(ActionKind.Done, ActionReason.None, RepositoryRemovedText(folder));
        }
        catch (SettingsTooLargeException)
        {
            return Refused(ActionReason.Invalid, SettingsNotSavedText);
        }
        catch (SettingsStoreException)
        {
            return Failed(ActionReason.Unreadable, RepositoryUnreadableText);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return Failed(ActionReason.WriteFailed, SettingsNotSavedText);
        }
    }

    private ActionResult OpenPersonNow(string name) => PersonPage(name);

    // The page of the person name (a full name or one person's alias), created with the person template when missing;
    // shared by OpenPerson and ImportMail (job 1002). A sealed people note is refused with no key-store call.
    private ActionResult PersonPage(string name)
    {
        string? person = PersonParser.NormalizeTyped(name);
        if (person is null)
        {
            return Refused(ActionReason.Invalid, PersonRefusedText(TagParser.CollapseWhitespace(name)));
        }

        try
        {
            // A sealed people note is never opened or added to: no key is asked for and nothing is written.
            if (notes.TryFindSensitive(People.FolderName, out _))
            {
                return Refused(ActionReason.Locked, PersonRefusedText(person));
            }

            // A full name or the alias of one person opens that person's page; a shared alias links to no one.
            AliasResolution resolved = PersonAliases.Load(notes).Resolve(person);
            if (resolved.Kind == AliasResolutionKind.Ambiguous)
            {
                return Refused(ActionReason.Ambiguous, PersonAliases.AmbiguousText(person, resolved.Titles));
            }

            person = resolved.Person ?? person;
            bool created = false;
            if (!notes.TryFind(People.FolderName, out NoteInfo? folder) || folder is null)
            {
                try
                {
                    folder = notes.Create(People.FolderName);
                    created = true;
                }
                catch (NoteExistsException)
                {
                    // Created by someone else between the check and the write.
                    if (!notes.TryFind(People.FolderName, out folder) || folder is null)
                    {
                        return Refused(ActionReason.Locked, PersonRefusedText(person));
                    }
                }
            }

            if (notes.TryFind(folder.Name + "/" + person, out NoteInfo? page) && page is not null)
            {
                return new ActionResult(ActionKind.Done, created ? ActionReason.None : ActionReason.Unchanged, page.Name);
            }

            if (notes.TryFindSensitive(folder.Name + "/" + person, out NoteInfo? sealedPage) && sealedPage is not null)
            {
                return new ActionResult(ActionKind.Done, created ? ActionReason.None : ActionReason.Unchanged, sealedPage.Name);
            }

            if (folder.Name.Length + 1 + person.Length > NoteStore.MaxNameLength)
            {
                return Refused(ActionReason.Invalid, PersonRefusedText(person));
            }

            try
            {
                // The new page comes with one empty line per attribute of the type person (types/person or the built-in).
                string body = PageTypes.Template(PageTypes.Find(PageTypes.Load(notes), PageTypes.Person));
                NoteInfo child = notes.CreateChild(folder.Name, person, body);
                return new ActionResult(ActionKind.Done, ActionReason.None, child.Name);
            }
            catch (NoteExistsException)
            {
                // Created by someone else between the check and the write.
                return notes.TryFind(folder.Name + "/" + person, out page) && page is not null
                    ? new ActionResult(ActionKind.Done, created ? ActionReason.None : ActionReason.Unchanged, page.Name)
                    : Refused(ActionReason.Exists, PersonRefusedText(person));
            }
        }
        catch (ArgumentException)
        {
            return Refused(ActionReason.Invalid, PersonRefusedText(person));
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, CreateFailedText);
        }
    }

    private ActionResult MoveNoteNow(NoteReference reference, string newParent)
    {
        try
        {
            if (!notes.TryFind(reference, out NoteInfo? source) || source is null)
            {
                return Refused(ActionReason.Missing, NoteMissingText(reference.Name));
            }

            NoteInfo? owner = null;
            string typed = newParent.Trim();
            if (typed.Length > 0)
            {
                // The typed parent is only ever matched against the note list, never turned into a path.
                if (!notes.TryFind(typed, out owner) || owner is null)
                {
                    return Refused(ActionReason.Missing, NoParentText(typed));
                }

                if (string.Equals(owner.Name, source.Name, StringComparison.Ordinal)
                    || owner.Name.StartsWith(source.Name + "/", StringComparison.Ordinal))
                {
                    return Refused(ActionReason.Invalid, MoveUnderItselfText);
                }
            }

            if (string.Equals(owner?.Name, source.Parent, StringComparison.Ordinal))
            {
                return new ActionResult(ActionKind.Done, ActionReason.Unchanged, source.Name);
            }

            if (SecondTemplateRefused(DailyNoteTemplate.SecondTemplateAfterMove(
                    notes, source.Name, owner is null ? source.Title : owner.Name + "/" + source.Title)) is { } second)
            {
                return second;
            }

            using JournalDirectory? workspace = reference.Source is null
                ? JournalDirectory.Bind(notes.Root) ?? throw new IOException() : null;
            NoteReference selected = workspace is null ? reference.Resolved(source) : NoteReference.Bound(source, workspace);
            NoteInfo? moved = attachments.MoveWithNote(selected, owner?.Reference);
            if (moved is null)
            {
                return Refused(ActionReason.Missing, NoteMissingText(reference.Name));
            }

            bool pinnedNotSaved = false;
            if (!string.Equals(source.Name, moved.Name, StringComparison.Ordinal))
            {
                string oldName = source.Name;
                ChangeRecent(list => RecentNotes.Renamed(list, oldName, moved.Name));
                pinnedNotSaved = !ChangePinned(list => PinnedNotes.Renamed(list, oldName, moved.Name));
                ChangeOutline(list => OutlineNotes.Renamed(list, oldName, moved.Name));
                ChangeCollapsed(store => store.Renamed(oldName, moved.Name));
                state.MoveDecisionOwners(oldName, moved.Name);
            }

            return new ActionResult(ActionKind.Done, ActionReason.None, moved.Name)
            {
                RelocatedNote = moved, PinnedNotSaved = pinnedNotSaved,
            };
        }
        catch (NoteExistsException e)
        {
            return Refused(ActionReason.Exists, ExistsText(e.Name));
        }
        catch (ArgumentException)
        {
            // Below the calendar note, or a full reference over NoteStore.MaxNameLength for the note or a subpage.
            return Refused(ActionReason.Invalid, CantMoveText(reference.Name, newParent.Trim()));
        }
        catch (JournalDirectory.Edit.RecoveryFailure recovery)
        {
            return RecoveryFailed($"move {reference.Name}", recovery);
        }
        catch (Exception e) when (e is NoteChangedException || e.InnerException is NoteChangedException)
        {
            // Also when the attachments' move gave up because the note's own move found it changed.
            return Failed(ActionReason.WriteFailed, NoteChangedText(reference.Name));
        }
        catch (AttachmentMoveException)
        {
            return Failed(ActionReason.WriteFailed, AttachmentsMoveFailedText(reference.Name));
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, MoveFailedText(reference.Name));
        }
    }

    private ActionResult DeleteNoteNow(NoteReference reference, Confirmation? confirmed, JournalDirectory.Edit.DeleteSelection? selection)
    {
        if (confirmed is null)
        {
            return Refused(ActionReason.NotConfirmed, NotConfirmedText);
        }

        try
        {
            // The names the note links are read before it goes; an unreadable note removes no attachment.
            notes.TryFind(reference, out NoteInfo? plain);
            NoteReference selected = plain is null ? reference : reference.Resolved(plain);
            using JournalDirectory? directory = selection is not null && reference.Source is null
                ? JournalDirectory.Bind(notes.Root) ?? throw new IOException() : null;
            if (directory is not null && plain is not null)
            {
                selected = NoteReference.Bound(plain, directory);
            }
            using NoteFileEdit? edit = plain is null ? null : selected.BeginEdit();
            if (selection is not null)
            {
                selection.Verify(edit as JournalDirectory.Edit ?? throw new IOException());
            }
            IReadOnlyList<string> linked = plain is null ? [] : attachments.LinkedNamesOf(selected, edit);
            if (plain is not null && notes.Delete(selected, removeHistory: true, removeAttachments: true, edit, linked,
                selection?.Histories, out bool backupLeft))
            {
                // A file the cleanup can't remove stays and the delete is still done.
                if (edit is null)
                {
                    attachments.RemoveUnlinked(plain, linked);
                }
                ChangeRecent(list => RecentNotes.Removed(list, plain.Name));
                bool pinnedNotSaved = !ChangePinned(list => PinnedNotes.Removed(list, plain.Name));
                ChangeOutline(list => OutlineNotes.Removed(list, plain.Name));
                ChangeCollapsed(store => store.Removed(plain.Name));

                return new ActionResult(ActionKind.Done, ActionReason.None, reference.Name)
                {
                    BackupLeft = backupLeft, PinnedNotSaved = pinnedNotSaved,
                };
            }

            // A sensitive note is deleted without being opened: no private-key call.
            if (notes.TryFindSensitive(reference, out NoteInfo? locked) && locked is not null
                && notes.DeleteSensitive(locked.Reference, removeHistory: true, out IReadOnlyList<string> plainLeft,
                    out bool sealedBackupLeft))
            {
                state.Session.Close(locked.Name);
                ChangeRecent(list => RecentNotes.Removed(list, locked.Name));
                bool lockedPinnedNotSaved = !ChangePinned(list => PinnedNotes.Removed(list, locked.Name));
                ChangeOutline(list => OutlineNotes.Removed(list, locked.Name));
                ChangeCollapsed(store => store.Removed(locked.Name));
                if (plainLeft.Count > 0)
                {
                    // Readable versions from before the note was sealed are still on disk: never a plain Done.
                    string folder = NoteHistory.FolderFor(locked.Path);
                    return new ActionResult(ActionKind.Done, ActionReason.PlainHistoryLeft, reference.Name)
                    {
                        RecoveryFolder = folder, RecoveryFiles = plainLeft.Where(path => path != folder).ToArray(),
                        BackupLeft = sealedBackupLeft, PinnedNotSaved = lockedPinnedNotSaved,
                    };
                }
                return new ActionResult(ActionKind.Done, ActionReason.None, reference.Name)
                {
                    BackupLeft = sealedBackupLeft, PinnedNotSaved = lockedPinnedNotSaved,
                };
            }

            return Refused(ActionReason.Missing, NoteMissingText(reference.Name));
        }
        catch (JournalDirectory.Edit.RecoveryFailure recovery)
        {
            return RecoveryFailed($"delete {reference.Name}", recovery);
        }
        catch (JournalDirectory.Edit.AttachmentGrewException)
        {
            return Failed(ActionReason.WriteFailed, AttachmentChangedDeleteText(reference.Name));
        }
        catch (NoteChangedException)
        {
            return Failed(ActionReason.WriteFailed, NoteChangedText(reference.Name));
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, DeleteFailedText(reference.Name));
        }
    }

    private ActionResult OpenExternallyNow(NoteReference reference)
    {
        NoteInfo? note;
        try
        {
            if (!notes.TryFind(reference, out note) || note is null)
            {
                // A sensitive note never leaves the app.
                return notes.TryFindSensitive(reference, out _)
                    ? Refused(ActionReason.Invalid, OpenExternallyText(reference.Name))
                    : Refused(ActionReason.Missing, NoteMissingText(reference.Name));
            }

            if (!IsLaunchable(note.Path))
            {
                return Refused(ActionReason.Invalid, OpenExternallyText(reference.Name));
            }
        }
        catch (Exception)
        {
            return Refused(ActionReason.Invalid, OpenExternallyText(reference.Name));
        }

        try
        {
            launcher.Launch(note.Path);
            return new ActionResult(ActionKind.Done, ActionReason.None, note.Name);
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, OpenExternallyText(reference.Name));
        }
    }

    private ActionResult AttachFilesNow(NoteReference reference, int count, IReadOnlyList<DroppedFile> files) =>
        AttachEach(reference, count, files, AttachOne);

    private ActionResult ImportMailNow(DroppedFiles dropped)
    {
        if (dropped.Count != 1 || dropped.Files.Count != 1)
        {
            return Refused(ActionReason.Invalid, MailOneFileText);
        }

        DroppedFile file = dropped.Files[0];
        if (file.Size > NoteAttachments.MaxBytes || file.Bytes is { LongLength: > NoteAttachments.MaxBytes })
        {
            return Refused(ActionReason.Invalid, MailTooLargeText);
        }

        MailContent? mail;
        try
        {
            mail = file.Bytes is null || !file.Name.EndsWith(".eml", StringComparison.OrdinalIgnoreCase)
                ? null
                : EmlParser.Parse(file.Bytes);
        }
        catch (Exception)
        {
            mail = null;
        }

        if (mail is null)
        {
            return Refused(ActionReason.Unreadable, MailUnreadableText);
        }

        try
        {
            // A sealed mail note is never opened or added to: no key is asked for and nothing is written.
            if (notes.TryFindSensitive(MailNote.FolderName, out _))
            {
                return Refused(ActionReason.Locked, MailSealedText);
            }

            if (!notes.TryFind(MailNote.FolderName, out NoteInfo? folder) || folder is null)
            {
                try
                {
                    folder = notes.Create(MailNote.FolderName);
                }
                catch (NoteExistsException)
                {
                    // Created by someone else between the check and the write.
                    if (!notes.TryFind(MailNote.FolderName, out folder) || folder is null)
                    {
                        return Refused(ActionReason.Locked, MailSealedText);
                    }
                }
            }

            string title = MailNote.TitleFor(mail, DateOnly.FromDateTime(localNow()), state.Zone);
            NoteInfo? note = null;
            for (int n = 1; n <= NoteAttachments.MaxClash && note is null; n++)
            {
                string tried = n == 1 ? title : MailNote.Numbered(title, n);
                try
                {
                    note = notes.CreateChild(folder.Name, tried, string.Empty);
                }
                catch (NoteExistsException)
                {
                    // Taken: try the next number.
                }
            }

            if (note is null)
            {
                return Failed(ActionReason.Exists, CreateFailedText);
            }

            List<string> kept = [];
            List<string> notKept = [];
            foreach (MailAttachment attachment in mail.Attachments)
            {
                if (kept.Count < MailNote.MaxKept && KeepAttachment(note.Reference, attachment) is { } link)
                {
                    kept.Add(link);
                }
                else
                {
                    notKept.Add(attachment.FileName);
                }
            }

            IReadOnlyList<string> mentions = MailNote.Mentions(mail);
            string text = MailNote.Format(note.Title, mail, mentions, kept, notKept, state.Zone);
            if (notes.SaveIfUnchanged(notes.ReadForEdit(note), text, out _) != NoteSaveResult.Saved)
            {
                return Failed(ActionReason.WriteFailed, FailedText);
            }

            foreach (string person in mentions)
            {
                // A sealed people note or a shared alias leaves the mention as it is and creates no page.
                PersonPage(person);
            }

            return new ActionResult(ActionKind.Done, ActionReason.None, note.Name);
        }
        catch (ArgumentException)
        {
            return Failed(ActionReason.Invalid, CreateFailedText);
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, CreateFailedText);
        }
    }

    // One mail attachment stored next to the mail note: its Markdown link, or null when it is not kept.
    private string? KeepAttachment(NoteReference note, MailAttachment attachment)
    {
        try
        {
            // The stored name and its link hide any address in the mail's file name, as the note's text does; the
            // extension is kept apart so that the address scan cannot take it as part of a domain.
            string fileName = attachment.FileName;
            int dot = fileName.LastIndexOf('.');
            string name = dot < 0
                ? MailNote.HideAddresses(fileName)
                : MailNote.HideAddresses(fileName[..dot]) + fileName[dot..];
            AttachmentAdd added = attachments.Add(note, name, attachment.Bytes);
            return added.Kind == AttachmentAddKind.Added ? added.Markdown : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private ActionResult PasteImagesNow(NoteReference reference, int count, IReadOnlyList<DroppedFile> files)
    {
        string stem = "paste-" + localNow().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        return AttachEach(reference, count, files, (note, file) => PasteOne(note, stem, file));
    }

    // Job 435: one pasted picture, named from the paste's clock second and its sniffed bytes only.
    private AttachmentLine PasteOne(NoteReference reference, string stem, DroppedFile file)
    {
        string? extension = file.Bytes is null ? null : PastedExtension(file.Bytes);
        string shown = extension is null ? stem : stem + "." + extension;
        if (file.Size > NoteAttachments.MaxBytes || file.Bytes is { LongLength: > NoteAttachments.MaxBytes })
        {
            return new AttachmentLine(ActionKind.Refused, AttachTooLargeText(shown));
        }

        if (file.Bytes is null)
        {
            return new AttachmentLine(ActionKind.Failed, AttachFailedText(shown));
        }

        if (extension is null)
        {
            return new AttachmentLine(ActionKind.Refused, AttachUnsupportedText(shown));
        }

        return AttachOne(reference, new DroppedFile(shown, file.Size, file.Bytes));
    }

    // The extension of a PNG, JPEG, GIF or WebP by its magic bytes (Sniff with each image extension), else null.
    private static string? PastedExtension(byte[] bytes)
    {
        foreach (string extension in (string[])["png", "jpg", "gif", "webp"])
        {
            if (NoteAttachments.IsImage(NoteAttachments.Sniff("paste." + extension, bytes)))
            {
                return extension;
            }
        }

        return null;
    }

    private ActionResult AttachEach(
        NoteReference reference, int count, IReadOnlyList<DroppedFile> files, Func<NoteReference, DroppedFile, AttachmentLine> attachOne)
    {
        try
        {
            if (!notes.TryFind(reference, out NoteInfo? note) || note is null)
            {
                // A sensitive note is only ever matched by reference: no key-store call.
                return notes.TryFindSensitive(reference, out _)
                    ? Refused(ActionReason.Invalid, AttachSensitiveText)
                    : Refused(ActionReason.Missing, NoteMissingText(reference.Name));
            }
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, FailedText);
        }

        if (count > NoteAttachments.MaxFilesPerDrop || files.Count > NoteAttachments.MaxFilesPerDrop)
        {
            return Refused(ActionReason.Invalid, TooManyFilesText);
        }

        List<AttachmentLine> lines = [];
        foreach (DroppedFile file in files)
        {
            lines.Add(attachOne(reference, file));
        }

        bool any = lines.Any(l => l.Kind == ActionKind.Done);
        return new ActionResult(any ? ActionKind.Done : ActionKind.Refused, ActionReason.None, reference.Name, attached: lines);
    }

    private AttachmentLine AttachOne(NoteReference reference, DroppedFile file)
    {
        string shown = file.Name;
        if (file.Size > NoteAttachments.MaxBytes || file.Bytes is { LongLength: > NoteAttachments.MaxBytes })
        {
            return new AttachmentLine(ActionKind.Refused, AttachTooLargeText(shown));
        }

        if (file.Bytes is null)
        {
            return new AttachmentLine(ActionKind.Failed, AttachFailedText(shown));
        }

        try
        {
            AttachmentAdd added = attachments.Add(reference, file.Name, file.Bytes);
            if (added is { Kind: AttachmentAddKind.Added, Type: AttachmentType.Excalidraw, Name: not null, Src: not null })
            {
                // Job 384: a drawing that renders is inserted as an image of its SVG, else as a plain link.
                string? svg = ExcalidrawSvg.Render(file.Bytes);
                return svg is null
                    ? new AttachmentLine(ActionKind.Done, AttachedText(added.Name), added.Src, added.Name, false,
                        NoteAttachments.MimeOf(added.Type), null)
                    : new AttachmentLine(ActionKind.Done, AttachedText(added.Name), added.Src, added.Name, true,
                        ExcalidrawSvg.Mime, Convert.ToBase64String(Encoding.UTF8.GetBytes(svg)));
            }

            return added.Kind switch
            {
                AttachmentAddKind.Added when added.Name is not null && added.Src is not null => new AttachmentLine(
                    ActionKind.Done,
                    AttachedText(added.Name),
                    added.Src,
                    added.Name,
                    NoteAttachments.IsImage(added.Type),
                    NoteAttachments.MimeOf(added.Type),
                    NoteAttachments.IsImage(added.Type) ? Convert.ToBase64String(file.Bytes) : null),
                AttachmentAddKind.TooLarge => new AttachmentLine(ActionKind.Refused, AttachTooLargeText(shown)),
                AttachmentAddKind.Unsupported => new AttachmentLine(ActionKind.Refused, AttachUnsupportedText(shown)),
                _ => new AttachmentLine(ActionKind.Refused, AttachFailedText(shown)),
            };
        }
        catch (Exception)
        {
            return new AttachmentLine(ActionKind.Failed, AttachFailedText(shown));
        }
    }

    private ActionResult OpenAttachmentNow(NoteReference reference, string src)
    {
        int slash = src.LastIndexOfAny(['/', '\\']);
        string shown = src[(slash + 1)..];
        bool drawing = NoteAttachments.IsDrawingSrc(src);
        ResolvedAttachment? resolved;
        try
        {
            // Job 384: a drawing opens only when the note's own text links it.
            resolved = !drawing || LinksDrawing(reference, src) ? attachments.TryResolve(reference, src) : null;
        }
        catch (Exception)
        {
            resolved = null;
        }

        AttachmentType expected = drawing ? AttachmentType.Excalidraw : AttachmentType.Pdf;
        if (resolved is null || resolved.Type != expected)
        {
            return Refused(ActionReason.Invalid, OpenAttachmentText(shown));
        }

        try
        {
            launcher.Launch(resolved.Path);
            return new ActionResult(ActionKind.Done, ActionReason.None, shown);
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, OpenAttachmentText(shown));
        }
    }

    private ActionResult DeleteImageNow(NoteReference reference, string src, Confirmation? confirmed)
    {
        if (confirmed is null)
        {
            return Refused(ActionReason.NotConfirmed, NotConfirmedText);
        }

        int slash = src.LastIndexOfAny(['/', '\\']);
        string shown = src[(slash + 1)..];
        AttachmentDeleteKind deleted = attachments.DeleteUnused(reference, src);
        string text = deleted switch
        {
            AttachmentDeleteKind.Deleted => ImageDeletedText(DesktopText.OneLine(shown)),
            AttachmentDeleteKind.InUse => ImageFileInUseText,
            _ => ImageFileKeptText,
        };
        return new ActionResult(ActionKind.Done, ActionReason.None, text);
    }

    // True when the plain note's text holds src among its drawing sources; reads the note, never a sensitive one.
    private bool LinksDrawing(NoteReference reference, string src) =>
        notes.TryFind(reference, out NoteInfo? note) && note is not null
        && NoteAttachments.DrawingSources(notes.Read(note)).Contains(src, StringComparer.Ordinal);

    private ActionResult OpenWebLinkNow(string? href)
    {
        // Job 1004: an inbox line's Open in Outlook link goes to Outlook by its checked EntryID, never to the launcher.
        if (FlaggedMailLine.TryParseLink(href, out string entryId))
        {
            return OpenMailByIdNow(entryId);
        }

        if (urlLauncher is null || !WebLink.TryParse(href, out Uri uri))
        {
            return Refused(ActionReason.Invalid, OpenWebLinkText);
        }

        try
        {
            urlLauncher.Open(uri);
            return new ActionResult(ActionKind.Done, ActionReason.None, string.Empty);
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, OpenWebLinkText);
        }
    }

    private ActionResult OpenSourceNow(NoteSource source) => source.Kind switch
    {
        NoteSourceKind.Link => OpenWebLinkNow(source.Text),
        NoteSourceKind.WorkItem when source.Item is { } item => OpenItemNow(item),
        NoteSourceKind.Mail when source.Sender is { } sender && source.ReceivedLocal is { } received => OpenMailNow(sender, received),
        _ => Refused(ActionReason.Invalid, SourceNotOpenableText),
    };

    private ActionResult OpenMailNow(string sender, DateTime receivedLocal)
    {
        DateTime receivedUtc;
        try
        {
            receivedUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(receivedLocal, DateTimeKind.Unspecified), state.Zone);
        }
        catch (ArgumentException)
        {
            // A wall-clock time that doesn't exist in the zone (a DST gap).
            return Failed(ActionReason.Invalid, MailFailedText);
        }

        (OutlookStatus status, bool found) = state.OpenMail(sender, receivedUtc);
        return status switch
        {
            OutlookStatus.Ok when found => new ActionResult(ActionKind.Done, ActionReason.None, string.Empty),
            OutlookStatus.Ok => Refused(ActionReason.Missing, MailNotFoundText),
            OutlookStatus.Off => Refused(ActionReason.Invalid, MailOutlookOffText),
            OutlookStatus.NotRunning => Refused(ActionReason.Unreadable, MailNotRunningText),
            _ => Failed(ActionReason.Unreadable, MailFailedText),
        };
    }

    private ActionResult OpenMailByIdNow(string entryId)
    {
        (OutlookStatus status, bool found) = state.OpenMailById(entryId);
        return status switch
        {
            OutlookStatus.Ok when found => new ActionResult(ActionKind.Done, ActionReason.None, string.Empty),
            OutlookStatus.Ok => Refused(ActionReason.Missing, MailNotFoundText),
            OutlookStatus.Off => Refused(ActionReason.Invalid, MailOutlookOffText),
            OutlookStatus.NotRunning => Refused(ActionReason.Unreadable, MailNotRunningText),
            _ => Failed(ActionReason.Unreadable, MailFailedText),
        };
    }

    private ActionResult PreviewLogseqNow(string? path, out LogseqPreview? preview)
    {
        preview = null;
        LogseqImportPlan plan;
        try
        {
            plan = LogseqImport.Scan(path ?? string.Empty, notes);
        }
        catch (Exception)
        {
            return Failed(ActionReason.Unreadable, CantReadText(path ?? string.Empty));
        }

        if (plan.Refusal != LogseqRefusal.None)
        {
            string text = plan.Refusal switch
            {
                LogseqRefusal.InsideContext => LogseqInsideText,
                LogseqRefusal.TooManyFiles => LogseqTooManyText,
                _ => LogseqNotGraphText,
            };
            return Refused(ActionReason.Invalid, text);
        }

        ActionResult result = new ActionResult(
            ActionKind.Done, ActionReason.Unchanged, LogseqCountsText(plan.PageCount, plan.JournalCount, plan.AssetCount));
        preview = new LogseqPreview(
            result,
            plan,
            plan.Notes.Select(n => n.Name).ToList(),
            plan.Clashes.Select(LogseqSkipText).ToList(),
            plan.Skipped.Select(LogseqSkipText).ToList());
        return result;
    }

    private ActionResult ImportLogseqNow(LogseqImportPlan plan, Confirmation? confirmed, List<string> failures)
    {
        if (confirmed is null)
        {
            return Refused(ActionReason.NotConfirmed, LogseqNotConfirmedText);
        }

        LogseqImportResult result = LogseqImport.ImportGraph(plan, notes, attachments);
        failures.AddRange(result.Failures.Select(LogseqFailureText));
        return new ActionResult(
            ActionKind.Done,
            ActionReason.None,
            LogseqImportedText(result.Pages, result.Journals, result.Copied, result.Assets, plan.Graph));
    }

    private ActionResult PreviewMeetingHeadingsNow(out MeetingHeadingsPreview? preview)
    {
        preview = null;
        MeetingHeadingsScan scan;
        try
        {
            scan = MeetingHeadings.Scan(notes);
        }
        catch (Exception)
        {
            return Failed(ActionReason.Unreadable, MeetingHeadingsUnreadableText);
        }

        string? question = scan.Notes.Count == 0 ? null : MeetingHeadingsQuestion(scan.Notes.Count, scan.LinkNotes);
        ActionResult result = new ActionResult(ActionKind.Done, ActionReason.Unchanged, question ?? NoMeetingHeadingsText);
        preview = new MeetingHeadingsPreview(
            result, scan.Notes, question, scan.Unreadable.Select(MeetingHeadingsSkippedText).ToList());
        return result;
    }

    private ActionResult ChangeMeetingHeadingsNow(
        IReadOnlyList<string> scanned, Confirmation? confirmed, List<string> skipped)
    {
        if (confirmed is null)
        {
            return Refused(ActionReason.NotConfirmed, NotConfirmedText);
        }

        MeetingHeadingsReport report;
        try
        {
            report = MeetingHeadings.ChangeHeadings(notes, scanned, state.HistoryStore, BeforeLinkSave);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Only the note list itself, read before any write.
            return Failed(ActionReason.Unreadable, MeetingHeadingsUnreadableText);
        }

        skipped.AddRange(report.Skipped.Select(MeetingHeadingsSkippedText));
        return new ActionResult(
            ActionKind.Done,
            report.Notes + report.LinkNotes == 0 ? ActionReason.Unchanged : ActionReason.None,
            MeetingHeadingsChangedText(report.Notes, report.LinkNotes));
    }

    // The console's /import with the path from the OS dialog, which is still untrusted: every check runs again here.
    private ActionResult ImportNoteNow(string? path, Confirmation? confirmed)
    {
        string shown = path ?? string.Empty;
        string source;
        string title;
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            {
                return Refused(ActionReason.Unreadable, CantReadText(shown));
            }

            source = Path.GetFullPath(path);
            shown = source;
            if (notes.Contains(source))
            {
                return Refused(ActionReason.Invalid, ImportInsideText);
            }

            // The dialog filter is not trusted: only a .md file is read.
            if (!NoteStore.IsImportSource(source))
            {
                return Refused(ActionReason.Invalid, ImportNotMarkdownText(shown));
            }

            title = NoteStore.NormalizeTitle(Path.GetFileName(source));
        }
        catch (Exception)
        {
            return Refused(ActionReason.Unreadable, CantReadText(shown));
        }

        string? invalid = NoteStore.ValidateTitle(title);
        if (invalid is not null)
        {
            return Refused(ActionReason.Invalid, ImportTitleText(invalid));
        }

        byte[] content;
        try
        {
            // Job 602: every todo of an imported file becomes a global todo.
            content = TodoNotation.ToGlobal(NoteStore.ReadImport(source));
        }
        catch (FileNotFoundException)
        {
            return Refused(ActionReason.Missing, NoSuchFileText(shown));
        }
        catch (InvalidDataException)
        {
            return Refused(ActionReason.Invalid, ImportTooLargeText(shown));
        }
        catch (ImportGrowsTooLargeException)
        {
            return Refused(ActionReason.Invalid, ImportGrowsTooLargeText(shown));
        }
        catch (SpecialImportFileException)
        {
            return Refused(ActionReason.Invalid, ImportSpecialText(shown));
        }
        catch (Exception)
        {
            return Failed(ActionReason.Unreadable, CantReadText(shown));
        }

        // Job 1181: a template for daily notes is stored as templates/<title>, so it works straight away.
        string decoded = NoteStore.DecodeText(content);
        bool template = DailyNoteTemplate.Declares(decoded);
        NoteTemplates templates = new NoteTemplates(notes);
        try
        {
            if (template && templates.IsSensitive())
            {
                return Refused(ActionReason.Locked, TemplatesSensitiveText);
            }

            if (template && SecondTemplateRefused(DailyNoteTemplate.SecondTemplate(
                    notes, [(NoteTemplates.FolderName + "/" + title, decoded)], [])) is { } second)
            {
                return second;
            }

            if (!template && notes.TryFindSensitive(title, out NoteInfo? locked) && locked is not null)
            {
                return Refused(ActionReason.Exists, ImportSensitiveText(locked.Name));
            }
        }
        catch (Exception)
        {
            return Failed(ActionReason.Unreadable, CantReadText(shown));
        }

        try
        {
            // Replacing a note destroys its text: only with the user's confirmation. Without one the save is
            // create-only, so a note that appears after any check is never replaced either.
            (NoteInfo note, bool replaced) = template
                ? templates.Save(title, content, createOnly: confirmed is null)
                : notes.Save(title, content, createOnly: confirmed is null);
            NumberWritten(note.Name);
            List<string> overTotal = [];
            (int copied, int images, bool imagesFailed) = CopyImportImages(note, source, content, overTotal);
            return new ActionResult(
                ActionKind.Done,
                ActionReason.None,
                ImportedText(note.Name, shown, replaced, copied, images, imagesFailed, overTotal));
        }
        catch (NoteTakenException e)
        {
            // The text is the note's name, for the replace question.
            return Refused(ActionReason.NotConfirmed, e.Name);
        }
        catch (NoteExistsException e)
        {
            // A sensitive note with that name appeared in between.
            return Refused(ActionReason.Exists, ImportSensitiveText(e.Name));
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, ImportSaveFailedText(template ? NoteTemplates.FolderName + "/" + title : title));
        }
    }

    // Job 597: copies each local image the imported text references (ImportImages.Find; at most MaxLinkedNames
    // distinct files tried, only PNG/JPEG/GIF/WebP that Sniff accepts) into the note's .attachments through Add, then
    // saves the text with only those destinations rewritten (Save writes no history version). Returns how many
    // distinct files were copied of how many local destinations; when an Add or the rewrite throws, the images stored
    // here are deleted again, the note keeps the source bytes and imagesFailed is true. Never throws. Job 927: each
    // path goes through NoteStore.ResolveImportImagePath first (null: skipped, never read), the resolved path is read
    // no-follow, and the call reads at most NoteStore.MaxImportTotalBytes in all: the leaf names of the files left out
    // over it are added to overTotal, in order, and their destinations stay as written.
    private (int Copied, int Images, bool Failed) CopyImportImages(NoteInfo note, string source, byte[] content,
        List<string> overTotal)
    {
        IReadOnlyList<ImportImageReference> references = ImportImages.Find(content);
        if (references.Count == 0)
        {
            return (0, 0, false);
        }

        string folder = Path.GetDirectoryName(source) ?? string.Empty;
        List<string> order = [];
        Dictionary<string, List<ImportImageReference>> byFile = new Dictionary<string, List<ImportImageReference>>(StringComparer.Ordinal);
        foreach (ImportImageReference reference in references)
        {
            // A destination that is no usable local path (a network or device path too) still counts as a local
            // image; it is never touched.
            string key = ImportImages.ResolvePath(folder, reference.Destination) ?? "\0" + reference.Destination;
            if (!byFile.TryGetValue(key, out List<ImportImageReference>? list))
            {
                list = [];
                byFile[key] = list;
                order.Add(key);
            }

            list.Add(reference);
        }

        Dictionary<ImportImageReference, string> map = [];
        List<string> stored = [];
        ImportBudget budget = new ImportBudget(NoteStore.MaxImportTotalBytes);
        try
        {
            foreach (string file in order.Take(NoteAttachments.MaxLinkedNames))
            {
                if (file.StartsWith('\0') || !IsImportImageName(file))
                {
                    continue;
                }

                // Every folder link on the path is resolved and checked against the allow-list before it is touched.
                string? resolved = NoteStore.ResolveImportImagePath(file, folder);
                if (resolved is null)
                {
                    continue;
                }

                byte[] bytes;
                try
                {
                    bytes = NoteStore.ReadImportImage(resolved, budget);
                }
                catch (ImportOverTotalException)
                {
                    overTotal.Add(Path.GetFileName(file));
                    continue;
                }
                catch (Exception)
                {
                    continue;
                }

                if (!NoteAttachments.IsImage(NoteAttachments.Sniff(NoteAttachments.CleanName(file), bytes)))
                {
                    continue;
                }

                AttachmentAdd added = attachments.Add(note.Reference, file, bytes);
                if (added.Kind != AttachmentAddKind.Added || added.Name is null || added.Src is null)
                {
                    continue;
                }

                stored.Add(added.Name);
                foreach (ImportImageReference reference in byFile[file])
                {
                    map[reference] = added.Src;
                }
            }

            if (stored.Count > 0)
            {
                // Job 1181: an imported template is a subpage, which NoteStore.Save (top level only) can't write.
                byte[] rewritten = ImportImages.Rewrite(content, map);
                if (note.Parent is { } parent)
                {
                    notes.SaveChild(parent, note.Title, rewritten);
                }
                else
                {
                    notes.Save(note.Name, rewritten);
                }
            }

            return (stored.Count, order.Count, false);
        }
        catch (Exception)
        {
            foreach (string name in stored)
            {
                try
                {
                    File.Delete(Path.Combine(NoteAttachments.Folder(note), name));
                }
                catch (Exception)
                {
                    // Best effort: the note itself still holds the source's bytes.
                }
            }

            return (0, order.Count, true);
        }
    }

    // Only a file named like an image is read at all.
    private static bool IsImportImageName(string path)
    {
        string clean = NoteAttachments.CleanName(path);
        int dot = clean.LastIndexOf('.');
        string extension = dot < 0 ? string.Empty : clean[(dot + 1)..];
        return extension is "png" or "jpg" or "jpeg" or "gif" or "webp";
    }

    // The console's /export with the path from the OS save dialog, checked again here.
    private ActionResult ExportNoteNow(NoteReference reference, string? path)
    {
        if (CopyTarget(path, out string target, out string shown) is { } refused)
        {
            return refused;
        }

        NoteInfo? note;
        try
        {
            if (!notes.TryFind(reference, out note) || note is null)
            {
                // A sensitive note is never written out as plain text, and never opened for it.
                return notes.TryFindSensitive(reference, out NoteInfo? locked) && locked is not null
                    ? Refused(ActionReason.Locked, ExportSensitiveText(locked.Name))
                    : Refused(ActionReason.Missing, NoteMissingText(reference.Name));
            }

            if (File.Exists(target) || Directory.Exists(target))
            {
                return Refused(ActionReason.Exists, ExportExistsText(shown));
            }
        }
        catch (Exception)
        {
            return Failed(ActionReason.Unreadable, CantReadText(reference.Name));
        }

        string text;
        try
        {
            text = ReadPlainCopy(reference, note);
        }
        catch (Exception)
        {
            return Failed(ActionReason.Unreadable, CantReadText(note.Name));
        }

        return WriteCopy(() => NoteStore.WritePlainCopy(target, text), target, shown, ExportedText(note.Name, shown));
    }

    // Where an export or share goes: a fully qualified path outside the data folder, as a full path and as shown; null
    // when it may be written, else the refusal.
    private ActionResult? CopyTarget(string? path, out string target, out string shown)
    {
        shown = path ?? string.Empty;
        target = string.Empty;
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            {
                return Refused(ActionReason.Invalid, CantWriteText(shown));
            }

            target = Path.GetFullPath(path);
            shown = target;
            return notes.Contains(target) ? Refused(ActionReason.Invalid, ExportInsideText) : null;
        }
        catch (Exception)
        {
            return Refused(ActionReason.Invalid, CantWriteText(shown));
        }
    }

    // Writes the new file (write never overwrites) and answers done, or why not.
    private static ActionResult WriteCopy(Action write, string target, string shown, string done)
    {
        try
        {
            write();
            return new ActionResult(ActionKind.Done, ActionReason.None, done);
        }
        catch (Exception)
        {
            return File.Exists(target)
                ? Refused(ActionReason.Exists, ExportExistsText(shown))
                : Failed(ActionReason.WriteFailed, CantWriteText(shown));
        }
    }

    // Reads a plain note's saved text like the console's File.ReadAllText (UTF-8 unless a byte order mark says
    // otherwise), but bounded.
    private static string ReadPlainCopy(NoteReference selected, NoteInfo note, NoteFileEdit? edit = null)
    {
        byte[] bytes = edit?.Read(note.Path, MaxNoteBytes) ?? selected.ReadBytes(note.Path, MaxNoteBytes);
        return NoteStore.DecodeText(bytes);
    }

    // /share and the Share menu item, with the path from the OS save dialog, checked again here. A sensitive note is
    // the one deliberate plain copy of a sealed note: only its open session text, only after the dialog's warning.
    private ActionResult ShareNoteNow(NoteReference reference, string? path, bool leaveOutPrivate)
    {
        if (BuildShare(reference, path, leaveOutPrivate, out ShareCopy copy) is { } refused)
        {
            return refused;
        }

        return WriteCopy(
            () => NoteStore.WritePlainCopy(copy.Target, copy.Page.Html),
            copy.Target, copy.Shown, SharedText(copy.Name, copy.Shown, copy.Page.LeftOut));
    }

    // SharePdf's work: the same page, rendered to a PDF and only then written.
    private async Task<ActionResult> SharePdfNow(NoteReference reference, string? path, bool leaveOutPrivate)
    {
        if (BuildShare(reference, path, leaveOutPrivate, out ShareCopy copy) is { } refused)
        {
            return refused;
        }

        byte[] pdf;
        try
        {
            pdf = pdfRenderer is { Available: true } ? await pdfRenderer.Render(NoteHtml.ForPdf(copy.Page.Html)) : [];
        }
        catch (Exception)
        {
            pdf = [];
        }

        return pdf.AsSpan().StartsWith("%PDF-"u8)
            ? WriteCopy(
                () => NoteStore.WritePlainCopyBytes(copy.Target, pdf),
                copy.Target, copy.Shown, SharedPdfText(copy.Name, copy.Shown, copy.Page.LeftOut))
            : Failed(ActionReason.WriteFailed, CantMakePdfText(copy.Name));
    }

    // What BuildShare found: where the copy goes (as a full path and as shown), the note's name and its page.
    private sealed class ShareCopy
    {
        public ShareCopy(string target, string shown, string name, SharedPage page)
        {
            Target = target;
            Shown = shown;
            Name = name;
            Page = page;
        }

        public string Target { get; }

        public string Shown { get; }

        public string Name { get; }

        public SharedPage Page { get; }
    }

    // The checks and the page of both share formats: null when copy holds the page to write, else the refusal (no copy).
    private ActionResult? BuildShare(
        NoteReference reference, string? path, bool leaveOutPrivate, out ShareCopy copy)
    {
        copy = null!;
        if (CopyTarget(path, out string target, out string shown) is { } refused)
        {
            return refused;
        }

        NoteInfo? note;
        try
        {
            if (!notes.TryFind(reference, out note) || note is null)
            {
                // As ExportNote: a sensitive note is never written out as plain text, and never opened for it.
                return notes.TryFindSensitive(reference, out NoteInfo? locked) && locked is not null
                    ? Refused(ActionReason.Locked, ExportSensitiveText(locked.Name))
                    : Refused(ActionReason.Missing, NoteMissingText(reference.Name));
            }

            if (File.Exists(target) || Directory.Exists(target))
            {
                return Refused(ActionReason.Exists, ExportExistsText(shown));
            }
        }
        catch (Exception)
        {
            return Failed(ActionReason.Unreadable, CantReadText(reference.Name));
        }

        SharedPage page;
        try
        {
            NoteInfo found = note;
            NoteReference selected = reference.Resolved(found);
            using NoteFileEdit? edit = selected.BeginEdit();
            // Job 1065: the copy names a meeting note by its title and date, an old "# <date>" title line too.
            string text = NoteTitleLine.WithShownTitle(ReadPlainCopy(selected, found, edit), found.Name);
            page = NoteHtml.Render(MeetingNote.ShownTitle(found.Name), text, src => attachments.TryResolve(selected, src, edit), leaveOutPrivate);
            edit?.Verify();
        }
        catch (Exception)
        {
            return Failed(ActionReason.Unreadable, CantReadText(note.Name));
        }

        copy = new ShareCopy(target, shown, note.Name, page);
        return null;
    }

    // Only a regular .md file directly in the note folder: no link or reparse point, no folder or device. Off Windows
    // RegularFile.IsRegularPath checks the type on a non-blocking, no-follow open, so an empty note is launched and a
    // FIFO, device or socket is refused without blocking (job 939); on Windows an empty file is launched and any other
    // must be seekable. Best effort: the file could still be swapped between this check and the launch, but only by
    // someone who can already write to the data folder, and the OS picks the handler by the .md extension.
    private bool IsLaunchable(string path)
    {
        if (!string.Equals(Path.GetExtension(path), ".md", StringComparison.OrdinalIgnoreCase) || !notes.Contains(path))
        {
            return false;
        }

        FileInfo info = new FileInfo(path);
        if (!info.Exists
            || info.LinkTarget is not null
            || (info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device)) != 0)
        {
            return false;
        }

        if (!OperatingSystem.IsWindows())
        {
            return RegularFile.IsRegularPath(path);
        }

        if (info.Length == 0)
        {
            return true;
        }

        using FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return stream.CanSeek;
    }

    private static bool IsSealedPath(string path) =>
        string.Equals(Path.GetExtension(path), NoteStore.SensitiveExtension, StringComparison.OrdinalIgnoreCase);

    private static void Remove(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            // Best effort: a leftover temp file holds only what its final file would.
        }
    }

    // True when the file at path still hashes to version (read with the given bound).
    private static bool IsVersion(string path, long maxBytes, string version, NoteReference? selected = null)
    {
        try
        {
            byte[] bytes = selected?.ReadBytes(path, maxBytes) ?? BoundedFile.Read(path, maxBytes);
            return string.Equals(EditableNote.Hash(bytes), version, StringComparison.Ordinal);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return false;
        }
    }

    // Writes bytes to target through a private temp file next to it. stillValid runs between the write and the move.
    private static bool WriteThroughTemp(string target, string tempName, byte[] bytes, bool overwrite, Func<bool> stillValid)
    {
        string temp = Path.Combine(Path.GetDirectoryName(target) ?? string.Empty, tempName);
        try
        {
            PrivateFile.Write(temp, bytes);
            if (!stillValid())
            {
                return false;
            }

            File.Move(temp, target, overwrite);
            return true;
        }
        finally
        {
            Remove(temp);
        }
    }

    private static string TempName(string name, string extension) => $".{name}{extension}.{Guid.NewGuid():N}.tmp";

    // The machine key and the recovery key, from the key store only; null when either is missing.
    private SealedRecipient[]? Recipients()
    {
        IKeyStore keys = state.KeyStore;
        if (!keys.Supported)
        {
            return null;
        }

        byte[]? machine = keys.MachinePublicKey();
        byte[]? recovery = keys.RecoveryPublicKey();
        if (machine is null || recovery is null)
        {
            return null;
        }

        return [new SealedRecipient(SealedRecipient.Machine, machine), new SealedRecipient(SealedRecipient.Recovery, recovery)];
    }

    // The session's note when it is the sensitive note found on disk, else null.
    private EditableNote? OpenSensitive(NoteInfo found)
    {
        EditableNote? open = state.Session.Note;
        return open is not null
            && string.Equals(open.Name, found.Name, StringComparison.Ordinal)
            && string.Equals(open.Path, found.Path, StringComparison.Ordinal)
            ? open
            : null;
    }

    private ActionResult MarkSensitiveNow(NoteReference reference, Confirmation? confirmed)
    {
        if (confirmed is null)
        {
            return Refused(ActionReason.NotConfirmed, NotConfirmedText);
        }

        if (!state.KeyStore.Supported)
        {
            return Refused(ActionReason.NoKeys, UnsupportedText);
        }

        try
        {
            if (!notes.TryFind(reference, out NoteInfo? source) || source is null)
            {
                return Refused(ActionReason.Missing, NoteMissingText(reference.Name));
            }

            // Sensitive notes stay top-level: a sealed note's reference is its file stem, and its file is never moved.
            if (source.Parent is not null)
            {
                return Refused(ActionReason.Invalid, ChildSensitiveText);
            }

            // An editor's bound directory is lent to the conversion. Keep an
            // independent handle through publication, plain-file removal and rollback.
            using JournalDirectory directory = reference.Source is JournalDirectory bound
                ? bound.Retain(source) : JournalDirectory.Bind(notes.Root) ?? throw new IOException();
            NoteReference selected = NoteReference.Bound(source, directory);
            if (notes.Descendants(selected) > 0)
            {
                return Refused(ActionReason.Invalid, ParentSensitiveText);
            }

            if (string.Equals(source.Name, Inbox.NoteName, StringComparison.OrdinalIgnoreCase))
            {
                return Refused(ActionReason.Invalid, InboxSensitiveText);
            }

            if (Recipients() is not { } recipients)
            {
                return Refused(ActionReason.NoKeys, NoRecoveryText);
            }

            using JournalDirectory.Edit edit = new(directory, source, reference.Source as JournalDirectory);
            using (FileStream check = directory.OpenNote(source))
            {
                if (check.Length > MaxNoteBytes)
                {
                    return Refused(ActionReason.Invalid, TooLargeToSealText(source.Name));
                }
            }

            if (notes.ListSensitive().Any(n => string.Equals(n.Name, source.Name, StringComparison.OrdinalIgnoreCase)))
            {
                return Refused(ActionReason.Exists, ExistsText(source.Name));
            }

            // The text exactly as the file holds it (a byte order mark stays, as U+FEFF); only UTF-8 is sealed.
            byte[] plain = edit.ReadOriginal(source.Path, MaxNoteBytes);
            string text;
            try
            {
                text = new System.Text.UTF8Encoding(false, throwOnInvalidBytes: true).GetString(plain);
            }
            catch (ArgumentException)
            {
                return Refused(ActionReason.Invalid, MarkFailedText(source.Name));
            }

            byte[] file = SealedNote.Seal(source.Name, text, recipients);
            string target = Path.Combine(notes.Root, source.Name + NoteStore.SensitiveExtension);

            // The plain versions are sealed first, each under the id it has, so the history never stays readable.
            List<NoteVersion> versions = [];
            if (!SealHistory(source, recipients, edit, versions))
            {
                return Failed(ActionReason.WriteFailed, SealHistoryFailedText(source.Name));
            }
            AfterHistorySealed?.Invoke();
            if (!edit.PlainNoteUnchanged())
            {
                return Refused(ActionReason.ChangedOnDisk, ChangedText(source.Name));
            }
            edit.WriteNew(target, file);
            AfterNoteSealed?.Invoke();
            if (!edit.PlainNoteUnchanged())
            {
                return Refused(ActionReason.ChangedOnDisk, ChangedText(source.Name));
            }
            edit.Verify();
            if (!state.HistoryStore.Versions(source, edit).SequenceEqual(versions))
            {
                return Failed(ActionReason.WriteFailed, SealHistoryFailedText(source.Name));
            }
            if (NoteStore.HasSelectedSubpages(source, edit))
            {
                return Refused(ActionReason.Invalid, ParentSensitiveText);
            }
            JournalDirectory.Edit.ConversionOutcome outcome = edit.FinishConversion(source,
                versions.Select(v => PlainVersionPath(source, v)).ToList(), BeforePlainHistoryCleanup,
                out IReadOnlyList<string> recoveryFiles, out IReadOnlyList<string> notCheckedFiles);
            if (outcome != JournalDirectory.Edit.ConversionOutcome.Restored)
            {
                // Job 584: a sealed note opens as prose; its name leaves outline-notes.json.
                string sealedName = source.Name;
                ChangeOutline(list => OutlineNotes.Remove(list, sealedName));
            }
            if (outcome == JournalDirectory.Edit.ConversionOutcome.Restored)
            {
                return Failed(ActionReason.WriteFailed, $"Couldn't mark {source.Name} sensitive. The original note and its history are available.");
            }
            // #602: the sealed file exists now, so the note's old plain copy from the Logseq-notation migration goes.
            // A note with sub pages is never sealed, so only <Title>.md is removed; a failure never undoes the seal.
            bool backupLeft = !RemoveSealedBackup(source);
            if (outcome == JournalDirectory.Edit.ConversionOutcome.PlainHistoryLeft)
            {
                return new ActionResult(ActionKind.Done, ActionReason.PlainHistoryLeft, source.Name)
                {
                    RecoveryFolder = edit.RecoveryFolder, RecoveryFiles = recoveryFiles, NotCheckedFiles = notCheckedFiles,
                    BackupLeft = backupLeft,
                };
            }
            return new ActionResult(ActionKind.Done, ActionReason.None, source.Name) { BackupLeft = backupLeft };
        }
        catch (JournalDirectory.Edit.RecoveryFailure recovery)
        {
            return RecoveryFailed($"mark {reference.Name} sensitive", recovery);
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, MarkFailedText(reference.Name));
        }
    }

    // Removes the Logseq-notation backup copy of the just sealed top-level note (#602); true when none is left.
    private bool RemoveSealedBackup(NoteInfo source)
    {
        try
        {
            return notes.BackupPaths is not { } reader
                || TodoBackupCopies.Remove(notes.Root, [Path.GetRelativePath(notes.Root, source.Path)], reader);
        }
        catch (Exception)
        {
            return false;
        }
    }

    // Re-seals the open sensitive note with a new note key. Needs no private key; never writes plain text.
    // True when a save keeps the previous bytes as a version: always for an explicit save; for an automatic one only
    // when the newest version is at least AutoVersionGap old (or there is none). Throws NoteHistoryException like
    // NoteHistory.Versions.
    private bool KeepsVersion(EditableNote opened, bool auto)
    {
        if (!auto)
        {
            return true;
        }
        using NoteFileEdit? files = opened.Target.BeginEdit();
        return !state.HistoryStore.KeptWithin(opened.Path, AutoVersionGap, files);
    }

    private ActionResult SaveSensitiveNow(EditableNote opened, string text, bool auto)
    {
        string plainText = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (string.Equals(plainText, opened.Text, StringComparison.Ordinal))
        {
            return new ActionResult(ActionKind.Done, ActionReason.Unchanged, opened.Name, opened);
        }

        if (!notes.TryFindSensitive(NoteReference.Stored(opened.Name, sensitive: true, opened.Path), out NoteInfo? found)
            || found is null
            || !string.Equals(found.Name, opened.Name, StringComparison.Ordinal))
        {
            return Refused(ActionReason.Missing, MissingText(opened.Name));
        }

        if (OpenSensitive(found) is not { } open || !string.Equals(open.Version, opened.Version, StringComparison.Ordinal))
        {
            return Refused(ActionReason.Locked, UnlockFirstText(opened.Name));
        }

        if (!IsVersion(found.Path, SealedNote.MaxFileBytes, opened.Version))
        {
            return Refused(ActionReason.ChangedOnDisk, ChangedOnDiskText(opened.Name));
        }

        string sealedText = SensitiveSession.ToSealedText(opened, plainText);
        if (System.Text.Encoding.UTF8.GetByteCount(sealedText) > MaxNoteBytes)
        {
            return Refused(ActionReason.Invalid, TooLargeText(opened.Name));
        }

        if (Recipients() is not { } recipients)
        {
            return Refused(ActionReason.NoKeys, NoRecoveryText);
        }

        byte[] file = SealedNote.Seal(found.Name, sealedText, recipients);
        bool written = WriteThroughTemp(
            found.Path,
            TempName(found.Name, NoteStore.SensitiveExtension),
            file,
            overwrite: true,
            () => KeepSealed(found, opened.Version, KeepsVersion(opened, auto)));
        if (!written)
        {
            return Refused(ActionReason.ChangedOnDisk, ChangedOnDiskText(opened.Name));
        }

        string version = EditableNote.Hash(file);
        EditableNote reread = SensitiveSession.ToEditable(found, sealedText, version);
        EditableNote saved = new EditableNote(
            found.Name, found.Path, plainText, version, reread.HadCrlf, opened.HadBom, reread.LineCrlf);
        state.Session.Open(saved);
        return new ActionResult(ActionKind.Done, ActionReason.None, opened.Name, saved);
    }

    // True when the sealed file still has the version it was opened with; then its bytes are kept as a version, sealed
    // under its current title (no key call) unless keep is false (an automatic save within AutoVersionGap). Throws
    // NoteHistoryException when they can't be kept.
    private bool KeepSealed(NoteInfo found, string version, bool keep)
    {
        byte[] current;
        try
        {
            current = BoundedFile.Read(found.Path, SealedNote.MaxFileBytes);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return false;
        }

        if (!string.Equals(EditableNote.Hash(current), version, StringComparison.Ordinal))
        {
            return false;
        }

        if (keep)
        {
            state.HistoryStore.Keep(found.Path, current, found.Name);
        }

        return true;
    }

    // A sealed file is never moved (its name is part of what is sealed): the open text is sealed again under the new
    // name, and only then the old file is removed. A case-only rename ("Plan" to "plan") is carried out too, in
    // RenameSensitiveCaseOnly: the note itself is not a taken name. Runs inside RenameNoteNow's try.
    private ActionResult RenameSensitiveNow(NoteInfo source, string title)
    {
        if (string.Equals(source.Name, title, StringComparison.Ordinal))
        {
            return new ActionResult(ActionKind.Done, ActionReason.Unchanged, source.Name);
        }

        if (OpenSensitive(source) is not { } open)
        {
            return Refused(ActionReason.Locked, UnlockFirstText(source.Name));
        }

        bool caseOnly = string.Equals(source.Name, title, StringComparison.OrdinalIgnoreCase);
        if (notes.TryFind(title, out _)
            || (notes.TryFindSensitive(title, out NoteInfo? taken)
                && !(caseOnly && taken is not null && string.Equals(taken.Path, source.Path, StringComparison.Ordinal))))
        {
            return Refused(ActionReason.Exists, ExistsText(title));
        }

        if (Recipients() is not { } recipients)
        {
            return Refused(ActionReason.NoKeys, NoRecoveryText);
        }

        if (caseOnly)
        {
            return RenameSensitiveCaseOnly(source, title, open, recipients);
        }

        if (!IsVersion(source.Path, SealedNote.MaxFileBytes, open.Version))
        {
            return Refused(ActionReason.ChangedOnDisk, ChangedText(source.Name));
        }

        // Job 353: a matching "# <old name>" first line is rewritten in memory only, before sealing.
        string text = NoteTitleLine.Rewrite(open.Text, source.Name, title);
        byte[] file = SealedNote.Seal(title, SensitiveSession.ToSealedText(open, text), recipients);
        string target = Path.Combine(notes.Root, title + NoteStore.SensitiveExtension);
        try
        {
            WriteThroughTemp(target, TempName(title, NoteStore.SensitiveExtension), file, overwrite: false, () => true);
        }
        catch (IOException) when (File.Exists(target))
        {
            return Refused(ActionReason.Exists, ExistsText(title));
        }

        // The history moves with the note (its versions stay sealed under the titles they had); a history already
        // under the new title, or a move that fails, takes the new file away again.
        bool moved;
        try
        {
            moved = NoteHistory.MoveHistory(source.Path, target, caseOnly: false);
        }
        catch (Exception)
        {
            Remove(target);
            throw;
        }

        if (!moved)
        {
            Remove(target);
            return Refused(ActionReason.Exists, ExistsText(title));
        }

        notes.DeleteSensitive(source.Reference);
        state.Session.Open(new EditableNote(title, target, text, EditableNote.Hash(file), open.HadCrlf, open.HadBom, open.LineCrlf));
        return new ActionResult(ActionKind.Done, ActionReason.None, title);
    }

    // The case-only rename of an open sensitive note. On a case-insensitive disk the old and the new name are the same
    // file, so the old file is never removed by name (DeleteSensitive would find the new one): the open text is sealed
    // under title into a private temp, the old file moves aside to a temp of its own (bytes kept), the sealed temp
    // moves to <title>.ctxs (no overwrite), the history moves (caseOnly), and only then the old temp goes. When a step
    // fails, the new file goes and the old file moves back to its own name; the history moves last, so a failed step
    // leaves it where it was.
    private ActionResult RenameSensitiveCaseOnly(NoteInfo source, string title, EditableNote open, SealedRecipient[] recipients)
    {
        string text = NoteTitleLine.Rewrite(open.Text, source.Name, title);
        byte[] file = SealedNote.Seal(title, SensitiveSession.ToSealedText(open, text), recipients);
        string folder = Path.GetDirectoryName(source.Path) ?? notes.Root;
        string target = Path.Combine(folder, title + NoteStore.SensitiveExtension);
        string sealedTemp = Path.Combine(folder, TempName(title, NoteStore.SensitiveExtension));
        string oldTemp = Path.Combine(folder, TempName(source.Name, NoteStore.SensitiveExtension));
        try
        {
            PrivateFile.Write(sealedTemp, file);
            if (!IsVersion(source.Path, SealedNote.MaxFileBytes, open.Version))
            {
                return Refused(ActionReason.ChangedOnDisk, ChangedText(source.Name));
            }

            File.Move(source.Path, oldTemp, overwrite: false);
            bool placed = false;
            try
            {
                try
                {
                    File.Move(sealedTemp, target, overwrite: false);
                }
                catch (IOException) when (File.Exists(target))
                {
                    // A case-sensitive disk where another file took the new name after the check.
                    PutBack(null, oldTemp, source.Path);
                    return Refused(ActionReason.Exists, ExistsText(title));
                }

                placed = true;
                if (!NoteHistory.MoveHistory(source.Path, target, caseOnly: true))
                {
                    PutBack(target, oldTemp, source.Path);
                    return Refused(ActionReason.Exists, ExistsText(title));
                }
            }
            catch (Exception)
            {
                PutBack(placed ? target : null, oldTemp, source.Path);
                throw;
            }
        }
        finally
        {
            Remove(sealedTemp);
        }

        Remove(oldTemp);
        state.Session.Open(new EditableNote(title, target, text, EditableNote.Hash(file), open.HadCrlf, open.HadBom, open.LineCrlf));
        return new ActionResult(ActionKind.Done, ActionReason.None, title);
    }

    // Undoes a case-only sensitive rename: the new file (when it was placed) goes, then the old file's bytes move back
    // to its own name. The old file is never deleted here.
    private static void PutBack(string? placed, string oldTemp, string oldPath)
    {
        if (placed is not null)
        {
            Remove(placed);
        }

        File.Move(oldTemp, oldPath, overwrite: false);
    }

    private static string PlainVersionPath(NoteInfo source, NoteVersion version) =>
        Path.Combine(NoteHistory.FolderFor(source.Path), NoteHistory.FileName(version));

    // Seals every plain version of source (no key call) as <id>~<title>.ctxs next to it, a protected one as
    // <id>!~<title>.ctxs without its name, and adds the plain versions to versions. The caller owns each successful write
    // until conversion commits.
    private bool SealHistory(NoteInfo source, SealedRecipient[] recipients, NoteFileEdit edit, List<NoteVersion> versions)
    {
        NoteHistory history = state.HistoryStore;
        try
        {
            IReadOnlyList<NoteVersion> keptVersions = NoteHistory.BoundedPlainVersions(source.Path, edit);
            edit.OnRollback(() =>
            {
                if (keptVersions.Except(NoteHistory.ListVersions(source.Path, edit, ".md")).Any())
                {
                    throw new NoteHistoryException();
                }
            });
            foreach (NoteVersion kept in keptVersions)
            {
                _ = edit.ReadOriginal(PlainVersionPath(source, kept), NoteHistory.MaxVersionBytes);
                versions.Add(kept);
            }
            foreach (NoteVersion kept in versions)
            {
                byte[] bytes = edit.ReadOriginal(PlainVersionPath(source, kept), NoteHistory.MaxVersionBytes);
                string text = new System.Text.UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
                history.KeepSealedCopy(source.Path, kept, source.Name, SealedNote.Seal(source.Name, text, recipients), edit);
            }

            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or SealedNoteException)
        {
            return false;
        }
    }

    // Removes the versions of one kind; a failure leaves them (the note itself is already done) and gives false.
    private static bool RemoveHistoryQuietly(string notePath, string extension)
    {
        try
        {
            NoteHistory.Remove(notePath, extension);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Left in place.
            return false;
        }
    }

    private ActionResult MakePlainNow(NoteReference reference, Confirmation? confirmed)
    {
        if (confirmed is null)
        {
            return Refused(ActionReason.NotConfirmed, NotConfirmedText);
        }

        try
        {
            if (!notes.TryFindSensitive(reference, out NoteInfo? source) || source is null)
            {
                return Refused(ActionReason.Missing, NoteMissingText(reference.Name));
            }

            if (OpenSensitive(source) is not { } open)
            {
                return Refused(ActionReason.Locked, UnlockFirstText(source.Name));
            }

            if (notes.List().Any(n => string.Equals(n.Name, source.Name, StringComparison.OrdinalIgnoreCase)))
            {
                return Refused(ActionReason.Exists, ExistsText(source.Name));
            }

            if (!IsVersion(source.Path, SealedNote.MaxFileBytes, open.Version))
            {
                return Refused(ActionReason.ChangedOnDisk, ChangedText(source.Name));
            }

            byte[] plain = new System.Text.UTF8Encoding(false).GetBytes(SensitiveSession.ToSealedText(open, open.Text));
            string target = Path.Combine(notes.Root, source.Name + ".md");
            try
            {
                WriteThroughTemp(target, TempName(source.Name, ".md"), plain, overwrite: false, () => true);
            }
            catch (IOException) when (File.Exists(target))
            {
                return Refused(ActionReason.Exists, ExistsText(source.Name));
            }

            try
            {
                notes.DeleteSensitive(source.Reference);
            }
            catch (Exception)
            {
                // The sealed file could not be removed: take the plain copy away again, so there is one note.
                Remove(target);
                throw;
            }

            RemoveHistoryQuietly(source.Path, NoteStore.SensitiveExtension);
            state.Session.Close(source.Name);
            return new ActionResult(ActionKind.Done, ActionReason.None, source.Name);
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, MakePlainFailedText(reference.Name));
        }
    }

    private ActionResult SetUpSensitiveNow(string password, string path)
    {
        IKeyStore keys = state.KeyStore;
        if (!keys.Supported)
        {
            return Refused(ActionReason.NoKeys, UnsupportedText);
        }

        // Only checked: the password is used exactly as typed, never trimmed.
        if (string.IsNullOrWhiteSpace(password))
        {
            return Refused(ActionReason.Invalid, PasswordBlankText);
        }

        if (RecoveryFile.Normalized(password) is not { } normalized)
        {
            return Refused(ActionReason.Invalid, PasswordUnusableText);
        }

        // From here on the password is its Unicode form C, the form RecoveryFile derives the key from.
        password = normalized;
        if (password.Length < RecoveryFile.MinPasswordLength)
        {
            return Refused(ActionReason.Invalid, PasswordTooShortText);
        }

        string target;
        try
        {
            if (string.IsNullOrWhiteSpace(path) || notes.Contains(path))
            {
                return Refused(ActionReason.Invalid, RecoveryPathText);
            }

            target = Path.GetFullPath(path);
            if (File.Exists(target) || Directory.Exists(target))
            {
                return Refused(ActionReason.Exists, RecoveryFileExistsText);
            }
        }
        catch (Exception)
        {
            return Refused(ActionReason.Invalid, RecoveryPathText);
        }

        try
        {
            if (keys.RecoveryPublicKey() is not null)
            {
                return Refused(ActionReason.Exists, RecoveryExistsText);
            }

            if (keys.MachinePublicKey() is null)
            {
                keys.CreateMachineKey();
            }
        }
        catch (Exception)
        {
            return Failed(ActionReason.WriteFailed, MachineKeyFailedText);
        }

        byte[] publicKey;
        try
        {
            byte[] file = RecoveryFile.Create(password, out publicKey);
            try
            {
                PrivateFile.Write(target, file);
            }
            catch (IOException) when (File.Exists(target))
            {
                // Someone else made that file in between; it is not ours to remove.
                return Refused(ActionReason.Exists, RecoveryFileExistsText);
            }
        }
        catch (Exception)
        {
            Remove(target);
            return Failed(ActionReason.WriteFailed, RecoveryWriteFailedText);
        }

        try
        {
            keys.StoreRecoveryPublicKey(publicKey);
        }
        catch (Exception)
        {
            // Without the stored public key the file protects nothing; it must not look like a working recovery file.
            Remove(target);
            return Failed(ActionReason.WriteFailed, MachineKeyFailedText);
        }

        return new ActionResult(ActionKind.Done, ActionReason.None, RecoverySavedText);
    }

    private ActionResult RestoreFromRecoveryNow(string path, string password)
    {
        IKeyStore keys = state.KeyStore;
        if (!keys.Supported)
        {
            return Refused(ActionReason.NoKeys, UnsupportedText);
        }

        System.Security.Cryptography.ECDiffieHellman recoveryKey;
        try
        {
            recoveryKey = RecoveryFile.Read(BoundedFile.Read(path, RecoveryFile.MaxFileBytes), password);
        }
        catch (Exception)
        {
            return Failed(ActionReason.Unreadable, RecoveryUnreadableText);
        }

        using (recoveryKey)
        {
            byte[] recoveryPublic = recoveryKey.ExportSubjectPublicKeyInfo();

            // The file must hold the recovery key this machine already knows; nothing is read or written otherwise.
            byte[]? stored;
            try
            {
                stored = keys.RecoveryPublicKey();
            }
            catch (Exception)
            {
                return Failed(ActionReason.WriteFailed, MachineKeyFailedText);
            }

            if (stored is not null && !stored.AsSpan().SequenceEqual(recoveryPublic))
            {
                return Refused(ActionReason.Invalid, DifferentRecoveryKeyText);
            }

            IReadOnlyList<NoteInfo> sealedNotes;
            try
            {
                sealedNotes = notes.ListSensitive();
            }
            catch (Exception)
            {
                return Failed(ActionReason.Unreadable, FailedText);
            }

            // A read-only trial: which notes the recovery key really opens. No key is created or stored before one does.
            List<RestoreTrial> opened = sealedNotes
                .Select(n => Trial(n, recoveryKey, recoveryPublic))
                .OfType<RestoreTrial>()
                .ToList();
            if (opened.Count == 0)
            {
                return Failed(ActionReason.Unreadable, RecoveryOpensNoneText);
            }

            byte[] machine;
            try
            {
                if (keys.MachinePublicKey() is null)
                {
                    keys.CreateMachineKey();
                }

                machine = keys.MachinePublicKey() ?? throw new KeyStoreException();
                if (stored is null)
                {
                    keys.StoreRecoveryPublicKey(recoveryPublic);
                }
            }
            catch (Exception)
            {
                return Failed(ActionReason.WriteFailed, MachineKeyFailedText);
            }

            SealedRecipient added = new SealedRecipient(SealedRecipient.Machine, machine);
            int restored = opened.Count(t => Restore(t, recoveryKey, recoveryPublic, added));
            return new ActionResult(ActionKind.Done, ActionReason.None, RestoredText(restored, sealedNotes.Count));
        }
    }

    // A note the recovery key opened in the trial: its bytes as read then, and their version for the write guard.
    private sealed class RestoreTrial
    {
        public RestoreTrial(NoteInfo note, byte[] bytes, string version)
        {
            Note = note;
            Bytes = bytes;
            Version = version;
        }

        public NoteInfo Note { get; }

        public byte[] Bytes { get; }

        public string Version { get; }

        public override string ToString() => nameof(RestoreTrial);
    }

    // Reads the note once and tries the recovery key on it (no text is kept); null when it can't be read or opened.
    private static RestoreTrial? Trial(
        NoteInfo note, System.Security.Cryptography.ECDiffieHellman recoveryKey, byte[] recoveryPublic)
    {
        try
        {
            byte[] file = BoundedFile.Read(note.Path, SealedNote.MaxFileBytes);
            if (!SealedNote.CanOpen(note.Name, file, recoveryPublic, peer => SealedNote.Agree(recoveryKey, peer)))
            {
                return null;
            }

            return new RestoreTrial(note, file, EditableNote.Hash(file));
        }
        catch (Exception)
        {
            return null;
        }
    }

    // True when the machine key can open a note the recovery key opened in the trial: it already had a machine wrap
    // (left as it is), or the wrap was added to the trial bytes and written while the note was still that version.
    private static bool Restore(
        RestoreTrial trial, System.Security.Cryptography.ECDiffieHellman recoveryKey, byte[] recoveryPublic, SealedRecipient added)
    {
        try
        {
            if (SealedNote.HasKey(trial.Bytes, added.PublicKey))
            {
                return true;
            }

            byte[] rewrapped = SealedNote.AddRecipient(
                trial.Note.Name, trial.Bytes, recoveryPublic, peer => SealedNote.Agree(recoveryKey, peer), added);
            return WriteThroughTemp(
                trial.Note.Path,
                TempName(trial.Note.Name, NoteStore.SensitiveExtension),
                rewrapped,
                overwrite: true,
                () => IsVersion(trial.Note.Path, SealedNote.MaxFileBytes, trial.Version));
        }
        catch (Exception)
        {
            return false;
        }
    }
}
