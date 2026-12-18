using System.Globalization;
using System.Text;

namespace WebIqClaimCheck;

internal static class TerminalText
{
    public static int Count(string value) => value.EnumerateRunes().Count();

    public static string Take(string value, int limit)
    {
        var length = 0;
        foreach (var rune in value.EnumerateRunes())
        {
            if (limit-- == 0)
                break;
            length += rune.Utf16SequenceLength;
        }
        return value[..length];
    }

    public static string Clean(string value)
    {
        var text = new StringBuilder(value.Length);
        var space = false;
        for (var i = 0; i < value.Length;)
        {
            // An unpaired surrogate is category Cs in Python, so it is dropped like other control text.
            var status = Rune.DecodeFromUtf16(value.AsSpan(i), out var rune, out var consumed);
            i += consumed;
            if (status != System.Buffers.OperationStatus.Done ||
                (IsNonPrintable(rune) && rune.Value is not ('\n' or '\t')))
                continue;
            if (Rune.IsWhiteSpace(rune))
            {
                space = text.Length > 0;
                continue;
            }
            if (space)
                text.Append(' ');
            text.Append(rune.ToString());
            space = false;
        }
        return text.ToString();
    }

    private static bool IsNonPrintable(Rune rune) => Rune.GetUnicodeCategory(rune) is
        UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate or
        UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned;
}
