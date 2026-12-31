namespace GitEngineSharp.Objects;

/// <summary>An object to write: its ID is known, and its content can be read as many times as needed.</summary>
internal abstract class ObjectSource(ObjectId id, GitObjectType type, long length)
{
    public ObjectId Id { get; } = id;

    public GitObjectType Type { get; } = type;

    /// <summary>The size of the content, in bytes.</summary>
    public long Length { get; } = length;

    /// <summary>The content if it is in memory. Otherwise, it must be read with <see cref="OpenAsync"/>.</summary>
    public virtual ReadOnlyMemory<byte>? Memory => null;

    /// <summary>Opens the content from its beginning.</summary>
    public abstract ValueTask<Stream> OpenAsync(CancellationToken cancellationToken);

    public static ObjectSource FromObject(GitObject value) => new MemorySource(value.Id, value.Type, value.Content);

    public static ObjectSource FromContent(ObjectId id, GitObjectType type, ReadOnlyMemory<byte> content) => new MemorySource(id, type, content);

    public static ObjectSource FromStream(ObjectId id, long length, Func<CancellationToken, ValueTask<Stream>> open) =>
        new StreamSource(id, length, open);

    private sealed class MemorySource(ObjectId id, GitObjectType type, ReadOnlyMemory<byte> content) : ObjectSource(id, type, content.Length)
    {
        public override ReadOnlyMemory<byte>? Memory => content;

        public override ValueTask<Stream> OpenAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class StreamSource(ObjectId id, long length, Func<CancellationToken, ValueTask<Stream>> open)
        : ObjectSource(id, GitObjectType.Blob, length)
    {
        public override ValueTask<Stream> OpenAsync(CancellationToken cancellationToken) => open(cancellationToken);
    }
}
