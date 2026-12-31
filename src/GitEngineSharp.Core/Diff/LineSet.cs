namespace GitEngineSharp.Diff;

/// <summary>A content cut into lines.</summary>
internal sealed class LineSet
{
    private readonly ReadOnlyMemory<byte> _content;
    private readonly int[] _ends;

    /// <summary>Creates a set of lines that follow each other.</summary>
    /// <param name="content">The content of all the lines.</param>
    /// <param name="ends">Where each line ends in the content.</param>
    public LineSet(ReadOnlyMemory<byte> content, int[] ends)
    {
        _content = content;
        _ends = ends;
    }

    public int Count => _ends.Length;

    public int ContentLength => _content.Length;

    /// <summary>A line, with its line feed if it has one.</summary>
    public ReadOnlyMemory<byte> this[int index] => _content[(index == 0 ? 0 : _ends[index - 1]).._ends[index]];

    public static LineSet Split(ReadOnlyMemory<byte> content)
    {
        var span = content.Span;
        var count = span.Count((byte)'\n');
        var ends = new int[span.IsEmpty || span[^1] == '\n' ? count : count + 1];
        var end = 0;
        for (var i = 0; i < ends.Length; i++)
        {
            var length = span[end..].IndexOf((byte)'\n') + 1;
            end = length == 0 ? span.Length : end + length;
            ends[i] = end;
        }

        return new LineSet(content, ends);
    }
}
