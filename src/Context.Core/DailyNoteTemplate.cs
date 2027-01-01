using System.Globalization;
using System.Text;

namespace Context;

/// <summary>What <see cref="DailyNoteTemplate.Find"/> found, in the order it decides by.</summary>
internal enum DailyTemplateKind
{
    /// <summary>No template has a <c>template-for::</c> line, and every one read: the standard note, no message.</summary>
    None,

    /// <summary>Exactly one readable template is for daily notes.</summary>
    Found,

    /// <summary>The top-level <c>templates</c> note is sensitive; no template was read.</summary>
    TemplatesSensitive,

    /// <summary>Two or more readable templates are for daily notes.</summary>
    Several,

    /// <summary>No readable template is for daily notes, and one or more can't be read.</summary>
    Unreadable,

    /// <summary>No template is for daily notes, all could be read, and one or more name another value.</summary>
    UnknownValue,
}

/// <summary>
/// The answer of <see cref="DailyNoteTemplate.Find"/>: a kind, the template's name and text when
/// <see cref="DailyTemplateKind.Found"/>, and the names a problem is about (raw, in <see cref="NoteTemplates.List"/> order).
/// </summary>
internal sealed record DailyTemplateLookup
{
    public DailyTemplateLookup(DailyTemplateKind kind, string? name, string text, IReadOnlyList<string> names)
    {
        Kind = kind;
        Name = name;
        Text = text;
        Names = names;
    }

    public DailyTemplateKind Kind { get; }

    /// <summary>The template's name (raw) when <see cref="DailyTemplateKind.Found"/>, else <c>null</c>.</summary>
    public string? Name { get; }

    /// <summary>The template's text when <see cref="DailyTemplateKind.Found"/>, else empty.</summary>
    public string Text { get; }

    /// <summary>The templates of <see cref="DailyTemplateKind.Several"/>, <see cref="DailyTemplateKind.Unreadable"/> or
    /// <see cref="DailyTemplateKind.UnknownValue"/>, else empty.</summary>
    public IReadOnlyList<string> Names { get; }

    /// <summary>Only the type name, like the view records.</summary>
    public override string ToString() => nameof(DailyTemplateLookup);
}

/// <summary>
/// Why a created daily note got the standard sections (job 1181): the kind, the template names (raw) and the created
/// note's name. The front ends turn it into their message.
/// </summary>
internal sealed record DailyTemplateProblem
{
    public DailyTemplateProblem(DailyTemplateKind kind, IReadOnlyList<string> names, string note)
    {
        Kind = kind;
        Names = names;
        Note = note;
    }

    public DailyTemplateKind Kind { get; }

    public IReadOnlyList<string> Names { get; }

    /// <summary>The created daily note's name (<c>yyyy-MM-dd</c>).</summary>
    public string Note { get; }

    /// <summary>Only the type name, like the view records.</summary>
    public override string ToString() => nameof(DailyTemplateProblem);
}

/// <summary>
/// Job 1181: a graph's own template for daily notes, a template (<see cref="NoteTemplates"/>) with the attribute line
/// <c>template-for:: daily notes</c>. <see cref="Find"/> looks it up, <see cref="Compose"/> fills it and
/// <see cref="SecondTemplate"/> is the one check that keeps a graph at one such template. Reads only; template names
/// are never turned into a path.
/// </summary>
internal static class DailyNoteTemplate
{
    /// <summary>The most templates one lookup reads.</summary>
    public const int MaxChecked = 100;

    /// <summary>The attribute key that says what a template is for.</summary>
    public const string Key = "template-for";

    /// <summary>The value of <see cref="Key"/> for daily notes (compared ignoring case).</summary>
    public const string DailyNotes = "daily notes";

    private const string AppointmentsToken = "{{appointments}}";

    private const string TodosToken = "{{todos}}";

    private const string DateToken = "{{date}}";

    private const string TitleToken = "{{title}}";

    private const string TimeToken = "{{time}}";

