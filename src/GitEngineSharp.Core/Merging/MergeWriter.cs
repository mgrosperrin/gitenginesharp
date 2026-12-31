using System.Buffers;
using System.Text;
using GitEngineSharp.Diff;

namespace GitEngineSharp.Merging;

/// <summary>Writes the result of a merge.</summary>
/// <param name="input">The merged contents.</param>
/// <param name="output">Receives the result.</param>
/// <param name="cancellationToken">Stops the writing.</param>
internal sealed class MergeWriter(MergeInput input, IBufferWriter<byte> output, CancellationToken cancellationToken)
{
    private const int MaxWriteLength = 1024 * 1024;

    // The last line of a content can lack its line feed. It then needs one if something follows it in the result.
    private bool _isLineUnfinished;

    /// <summary>Writes our version, in which their changes replace ours.</summary>
    /// <param name="regions">What the sides changed.</param>
    /// <param name="writeConflict">Writes what replaces a conflict.</param>
    public void Write(List<MergeRegion> regions, Action<MergeWriter, MergeRegion> writeConflict)
    {
        var next = 0;
        foreach (var region in regions)
        {
            if (region.Kind == MergeRegionKind.Ours)
            {
                continue;
            }

            WriteSection(input.Ours.GetContent(next, region.Ours.Start), region);
            if (region.Kind == MergeRegionKind.Theirs)
            {
                WriteSection(input.Theirs.GetContent(region.Theirs.Start, region.Theirs.End), region);
            }
            else
            {
                writeConflict(this, region);
            }

            next = region.Ours.End;
        }

        var end = new LineRange(input.Ours.Count, input.Ours.Count);
        WriteSection(
            input.Ours.GetContent(next, input.Ours.Count),
            new MergeRegion(
                MergeRegionKind.Ours,
                new LineRange(input.Base.Count, input.Base.Count),
                end,
                new LineRange(input.Theirs.Count, input.Theirs.Count)));
    }

    public void WriteSolved(MergeRegion conflict, GitConflictResolution resolution)
    {
        if (resolution != GitConflictResolution.Theirs)
        {
            WriteSection(input.Ours.GetContent(conflict.Ours.Start, conflict.Ours.End), conflict);
        }

        if (resolution == GitConflictResolution.Union)
        {
            FinishLine(conflict);
        }

        if (resolution != GitConflictResolution.Ours)
        {
            WriteSection(input.Theirs.GetContent(conflict.Theirs.Start, conflict.Theirs.End), conflict);
        }
    }

    public void WriteWithMarkers(MergeRegion conflict, GitConflictMarkers markers)
    {
        WriteMarker('<', markers.Size, markers.OursLabel, conflict);
        WriteSection(input.Ours.GetContent(conflict.Ours.Start, conflict.Ours.End), conflict);
        if (markers.Style != GitConflictStyle.Merge)
        {
            WriteMarker('|', markers.Size, markers.BaseLabel, conflict);
            WriteSection(input.Base.GetContent(conflict.Base.Start, conflict.Base.End), conflict);
        }

        WriteMarker('=', markers.Size, null, conflict);
        WriteSection(input.Theirs.GetContent(conflict.Theirs.Start, conflict.Theirs.End), conflict);
        WriteMarker('>', markers.Size, markers.TheirsLabel, conflict);
        FinishLine(conflict);
    }

    /// <summary>Writes lines. The line that comes before gets its line feed if it lacks it.</summary>
    /// <param name="content">The lines.</param>
    /// <param name="region">Where they are written, which determines the line break to add.</param>
    public void WriteSection(ReadOnlyMemory<byte> content, MergeRegion region)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (content.IsEmpty)
        {
            return;
        }

        FinishLine(region);
        _isLineUnfinished = content.Span[^1] != '\n';
        for (; !content.IsEmpty; content = content[Math.Min(content.Length, MaxWriteLength)..])
        {
            cancellationToken.ThrowIfCancellationRequested();
            output.Write(content.Span[..Math.Min(content.Length, MaxWriteLength)]);
        }
    }

    private void WriteMarker(char marker, int size, string? label, MergeRegion region)
    {
        FinishLine(region);
        output.Write(Encoding.UTF8.GetBytes(label is null ? new string(marker, size) : $"{new string(marker, size)} {label}"));
        _isLineUnfinished = true;
    }

    private void FinishLine(MergeRegion region)
    {
        if (_isLineUnfinished)
        {
            output.Write(UsesCarriageReturns(region) ? "\r\n"u8 : "\n"u8);
            _isLineUnfinished = false;
        }
    }

    /// <summary>
    /// Whether the line breaks to add have a carriage return: the first line of the common ancestor has one, and nothing
    /// says otherwise in the lines that come before the region in both versions. This is what Git does.
    /// </summary>
    private bool UsesCarriageReturns(MergeRegion region) =>
        EndsWithCarriageReturn(input.Base, 0) == true
        && EndsWithCarriageReturn(input.Ours, region.Ours.Start) != false
        && EndsWithCarriageReturn(input.Theirs, region.Theirs.Start) != false;

    /// <summary>Examines the line before a position, or the first line. Returns null if there is no line feed.</summary>
    private static bool? EndsWithCarriageReturn(LineSet lines, int position)
    {
        if (lines.Count == 0)
        {
            return null;
        }

        var line = lines[Math.Max(position - 1, 0)].Span;
        return line is [.., (byte)'\n'] ? line is [.., (byte)'\r', (byte)'\n'] : null;
    }
}
