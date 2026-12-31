using System.IO.Pipelines;

namespace GitEngineSharp.Protocol;

/// <summary>The answer to a <see cref="FetchRequest"/>.</summary>
internal sealed class FetchResponse
{
    /// <summary>More than enough for the history of any repository. Beyond it, the server is considered hostile.</summary>
    private const long MaxLength = 256L * 1024 * 1024;

    private readonly FetchRequest _request;
    private readonly HashSet<ObjectId> _haves;
    private readonly HashSet<ObjectId> _requestedShallow;
    private long _length;
    private bool _hasNothingCommon;

    public FetchResponse(FetchRequest request)
    {
        _request = request;
        _haves = [.. request.Haves];
        _requestedShallow = [.. request.Shallow];
    }

    /// <summary>The commits of <see cref="FetchRequest.Haves"/> that the server also has.</summary>
    public HashSet<ObjectId> Common { get; } = [];

    /// <summary>Whether the server knows enough common commits to send a small pack.</summary>
    public bool IsReady { get; private set; }

    /// <summary>The commits whose parents are not sent, because of the requested depth or because the server does not have them.</summary>
    public HashSet<ObjectId> Shallow { get; } = [];

    /// <summary>The commits of <see cref="FetchRequest.Shallow"/> whose parents are now sent.</summary>
    public HashSet<ObjectId> Unshallow { get; } = [];

    /// <summary>The pack, or null if the server waits for another round. It may lack the bases of its deltas ("thin" pack).</summary>
    public PipeReader? Pack { get; set; }

    /// <summary>Reads "ACK id" with its status, if any.</summary>
    /// <returns>Whether there is a status.</returns>
    public bool AddAcknowledgment(ReadOnlySpan<byte> line)
    {
        Count(line);
        if (line.StartsWith("ACK "u8))
        {
            var text = line["ACK ".Length..];
            var separator = text.IndexOf((byte)' ');
            var status = separator < 0 ? default : text[(separator + 1)..];
            if (ObjectId.TryParse(separator < 0 ? text : text[..separator], out var id)
                && _haves.Contains(id)
                && (separator < 0 || status.SequenceEqual("common"u8) || status.SequenceEqual("ready"u8)))
            {
                // A server that is ready says so even for a commit that it does not have.
                if (status.SequenceEqual("ready"u8))
                {
                    IsReady = true;
                }
                else
                {
                    Common.Add(id);
                }

                return separator >= 0;
            }
        }

        throw new GitInvalidDataException("The server sent a malformed acknowledgment, or one for a commit that was not mentioned.");
    }

    /// <summary>Reads "ready", which can only come once.</summary>
    public void SetReady() => IsReady = !IsReady ? true : throw CreateRepeatedException();

    /// <summary>Reads "NAK", which can only come once, and alone.</summary>
    public void SetNothingCommon() => _hasNothingCommon = !_hasNothingCommon && Common.Count == 0 ? true : throw CreateRepeatedException();

    /// <summary>Reads "shallow id" or "unshallow id".</summary>
    public void AddShallow(ReadOnlySpan<byte> line)
    {
        Count(line);
        var isUnshallow = line.StartsWith("unshallow "u8);
        if ((isUnshallow || line.StartsWith("shallow "u8))
            && ObjectId.TryParse(line[(isUnshallow ? "unshallow " : "shallow ").Length..], out var id)
            && id.Algorithm == _request.Wants.First().Algorithm
            && (!isUnshallow || _requestedShallow.Contains(id)))
        {
            (isUnshallow ? Unshallow : Shallow).Add(id);
            return;
        }

        throw new GitInvalidDataException("The server sent a malformed limit of history.");
    }

    private static GitInvalidDataException CreateRepeatedException() => new("The server repeated or contradicted an acknowledgment.");

    private void Count(ReadOnlySpan<byte> line)
    {
        _length += PacketReader.LengthSize + line.Length;
        if (_length > MaxLength)
        {
            throw new GitInvalidDataException("The server sends too much information before the pack.");
        }
    }
}
