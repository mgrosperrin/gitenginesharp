using System.Globalization;
using System.IO.Compression;
using System.Text;
using GitEngineSharp.Diff;

namespace GitEngineSharp.Core.Tests.Diff;

public sealed class RenameTests
{
    private static readonly string[] _directories = ["", "a/", "b/", "a/c/", "long/directory/", "z/"];

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    // Git uses short hashes, and can take different lines for the same: with some seeds, a rename differs.
    [Theory]
    [InlineData(4, GitHashAlgorithm.Sha1)]
    [InlineData(2, GitHashAlgorithm.Sha1)]
    [InlineData(3, GitHashAlgorithm.Sha256)]
    public void Random_changes_give_the_renames_of_Git(int seed, GitHashAlgorithm algorithm)
    {
        using var sample = new TreeSample(algorithm);
        var random = new Random(seed);
        var trees = new List<Dictionary<string, TestFile>>();
        for (var i = 0; i < 150; i++)
        {
            // A few different lines give many equal similarities.
            var differentLines = random.Next(3) switch { 0 => 4, 1 => 30, _ => 100_000 };
            var files = Enumerable.Range(0, random.Next(1, 14)).Select(_ => CreateFile(random, differentLines))
                .DistinctBy(f => f.Path).ToDictionary(f => f.Path, f => f.File);
            trees.Add(files);
            trees.Add(MoveFiles(random, files, differentLines));
        }

        var ids = sample.Create(trees);
        var pairs = ids.Chunk(2).Select(c => (c[0], c[1])).ToList();
        Check(new GitDiffOptions(), "-M");
        Check(new GitDiffOptions { MinimumSimilarity = 75 }, "-M75%");
        Check(new GitDiffOptions { MinimumSimilarity = 1 }, "-M1%");
        Check(new GitDiffOptions { MinimumSimilarity = 100 }, "-M100%");
        Check(new GitDiffOptions { RenameLimit = 3 }, "-M", "-l3");
        Check(new GitDiffOptions { RenameDetection = GitRenameDetection.RenamesAndCopies }, "-C");
        Check(new GitDiffOptions { RenameDetection = GitRenameDetection.RenamesAndCopies, MinimumSimilarity = 20 }, "-C20%");
        Check(new GitDiffOptions { RenameDetection = GitRenameDetection.RenamesAndCopies, RenameLimit = 4 }, "-C", "-l4");
        Check(new GitDiffOptions { Paths = ["a", "b/"] }, "-M", "--", "a", "b/");

        // What a merge needs.
        var expected = sample.CompareWithGit(pairs, "-M", "--no-rename-empty");
        var settings = new RenameSettings(FindsCopies: false, 50, 1000, IgnoresEmptyFiles: true);
        Assert.Equal(expected, pairs.Select(p => sample.Format(Detect(sample, p.Item1, p.Item2, settings).Changes)));

        // Little memory does not change the result.
        settings = new RenameSettings(FindsCopies: true, 50, 1000);
        expected = sample.CompareWithGit(pairs, "-C");
        Assert.Equal(expected, pairs.Select(p => sample.Format(Detect(sample, p.Item1, p.Item2, settings, maxHeldLength: 300).Changes)));

        // Most of the renames and of the copies are more than a simple move.
        Assert.True(expected.Sum(e => e.Split('\n').Count(l => l.Contains(" R0", StringComparison.Ordinal))) > 100);
        Assert.True(expected.Sum(e => e.Split('\n').Count(l => l.Contains(" C0", StringComparison.Ordinal))) > 50);

        void Check(GitDiffOptions options, params string[] arguments) =>
            Assert.Equal(sample.CompareWithGit(pairs, arguments), pairs.Select(p => sample.Compare(p.Item1, p.Item2, options)));
    }

