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

    public static ObjectSource FromObject(GitObject value) => new MemorySource(value);

    public static ObjectSource FromStream(ObjectId id, long length, Func<CancellationToken, ValueTask<Stream>> open) =>
        new StreamSource(id, length, open);

    private sealed class MemorySource(GitObject value) : ObjectSource(value.Id, value.Type, value.Content.Length)
    {
        public override ReadOnlyMemory<byte>? Memory => value.Content;

        public override ValueTask<Stream> OpenAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class StreamSource(ObjectId id, long length, Func<CancellationToken, ValueTask<Stream>> open)
        : ObjectSource(id, GitObjectType.Blob, length)
    {
        public override ValueTask<Stream> OpenAsync(CancellationToken cancellationToken) => open(cancellationToken);
    }
}
