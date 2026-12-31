using System.Globalization;
using GitEngineSharp.Tests;
using Microsoft.AspNetCore.Http;

namespace GitEngineSharp.Client.Tests.Http;

/// <summary>Serves a repository with the official "git http-backend", as a web server would through CGI.</summary>
internal static class GitHttpBackend
{
    public static RequestDelegate Serve(TestRepository repository)
    {
        repository.Git("config", "http.receivepack", "true");

        // The repository has a working tree, unlike those of a real server.
        repository.Git("config", "receive.denyCurrentBranch", "ignore");
        return context => ServeAsync(repository, context);
    }

    private static async Task ServeAsync(TestRepository repository, HttpContext context)
    {
        using var process = repository.StartProcess(
            new Dictionary<string, string>
            {
                ["GIT_PROJECT_ROOT"] = repository.Root,
                ["GIT_HTTP_EXPORT_ALL"] = "1",
                ["PATH_INFO"] = context.Request.Path,
                ["QUERY_STRING"] = context.Request.QueryString.Value!.TrimStart('?'),
                ["REQUEST_METHOD"] = context.Request.Method,
                ["CONTENT_TYPE"] = context.Request.ContentType ?? "",
                ["GIT_PROTOCOL"] = context.Request.Headers["Git-Protocol"].ToString(),
                ["REMOTE_USER"] = "tester",
                ["REMOTE_ADDR"] = "127.0.0.1",
            },
            "http-backend");
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.BaseStream;
        var sending = SendRequestAsync();

        while (await ReadLineAsync(output) is { Length: > 0 } line)
        {
            var separator = line.IndexOf(':', StringComparison.Ordinal);
            var (name, value) = (line[..separator], line[(separator + 1)..].Trim());
            if (name == "Status")
            {
                context.Response.StatusCode = int.Parse(value.AsSpan(0, 3), CultureInfo.InvariantCulture);
            }
            else
            {
                context.Response.Headers[name] = value;
            }
        }

        await output.CopyToAsync(context.Response.Body);
        await sending;
        await process.WaitForExitAsync();
        await error;

        async Task SendRequestAsync()
        {
            await context.Request.Body.CopyToAsync(process.StandardInput.BaseStream);
            process.StandardInput.Close();
        }
    }

    private static async Task<string> ReadLineAsync(Stream stream)
    {
        var line = new List<char>();
        var buffer = new byte[1];
        while (await stream.ReadAsync(buffer) > 0 && buffer[0] != '\n')
        {
            line.Add((char)buffer[0]);
        }

        return new string([.. line]).TrimEnd('\r');
    }
}
