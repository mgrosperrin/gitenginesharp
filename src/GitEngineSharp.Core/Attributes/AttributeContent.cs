namespace GitEngineSharp.Attributes;

/// <summary>The content of an attributes file.</summary>
/// <param name="Bytes">The content.</param>
/// <param name="IsObject">
/// Whether it comes from the index or a tree, not from a file. Git then does not skip a byte order mark, and stops at the first null byte.
/// </param>
internal readonly record struct AttributeContent(ReadOnlyMemory<byte> Bytes, bool IsObject);