    [Fact]
    public void Many_files_with_the_same_content_are_matched_like_Git()
    {
        using var sample = new TreeSample();
        var old = Enumerable.Range(0, 150).ToDictionary(i => $"old/{i:000}", _ => (TestFile)"same\n");
        var @new = Enumerable.Range(0, 150).ToDictionary(i => $"new/{(i * 7 % 150) + 40:000}", _ => (TestFile)"same\n");
        var ids = sample.Create([old, @new]);

        Assert.Equal(sample.CompareWithGit([(ids[0], ids[1])], "-M")[0], sample.Compare(ids[0], ids[1]));
        Assert.Equal(
            sample.CompareWithGit([(ids[0], ids[1])], "-C")[0],
            sample.Compare(ids[0], ids[1], new GitDiffOptions { RenameDetection = GitRenameDetection.RenamesAndCopies }));
    }

    [Fact]
    public void Too_many_files_are_reported()
    {
        using var sample = new TreeSample();
        var old = Enumerable.Range(0, 5).ToDictionary(i => $"old{i}", i => CreateLines(i, 0));
        var @new = Enumerable.Range(0, 5).ToDictionary(i => $"new{i}", i => CreateLines(i, 1));
        old["same"] = @new["other"] = "same\n";
        var ids = sample.Create([old, @new]);

        var complete = sample.Repository.GetChanges(ids[0], ids[1], new GitDiffOptions { RenameLimit = 5 }, Cancellation);
        var unlimited = sample.Repository.GetChanges(ids[0], ids[1], new GitDiffOptions { RenameLimit = 0 }, Cancellation);
        var limited = sample.Repository.GetChanges(ids[0], ids[1], new GitDiffOptions { RenameLimit = 4 }, Cancellation);

        Assert.False(complete.IsRenameDetectionLimited);
        Assert.False(unlimited.IsRenameDetectionLimited);
        Assert.True(limited.IsRenameDetectionLimited);
        Assert.Equal(6, complete.Count(c => c.Kind == GitChangeKind.Renamed));
        Assert.Equal(6, unlimited.Count);
        Assert.Equal((11, "same", 100), (limited.Count, $"{limited.Single(c => c.Similarity > 0).Old!.Value.Path}", limited.Max(c => c.Similarity)));

        static TestFile CreateLines(int file, int first) =>
            string.Concat(Enumerable.Range(first, 20).Select(i => string.Create(CultureInfo.InvariantCulture, $"file {file} line {i}\n")));
    }

    [Theory]
    [InlineData("a\nb\n", "b\na\n", 60_000)]
    [InlineData("a\nb\n", "a\r\nb\r\n", 40_000)]
    [InlineData("a\nb\0\n", "a\r\nb\0\r\n", 0)]
    [InlineData("a\nb\nc", "a\nb\nd", 48_000)]
    [InlineData("aaaa\n", "a\n", 0)]
    [InlineData("", "", 0)]
    [InlineData("", "a", 0)]
    [InlineData("a\na\na\nb\n", "a\nc\nc\nc\n", 15_000)]
    public void Similarity_is_the_common_part_of_the_larger_content(string left, string right, int expected)
    {
        var (x, y) = (ContentFingerprint.Create(Encoding.UTF8.GetBytes(left), Cancellation), ContentFingerprint.Create(Encoding.UTF8.GetBytes(right), Cancellation));

        Assert.Equal(expected, ContentFingerprint.Compare(x, y, 0));
        Assert.Equal(expected, ContentFingerprint.Compare(y, x, 0));
    }

    [Fact]
    public void Long_line_is_cut_into_pieces()
    {
        var line = string.Concat(Enumerable.Range(0, 64).Select(i => $"{i:0000}"));
        var (x, y) = (ContentFingerprint.Create(Encoding.UTF8.GetBytes(line), Cancellation), ContentFingerprint.Create(Encoding.UTF8.GetBytes("x" + line[1..]), Cancellation));

        Assert.Equal(45_000, ContentFingerprint.Compare(x, y, 30_000));
    }

