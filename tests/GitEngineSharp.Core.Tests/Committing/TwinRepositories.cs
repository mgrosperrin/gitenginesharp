using System.Runtime.Versioning;
using System.Text;
using GitEngineSharp.Core.Tests.WorkingTree;
using GitEngineSharp.Repositories;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.Committing;

/// <summary>Two repositories with the same files: this library changes one of them, Git the other, and both must remain the same.</summary>
internal sealed class TwinRepositories : IDisposable
{
    private static readonly string[] StateFiles =
    [
        "HEAD", "COMMIT_EDITMSG", "MERGE_HEAD", "MERGE_MSG", "MERGE_MODE", "SQUASH_MSG", "CHERRY_PICK_HEAD", "REVERT_HEAD", "ORIG_HEAD", "AUTO_MERGE",
        "MERGE_RR", "sequencer/todo", "logs/HEAD", "logs/refs/heads/main",
    ];

    public TwinRepositories(GitHashAlgorithm algorithm = GitHashAlgorithm.Sha1)
    {
        (Mine, Theirs) = (StatusSample.Create(algorithm), StatusSample.Create(algorithm));
        Repository = Open();
    }

    /// <summary>The one that this library changes.</summary>
    public TestRepository Mine { get; }

    /// <summary>The one that Git changes.</summary>
    public TestRepository Theirs { get; }

    public GitRepository Repository { get; private set; }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private IEnumerable<TestRepository> Both => [Mine, Theirs];

    /// <summary>Opens the first repository again, which takes a change of the configuration into account.</summary>
    public GitRepository Reopen(GitRepositoryOptions? options = null)
    {
        Repository.Dispose();
        return Repository = Open(options);
    }

    /// <summary>Runs Git in both repositories. It can fail, for example because of a conflict.</summary>
    public void Git(params string[] arguments)
    {
        var results = Both.Select(r => r.TryRun(arguments).ExitCode).ToList();
        Assert.Equal(results[1], results[0]);
    }

    public void Configure(string key, string value)
    {
        Git("config", key, value);
        Reopen();
    }

    public void Write(string path, string content) => Change(path, p => File.WriteAllText(p, content));

