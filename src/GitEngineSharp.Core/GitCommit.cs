using GitEngineSharp.Objects;

namespace GitEngineSharp;

/// <summary>A version of the files, with its parents, its author and its message.</summary>
public sealed class GitCommit : GitObject
{
    private GitCommit(ReadOnlyMemory<byte> content, CommitFields fields, GitHashAlgorithm algorithm)
        : base(GitObjectType.Commit, content, algorithm)
    {
        TreeId = fields.TreeId;
        ParentIds = Array.AsReadOnly(fields.ParentIds);
        Author = fields.Author;
        Committer = fields.Committer;
        Message = fields.Message;
        AdditionalHeaders = Array.AsReadOnly(fields.AdditionalHeaders);
    }

    /// <summary>The root directory.</summary>
    public ObjectId TreeId { get; }

    /// <summary>The previous commits: none for a first commit, several for a merge.</summary>
    public IReadOnlyList<ObjectId> ParentIds { get; }

    /// <summary>Who wrote the change.</summary>
    public GitIdentity Author { get; }

    /// <summary>Who created the commit.</summary>
    public GitIdentity Committer { get; }

    /// <summary>The message, usually ending with a line feed.</summary>
    public string Message { get; }

    /// <summary>The headers that have no property of their own, in order, such as "gpgsig" or "encoding".</summary>
    public IReadOnlyList<GitObjectHeader> AdditionalHeaders { get; }

    /// <summary>Creates a commit.</summary>
    /// <param name="treeId">The root directory. It sets the hash algorithm.</param>
    /// <param name="parentIds">The previous commits, without duplicates.</param>
    /// <param name="author">Who wrote the change.</param>
    /// <param name="committer">Who creates the commit.</param>
    /// <param name="message">The message. As with Git, a line feed is added at the end if there is none.</param>
    /// <returns>The commit.</returns>
    /// <exception cref="ArgumentException">
    /// An ID is null, repeated or uses another algorithm, the message contains NUL or invalid Unicode,
    /// or an identity read from a malformed object cannot be written.
    /// </exception>
    public static GitCommit Create(
        ObjectId treeId,
        IEnumerable<ObjectId> parentIds,
        GitIdentity author,
        GitIdentity committer,
        string message)
    {
        ArgumentNullException.ThrowIfNull(parentIds);
        ArgumentNullException.ThrowIfNull(author);
        author.ThrowIfNotWritable(nameof(author));
        ArgumentNullException.ThrowIfNull(committer);
        committer.ThrowIfNotWritable(nameof(committer));
        ArgumentNullException.ThrowIfNull(message);
        if (treeId.IsNull)
        {
            throw new ArgumentException("The tree ID is null.", nameof(treeId));
        }

        var parents = parentIds.ToArray();
        if (parents.Any(p => p.IsNull || p.Algorithm != treeId.Algorithm) || parents.Distinct().Count() != parents.Length)
        {
            throw new ArgumentException("A parent ID is null, repeated or uses another hash algorithm.", nameof(parentIds));
        }

        if (message.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException("The message contains NUL.", nameof(message));
        }

        if (message.Length > 0 && !message.EndsWith('\n'))
        {
            message += '\n';
        }

        var fields = new CommitFields(treeId, parents, author, committer, message, []);
        return new GitCommit(CommitFormat.Write(fields), fields, treeId.Algorithm);
    }

    /// <summary>Reads a commit from its serialized content.</summary>
    /// <param name="content">The content of the object. It must not change afterwards.</param>
    /// <param name="algorithm">The hash algorithm of the repository.</param>
    /// <returns>The commit.</returns>
    /// <remarks>
    /// As in Git, a missing or malformed author, committer or date gives an empty value, not an error.
    /// A text that is valid neither in the declared encoding nor in UTF-8 is read as Latin-1, so that no byte is lost.
    /// </remarks>
    /// <exception cref="GitInvalidDataException">The content is not a commit.</exception>
    /// <exception cref="GitHashCollisionException">The content is part of a SHA-1 collision attack.</exception>
    public static GitCommit Parse(ReadOnlyMemory<byte> content, GitHashAlgorithm algorithm = GitHashAlgorithm.Sha1) =>
        new(content, CommitFormat.Read(content.Span, algorithm), algorithm);
}
