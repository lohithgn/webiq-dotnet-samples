using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

namespace WebIqClaimCheck;

/// <summary>
/// Reproduces the Python 3.11+ standard-library parsing that the original sample relies on
/// (str.strip, urllib.parse.urlsplit, datetime.fromisoformat, email.utils.parsedate_to_datetime),
/// so the port accepts and rejects exactly the same input.
/// </summary>
internal static class PythonCompat
{
    private static readonly string[] MonthNames =
    [
        "jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec",
        "january", "february", "march", "april", "may", "june", "july", "august", "september",
        "october", "november", "december"
    ];

    private static readonly string[] DayNames = ["mon", "tue", "wed", "thu", "fri", "sat", "sun"];

    private static readonly Dictionary<string, int> TimeZones = new(StringComparer.Ordinal)
    {
        ["UT"] = 0, ["UTC"] = 0, ["GMT"] = 0, ["Z"] = 0, ["AST"] = -400, ["ADT"] = -300,
        ["EST"] = -500, ["EDT"] = -400, ["CST"] = -600, ["CDT"] = -500, ["MST"] = -700,
        ["MDT"] = -600, ["PST"] = -800, ["PDT"] = -700
    };

    // str.isspace also treats the information separators U+001C-U+001F as whitespace.
    public static bool IsSpace(char c) => char.IsWhiteSpace(c) || c is >= '\x1c' and <= '\x1f';

    public static string Strip(string value)
    {
        int start = 0, end = value.Length;
        while (start < end && IsSpace(value[start]))
            start++;
        while (end > start && IsSpace(value[end - 1]))
            end--;
        return value[start..end];
    }

    public static bool IsBlank([NotNullWhen(false)] string? value) => value is null || Strip(value).Length == 0;

