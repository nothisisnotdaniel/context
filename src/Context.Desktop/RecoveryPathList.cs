using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;

namespace Context;

/// <summary>
/// The files and folders a recovery warning lists under <c>Recovery paths</c> (job 1148): what was verified, and apart
/// from it what could not be checked, so no sentence calls an unchecked file readable or recovered.
/// </summary>
public sealed class RecoveryPathList
{
    public RecoveryPathList(IReadOnlyList<string> verified, IReadOnlyList<string>? notChecked = null,
        IReadOnlyList<string>? changed = null)
    {
        Verified = verified.Distinct(StringComparer.Ordinal).ToArray();
        NotChecked = (notChecked ?? []).Except(Verified, StringComparer.Ordinal).ToArray();
        Changed = (changed ?? []).Distinct(StringComparer.Ordinal).ToArray();
    }

    public static RecoveryPathList Empty { get; } = new([]);

    public IReadOnlyList<string> Verified { get; }

    /// <summary>Files on disk that could not be opened or read, or are too large to be read.</summary>
    public IReadOnlyList<string> NotChecked { get; }

    /// <summary>Those of <see cref="Verified"/> that may differ from the original.</summary>
    public IReadOnlyList<string> Changed { get; }

    /// <summary>Whether <paramref name="path"/> can be shown as it is: one plain line without direction controls.</summary>
    internal static bool IsLiteral(string path) => DesktopText.NoteName(path) == path;

    /// <summary>
    /// <paramref name="path"/> as a JSON string that decodes to it exactly. Every character that
    /// <see cref="DesktopText.OneLine"/> would replace, and every direction control, is a <c>\n</c> or <c>\uXXXX</c>
    /// code; the others, <c>ü</c>, <c>'</c> and <c>&amp;</c> among them, stay readable. Half of a surrogate pair, which
    /// a Windows file name can hold, is its own <c>\uXXXX</c> code too, although .NET's JSON reader refuses it.
    /// </summary>
    internal static string Coded(string path)
    {
        // The relaxed encoder leaves some invisible characters (U+202E, U+200B) as they are, so those get their code here.
        StringBuilder coded = new("\"");
        for (int at = 0; at < path.Length;)
        {
            bool whole = Rune.TryGetRuneAt(path, at, out Rune rune);
            string text = path.Substring(at, whole ? rune.Utf16SequenceLength : 1);
            at += text.Length;
            if (text is "\\" or "\"")
            {
                coded.Append('\\').Append(text);
            }
            else if (text == "\n")
            {
                coded.Append("\\n");
            }
            else if (whole && IsLiteral(text) && JavaScriptEncoder.UnsafeRelaxedJsonEscaping.Encode(text) == text)
            {
                coded.Append(text);
            }
            else
            {
                foreach (char unit in text)
                {
                    coded.Append(CultureInfo.InvariantCulture, $"\\u{(int)unit:X4}");
                }
            }
        }

        return coded.Append('"').ToString();
    }
}
