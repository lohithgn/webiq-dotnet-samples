using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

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
        foreach (var rune in value.EnumerateRunes())
        {
            if (IsNonPrintable(rune) && rune.Value is not ('\n' or '\t'))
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

    public static bool IsSourceUrl(string value)
    {
        if (value.Contains('\\') || value.EnumerateRunes().Any(rune => Rune.IsWhiteSpace(rune) || IsNonPrintable(rune)))
            return false;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || uri.Host.Length == 0 || uri.Port <= 0)
            return false;

        // Uri normalizes an empty user-info prefix; reject it as well as named credentials.
        var start = value.IndexOf("://", StringComparison.Ordinal);
        if (start < 0)
            return false;
        var authority = value.AsSpan(start + 3);
        var end = authority.IndexOfAny('/', '?', '#');
        return !(end < 0 ? authority : authority[..end]).Contains('@');
    }

    internal static bool TryParseTimestamp(string value, out DateTimeOffset instant, out bool hasZone)
    {
        instant = default;
        hasZone = false;
        if (!Regex.IsMatch(value, @"\A\d{4}-\d{2}-\d{2}(?:[T ]\d{2}:\d{2}(?::\d{2}(?:[.,]\d+)?)?(?:Z|[+-]\d{2}(?::?\d{2})?)?)?\z"))
            return false;
        hasZone = value.EndsWith('Z') || (value.Length > 10 && value.AsSpan(10).IndexOfAny('+', '-') >= 0);
        return DateTimeOffset.TryParse(value.Replace(',', '.'), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out instant);
    }

    private static bool IsNonPrintable(Rune rune) => Rune.GetUnicodeCategory(rune) is
        UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate or
        UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned;
}
