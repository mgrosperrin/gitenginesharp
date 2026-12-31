using System.Buffers;
using System.IO.Pipelines;
using GitEngineSharp.Protocol;

namespace GitEngineSharp.Core.Tests.Protocol;

/// <summary>A server that always answers the same thing, and keeps what it receives.</summary>
internal sealed class InMemoryTransport(byte[] advertisement, Stream response) : IGitTransport
{
    public GitService? Service { get; private set; }

    public byte[]? Request { get; private set; }

    public ValueTask<IGitConnection> ConnectAsync(GitService service, CancellationToken cancellationToken)
    {
        Service = service;
        return ValueTask.FromResult<IGitConnection>(new Connection(this, advertisement, response));
    }

    private sealed class Connection(InMemoryTransport transport, byte[] advertisement, Stream response) : IGitConnection
    {
        public PipeReader Advertisement { get; } = PipeReader.Create(new ReadOnlySequence<byte>(advertisement));

        public async ValueTask<PipeReader> ExchangeAsync(
            Func<PipeWriter, CancellationToken, ValueTask> writeRequest, CancellationToken cancellationToken)
        {
            using var request = new MemoryStream();
            var output = PipeWriter.Create(request);
            await writeRequest(output, cancellationToken);
            await output.CompleteAsync();
            transport.Request = request.ToArray();
            return PipeReader.Create(response);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
