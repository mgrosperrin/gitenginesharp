namespace GitEngineSharp.Conversion;

/// <summary>Computes the statistics of a content that is given in several parts.</summary>
internal struct TextCounter
{
    private long _crlf;
    private long _lf;
    private long _cr;
    private long _printable;
    private long _unprintable;
    private bool _hasNull;
    private byte _last;

    /// <summary>
    /// Whether what follows can no longer change what must be done with the content: it is binary, and has a CRLF, which is converted if an
    /// attribute says that it is a text.
    /// </summary>
    public readonly bool IsDecided => _crlf > 0 && (_hasNull || _cr > 0);

    public void Append(ReadOnlySpan<byte> content)
    {
        var last = _last;
        foreach (var value in content)
        {
            if (last == '\r' && value != '\n')
            {
                _cr++;
            }

            switch (value)
            {
                case (byte)'\n' when last == '\r':
                    _crlf++;
                    break;
                case (byte)'\n':
                    _lf++;
                    break;
                case (byte)'\r':
                    // What follows tells how to count it.
                    break;
                case (byte)'\b' or (byte)'\t' or (byte)'\e' or (byte)'\f':
                    _printable++;
                    break;
                case 0:
                    _hasNull = true;
                    break;
                case < (byte)' ' or 0x7F:
                    _unprintable++;
                    break;
                default:
                    _printable++;
                    break;
            }

            last = value;
        }

        _last = last;
    }

    public readonly TextStatistics Finish()
    {
        // A final 0x1A is the end of a file of CP/M or DOS.
        const byte EndOfFile = 0x1A;
        var cr = _cr + (_last == '\r' ? 1 : 0);
        var unprintable = _unprintable - (_last == EndOfFile ? 1 : 0);
        return new TextStatistics(_crlf, _lf, cr, cr > 0 || _hasNull || _printable / 128 < unprintable);
    }
}
