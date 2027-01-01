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
        // On macOS, the temporary directory is reached through a link.
        Root = GitEngineSharp.Files.RealPath.Resolve(Directory.CreateTempSubdirectory("gitenginesharp-").FullName);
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

    /// <summary>The version of Git, with its first two numbers.</summary>
    public Version Version => Version.Parse(string.Join('.', Git("version").Split(' ')[2].Split('.').Take(2)));

    /// <summary>Whether this version of Git compares lines again once the changes of the "histogram" algorithm have moved, as 2.54 does.</summary>
    public bool ComparesMovedLines => Version >= new Version(2, 54);

    /// <summary>Runs Git and returns its output without the last line feed.</summary>
    public string Git(params string[] arguments) => Encoding.UTF8.GetString(Run([], arguments)).TrimEnd('\n');

    /// <summary>Runs Git with an input and returns its output without the last line feed.</summary>
    public string GitWithInput(ReadOnlySpan<byte> input, params string[] arguments) =>
        Encoding.UTF8.GetString(Run(input, arguments)).TrimEnd('\n');

    /// <summary>Runs Git and returns its exact output.</summary>
    public byte[] Run(ReadOnlySpan<byte> input, params string[] arguments)
    {
        var (exitCode, output, error) = Start(input, arguments);
        return exitCode == 0
            ? output
            : throw new InvalidOperationException($"git {string.Join(' ', arguments)}: {error}");
    }

    /// <summary>Runs Git, which may fail. Returns its exit code and its output.</summary>
    public (int ExitCode, string Output) TryRun(params string[] arguments)
    {
        var (exitCode, output, _) = Start([], arguments);
        return (exitCode, Encoding.UTF8.GetString(output));
    }

    private (int ExitCode, byte[] Output, string Error) Start(ReadOnlySpan<byte> input, string[] arguments)
    {
        using var process = StartProcess(arguments);
        var error = process.StandardError.ReadToEndAsync();
        using var output = new MemoryStream();
        var copy = process.StandardOutput.BaseStream.CopyToAsync(output);
        process.StandardInput.BaseStream.Write(input);
        process.StandardInput.Close();
        Task.WaitAll(copy, error);
        process.WaitForExit();
        return (process.ExitCode, output.ToArray(), error.Result);
    }

    /// <summary>Starts Git without waiting. The three standard streams are redirected.</summary>
    public Process StartProcess(params string[] arguments) => StartProcess([], arguments);

    /// <summary>Starts Git with additional variables, without waiting.</summary>
    public Process StartProcess(Dictionary<string, string> variables, params string[] arguments)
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
        start.Environment["GIT_ATTR_NOSYSTEM"] = "1";
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["LC_ALL"] = "C";
        start.Environment["GIT_AUTHOR_NAME"] = "Author";
        start.Environment["GIT_AUTHOR_EMAIL"] = "author@example.com";
        start.Environment["GIT_AUTHOR_DATE"] = Date;
        start.Environment["GIT_COMMITTER_NAME"] = "Committer";
        start.Environment["GIT_COMMITTER_EMAIL"] = "committer@example.com";
        start.Environment["GIT_COMMITTER_DATE"] = Date;

        foreach (var (name, value) in Environment.Concat(variables))
        {
            start.Environment[name] = value;
        }

        return Process.Start(start)!;
    }

    /// <summary>Returns the IDs of the objects in which "git fsck --strict" finds an error.</summary>
    public IReadOnlySet<string> GetFsckErrors()
    {
        // Git reports errors through its exit code and its error output.
        var (_, _, error) = Start([], ["fsck", "--strict", "--no-dangling"]);
        return error.Split('\n')
            .Where(line => line.StartsWith("error in ", StringComparison.Ordinal))
            .Select(line => line.Split(' ')[3].TrimEnd(':'))
            .ToHashSet();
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
