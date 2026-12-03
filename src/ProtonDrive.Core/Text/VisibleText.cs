using System.Globalization;
using System.Text;

namespace NSkyLabs.ProtonDrive.Core.Text;

/// <summary>
/// Makes text that came from elsewhere (file and folder names, error messages) safe to show in a terminal: control
/// characters and the invisible characters that reorder or break text become visible escapes (<c>\x1B</c>,
/// <c>\u202E</c>), like <c>ls</c> shows them. Used for text written to files that are printed later, such as the
/// "needs attention" summaries.
/// </summary>
internal static class VisibleText
{
    /// <summary>
    /// Escapes C0 and C1 control characters, DEL, bidi controls and line and paragraph separators. With
    /// <paramref name="keepLayout"/>, line feeds and tabs are kept, and so are Windows line breaks (CR LF).
    /// </summary>
    public static string Escape(string text, bool keepLayout)
    {
        var i = 0;
        while (i < text.Length && !NeedsEscapeAt(text, i, keepLayout))
        {
            i++;
        }

        if (i == text.Length)
        {
            return text;
        }

        var result = new StringBuilder(text.Length + 16);
        result.Append(text, 0, i);
        for (; i < text.Length; i++)
        {
            if (NeedsEscapeAt(text, i, keepLayout))
            {
                AppendEscaped(result, text[i], keepLayout);
            }
            else
            {
                result.Append(text[i]);
            }
        }

        return result.ToString();
    }

    /// <summary>
    /// Like <see cref="NeedsEscape"/> for the character at <paramref name="index"/>, except that with
    /// <paramref name="keepLayout"/> a carriage return directly before a line feed is kept: it is a Windows line break
    /// (Environment.NewLine there), not a return to the start of the line that could overwrite what is shown. A
    /// carriage return on its own is still escaped.
    /// </summary>
    public static bool NeedsEscapeAt(string text, int index, bool keepLayout)
    {
        var c = text[index];
        if (keepLayout && c == '\r' && index + 1 < text.Length && text[index + 1] == '\n')
        {
            return false;
        }

        return NeedsEscape(c, keepLayout);
    }

    public static bool NeedsEscape(char c, bool keepLayout)
    {
        if (keepLayout && c is '\n' or '\t')
        {
            return false;
        }

        return c < ' '
            || c is >= '\u007f' and <= '\u009f'
            || c is '\u061c' or '\u200e' or '\u200f' or '\u2028' or '\u2029'
            || c is >= '\u202a' and <= '\u202e'
            || c is >= '\u2066' and <= '\u2069';
    }

    /// <summary>Appends <paramref name="c"/>, as a visible escape when it needs one.</summary>
    public static void AppendEscaped(StringBuilder result, char c, bool keepLayout)
    {
        if (!NeedsEscape(c, keepLayout))
        {
            result.Append(c);
        }
        else if (c <= '\u00ff')
        {
            result.Append(CultureInfo.InvariantCulture, $"\\x{(int)c:X2}");
        }
        else
        {
            result.Append(CultureInfo.InvariantCulture, $"\\u{(int)c:X4}");
        }
    }
}
