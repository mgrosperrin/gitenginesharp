namespace GitEngineSharp.Staging;

/// <summary>The flags of an entry in the file. The second half only exists if <see cref="Extended"/> is set.</summary>
[Flags]
internal enum IndexFlags : uint
{
    None = 0,

    /// <summary>The size of the path, or this value itself if the path is longer.</summary>
    LengthMask = 0xFFF,

    StageMask = 0x3000,
    Extended = 0x4000,
    AssumeValid = 0x8000,
    IntentToAdd = 0x2000_0000,
    SkipWorkTree = 0x4000_0000,
}
