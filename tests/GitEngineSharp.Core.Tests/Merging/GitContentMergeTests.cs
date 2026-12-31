using System.Buffers;
using System.Text;
using GitEngineSharp.Core.Tests.Diff;

namespace GitEngineSharp.Core.Tests.Merging;

public class GitContentMergeTests
{
    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Fact]
    public void Unknown_style_is_refused() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new GitConflictMarkers { Style = (GitConflictStyle)99 });

    [Fact]
    public void Lines_are_never_joined_if_whitespace_is_ignored()
    {
        var merge = GitContentMerge.Merge("p\nq\nr"u8.ToArray(), "q\nr"u8.ToArray(), "q\nr\nz"u8.ToArray(), GitWhitespaceOptions.IgnoreAmount, TestContext.Current.CancellationToken);
        var output = new ArrayBufferWriter<byte>();
        merge.WriteMerged(output, TestContext.Current.CancellationToken);
        Assert.Equal("q\nr\nz"u8, output.WrittenSpan);
    }

    [Fact]
    public void Changes_of_both_sides_are_combined()
    {
        var merge = Merge("1\n2\n3\n4\n5\n", "1\nA\n3\n4\n5\n", "1\n2\n3\nB\n5\n");

        Assert.Equal(GitContentMergeStatus.Merged, merge.Status);
        Assert.Empty(merge.Conflicts);
        Assert.Equal("1\nA\n3\nB\n5\n", MergeOracle.Write(o => merge.WriteMerged(o, CancellationToken)));
        Assert.Equal("1\nA\n3\nB\n5\n", MergeOracle.Write(o => merge.WriteWithConflictMarkers(o, cancellationToken: CancellationToken)));
    }

    [Fact]
    public void Conflicts_give_the_lines_of_each_content()
    {
        var merge = Merge("1\n2\n3\n4\n", "0\n1\nA\nB\n3\n4\n", "1\n3\n4\n");

        Assert.Equal(GitContentMergeStatus.Conflicts, merge.Status);
        var conflict = Assert.Single(merge.Conflicts);
        AssertSection(conflict.Base, 1, 1, "2\n");
        AssertSection(conflict.Ours, 2, 2, "A\nB\n");
        AssertSection(conflict.Theirs, 1, 0, "");

        static void AssertSection(GitMergeSection section, int start, int count, string content)
        {
            Assert.Equal((start, count), (section.Start, section.Count));
            Assert.Equal(content, Encoding.UTF8.GetString(section.Content.Span));
        }
    }

    [Fact]
    public void Merge_with_conflicts_is_never_written_as_if_it_were_complete()
    {
        var merge = Merge("a\n", "b\n", "c\n");
        var output = new ArrayBufferWriter<byte>();

        Assert.Throws<InvalidOperationException>(() => merge.WriteMerged(output, CancellationToken));
        Assert.Equal(0, output.WrittenCount);
    }

    [Fact]
    public void Caller_can_solve_each_conflict()
    {
        var merge = Merge("1\n2\n3\n4\n5\n", "1\na\n3\nb\n5\n", "1\nc\n3\nd\n5\n");

        // The missing line feed is added, except at the end of the content.
        Assert.Equal(
            "1\nsolved 1\n3\nd\n5\n",
            MergeOracle.Write(o => merge.WriteMerged(
                o, c => c.Base.Start == 1 ? "solved 1"u8.ToArray() : c.Theirs.Content, CancellationToken)));
        Assert.Equal("x", MergeOracle.Write(o => Merge("a", "b", "c").WriteMerged(o, _ => "x"u8.ToArray(), CancellationToken)));
    }

    [Theory]
    [InlineData("a\0", "b", "c")]
    [InlineData("a", "b\0", "c")]
    [InlineData("a", "b", "c\0")]
    [InlineData("a\0", "a\0", "a\0")]
    public void Binary_contents_are_never_merged(string @base, string ours, string theirs)
    {
        var merge = Merge(@base, ours, theirs);
        var output = new ArrayBufferWriter<byte>();

        Assert.Equal(GitContentMergeStatus.Binary, merge.Status);
        Assert.Throws<InvalidOperationException>(() => merge.WriteMerged(output, CancellationToken));
        Assert.Throws<InvalidOperationException>(() => merge.WriteMerged(output, GitConflictResolution.Ours, CancellationToken));
        Assert.Throws<InvalidOperationException>(() => merge.WriteMerged(output, c => c.Ours.Content, CancellationToken));
        Assert.Throws<InvalidOperationException>(() => merge.WriteWithConflictMarkers(output, cancellationToken: CancellationToken));
        Assert.Equal(0, output.WrittenCount);
    }

    [Fact]
    public void Ignored_whitespace_comes_from_our_version()
    {
        Assert.Equal("0\na  b\nc\nd\n", MergeIgnoringWhitespace("a b\nc\n", "0\na  b\nc\n", "ab\nc\nd\n"));

        // If our version has no other difference with the common ancestor, theirs is taken as it is.
        Assert.Equal("ab\nc\nd\n", MergeIgnoringWhitespace("a b\nc\n", "a  b\nc\n", "ab\nc\nd\n"));
    }

    [Fact]
    public void Lines_are_never_glued_together() =>
        // The line feed that our version lacks is an ignored difference. Git 2.43 writes "ab" here.
        Assert.Equal("0\na\nb\n", MergeIgnoringWhitespace("a", "0\na", "a\nb\n"));

    [Fact]
    public void Invalid_options_are_refused()
    {
        Assert.Throws<ArgumentException>(
            () => GitContentMerge.Merge(default, default, default, GitWhitespaceOptions.IgnoreBlankLines, CancellationToken));
        Assert.Throws<ArgumentException>(() => new GitConflictMarkers { OursLabel = "a\nb" });
        Assert.Throws<ArgumentException>(() => new GitConflictMarkers { BaseLabel = "a\rb" });
        Assert.Throws<ArgumentException>(() => new GitConflictMarkers { TheirsLabel = "a\0b" });
        Assert.Throws<ArgumentOutOfRangeException>(() => new GitConflictMarkers { Size = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new GitConflictMarkers { Size = 1_001 });
        Assert.Throws<ArgumentOutOfRangeException>(
            () => Merge("a", "b", "c").WriteMerged(new ArrayBufferWriter<byte>(), (GitConflictResolution)3, CancellationToken));
    }

    [Fact]
    public void Markers_without_label_have_no_space() =>
        Assert.Equal(
            "<<<<<<<\nb\n=======\nc\n>>>>>>>\n",
            MergeOracle.Write(o => Merge("a\n", "b\n", "c\n").WriteWithConflictMarkers(o, cancellationToken: CancellationToken)));

    /// <summary>
    /// Each line is different from all the others, so its fate can be followed without knowing how the merge works.
    /// </summary>
    [Fact]
    public void No_line_is_lost_duplicated_or_moved()
    {
        var random = new RandomText(20);
        for (var i = 0; i < 3_000; i++)
        {
            var contents = random.CreateMergeOfUniqueLines(endsWithLineFeed: true);
            var merge = GitContentMerge.Merge(contents.Base, contents.Ours, contents.Theirs, cancellationToken: CancellationToken);
            var @base = Split(contents.Base);
            var ours = Split(contents.Ours);
            var theirs = Split(contents.Theirs);

            foreach (var resolution in Enum.GetValues<GitConflictResolution>())
            {
                var result = Split(merge, o => merge.WriteMerged(o, resolution, CancellationToken));

                // Nothing is invented, duplicated or moved. The union can only repeat, once, what both versions have.
                Assert.Empty(result.Except(ours).Except(theirs));
                if (resolution == GitConflictResolution.Union)
                {
                    Assert.All(
                        result.CountBy(line => line),
                        count => Assert.InRange(count.Value, 1, ours.Contains(count.Key) && theirs.Contains(count.Key) ? 2 : 1));
                }
                else
                {
                    Assert.Equal(result.Distinct(), result);
                    Assert.Equal(ours.Intersect(result), result.Intersect(ours));
                    Assert.Equal(theirs.Intersect(result), result.Intersect(theirs));
                }

                // What both sides kept is there. What one side added is there, except the losing side of a conflict.
                Assert.Empty(@base.Intersect(ours).Intersect(theirs).Except(result));
                var lostOurs = resolution == GitConflictResolution.Theirs ? merge.Conflicts.SelectMany(c => Split(c.Ours.Content)) : [];
                var lostTheirs = resolution == GitConflictResolution.Ours ? merge.Conflicts.SelectMany(c => Split(c.Theirs.Content)) : [];
                Assert.Empty(ours.Except(@base).Except(result).Except(lostOurs));
                Assert.Empty(theirs.Except(@base).Except(result).Except(lostTheirs));

                // What one side removed is not there, unless the conflict gives reason to the other side.
                var conflicting = merge.Conflicts.SelectMany(c => Split(c.Base.Content)).ToList();
                Assert.Empty(result.Intersect(@base.Except(ours.Intersect(theirs))).Except(conflicting));
            }

            // Without a conflict, sides have the same role.
            if (merge.Status == GitContentMergeStatus.Merged)
            {
                var swapped = GitContentMerge.Merge(contents.Base, contents.Theirs, contents.Ours, cancellationToken: CancellationToken);
                Assert.Equal(
                    MergeOracle.Write(o => merge.WriteMerged(o, CancellationToken)),
                    MergeOracle.Write(o => swapped.WriteMerged(o, CancellationToken)));
            }
        }
    }

    /// <summary>
    /// Whatever the style, taking the same side of all the conflicts between markers gives the same content as taking the same
    /// side of the conflicts themselves. Lines are often repeated.
    /// </summary>
    [Fact]
    public void Conflicts_between_markers_hold_all_the_lines_of_each_side()
    {
        var random = new RandomText(21);
        for (var i = 0; i < 3_000; i++)
        {
            var (@base, ours, theirs) = random.CreateMergeOfLetters(endsWithLineFeed: true);
            var merge = GitContentMerge.Merge(@base, ours, theirs, cancellationToken: CancellationToken);
            var withOurs = Split(merge, o => merge.WriteMerged(o, c => c.Ours.Content, CancellationToken));
            var withTheirs = Split(merge, o => merge.WriteMerged(o, c => c.Theirs.Content, CancellationToken));

            foreach (var style in Enum.GetValues<GitConflictStyle>())
            {
                var lines = Split(merge, o => merge.WriteWithConflictMarkers(o, new GitConflictMarkers { Style = style }, CancellationToken));
                Assert.Equal(withOurs, TakeSide(lines, '<'));
                Assert.Equal(withTheirs, TakeSide(lines, '='));
            }

            Assert.Equal(withOurs, Split(merge, o => merge.WriteMerged(o, GitConflictResolution.Ours, CancellationToken)));
            Assert.Equal(withTheirs, Split(merge, o => merge.WriteMerged(o, GitConflictResolution.Theirs, CancellationToken)));

            if (merge.Status == GitContentMergeStatus.Merged)
            {
                Assert.Equal(withOurs, withTheirs);
            }
        }
    }

    [Fact]
    public void Content_that_only_one_side_changed_is_taken_as_it_is()
    {
        var random = new RandomText(22);
        for (var i = 0; i < 1_000; i++)
        {
            var (@base, changed, _) = random.CreateMergeOfLetters();

            AssertMerged(@base, changed, @base);
            AssertMerged(@base, @base, changed);
            AssertMerged(@base, changed, changed);

            void AssertMerged(byte[] ancestor, byte[] ours, byte[] theirs)
            {
                var output = new ArrayBufferWriter<byte>();
                GitContentMerge.Merge(ancestor, ours, theirs, cancellationToken: CancellationToken).WriteMerged(output, CancellationToken);
                Assert.Equal(changed, output.WrittenSpan);
            }
        }
    }

    [Theory]
    [InlineData(50_000, 10)] // Little in common.
    [InlineData(100_000, 0)] // As many conflicts as possible.
    public void Large_contents_without_much_in_common_take_bounded_time(int count, int differentLines)
    {
        var random = new RandomText(23);
        var contents = "bot"
            .Select(side => differentLines > 0
                ? random.CreateLines(count, differentLines)
                : DiffCorpus.Latin1(string.Concat(Enumerable.Range(0, count / 2).Select(i => $"{i % 10}\n{side}\n"))))
            .ToArray();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));

        var merge = GitContentMerge.Merge(contents[0], contents[1], contents[2], cancellationToken: timeout.Token);
        merge.WriteWithConflictMarkers(new ArrayBufferWriter<byte>(), cancellationToken: timeout.Token);

        Assert.Equal(GitContentMergeStatus.Conflicts, merge.Status);
    }

    [Fact]
    public void Merge_and_writing_can_be_canceled()
    {
        var canceled = new CancellationToken(canceled: true);
        var output = new ArrayBufferWriter<byte>();
        var merge = Merge("a", "b", "c");

        Assert.Throws<OperationCanceledException>(
            () => GitContentMerge.Merge("a"u8.ToArray(), "b"u8.ToArray(), "c"u8.ToArray(), cancellationToken: canceled));
        Assert.Throws<OperationCanceledException>(() => Merge("a", "b", "b").WriteMerged(output, canceled));
        Assert.Throws<OperationCanceledException>(() => merge.WriteMerged(output, GitConflictResolution.Union, canceled));
        Assert.Throws<OperationCanceledException>(() => merge.WriteWithConflictMarkers(output, cancellationToken: canceled));
        Assert.Equal(0, output.WrittenCount);
    }

    private static GitContentMerge Merge(string @base, string ours, string theirs) => GitContentMerge.Merge(
        DiffCorpus.Latin1(@base), DiffCorpus.Latin1(ours), DiffCorpus.Latin1(theirs), cancellationToken: CancellationToken);

    private static string MergeIgnoringWhitespace(string @base, string ours, string theirs)
    {
        var merge = GitContentMerge.Merge(
            DiffCorpus.Latin1(@base), DiffCorpus.Latin1(ours), DiffCorpus.Latin1(theirs), GitWhitespaceOptions.IgnoreAll, CancellationToken);
        return MergeOracle.Write(output => merge.WriteMerged(output, CancellationToken));
    }

    /// <summary>Keeps one side of each conflict: what follows a marker, up to the next one.</summary>
    private static List<string> TakeSide(List<string> lines, char side)
    {
        var result = new List<string>();
        var current = '\0';
        foreach (var line in lines)
        {
            if (line.Length == 7)
            {
                current = line[0] == '>' ? '\0' : line[0];
            }
            else if (current == '\0' || current == side)
            {
                result.Add(line);
            }
        }

        return result;
    }

    private static List<string> Split(GitContentMerge merge, Action<IBufferWriter<byte>> write)
    {
        Assert.NotEqual(GitContentMergeStatus.Binary, merge.Status);
        return Split(DiffCorpus.Latin1(MergeOracle.Write(write)));
    }

    private static List<string> Split(ReadOnlyMemory<byte> content) =>
        [.. Encoding.Latin1.GetString(content.Span).Split('\n', StringSplitOptions.RemoveEmptyEntries)];
}