    /// <summary>
    /// True when <paramref name="text"/> has a line outside fences that <see cref="AttributeParser"/> reads as key
    /// <c>template-for</c> with the value <c>daily notes</c> (ignoring case, whitespace collapsed).
    /// </summary>
    public static bool Declares(string text) =>
        Values(text).Any(v => string.Equals(v, DailyNotes, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Looks up the template for daily notes among the first <see cref="MaxChecked"/> templates in
    /// <see cref="NoteTemplates.List"/> order, each read bounded at <see cref="NoteStore.MaxEditBytes"/> (links never
    /// followed). The first kind that holds wins: <see cref="DailyTemplateKind.TemplatesSensitive"/> (a sensitive
    /// <c>templates</c> note while templates are listed; none is read), <see cref="DailyTemplateKind.Found"/> (exactly
    /// one readable template declares), <see cref="DailyTemplateKind.Several"/>, <see cref="DailyTemplateKind.Unreadable"/>,
    /// <see cref="DailyTemplateKind.UnknownValue"/>, <see cref="DailyTemplateKind.None"/>. Reads only.
    /// </summary>
    public static DailyTemplateLookup Find(NoteStore notes)
    {
        NoteTemplates templates = new NoteTemplates(notes);
        if (templates.IsSensitive())
        {
            return templates.List().Count == 0
                ? new DailyTemplateLookup(DailyTemplateKind.None, null, string.Empty, [])
                : new DailyTemplateLookup(DailyTemplateKind.TemplatesSensitive, null, string.Empty, []);
        }

        List<(string Name, string Text)> found = [];
        List<string> unreadable = [];
        List<string> unknown = [];
        foreach ((string name, TemplateReadKind kind, string text) in templates.ReadFirst(MaxChecked))
        {
            if (kind != TemplateReadKind.Found)
            {
                unreadable.Add(name);
                continue;
            }

            List<string> values = Values(text).ToList();
            if (values.Any(v => string.Equals(v, DailyNotes, StringComparison.OrdinalIgnoreCase)))
            {
                found.Add((name, text));
            }
            else if (values.Count > 0)
            {
                unknown.Add(name);
            }
        }

        if (found.Count == 1)
        {
            return new DailyTemplateLookup(DailyTemplateKind.Found, found[0].Name, found[0].Text, []);
        }

        if (found.Count > 1)
        {
            return new DailyTemplateLookup(DailyTemplateKind.Several, null, string.Empty, found.Select(f => f.Name).ToList());
        }

        if (unreadable.Count > 0)
        {
            return new DailyTemplateLookup(DailyTemplateKind.Unreadable, null, string.Empty, unreadable);
        }

        return unknown.Count > 0
            ? new DailyTemplateLookup(DailyTemplateKind.UnknownValue, null, string.Empty, unknown)
            : new DailyTemplateLookup(DailyTemplateKind.None, null, string.Empty, []);
    }

    /// <summary>
    /// <paramref name="text"/> without its <c>template-for::</c> attribute lines outside fences (any value), each with
    /// its line end; every other character stays. Shared with <see cref="NoteTemplates.Prepare"/>.
    /// </summary>
    public static string WithoutTemplateFor(string text)
    {
        StringBuilder kept = new StringBuilder(text.Length);
        int from = 0;
        foreach ((int _, int start, string line) in TagParser.IndexedLinesOutsideFences(text))
        {
            if (AttributeParser.ParseLine(line.TrimStart('\uFEFF')) is not { } attribute || attribute.Key != Key)
            {
                continue;
            }

            int newline = text.IndexOf('\n', start);
            int end = newline < 0 ? text.Length : newline + 1;
            kept.Append(text, from, start - from);
            from = end;
        }

        kept.Append(text, from, text.Length - from);
        return kept.ToString();
    }

    /// <summary>
    /// The text of a new daily note for <paramref name="day"/> from <paramref name="template"/>: its
    /// <c>template-for::</c> lines removed (<see cref="WithoutTemplateFor"/>), then one left-to-right pass.
    /// <c>{{appointments}}</c> and <c>{{todos}}</c> become the lines of the standard note's sections
    /// (<paramref name="sections"/>, called at most once and only when one of them is used), without heading: a token
    /// alone on its line (after indentation and an optional <c>- </c>) becomes one line per section line at that
    /// indentation, with the line's own line end; inside other text it becomes the lines' texts (without <c>- </c>)
    /// joined with <c>; </c>. <c>{{date}}</c> and <c>{{title}}</c> become <c>yyyy-MM-dd</c> of <paramref name="day"/>,
    /// <c>{{time}}</c> <c>HH:mm</c> of <paramref name="localNow"/>; every other <c>{{...}}</c> stays. Inserted text is
    /// never expanded again. <c>null</c> when the filled text would be over <see cref="NoteStore.MaxEditBytes"/>.
    /// </summary>
    public static string? Compose(
        string template, DateOnly day, DateTime localNow, Func<(string Appointments, string Todos)> sections)
    {
        string text = WithoutTemplateFor(template);
        string date = DailyNote.NameFor(day);
        string time = localNow.ToString("HH:mm", CultureInfo.InvariantCulture);
        (string[] Appointments, string[] Todos)? lines = null;
        (string[] Appointments, string[] Todos) Lines()
        {
            if (lines is null)
            {
                (string appointments, string todos) = sections();
                lines = (SplitLines(appointments), SplitLines(todos));
            }

            return lines.Value;
        }

        long max = NoteStore.MaxEditBytes;
        StringBuilder filled = new StringBuilder(text.Length);
        int position = 0;
        while (position < text.Length)
        {
            int newline = text.IndexOf('\n', position);
            int lineEnd = newline < 0 ? text.Length : newline;
            int next = newline < 0 ? text.Length : newline + 1;
            int bodyEnd = lineEnd > position && text[lineEnd - 1] == '\r' ? lineEnd - 1 : lineEnd;
            string body = text[position..bodyEnd];
            string ending = text[bodyEnd..next];
            if (OwnLineToken(body, out string indent, out bool appointments))
            {
                string[] section = appointments ? Lines().Appointments : Lines().Todos;
                string between = bodyEnd < lineEnd ? "\r\n" : "\n";
                for (int i = 0; i < section.Length; i++)
                {
                    filled.Append(indent).Append(section[i]).Append(i < section.Length - 1 ? between : ending);

                    // Checked per line: a long indent repeats on every one.
                    if (filled.Length > max)
                    {
                        return null;
                    }
                }
            }
            else if (!FillInline(filled, body, date, time, Lines, max))
            {
                return null;
            }
            else
            {
                filled.Append(ending);
            }

            if (filled.Length > max)
            {
                return null;
            }

            position = next;
        }

        string result = filled.ToString();
        return Encoding.UTF8.GetByteCount(result) > max ? null : result;
    }

    /// <summary>
    /// The one check that keeps a graph at one template for daily notes through Context: the name of the template
    /// already for daily notes when the write would make a second one, else <c>null</c>. <paramref name="arriving"/>
    /// are the notes as they will be after the write (full name and text); one counts when it is a direct child of
    /// <c>templates/</c>, its text declares and the note stored under that name didn't declare (or there was none).
    /// When one counts, the first of the first <see cref="MaxChecked"/> templates that declares and is neither one of
    /// <paramref name="arriving"/> nor one of <paramref name="notCounted"/> (a merge or move source) is the answer;
    /// with none, the first arriving one when two or more arrive at once. A declaring note outside <c>templates/</c>
    /// and an edit of a template that already declared never count. Reads only, bounded like <see cref="Find"/>.
    /// </summary>
    public static string? SecondTemplate(
        NoteStore notes, IReadOnlyList<(string Name, string Text)> arriving, IReadOnlyCollection<string> notCounted)
    {
        NoteTemplates templates = new NoteTemplates(notes);
        List<string> titles = [];
        List<string> added = [];
        foreach ((string name, string text) in arriving)
        {
            if (TemplateTitle(name) is not { } title)
            {
                continue;
            }

            titles.Add(title);
            if (!Declares(text))
            {
                continue;
            }

            bool declaredBefore = templates.TryRead(title, out string stored) == TemplateReadKind.Found && Declares(stored);
            if (!declaredBefore)
            {
                added.Add(title);
            }
        }

        if (added.Count == 0)
        {
            return null;
        }

        HashSet<string> skip = new HashSet<string>(titles, StringComparer.OrdinalIgnoreCase);
        foreach (string name in notCounted)
        {
            if (TemplateTitle(name) is { } title)
            {
                skip.Add(title);
            }
        }

        return FirstDeclaring(notes, skip) ?? (added.Count > 1 ? added[0] : null);
    }

    /// <summary>
    /// The first of the first <see cref="MaxChecked"/> templates (<see cref="NoteTemplates.List"/> order) that reads and
    /// declares, leaving out the titles in <paramref name="skip"/>; <c>null</c> when there is none. Reads only.
    /// </summary>
    public static string? FirstDeclaring(NoteStore notes, IReadOnlySet<string> skip)
    {
        foreach ((string name, TemplateReadKind kind, string text) in new NoteTemplates(notes).ReadFirst(MaxChecked))
        {
            if (kind == TemplateReadKind.Found && !skip.Contains(name) && Declares(text))
            {
                return name;
            }
        }

        return null;
    }

    /// <summary>
    /// <see cref="SecondTemplate"/> for a rename or move of the plain note <paramref name="oldName"/> to the full name
    /// <paramref name="newName"/>: the note itself arrives under its new name, and when the new name is the top-level
    /// <c>templates</c> its direct subpages (at most <see cref="MaxChecked"/>, each read bounded) arrive as templates.
    /// The old names are not counted. A note that can't be read counts as not declaring.
    /// </summary>
    public static string? SecondTemplateAfterMove(NoteStore notes, string oldName, string newName)
    {
        bool toTemplates = string.Equals(newName, NoteTemplates.FolderName, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(oldName, newName, StringComparison.OrdinalIgnoreCase);
        if (TemplateTitle(newName) is null && !toTemplates)
        {
            return null;
        }

        IReadOnlyList<NoteInfo> all = notes.List();
        List<(string Name, string Text)> arriving = [];
        List<string> notCounted = [oldName];
        if (TemplateTitle(newName) is not null
            && all.FirstOrDefault(n => string.Equals(n.Name, oldName, StringComparison.Ordinal)) is { } note
            && TryReadNote(notes, note) is { } text)
        {
            arriving.Add((newName, text));
        }

        if (toTemplates)
        {
            foreach (NoteInfo child in all.Where(n => string.Equals(n.Parent, oldName, StringComparison.Ordinal)).Take(MaxChecked))
            {
                notCounted.Add(child.Name);
                if (TryReadNote(notes, child) is { } childText)
                {
                    arriving.Add((NoteTemplates.FolderName + "/" + child.Title, childText));
                }
            }
        }

        return SecondTemplate(notes, arriving, notCounted);
    }

    /// <summary>
    /// The title of <paramref name="fullName"/> when it is a direct child of the top-level <c>templates</c> note
    /// (<c>templates/&lt;title&gt;</c>, <c>templates</c> in any case), else <c>null</c>.
    /// </summary>
    public static string? TemplateTitle(string fullName)
    {
        int slash = fullName.IndexOf('/');
        if (slash < 0 || fullName.IndexOf('/', slash + 1) >= 0)
        {
            return null;
        }

        return string.Equals(fullName[..slash], NoteTemplates.FolderName, StringComparison.OrdinalIgnoreCase)
            && slash + 1 < fullName.Length
            ? fullName[(slash + 1)..]
            : null;
    }

    // The values of the text's template-for attributes (outside fences).
    private static IEnumerable<string> Values(string text) =>
        AttributeParser.Parse(text.TrimStart('\uFEFF')).Where(a => a.Key == Key).Select(a => a.Value);

    private static string? TryReadNote(NoteStore notes, NoteInfo note)
    {
        try
        {
            return notes.Read(note);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // The section's lines without their line ends.
    private static string[] SplitLines(string section) =>
        section.Split('\n', StringSplitOptions.RemoveEmptyEntries);

    // True when the line is only {{appointments}} or {{todos}}, after indentation and an optional "- ", with trailing
    // spaces or tabs.
    private static bool OwnLineToken(string body, out string indent, out bool appointments)
    {
        string trimmed = body.TrimStart(' ', '\t');
        indent = body[..(body.Length - trimmed.Length)];
        string rest = trimmed.StartsWith("- ", StringComparison.Ordinal) ? trimmed[2..] : trimmed;
        rest = rest.TrimEnd(' ', '\t');
        appointments = string.Equals(rest, AppointmentsToken, StringComparison.Ordinal);
        return appointments || string.Equals(rest, TodosToken, StringComparison.Ordinal);
    }

    // Fills one line's tokens into filled; false once filled is longer than max characters.
    private static bool FillInline(
        StringBuilder filled, string body, string date, string time, Func<(string[] Appointments, string[] Todos)> lines,
        long max)
    {
        int i = 0;
        while (i < body.Length)
        {
            if (filled.Length > max)
            {
                return false;
            }

            if (body[i] == '{')
            {
                if (At(body, i, AppointmentsToken))
                {
                    filled.Append(Joined(lines().Appointments));
                    i += AppointmentsToken.Length;
                    continue;
                }

                if (At(body, i, TodosToken))
                {
                    filled.Append(Joined(lines().Todos));
                    i += TodosToken.Length;
                    continue;
                }

                if (At(body, i, DateToken) || At(body, i, TitleToken))
                {
                    filled.Append(date);
                    i += At(body, i, DateToken) ? DateToken.Length : TitleToken.Length;
                    continue;
                }

                if (At(body, i, TimeToken))
                {
                    filled.Append(time);
                    i += TimeToken.Length;
                    continue;
                }
            }

            filled.Append(body[i]);
            i++;
        }

        return filled.Length <= max;
    }

    private static bool At(string text, int index, string token) =>
        string.CompareOrdinal(text, index, token, 0, token.Length) == 0;

    // The section lines' texts without their "- ", joined with "; ".
    private static string Joined(string[] section) =>
        string.Join("; ", section.Select(l => l.StartsWith("- ", StringComparison.Ordinal) ? l[2..] : l));
}
