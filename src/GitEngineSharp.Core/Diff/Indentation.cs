namespace GitEngineSharp.Diff;

/// <summary>
/// How the lines of a content are indented, and where the blank ones are. Everything is computed in one pass, so that what a
/// place needs is then read in constant time, however long the lines and the runs of blank lines are.
/// </summary>
internal sealed class Indentation
{
    private const int TabWidth = 8;

    // Both have an entry for the end of the content. A blank line has the width of the line that follows its run.
    private readonly int[] _widths;
    private readonly int[] _blankLinesBefore;

    public Indentation(LineSet lines, CancellationToken cancellationToken)
    {
        _widths = new int[lines.Count + 1];
        _blankLinesBefore = new int[lines.Count + 1];
        var blankLines = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _blankLinesBefore[i] = blankLines;
            if (GetWidth(lines[i].Span) is { } width)
            {
                _widths.AsSpan(i - blankLines, blankLines + 1).Fill(width);
                blankLines = 0;
            }
            else
            {
                blankLines++;
            }
        }

        _blankLinesBefore[^1] = blankLines;
    }

    /// <summary>
    /// Tells how much a cut before a line breaks the structure of the text. The less indented the line, the better the cut.
    /// With the same indentation, a cut after blank lines is better, then one that enters a block, and last one that leaves
    /// a block.
    /// </summary>
    /// <remarks>These rules come from the observation of what Git does with changes in source code.</remarks>
    public (long Width, long Style) GetCutCost(int index)
    {
        var blankLines = _blankLinesBefore[index];
        var previous = index - 1 - blankLines;
        var width = _widths[index];
        var style = Math.Sign((previous < 0 ? 0 : _widths[previous]) - (long)width) switch
        {
            > 0 => 2,
            < 0 => -1,
            _ => 0,
        };
        return (width, style - (4L * blankLines));
    }

    /// <summary>Returns the width of the whitespace that starts a line, or null if there is nothing else in the line.</summary>
    private static int? GetWidth(ReadOnlySpan<byte> line)
    {
        var width = 0L;
        foreach (var value in line)
        {
            if (!Whitespace.IsWhitespace(value))
            {
                return (int)Math.Min(width, int.MaxValue);
            }

            width += value == '\t' ? TabWidth - (width % TabWidth) : 1;
        }

        return null;
    }
}
