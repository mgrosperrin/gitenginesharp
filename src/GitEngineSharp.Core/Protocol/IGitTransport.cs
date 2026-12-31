using System.IO.Pipelines;

namespace GitEngineSharp.Protocol;

internal enum GitService
{
    UploadPack,
    ReceivePack,
}

/// <summary>A way to reach a server. Internal until a second real transport, SSH, confirms its shape.</summary>
internal interface IGitTransport
{
    ValueTask<IGitConnection> ConnectAsync(GitService service, CancellationToken cancellationToken);
}

/// <summary>An open exchange with a Git service.</summary>
internal interface IGitConnection : IAsyncDisposable
{
    /// <summary>What the server announces first, without the framing that belongs to the transport.</summary>
    PipeReader Advertisement { get; }

    /// <summary>
    /// Sends a request and returns the response, once the advertisement has been read. The previous response, if any, can no longer be
    /// read.
    /// </summary>
    /// <param name="writeRequest">Writes the whole request. The transport completes the output.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    ValueTask<PipeReader> ExchangeAsync(
        Func<PipeWriter, CancellationToken, ValueTask> writeRequest, CancellationToken cancellationToken);
}
