namespace GitEngineSharp.Objects;

/// <summary>The serialized form of a tree: "mode SP name NUL id" for each entry, with the ID in raw bytes.</summary>
internal static class TreeFormat
{
    private const int TypeMask = 0xF000;
    private const int RegularFile = 0x8000;
    private const int OwnerExecutable = 0x40;

    /// <summary>Git's order: by bytes, as if the name of a directory ended with "/".</summary>
    public static int CompareEntries(GitTreeEntry left, GitTreeEntry right)
    {
        var leftName = left.Name.Bytes;
        var rightName = right.Name.Bytes;
        var common = Math.Min(leftName.Length, rightName.Length);
        var result = leftName[..common].SequenceCompareTo(rightName[..common]);
        return result != 0 ? result : GetByte(left, leftName, common) - GetByte(right, rightName, common);
    }

    public static byte[] Write(ReadOnlySpan<GitTreeEntry> entries)
    {
        var length = 0;
        foreach (var entry in entries)
        {
            length = checked(length + GetMode(entry.Mode).Length + 1 + entry.Name.Bytes.Length + 1 + entry.Id.ByteLength);
        }

        var content = new byte[length];
        var rest = content.AsSpan();
        foreach (var entry in entries)
        {
            var mode = GetMode(entry.Mode);
            mode.CopyTo(rest);
            rest[mode.Length] = (byte)' ';
            rest = rest[(mode.Length + 1)..];
            entry.Name.Bytes.CopyTo(rest);
            rest[entry.Name.Bytes.Length] = 0;
            rest = rest[(entry.Name.Bytes.Length + 1)..];
            entry.Id.CopyTo(rest);
            rest = rest[entry.Id.ByteLength..];
        }

        return content;
    }

    public static GitTreeEntry[] Read(ReadOnlyMemory<byte> content, GitHashAlgorithm algorithm)
    {
        var idLength = ObjectId.GetByteLength(algorithm);
        var entries = new List<GitTreeEntry>();
        while (!content.IsEmpty)
        {
            var span = content.Span;
            var modeLength = span.IndexOf((byte)' ');
            if (modeLength <= 0 || !TryReadMode(span[..modeLength], out var mode))
            {
                throw new GitInvalidDataException("A tree entry has an invalid mode.");
            }

            content = content[(modeLength + 1)..];
            span = content.Span;
            var nameLength = span.IndexOf((byte)0);
            if (nameLength <= 0)
            {
                throw new GitInvalidDataException("A tree entry has no name.");
            }

            var name = new GitPath(content[..nameLength]);
            content = content[(nameLength + 1)..];
            if (content.Length < idLength)
            {
                throw new GitInvalidDataException("A tree entry is truncated.");
            }

            entries.Add(new GitTreeEntry(name, mode, new ObjectId(content.Span[..idLength])));
            content = content[idLength..];
        }

        return [.. entries];
    }

    private static int GetByte(GitTreeEntry entry, ReadOnlySpan<byte> name, int index)
    {
        if (index < name.Length)
        {
            return name[index];
        }

        return entry.Mode == GitFileMode.Directory ? '/' : 0;
    }

    private static ReadOnlySpan<byte> GetMode(GitFileMode mode) => mode switch
    {
        GitFileMode.Directory => "40000"u8,
        GitFileMode.File => "100644"u8,
        GitFileMode.Executable => "100755"u8,
        GitFileMode.SymbolicLink => "120000"u8,
        GitFileMode.Submodule => "160000"u8,
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    /// <summary>Reads an octal mode and reduces it, as Git does, to one of the modes it still writes.</summary>
    private static bool TryReadMode(ReadOnlySpan<byte> text, out GitFileMode mode)
    {
        mode = GitFileMode.None;
        var value = 0;
        foreach (var digit in text)
        {
            if (digit is < (byte)'0' or > (byte)'7' || value > 0xFFFF)
            {
                return false;
            }

            value = (value << 3) | (digit - '0');
        }

        mode = (value & TypeMask) switch
        {
            RegularFile => (value & OwnerExecutable) != 0 ? GitFileMode.Executable : GitFileMode.File,
            (int)GitFileMode.Directory => GitFileMode.Directory,
            (int)GitFileMode.SymbolicLink => GitFileMode.SymbolicLink,
            _ => GitFileMode.Submodule,
        };
        return true;
    }
}
