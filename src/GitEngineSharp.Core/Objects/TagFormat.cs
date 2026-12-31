using System.Buffers;
using System.Text;

namespace GitEngineSharp.Objects;

internal sealed record TagFields(
    ObjectId TargetId,
    GitObjectType TargetType,
    string Name,
    GitIdentity? Tagger,
    string Message,
    GitObjectHeader[] AdditionalHeaders);

/// <summary>The serialized form of an annotated tag: headers, an empty line, then the message.</summary>
internal static class TagFormat
{
    public static byte[] Write(TagFields fields)
    {
        var writer = new ArrayBufferWriter<byte>(512);
        HeaderFormat.WriteId(writer, "object "u8, fields.TargetId);
        writer.Write("type "u8);
        writer.Write(ObjectHeader.GetName(fields.TargetType));
        writer.Write("\ntag "u8);
        GitText.StrictUtf8.GetBytes(fields.Name, writer);
        writer.Write("\ntagger "u8);
        IdentityFormat.Write(writer, fields.Tagger!);
        writer.Write("\n\n"u8);
        GitText.StrictUtf8.GetBytes(fields.Message, writer);
        return writer.WrittenSpan.ToArray();
    }

    public static TagFields Read(ReadOnlySpan<byte> content, GitHashAlgorithm algorithm)
    {
        var (id, type) = ReadTarget(content, algorithm);
        var (headers, message) = HeaderFormat.Split(content);
        var encoding = HeaderFormat.FindEncoding(headers);
        string? tag = null;
        GitIdentity? tagger = null;
        var additional = new List<GitObjectHeader>();
        for (var i = 0; !headers.IsEmpty; i++)
        {
            var (name, value) = HeaderFormat.ReadHeader(ref headers);
            if (i < 2)
            {
                // The target, which was already read.
                continue;
            }

            if (tag is null && name.SequenceEqual("tag"u8))
            {
                tag = GitText.Decode(value, encoding);
            }
            else if (tagger is null && name.SequenceEqual("tagger"u8))
            {
                tagger = IdentityFormat.Read(value, encoding);
            }
            else
            {
                additional.Add(new GitObjectHeader(GitText.Decode(name, encoding), GitText.Decode(value, encoding)));
            }
        }

        return new TagFields(
            id,
            type,
            tag ?? throw new GitInvalidDataException("The tag has no name."),
            tagger,
            GitText.Decode(message, encoding),
            [.. additional]);
    }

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
            foreach (var value in (ReadOnlySpan<GitObjectType>)[GitObjectType.Commit, GitObjectType.Tree, GitObjectType.Blob, GitObjectType.Tag])
            {
                if (type.SequenceEqual(ObjectHeader.GetName(value)))
                {
                    return (id, value);
                }
            }
        }

        throw new GitInvalidDataException("The tag does not designate a valid object.");
    }
}
