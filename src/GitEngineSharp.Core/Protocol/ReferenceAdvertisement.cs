namespace GitEngineSharp.Protocol;

/// <summary>The references and capabilities that a server announces when a connection opens (protocol v0 and v1).</summary>
internal sealed class ReferenceAdvertisement
{
    /// <summary>Millions of references. Beyond it, the server is considered hostile.</summary>
    private const long DefaultMaxLength = 512L * 1024 * 1024;

    // A line used when there is no reference, to carry the capabilities.
    private static readonly GitPath NoReference = new("capabilities^{}");

    // Objects that the server borrows from another repository: they are not references.
    private static readonly GitPath Borrowed = new(".have");

    private ReferenceAdvertisement(
        GitHashAlgorithm algorithm, ServerCapabilities capabilities, IReadOnlyDictionary<GitPath, ObjectId> references)
    {
        Algorithm = algorithm;
        Capabilities = capabilities;
        References = references;
    }

    public GitHashAlgorithm Algorithm { get; }

    public ServerCapabilities Capabilities { get; }

    /// <summary>The ID of each reference. Names come from the server and are not validated.</summary>
    public IReadOnlyDictionary<GitPath, ObjectId> References { get; }

    /// <exception cref="GitInvalidDataException">The advertisement is malformed, truncated or too long.</exception>
    /// <exception cref="GitServerException">The server refused the connection.</exception>
    public static async ValueTask<ReferenceAdvertisement> ReadAsync(
        PacketReader input, CancellationToken cancellationToken, long maxLength = DefaultMaxLength)
    {
        var references = new Dictionary<GitPath, ObjectId>();
        GitHashAlgorithm? algorithm = null;
        var capabilities = ServerCapabilities.None;
        var length = 0L;
        for (var isFirst = true; ; isFirst = false)
        {
            var packet = await input.ReadAsync(cancellationToken).ConfigureAwait(false);
            if (packet.Type == PacketType.Flush)
            {
                // Without any line, SHA-1 is the only algorithm that such a server can know.
                return new ReferenceAdvertisement(algorithm ?? GitHashAlgorithm.Sha1, capabilities, references);
            }

            if (packet.Type != PacketType.Data)
            {
                throw new GitInvalidDataException("The connection ended before the end of the list of references.");
            }

            length += packet.Data.Length;
            if (length > maxLength)
            {
                throw new GitInvalidDataException("The server announces too many references.");
            }

            if (isFirst && packet.Line.SequenceEqual("version 1"u8))
            {
                continue;
            }

            var line = packet.Line;
            if (algorithm is null)
            {
                // Only the first reference carries the capabilities.
                var end = line.IndexOf((byte)0);
                if (end >= 0)
                {
                    capabilities = ServerCapabilities.Parse(line[(end + 1)..]);
                    line = line[..end];
                }

                algorithm = GetAlgorithm(capabilities);
            }

            if (!line.StartsWith("shallow "u8))
            {
                AddReference(references, line, algorithm.Value);
            }
        }
    }

    private static GitHashAlgorithm GetAlgorithm(ServerCapabilities capabilities) => capabilities.GetValue("object-format") switch
    {
        null or "sha1" => GitHashAlgorithm.Sha1,
        "sha256" => GitHashAlgorithm.Sha256,
        _ => throw new GitInvalidDataException("The server uses an unknown hash algorithm."),
    };

    private static void AddReference(Dictionary<GitPath, ObjectId> references, ReadOnlySpan<byte> line, GitHashAlgorithm algorithm)
    {
        var separator = ObjectId.GetByteLength(algorithm) * 2;
        if (line.Length <= separator + 1
            || line[separator] != ' '
            || !ObjectId.TryParse(line[..separator], out var id)
            || line[(separator + 1)..].ContainsAny((byte)0, (byte)'\n'))
        {
            throw new GitInvalidDataException("The server sent a malformed reference.");
        }

        var name = new GitPath(line[(separator + 1)..].ToArray());
        if (name == NoReference || name == Borrowed)
        {
            return;
        }

        if (id.IsNull || !references.TryAdd(name, id))
        {
            throw new GitInvalidDataException("The server sent a reference twice or without an ID.");
        }
    }
}
