using System.Globalization;

namespace GitEngineSharp.Configuration;

/// <summary>Converts values like Git.</summary>
internal static class ConfigurationValue
{
    /// <returns>Null if the value is not a Boolean.</returns>
    public static bool? ParseBoolean(string? value) => value?.ToLowerInvariant() switch
    {
        null or "true" or "yes" or "on" => true,
        "" or "false" or "no" or "off" => false,
        _ => ParseInteger(value) is >= int.MinValue and <= int.MaxValue and var number ? number != 0 : null,
    };

    /// <returns>Null if the value is not an integer.</returns>
    public static long? ParseInteger(string? value)
    {
        // Like the "strtoimax" function of C: spaces, a sign, then digits whose prefix gives the base.
        var text = (value ?? "").AsSpan().TrimStart(" \t\n\v\f\r");
        var isNegative = text.StartsWith('-');
        text = isNegative || text.StartsWith('+') ? text[1..] : text;
        var numberBase = 10;
        if (text.Length > 2 && text[0] == '0' && text[1] is 'x' or 'X' && char.IsAsciiHexDigit(text[2]))
        {
            numberBase = 16;
            text = text[2..];
        }
        else if (text.StartsWith('0'))
        {
            numberBase = 8;
        }

        UInt128 number = 0;
        var length = 0;
        for (; length < text.Length && char.IsAsciiHexDigit(text[length]); length++)
        {
            var digit = int.Parse(text.Slice(length, 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            if (digit >= numberBase)
            {
                break;
            }

            number = (number * (uint)numberBase) + (uint)digit;
            if (number > (UInt128)long.MaxValue + 1)
            {
                return null;
            }
        }

        UInt128 factor = text[length..] switch
        {
            "" => 1,
            "k" or "K" => 1024,
            "m" or "M" => 1024 * 1024,
            "g" or "G" => 1024 * 1024 * 1024,
            _ => 0,
        };
        number *= factor;
        if (length == 0 || factor == 0 || number > (UInt128)long.MaxValue + (isNegative ? 1u : 0u))
        {
            return null;
        }

        return isNegative ? (long)-(Int128)number : (long)number;
    }

    /// <summary>Replaces "~" and "~user" at the start of a path by a home directory.</summary>
    /// <param name="path">The path.</param>
    /// <param name="home">The home directory of the current user, or null if it is unknown.</param>
    /// <returns>The path, or null if the home directory is unknown.</returns>
    public static string? ExpandPath(string path, string? home)
    {
        if (!path.StartsWith('~'))
        {
            return path;
        }

        var end = path.IndexOf('/', StringComparison.Ordinal);
        var user = end < 0 ? path[1..] : path[1..end];
        var directory = user.Length == 0 ? home : FindHome(user);
        return directory is null ? null : directory.TrimEnd('/') + (end < 0 ? "" : path[end..]);
    }

    private static string? FindHome(string user)
    {
        const string Users = "/etc/passwd";
        return OperatingSystem.IsWindows() || !File.Exists(Users)
            ? null
            : File.ReadLines(Users).Select(line => line.Split(':')).FirstOrDefault(fields => fields.Length > 5 && fields[0] == user)?[5];
    }
}
