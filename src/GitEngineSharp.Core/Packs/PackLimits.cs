namespace GitEngineSharp.Packs;

/// <summary>
/// What a pack may cost, since a few kilobytes can describe terabytes of objects. An object stored as it is and only
/// checked is read as a stream: <see cref="MaxContentLength"/> does not concern it.
/// </summary>
/// <param name="MaxContentLength">The largest content that is held in memory: a base, a delta or a rebuilt object.</param>
/// <param name="MaxHeldLength">The total of the contents that are held in memory at the same time.</param>
/// <param name="MaxTotalLength">The total size of all the objects once rebuilt.</param>
internal sealed record PackLimits(long MaxContentLength, long MaxHeldLength, long MaxTotalLength)
{
    /// <summary>The largest depth that Git itself can write. The time to read an object grows with it.</summary>
    public const int MaxDepth = 4095;

    /// <summary>Only what .NET can do: an array of 2 GB, several of them, and any total.</summary>
    public static PackLimits Default { get; } = new(Array.MaxLength, 16L * 1024 * 1024 * 1024, long.MaxValue);
}
