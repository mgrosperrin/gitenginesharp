using System.Globalization;
using System.Text;

namespace GitEngineSharp;

/// <summary>Makes a text from a repository or a server safe to show in a message, a log or a terminal.</summary>
internal static class UntrustedText
{
    /// <summary>
    /// Replaces with "?" the characters that could move the cursor, reorder or split the text, or hide a part of it.
    /// </summary>
    public static string Neutralize(string text)
    {
        var result = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            var isHarmful = Rune.GetUnicodeCategory(rune)
                is UnicodeCategory.Control
                or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator
                or UnicodeCategory.ParagraphSeparator;
            result.Append(isHarmful ? "?" : rune.ToString());
        }

        return result.ToString();
    }
}
