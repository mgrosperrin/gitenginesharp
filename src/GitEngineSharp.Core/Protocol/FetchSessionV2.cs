using System.IO.Pipelines;
using System.Text;

namespace GitEngineSharp.Protocol;

/// <summary>The protocol v2, in which each request is a command.</summary>
internal sealed class FetchSessionV2 : FetchSession
{
    private const int MaxCapabilitiesLength = 1024 * 1024;
    private const long MaxReferencesLength = 512L * 1024 * 1024;

    private FetchSessionV2(IGitConnection connection, ServerCapabilities capabilities)
        : base(connection, capabilities, capabilities.GetHashAlgorithm())
    {
    }

    public override bool CanNegotiate => true;

    public override bool CanLimitDepth => Capabilities.HasFeature("fetch", "shallow");

    /// <param name="connection">The connection.</param>
    /// <param name="input">The advertisement, after the version.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    public static async ValueTask<FetchSessionV2> OpenAsync(IGitConnection connection, PacketReader input, CancellationToken cancellationToken)
    {
        var lines = new List<string>();
        var length = 0;
        while (await ReadLineAsync(input, cancellationToken).ConfigureAwait(false) is { Type: PacketType.Data } packet)
        {
            length += PacketReader.LengthSize + packet.Data.Length;
            if (length > MaxCapabilitiesLength)
            {
                throw new GitInvalidDataException("The server announces too many capabilities.");
            }

            lines.Add(Encoding.UTF8.GetString(packet.Line));
        }

        var capabilities = ServerCapabilities.Create(lines);
        return capabilities.Contains("ls-refs") && capabilities.Contains("fetch")
            ? new FetchSessionV2(connection, capabilities)
            : throw new GitException("The server does not allow reading the repository.");
    }

    protected override async ValueTask<IReadOnlyList<RemoteReference>> ListAllAsync(
        IReadOnlyCollection<GitPath> prefixes, CancellationToken cancellationToken)
    {
        var response = await SendAsync(
            "ls-refs",
            output =>
            {
                PacketWriter.WriteLine(output, "symrefs");
                PacketWriter.WriteLine(output, "peel");
                if (Capabilities.HasFeature("ls-refs", "unborn"))
                {
                    PacketWriter.WriteLine(output, "unborn");
                }

                foreach (var prefix in prefixes)
                {
                    PacketWriter.WritePacket(output, [.. "ref-prefix "u8, .. prefix.Bytes, (byte)'\n']);
                }
            },
            cancellationToken).ConfigureAwait(false);
        var references = new Dictionary<GitPath, RemoteReference>();
        var length = 0L;
        while (await ReadLineAsync(response, cancellationToken).ConfigureAwait(false) is { Type: PacketType.Data } packet)
        {
            length += PacketReader.LengthSize + packet.Data.Length;
            var reference = ParseReference(packet.Line);
            if (length > MaxReferencesLength || !references.TryAdd(reference.Name, reference))
            {
                throw new GitInvalidDataException("The server announces too many references, or one of them twice.");
            }
        }

        return [.. references.Values];
    }

    protected override async ValueTask<FetchResponse> FetchCoreAsync(FetchRequest request, CancellationToken cancellationToken)
    {
        var input = await SendAsync("fetch", output => WriteArguments(output, request), cancellationToken).ConfigureAwait(false);
        var response = new FetchResponse(request);

        // Each section starts with its name. The sections that were not requested cannot be there.
        var name = await ReadSectionNameAsync(input, cancellationToken).ConfigureAwait(false);
        if (name == "acknowledgments" && !request.IsDone)
        {
            if (await ReadAcknowledgmentsAsync(input, response, cancellationToken).ConfigureAwait(false) == PacketType.Flush)
            {
                return response;
            }

            name = await ReadSectionNameAsync(input, cancellationToken).ConfigureAwait(false);
        }

        if (name == "shallow-info")
        {
            while (await ReadLineAsync(input, cancellationToken).ConfigureAwait(false) is { Type: PacketType.Data } packet)
            {
                response.AddShallow(packet.Line);
            }

            name = await ReadSectionNameAsync(input, cancellationToken).ConfigureAwait(false);
        }

        if (name != "packfile")
        {
            throw new GitInvalidDataException("The server sent an unexpected section.");
        }

        response.Pack = ReadPack(input);
        return response;
    }

