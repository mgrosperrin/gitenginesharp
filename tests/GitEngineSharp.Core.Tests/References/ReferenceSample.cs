using GitEngineSharp.References;
using GitEngineSharp.Repositories;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.References;

/// <summary>A repository with three commits, one per ID, and its references as seen by this library.</summary>
internal sealed class ReferenceSample : IDisposable
{
    private readonly Dictionary<string, string> _variables = new()
    {
        ["GIT_CONFIG_NOSYSTEM"] = "1",
        ["GIT_COMMITTER_NAME"] = "Committer",
        ["GIT_COMMITTER_EMAIL"] = "committer@example.com",
        ["GIT_COMMITTER_DATE"] = TestRepository.Date,
    };

    public ReferenceSample(GitHashAlgorithm algorithm = GitHashAlgorithm.Sha1)
    {
        Git = new TestRepository(algorithm);
        Ids = [.. Enumerable.Range(0, 3).Select(i =>
        {
            Git.Git("commit", "-q", "--allow-empty", "-m", $"m{i}");
            return ObjectId.Parse(Git.Git("rev-parse", "HEAD"));
        })];
        _variables["GIT_CONFIG_GLOBAL"] = Path.Join(Git.Root, "empty.config");
        Store = Open();
    }

    public TestRepository Git { get; }

    public IReadOnlyList<ObjectId> Ids { get; }

    public DiskReferenceStore Store { get; private set; }

    public string GitDirectory => Path.Join(Git.Path, ".git");

    public DiskReferenceStore Open(string? path = null)
    {
        var environment = RepositoryEnvironment.Read(_variables.GetValueOrDefault) with { IsOwned = _ => true };
        return new DiskReferenceStore(DiskRepository.Open(path ?? Git.Path, new GitRepositoryOptions(), environment));
    }

    /// <summary>Takes a change of the configuration into account.</summary>
    public void Configure(string key, string value)
    {
        Git.Git("config", key, value);
        Store = Open();
    }

    public void Write(string name, string content)
    {
        var path = Path.Join(GitDirectory, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    /// <summary>All the files and directories that contain references, with their content.</summary>
    public static SortedDictionary<string, string> GetState(string gitDirectory)
    {
        var state = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in Directory.EnumerateFileSystemEntries(gitDirectory, "*", SearchOption.AllDirectories))
        {
            var name = Path.GetRelativePath(gitDirectory, path).Replace('\\', '/');
            if (name.Contains("refs", StringComparison.Ordinal) || name.EndsWith("HEAD", StringComparison.Ordinal) || name.EndsWith(".lock", StringComparison.Ordinal))
            {
                state[name] = Directory.Exists(path) ? "directory" : File.ReadAllText(path);
            }
        }

        return state;
    }

    public SortedDictionary<string, string> GetState() => GetState(GitDirectory);

    public void Dispose() => Git.Dispose();
}
