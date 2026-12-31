using System.Text.RegularExpressions;
using GitEngineSharp.Repositories;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Client.Tests;

/// <summary>A repository on the disk that GitEngineSharp and Git both use, isolated from the configuration of the machine.</summary>
internal sealed partial class LocalRepository(TestRepository git, string path)
{
    /// <summary>The variables that Git also has, so that the logs are the same.</summary>
    public static RepositoryEnvironment GetEnvironment(TestRepository git)
    {
        var variables = new Dictionary<string, string>
        {
            ["GIT_CONFIG_NOSYSTEM"] = "1",
            ["GIT_CONFIG_GLOBAL"] = Path.Join(git.Root, "empty.config"),
            ["GIT_COMMITTER_NAME"] = "Committer",
            ["GIT_COMMITTER_EMAIL"] = "committer@example.com",
            ["GIT_COMMITTER_DATE"] = TestRepository.Date,
        };
        return RepositoryEnvironment.Read(variables.GetValueOrDefault) with { IsOwned = _ => true };
    }

    /// <summary>Clones a repository with Git, through a local path. There is no log yet.</summary>
    public static LocalRepository Clone(TestRepository source, string name, params string[] arguments)
    {
        var path = Path.Join(source.Root, name);
        source.Git(["clone", "-q", .. arguments, $"file://{source.Path}", path]);
        var result = new LocalRepository(source, path);
        if (Path.Join(result.GitDirectory, "logs") is var logs && Directory.Exists(logs))
        {
            Directory.Delete(logs, recursive: true);
        }

        return result;
    }

    /// <summary>Copies all the files.</summary>
    public LocalRepository Copy(string name)
    {
        var target = Path.Join(git.Root, name);
        Directory.CreateDirectory(target);
        foreach (var item in new DirectoryInfo(FullPath).EnumerateFileSystemInfos("*", SearchOption.AllDirectories))
        {
            var copy = Path.Join(target, Path.GetRelativePath(FullPath, item.FullName));
            if (item is FileInfo file)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                file.CopyTo(copy);
            }
            else
            {
                Directory.CreateDirectory(copy);
            }
        }

        return new LocalRepository(git, target);
    }

    public string FullPath { get; } = path;

    /// <summary>The directory of the repository itself.</summary>
    public string GitDirectory => Directory.Exists(Path.Join(FullPath, ".git")) ? Path.Join(FullPath, ".git") : FullPath;

    public GitRepository Open(GitRepositoryOptions? options = null) => GitRepository.Open(FullPath, options, GetEnvironment(git));

    public string Git(params string[] arguments) => git.Git(["-c", $"safe.directory={FullPath}", "-C", FullPath, .. arguments]);

    public string? Read(string name) => File.Exists(Path.Join(GitDirectory, name)) ? File.ReadAllText(Path.Join(GitDirectory, name)) : null;

    public void AddHook(string name)
    {
        var file = Path.Join(Directory.CreateDirectory(Path.Join(GitDirectory, "hooks")).FullName, name);
        File.WriteAllText(file, "#!/bin/sh\nexit 1\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    /// <summary>Everything that a fetch, a clone or a push can change, without the URL of the server and the dates.</summary>
    public string GetState(string url)
    {
        var result = new List<string> { Git("for-each-ref", "--format=%(refname) %(objectname) %(symref)"), Read("HEAD")! };
        foreach (var name in new[] { "FETCH_HEAD", "shallow" })
        {
            result.AddRange($"[{name}]", Read(name) ?? "none");
        }

        result.AddRange(Git("config", "--local", "--list").Split('\n').Order(StringComparer.Ordinal));
        var logs = new DirectoryInfo(Path.Join(GitDirectory, "logs"));
        var files = logs.Exists ? logs.GetFiles("*", SearchOption.AllDirectories) : [];
        foreach (var file in files.OrderBy(f => f.FullName, StringComparer.Ordinal))
        {
            result.AddRange($"[{Path.GetRelativePath(logs.FullName, file.FullName).Replace('\\', '/')}]", File.ReadAllText(file.FullName));
        }

        result.Add($"Loose: {GetLooseCount() > 0}, packs: {GetPackFiles("*.pack").Length}, kept: {GetPackFiles("*.keep").Length}");
        return DatePattern().Replace(string.Join('\n', result).Replace(url, "<url>", StringComparison.Ordinal), "> <date>");
    }

    public int GetLooseCount() => new DirectoryInfo(Path.Join(GitDirectory, "objects")).EnumerateDirectories("??").Sum(d => d.GetFiles().Length);

    public string[] GetPackFiles(string pattern) => Directory.GetFiles(Path.Join(GitDirectory, "objects", "pack"), pattern);

    /// <summary>Checks that Git finds everything, and that nothing temporary remains.</summary>
    public void AssertClean()
    {
        Git("fsck", "--connectivity-only");
        Assert.DoesNotContain(
            Directory.EnumerateFiles(GitDirectory, "*", SearchOption.AllDirectories).Select(Path.GetFileName),
            f => f!.EndsWith(".lock", StringComparison.Ordinal) || f.EndsWith(".keep", StringComparison.Ordinal) || f.StartsWith("tmp_", StringComparison.Ordinal));
    }

    [GeneratedRegex(@"> \d+ [+-]\d{4}")]
    private static partial Regex DatePattern();
}
