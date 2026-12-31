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

    /// <summary>Reads a reference, without following it if it is symbolic.</summary>
    /// <returns>The content, or null if the reference does not exist.</returns>
    /// <exception cref="GitException">The reference is invalid.</exception>
    ReferenceValue? Read(GitPath name);

    /// <summary>Says why a reference with a valid name cannot be stored whatever the others are, or returns null.</summary>
    string? GetObstacle(GitPath name);

    /// <summary>Changes references. Everything is checked before the first one is changed.</summary>
    /// <param name="updates">The changes.</param>
    /// <param name="beforeCommit">What to do once nothing prevents the changes any more. If it fails, nothing is changed.</param>
    /// <param name="cancellationToken">Cancels the operation, before the first change.</param>
    /// <exception cref="ReferenceChangedException">A reference does not contain what was expected. Nothing was changed.</exception>
    /// <exception cref="GitException">The changes are impossible. Nothing was changed.</exception>
    void Update(IReadOnlyCollection<ReferenceUpdate> updates, Action? beforeCommit, CancellationToken cancellationToken);
}
