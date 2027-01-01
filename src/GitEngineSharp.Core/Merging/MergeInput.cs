using GitEngineSharp.Diff;

namespace GitEngineSharp.Merging;

/// <summary>The three contents of a merge, cut into lines.</summary>
internal sealed class MergeInput
{
    // The lines without what the options ignore.
    private readonly LineSet _oursCompared;
    private readonly LineSet _theirsCompared;

    private MergeInput(
        LineSet @base,
        LineSet ours,
        LineSet theirs,
        LineSet oursCompared,
        LineSet theirsCompared,
        GitWhitespaceOptions whitespace,
        LineAlgorithm algorithm)
    {
        Base = @base;
        Ours = ours;
        Theirs = theirs;
        _oursCompared = oursCompared;
        _theirsCompared = theirsCompared;
        Whitespace = whitespace;
        Algorithm = algorithm;
    }

    public LineSet Base { get; }

    public LineSet Ours { get; }

    public LineSet Theirs { get; }

    public GitWhitespaceOptions Whitespace { get; }

    public LineAlgorithm Algorithm { get; }

    public static MergeInput Create(
        ReadOnlyMemory<byte> baseContent,
        ReadOnlyMemory<byte> oursContent,
        ReadOnlyMemory<byte> theirsContent,
        GitWhitespaceOptions whitespace,
        LineAlgorithm algorithm,
        CancellationToken cancellationToken)
    {
        var ours = LineSet.Split(oursContent);
        var theirs = LineSet.Split(theirsContent);
        return new MergeInput(
            LineSet.Split(baseContent),
            ours,
            theirs,
            Diff.Whitespace.Normalize(ours, whitespace, cancellationToken),
            Diff.Whitespace.Normalize(theirs, whitespace, cancellationToken),
            whitespace,
            algorithm);
    }

    /// <summary>Whether a line of our version and one of theirs are the same for the options.</summary>
    public bool AreSame(int ourLine, int theirLine) => _oursCompared[ourLine].Span.SequenceEqual(_theirsCompared[theirLine].Span);

    public GitMergeConflict CreateConflict(MergeRegion region) => new(
        CreateSection(Base, region.Base), CreateSection(Ours, region.Ours), CreateSection(Theirs, region.Theirs));

    private static GitMergeSection CreateSection(LineSet lines, LineRange range) =>
        new(range.Start, range.Count, lines.GetContent(range.Start, range.End));
}
