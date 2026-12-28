using System.Text;

namespace Context;

/// <summary>
/// Cleans the text of an AI request (job 1087) before it is shown and sent, so the preview shows every character that
/// leaves the computer. Unlike <see cref="SafeText.Clean"/>, which puts a placeholder where something was, this removes
/// it: the placeholder would be sent too. <see cref="SafeText.Clean"/> leaves the result unchanged.
/// </summary>
internal static class AiText
{
    /// <summary>The longest cleaned text of one request; nobody can check more in a preview.</summary>
    public const int MaxLength = 200_000;

    private const string Tab = "    ";

    /// <summary>
    /// Turns <c>\r\n</c> into <c>\n</c> and a tab into 4 spaces, and removes every other control character, everything
    /// <see cref="SafeText.IsInvisible"/> names, U+200D, every variation selector, the code points
    /// reserved for invisible characters and the characters that show as blank without being a space. All other
    /// characters are kept.
    /// </summary>
    public static string Clean(string text)
    {
        StringBuilder builder = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            bool pair = char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]);
            if (c == '\n')
            {
                builder.Append('\n');
            }
            else if (c == '\t')
            {
                builder.Append(Tab);
            }
            else if (!char.IsControl(c)
                && !SafeText.IsInvisible(text, i)
                && !IsHidden(pair ? char.ConvertToUtf32(c, text[i + 1]) : c))
            {
                builder.Append(c);
                if (pair)
                {
                    builder.Append(text[i + 1]);
                }
            }

            if (pair)
            {
                i++;
            }
        }

        return builder.ToString();
    }

    // Characters SafeText keeps (emoji need some of them) that a preview can't show: the zero width joiner, the
    // variation selectors (FE00 to FE0F, the Mongolian ones and those in plane 14), the blank fillers with the blank
    // braille pattern, and the code points Unicode keeps free for more invisible characters.
    private static bool IsHidden(int codePoint) => codePoint is
        0x200D
        or (>= 0xFE00 and <= 0xFE0F)
        or (>= 0xE0000 and <= 0xE0FFF)
        or (>= 0xFFF0 and <= 0xFFF8)
        or 0x2065
        or 0x2800
        or (>= 0x180B and <= 0x180F)
        or 0x034F
        or 0x115F
        or 0x1160
        or 0x17B4
        or 0x17B5
        or 0x3164
        or 0xFFA0;
}
