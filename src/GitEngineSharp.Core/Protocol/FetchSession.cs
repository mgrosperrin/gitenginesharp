using System.Buffers;
using System.Globalization;
using System.IO.Pipelines;

namespace GitEngineSharp.Protocol;

/// <summary>
/// A dialog with "git upload-pack": lists references, then receives objects. The protocol v2 is requested, and the
/// original one is used if the server does not know it.
/// </summary>
internal abstract class FetchSession(IGitConnection connection, ServerCapabilities capabilities, GitHashAlgorithm algorithm)
{
    protected const string Agent = "GitEngineSharp";

    private const int VersionPacketLength = 4 + 9;

    public GitHashAlgorithm Algorithm { get; } = algorithm;

    /// <summary>What the server says for humans.</summary>
    public ServerMessages Messages { get; } = new();

    /// <summary>
    /// Whether the server can tell which commits are common. Otherwise, <see cref="FetchRequest.Haves"/> must be empty, and all
    /// the history is received.
    /// </summary>
    public abstract bool CanNegotiate { get; }

    /// <summary>Whether the history can be limited to some depth. If the request does so, the server must be able to.</summary>
    public abstract bool CanLimitDepth { get; }

    protected IGitConnection Connection { get; } = connection;

    protected ServerCapabilities Capabilities { get; } = capabilities;

    /// <summary>Reads what the server announces. The connection remains the property of the caller.</summary>
    /// <exception cref="GitInvalidDataException">The advertisement is malformed.</exception>
    public static async ValueTask<FetchSession> OpenAsync(IGitConnection connection, CancellationToken cancellationToken)
    {
        var input = new PacketReader(connection.Advertisement);
        if (await IsVersion2Async(connection.Advertisement, cancellationToken).ConfigureAwait(false))
        {
            await input.ReadAsync(cancellationToken).ConfigureAwait(false);
            return await FetchSessionV2.OpenAsync(connection, input, cancellationToken).ConfigureAwait(false);
        }

        return new FetchSessionV0(connection, await ReferenceAdvertisement.ReadAsync(input, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Whether what follows is the announcement of protocol v2. Nothing is consumed.</summary>
    public static async ValueTask<bool> IsVersion2Async(PipeReader input, CancellationToken cancellationToken)
    {
        // The packet may be shorter, and nothing may come after it.
        var start = await PeekAsync(input, PacketReader.LengthSize, cancellationToken).ConfigureAwait(false);
        if (!int.TryParse(start, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var length) || length < VersionPacketLength)
        {
            return false;
        }

        start = await PeekAsync(input, VersionPacketLength, cancellationToken).ConfigureAwait(false);
        return start.Length == VersionPacketLength && start.AsSpan(PacketReader.LengthSize).SequenceEqual("version 2"u8);
    }

    /// <summary>Lists the references whose name starts with one of the prefixes.</summary>
    public async ValueTask<IReadOnlyList<RemoteReference>> ListReferencesAsync(
        IReadOnlyCollection<GitPath> prefixes, CancellationToken cancellationToken)
    {
        // Prefixes are only a hint for the server.
        var references = await ListAllAsync(prefixes, cancellationToken).ConfigureAwait(false);
        return [.. references.Where(r => prefixes.Any(p => r.Name.Bytes.StartsWith(p.Bytes)))];
    }

    /// <summary>Makes one round.</summary>
    /// <exception cref="ArgumentException">The request is invalid.</exception>
    /// <exception cref="GitException">The server refuses the request, cannot satisfy it or gives a malformed answer.</exception>
    public ValueTask<FetchResponse> FetchAsync(FetchRequest request, CancellationToken cancellationToken)
    {
        request.Validate(Algorithm);
        if (request.Haves.Count > 0 && !CanNegotiate)
        {
            throw new InvalidOperationException("The server cannot negotiate.");
        }

        return !CanLimitDepth && (request.ChangesDepth || request.Shallow.Count > 0)
            ? throw new GitException("The server does not support a truncated history. Nothing was requested.")
            : FetchCoreAsync(request, cancellationToken);
    }

    protected abstract ValueTask<IReadOnlyList<RemoteReference>> ListAllAsync(
        IReadOnlyCollection<GitPath> prefixes, CancellationToken cancellationToken);

    protected abstract ValueTask<FetchResponse> FetchCoreAsync(FetchRequest request, CancellationToken cancellationToken);

    protected PipeReader ReadPack(PacketReader input) => PipeReader.Create(new SideBandStream(input, Messages));

    private static async ValueTask<byte[]> PeekAsync(PipeReader input, int length, CancellationToken cancellationToken)
    {
        var result = await input.ReadAtLeastAsync(length, cancellationToken).ConfigureAwait(false);
        var start = result.Buffer.Slice(0, Math.Min(length, result.Buffer.Length)).ToArray();

        // Not marked as examined: the next read must not wait for more.
        input.AdvanceTo(result.Buffer.Start);
        return start;
    }
}
