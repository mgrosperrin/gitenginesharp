using System.IO.Pipelines;

namespace GitEngineSharp.Protocol;

/// <summary>
/// The original protocol, as it works over HTTP: each request repeats everything. Over a permanent connection such as SSH,
/// the server would remember the previous rounds.
/// </summary>
internal sealed class FetchSessionV0(IGitConnection connection, ReferenceAdvertisement server)
    : FetchSession(connection, server.Capabilities, server.Algorithm)
{
    private static ReadOnlySpan<byte> PeeledSuffix => "^{}"u8;

    // Older servers can only acknowledge one commit. They are treated as if they could not negotiate, which is always right.
    public override bool CanNegotiate => Capabilities.Contains("multi_ack_detailed");

    public override bool CanLimitDepth => Capabilities.Contains("shallow");

    protected override ValueTask<IReadOnlyList<RemoteReference>> ListAllAsync(
        IReadOnlyCollection<GitPath> prefixes, CancellationToken cancellationToken)
    {
        var references = server.References
            .Where(r => !r.Key.Bytes.EndsWith(PeeledSuffix))
            .ToDictionary(r => r.Key, r => new RemoteReference(r.Key, r.Value));
        foreach (var (name, id) in server.References)
        {
            if (name.Bytes.EndsWith(PeeledSuffix)
                && references.TryGetValue(new GitPath(name.Bytes[..^PeeledSuffix.Length].ToArray()), out var tag))
            {
                references[tag.Name] = tag with { PeeledId = id };
            }
        }

        foreach (var pair in Capabilities.GetValues("symref"))
        {
            var separator = pair.IndexOf(':', StringComparison.Ordinal);
            if (separator > 0 && references.TryGetValue(ToPath(pair[..separator]), out var symbolic))
            {
                references[symbolic.Name] = symbolic with { SymbolicTarget = ToPath(pair[(separator + 1)..]) };
            }
        }

        return ValueTask.FromResult<IReadOnlyList<RemoteReference>>([.. references.Values]);
    }

    protected override async ValueTask<FetchResponse> FetchCoreAsync(FetchRequest request, CancellationToken cancellationToken)
    {
        if ((request.Since is not null && !Capabilities.Contains("deepen-since"))
            || (request.Excluded.Count > 0 && !Capabilities.Contains("deepen-not")))
        {
            throw new GitException("The server cannot limit the history by date or by reference. Nothing was requested.");
        }

        var usesSideBand = Capabilities.Contains("side-band-64k");
        var pipe = await Connection.ExchangeAsync(
            async (output, cancellationToken) =>
            {
                Write(output, request);
                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);
        var input = new PacketReader(pipe);
        var response = new FetchResponse(request);

        if (!request.ChangesDepth)
        {
            // A server whose own history is truncated says so in its advertisement.
            response.Shallow.UnionWith(server.Shallow.Except(request.Shallow));
        }
        else
        {
            while (await ReadAsync(input, cancellationToken).ConfigureAwait(false) is { Type: PacketType.Data } packet)
            {
                response.AddShallow(packet.Line);
            }
        }

        while (true)
        {
            var packet = await ReadAsync(input, cancellationToken).ConfigureAwait(false);
            if (packet.Type != PacketType.Data)
            {
                throw new GitInvalidDataException("The server sent an unexpected packet.");
            }

            // Without "done", the list ends with NAK. With it, it ends with NAK or an acknowledgment without status.
            if (packet.Line.SequenceEqual("NAK"u8) || !response.AddAcknowledgment(packet.Line))
            {
                break;
            }
        }

        if (request.IsDone)
        {
            response.Pack = usesSideBand ? ReadPack(input) : pipe;
        }

        return response;
    }

    private static GitPath ToPath(string value) => new(ServerCapabilities.GetBytes(value));

    private static async ValueTask<Packet> ReadAsync(PacketReader input, CancellationToken cancellationToken)
    {
        var packet = await input.ReadAsync(cancellationToken).ConfigureAwait(false);
        return packet.Type is PacketType.Data or PacketType.Flush
            ? packet
            : throw new GitInvalidDataException("The connection ended before the end of the response.");
    }

    private void Write(PipeWriter output, FetchRequest request)
    {
        var options = new List<string> { "multi_ack_detailed", "side-band-64k", "thin-pack", "ofs-delta", "no-progress" };
        if (request.IncludesTags)
        {
            options.Add("include-tag");
        }

        if (request.ChangesDepth || request.Shallow.Count > 0)
        {
            options.AddRange(["shallow", "deepen-since", "deepen-not"]);
        }

        options.RemoveAll(o => !Capabilities.Contains(o));
        if (Capabilities.Contains("object-format"))
        {
            options.Add($"object-format={(Algorithm == GitHashAlgorithm.Sha1 ? "sha1" : "sha256")}");
        }

        if (Capabilities.Contains("agent"))
        {
            options.Add($"agent={Agent}");
        }

        // Only the first line carries the options.
        var suffix = $" {string.Join(' ', options)}";
        foreach (var id in request.Wants)
        {
            PacketWriter.WriteLine(output, $"want {id}{suffix}");
            suffix = "";
        }

        foreach (var argument in request.GetShallowArguments())
        {
            PacketWriter.WriteLine(output, argument);
        }

        PacketWriter.WriteFlush(output);
        foreach (var id in request.Haves)
        {
            PacketWriter.WriteLine(output, $"have {id}");
        }

        if (request.IsDone)
        {
            PacketWriter.WriteLine(output, "done");
        }
        else
        {
            PacketWriter.WriteFlush(output);
        }
    }
}
