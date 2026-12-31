using System.Runtime.InteropServices;

namespace GitEngineSharp.References;

/// <summary>
/// The content of the file "packed-refs": one line per reference, with an ID and a name, sometimes followed by a line with the object that
/// a tag designates. IDs and names are only decoded when they are needed.
/// </summary>
internal sealed class PackedReferences
{
    private readonly ReadOnlyMemory<byte> _content;
    private readonly GitHashAlgorithm _algorithm;

    /// <summary>Sorted by name, which is not always the order of the file.</summary>
    private readonly List<Entry> _entries = [];

    /// <exception cref="GitInvalidDataException">The file is invalid.</exception>
    public PackedReferences(ReadOnlyMemory<byte> content, GitHashAlgorithm algorithm)
    {
        _content = content;
        _algorithm = algorithm;
        var isSorted = true;
        for (var position = ReadHeader(); position < content.Length;)
        {
            var entry = ReadEntry(position);
            isSorted = isSorted && (_entries.Count == 0 || Compare(_entries[^1], entry) < 0);
            _entries.Add(entry);
            position = entry.End;
        }

        // The header can claim that the file is sorted when it is not.
        if (!isSorted)
        {
            _entries.Sort(Compare);
            for (var i = 1; i < _entries.Count; i++)
            {
                if (Compare(_entries[i - 1], _entries[i]) == 0)
                {
                    throw new GitInvalidDataException($"The file 'packed-refs' contains '{UntrustedText.Neutralize(GetName(i).ToString())}' twice.");
                }
            }
        }
    }

    private int HexLength => 2 * ObjectId.GetByteLength(_algorithm);

    /// <summary>Finds the ID of a reference, or returns null if it is not in the file.</summary>
    public ObjectId? Find(GitPath name) => FindFirst(name) is var i && i < _entries.Count && GetName(i) == name ? GetId(i) : null;

    /// <summary>Lists the references whose names start with a prefix, sorted by name.</summary>
    /// <exception cref="GitInvalidDataException">A name is invalid.</exception>
    public IEnumerable<(GitPath Name, ObjectId Id)> List(GitPath prefix)
    {
        for (var i = FindFirst(prefix); i < _entries.Count; i++)
        {
            var name = GetName(i);
            if (!name.Bytes.StartsWith(prefix.Bytes))
            {
                yield break;
            }

            if (!name.Bytes.StartsWith("refs/"u8) || !ReferenceNameRules.IsValid(name.Bytes))
            {
                throw new GitInvalidDataException($"The file 'packed-refs' contains an invalid name: '{UntrustedText.Neutralize(name.ToString())}'.");
            }

            yield return (name, GetId(i));
        }
    }

    /// <summary>Whether there is a reference in a directory, such as "refs/heads/a/b" in "refs/heads/a".</summary>
    public bool HasDirectory(GitPath name)
    {
        var prefix = new GitPath((byte[])[.. name.Bytes, (byte)'/']);
        return FindFirst(prefix) is var i && i < _entries.Count && GetName(i).Bytes.StartsWith(prefix.Bytes);
    }

    /// <summary>Writes the file without some references. Everything else is kept as it is, the order included.</summary>
    public void WriteWithout(IEnumerable<GitPath> names, Stream output)
    {
        var position = 0;
        foreach (var entry in names.Where(n => Find(n) is not null).Select(n => _entries[FindFirst(n)]).OrderBy(e => e.Start))
        {
            output.Write(_content.Span[position..entry.Start]);
            position = entry.End;
        }

        output.Write(_content.Span[position..]);
    }

    private static GitInvalidDataException CreateInvalidLine(int position) =>
        new($"The file 'packed-refs' is invalid at the offset {position}.");

    private GitPath GetName(int index) => new(_content.Slice(_entries[index].Start + HexLength + 1, _entries[index].NameLength));

    private ObjectId GetId(int index) =>
        ObjectId.TryParse(_content.Span.Slice(_entries[index].Start, HexLength), out var id) ? id : throw CreateInvalidLine(_entries[index].Start);

    private int Compare(Entry x, Entry y) => GetNameBytes(x).SequenceCompareTo(GetNameBytes(y));

    private ReadOnlySpan<byte> GetNameBytes(Entry entry) => _content.Span.Slice(entry.Start + HexLength + 1, entry.NameLength);

    /// <summary>The index of the first reference whose name is not before this one.</summary>
    private int FindFirst(GitPath name)
    {
        var (first, end) = (0, _entries.Count);
        while (first < end)
        {
            var middle = first + ((end - first) / 2);
            if (GetNameBytes(_entries[middle]).SequenceCompareTo(name.Bytes) < 0)
            {
                first = middle + 1;
            }
            else
            {
                end = middle;
            }
        }

        return first;
    }

    private int ReadHeader()
    {
        var content = _content.Span;
        if (content.IsEmpty || content[0] != '#')
        {
            return 0;
        }

        // What it announces is not needed: the order is checked, and the objects designated by tags are only copied.
        var end = content.IndexOf((byte)'\n');
        return end >= 0 && content.StartsWith("# pack-refs with:"u8) ? end + 1 : throw CreateInvalidLine(0);
    }

    private Entry ReadEntry(int start)
    {
        var content = _content.Span[start..];
        var nameStart = HexLength + 1;
        var length = content.Length <= nameStart ? -1 : content[nameStart..].IndexOf((byte)'\n');
        if (length <= 0 || content[HexLength] != ' ' || !ObjectId.TryParse(content[..HexLength], out _))
        {
            throw CreateInvalidLine(start);
        }

        var end = nameStart + length + 1;
        if (end < content.Length && content[end] == '^')
        {
            var peeled = content[(end + 1)..];
            if (peeled.Length <= HexLength || peeled[HexLength] != '\n' || !ObjectId.TryParse(peeled[..HexLength], out _))
            {
                throw CreateInvalidLine(start + end);
            }

            end += HexLength + 2;
        }

        return new Entry(start, length, start + end);
    }

    /// <summary>A reference in the file.</summary>
    /// <param name="Start">The offset of its line.</param>
    /// <param name="NameLength">The length of its name.</param>
    /// <param name="End">The offset of the next reference.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Entry(int Start, int NameLength, int End);
}
