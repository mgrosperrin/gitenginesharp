namespace GitEngineSharp.Packs;

/// <summary>An object of a pack: what a pack index stores.</summary>
/// <param name="Id">The ID of the object.</param>
/// <param name="Offset">Where it starts in the pack.</param>
/// <param name="Crc">The CRC-32 of its bytes in the pack.</param>
/// <param name="Type">The type of the object, even if it is stored as a delta.</param>
/// <param name="Rank">
/// The order in which the objects were rebuilt: that of a delta is always after that of its base. If a pack has several copies of
/// an object, using the one with the lowest rank guarantees that no chain of deltas is a cycle.
/// </param>
internal readonly record struct PackEntry(ObjectId Id, long Offset, uint Crc, GitObjectType Type, int Rank);

/// <summary>An object rebuilt from a pack.</summary>
internal readonly record struct PackObject(GitObjectType Type, ReadOnlyMemory<byte> Content);
