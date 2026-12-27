using System.Text.RegularExpressions;

namespace Context;

/// <summary>What <see cref="ChangelogNotes.Ensure"/> did.</summary>
internal enum ChangelogNoteKind
{
    /// <summary>There was no note for the version; it was created.</summary>
    Created,

    /// <summary>The version's note exists (also when another writer created it first); nothing was written.</summary>
    Existing,

    /// <summary>The top-level <c>Changelog</c> note is sensitive; nothing was written.</summary>
    Sensitive,
}

/// <summary>The answer of <see cref="ChangelogNotes.Ensure"/>: what happened and the page's name.</summary>
internal sealed record ChangelogNoteResult
{
    public ChangelogNoteResult(ChangelogNoteKind kind, string name)
    {
        Kind = kind;
        Name = name;
    }

    public ChangelogNoteKind Kind { get; }

    /// <summary>The page's full name (<c>Changelog/Changelog X.Y.Z</c>).</summary>
    public string Name { get; }

    /// <summary>Only the type name, like the view records.</summary>
    public override string ToString() => nameof(ChangelogNoteResult);
}

/// <summary>One version of the changelog that has a section: the version and the section's text.</summary>
internal sealed record ChangelogSection
{
    public ChangelogSection(Version version, string text)
    {
        Version = version;
        Text = text;
    }

    public Version Version { get; }

    /// <summary>The section's lines without its heading and outer blank lines, joined with <c>\n</c>.</summary>
    public string Text { get; }

    /// <summary>Only the type name, like the view records.</summary>
    public override string ToString() => nameof(ChangelogSection);
}

/// <summary>
/// The changelog notes (job 1062): one ordinary page <c>Changelog/Changelog X.Y.Z</c> per released version, with that
/// version's section of the repository's <c>CHANGELOG.md</c>. A page is written once and never changed afterwards.
/// Only the desktop app writes them, at its start.
/// </summary>
internal static class ChangelogNotes
{
    /// <summary>The top-level note the pages are subpages of.</summary>
    public const string FolderName = "Changelog";

    // As .github/scripts/changelog.py writes a version, at most nine digits per number so each fits an int.
    private const string Number = "(?:0|[1-9][0-9]{0,8})";

    private static readonly Regex PlainVersion = new(
        @"\A" + Number + @"\." + Number + @"\." + Number + @"\z", RegexOptions.CultureInvariant);

    private static readonly Regex Heading = new(@"\A#{1,2}(?:\s|\z)", RegexOptions.CultureInvariant);

    /// <summary>
    /// The version in <paramref name="text"/>, or <c>null</c> when it is not a plain <c>X.Y.Z</c> (a prerelease such as
    /// <c>0.6.0-develop.3</c>, a leading zero, spaces, nothing). Versions compare by number.
    /// </summary>
    public static Version? ParseVersion(string? text) =>
        text is not null && PlainVersion.IsMatch(text) ? Version.Parse(text) : null;

    /// <summary>The page's name for <paramref name="version"/>: <c>Changelog/Changelog X.Y.Z</c>.</summary>
    public static string NameFor(Version version) => FolderName + "/" + TitleFor(version);

    /// <summary>
    /// The sections of <paramref name="changelog"/> a start of version <paramref name="running"/> shows, oldest first:
    /// those above <paramref name="lastSeen"/> and at most <paramref name="running"/>, or only the running version's
    /// when there is no last seen version (the first run). A missing or empty section is left out.
    /// </summary>
    public static IReadOnlyList<ChangelogSection> Unseen(string changelog, Version? lastSeen, Version running) =>
        [.. Sections(changelog)
            .Where(section => lastSeen is null
                ? section.Version == running
                : section.Version > lastSeen && section.Version <= running)
            .OrderBy(section => section.Version)];

    /// <summary>
    /// Makes sure the page of <paramref name="section"/>'s version exists, creating the <c>Changelog</c> note when it is
    /// missing. An existing page is never changed. Throws what <see cref="NoteStore"/> throws when a note can't be
    /// written.
    /// </summary>
    public static ChangelogNoteResult Ensure(NoteStore notes, ChangelogSection section)
    {
        string title = TitleFor(section.Version);
        string name = NameFor(section.Version);
        if (notes.TryFindSensitive(FolderName, out _))
        {
            return new ChangelogNoteResult(ChangelogNoteKind.Sensitive, name);
        }

        if (!notes.TryFind(FolderName, out NoteInfo? folder) || folder is null)
        {
            try
            {
                folder = notes.Create(FolderName);
            }
            catch (NoteExistsException)
            {
                // Created by someone else between the check and the write.
                if (notes.TryFindSensitive(FolderName, out _))
                {
                    return new ChangelogNoteResult(ChangelogNoteKind.Sensitive, name);
                }

                if (!notes.TryFind(FolderName, out folder) || folder is null)
                {
                    throw new IOException("The changelog note can't be found.");
                }
            }
        }

        name = folder.Name + "/" + title;
        if (notes.TryFind(name, out NoteInfo? page) && page is not null)
        {
            return new ChangelogNoteResult(ChangelogNoteKind.Existing, page.Name);
        }

        try
        {
            NoteInfo created = notes.CreateChild(folder.Name, title, "\n" + section.Text + "\n");
            return new ChangelogNoteResult(ChangelogNoteKind.Created, created.Name);
        }
        catch (NoteExistsException)
        {
            return new ChangelogNoteResult(ChangelogNoteKind.Existing, name);
        }
    }

    private static string TitleFor(Version version) => "Changelog " + version.ToString(3);

    // Each version's first section that holds text: the lines below "## X.Y.Z" up to the next level 1 or 2 heading.
    private static List<ChangelogSection> Sections(string changelog)
    {
        List<ChangelogSection> sections = [];
        Version? version = null;
        List<string> lines = [];
        foreach (string line in changelog.ReplaceLineEndings("\n").Split('\n'))
        {
            if (!Heading.IsMatch(line))
            {
                lines.Add(line);
                continue;
            }

            AddSection(sections, version, lines);
            lines.Clear();
            version = line.StartsWith("## ", StringComparison.Ordinal) ? ParseVersion(line[3..].TrimEnd()) : null;
        }

        AddSection(sections, version, lines);
        return sections;
    }

    private static void AddSection(List<ChangelogSection> sections, Version? version, List<string> lines)
    {
        int first = lines.FindIndex(line => !string.IsNullOrWhiteSpace(line));
        if (version is null || first < 0 || sections.Any(section => section.Version == version))
        {
            return;
        }

        int last = lines.FindLastIndex(line => !string.IsNullOrWhiteSpace(line));
        sections.Add(new ChangelogSection(version, string.Join('\n', lines.GetRange(first, last - first + 1))));
    }
}
