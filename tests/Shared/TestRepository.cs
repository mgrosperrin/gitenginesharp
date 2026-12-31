using System.Diagnostics;
using System.Text;

namespace GitEngineSharp.Tests;

/// <summary>A temporary repository handled by the official Git, isolated from the configuration of the machine.</summary>
internal sealed class TestRepository : IDisposable
{
    public const string Date = "1700000000 +0100";

    private readonly string _emptyConfig;

    public TestRepository(GitHashAlgorithm algorithm = GitHashAlgorithm.Sha1)
    {
        Root = Directory.CreateTempSubdirectory("gitenginesharp-").FullName;
        Path = System.IO.Path.Combine(Root, "repo");
        _emptyConfig = System.IO.Path.Combine(Root, "empty.config");
        Directory.CreateDirectory(Path);
        File.WriteAllBytes(_emptyConfig, []);
        Git("init", "-q", "-b", "main", $"--object-format={(algorithm == GitHashAlgorithm.Sha1 ? "sha1" : "sha256")}");
    }

    public string Root { get; }

    /// <summary>Variables that replace the default ones, for example to change the identity.</summary>
    public Dictionary<string, string> Environment { get; } = [];

    public string Path { get; }

    /// <summary>Runs Git and returns its output without the last line feed.</summary>
    public string Git(params string[] arguments) => Encoding.UTF8.GetString(Run([], arguments)).TrimEnd('\n');

    /// <summary>Runs Git with an input and returns its output without the last line feed.</summary>
    public string GitWithInput(ReadOnlySpan<byte> input, params string[] arguments) =>
        Encoding.UTF8.GetString(Run(input, arguments)).TrimEnd('\n');

    /// <summary>Runs Git and returns its exact output.</summary>
    public byte[] Run(ReadOnlySpan<byte> input, params string[] arguments)
    {
        var start = new ProcessStartInfo("git", arguments)
        {
            WorkingDirectory = Path,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var name in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            start.Environment.Remove(name);
        }

        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = _emptyConfig;
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["LC_ALL"] = "C";
        start.Environment["GIT_AUTHOR_NAME"] = "Author";
        start.Environment["GIT_AUTHOR_EMAIL"] = "author@example.com";
        start.Environment["GIT_AUTHOR_DATE"] = Date;
        start.Environment["GIT_COMMITTER_NAME"] = "Committer";
        start.Environment["GIT_COMMITTER_EMAIL"] = "committer@example.com";
        start.Environment["GIT_COMMITTER_DATE"] = Date;

        foreach (var (name, value) in Environment)
        {
            start.Environment[name] = value;
        }

        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        using var output = new MemoryStream();
        var copy = process.StandardOutput.BaseStream.CopyToAsync(output);
        process.StandardInput.BaseStream.Write(input);
        process.StandardInput.Close();
        Task.WaitAll(copy, error);
        process.WaitForExit();
        return process.ExitCode == 0
            ? output.ToArray()
            : throw new InvalidOperationException($"git {string.Join(' ', arguments)}: {error.Result}");
    }

    public void Dispose()
    {
        // Git marks its objects read-only, which prevents their deletion on Windows.
        foreach (var file in new DirectoryInfo(Root).EnumerateFiles("*", SearchOption.AllDirectories))
        {
            if (file.IsReadOnly && file.LinkTarget is null)
            {
                file.IsReadOnly = false;
            }
        }

        Directory.Delete(Root, recursive: true);
    }
}
