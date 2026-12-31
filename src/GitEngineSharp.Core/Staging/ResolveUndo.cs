using System.Buffers;
using System.Text;

namespace GitEngineSharp.Staging;

/// <summary>
/// The conflicts that were resolved, so that the user can start again: the "REUC" extension. For each path, it contains the entries of the
/// stages 1 to 3.
/// </summary>
internal sealed class ResolveUndo
{
    private const int StageCount = 3;

    private readonly SortedDictionary<GitPath, IndexEntry?[]> _conflicts = [];

    public IEnumerable<GitPath> Paths => _conflicts.Keys;

    /// <summary>Reads the extension.</summary>
    /// <exception cref="GitInvalidDataException">The data are invalid.</exception>
    public static ResolveUndo Read(ReadOnlyMemory<byte> data, GitHashAlgorithm algorithm)
    {
        var result = new ResolveUndo();
        var idLength = ObjectId.GetByteLength(algorithm);
        Span<GitFileMode> modes = stackalloc GitFileMode[StageCount];
        while (!data.IsEmpty)
        {
            var path = new GitPath(ReadText(ref data));
            foreach (ref var mode in modes)
            {
                mode = ReadMode(ReadText(ref data).Span);
            }

            var stages = new IndexEntry?[StageCount];
            for (var i = 0; i < StageCount; i++)
            {
                if (modes[i] == GitFileMode.None)
                {
                    continue;
                }

                if (data.Length < idLength || !IndexEntryRules.IsAllowedMode(modes[i]) || !IndexEntryRules.IsAllowedPath(path, modes[i]))
                {
                    throw CreateInvalid();
                }

                stages[i] = new IndexEntry(path, modes[i], new ObjectId(data.Span[..idLength])) { Stage = i + 1 };
                data = data[idLength..];
            }

            if (!result._conflicts.TryAdd(path, stages))
            {
                throw CreateInvalid();
            }
        }

        return result;
    }

    /// <summary>Gives the entries that a path had during its conflict. There are none if it was not in conflict.</summary>
    public IEnumerable<IndexEntry> GetEntries(GitPath path) => _conflicts.TryGetValue(path, out var stages) ? stages.OfType<IndexEntry>() : [];

    /// <summary>Records an entry of a conflict, before it is removed from the index.</summary>
    public void Record(IndexEntry entry)
    {
        if (!_conflicts.TryGetValue(entry.Path, out var stages))
        {
            stages = new IndexEntry?[StageCount];
            _conflicts.Add(entry.Path, stages);
        }

        stages[entry.Stage - 1] = entry;
    }

    /// <summary>Writes the extension.</summary>
    public void Write(ArrayBufferWriter<byte> output)
    {
        foreach (var (path, stages) in _conflicts)
        {
            output.Write(path.Bytes);
            output.Write("\0"u8);
            foreach (var entry in stages)
            {
                output.Write(Encoding.ASCII.GetBytes(Convert.ToString((int)(entry?.Mode ?? GitFileMode.None), 8)));
                output.Write("\0"u8);
            }

            foreach (var entry in stages.OfType<IndexEntry>())
            {
                entry.Id.CopyTo(output.GetSpan(entry.Id.ByteLength));
                output.Advance(entry.Id.ByteLength);
            }
        }
    }

    private static ReadOnlyMemory<byte> ReadText(ref ReadOnlyMemory<byte> data)
    {
        var length = data.Span.IndexOf((byte)0);
        if (length <= 0)
        {
            throw CreateInvalid();
        }

        var text = data[..length];
        data = data[(length + 1)..];
        return text;
    }

    private static GitFileMode ReadMode(ReadOnlySpan<byte> text)
    {
        const int MaxLength = 6;
        var value = 0;
        foreach (var digit in text.Length <= MaxLength ? text : throw CreateInvalid())
        {
            value = digit is >= (byte)'0' and <= (byte)'7' ? (value << 3) | (digit - '0') : throw CreateInvalid();
        }

        return (GitFileMode)value;
    }

    private static GitInvalidDataException CreateInvalid() => new("The index contains invalid information about the resolved conflicts.");
}
