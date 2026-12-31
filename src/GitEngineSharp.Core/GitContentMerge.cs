using System.Buffers;
using GitEngineSharp.Diff;
using GitEngineSharp.Merging;

namespace GitEngineSharp;

/// <summary>The merge of the changes that two sides made to the same content, line by line.</summary>
/// <remarks>
/// <para>
/// A change of one side only is kept. If both sides changed the same lines, or lines that touch each other, the result must be
/// the same or it is a conflict. Nothing is written in place of a conflict unless the caller chooses how to solve it, or asks
/// for conflict markers.
/// </para>
/// <para>Time and memory grow in proportion to the size of the contents, whatever they are.</para>
/// </remarks>
public sealed class GitContentMerge
{
    private readonly MergeInput? _input;
    private readonly List<MergeRegion> _regions;

    private GitContentMerge(MergeInput? input, List<MergeRegion> regions, List<GitMergeConflict> conflicts)
    {
        _input = input;
        _regions = regions;
        Conflicts = conflicts.AsReadOnly();
        Status = input is null ? GitContentMergeStatus.Binary
            : conflicts.Count > 0 ? GitContentMergeStatus.Conflicts
            : GitContentMergeStatus.Merged;
    }

    /// <summary>Whether the merge is complete.</summary>
    public GitContentMergeStatus Status { get; }

    /// <summary>The conflicts, in the order of the lines. Empty if a content is binary: check <see cref="Status"/> first.</summary>
    public IReadOnlyList<GitMergeConflict> Conflicts { get; }

    /// <summary>Merges the changes from a common ancestor to two contents.</summary>
    /// <param name="baseContent">The content of the common ancestor, or nothing if both sides added the file.</param>
    /// <param name="ours">Our version.</param>
    /// <param name="theirs">Their version.</param>
    /// <param name="whitespace">
    /// The differences of whitespace that do not count as a change, as with the options of "git merge -X". Lines that only have
    /// such differences are taken from our version, or from theirs if our version has no other difference with the common
    /// ancestor. <see cref="GitWhitespaceOptions.IgnoreBlankLines"/> is not possible.
    /// </param>
    /// <param name="cancellationToken">Stops the merge.</param>
    /// <returns>The merge. The contents must not change as long as it is used.</returns>
    /// <remarks>
    /// A content is binary in the same cases as with <see cref="GitTextDiff.IsBinary"/>. If the last line of a content has no line feed and
    /// whitespace is ignored, Git can join it to the next one. This method never does.
    /// </remarks>
    /// <exception cref="ArgumentException">Blank lines would be ignored.</exception>
    public static GitContentMerge Merge(
        ReadOnlyMemory<byte> baseContent,
        ReadOnlyMemory<byte> ours,
        ReadOnlyMemory<byte> theirs,
        GitWhitespaceOptions whitespace = GitWhitespaceOptions.None,
        CancellationToken cancellationToken = default) =>
        Merge(baseContent, ours, theirs, whitespace, LineAlgorithm.Shortest, cancellationToken);

    /// <summary>Merges the changes from a common ancestor to two contents, with a choice of the way to compare them.</summary>
    internal static GitContentMerge Merge(
        ReadOnlyMemory<byte> baseContent,
        ReadOnlyMemory<byte> ours,
        ReadOnlyMemory<byte> theirs,
        GitWhitespaceOptions whitespace,
        LineAlgorithm algorithm,
        CancellationToken cancellationToken)
    {
        if (whitespace.HasFlag(GitWhitespaceOptions.IgnoreBlankLines))
        {
            throw new ArgumentException("A merge cannot ignore changes of blank lines: it would lose or duplicate them.", nameof(whitespace));
        }

        if (GitTextDiff.IsBinary(baseContent.Span) || GitTextDiff.IsBinary(ours.Span) || GitTextDiff.IsBinary(theirs.Span))
        {
            return new GitContentMerge(null, [], []);
        }

        // Git does not take the indentation into account to place the changes of a merge.
        var ourChanges = GitTextDiff.Compare(baseContent, ours, whitespace, useIndentation: false, algorithm, cancellationToken).Changes;
        var theirChanges = GitTextDiff.Compare(baseContent, theirs, whitespace, useIndentation: false, algorithm, cancellationToken).Changes;
        var input = MergeInput.Create(baseContent, ours, theirs, whitespace, algorithm, cancellationToken);
        var regions = RegionFinder.Find(input, ourChanges, theirChanges, cancellationToken);
        var conflicts = new List<GitMergeConflict>();
        foreach (var region in regions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (region.Kind == MergeRegionKind.Conflict)
            {
                conflicts.Add(input.CreateConflict(region));
            }
        }

        return new GitContentMerge(input, regions, conflicts);
    }