    [Fact]
    public void Files_whose_sizes_are_too_different_or_too_large_are_not_read()
    {
        using var sample = new TreeSample();
        var small = sample.Git.GitWithInput("1\n"u8, "hash-object", "-w", "--stdin");

        // Only the size of these files can be read.
        var large = CreateIncompleteBlob(sample, '1', 1_100_000_000);
        var other = CreateIncompleteBlob(sample, '2', 1_000_000_000);
        var medium = CreateIncompleteBlob(sample, '3', 1000);
        var tree = CreateTree(sample, "small", small);

        foreach (var name in new[] { "added", "directory/small" })
        {
            foreach (var added in new[] { large, medium })
            {
                var different = sample.Repository.GetChanges(tree, CreateTree(sample, name, added), cancellationToken: Cancellation);
                Assert.Equal(2, different.Count);
                Assert.False(different.IsRenameDetectionLimited);
            }

            var similar = sample.Repository.GetChanges(CreateTree(sample, "small", other), CreateTree(sample, name, large), cancellationToken: Cancellation);
            Assert.Equal(2, similar.Count);
            Assert.True(similar.IsRenameDetectionLimited);
            Assert.Equal(
                GitChangeKind.Renamed,
                Assert.Single(sample.Repository.GetChanges(CreateTree(sample, "small", large), CreateTree(sample, name, large), cancellationToken: Cancellation)).Kind);
        }
    }

