// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace WebIqVendorQuestionnaire;

internal static class SampleText
{
    private static readonly Regex IsoTimestamp = new(
        @"\A[0-9]{4}-[0-9]{2}-[0-9]{2}(?:[Tt ][0-9]{2}:[0-9]{2}(?::[0-9]{2}(?:[.,][0-9]+)?)?(?<zone>Z|[+-][0-9]{2}(?::?[0-9]{2})?)?)?\z");

    internal static int CharacterCount(this string value) => value.AsSpan().CharacterCount();

    internal static int CharacterCount(this ReadOnlySpan<char> value)
    {
        var count = 0;
        foreach (var _ in value.EnumerateRunes())
            count++;
        return count;
    }

    internal static bool TryParseTimestamp(string value, out DateTimeOffset instant, out bool hasTimeZone)
    {
        var match = IsoTimestamp.Match(value);
        hasTimeZone = match.Groups["zone"].Success;
        instant = default;
        return match.Success && DateTimeOffset.TryParse(value.Replace(',', '.'), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out instant);
    }

    internal static string TerminalText(string value)
    {
        var result = new StringBuilder(value.Length);
        var space = false;
        foreach (var rune in value.EnumerateRunes())
        {
            if (rune.Value is not ('\n' or '\t') && Rune.GetUnicodeCategory(rune) is
                UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned)
                continue;
            if (Rune.IsWhiteSpace(rune))
            {
                space = result.Length > 0;
                continue;
            }
            if (space)
                result.Append(' ');
            result.Append(rune.ToString());
            space = false;
        }
        return result.ToString();
    }
}
