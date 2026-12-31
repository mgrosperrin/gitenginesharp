using System.Text;
using GitEngineSharp.Core.Tests.Diff;
using GitEngineSharp.Merging;

namespace GitEngineSharp.Core.Tests.Merging;

public sealed class DirectoryRenameTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Random_moves_of_directories_give_the_paths_of_Git(int seed)
    {
        using var sample = new TreeSample();
        var random = new Random(seed);
        var trees = Enumerable.Range(0, 200).SelectMany(_ => CreateMerge(random)).ToList();
        var ids = sample.Create(trees);
        var statuses = new List<DirectoryMoveStatus>();
        var splits = 0;
        for (var i = 0; i < ids.Length; i += 3)
        {
            var (@base, ours, theirs) = (ids[i], ids[i + 1], ids[i + 2]);
            var (exitCode, output) = sample.Git.TryRun(
                "-c", "merge.directoryRenames=true", "merge-tree", "--write-tree", "--messages", $"--merge-base={@base}", $"{ours}", $"{theirs}");
            Assert.True(exitCode is 0 or 1, output);

            var (ourSide, theirSide) = (new Side(sample, @base, trees[i], ours, trees[i + 1]), new Side(sample, @base, trees[i], theirs, trees[i + 2]));
            var (ourRenames, theirRenames) = DirectoryRenames.Find(ourSide.GetChanges(theirSide), theirSide.GetChanges(ourSide), Cancellation);
            var undecided = ourRenames.Undecided.Concat(theirRenames.Undecided).Select(d => $"{d}").Order(StringComparer.Ordinal).ToList();
            Assert.Equal(GetSubjects(output, "CONFLICT (directory rename split): Unclear where to rename ", " to; "), undecided);
            splits += undecided.Count;

            var moves = DirectoryMove.Find(ourSide.New, ourRenames, theirSide.New, theirRenames, ourSide.IsInTheWay)
                .Concat(DirectoryMove.Find(theirSide.New, theirRenames, ourSide.New, ourRenames, theirSide.IsInTheWay)).ToList();
            statuses.AddRange(moves.Select(m => m.Status));

            // The messages tell what Git did with each file.
            Assert.Equal(GetSubjects(output, "Path updated: ", "."), moves.Where(m => m.Status == DirectoryMoveStatus.Moved)
                .Select(m => $"{m.Path} -> {m.NewPath}").Order(StringComparer.Ordinal));
            Assert.Equal(GetSubjects(output, "WARNING: Avoiding applying ", ","), moves.Where(m => m.Status == DirectoryMoveStatus.RenamedAgain)
                .Select(m => $"{m.Path}").Order(StringComparer.Ordinal));
            Assert.Equal(
                GetSubjects(output, "CONFLICT (implicit dir rename): Existing file/dir at ", " in the way"),
                moves.Where(m => m.Status == DirectoryMoveStatus.InTheWay).Select(m => $"{m.NewPath}").Distinct().Order(StringComparer.Ordinal));
            Assert.Equal(
                GetSubjects(output, "CONFLICT (implicit dir rename): Cannot map more than one path to ", ";"),
                moves.Where(m => m.Status == DirectoryMoveStatus.SeveralFiles).Select(m => $"{m.NewPath}").Distinct().Order(StringComparer.Ordinal));
        }

        Assert.All(Enum.GetValues<DirectoryMoveStatus>(), s => Assert.Contains(s, statuses));
        Assert.True(splits > 3);
    }

    /// <summary>The parts of the messages that vary, sorted. For a file that moved, both paths.</summary>
    private static List<string> GetSubjects(string output, string start, string end) =>
        [.. output.Split('\n').Where(l => l.StartsWith(start, StringComparison.Ordinal)).Select(line =>
        {
            var rest = line[start.Length..];
            if (start.StartsWith("Path", StringComparison.Ordinal))
            {
                var oldPath = rest.Split(' ') is [_, "renamed", "to", var renamed, ..] ? renamed : rest.Split(' ')[0];
                return $"{oldPath} -> {rest[(rest.LastIndexOf(' ') + 1)..^1]}";
            }

            return start.StartsWith("WARNING", StringComparison.Ordinal)
                ? rest.Split(" rename to ")[1].Split(", because")[0]
                : rest[..rest.IndexOf(end, StringComparison.Ordinal)];
        }).Order(StringComparer.Ordinal)];

    /// <summary>A base, then two versions in which directories move and files are added.</summary>
    private static Dictionary<string, TestFile>[] CreateMerge(Random random)
    {
        string[] directories = ["x", "x/s", "x/s/t", "y", "y/s", "z"];
        var number = 0;
        var files = directories.Where(_ => random.Next(4) > 0)
            .SelectMany(d => Enumerable.Range(0, random.Next(1, 4)).Select(_ => $"{d}/f{number++}"))
            .Append("root").ToDictionary(p => p, p => (TestFile)$"{p}\n");
        return [files, Change(), Change()];

        Dictionary<string, TestFile> Change()
        {
            var moves = directories.Where(_ => random.Next(5) < 2)
                .ToDictionary(d => d, _ => random.Next(6) switch { 0 => "", 1 or 5 => "p/", 2 => "q/s/", 3 => "p/s/", _ => directories[random.Next(directories.Length)] + "/" });
            var result = new Dictionary<string, TestFile>();
            foreach (var (path, file) in files)
            {
                // The deepest directory that moves decides. Some files go elsewhere.
                var moved = moves.Keys.Where(d => path.StartsWith(d + "/", StringComparison.Ordinal)).MaxBy(d => d.Length);
                var newPath = moved is null ? path : moves[moved] + path[(moved.Length + 1)..];
                result[moved is not null && random.Next(6) == 0 ? "r/" + path.Split('/')[^1] : newPath] = file;
            }

            for (var i = random.Next(8); i > 0; i--)
            {
                var directory = random.Next(5) switch { 0 => "p", 1 => "q/s", _ => directories[random.Next(directories.Length)] };
                var path = $"{directory}/{(random.Next(5) == 0 ? "new/" : "")}n{random.Next(2)}";
                result.TryAdd(path, $"added {number++}\n");
            }

            return result;
        }
    }

    /// <summary>What a merge knows about one of the two versions.</summary>
    private sealed class Side
    {
        private readonly IReadOnlyList<GitFileChange> _changes;
        private readonly HashSet<GitPath> _paths;
        private readonly HashSet<GitPath> _removed;
        private readonly HashSet<GitPath> _added;

        public Side(TreeSample sample, ObjectId @base, Dictionary<string, TestFile> baseFiles, ObjectId id, Dictionary<string, TestFile> files)
        {
            _changes = sample.Repository.GetChanges(@base, id, cancellationToken: Cancellation);
            var directories = GetDirectories(files);
            _paths = [.. files.Keys.Select(GitPath.FromString), .. directories];
            _removed = [.. GetDirectories(baseFiles).Except(directories)];
            _added = [.. files.Keys.Except(baseFiles.Keys).Select(GitPath.FromString)];
            New = [.. _changes.Where(c => c.Kind is GitChangeKind.Added or GitChangeKind.Renamed).Select(c => c.Path)];
        }

        public List<GitPath> New { get; }

        public MergeSideChanges GetChanges(Side other) => new(_changes, _removed, [.. _added.Except(other._added)]);

        public bool IsInTheWay(GitPath path, GitPath newPath) => _paths.Contains(newPath);

        private static HashSet<GitPath> GetDirectories(Dictionary<string, TestFile> files)
        {
            var result = new HashSet<GitPath>();
            foreach (var path in files.Keys)
            {
                for (var directory = GitPath.FromString(path).GetDirectory(); !directory.IsEmpty; directory = directory.GetDirectory())
                {
                    result.Add(directory);
                }
            }

            return result;
        }
    }
}
