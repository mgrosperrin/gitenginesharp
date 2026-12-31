namespace GitEngineSharp.Objects;

/// <summary>The serialized form of an annotated tag: headers, an empty line, then the message.</summary>
internal static class TagFormat
{
    /// <summary>Reads what the tag designates, from the first two headers.</summary>
    public static (ObjectId Id, GitObjectType Type) ReadTarget(ReadOnlySpan<byte> content, GitHashAlgorithm algorithm)
    {
        var start = "object ".Length;
        var end = start + (ObjectId.GetByteLength(algorithm) * 2);
        if (content.Length > end
            && content.StartsWith("object "u8)
            && ObjectId.TryParse(content[start..end], out var id)
            && content[end..].StartsWith("\ntype "u8))
        {
            var type = content[(end + "\ntype ".Length)..];
            var length = type.IndexOf((byte)'\n');
            type = length < 0 ? type : type[..length];
            var value = type.SequenceEqual("commit"u8) ? GitObjectType.Commit
                : type.SequenceEqual("tree"u8) ? GitObjectType.Tree
                : type.SequenceEqual("blob"u8) ? GitObjectType.Blob
                : type.SequenceEqual("tag"u8) ? GitObjectType.Tag
                : GitObjectType.None;
            if (value != GitObjectType.None)
            {
                return (id, value);
            }
        }

        throw new GitInvalidDataException("The tag does not designate a valid object.");
    }
}
