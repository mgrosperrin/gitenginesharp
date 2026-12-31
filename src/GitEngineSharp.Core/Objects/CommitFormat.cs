using System.Buffers;
using System.Text;

namespace GitEngineSharp.Objects;

internal sealed record CommitFields(
    ObjectId TreeId,
    ObjectId[] ParentIds,
    GitIdentity Author,
    GitIdentity Committer,
    string Message,
    GitObjectHeader[] AdditionalHeaders);

/// <summary>The serialized form of a commit: headers, an empty line, then the message.</summary>
internal static class CommitFormat
{
    public static byte[] Write(CommitFields fields)
    {
        var writer = new ArrayBufferWriter<byte>(512);
        HeaderFormat.WriteId(writer, "tree "u8, fields.TreeId);
        foreach (var parent in fields.ParentIds)
        {
            HeaderFormat.WriteId(writer, "parent "u8, parent);
        }

        writer.Write("author "u8);
        IdentityFormat.Write(writer, fields.Author);
        writer.Write("\ncommitter "u8);
        IdentityFormat.Write(writer, fields.Committer);
        writer.Write("\n\n"u8);
        GitText.StrictUtf8.GetBytes(fields.Message, writer);
        return writer.WrittenSpan.ToArray();
    }

    /// <summary>Reads only what links a commit to others, without decoding its texts.</summary>
    public static (ObjectId TreeId, ObjectId[] ParentIds, long Date) ReadLinks(ReadOnlySpan<byte> content, GitHashAlgorithm algorithm)
    {
        var (headers, _) = HeaderFormat.Split(content);
        var (tree, parents) = ReadLinks(ref headers, algorithm);
        while (!headers.IsEmpty)
        {
            var (name, value) = HeaderFormat.ReadHeader(ref headers);
            if (name.SequenceEqual("committer"u8))
            {
                return (tree, parents, IdentityFormat.Read(value, null).UnixTimeSeconds);
            }
        }

        return (tree, parents, 0);
    }

    public static CommitFields Read(ReadOnlySpan<byte> content, GitHashAlgorithm algorithm)
    {
        var (headers, message) = HeaderFormat.Split(content);
        var (tree, parents) = ReadLinks(ref headers, algorithm);

        // The encoding applies to the whole commit, including the headers that come before it.
        var encoding = HeaderFormat.FindEncoding(headers);
        GitIdentity? author = null;
        GitIdentity? committer = null;
        var additional = new List<GitObjectHeader>();
        while (!headers.IsEmpty)
        {
            var (name, value) = HeaderFormat.ReadHeader(ref headers);
            if (author is null && name.SequenceEqual("author"u8))
            {
                author = IdentityFormat.Read(value, encoding);
            }
            else if (committer is null && name.SequenceEqual("committer"u8))
            {
                committer = IdentityFormat.Read(value, encoding);
            }
            else
            {
                additional.Add(new GitObjectHeader(GitText.Decode(name, encoding), GitText.Decode(value, encoding)));
            }
        }

        return new CommitFields(
            tree, parents, author ?? GitIdentity.Empty, committer ?? GitIdentity.Empty, GitText.Decode(message, encoding), [.. additional]);
    }

    private static (ObjectId TreeId, ObjectId[] ParentIds) ReadLinks(ref ReadOnlySpan<byte> headers, GitHashAlgorithm algorithm)
    {
        var tree = HeaderFormat.ReadId(ref headers, "tree "u8, algorithm)
            ?? throw new GitInvalidDataException("The commit has no valid tree.");
        var parents = new List<ObjectId>();
        while (headers.StartsWith("parent "u8))
        {
            parents.Add(HeaderFormat.ReadId(ref headers, "parent "u8, algorithm)
                ?? throw new GitInvalidDataException("The commit has an invalid parent."));
        }

        return (tree, [.. parents]);
    }
}
