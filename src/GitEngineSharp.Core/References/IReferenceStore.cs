namespace GitEngineSharp.References;

/// <summary>The references of a repository, in memory or on the disk. Several threads can read them.</summary>
internal interface IReferenceStore
{
    /// <summary>Finds a reference by its full name, or returns null if it does not exist.</summary>
    /// <exception cref="GitException">The reference is invalid.</exception>
    GitReference? Find(GitPath name);

    /// <summary>Lists "HEAD" and the references that start with "refs/", sorted by name.</summary>
    /// <param name="prefix">The start of the names, or nothing to list all of them.</param>
    /// <exception cref="GitException">A reference is invalid. It is not left out, since what it designates could then be lost.</exception>
    IReadOnlyList<GitReference> List(GitPath prefix);
}
