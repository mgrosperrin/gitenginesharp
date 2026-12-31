namespace GitEngineSharp.References;

/// <summary>What a reference contains: an ID, or the name of another reference.</summary>
internal readonly record struct ReferenceValue(ObjectId? Id, GitPath? Target)
{
    /// <summary>The number of symbolic references that Git follows.</summary>
    public const int MaxDepth = 5;

    public static ReferenceValue To(ObjectId id) => new(id, null);

    public static ReferenceValue To(GitPath target) => new(null, target);

    /// <summary>Follows symbolic references up to an ID.</summary>
    /// <param name="read">Gives the content of a reference, or null if it does not exist.</param>
    /// <returns>The ID, or null if the last reference does not exist.</returns>
    /// <exception cref="GitInvalidDataException">There are too many symbolic references, probably because they form a loop.</exception>
    public ObjectId? Resolve(Func<GitPath, ReferenceValue?> read)
    {
        var current = this;
        for (var i = 0; current.Target is { } target; i++)
        {
            if (i == MaxDepth)
            {
                throw new GitInvalidDataException("Symbolic references form a chain that is too long.");
            }

            if (read(target) is not { } next)
            {
                return null;
            }

            current = next;
        }

        return current.Id;
    }
}
