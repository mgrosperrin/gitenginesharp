namespace GitEngineSharp.Protocol;

/// <summary>A round of a fetch. Each round contains everything, since servers keep nothing between two of them.</summary>
internal sealed record FetchRequest
{
    /// <summary>The objects that are requested, with all that they need.</summary>
    public required IReadOnlyCollection<ObjectId> Wants { get; init; }

    /// <summary>Commits that the receiver already has, with all their history unless they are in <see cref="Shallow"/>.</summary>
    public IReadOnlyCollection<ObjectId> Haves { get; init; } = [];

    /// <summary>The commits whose parents the receiver does not have.</summary>
    public IReadOnlyCollection<ObjectId> Shallow { get; init; } = [];

    /// <summary>How many commits to receive from each one that is wanted, or null for all.</summary>
    public int? Depth { get; init; }

    /// <summary>The date of the oldest commits to receive.</summary>
    public DateTimeOffset? Since { get; init; }

    /// <summary>References of the server whose history must not be received.</summary>
    public IReadOnlyCollection<GitPath> Excluded { get; init; } = [];

    /// <summary>Whether to receive the annotated tags of the objects that are sent.</summary>
    public bool IncludesTags { get; init; }

    /// <summary>Whether the pack must be sent now. Otherwise, the server first says which commits are common.</summary>
    public bool IsDone { get; init; }

    public bool ChangesDepth => Depth is not null || Since is not null || Excluded.Count > 0;

    /// <summary>The arguments that both versions of the protocol write in the same way.</summary>
    public IEnumerable<string> GetShallowArguments()
    {
        foreach (var id in Shallow)
        {
            yield return $"shallow {id}";
        }

        if (Depth is { } depth)
        {
            yield return $"deepen {depth}";
        }

        if (Since is { } since)
        {
            yield return $"deepen-since {since.ToUnixTimeSeconds()}";
        }

        foreach (var name in Excluded)
        {
            yield return $"deepen-not {name}";
        }
    }

    /// <exception cref="ArgumentException">The request makes no sense, or uses another hash algorithm than the server.</exception>
    public void Validate(GitHashAlgorithm algorithm)
    {
        if (Wants.Count == 0 || Depth <= 0 || (Depth is not null && (Since is not null || Excluded.Count > 0)))
        {
            throw new ArgumentException("The request is empty or its depth is invalid.");
        }

        if (Wants.Concat(Haves).Concat(Shallow).Any(id => id.IsNull || id.Algorithm != algorithm))
        {
            throw new ArgumentException("An ID is null or does not use the hash algorithm of the server.");
        }

        if (Excluded.Any(name => !References.ReferenceNameRules.IsValid(name.Bytes)))
        {
            throw new ArgumentException("The name of an excluded reference is invalid.");
        }
    }
}
