namespace GitEngineSharp.Conversion;

/// <summary>What Git counts in a content to guess whether it is a text, and which line endings it has.</summary>
/// <param name="CrlfCount">The line feeds that follow a carriage return.</param>
/// <param name="LfCount">The other line feeds.</param>
/// <param name="CrCount">The carriage returns that no line feed follows.</param>
/// <param name="IsBinary">Whether the content does not look like a text.</param>
internal readonly record struct TextStatistics(int CrlfCount, int LfCount, int CrCount, bool IsBinary)
{
    public static TextStatistics Measure(ReadOnlySpan<byte> content)
    {
        int crlf = 0, lf = 0, cr = 0, printable = 0, unprintable = 0;
        var hasNull = false;
        for (var i = 0; i < content.Length; i++)
        {
            switch (content[i])
            {
                case (byte)'\r' when i + 1 < content.Length && content[i + 1] == '\n':
                    crlf++;
                    i++;
                    break;
                case (byte)'\r':
                    cr++;
                    break;
                case (byte)'\n':
                    lf++;
                    break;
                case (byte)'\b' or (byte)'\t' or (byte)'\e' or (byte)'\f':
                    printable++;
                    break;
                case 0:
                    hasNull = true;
                    break;
                case < (byte)' ' or 0x7F:
                    unprintable++;
                    break;
                default:
                    printable++;
                    break;
            }
        }

        if (content.EndsWith("\x1A"u8))
        {
            // The end of a file of CP/M or DOS.
            unprintable--;
        }

        return new TextStatistics(crlf, lf, cr, cr > 0 || hasNull || printable / 128 < unprintable);
    }
}
