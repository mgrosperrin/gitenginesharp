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
        GitHashAlgorithm algorithm,
        ServerCapabilities capabilities,
        IReadOnlyDictionary<GitPath, ObjectId> references,
        IReadOnlyList<ObjectId> shallow)
    {
        Algorithm = algorithm;
        Capabilities = capabilities;
        References = references;
        Shallow = shallow;
    }

    public GitHashAlgorithm Algorithm { get; }

    public ServerCapabilities Capabilities { get; }

    /// <summary>The ID of each reference. Names come from the server and are not validated.</summary>
    public IReadOnlyDictionary<GitPath, ObjectId> References { get; }

    /// <summary>The commits whose parents the server itself does not have, if its history is truncated.</summary>
    public IReadOnlyList<ObjectId> Shallow { get; }

    /// <exception cref="GitInvalidDataException">The advertisement is malformed, truncated or too long.</exception>
    /// <exception cref="GitServerException">The server refused the connection.</exception>
    public static async ValueTask<ReferenceAdvertisement> ReadAsync(
        PacketReader input, CancellationToken cancellationToken, long maxLength = DefaultMaxLength)
    {
        var references = new Dictionary<GitPath, ObjectId>();
        var shallow = new List<ObjectId>();
        GitHashAlgorithm? algorithm = null;
        var capabilities = ServerCapabilities.None;
        var length = 0L;
        for (var isFirst = true; ; isFirst = false)
        {
            var packet = await input.ReadAsync(cancellationToken).ConfigureAwait(false);
            if (packet.Type == PacketType.Flush)
            {
                // Without any line, SHA-1 is the only algorithm that such a server can know.
                return new ReferenceAdvertisement(algorithm ?? GitHashAlgorithm.Sha1, capabilities, references, shallow);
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

                algorithm = capabilities.GetHashAlgorithm();
            }

            if (!line.StartsWith("shallow "u8))
            {
                AddReference(references, line, algorithm.Value);
            }
            else if (ObjectId.TryParse(line["shallow ".Length..], out var id) && id.Algorithm == algorithm)
            {
                shallow.Add(id);
            }
            else
            {
                throw new GitInvalidDataException("The server sent a malformed reference.");
            }
        }
    }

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
