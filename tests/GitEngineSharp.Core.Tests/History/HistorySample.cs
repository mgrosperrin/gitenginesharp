using System.Globalization;
using System.IO.Pipelines;
using System.Text;
using GitEngineSharp.Objects;
using GitEngineSharp.Packs;
using GitEngineSharp.References;
using GitEngineSharp.Repositories;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.History;

/// <summary>A history made by Git, read both by Git and by GitEngineSharp.</summary>
internal sealed class HistorySample : IDisposable
{
    private readonly StringBuilder _stream = new();
    private readonly List<ObjectId> _ids = [];

    private HistorySample(GitHashAlgorithm algorithm) => Git = new TestRepository(algorithm);

    public TestRepository Git { get; }

    public GitRepository Repository { get; private set; } = null!;

    /// <summary>The commits, in the order of their creation.</summary>
    public IReadOnlyList<ObjectId> Ids => _ids;

    /// <summary>Creates a history with several roots, merges of up to four parents, equal dates and wrong ones.</summary>
    public static async Task<HistorySample> CreateRandomAsync(int seed, int count, GitHashAlgorithm algorithm = GitHashAlgorithm.Sha1, int wrongDates = 5, bool uniqueDates = false)
    {
        var random = new Random(seed);
        var result = new HistorySample(algorithm);
        for (var i = 1; i <= count; i++)
        {
            var parents = new List<int>();
            var parentCount = i == 1 || random.Next(25) == 0 ? 0 : random.Next(4) == 0 ? random.Next(2, 5) : 1;
            for (var p = 0; p < parentCount; p++)
            {
                parents.Add(Math.Max(1, i - 1 - random.Next(6)));
            }

            var date = 1700000000 + (uniqueDates ? i * 50 : i / 2 * 100) - (random.Next(100) < wrongDates ? random.Next(3000) : 0);
            var changes = Enumerable.Range(0, random.Next(3))
                .Select(_ => (Path: random.Next(4) switch { 0 => "a", 1 => "d/a", 2 => "d/e/b", _ => "d.x" }, Value: random.Next(4)));
            result.Add(date, [.. parents.Distinct()], [.. changes.Select(c => (c.Path, c.Value == 0 ? null : $"{c.Value}"))]);
        }

        await result.LoadAsync();
        return result;
    }

    /// <summary>Creates a history from the parents of each commit, whose numbers start at 1.</summary>
    public static async Task<HistorySample> CreateAsync(params (long Date, int[] Parents)[] commits)
    {
        var result = new HistorySample(GitHashAlgorithm.Sha1);
        foreach (var (date, parents) in commits)
        {
            result.Add(date, parents, []);
        }

        await result.LoadAsync();
        return result;
    }

    /// <summary>Creates a history from the parents of each commit, and the content of the file "a".</summary>
    public static async Task<HistorySample> CreateWithContentAsync(params (long Date, int[] Parents, string Content)[] commits)
    {
        var result = new HistorySample(GitHashAlgorithm.Sha1);
        foreach (var (date, parents, content) in commits)
        {
            result.Add(date, parents, [("a", content)]);
        }

        await result.LoadAsync();
        return result;
    }

    /// <summary>Creates a large history without Git, which can be very slow to create some of them.</summary>
    public static async Task<(GitRepository Repository, ObjectId[] Ids)> BuildAsync(params (long Date, int[] Parents)[] commits)
    {
        var tree = GitTree.Create([]);
        var ids = new ObjectId[commits.Length];
        var objects = new List<ObjectSource> { ObjectSource.FromObject(tree) };
        for (var i = 0; i < commits.Length; i++)
        {
            var identity = new GitIdentity("A", "a@x", DateTimeOffset.FromUnixTimeSeconds(commits[i].Date));
            var commit = GitCommit.Create(tree.Id, commits[i].Parents.Select(p => ids[p - 1]), identity, identity, $"commit {i + 1}");
            ids[i] = commit.Id;
            objects.Add(ObjectSource.FromObject(commit));
        }

        using var stream = new MemoryStream();
        var output = PipeWriter.Create(stream, new StreamPipeWriterOptions(leaveOpen: true));
        await PackWriter.WriteAsync(output, objects, GitHashAlgorithm.Sha1, TestContext.Current.CancellationToken);
        await output.CompleteAsync();
        return (await ReadPackAsync(stream.ToArray(), GitHashAlgorithm.Sha1, new HashSet<ObjectId>()), ids);
    }

