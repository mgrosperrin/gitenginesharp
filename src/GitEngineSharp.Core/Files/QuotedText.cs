using System.Text;

namespace GitEngineSharp.Files;

/// <summary>The text between double quotes that Git uses for the paths that contain special characters.</summary>
internal static class QuotedText
{
    /// <summary>Reads a text that starts with a quote and ends with the matching one.</summary>
    /// <returns>The text without its quotes, or null if it is malformed.</returns>
    public static string? Read(string text)
    {
        if (text.Length < 2 || text[0] != '"' || text[^1] != '"')
        {
            return null;
        }

        var bytes = new List<byte>();
        var source = Encoding.UTF8.GetBytes(text[1..^1]);
        for (var i = 0; i < source.Length; i++)
        {
            if (source[i] == '"')
            {
                return null;
            }

            if (source[i] != '\\')
            {
                bytes.Add(source[i]);
                continue;
            }

            if (++i == source.Length)
            {
                return null;
            }

            if (source[i] is >= (byte)'0' and <= (byte)'3')
            {
                if (i + 2 >= source.Length || source[i + 1] is < (byte)'0' or > (byte)'7' || source[i + 2] is < (byte)'0' or > (byte)'7')
                {
                    return null;
                }

                bytes.Add((byte)(((source[i] - '0') << 6) | ((source[i + 1] - '0') << 3) | (source[i + 2] - '0')));
                i += 2;
                continue;
            }

            char? value = (char)source[i] switch
            {
                'a' => '\a',
                'b' => '\b',
                'f' => '\f',
                'n' => '\n',
                'r' => '\r',
                't' => '\t',
                'v' => '\v',
                '\\' => '\\',
                '"' => '"',
                _ => null,
            };
            if (value is null)
            {
                return null;
            }

            bytes.Add((byte)value);
        }

        return Encoding.UTF8.GetString([.. bytes]);
    }
}
