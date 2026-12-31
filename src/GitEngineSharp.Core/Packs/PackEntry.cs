namespace GitEngineSharp.Packs;

/// <summary>An object of a pack: what a pack index stores.</summary>
/// <param name="Id">The ID of the object.</param>
/// <param name="Offset">Where it starts in the pack.</param>
/// <param name="Crc">The CRC-32 of its bytes in the pack.</param>
internal readonly record struct PackEntry(ObjectId Id, long Offset, uint Crc);

/// <summary>An object rebuilt from a pack.</summary>
internal readonly record struct PackObject(GitObjectType Type, ReadOnlyMemory<byte> Content);
