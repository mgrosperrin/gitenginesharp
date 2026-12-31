using System.Buffers;
using System.Globalization;
using System.Text;

namespace GitEngineSharp.Diff;

/// <summary>Writes changes in the unified format: hunks that hold changes and the unchanged lines around them.</summary>
internal sealed class HunkWriter(LineSet oldLines, LineSet newLines, IBufferWriter<byte> output, int contextLines)
{
    public void Write(ReadOnlySpan<DetectedChange> changes, CancellationToken cancellationToken)
    {
        var isWritten = FindWritten(changes);
        for (int first = 0, last; first < changes.Length; first = last + 1)
        {
            last = first;
            if (!isWritten[first])
            {
                continue;
            }

            // Changes whose contexts touch are in the same hunk. A change that is not written is never in a context.
            while (last + 1 < changes.Length && isWritten[last + 1] && CountLinesAfter(changes, last) <= 2L * contextLines)
            {
                last++;
            }

            WriteHunk(changes[first..(last + 1)], cancellationToken);
        }
    }

    /// <summary>
    /// Tells which changes are written. One that is ignored must be if it is in the context of another one that is written:
    /// the lines of the context would not be the same on both sides.
    /// </summary>
    private bool[] FindWritten(ReadOnlySpan<DetectedChange> changes)
    {
        var isWritten = new bool[changes.Length];
        for (var i = 0; i < changes.Length; i++)
        {
            isWritten[i] = !changes[i].IsIgnored || (i > 0 && isWritten[i - 1] && CountLinesAfter(changes, i - 1) < contextLines);
        }

        for (var i = changes.Length - 2; i >= 0; i--)
        {
            isWritten[i] |= isWritten[i + 1] && CountLinesAfter(changes, i) < contextLines;
        }

        return isWritten;
    }

    /// <summary>The number of unchanged lines between a change and the next one.</summary>
    private static int CountLinesAfter(ReadOnlySpan<DetectedChange> changes, int index) =>
        changes[index + 1].Lines.OldStart - changes[index].Lines.OldEnd;

    private void WriteHunk(ReadOnlySpan<DetectedChange> changes, CancellationToken cancellationToken)
    {
        var first = changes[0].Lines;
        var last = changes[^1].Lines;
        var before = Math.Min(contextLines, Math.Min(first.OldStart, first.NewStart));
        var after = Math.Min(contextLines, Math.Min(oldLines.Count - last.OldEnd, newLines.Count - last.NewEnd));

        output.Write("@@ -"u8);
        WriteRange(first.OldStart - before, last.OldEnd + after);
        output.Write(" +"u8);
        WriteRange(first.NewStart - before, last.NewEnd + after);
        output.Write(" @@\n"u8);

        var next = first.NewStart - before;
        foreach (var (change, _) in changes)
        {
            WriteLines(" "u8, newLines, next, change.NewStart, cancellationToken);
            WriteLines("-"u8, oldLines, change.OldStart, change.OldEnd, cancellationToken);
            WriteLines("+"u8, newLines, change.NewStart, change.NewEnd, cancellationToken);
            next = change.NewEnd;
        }

        WriteLines(" "u8, newLines, next, next + after, cancellationToken);
    }

    /// <summary>Writes the number of the first line and the number of lines, which is omitted if it is 1.</summary>
    private void WriteRange(int start, int end)
    {
        // Lines are counted from 1. An empty range is designated by the line that comes before.
        var count = end - start;
        var number = count == 0 ? start : start + 1;
        output.Write(Encoding.ASCII.GetBytes(
            count == 1
                ? number.ToString(CultureInfo.InvariantCulture)
                : string.Create(CultureInfo.InvariantCulture, $"{number},{count}")));
    }

    private void WriteLines(ReadOnlySpan<byte> prefix, LineSet lines, int start, int end, CancellationToken cancellationToken)
    {
        for (var i = start; i < end; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = lines[i].Span;
            output.Write(prefix);
            output.Write(line);
            if (line[^1] != '\n')
            {
                output.Write("\n\\ No newline at end of file\n"u8);
            }
        }
    }
}
