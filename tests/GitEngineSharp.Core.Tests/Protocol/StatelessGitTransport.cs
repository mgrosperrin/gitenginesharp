using System.IO.Pipelines;
using GitEngineSharp.Protocol;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.Protocol;

/// <summary>Runs the official "git upload-pack" once per request, as a web server does.</summary>
internal sealed class StatelessGitTransport(TestRepository repository, int protocolVersion) : IGitTransport
{
    /// <summary>The requests that were sent.</summary>
    public List<byte[]> Requests { get; } = [];

    public async ValueTask<IGitConnection> ConnectAsync(GitService service, CancellationToken cancellationToken)
    {
        Assert.Equal(GitService.UploadPack, service);
        return new Connection(this, PipeReader.Create(await RunAsync([], "--advertise-refs")));
    }

    private async Task<Stream> RunAsync(byte[] input, params string[] options)
    {
        using var process = repository.StartProcess(
            new Dictionary<string, string> { ["GIT_PROTOCOL"] = $"version={protocolVersion}" },
            ["upload-pack", "--stateless-rpc", .. options, repository.Path]);
        var error = process.StandardError.ReadToEndAsync();
        var output = new MemoryStream();
        var copy = process.StandardOutput.BaseStream.CopyToAsync(output);
        try
        {
            await process.StandardInput.BaseStream.WriteAsync(input);
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // Git stopped before reading everything: its answer says why.
        }

        await Task.WhenAll(copy, error, process.WaitForExitAsync());
        output.Position = 0;
        return output;
    }

    private sealed class Connection(StatelessGitTransport transport, PipeReader advertisement) : IGitConnection
    {
        public PipeReader Advertisement { get; } = advertisement;

        public async ValueTask<PipeReader> ExchangeAsync(
            Func<PipeWriter, CancellationToken, ValueTask> writeRequest, CancellationToken cancellationToken)
        {
            using var request = new MemoryStream();
            var output = PipeWriter.Create(request);
            await writeRequest(output, cancellationToken);
            await output.CompleteAsync();
            transport.Requests.Add(request.ToArray());
            return PipeReader.Create(await transport.RunAsync(request.ToArray()));
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
