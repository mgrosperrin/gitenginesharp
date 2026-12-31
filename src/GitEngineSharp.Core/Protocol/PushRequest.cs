using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using GitEngineSharp.Objects;
using GitEngineSharp.Packs;
using GitEngineSharp.References;

namespace GitEngineSharp.Protocol;

/// <summary>A change of a reference. A null ID means that the reference does not exist, before or after.</summary>
internal sealed record PushCommand(GitPath Name, ObjectId OldId, ObjectId NewId);

/// <summary>A checked request to update references. Creating it changes nothing: it can still be abandoned.</summary>
internal sealed class PushRequest
{
    private const string Agent = "GitEngineSharp";

    private readonly IReadOnlyCollection<ObjectSource> _objects;
    private readonly GitHashAlgorithm _algorithm;
    private readonly string _capabilities;

    private PushRequest(
        IReadOnlyList<PushCommand> commands,
        IReadOnlyCollection<ObjectSource> objects,
        GitHashAlgorithm algorithm,
        string capabilities,
        bool usesSideBand)
    {
        Commands = commands;
        _objects = objects;
        _algorithm = algorithm;
        _capabilities = capabilities;
        UsesSideBand = usesSideBand;
    }

    public IReadOnlyList<PushCommand> Commands { get; }

    public bool UsesSideBand { get; }

    /// <summary>
    /// Whether the end of the request may have left. Until then, the server cannot have applied it. After, only its answer tells.
    /// </summary>
    public bool MayBeApplied { get; private set; }

    /// <param name="server">What the server announced. Only capabilities that it has are requested.</param>
    /// <param name="commands">The changes: all or none are applied.</param>
    /// <param name="objects">The objects that the server lacks, without duplicates.</param>
    /// <exception cref="ArgumentException">A command is invalid.</exception>
    /// <exception cref="GitException">The server lacks a capability that is needed.</exception>
    public static PushRequest Create(
        ReferenceAdvertisement server, IReadOnlyList<PushCommand> commands, IReadOnlyCollection<ObjectSource> objects)
    {
        Validate(server, commands);
        var capabilities = new StringBuilder();

        // Without a report, a refusal would go unnoticed.
        var report = server.Capabilities.Contains("report-status-v2") ? "report-status-v2" : "report-status";
        Require(server, report, "reporting the result of a push");
        capabilities.Append(' ').Append(report);
        if (commands.Count > 1)
        {
            Require(server, "atomic", "updating several references at once");
            capabilities.Append(" atomic");
        }

        if (commands.Any(c => c.NewId.IsNull))
        {
            Require(server, "delete-refs", "deleting references");
        }

        var usesSideBand = server.Capabilities.Contains("side-band-64k");
        if (usesSideBand)
        {
            capabilities.Append(" side-band-64k");
        }

        if (server.Capabilities.Contains("object-format"))
        {
            capabilities.Append(server.Algorithm == GitHashAlgorithm.Sha1 ? " object-format=sha1" : " object-format=sha256");
        }

        if (server.Capabilities.Contains("agent"))
        {
            capabilities.Append(" agent=").Append(Agent);
        }

        return new PushRequest(commands, objects, server.Algorithm, capabilities.ToString(), usesSideBand);
    }

    public async ValueTask WriteAsync(PipeWriter output, CancellationToken cancellationToken)
    {
        var line = new ArrayBufferWriter<byte>();
        for (var i = 0; i < Commands.Count; i++)
        {
            line.ResetWrittenCount();
            Encoding.ASCII.GetBytes($"{Commands[i].OldId} {Commands[i].NewId} ", line);
            line.Write(Commands[i].Name.Bytes);
            if (i == 0)
            {
                Encoding.ASCII.GetBytes($"\0{_capabilities}", line);
            }

            PacketWriter.WritePacket(output, line.WrittenSpan);
        }

        PacketWriter.WriteFlush(output);

        // A pack is required, even empty, unless there are only deletions.
        if (Commands.Any(c => !c.NewId.IsNull))
        {
            await PackWriter.WriteAsync(output, _objects, _algorithm, cancellationToken).ConfigureAwait(false);
        }

        MayBeApplied = true;
        await output.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static void Validate(ReferenceAdvertisement server, IReadOnlyList<PushCommand> commands)
    {
        if (commands.Count == 0 || commands.DistinctBy(c => c.Name).Count() != commands.Count)
        {
            throw new ArgumentException("A push needs at least one reference, and each of them once.", nameof(commands));
        }

        foreach (var command in commands)
        {
            // Enough room for the IDs and the capabilities in the packet.
            if (command.Name.Bytes.Length > 4096 || !ReferenceNameRules.IsValid(command.Name.Bytes))
            {
                throw new ArgumentException($"'{command.Name}' is not a valid name for a reference.", nameof(commands));
            }

            if (command.OldId.Algorithm != server.Algorithm || command.NewId.Algorithm != server.Algorithm)
            {
                throw new ArgumentException("An ID does not use the hash algorithm of the server.", nameof(commands));
            }

            if (command.OldId.IsNull && command.NewId.IsNull)
            {
                throw new ArgumentException($"There is nothing to do for '{command.Name}'.", nameof(commands));
            }
        }
    }

    private static void Require(ReferenceAdvertisement server, string capability, string purpose)
    {
        if (!server.Capabilities.Contains(capability))
        {
            throw new GitException($"The server does not support {purpose} ('{capability}'). Nothing was sent.");
        }
    }
}
