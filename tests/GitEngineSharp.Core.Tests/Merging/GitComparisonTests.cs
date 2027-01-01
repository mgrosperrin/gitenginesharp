using System.Buffers;
using GitEngineSharp.Core.Tests.Diff;
using GitEngineSharp.Diff;

namespace GitEngineSharp.Core.Tests.Merging;

/// <summary>Compares merges with those of the official Git.</summary>
public class GitComparisonTests
{
    // "|" stands for a line feed.
    private static readonly (string Base, string Ours, string Theirs)[] _edgeCases =
    [
        // Changes at various distances, then insertions and removals next to a change.
        ("1|2|3|4|5|", "1|A|3|4|5|", "1|2|3|B|5|"),
        ("1|2|3|4|5|", "1|A|3|4|5|", "1|2|B|4|5|"),
        ("1|2|3|4|", "1|2|X|3|4|", "1|2|Y|3|4|"),
        ("1|2|3|4|", "1|2|X|3|4|", "1|2|Y|4|"),
        ("1|2|3|4|", "1|2|X|3|4|", "1|2|4|"),
        ("1|2|3|4|", "1|2|X|3|4|", "1|3|4|"),
        ("1|2|3|4|", "1|3|4|", "1|2|4|"),
        ("1|2|3|4|5|6|7|", "1|a|3|b|5|6|7|", "1|X|7|"),
        ("1|2|3|", "1|3|", "1|x|3|"),
        ("2|", "", "x|"),
        ("", "a|", "b|"),
        ("", "", ""),

        // Changes that are the same on both sides, in whole or in part.
        ("1|2|3|", "1|X|3|", "1|X|3|"),
        ("1|2|3|", "1|P|Y|S|3|", "1|P|Z|S|3|"),
        ("1|2|3|4|5|", "1|X|3|4|5|", "1|X|Y|4|5|"),
        ("1|2|", "1|Q|2|", "1|Q|R|2|"),
        ("1|2|3|4|", "1|2|4|", "1|4|"),

        // Common lines inside a conflict: up to 3, or without a letter or digit, they do not cut it.
        ("1|2|3|", "1|a|k|k|k|b|3|", "1|c|k|k|k|d|3|"),
        ("1|2|3|", "1|a|k|k|k|k|b|3|", "1|c|k|k|k|k|d|3|"),
        ("1|2|3|", "1|a|}|}||_|\u00e9|b|3|", "1|c|}|}||_|\u00e9|d|3|"),
        ("1|2|3|", "1|a|}|}|}|\t0|b|3|", "1|c|}|}|}|\t0|d|3|"),

        // Lines between two conflicts, that nobody, both sides, or one side changed.
        ("1|x|k|k|k|y|3|", "1|a|k|k|k|b|3|", "1|c|k|k|k|d|3|"),
        ("1|x|k|k|k|k|y|3|", "1|a|k|k|k|k|b|3|", "1|c|k|k|k|k|d|3|"),
        ("1|x|k|m|n|y|3|", "1|a|k|M|n|b|3|", "1|c|k|M|n|d|3|"),
        ("1|x|k|m|n|y|3|", "1|a|k|M|n|b|3|", "1|c|k|m|n|d|3|"),
        ("1|x|k|m|n|y|3|", "1|a|k|m|n|b|3|", "1|c|k|M|n|d|3|"),
        ("1|x|k|y|k|z|3|", "1|a|k|b|k|c|3|", "1|A|k|B|k|C|3|"),

        // No line feed at the end.
        ("a", "b", "c"),
        ("a|", "b", "c|"),
        ("a|", "b|", "c"),
        ("1|2", "1|2|", "1|3"),
        ("1|2", "1|x", "1|x|"),
        ("1|2|3|4", "1|2|3|4|5", "x|2|3|4"),
        ("1|2|", "1|a", "1|"),
        ("1|2|", "1|", "1|a"),

        // Carriage returns, which the markers follow in some cases only.
        ("1\r|2\r|3\r|", "1\r|a\r|3\r|", "1\r|b\r|3\r|"),
        ("1\r|2", "1\r|a", "1\r|b"),
        ("1|2|3|", "1\r|a\r|3\r|", "1|b|3|"),
        ("1\r|2|3|", "1\r|a|3|", "1\r|b|3|"),
        ("1|2\r|3\r|", "1|a\r|3\r|", "1|b\r|3\r|"),
        ("1\r|2|3|", "1\r|2|a|", "1\r|2|b|"),
        ("z|q\r|p|b|", "z|q\r|p\r|o|", "z|q\r|p\r|t|"),
        ("z\r|q|p|b|", "z\r|q|p\r|o|", "z\r|q|p\r|t|"),
        ("2\r|", "", "b\r|"),
        ("2\r|", "a", "b\r|"),
        ("2\r|", "a\r|", "b|"),
        ("2", "a\r|", "b\r|"),
        ("", "a\r|", "b\r|"),
        ("2\r", "a\r", "b\r"),

        // Binary, or with a NUL too far to be.
        ("1|2|", "1|\0|", "1|2|"),
        ("\0", "\0", "\0"),
        ("1|2|", "1|2|", "1|" + new string('x', 8_100) + "\0|"),
    ];

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Fact]
    public void Edge_cases_give_what_git_merge_file_writes()
    {
        var cases = _edgeCases.Select(c => (GetBytes(c.Base), GetBytes(c.Ours), GetBytes(c.Theirs))).ToList();
        using var oracle = new MergeOracle(cases);

        foreach (var style in Enum.GetValues<GitConflictStyle>())
        {
            var expected = oracle.MergeFiles(GetOptions(style));
            AssertSame(cases, expected.Select(e => e.Content), (merge, output) =>
                merge.WriteWithConflictMarkers(output, MergeOracle.Markers with { Style = style }, CancellationToken));
            Assert.Equal(
                expected.Select(e => e.Conflicts switch
                {
                    null => GitContentMergeStatus.Binary,
                    0 => GitContentMergeStatus.Merged,
                    _ => GitContentMergeStatus.Conflicts,
                }),
                cases.Select(c => Merge(c).Status));
        }

        foreach (var resolution in Enum.GetValues<GitConflictResolution>())
        {
            var expected = oracle.MergeFiles($"--{resolution}".ToLowerInvariant());
            AssertSame(cases, expected.Select(e => e.Content), (merge, output) => merge.WriteMerged(output, resolution, CancellationToken));
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("\r")]
    public void Contents_without_repeated_lines_give_what_git_writes(string lineEnd)
    {
        var random = new RandomText(10);
        var cases = Enumerable.Range(0, 500).Select(_ => random.CreateMergeOfUniqueLines(lineEnd)).ToList();
        using var oracle = new MergeOracle(cases);

        foreach (var style in Enum.GetValues<GitConflictStyle>())
        {
            Assert.Equal(cases.Count, CountSame(oracle, cases, style));
        }
    }

    [Fact]
    public void Contents_with_repeated_lines_give_nearly_always_what_git_writes()
    {
        var random = new RandomText(11);
        var cases = Enumerable.Range(0, 200).Select(_ => random.CreateMergeOfLetters()).ToList();
        using var oracle = new MergeOracle(cases);

        foreach (var style in Enum.GetValues<GitConflictStyle>())
        {
            // The differences come from the comparison of two contents, when several results are equally right.
            var same = cases.Zip(oracle.MergeFiles(GetOptions(style))).Count(pair => pair.Second.Content == MergeOracle.Write(
                output => Merge(pair.First).WriteWithConflictMarkers(output, MergeOracle.Markers with { Style = style }, CancellationToken)));
            TestContext.Current.TestOutputHelper!.WriteLine($"{style}: {same} of {cases.Count}");
            Assert.InRange(same, cases.Count * 9 / 10, cases.Count);
        }
    }

    [Fact]
    public void Contents_with_repeated_lines_give_what_git_merge_writes()
    {
        var random = new RandomText(13);
        var cases = Enumerable.Range(0, 1_500).Select(_ => random.CreateMergeOfLetters()).ToList();
        using var oracle = new MergeOracle(cases);
        var expected = oracle.ComparesMovedLines ? cases.Count : cases.Count * 98 / 100;

        foreach (var style in Enum.GetValues<GitConflictStyle>())
        {
            Assert.InRange(CountSame(oracle, cases, style), expected, cases.Count);
        }
    }

    [Theory]
    [InlineData(GitWhitespaceOptions.IgnoreCarriageReturnAtEndOfLine, "ignore-cr-at-eol")]
    [InlineData(GitWhitespaceOptions.IgnoreAtEndOfLine, "ignore-space-at-eol")]
    [InlineData(GitWhitespaceOptions.IgnoreAmount, "ignore-space-change")]
    [InlineData(GitWhitespaceOptions.IgnoreAll, "ignore-all-space")]
    public void Whitespace_options_give_what_git_merge_writes(GitWhitespaceOptions whitespace, string option)
    {
        var random = new RandomText(12);
        var cases = Enumerable.Range(0, 300).Select(_ => random.CreateMergeOfWhitespace()).ToList();
        using var oracle = new MergeOracle(cases);

        foreach (var style in Enum.GetValues<GitConflictStyle>())
        {
            Assert.Equal(cases.Count, CountSame(oracle, cases, style, whitespace, option));
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(12)]
    public void Size_of_the_markers_can_be_chosen(int size)
    {
        var cases = new[] { ("a\n"u8.ToArray(), "b\n"u8.ToArray(), "c\n"u8.ToArray()) };
        using var oracle = new MergeOracle(cases);

        AssertSame(cases, oracle.MergeFiles($"--marker-size={size}").Select(e => e.Content), (merge, output) =>
            merge.WriteWithConflictMarkers(output, MergeOracle.Markers with { Size = size }, CancellationToken));
    }

    private static int CountSame(
        MergeOracle oracle,
        List<(byte[] Base, byte[] Ours, byte[] Theirs)> cases,
        GitConflictStyle style,
        GitWhitespaceOptions whitespace = GitWhitespaceOptions.None,
        params string[] options)
    {
        var (baseLabel, expected) = oracle.MergeBranches(GetOptions(style) is [var option] ? option[2..] : "merge", options);
        var markers = MergeOracle.Markers with { Style = style, BaseLabel = baseLabel };
        return cases.Zip(expected).Count(pair =>
        {
            var ((@base, ours, theirs), content) = pair;
            return @base.AsSpan().SequenceEqual(ours) || @base.AsSpan().SequenceEqual(theirs) || ours.AsSpan().SequenceEqual(theirs)
                || content == MergeOracle.Write(output => GitContentMerge
                    .Merge(@base, ours, theirs, whitespace, LineAlgorithm.Histogram, CancellationToken)
                    .WriteWithConflictMarkers(output, markers, CancellationToken));
        });
    }

    private static void AssertSame(
        IReadOnlyList<(byte[] Base, byte[] Ours, byte[] Theirs)> cases,
        IEnumerable<string> expected,
        Action<GitContentMerge, IBufferWriter<byte>> write) =>
        Assert.Equal(expected, cases.Select(c =>
        {
            var merge = Merge(c);
            return merge.Status == GitContentMergeStatus.Binary ? "" : MergeOracle.Write(output => write(merge, output));
        }));

    private static GitContentMerge Merge((byte[] Base, byte[] Ours, byte[] Theirs) contents) =>
        GitContentMerge.Merge(contents.Base, contents.Ours, contents.Theirs, cancellationToken: CancellationToken);

    private static string[] GetOptions(GitConflictStyle style) => style switch
    {
        GitConflictStyle.Diff3 => ["--diff3"],
        GitConflictStyle.ZealousDiff3 => ["--zdiff3"],
        _ => [],
    };

    private static byte[] GetBytes(string text) => DiffCorpus.Latin1(text.Replace('|', '\n'));
}