    [Fact]
    public void Memory_does_not_depend_on_repeated_lines_and_stays_close_to_the_size_of_the_others()
    {
        var numbers = new byte[9 * 1_000_000];
        for (var i = 0; i < 1_000_000; i++)
        {
            Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{i:00000000}\n"), numbers.AsSpan(9 * i));
        }

        var repeated = new byte[numbers.Length];
        repeated.AsSpan().Fill((byte)'\n');

        Assert.InRange(Measure(numbers, 1_000_000), 1, 5 * numbers.Length);
        Assert.InRange(Measure(repeated, 1), 1, 100_000);

        static long Measure(byte[] content, int pieces)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            var fingerprint = ContentFingerprint.Create(content, Cancellation);
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.InRange(fingerprint.Size, 8 * (pieces - 100), (8 * pieces) + 100);
            Assert.Equal(ContentFingerprint.MaxScore, ContentFingerprint.Compare(fingerprint, fingerprint, 1));
            return allocated;
        }
    }

    [Fact]
    public void Reading_a_content_can_be_canceled()
    {
        using var source = new CancellationTokenSource();
        source.Cancel();

        Assert.Throws<OperationCanceledException>(() => ContentFingerprint.Create("a"u8, source.Token));
    }

    [Fact]
    public void Invalid_options_are_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new GitDiffOptions { RenameDetection = (GitRenameDetection)3 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new GitDiffOptions { RenameDetection = (GitRenameDetection)(-1) });
        Assert.Throws<ArgumentOutOfRangeException>(() => new GitDiffOptions { MinimumSimilarity = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new GitDiffOptions { MinimumSimilarity = 101 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new GitDiffOptions { RenameLimit = -1 });
    }

    [Fact]
    public void Missing_content_is_an_error_only_if_it_is_needed()
    {
        using var sample = new TreeSample();
        var ids = sample.Create([new Dictionary<string, TestFile> { ["a"] = "1\n2\n3\n" }, new Dictionary<string, TestFile> { ["b"] = "1\n2\n4\n" }]);
        var blob = sample.Git.Git("rev-parse", $"{ids[1]}:b");
        var tree = ObjectId.Parse(sample.Git.GitWithInput(
            Encoding.UTF8.GetBytes($"100644 blob {new string('1', blob.Length)}\tb\n"), "mktree", "--missing"));

        Assert.Equal(2, sample.Repository.GetChanges(ids[0], tree, new GitDiffOptions { MinimumSimilarity = 100 }, Cancellation).Count);
        Assert.Throws<GitObjectNotFoundException>(() => sample.Repository.GetChanges(ids[0], tree, cancellationToken: Cancellation));
    }

    /// <summary>Writes the file of a blob whose content is missing after its size.</summary>
    private static string CreateIncompleteBlob(TreeSample sample, char digit, long length)
    {
        var id = new string(digit, 40);
        var directory = Directory.CreateDirectory(Path.Join(sample.Git.Path, ".git", "objects", id[..2]));
        using var file = File.Create(Path.Join(directory.FullName, id[2..]));
        using var compressed = new ZLibStream(file, CompressionLevel.Fastest);
        compressed.Write(Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"blob {length}\0")));
        return id;
    }

    /// <summary>Creates a tree of a single file, at the root or in a directory.</summary>
    private static ObjectId CreateTree(TreeSample sample, string path, string blob)
    {
        var parts = path.Split('/');
        var tree = Make($"100644 blob {blob}\t{parts[^1]}\n");
        return ObjectId.Parse(parts.Length == 1 ? tree : Make($"040000 tree {tree}\t{parts[0]}\n"));

        string Make(string entry) => sample.Git.GitWithInput(Encoding.UTF8.GetBytes(entry), "mktree", "--missing");
    }

    private static (IReadOnlyList<GitFileChange> Changes, bool IsLimited) Detect(
        TreeSample sample, ObjectId old, ObjectId @new, RenameSettings settings, long maxHeldLength = long.MaxValue)
    {
        var changes = sample.Repository.GetChanges(old, @new, new GitDiffOptions { RenameDetection = GitRenameDetection.None }, Cancellation);
        var detector = new RenameDetector(sample.Repository, settings, maxHeldLength);
        return (detector.Detect(changes, Cancellation), detector.IsLimited);
    }

    private static (string Path, TestFile File) CreateFile(Random random, int differentLines)
    {
        var lines = Enumerable.Range(0, random.Next(20)).Select(_ => CreateLine(random, differentLines)).ToList();
        var mode = random.Next(12) switch { 0 => "120000", 1 or 2 => "100755", _ => "100644" };
        return (CreatePath(random), new TestFile(mode, Join(lines)));
    }

    private static string CreatePath(Random random) => _directories[random.Next(_directories.Length)] + "fghijk"[random.Next(6)];

    /// <summary>Renames, copies, edits and deletes some files.</summary>
    private static Dictionary<string, TestFile> MoveFiles(Random random, Dictionary<string, TestFile> files, int differentLines)
    {
        var result = new Dictionary<string, TestFile>();
        foreach (var (path, file) in files.OrderBy(_ => random.Next()))
        {
            for (var copies = random.Next(5) switch { 0 => 0, 1 => 2, _ => 1 }; copies > 0; copies--)
            {
                result.TryAdd(random.Next(4) == 0 ? path : CreatePath(random), Edit(random, file, differentLines));
            }
        }

        if (random.Next(2) == 0)
        {
            var (path, file) = CreateFile(random, differentLines);
            result.TryAdd(path, file);
        }

        return result;
    }

    private static TestFile Edit(Random random, TestFile file, int differentLines)
    {
        var lines = Encoding.Latin1.GetString(file.Content).Split('\n')[..^1].ToList();
        for (var i = random.Next(3) == 0 ? 0 : random.Next(8); i > 0; i--)
        {
            var index = random.Next(lines.Count + 1);
            if (random.Next(2) == 0 && index < lines.Count)
            {
                lines.RemoveAt(index);
            }
            else
            {
                lines.Insert(index, CreateLine(random, differentLines));
            }
        }

        return file with { Content = Join(lines), Mode = random.Next(10) == 0 ? "100755" : file.Mode };
    }

    /// <summary>A line of any length. Some are cut into pieces, end with a carriage return or have a NUL.</summary>
    private static string CreateLine(Random random, int differentLines)
    {
        var line = string.Create(CultureInfo.InvariantCulture, $"line {random.Next(differentLines)}");
        return random.Next(20) switch
        {
            0 => line + "\r",
            1 => "\r" + line + "\r\r",
            2 => string.Concat(Enumerable.Repeat(line, random.Next(5, 30))),
            3 when random.Next(5) == 0 => line + "\0",
            4 => "",
            _ => line,
        };
    }

    // Git before version 2.44 ignores a last line without a line feed.
    private static byte[] Join(List<string> lines) => Encoding.Latin1.GetBytes(string.Concat(lines.Select(l => l + "\n")));
}