    /// <summary>Reads the objects again, with the tags that Git has created.</summary>
    public async Task ReloadAsync()
    {
        Repository.Dispose();
        Repository = await ReadAllAsync();
    }

    /// <summary>Reads what a client would have if Git gave it only some commits, the others being missing.</summary>
    public async Task<GitRepository> ReadTruncatedAsync(IEnumerable<ObjectId> commits, IReadOnlySet<ObjectId> shallow)
    {
        var ids = commits.SelectMany(c => Git.Git("rev-list", "--objects", "--no-walk", $"{c}").Split('\n').Select(l => l.Split(' ')[0]));
        return await ReadAsync(string.Join('\n', ids.Distinct()) + "\n", shallow);
    }

    public void Dispose()
    {
        Repository?.Dispose();
        Git.Dispose();
    }

    private void Add(long date, int[] parents, (string Path, string? Content)[] changes)
    {
        var number = _ids.Count + 1;
        _ids.Add(default);
        _stream.Append(CultureInfo.InvariantCulture, $"{(parents.Length == 0 ? "reset refs/heads/all\n" : "")}commit refs/heads/all\nmark :{number}\ncommitter A <a@x> {date} +0000\n");
        _stream.Append(CultureInfo.InvariantCulture, $"data <<E\ncommit {number}\nE\n");
        for (var i = 0; i < parents.Length; i++)
        {
            _stream.Append(CultureInfo.InvariantCulture, $"{(i == 0 ? "from" : "merge")} :{parents[i]}\n");
        }

        foreach (var (path, content) in changes)
        {
            _stream.Append(content is null ? $"D {path}\n" : $"M 100644 inline {path}\ndata <<E\n{content}\nE\n");
        }

        _stream.Append('\n');
    }

    private async Task LoadAsync()
    {
        var marks = Path.Combine(Git.Root, "marks");
        Git.GitWithInput(Encoding.UTF8.GetBytes(_stream.ToString()), "fast-import", "--quiet", $"--export-marks={marks}");
        foreach (var line in File.ReadLines(marks))
        {
            var parts = line.Split(' ');
            _ids[int.Parse(parts[0][1..], CultureInfo.InvariantCulture) - 1] = ObjectId.Parse(parts[1]);
        }

        Repository = await ReadAllAsync();
    }

    private Task<GitRepository> ReadAllAsync() =>
        ReadAsync(Git.Git("cat-file", "--batch-all-objects", "--batch-check=%(objectname)") + "\n", new HashSet<ObjectId>());

    private async Task<GitRepository> ReadAsync(string objects, IReadOnlySet<ObjectId> shallow)
    {
        var bytes = Git.Run(Encoding.UTF8.GetBytes(objects), "pack-objects", "-q", "--stdout");
        var repository = await ReadPackAsync(bytes, _ids[0].Algorithm, shallow);
        var tags = Git.Git("for-each-ref", "--format=%(objectname) %(refname)", "refs/tags/")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split(' ')).Where(l => repository.Contains(ObjectId.Parse(l[0])));
        ((MemoryReferenceStore)repository.References).Values = tags.ToDictionary(t => new GitPath(t[1]), t => ReferenceValue.To(ObjectId.Parse(t[0])));
        return repository;
    }

    private static async Task<GitRepository> ReadPackAsync(byte[] bytes, GitHashAlgorithm algorithm, IReadOnlySet<ObjectId> shallow)
    {
        var repository = new GitRepository(algorithm);
        var pack = await ((MemoryObjectStore)repository.Objects).ReceiveAsync(PipeReader.Create(new MemoryStream(bytes)), new PackLimits(1 << 30, 1 << 30, 1 << 30, 1 << 30), TestContext.Current.CancellationToken);
        ((MemoryObjectStore)repository.Objects).Add(pack, pack.Entries.Keys, shallow);
        return repository;
    }
}
