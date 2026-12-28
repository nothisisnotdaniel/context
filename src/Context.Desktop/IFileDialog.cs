namespace Context;

/// <summary>
/// The OS file dialogs: for the recovery file, for importing, exporting and sharing notes, for a LogSeq graph folder,
/// for the backup folder, and for the backup ZIP and the folder of a restore. A cancelled dialog gives <c>null</c> (or no files). What they return is what the user
/// picked, and still unchecked.
/// </summary>
internal interface IFileDialog
{
    /// <summary>Asks where to save the new recovery file (<c>.pfx</c>).</summary>
    public string? SaveRecoveryFile();

    /// <summary>Asks for the recovery file (<c>.pfx</c>) to restore from.</summary>
    public string? OpenRecoveryFile();

    /// <summary>Asks for the Markdown files (<c>.md</c>) to import, several at once; empty when cancelled.</summary>
    public IReadOnlyList<string> OpenMarkdownFiles();

    /// <summary>
    /// Asks where to save an exported note called <paramref name="suggestedName"/> (<c>Title.md</c>); a chosen name
    /// without an extension gets <c>.md</c>.
    /// </summary>
    public string? SaveExportFile(string suggestedName);

    /// <summary>
    /// Asks where to save a shared note's HTML page called <paramref name="suggestedName"/> (<c>Title.html</c>); a chosen
    /// name without an extension gets <c>.html</c>.
    /// </summary>
    public string? SaveShareFile(string suggestedName);

    /// <summary>
    /// Asks where to save a shared note's PDF called <paramref name="suggestedName"/> (<c>Title.pdf</c>, #339); a chosen
    /// name that doesn't end in <c>.pdf</c> gets it added.
    /// </summary>
    public string? SavePdfFile(string suggestedName);

    /// <summary>Job 662: asks for a folder (the LogSeq graph to import); <c>null</c> when cancelled.</summary>
    public string? OpenFolder();

    /// <summary>Job 1079: asks for the folder backups are written to; <c>null</c> when cancelled.</summary>
    public string? OpenBackupFolder();

    /// <summary>Job 1088: asks for the backup (<c>.zip</c>) to restore; <c>null</c> when cancelled.</summary>
    public string? OpenBackupFile();

    /// <summary>Job 1088: asks for the new, empty folder a backup is restored into; <c>null</c> when cancelled.</summary>
    public string? OpenRestoreFolder();
}
