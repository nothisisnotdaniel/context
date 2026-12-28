using Photino.NET;

namespace Context;

/// <summary>The file dialogs of the Photino window. Before <see cref="Window"/> is set, and on any failure, nothing is chosen.</summary>
internal sealed class PhotinoFileDialog : IFileDialog
{
    private const string Extension = ".pfx";

    private const string MarkdownExtension = ".md";

    private const string HtmlExtension = ".html";
    private const string PdfExtension = ".pdf";

    private static readonly (string Name, string[] Extensions)[] Filters = [("Recovery file", ["*" + Extension])];

    private static readonly (string Name, string[] Extensions)[] MarkdownFilters = [("Markdown", ["*" + MarkdownExtension])];

    private static readonly (string Name, string[] Extensions)[] HtmlFilters = [("Web page", ["*" + HtmlExtension])];

    private static readonly (string Name, string[] Extensions)[] PdfFilters = [("PDF", ["*" + PdfExtension])];

    private static readonly (string Name, string[] Extensions)[] ZipFilters = [("Backup", ["*.zip"])];

    /// <summary>The app's window; set once it is built.</summary>
    public PhotinoWindow? Window { get; set; }

    public string? SaveRecoveryFile()
    {
        if (Window is not { } window)
        {
            return null;
        }

        try
        {
            string? chosen = window.ShowSaveFile("Save the recovery file", null, Filters);
            if (string.IsNullOrWhiteSpace(chosen))
            {
                return null;
            }

            return Path.HasExtension(chosen) ? chosen : chosen + Extension;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public string? OpenRecoveryFile() => ChooseFile("Choose the recovery file", Filters);

    public string? OpenBackupFile() => ChooseFile("Choose the backup to restore", ZipFilters);

    // Null when nothing was chosen.
    private string? ChooseFile(string title, (string Name, string[] Extensions)[] filters)
    {
        if (Window is not { } window)
        {
            return null;
        }

        try
        {
            string[]? chosen = window.ShowOpenFile(title, null, false, filters);
            return chosen is { Length: 1 } && !string.IsNullOrWhiteSpace(chosen[0]) ? chosen[0] : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public IReadOnlyList<string> OpenMarkdownFiles()
    {
        if (Window is not { } window)
        {
            return [];
        }

        try
        {
            string[]? chosen = window.ShowOpenFile("Choose the Markdown files to import", null, true, MarkdownFilters);
            return chosen is null ? [] : chosen.Where(c => !string.IsNullOrWhiteSpace(c)).ToList();
        }
        catch (Exception)
        {
            return [];
        }
    }

    // Photino's save dialog takes a start folder but no file name, so the suggested name is shown in its title.
    public string? SaveExportFile(string suggestedName)
    {
        if (Window is not { } window)
        {
            return null;
        }

        try
        {
            string? chosen = window.ShowSaveFile("Export " + DesktopText.OneLine(suggestedName), null, MarkdownFilters);
            if (string.IsNullOrWhiteSpace(chosen))
            {
                return null;
            }

            return Path.HasExtension(chosen) ? chosen : chosen + MarkdownExtension;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public string? SaveShareFile(string suggestedName)
    {
        string? chosen = ChooseShareFile(suggestedName, HtmlFilters);
        return chosen is null || Path.HasExtension(chosen) ? chosen : chosen + HtmlExtension;
    }

    // Adds .pdf also to a name with another dot in it, such as "Release 1.2".
    public string? SavePdfFile(string suggestedName)
    {
        string? chosen = ChooseShareFile(suggestedName, PdfFilters);
        return chosen is null || chosen.EndsWith(PdfExtension, StringComparison.OrdinalIgnoreCase)
            ? chosen
            : chosen + PdfExtension;
    }

    // As in SaveExportFile, the suggested name is shown in the title. Null when nothing was chosen.
    private string? ChooseShareFile(string suggestedName, (string Name, string[] Extensions)[] filters)
    {
        if (Window is not { } window)
        {
            return null;
        }

        try
        {
            string? chosen = window.ShowSaveFile("Share " + DesktopText.OneLine(suggestedName), null, filters);
            return string.IsNullOrWhiteSpace(chosen) ? null : chosen;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public string? OpenFolder() => ChooseFolder("Choose the LogSeq graph folder");

    public string? OpenBackupFolder() => ChooseFolder("Choose the backup folder");

    public string? OpenRestoreFolder() => ChooseFolder("Choose a new, empty folder for the restored graph");

    // Null when nothing was chosen.
    private string? ChooseFolder(string title)
    {
        if (Window is not { } window)
        {
            return null;
        }

        try
        {
            string[]? chosen = window.ShowOpenFolder(title, null, false);
            return chosen is { Length: 1 } && !string.IsNullOrWhiteSpace(chosen[0]) ? chosen[0] : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
