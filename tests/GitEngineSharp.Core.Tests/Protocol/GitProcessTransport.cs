using System.Diagnostics;
using System.IO.Pipelines;
using GitEngineSharp.Protocol;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.Protocol;

/// <summary>Talks to the official Git through the standard streams of a process, as SSH would.</summary>
internal sealed class GitProcessTransport(TestRepository repository) : IGitTransport
{
    public ValueTask<IGitConnection> ConnectAsync(GitService service, CancellationToken cancellationToken) =>
        ValueTask.FromResult<IGitConnection>(new Connection(
            repository.StartProcess(service == GitService.ReceivePack ? "receive-pack" : "upload-pack", repository.Path)));

    private sealed class Connection : IGitConnection
    {
        private readonly Process _process;
        private readonly Task<string> _error;

        public Connection(Process process)
        {
            _process = process;
            _error = process.StandardError.ReadToEndAsync();
            Advertisement = PipeReader.Create(process.StandardOutput.BaseStream);
        }

        public PipeReader Advertisement { get; }

        public async ValueTask<PipeReader> ExchangeAsync(
            Func<PipeWriter, CancellationToken, ValueTask> writeRequest, CancellationToken cancellationToken)
        {
            var output = PipeWriter.Create(_process.StandardInput.BaseStream, new StreamPipeWriterOptions(leaveOpen: true));
            await writeRequest(output, cancellationToken);
            await output.CompleteAsync();
            _process.StandardInput.Close();
            return Advertisement;
        }

        public async ValueTask DisposeAsync()
        {
            _process.StandardInput.Close();
            await Advertisement.CompleteAsync();
            await _process.WaitForExitAsync();
            await _error;
            _process.Dispose();
        }
    }
}