    // A JSON string literal as json.dumps(..., ensure_ascii=False) writes it.
    public static string JsonString(string value)
    {
        var json = new StringBuilder(value.Length + 2).Append('"');
        foreach (var c in value)
        {
            json.Append(c switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '\b' => "\\b",
                '\f' => "\\f",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                < ' ' => $"\\u{(int)c:x4}",
                _ => c.ToString()
            });
        }
        return json.Append('"').ToString();
    }

    // timedelta.total_seconds(): a correctly rounded integer division of microseconds.
    public static double TotalSeconds(long microseconds) => (double)(microseconds / 1_000_000m);

    // Python's float floor division (Objects/floatobject.c: float_floor_div).
    public static double FloorDivide(double x, double y)
    {
        var mod = x % y;
        var div = (x - mod) / y;
        if (mod != 0 && (y < 0) != (mod < 0))
            div -= 1.0;
        if (div == 0)
            return Math.CopySign(0, x / y);
        var floor = Math.Floor(div);
        return div - floor > 0.5 ? floor + 1.0 : floor;
    }

    /// <summary>The original sample's _is_source_url, built on urlsplit semantics.</summary>
    public static bool IsSourceUrl(string url)
    {
        for (var i = 0; i < url.Length; i++)
        {
            if (Rune.DecodeFromUtf16(url.AsSpan(i), out var rune, out var length) != System.Buffers.OperationStatus.Done)
                return false;
            if (IsSpace(url[i]) || Rune.IsWhiteSpace(rune) || IsOtherCategory(rune))
                return false;
            i += length - 1;
        }

        var colon = url.IndexOf(':');
        var scheme = "";
        var rest = url;
        if (colon > 0 && char.IsAsciiLetter(url[0]) &&
            url.AsSpan(0, colon).IndexOfAnyExcept(SchemeChars) < 0)
        {
            scheme = url[..colon].ToLowerInvariant();
            rest = url[(colon + 1)..];
        }
        if (scheme is not ("http" or "https") || !rest.StartsWith("//", StringComparison.Ordinal))
            return false;

        var end = rest.IndexOfAny(['/', '?', '#'], 2);
        var netloc = end < 0 ? rest[2..] : rest[2..end];
        var open = netloc.Contains('[');
        if (open != netloc.Contains(']') || (open && !IsValidBracketedNetloc(netloc)) || !PassesNfkcCheck(netloc))
            return false;
        // Any user info makes urlsplit report a username, which the sample rejects.
        if (netloc.Contains('@'))
            return false;

        string host, port;
        var bracket = netloc.IndexOf('[');
        if (bracket >= 0)
        {
            var (inside, after) = Partition(netloc[(bracket + 1)..], ']');
            host = inside;
            port = Partition(after, ':').After;
        }
        else
        {
            (host, port) = Partition(netloc, ':');
        }
        if (host.Length == 0)
            return false;
        if (port.Length == 0)
            return true;
        if (!port.All(char.IsAsciiDigit))
            return false;
        var digits = port.TrimStart('0');
        return digits.Length is > 0 and <= 5 && int.Parse(digits, CultureInfo.InvariantCulture) is >= 1 and <= 65535;
    }

    /// <summary>
    /// datetime.fromisoformat after the sample's replace("Z", "+00:00"), ported from CPython's C
    /// implementation (Modules/_datetimemodule.c), which parses NUL-terminated UTF-8. Returns the
    /// wall-clock fields and the UTC offset, or null for a naive timestamp.
    /// </summary>
    public static bool TryParseIsoTimestamp(string value, out DateTime local, out TimeSpan? offset)
    {
        local = default;
        offset = null;
        var cp = CodePoints(value.Replace("Z", "+00:00", StringComparison.Ordinal));
        if (cp.Count < 7)
            return false;
        // _sanitize_isoformat_str: only a separator may be a surrogate; any other surrogate fails UTF-8 encoding.
        foreach (var position in (int[])[7, 8, 10])
        {
            if (position > cp.Count)
                break;
            if (position < cp.Count && cp[position] is >= 0xD800 and <= 0xDFFF)
            {
                cp[position] = 'T';
                break;
            }
        }
        if (cp.Any(c => c is >= 0xD800 and <= 0xDFFF))
            return false;

        var bytes = Encoding.UTF8.GetBytes(string.Concat(cp.Select(char.ConvertFromUtf32)));
        var length = bytes.Length;
        byte At(int i) => i < length ? bytes[i] : (byte)0;

        var separator = FindIsoSeparator(At, length);
        int year, month, day, hour = 0, minute = 0, second = 0, microsecond = 0;
        long zoneMicroseconds = 0;
        var hasZone = false;
        if (separator < 0 || ParseIsoDate(At, separator, out year, out month, out day) < 0)
            return false;
        if (length > separator)
        {
            var lead = At(separator);
            var p = separator + ((lead & 0x80) == 0 ? 1 : (lead & 0xF0) switch { 0xE0 => 3, 0xF0 => 4, _ => 2 });
            if (p > length)
                return false;
            var rv = ParseIsoTime(At, p, length, out var time, out zoneMicroseconds);
            if (rv < 0)
                return false;
            (hour, minute, second, microsecond) = (time[0], time[1], time[2], time[3]);
            hasZone = rv == 1;
        }

        if (hasZone)
        {
            if (Math.Abs(zoneMicroseconds) >= 86_400_000_000L)
                return false;
            offset = TimeSpan.FromMicroseconds(zoneMicroseconds);
        }
        if (year is < 1 or > 9999 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month) ||
            hour > 23 || minute > 59 || second > 59)
            return false;
        local = new DateTime(year, month, day, hour, minute, second).AddTicks(microsecond * 10L);
        return true;
    }

    /// <summary>email.utils.parsedate_to_datetime; offset is null for a naive result.</summary>
    public static bool TryParseHttpDate(string value, out DateTime local, out TimeSpan? offset)
    {
        local = default;
        offset = null;
        var data = SplitWhitespace(value);
        if (data.Count == 0)
            return false;
        if (data[0].EndsWith(',') || DayNames.Contains(data[0].ToLowerInvariant()))
        {
            data.RemoveAt(0);
        }
        else
        {
            var comma = data[0].LastIndexOf(',');
            if (comma >= 0)
                data[0] = data[0][(comma + 1)..];
        }
        if (data.Count == 3 && data[0].Split('-') is { Length: 3 } stuff)
            data = [.. stuff, .. data.Skip(1)];
        if (data.Count == 4)
        {
            var s = data[3];
            var i = s.IndexOf('+');
            if (i == -1)
                i = s.IndexOf('-');
            if (i > 0)
                data = [.. data.Take(3), s[..i], s[i..]];
            else
                data.Add("");
        }
        if (data.Count < 5)
            return false;

        string dd = data[0], mm = data[1], yy = data[2], tm = data[3], tz = data[4];
        if (dd.Length == 0 || mm.Length == 0 || yy.Length == 0)
            return false;
        mm = mm.ToLowerInvariant();
        if (!MonthNames.Contains(mm))
        {
            (dd, mm) = (mm, dd.ToLowerInvariant());
            if (!MonthNames.Contains(mm))
                return false;
        }
        var month = Array.IndexOf(MonthNames, mm) + 1;
        if (month > 12)
            month -= 12;
        if (dd[^1] == ',')
            dd = dd[..^1];
        if (yy.IndexOf(':') > 0)
            (yy, tm) = (tm, yy);
        if (yy[^1] == ',')
        {
            yy = yy[..^1];
            if (yy.Length == 0)
                return false;
        }
        if (!IsPythonDigit(yy, 0))
            (yy, tz) = (tz, yy);
        if (tm.Length == 0)
            return false;
        if (tm[^1] == ',')
            tm = tm[..^1];

        var parts = tm.Split(':');
        if (parts.Length == 1 && parts[0].Contains('.'))
        {
            parts = parts[0].Split('.');
            if (parts.Length == 2)
                parts = [parts[0], parts[1], "0"];
        }
        if (parts.Length == 2)
            parts = [parts[0], parts[1], "0"];
        if (parts.Length != 3 ||
            PyInt(yy) is not { } year || PyInt(dd) is not { } day || PyInt(parts[0]) is not { } hour ||
            PyInt(parts[1]) is not { } minute || PyInt(parts[2]) is not { } second)
            return false;
        if (year < 100)
            year += year > 68 ? 1900 : 2000;

        BigInteger? zone = null;
        tz = tz.ToUpperInvariant();
        if (TimeZones.TryGetValue(tz, out var named))
        {
            zone = named;
        }
        else
        {
            zone = PyInt(tz);
            if (zone == 0 && tz.StartsWith('-'))
                zone = null;
        }
        if (zone is { } z && z != 0)
        {
            var magnitude = BigInteger.Abs(z);
            zone = z.Sign * ((magnitude / 100) * 3600 + (magnitude % 100) * 60);
        }

        if (year < 1 || year > 9999 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth((int)year, month) ||
            hour < 0 || hour > 23 || minute < 0 || minute > 59 || second < 0 || second > 59)
            return false;
        if (zone is { } seconds)
        {
            if (BigInteger.Abs(seconds) >= 86_400)
                return false;
            offset = TimeSpan.FromSeconds((double)seconds);
        }
        local = new DateTime((int)year, month, (int)day, (int)hour, (int)minute, (int)second);
        return true;
    }

    private static readonly SearchValues<char> SchemeChars =
        SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789+-.");

    private static bool IsOtherCategory(Rune rune) => Rune.GetUnicodeCategory(rune) is
        UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate or
        UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned;

    private static (string Before, string After) Partition(string value, char separator)
    {
        var index = value.IndexOf(separator);
        return index < 0 ? (value, "") : (value[..index], value[(index + 1)..]);
    }

    private static bool IsValidBracketedNetloc(string netloc)
    {
        var hostAndPort = netloc[(netloc.LastIndexOf('@') + 1)..];
        var bracket = hostAndPort.IndexOf('[');
        string host;
        if (bracket >= 0)
        {
            if (bracket > 0)
                return false;
            var (inside, port) = Partition(hostAndPort[1..], ']');
            if (port.Length > 0 && port[0] != ':')
                return false;
            host = inside;
        }
        else
        {
            host = Partition(hostAndPort, ':').Before;
        }

        if (host.StartsWith('v') || host.StartsWith('V'))
            return Regex.IsMatch(host, @"\A[vV][a-fA-F0-9]+\.[^\n]+\z");
        return IsIPv6(host);
    }

    // ipaddress.IPv6Address, including an optional %scope suffix.
    private static bool IsIPv6(string value)
    {
        var percent = value.IndexOf('%');
        if (percent >= 0)
        {
            var scope = value[(percent + 1)..];
            if (scope.Length == 0 || scope.Contains('%'))
                return false;
            value = value[..percent];
        }
        if (value.Length is 0 or > 45)
            return false;
        var parts = value.Split(':').ToList();
        if (parts.Count < 3)
            return false;
        if (parts[^1].Contains('.'))
        {
            if (!IsIPv4(parts[^1]))
                return false;
            parts[^1] = "0";
            parts.Add("0");
        }
        if (parts.Count > 9)
            return false;

        int? skip = null;
        for (var i = 1; i < parts.Count - 1; i++)
        {
            if (parts[i].Length > 0)
                continue;
            if (skip is not null)
                return false;
            skip = i;
        }

        int high, low;
        if (skip is { } index)
        {
            high = index;
            low = parts.Count - index - 1;
            if (parts[0].Length == 0 && --high != 0)
                return false;
            if (parts[^1].Length == 0 && --low != 0)
                return false;
            if (8 - (high + low) < 1)
                return false;
        }
        else
        {
            if (parts.Count != 8 || parts[0].Length == 0 || parts[^1].Length == 0)
                return false;
            high = parts.Count;
            low = 0;
        }

        return parts.Take(high).Concat(parts.Skip(parts.Count - low)).All(h => h.Length is >= 1 and <= 4 && h.All(char.IsAsciiHexDigit));
    }

    private static bool IsIPv4(string value)
    {
        var octets = value.Split('.');
        return octets.Length == 4 && octets.All(o =>
            o.Length is >= 1 and <= 3 && o.All(char.IsAsciiDigit) && (o == "0" || o[0] != '0') &&
            int.Parse(o, CultureInfo.InvariantCulture) <= 255);
    }

    private static bool PassesNfkcCheck(string netloc)
    {
        if (netloc.Length == 0 || Ascii.IsValid(netloc))
            return true;
        var stripped = netloc.Replace("@", "").Replace(":", "").Replace("#", "").Replace("?", "");
        string normalized;
        try
        {
            normalized = stripped.Normalize(NormalizationForm.FormKC);
        }
        catch (ArgumentException)
        {
            return false;
        }
        return stripped == normalized || normalized.IndexOfAny(['/', '?', '#', '@', ':']) < 0;
    }

    // json.loads(bytes), as httpx's Response.json() uses: json.detect_encoding picks UTF-8, UTF-16 or UTF-32.
    public static string DecodeJsonBytes(byte[] b)
    {
        static bool StartsWith(byte[] b, params byte[] prefix) => b.AsSpan().StartsWith(prefix);
        if (StartsWith(b, 0x00, 0x00, 0xFE, 0xFF) || StartsWith(b, 0xFF, 0xFE, 0x00, 0x00))
            return new UTF32Encoding(b[0] == 0, false, true).GetString(b, 4, b.Length - 4);
        if (StartsWith(b, 0xFE, 0xFF) || StartsWith(b, 0xFF, 0xFE))
            return new UnicodeEncoding(b[0] == 0xFE, false, true).GetString(b, 2, b.Length - 2);
        if (StartsWith(b, 0xEF, 0xBB, 0xBF))
            return new UTF8Encoding(false, true).GetString(b, 3, b.Length - 3);
        if (b.Length >= 4)
        {
            if (b[0] == 0)
                return b[1] != 0 ? new UnicodeEncoding(true, false, true).GetString(b) : new UTF32Encoding(true, false, true).GetString(b);
            if (b[1] == 0)
                return b[2] != 0 || b[3] != 0 ? new UnicodeEncoding(false, false, true).GetString(b) : new UTF32Encoding(false, false, true).GetString(b);
        }
        else if (b.Length == 2 && (b[0] == 0 || b[1] == 0))
        {
            return new UnicodeEncoding(b[0] == 0, false, true).GetString(b);
        }
        return new UTF8Encoding(false, true).GetString(b);
    }

    private static List<int> CodePoints(string value)
    {
        var result = new List<int>(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (char.IsHighSurrogate(value[i]) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                result.Add(char.ConvertToUtf32(value[i], value[i + 1]));
                i++;
            }
            else
            {
                result.Add(value[i]);
            }
        }
        return result;
    }

    private static bool IsDigit(byte c) => c is >= (byte)'0' and <= (byte)'9';

    private static bool ParseDigits(Func<int, byte> at, ref int p, int count, out int value)
    {
        value = 0;
        for (var i = 0; i < count; i++)
        {
            var c = at(p++);
            if (!IsDigit(c))
                return false;
            value = value * 10 + (c - '0');
        }
        return true;
    }

    private static int FindIsoSeparator(Func<int, byte> s, int length)
    {
        if (length == 7)
            return 7;
        if (s(4) == '-')
        {
            if (s(5) != 'W')
                return 10;
            if (length < 8)
                return -1;
            if (length > 8 && s(8) == '-')
            {
                if (length == 9)
                    return -1;
                return length > 10 && IsDigit(s(10)) ? 8 : 10;
            }
            return 8;
        }
        if (s(4) != 'W')
            return 8;
        var idx = 7;
        while (idx < length && IsDigit(s(idx)))
            idx++;
        if (idx < 9)
            return idx;
        return idx % 2 == 0 ? 7 : 8;
    }

    private static int ParseIsoDate(Func<int, byte> at, int length, out int year, out int month, out int day)
    {
        month = day = 0;
        var p = 0;
        if (!ParseDigits(at, ref p, 4, out year))
            return -1;
        var usesSeparator = at(p) == '-';
        if (usesSeparator)
            p++;
        if (at(p) == 'W')
        {
            p++;
            if (!ParseDigits(at, ref p, 2, out var week))
                return -3;
            var weekday = 1;
            if (p < length)
            {
                if (usesSeparator && at(p++) != '-')
                    return -2;
                if (!ParseDigits(at, ref p, 1, out weekday))
                    return -4;
            }
            if (year is < 1 or > 9999 || (week is <= 0 or >= 53 && (week != 53 || ISOWeek.GetWeeksInYear(year) != 53)) ||
                weekday is <= 0 or >= 8)
                return -5;
            var jan4 = new DateOnly(year, 1, 4);
            var dayNumber = jan4.DayNumber - ((int)jan4.DayOfWeek + 6) % 7 + (week - 1) * 7 + weekday - 1;
            if (dayNumber > DateOnly.MaxValue.DayNumber)
            {
                year = 10_000;
                return 0;
            }
            var date = DateOnly.FromDayNumber(dayNumber);
            (year, month, day) = (date.Year, date.Month, date.Day);
            return 0;
        }

        if (!ParseDigits(at, ref p, 2, out month))
            return -1;
        if (usesSeparator && at(p++) != '-')
            return -2;
        return ParseDigits(at, ref p, 2, out day) ? 0 : -1;
    }

    private static int ParseIsoTime(Func<int, byte> at, int start, int end, out int[] time, out long zoneMicroseconds)
    {
        zoneMicroseconds = 0;
        var zone = start;
        do
        {
            if (at(zone) is (byte)'Z' or (byte)'+' or (byte)'-')
                break;
        } while (++zone < end);

        var rv = ParseHhMmSsFf(at, start, zone, out time);
        if (rv < 0)
            return rv;
        if (zone == end)
            return rv == 1 ? -5 : 0;
        if (at(zone) == 'Z')
            return at(zone + 1) != 0 ? -5 : 1;

        var sign = at(zone) == '-' ? -1 : 1;
        rv = ParseHhMmSsFf(at, zone + 1, end, out var z);
        zoneMicroseconds = sign * ((z[0] * 3600L + z[1] * 60L + z[2]) * 1_000_000L + z[3]);
        return rv != 0 ? -5 : 1;
    }

    private static int ParseHhMmSsFf(Func<int, byte> at, int p, int end, out int[] values)
    {
        values = [0, 0, 0, 0];
        var hasSeparator = true;
        for (var i = 0; i < 3; i++)
        {
            if (!ParseDigits(at, ref p, 2, out values[i]))
                return -3;
            var c = at(p++);
            if (i == 0)
                hasSeparator = c == ':';
            if (c is (byte)'.' or (byte)',')
            {
                if (p >= end)
                    return -3;
                break;
            }
            if (p >= end)
                return c != 0 ? 1 : 0;
            if (hasSeparator && c == ':')
                continue;
            if (!hasSeparator)
                p--;
            else
                return -4;
        }

        var toParse = Math.Min(end - p, 6);
        if (!ParseDigits(at, ref p, toParse, out values[3]))
            return -3;
        if (toParse is > 0 and < 6)
            values[3] *= (int)Math.Pow(10, 6 - toParse);
        while (IsDigit(at(p)))
            p++;
        return at(p) != 0 ? 1 : 0;
    }

    private static List<string> SplitWhitespace(string value)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        foreach (var c in value)
        {
            if (IsSpace(c))
            {
                if (current.Length > 0)
                    parts.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }
        if (current.Length > 0)
            parts.Add(current.ToString());
        return parts;
    }

    // str.isdigit on the first character (Unicode Numeric_Type Digit or Decimal).
    private static bool IsPythonDigit(string value, int index) =>
        index < value.Length && CharUnicodeInfo.GetDigitValue(value, index) >= 0;

    // int(str): optional sign, Unicode decimal digits, single underscores between digits.
    private static BigInteger? PyInt(string value)
    {
        value = Strip(value);
        var negative = false;
        if (value.Length > 0 && value[0] is '+' or '-')
        {
            negative = value[0] == '-';
            value = value[1..];
        }
        if (value.Length == 0 || value[0] == '_' || value[^1] == '_' || value.Contains("__", StringComparison.Ordinal))
            return null;
        BigInteger result = 0;
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '_')
                continue;
            var digit = CharUnicodeInfo.GetDecimalDigitValue(value, i);
            if (digit < 0)
                return null;
            if (char.IsHighSurrogate(value[i]))
                i++;
            result = result * 10 + digit;
        }
        return negative ? -result : result;
    }
}
