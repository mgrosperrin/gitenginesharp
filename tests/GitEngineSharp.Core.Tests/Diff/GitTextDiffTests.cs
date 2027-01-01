using System.Buffers;
using GitEngineSharp.Diff;

namespace GitEngineSharp.Core.Tests.Diff;

public class GitTextDiffTests
{
    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("", "")]
    [InlineData("a\nb\n", "a\nb\n")]
    [InlineData("a", "a")]
    public void Identical_contents_have_no_change(string old, string @new)
    {
        var diff = Compare(old, @new);

        Assert.Empty(diff.Changes);
        Assert.Equal("", DiffCorpus.GetHunks(diff));
    }

    [Fact]
    public void Changes_stay_in_place_after_too_many_moves()
    {
        // Each time, the removed line can move by 4 lines up and by 5 lines down.
        var placer = new ChangePlacer(new int[10], new int[9], text: null);
        var change = new GitLineChange(4, 1, 4, 0);
        Assert.Equal(new GitLineChange(9, 1, 9, 0), Assert.Single(placer.Place([change], TestContext.Current.CancellationToken)));
        for (var i = 0; i < 100; i++)
        {
            placer.Place([change], TestContext.Current.CancellationToken);
        }

        Assert.Equal(change, Assert.Single(placer.Place([change], TestContext.Current.CancellationToken)));
    }

    [Fact]
    public void Changes_are_ranges_of_lines()
    {
        var diff = Compare("a\nb\nc\nd\ne\nf\n", "a\nB\nC\nd\nx\ne\n");

        Assert.Equal([new(1, 2, 1, 2), new(4, 0, 4, 1), new(5, 1, 6, 0)], diff.Changes);
    }

    [Theory]
    [InlineData("", "a\n", "@@ -0,0 +1 @@\n+a\n")]
    [InlineData("a\nb\n", "", "@@ -1,2 +0,0 @@\n-a\n-b\n")]
    [InlineData("a", "a\n", "@@ -1 +1 @@\n-a\n\\ No newline at end of file\n+a\n")]
    [InlineData("a\nb", "c\nb", "@@ -1,2 +1,2 @@\n-a\n+c\n b\n\\ No newline at end of file\n")]
    [InlineData("a\r\n", "a\n", "@@ -1 +1 @@\n-a\r\n+a\n")]
    [InlineData("a\nb\n", "c\nd\ne\n", "@@ -1,2 +1,3 @@\n-a\n-b\n+c\n+d\n+e\n")]
    public void Hunks_have_the_unified_format(string old, string @new, string expected) =>
        Assert.Equal(expected, DiffCorpus.GetHunks(Compare(old, @new)));

    [Theory]
    [InlineData(6, 1)]
    [InlineData(7, 2)]
    public void Changes_share_a_hunk_when_their_contexts_touch(int linesBetween, int expectedHunks)
    {
        var middle = string.Concat(Enumerable.Range(0, linesBetween).Select(i => $"{i}\n"));

        var hunks = DiffCorpus.GetHunks(Compare($"a\n{middle}b\n", $"A\n{middle}B\n"));

        Assert.Equal(expectedHunks, hunks.Split("@@ -").Length - 1);
    }

    [Fact]
    public void Largest_context_gives_the_whole_content() =>
        Assert.Equal("@@ -1,3 +1,3 @@\n a\n-b\n+B\n c\n", DiffCorpus.GetHunks(Compare("a\nb\nc\n", "a\nB\nc\n"), int.MaxValue));

    [Fact]
    public void Negative_context_is_refused() =>
        Assert.Throws<ArgumentOutOfRangeException>(
            () => Compare("a", "b").WriteHunks(new ArrayBufferWriter<byte>(), -1, CancellationToken));

    [Theory]
    [InlineData(7_999, true)]
    [InlineData(8_000, false)]
    public void Content_with_a_nul_near_its_start_is_binary(int position, bool expected)
    {
        var content = new byte[position + 1];
        content.AsSpan(0, position).Fill((byte)'a');
        using var corpus = new DiffCorpus([(content, "b"u8.ToArray())]);

        Assert.Equal(expected, GitTextDiff.IsBinary(content));
        Assert.Equal(expected, corpus.GetHunksFromGit()[0].Length == 0);
    }

    [Fact]
    public void Content_larger_than_512_MB_is_binary()
    {
        // The memory is reserved, but the system does not have to provide what is never read or written.
        var content = GC.AllocateUninitializedArray<byte>((512 * 1024 * 1024) + 1);
        content.AsSpan(0, 8_000).Fill((byte)'a');

        Assert.True(GitTextDiff.IsBinary(content));
        Assert.False(GitTextDiff.IsBinary(content.AsSpan(..^1)));
        Assert.Throws<ArgumentException>(() => GitTextDiff.Compare(content, default, cancellationToken: CancellationToken));
        Assert.Throws<ArgumentException>(() => GitTextDiff.Compare(default, content, cancellationToken: CancellationToken));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Changes_lead_from_one_content_to_the_other_and_are_the_smallest(bool useIndentation)
    {
        var random = new RandomText(1);
        for (var i = 0; i < 2_000; i++)
        {
            var (old, @new) = random.CreateLetters();
            var changes = GitTextDiff.Compare(old, @new, GitWhitespaceOptions.None, useIndentation, LineAlgorithm.Shortest, CancellationToken).Changes;

            var oldLines = Split(old);
            var newLines = Split(@new);
            var (nextOld, nextNew) = (0, 0);
            foreach (var change in changes.Append(new(oldLines.Length, 0, newLines.Length, 0)))
            {
                Assert.Equal(oldLines[nextOld..change.OldStart], newLines[nextNew..change.NewStart]);
                Assert.True(change.OldStart > nextOld || nextOld == 0 || change.OldStart == oldLines.Length);
                (nextOld, nextNew) = (change.OldStart + change.OldCount, change.NewStart + change.NewCount);
            }

            Assert.Equal(
                oldLines.Length + newLines.Length - (2 * CountCommonLines(oldLines, newLines)),
                changes.Sum(c => c.OldCount + c.NewCount));
        }
    }

    [Fact]
    public void Git_applies_the_patches()
    {
        var random = new RandomText(2);
        List<(byte[] Old, byte[] New)> pairs =
        [
            .. Enumerable.Range(0, 400).Select(i => (i % 3) switch
            {
                0 => random.CreateLetters(),
                1 => random.CreateCode(),
                _ => random.CreateWhitespace(),
            }),
            ("a\nb\nc"u8.ToArray(), "a\nb\nc\n"u8.ToArray()),
            (random.CreateLines(3_000, 1_000), random.CreateLines(3_000, 1_000)),
        ];
        using var corpus = new DiffCorpus(pairs);

        foreach (var contextLines in new[] { 3, 1, 0 })
        {
            var hunks = pairs.Select(p => DiffCorpus.GetHunks(Compare(p.Old, p.New), contextLines)).ToList();

            // Without context, Git asks to confirm that the patch applies by its line numbers only.
            var applied = corpus.Apply(hunks, contextLines == 0 ? ["--unidiff-zero"] : []);

            Assert.Equal(pairs.Select(p => p.New), applied);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Hunks_are_nearly_always_those_of_git(bool useIndentation)
    {
        var random = new RandomText(3);
        var pairs = Enumerable.Range(0, 400).Select(_ => random.CreateCode()).ToList();
        using var corpus = new DiffCorpus(pairs);

        var expected = corpus.GetHunksFromGit(useIndentation ? "--indent-heuristic" : "--no-indent-heuristic");
        var actual = pairs.Select(p => DiffCorpus.GetHunks(
            GitTextDiff.Compare(p.Old, p.New, GitWhitespaceOptions.None, useIndentation, LineAlgorithm.Shortest, CancellationToken)));

        // Several results are often equally right. This guards the choices that were made to give the same one as Git.
        var same = expected.Zip(actual).Count(p => p.First == p.Second);
        TestContext.Current.TestOutputHelper!.WriteLine($"{same} of {pairs.Count}");
        Assert.InRange(same, pairs.Count * 9 / 10, pairs.Count);
    }

    [Fact]
    public void Histogram_gives_the_hunks_of_git()
    {
        var random = new RandomText(5);
        var pairs = Enumerable.Range(0, 1_500).Select(i => i % 2 == 0 ? random.CreateCode() : random.CreateLetters()).ToList();
        pairs.AddRange(Enumerable.Range(60, 8).Select(CreateFrequentLine));
        using var corpus = new DiffCorpus(pairs);

        var expected = corpus.GetHunksFromGit("--histogram", "--no-indent-heuristic");
        var actual = pairs.Select(p => DiffCorpus.GetHunks(
            GitTextDiff.Compare(p.Old, p.New, GitWhitespaceOptions.None, useIndentation: false, LineAlgorithm.Histogram, CancellationToken))).ToList();

        if (corpus.ComparesMovedLines)
        {
            Assert.Equal(expected, actual);
        }

        Assert.InRange(expected.Zip(actual).Count(p => p.First == p.Second), pairs.Count * 98 / 100, pairs.Count);

        // A line that is the only common one, and that is repeated about as much as what the algorithm accepts.
        static (byte[] Old, byte[] New) CreateFrequentLine(int count) => (
            DiffCorpus.Latin1(string.Concat(Enumerable.Range(0, count).Select(i => $"a{i}\nx\n"))),
            DiffCorpus.Latin1(string.Concat(Enumerable.Range(0, 5).Select(i => $"x\nb{i}\nb\n"))));
    }

    [Theory]
    [InlineData(1_000_000, 0)] // Nothing in common.
    [InlineData(200_000, 2)] // Little order in common, but the same few lines everywhere.
    [InlineData(200_000, 200_000)] // The same lines, each one once, in another order.
    public void Large_contents_without_much_in_common_take_bounded_time_and_memory(int count, int differentLines)
    {
        var random = new RandomText(4);
        var (old, @new) = differentLines switch
        {
            0 => (random.CreateLines(count, 1_000), DiffCorpus.Latin1(string.Concat(Enumerable.Repeat("x\ny\n", count / 2)))),
            2 => (random.CreateLines(count, 2), random.CreateLines(count, 2)),
            _ => (random.Shuffle(count), random.Shuffle(count)),
        };

        // About two seconds for the slowest. Without a bound, the last one would take several minutes.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var diff = GitTextDiff.Compare(old, @new, cancellationToken: timeout.Token);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

        Assert.NotEmpty(diff.Changes);
        Assert.InRange(allocated, 0, 200L * 2 * count);
    }

    [Fact]
    public void Many_parts_without_rare_lines_take_bounded_memory()
    {
        // Each part between two unique lines has only a line that is too frequent in common.
        var old = CreateParts("x\nx\nx\n");
        var @new = CreateParts("x\nx\ny\n");
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var diff = GitTextDiff.Compare(old, @new, GitWhitespaceOptions.None, useIndentation: false, LineAlgorithm.Histogram, CancellationToken);

        Assert.NotEmpty(diff.Changes);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocatedBefore, 0, 200_000_000);

        static byte[] CreateParts(string lines) => DiffCorpus.Latin1(string.Concat(Enumerable.Range(0, 3_000).Select(
            i => $"start {i}\n{string.Concat(Enumerable.Range(0, 100).Select(j => $"{i} {j} {lines.Length + lines[^2]}\n"))}{string.Concat(Enumerable.Repeat(lines, 30))}")));
    }

    [Fact]
    public void Changes_that_can_all_move_take_bounded_time()
    {
        // Each removed line can move over all those that surround it, until it meets the next one.
        var old = DiffCorpus.Latin1(string.Concat(Enumerable.Repeat("a\nb\n", 100_000)));
        var @new = DiffCorpus.Latin1(string.Concat(Enumerable.Repeat("a\nb\na\n", 60_000)));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));

        Assert.NotEmpty(GitTextDiff.Compare(old, @new, cancellationToken: timeout.Token).Changes);
    }

    [Theory]
    [InlineData(" ", 198)] // Long indentations.
    [InlineData("", 0)] // One long run of blank lines.
    public void Change_with_many_places_takes_bounded_time(string character, int width)
    {
        const int count = 500_000;
        var line = string.Concat(Enumerable.Repeat(character, width)) + "\n";
        var @new = DiffCorpus.Latin1(string.Concat(Enumerable.Repeat(line, count + 1)));

        // Less than one second. Examining the surroundings of each place again took ten.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var diff = GitTextDiff.Compare(@new.AsMemory(line.Length), @new, cancellationToken: timeout.Token);

        Assert.Equal(1, Assert.Single(diff.Changes).NewCount);
    }

    [Fact]
    public void Placing_changes_can_be_canceled_while_it_reads_the_text()
    {
        using var source = new CancellationTokenSource();
        using var content = new CancelingMemory("a\na\na\na\n"u8.ToArray(), source);
        var lines = new LineSet(content.Memory, [2, 4, 6, 8]);
        var placer = new ChangePlacer([0, 0, 0], [0, 0, 0, 0], (lines, lines));

        Assert.Throws<OperationCanceledException>(() => placer.Place([new(0, 0, 0, 1)], source.Token));
        Assert.Equal(1, content.ReadCount);
    }

    [Fact]
    public void Comparison_and_writing_can_be_canceled()
    {
        var canceled = new CancellationToken(canceled: true);

        Assert.Throws<OperationCanceledException>(
            () => GitTextDiff.Compare("a"u8.ToArray(), "b"u8.ToArray(), cancellationToken: canceled));
        Assert.Throws<OperationCanceledException>(
            () => Compare("a", "b").WriteHunks(new ArrayBufferWriter<byte>(), cancellationToken: canceled));
    }

    private static GitTextDiff Compare(string old, string @new) => Compare(DiffCorpus.Latin1(old), DiffCorpus.Latin1(@new));

    private static GitTextDiff Compare(byte[] old, byte[] @new) => GitTextDiff.Compare(old, @new, cancellationToken: CancellationToken);

    private static string[] Split(byte[] content)
    {
        var lines = System.Text.Encoding.Latin1.GetString(content).Split('\n');
        return [.. lines[..^1].Select(l => l + "\n"), .. lines[^1].Length == 0 ? [] : new[] { lines[^1] }];
    }

    /// <summary>A content that cancels an operation as soon as it is read.</summary>
    private sealed class CancelingMemory(byte[] content, CancellationTokenSource source) : MemoryManager<byte>
    {
        public int ReadCount { get; private set; }

        public override Memory<byte> Memory => CreateMemory(content.Length);

        public override Span<byte> GetSpan()
        {
            ReadCount++;
            source.Cancel();
            return content;
        }

        public override MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();

        public override void Unpin() => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
        }
    }

    /// <summary>The length of the longest common subsequence, computed in the simplest way.</summary>
    private static int CountCommonLines(string[] old, string[] @new)
    {
        var lengths = new int[old.Length + 1, @new.Length + 1];
        for (var i = 1; i <= old.Length; i++)
        {
            for (var j = 1; j <= @new.Length; j++)
            {
                lengths[i, j] = old[i - 1] == @new[j - 1]
                    ? lengths[i - 1, j - 1] + 1
                    : Math.Max(lengths[i - 1, j], lengths[i, j - 1]);
            }
        }

        return lengths[old.Length, @new.Length];
    }
}
