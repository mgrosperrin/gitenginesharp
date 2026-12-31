namespace GitEngineSharp.Packs;

/// <summary>
/// What a pack may cost, since a few kilobytes can describe terabytes of objects. An object stored as it is and only
/// checked is read as a stream: <see cref="MaxContentLength"/> does not concern it.
/// </summary>
/// <param name="MaxContentLength">The largest content that is held in memory: a base, a delta or a rebuilt object.</param>
/// <param name="MaxHeldLength">
/// The total of the contents that are kept because they will be used again. Beyond it, some are dropped, then rebuilt when needed.
/// </param>
/// <param name="MaxTotalLength">The total size of all that is rebuilt, which also bounds the time.</param>
/// <param name="MaxPackLength">The size of the pack that is received, before the bases that it lacks are added.</param>
internal sealed record PackLimits(long MaxContentLength, long MaxHeldLength, long MaxTotalLength, long MaxPackLength = long.MaxValue)
{
    /// <summary>The largest depth that Git itself can write. The time to read an object grows with it.</summary>
    public const int MaxDepth = 4095;

    /// <summary>
    /// Enough for any usual repository, on any usual machine. By default, Git makes no delta for files over 512 MB.
    /// </summary>
    public static PackLimits Default { get; } = new(1024 * 1024 * 1024, 1024 * 1024 * 1024, long.MaxValue);
}