    /// <summary>Writes the merged content.</summary>
    /// <param name="output">Receives the content.</param>
    /// <param name="cancellationToken">Stops the writing.</param>
    /// <exception cref="InvalidOperationException">There are conflicts, or a content is binary. Nothing is written.</exception>
    public void WriteMerged(IBufferWriter<byte> output, CancellationToken cancellationToken = default)
    {
        if (Status == GitContentMergeStatus.Conflicts)
        {
            throw new InvalidOperationException($"Conflicts must be solved first: {Conflicts.Count}.");
        }

        CreateWriter(output, cancellationToken).Write(_regions, (_, _) => { });
    }

    /// <summary>Writes the merged content, with all the conflicts solved in the same way.</summary>
    /// <param name="output">Receives the content.</param>
    /// <param name="resolution">How to solve the conflicts.</param>
    /// <param name="cancellationToken">Stops the writing.</param>
    /// <exception cref="InvalidOperationException">A content is binary. Nothing is written.</exception>
    public void WriteMerged(IBufferWriter<byte> output, GitConflictResolution resolution, CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(resolution))
        {
            throw new ArgumentOutOfRangeException(nameof(resolution));
        }

        var writer = CreateWriter(output, cancellationToken);
        writer.Write(ConflictSimplifier.Simplify(_input!, _regions, cancellationToken), (w, conflict) => w.WriteSolved(conflict, resolution));
    }

    /// <summary>Writes the merged content, with each conflict replaced by what the caller chooses.</summary>
    /// <param name="output">Receives the content.</param>
    /// <param name="solve">
    /// Returns the lines that replace a conflict. If the last one has no line feed and is not at the end of the content, a line
    /// feed is added.
    /// </param>
    /// <param name="cancellationToken">Stops the writing.</param>
    /// <exception cref="InvalidOperationException">A content is binary. Nothing is written.</exception>
    public void WriteMerged(
        IBufferWriter<byte> output, Func<GitMergeConflict, ReadOnlyMemory<byte>> solve, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(solve);
        var next = 0;
        CreateWriter(output, cancellationToken).Write(
            _regions, (writer, conflict) => writer.WriteSection(solve(Conflicts[next++]), conflict));
    }

    /// <summary>
    /// Writes the merged content, with conflicts between markers for a person to solve them. If there is no conflict, this is
    /// the merged content.
    /// </summary>
    /// <param name="output">Receives the content.</param>
    /// <param name="markers">The style, the labels and the size of the markers, or null for the default ones.</param>
    /// <param name="cancellationToken">Stops the writing.</param>
    /// <exception cref="InvalidOperationException">A content is binary. Nothing is written.</exception>
    public void WriteWithConflictMarkers(
        IBufferWriter<byte> output, GitConflictMarkers? markers = null, CancellationToken cancellationToken = default)
    {
        markers ??= new GitConflictMarkers();
        var writer = CreateWriter(output, cancellationToken);
        var regions = markers.Style switch
        {
            GitConflictStyle.Merge => ConflictSimplifier.Simplify(_input!, _regions, cancellationToken),
            GitConflictStyle.ZealousDiff3 => ConflictSimplifier.Trim(_input!, _regions, cancellationToken),
            _ => _regions,
        };
        writer.Write(regions, (w, conflict) => w.WriteWithMarkers(conflict, markers));
    }

    private MergeWriter CreateWriter(IBufferWriter<byte> output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(output);
        return _input is null
            ? throw new InvalidOperationException("A binary content cannot be merged.")
            : new MergeWriter(_input, output, cancellationToken);
    }
}
