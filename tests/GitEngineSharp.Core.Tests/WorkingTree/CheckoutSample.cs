using System.Text;
using GitEngineSharp.Core.Tests.Staging;
using GitEngineSharp.Repositories;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.WorkingTree;

/// <summary>Changes the files of a test repository, and compares the result with that of Git.</summary>
internal static class CheckoutSample
{
    public static CancellationToken Token => IndexSample.Token;

    /// <summary>Creates a repository in which this library and Git use the same identity.</summary>
    public static TestRepository Create(GitHashAlgorithm algorithm = GitHashAlgorithm.Sha1)
    {
        var git = StatusSample.Create(algorithm);
        git.Git("config", "user.name", "Committer");
        git.Git("config", "user.email", "committer@example.com");

        // A copy of a file is then the same file for Git.
        git.Git("config", "core.trustctime", "false");
        git.Git("config", "core.checkStat", "minimal");

        // Only examples, which would be copied each time.
        Directory.Delete(Path.Join(git.Path, ".git", "hooks"), recursive: true);
        return git;
    }

    /// <summary>
    /// Runs Git on a copy and this library on the repository, and checks that both give the same thing, or that both refuse and change nothing.
    /// </summary>
    /// <returns>The error, or null.</returns>
    public static async Task<GitException?> CompareWithGitAsync(this TestRepository git, Func<GitRepository, Task> operation, params string[] arguments)
    {
        var twin = Path.Join(git.Root, $"twin-{Guid.NewGuid()}");
        Copy(git.Path, twin);
        var before = git.Describe();
        var (exitCode, _) = git.TryRun(["-C", twin, .. arguments]);
        using var repository = git.OpenRepository();
        try
        {
            await operation(repository);
        }
        catch (GitException e)
        {
            Assert.NotEqual(0, exitCode);
            Assert.Equal(before, git.Describe());
            return e;
        }

        Assert.Equal(0, exitCode);
        Assert.Equal(git.Describe(twin), git.Describe());
        Assert.Equal(git.Git("-C", twin, "ls-files", "--resolve-undo"), git.Git("ls-files", "--resolve-undo"));
        Assert.Equal(git.Git("-C", twin, "status", "--porcelain"), git.Git("status", "--porcelain"));
        return null;
    }

    /// <summary>Checks that an operation fails without changing anything.</summary>
    public static async Task<T> AssertRefusedAsync<T>(this TestRepository git, Func<Task> operation)
        where T : Exception
    {
        var before = git.Describe();
        var error = await Assert.ThrowsAnyAsync<T>(operation);
        Assert.Equal(before, git.Describe());
        Assert.False(File.Exists(Path.Join(git.Path, ".git", "index.lock")));
        return error;
    }

    public static GitRepository OpenRepository(string path, string root, GitRepositoryOptions? options = null)
    {
        var environment = RepositoryEnvironment.Read(
            name => name switch { "GIT_CONFIG_NOSYSTEM" or "GIT_ATTR_NOSYSTEM" => "1", "GIT_CONFIG_GLOBAL" => Path.Join(root, "empty.config"), _ => null });
        return GitRepository.Open(path, options, environment with { IsOwned = _ => true });
    }

    public static ObjectId Resolve(this TestRepository git, string name) => ObjectId.Parse(git.Git("rev-parse", name));

    public static ObjectId Commit(this TestRepository git, params (string Path, string? Content)[] files)
    {
        foreach (var (path, content) in files)
        {
            if (content is null)
            {
                git.Git("rm", "-q", "-r", "--", path);
            }
            else
            {
                git.WriteFile(path, content);
            }
        }

        git.Git("add", "-A");
        git.Git("commit", "-q", "--allow-empty", "-m", "commit");
        return git.Resolve("HEAD");
    }

    /// <summary>Copies a directory with the dates of its files.</summary>
    public static void Copy(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var item in new DirectoryInfo(source).EnumerateFileSystemInfos())
        {
            var path = Path.Join(destination, item.Name);
            if (item.LinkTarget is { } target)
            {
                File.CreateSymbolicLink(path, target);
            }
            else if (item is FileInfo file)
            {
                file.CopyTo(path);
                if (!file.IsReadOnly)
                {
                    File.SetLastWriteTimeUtc(path, file.LastWriteTimeUtc);
                }
            }
            else
            {
                Copy(item.FullName, path);
            }
        }
    }

    /// <summary>Describes all that an operation can change: the files, the index, the references, their logs and the state of a merge.</summary>
    public static string Describe(this TestRepository git, string? path = null)
    {
        path ??= git.Path;
        var result = new StringBuilder();
        DescribeFiles(path, "", result);
        foreach (var arguments in new[]
        {
            new[] { "ls-files", "-s", "-v" }, ["for-each-ref"], ["symbolic-ref", "-q", "HEAD"], ["rev-parse", "-q", "--verify", "HEAD"],
        })
        {
            result.Append('\n').AppendJoin(' ', arguments).Append('\n').Append(git.TryRun(["-C", path, .. arguments]).Output);
        }

        var directory = new DirectoryInfo(Path.Join(path, ".git"));
        foreach (var file in directory.EnumerateFiles().Where(f => f.Name is not ("index" or "COMMIT_EDITMSG" or "packed-refs")).OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            result.Append(file.Name).Append('\n').Append(File.ReadAllText(file.FullName));
        }

        var logs = Directory.CreateDirectory(Path.Join(path, ".git", "logs"));
        foreach (var log in logs.EnumerateFiles("*", SearchOption.AllDirectories).OrderBy(f => f.FullName, StringComparer.Ordinal))
        {
            result.Append(log.Name).Append('\n');
            foreach (var line in File.ReadLines(log.FullName))
            {
                // Without the date.
                result.Append(line[..line.IndexOf('>', StringComparison.Ordinal)]).Append(line[line.IndexOf('\t', StringComparison.Ordinal)..]).Append('\n');
            }
        }

        return result.ToString();
    }

    public static string DescribeFiles(string path)
    {
        var result = new StringBuilder();
        DescribeFiles(path, "", result);
        return result.ToString();
    }

    private static void DescribeFiles(string directory, string prefix, StringBuilder result)
    {
        foreach (var item in new DirectoryInfo(directory).EnumerateFileSystemInfos().OrderBy(i => i.Name, StringComparer.Ordinal))
        {
            var name = prefix + item.Name;
            if (item.LinkTarget is { } target)
            {
                result.Append(name).Append(" -> ").Append(target).Append('\n');
            }
            else if (item is FileInfo file)
            {
                var isExecutable = !OperatingSystem.IsWindows() && file.UnixFileMode.HasFlag(UnixFileMode.UserExecute);
                result.Append(name).Append(isExecutable ? "* " : " ").Append(Convert.ToHexString(File.ReadAllBytes(file.FullName))).Append('\n');
            }
            else if (name != ".git")
            {
                result.Append(name).Append("/\n");
                DescribeFiles(item.FullName, name + "/", result);
            }
        }
    }
}
