namespace GitEngineSharp.Core.Tests.Diff;

public class WhitespaceTests
{
    // "|" stands for a line feed.
    private static readonly (string Old, string New)[] _pairs =
    [
        ("a|", "a"), ("a\r|", "a|"), ("a\r|", "a"), ("a\r", "a"), ("a\r", "a|"), ("a\r", "a\r|"), ("a\r\r|", "a\r|"), ("a\r\r|", "a|"),
        ("a |", "a|"), ("a |", "a"), ("a ", "a"), ("a\t|", "a|"), ("a\v|", "a|"), ("a\f|", "a|"), ("a \r|", "a|"), ("a \r|", "a |"),
        ("a b|", "a  \tb|"), ("a b|", "ab|"), (" a|", "a|"), (" a|", "\ta|"), ("a\rb|", "ab|"), ("a\rb|", "a b|"),
        (" |", "|"), (" ", "|"), ("\r|", "|"), ("\r", "|"), ("x| ", "x|"),
        ("x|a b", "y|a  b|"), ("x|a b|", "y|a  b"),
    ];

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    public static TheoryData<GitWhitespaceOptions, string[]> InLineOptions { get; } = new()
    {
        { GitWhitespaceOptions.None, [] },
        { GitWhitespaceOptions.IgnoreCarriageReturnAtEndOfLine, ["--ignore-cr-at-eol"] },
        { GitWhitespaceOptions.IgnoreAtEndOfLine, ["--ignore-space-at-eol"] },
        { GitWhitespaceOptions.IgnoreAmount, ["-b"] },
        { GitWhitespaceOptions.IgnoreAll, ["-w"] },
        {
            GitWhitespaceOptions.IgnoreCarriageReturnAtEndOfLine | GitWhitespaceOptions.IgnoreAmount,
            ["--ignore-cr-at-eol", "-b"]
        },
    };

    [Theory]
    [MemberData(nameof(InLineOptions))]
    public void Hunks_are_those_of_git(GitWhitespaceOptions whitespace, string[] options) =>
        AssertSameHunks(_pairs, whitespace, 3, options);

    [Theory]
    [MemberData(nameof(InLineOptions))]
    public void As_many_lines_change_as_with_git(GitWhitespaceOptions whitespace, string[] options)
    {
        var random = new RandomText(5);
        var pairs = Enumerable.Range(0, 300).Select(_ => random.CreateWhitespace()).ToList();
        using var corpus = new DiffCorpus(pairs);

        var expected = corpus.GetHunksFromGit(options).Select(CountChangedLines);
        var actual = pairs
            .Select(p => GitTextDiff.Compare(p.Old, p.New, whitespace, CancellationToken).Changes.Sum(c => c.OldCount + c.NewCount));

        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("a|b|", "a||b|", true)]
    [InlineData("a|b|", "a| |b|", false)]
    [InlineData("a|b|", "a|\r|b|", false)]
    [InlineData("a||b|", "a|x|b|", false)]
    [InlineData("a|b|", "a||x|b|", false)]
    [InlineData("a|b|", "a|||b||", true)]
    [InlineData("a|", "a", false)]
    [InlineData("a|b|", "a| |b|", true, GitWhitespaceOptions.IgnoreAmount, "-b")]
    [InlineData("a|b|", "a| |b|", true, GitWhitespaceOptions.IgnoreAll, "-w")]
    [InlineData("a|b|", "a| |b|", true, GitWhitespaceOptions.IgnoreAtEndOfLine, "--ignore-space-at-eol")]
    [InlineData("a|b|", "a| |\t\r|b|", true, GitWhitespaceOptions.IgnoreCarriageReturnAtEndOfLine, "--ignore-cr-at-eol")]
    public void Changes_of_blank_lines_are_ignored(
        string old, string @new, bool isIgnored, GitWhitespaceOptions whitespace = GitWhitespaceOptions.None, params string[] options)
    {
        whitespace |= GitWhitespaceOptions.IgnoreBlankLines;

        Assert.Equal(
            isIgnored,
            GitTextDiff.Compare(GetBytes(old), GetBytes(@new), whitespace, CancellationToken).Changes.Count == 0);
        AssertSameHunks([(old, @new)], whitespace, 3, ["--ignore-blank-lines", .. options]);
    }

    [Fact]
    public void Last_line_of_one_byte_is_not_a_blank_line()
    {
        // Git 2.43 ignores this change. It is not reproduced, since it hides a real difference.
        using var corpus = new DiffCorpus([("a\n"u8.ToArray(), "a\nx"u8.ToArray())]);

        Assert.Equal("", corpus.GetHunksFromGit("--ignore-blank-lines")[0]);
        Assert.Equal(
            [new(1, 0, 1, 1)],
            GitTextDiff.Compare("a\n"u8.ToArray(), "a\nx"u8.ToArray(), GitWhitespaceOptions.IgnoreBlankLines, CancellationToken).Changes);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public void Ignored_changes_are_written_when_they_are_near_others(int contextLines)
    {
        // Each content is lines that are all different, with blank lines and others added or removed at various distances.
        var random = new Random(6);
        var pairs = new (string Old, string New)[200];
        for (var i = 0; i < pairs.Length; i++)
        {
            var (old, @new) = ("", "");
            var linesToKeep = 0;
            for (var line = 0; line < 60; line++)
            {
                if (linesToKeep-- == 0)
                {
                    linesToKeep = random.Next(1, 9);
                    switch (random.Next(4))
                    {
                        case 0:
                            old += "|";
                            break;
                        case 1:
                            @new += "x|";
                            break;
                        default:
                            @new += "||";
                            break;
                    }
                }

                old += $"{line}|";
                @new += $"{line}|";
            }

            pairs[i] = (old, @new);
        }

        AssertSameHunks(pairs, GitWhitespaceOptions.IgnoreBlankLines, contextLines, "--ignore-blank-lines");
    }

    private static void AssertSameHunks(
        (string Old, string New)[] pairs, GitWhitespaceOptions whitespace, int contextLines, params string[] options)
    {
        var contents = pairs.Select(p => (Old: GetBytes(p.Old), New: GetBytes(p.New))).ToList();
        using var corpus = new DiffCorpus(contents);

        Assert.Equal(
            corpus.GetHunksFromGit([$"-U{contextLines}", .. options]),
            contents.Select(p => DiffCorpus.GetHunks(GitTextDiff.Compare(p.Old, p.New, whitespace, CancellationToken), contextLines)));
    }

    private static byte[] GetBytes(string text) => DiffCorpus.Latin1(text.Replace('|', '\n'));

    private static int CountChangedLines(string hunks) => hunks.Split('\n').Count(line => line is ['+' or '-', ..]);
}
