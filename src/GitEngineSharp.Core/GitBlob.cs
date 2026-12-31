namespace GitEngineSharp;

/// <summary>The content of a file.</summary>
public sealed class GitBlob : GitObject
{
    private GitBlob(ReadOnlyMemory<byte> content, GitHashAlgorithm algorithm)
        : base(GitObjectType.Blob, content, algorithm)
    {
    }

    /// <summary>Creates a blob.</summary>
    /// <param name="content">The content of the file. It must not change afterwards.</param>
    /// <param name="algorithm">The hash algorithm of the repository.</param>
    /// <returns>The blob.</returns>
    /// <exception cref="GitHashCollisionException">The content is part of a SHA-1 collision attack.</exception>
    public static GitBlob Create(ReadOnlyMemory<byte> content, GitHashAlgorithm algorithm = GitHashAlgorithm.Sha1) =>
        new(content, algorithm);
}
