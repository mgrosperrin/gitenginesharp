using System.Buffers;
using System.Text;
using GitEngineSharp.Objects;

namespace GitEngineSharp.Replaying;

/// <summary>All that the new commit contains, except its tree.</summary>
/// <param name="parentId">Its parent.</param>
/// <param name="message">Its message, where each character stands for one byte.</param>
/// <param name="getAuthor">Gives the author with its date, in the same form.</param>
/// <param name="getCommitter">Gives the committer, with the current date if nothing else sets it.</param>
internal sealed class ReplayedCommit(ObjectId parentId, string message, Func<string> getAuthor, Func<GitIdentity> getCommitter)
{
    /// <summary>Creates the commit.</summary>
    /// <exception cref="ArgumentException">The ID of the tree is null or uses another hash algorithm.</exception>
    /// <exception cref="GitException">The author or the committer is not known.</exception>
    public GitCommit Create(ObjectId treeId)
    {
        if (treeId.IsNull || treeId.Algorithm != parentId.Algorithm)
        {
            throw new ArgumentException("The tree ID is null or uses another hash algorithm.", nameof(treeId));
        }

        var writer = new ArrayBufferWriter<byte>(512);
        HeaderFormat.WriteId(writer, "tree "u8, treeId);
        HeaderFormat.WriteId(writer, "parent "u8, parentId);
        writer.Write("author "u8);
        writer.Write(GitText.RepairUtf8(Encoding.Latin1.GetBytes(getAuthor())));
        writer.Write("\ncommitter "u8);
        IdentityFormat.Write(writer, getCommitter());
        writer.Write("\n\n"u8);
        writer.Write(GitText.RepairUtf8(Encoding.Latin1.GetBytes(message)));
        return GitCommit.Parse(writer.WrittenMemory, treeId.Algorithm);
    }
}
