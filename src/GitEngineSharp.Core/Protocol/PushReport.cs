using System.IO.Pipelines;
using System.Text;
using GitEngineSharp.References;

namespace GitEngineSharp.Protocol;

/// <summary>What the server did with a reference.</summary>
/// <param name="Name">The reference, as it was requested.</param>
/// <param name="Error">Why the change was refused, safe to show, or null if it was accepted.</param>
/// <param name="Rewrites">The references that the server changed instead of the one that was requested, if any.</param>
internal sealed record PushCommandReport(GitPath Name, string? Error, IReadOnlyList<PushRewrite> Rewrites);

/// <summary>A change that the server made differently from the request.</summary>
internal sealed record PushRewrite(GitPath? Name, ObjectId? OldId, ObjectId? NewId);

/// <summary>The answer of the server to a push.</summary>
/// <param name="UnpackError">Why the objects were refused, safe to show, or null if they were accepted.</param>
/// <param name="Commands">The result for each reference, in the order of the request.</param>
internal sealed record PushReport(string? UnpackError, IReadOnlyList<PushCommandReport> Commands)
{
    // A server can rewrite one reference into several and explain refusals, but not without limit.
    private const long MaxLength = 16 * 1024 * 1024;
    private const int MaxLengthPerCommand = 16 * 1024;

    /// <exception cref="GitInvalidDataException">The report is malformed, truncated or does not match the request.</exception>
    /// <exception cref="GitServerException">The server reported an error instead.</exception>
    public static async ValueTask<PushReport> ReadAsync(
        PipeReader response, PushRequest request, ServerMessages messages, CancellationToken cancellationToken)
    {
        if (!request.UsesSideBand)
        {
            return await ReadLinesAsync(new PacketReader(response), request, cancellationToken).ConfigureAwait(false);
        }

        var data = PipeReader.Create(new SideBandStream(new PacketReader(response), messages));
        var report = await ReadLinesAsync(new PacketReader(data), request, cancellationToken).ConfigureAwait(false);
        await ReadLastMessagesAsync(data, messages, cancellationToken).ConfigureAwait(false);
        return report;
    }

    /// <summary>Reads what the server still says after its report. The result is known: nothing here can change it.</summary>
    private static async ValueTask ReadLastMessagesAsync(PipeReader data, ServerMessages messages, CancellationToken cancellationToken)
    {
        try
        {
            ReadResult result;
            do
            {
                result = await data.ReadAsync(cancellationToken).ConfigureAwait(false);
                data.AdvanceTo(result.Buffer.End);
            }
            while (!result.IsCompleted);
        }
        catch (GitServerException e)
        {
            messages.Append(Encoding.UTF8.GetBytes($"\n{e.Message}\n"));
        }
        catch (Exception e) when (e is GitInvalidDataException or IOException or OperationCanceledException)
        {
            // The connection ended early, or the caller no longer waits, for example because a hook of the server is slow.
            // Failing now would present as failed a push that the server has already applied.
        }
    }

    private static async ValueTask<PushReport> ReadLinesAsync(PacketReader input, PushRequest request, CancellationToken cancellationToken)
    {
        var unpack = await ReadLineAsync(input, cancellationToken).ConfigureAwait(false);
        if (unpack is null || !unpack.AsSpan().StartsWith("unpack "u8))
        {
            throw CreateInvalidException();
        }

        var results = request.Commands.ToDictionary(c => c.Name, _ => new Result());
        var remaining = MaxLength + ((long)MaxLengthPerCommand * request.Commands.Count);
        Result? current = null;
        while (await ReadLineAsync(input, cancellationToken).ConfigureAwait(false) is { } line)
        {
            remaining -= line.Length;
            if (remaining < 0)
            {
                throw new GitInvalidDataException("The report of the server is too long.");
            }

            if (line.AsSpan().StartsWith("option "u8))
            {
                (current ?? throw CreateInvalidException()).AddOption(line.AsSpan(7));
            }
            else
            {
                current = ReadStatus(line, results);
            }
        }

        return new PushReport(
            unpack.AsSpan(7).SequenceEqual("ok"u8) ? null : GetText(unpack.AsSpan(7)),
            [.. request.Commands.Select(c => results[c.Name] is { IsReported: true } result
                ? new PushCommandReport(c.Name, result.Error, result.Rewrites)
                : throw new GitInvalidDataException("The server did not report the result for every reference."))]);
    }

    private static Result ReadStatus(byte[] line, Dictionary<GitPath, Result> results)
    {
        var isSuccess = line.AsSpan().StartsWith("ok "u8);
        if (!isSuccess && !line.AsSpan().StartsWith("ng "u8))
        {
            throw CreateInvalidException();
        }

        var rest = line.AsMemory(3);
        var separator = isSuccess ? -1 : rest.Span.IndexOf((byte)' ');
        var name = new GitPath(separator < 0 ? rest : rest[..separator]);
        if (!results.TryGetValue(name, out var result))
        {
            throw new GitInvalidDataException("The server reported a reference that was not requested.");
        }

        // A reference rewritten into several is reported once for each of them: one refusal is enough to refuse it.
        result.Error ??= isSuccess ? null : separator < 0 ? "no reason given" : GetText(rest.Span[(separator + 1)..]);
        result.IsReported = true;
        result.IsNewRewrite = true;
        return result;
    }

    private static async ValueTask<byte[]?> ReadLineAsync(PacketReader input, CancellationToken cancellationToken)
    {
        var packet = await input.ReadAsync(cancellationToken).ConfigureAwait(false);
        return packet.Type switch
        {
            PacketType.Data => packet.Line.ToArray(),
            PacketType.Flush => null,
            PacketType.End => throw new GitInvalidDataException("The connection ended before the end of the report."),
            _ => throw CreateInvalidException(),
        };
    }

    private static string GetText(ReadOnlySpan<byte> text) => UntrustedText.Neutralize(Encoding.UTF8.GetString(text));

    private static GitInvalidDataException CreateInvalidException() => new("The server sent a malformed report.");

    private sealed class Result
    {
        public string? Error { get; set; }

        public bool IsReported { get; set; }

        public bool IsNewRewrite { get; set; }

        public List<PushRewrite> Rewrites { get; } = [];

        public void AddOption(ReadOnlySpan<byte> option)
        {
            if (IsNewRewrite)
            {
                Rewrites.Add(new PushRewrite(null, null, null));
                IsNewRewrite = false;
            }

            var separator = option.IndexOf((byte)' ');
            var name = separator < 0 ? option : option[..separator];
            var value = separator < 0 ? default : option[(separator + 1)..];
            if (name.SequenceEqual("refname"u8))
            {
                Rewrites[^1] = ReferenceNameRules.IsValid(value)
                    ? Rewrites[^1] with { Name = new GitPath(value.ToArray()) }
                    : throw new GitInvalidDataException("The server reported a reference whose name is invalid.");
            }
            else if (name.SequenceEqual("old-oid"u8))
            {
                Rewrites[^1] = Rewrites[^1] with { OldId = ReadId(value) };
            }
            else if (name.SequenceEqual("new-oid"u8))
            {
                Rewrites[^1] = Rewrites[^1] with { NewId = ReadId(value) };
            }

            // The others, such as "forced-update", do not change what was written.
        }

        private static ObjectId ReadId(ReadOnlySpan<byte> value) =>
            ObjectId.TryParse(value, out var id) ? id : throw CreateInvalidException();
    }
}