    /// <summary>Changes a file in both repositories, after its directory was created.</summary>
    public void Change(string path, Action<string> change)
    {
        foreach (var repository in Both)
        {
            var file = Path.Join(repository.Path, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            change(file);
        }
    }

    [UnsupportedOSPlatform("windows")]
    public void SetExecutable(string path, bool isExecutable)
    {
        foreach (var repository in Both)
        {
            File.SetUnixFileMode(
                Path.Join(repository.Path, path),
                UnixFileMode.UserRead | UnixFileMode.UserWrite | (isExecutable ? UnixFileMode.UserExecute : UnixFileMode.None));
        }
    }

    /// <summary>Adds files with both programs, which must both accept or refuse.</summary>
    /// <param name="options">The options, or null for the default ones.</param>
    /// <param name="paths">The paths, or nothing for the whole working tree.</param>
    /// <returns>Whether they accepted.</returns>
    public async Task<bool> AddAsync(GitAddOptions? options, params string[] paths)
    {
        // Git adds a tracked file that is in an ignored directory, but then fails.
        var isTracked = paths is [var path] && !Directory.Exists(Path.Join(Theirs.Path, path)) && Theirs.Git("ls-files", "-z", "--", $":(literal){path}").Split('\0').Contains(path);
        string[] force = options?.IncludesIgnoredFiles == true || isTracked ? ["-f"] : [];

        // Git can have added the other paths before it fails.
        var isAccepted = RunOrRestore("index", ["add", "-A", .. force, "--", .. paths.Select(p => $":(literal){p}")]);
        await CheckAsync(isAccepted, () => paths.Length == 0
            ? Repository.AddAllAsync(options, Token)
            : Repository.AddAsync(paths.Select(p => (GitPath)p), options, Token));
        return isAccepted;
    }

    /// <summary>Removes files with both programs, which must both accept or refuse.</summary>
    /// <returns>Whether they accepted.</returns>
    public async Task<bool> RemoveAsync(GitRemoveOptions? options, params string[] paths)
    {
        options ??= new GitRemoveOptions();
        string[] arguments = [.. options.KeepsFiles ? ["--cached"] : Array.Empty<string>(), .. options.LosesChanges ? ["-f"] : Array.Empty<string>()];
        var isAccepted = Theirs.TryRun(["rm", "-r", "-q", .. arguments, "--", .. paths.Select(p => $":(literal){p}")]).ExitCode == 0;
        await CheckAsync(isAccepted, () => Repository.RemoveAsync(paths.Select(p => (GitPath)p), options, Token));
        return isAccepted;
    }

    /// <summary>Creates a commit with both programs, which must both accept or refuse.</summary>
    /// <returns>Whether they accepted.</returns>
    public async Task<bool> CommitAsync(string? message, GitCommitOptions? options = null)
    {
        options ??= new GitCommitOptions();
        string[] arguments =
        [
            .. message is null ? ["--no-edit"] : new[] { "-m", message },
            .. options.Amends ? ["--amend"] : Array.Empty<string>(),
            .. options.AllowsEmpty ? ["--allow-empty"] : Array.Empty<string>(),
        ];

        // Git also writes the message that it refuses.
        var isAccepted = RunOrRestore("COMMIT_EDITMSG", ["commit", "-q", .. arguments]);
        await CheckAsync(isAccepted, () => Repository.CommitAsync(message, options, Token));
        return isAccepted;
    }

    /// <summary>Checks that both repositories have the same files, index, references and state.</summary>
    public void Check()
    {
        Assert.Equal(Describe(Theirs), Describe(Mine));
        var (expected, actual) = (GetStatus(Theirs), GetStatus(Mine));
        if (expected != actual)
        {
            // If the size of a file changed, Git does not look whether a conversion explains it. What the index knows about the files differs.
            Assert.Equal(GetExactStatus(Theirs), actual);
            Assert.Equal(GetExactStatus(Mine), actual);
        }
    }

    public void Dispose()
    {
        Repository.Dispose();
        Mine.Dispose();
        Theirs.Dispose();
    }

    private static string GetStatus(TestRepository repository) => repository.Git("status", "--porcelain=v2", "--ignored", "-z");

    /// <summary>Gives the status that Git finds if it must compare the content of all the files.</summary>
    private static string GetExactStatus(TestRepository repository)
    {
        repository.Environment["GIT_INDEX_FILE"] = repository.WriteIndexWithoutStamps();
        var status = GetStatus(repository);
        repository.Environment.Remove("GIT_INDEX_FILE");
        return status;
    }

    private static List<string> Describe(TestRepository repository)
    {
        var directory = Path.Join(repository.Path, ".git");
        var state = StateFiles.Where(f => File.Exists(Path.Join(directory, f)))
            .Select(f => $"{f}: {Encoding.Latin1.GetString(File.ReadAllBytes(Path.Join(directory, f)))}");
        return
        [
            .. repository.Git("ls-files", "-s", "-v", "-z").Split('\0'),
            repository.Git("for-each-ref"),
            .. state,
        ];
    }

    /// <summary>Runs Git in its repository. If it fails, gives back to a file the content that it had.</summary>
    /// <returns>Whether Git succeeded.</returns>
    private bool RunOrRestore(string name, string[] arguments)
    {
        var path = Path.Join(Theirs.Path, ".git", name);
        var before = File.Exists(path) ? File.ReadAllBytes(path) : null;
        if (Theirs.TryRun(arguments).ExitCode == 0)
        {
            return true;
        }

        if (before is null)
        {
            File.Delete(path);
        }
        else
        {
            File.WriteAllBytes(path, before);
        }

        return false;
    }

    private async Task CheckAsync(bool isAccepted, Func<Task> operation)
    {
        if (isAccepted)
        {
            await operation();
        }
        else
        {
            await Assert.ThrowsAnyAsync<GitException>(operation);
        }

        Check();
        Assert.False(File.Exists(Path.Join(Mine.Path, ".git", "index.lock")));
    }

    private GitRepository Open(GitRepositoryOptions? options = null) => Mine.OpenRepository(options);
}