    private static async ValueTask<PacketType> ReadAcknowledgmentsAsync(
        PacketReader input, FetchResponse response, CancellationToken cancellationToken)
    {
        while (true)
        {
            var packet = await ReadLineAsync(input, cancellationToken).ConfigureAwait(false);
            if (packet.Type != PacketType.Data)
            {
                return packet.Type;
            }

            if (packet.Line.SequenceEqual("ready"u8))
            {
                response.SetReady();
            }
            else if (packet.Line.SequenceEqual("NAK"u8))
            {
                response.SetNothingCommon();
            }
            else
            {
                response.AddAcknowledgment(packet.Line);
            }
        }
    }

    private static void WriteArguments(PipeWriter output, FetchRequest request)
    {
        PacketWriter.WriteLine(output, "ofs-delta");
        PacketWriter.WriteLine(output, "no-progress");
        PacketWriter.WriteLine(output, "thin-pack");
        if (request.IncludesTags)
        {
            PacketWriter.WriteLine(output, "include-tag");
        }

        foreach (var id in request.Wants)
        {
            PacketWriter.WriteLine(output, $"want {id}");
        }

        foreach (var argument in request.GetShallowArguments())
        {
            PacketWriter.WriteLine(output, argument);
        }

        foreach (var id in request.Haves)
        {
            PacketWriter.WriteLine(output, $"have {id}");
        }

        if (request.IsDone)
        {
            PacketWriter.WriteLine(output, "done");
        }
    }

    private async ValueTask<PacketReader> SendAsync(string command, Action<PipeWriter> writeArguments, CancellationToken cancellationToken)
    {
        var response = await Connection.ExchangeAsync(
            async (output, cancellationToken) =>
            {
                PacketWriter.WriteLine(output, $"command={command}");
                if (Capabilities.Contains("agent"))
                {
                    PacketWriter.WriteLine(output, $"agent={Agent}");
                }

                if (Capabilities.Contains("object-format"))
                {
                    PacketWriter.WriteLine(output, $"object-format={(Algorithm == GitHashAlgorithm.Sha1 ? "sha1" : "sha256")}");
                }

                PacketWriter.WriteDelimiter(output);
                writeArguments(output);
                PacketWriter.WriteFlush(output);
                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);
        return new PacketReader(response);
    }

    /// <summary>Reads a packet that is part of a list: a line, or what ends the list.</summary>
    private static async ValueTask<Packet> ReadLineAsync(PacketReader input, CancellationToken cancellationToken)
    {
        var packet = await input.ReadAsync(cancellationToken).ConfigureAwait(false);
        return packet.Type is PacketType.Data or PacketType.Flush or PacketType.Delimiter
            ? packet
            : throw new GitInvalidDataException("The connection ended before the end of the response.");
    }

    private static async ValueTask<string?> ReadSectionNameAsync(PacketReader input, CancellationToken cancellationToken)
    {
        var packet = await input.ReadAsync(cancellationToken).ConfigureAwait(false);
        return packet.Type == PacketType.Data ? Encoding.UTF8.GetString(packet.Line) : null;
    }

    private RemoteReference ParseReference(ReadOnlySpan<byte> line)
    {
        var idLength = line.IndexOf((byte)' ');
        if (idLength > 0)
        {
            var rest = line[(idLength + 1)..];
            var isUnborn = line[..idLength].SequenceEqual("unborn"u8);
            if (isUnborn | TryParseId(line[..idLength], out var id))
            {
                var name = TakeWord(ref rest);
                var reference = new RemoteReference(new GitPath(name.ToArray()), isUnborn ? null : id);
                while (!rest.IsEmpty)
                {
                    var attribute = TakeWord(ref rest);
                    if (attribute.StartsWith("symref-target:"u8))
                    {
                        reference = reference with { SymbolicTarget = new GitPath(attribute["symref-target:".Length..].ToArray()) };
                    }
                    else if (attribute.StartsWith("peeled:"u8) && TryParseId(attribute["peeled:".Length..], out var peeled))
                    {
                        reference = reference with { PeeledId = peeled };
                    }
                }

                if (!name.IsEmpty && !line.ContainsAny((byte)0, (byte)'\n'))
                {
                    return reference;
                }
            }
        }

        throw new GitInvalidDataException("The server sent a malformed reference.");
    }

    private bool TryParseId(ReadOnlySpan<byte> text, out ObjectId id) =>
        ObjectId.TryParse(text, out id) && id.Algorithm == Algorithm && !id.IsNull;

    private static ReadOnlySpan<byte> TakeWord(ref ReadOnlySpan<byte> text)
    {
        var end = text.IndexOf((byte)' ');
        var word = end < 0 ? text : text[..end];
        text = end < 0 ? default : text[(end + 1)..];
        return word;
    }
}
