namespace Context.Tests;

/// <summary>A file dialog that returns the paths a test set and counts how often it was shown; it opens no window.</summary>
internal sealed class FakeFileDialog : IFileDialog
{
    /// <summary>What <see cref="SaveRecoveryFile"/> returns; <c>null</c> means cancelled.</summary>
    public string? SavePath { get; set; }

    /// <summary>What <see cref="OpenRecoveryFile"/> returns; <c>null</c> means cancelled.</summary>
    public string? OpenPath { get; set; }

    public int Saves { get; private set; }

    public int Opens { get; private set; }

    public string? SaveRecoveryFile()
    {
        Saves++;
        return SavePath;
    }

    public string? OpenRecoveryFile()
    {
        Opens++;
        return OpenPath;
    }

    /// <summary>What <see cref="OpenMarkdownFiles"/> returns; empty means cancelled.</summary>
    public IReadOnlyList<string> ImportPaths { get; set; } = [];

    /// <summary>What <see cref="SaveExportFile"/> returns; <c>null</c> means cancelled.</summary>
    public string? ExportPath { get; set; }

    public int ImportOpens { get; private set; }

    public int ExportSaves { get; private set; }

    /// <summary>The name the last <see cref="SaveExportFile"/> call suggested.</summary>
    public string? SuggestedName { get; private set; }

    public IReadOnlyList<string> OpenMarkdownFiles()
    {
        ImportOpens++;
        return ImportPaths;
    }

    public string? SaveExportFile(string suggestedName)
    {
        ExportSaves++;
        SuggestedName = suggestedName;
        return ExportPath;
    }

    /// <summary>What <see cref="SaveShareFile"/> returns; <c>null</c> means cancelled.</summary>
    public string? SharePath { get; set; }

    public int ShareSaves { get; private set; }

    /// <summary>The name the last <see cref="SaveShareFile"/> call suggested.</summary>
    public string? ShareSuggestedName { get; private set; }

    public string? SaveShareFile(string suggestedName)
    {
        ShareSaves++;
        ShareSuggestedName = suggestedName;
        return SharePath;
    }

    /// <summary>What <see cref="SavePdfFile"/> returns; <c>null</c> means cancelled.</summary>
    public string? PdfPath { get; set; }

    public int PdfSaves { get; private set; }

    /// <summary>The name the last <see cref="SavePdfFile"/> call suggested.</summary>
    public string? PdfSuggestedName { get; private set; }

    public string? SavePdfFile(string suggestedName)
    {
        PdfSaves++;
        PdfSuggestedName = suggestedName;
        return PdfPath;
    }

    /// <summary>What <see cref="OpenFolder"/> returns; <c>null</c> means cancelled.</summary>
    public string? Folder { get; set; }

    public int FolderOpens { get; private set; }

    public string? OpenFolder()
    {
        FolderOpens++;
        return Folder;
    }

    /// <summary>What <see cref="OpenBackupFolder"/> returns; <c>null</c> means cancelled.</summary>
    public string? BackupFolder { get; set; }

    public int BackupFolderOpens { get; private set; }

    public string? OpenBackupFolder()
    {
        BackupFolderOpens++;
        return BackupFolder;
    }

    /// <summary>What <see cref="OpenBackupFile"/> returns; <c>null</c> means cancelled.</summary>
    public string? BackupFile { get; set; }

    public int BackupFileOpens { get; private set; }

    public string? OpenBackupFile()
    {
        BackupFileOpens++;
        return BackupFile;
    }

    /// <summary>What <see cref="OpenRestoreFolder"/> returns; <c>null</c> means cancelled.</summary>
    public string? RestoreFolder { get; set; }

    public int RestoreFolderOpens { get; private set; }

    public string? OpenRestoreFolder()
    {
        RestoreFolderOpens++;
        return RestoreFolder;
    }
}
