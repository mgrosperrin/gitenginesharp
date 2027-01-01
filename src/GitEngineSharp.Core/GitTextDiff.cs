using System.Buffers;
using GitEngineSharp.Diff;

namespace GitEngineSharp;

/// <summary>The differences between two contents, line by line.</summary>
/// <remarks>
/// Lines are bytes that end with a line feed, in any encoding. The last one can lack its line feed.
/// Time and memory grow in proportion to the size of the contents, whatever they are. In exchange, the changes between
/// very different contents may not be the smallest possible ones, but they always lead from one content to the other.
/// </remarks>
public sealed class GitTextDiff
{
    // Git's default value of core.bigFileThreshold.
    internal const int MaxContentLength = 512 * 1024 * 1024;
    private const int BinaryDetectionLength = 8000;

    private readonly LineSet _oldLines;
    private readonly LineSet _newLines;
    private readonly DetectedChange[] _detected;

    private GitTextDiff(LineSet oldLines, LineSet newLines, DetectedChange[] detected)
    {
        _oldLines = oldLines;
        _newLines = newLines;
        _detected = detected;
        Changes = Array.AsReadOnly([.. detected.Where(c => !c.IsIgnored).Select(c => c.Lines)]);
    }

    /// <summary>
    /// The changes, in the order of the lines. At least one unchanged line separates two of them.
    /// Those that the options ignore are not included.
    /// </summary>
    public IReadOnlyList<GitLineChange> Changes { get; }

    /// <summary>
    /// Tells whether Git handles a content as binary by default: it has a NUL in its first 8,000 bytes, or is larger than 512 MB.
    /// </summary>
    /// <param name="content">The content, in full.</param>
    /// <returns>Whether the content is binary.</returns>
    public static bool IsBinary(ReadOnlySpan<byte> content) =>
        content.Length > MaxContentLength
        || content[..Math.Min(content.Length, BinaryDetectionLength)].Contains((byte)0);

    /// <summary>Compares two contents.</summary>
    /// <param name="oldContent">The old content. It must not change afterwards.</param>
    /// <param name="newContent">The new content. It must not change afterwards.</param>
    /// <param name="whitespace">The differences of whitespace to ignore.</param>
    /// <param name="cancellationToken">Stops the comparison.</param>
    /// <returns>The differences.</returns>
    /// <remarks>
    /// A content with a NUL is compared like any other. Check <see cref="IsBinary"/> first to do as Git does.
    /// </remarks>
    /// <exception cref="ArgumentException">A content is larger than 512 MB.</exception>
    public static GitTextDiff Compare(
        ReadOnlyMemory<byte> oldContent,
        ReadOnlyMemory<byte> newContent,
        GitWhitespaceOptions whitespace = GitWhitespaceOptions.None,
        CancellationToken cancellationToken = default) =>
        Compare(oldContent, newContent, whitespace, useIndentation: true, LineAlgorithm.Shortest, cancellationToken);

    /// <summary>Compares two contents.</summary>
    /// <param name="oldContent">The old content.</param>
    /// <param name="newContent">The new content.</param>
    /// <param name="whitespace">The differences of whitespace to ignore.</param>
    /// <param name="useIndentation">
    /// Whether changes that could be at several places are placed according to the structure of the text, or as low as possible.
    /// </param>
    /// <param name="algorithm">How to find the common lines.</param>
    /// <param name="cancellationToken">Stops the comparison.</param>
    internal static GitTextDiff Compare(
        ReadOnlyMemory<byte> oldContent,
        ReadOnlyMemory<byte> newContent,
        GitWhitespaceOptions whitespace,
        bool useIndentation,
        LineAlgorithm algorithm,
        CancellationToken cancellationToken)
    {
        CheckLength(oldContent, nameof(oldContent));
        CheckLength(newContent, nameof(newContent));

        var oldLines = LineSet.Split(oldContent);
        var newLines = LineSet.Split(newContent);
        var oldCompared = Whitespace.Normalize(oldLines, whitespace, cancellationToken);
        var newCompared = Whitespace.Normalize(newLines, whitespace, cancellationToken);

        var numbering = new LineNumbering();
        var oldIds = numbering.GetIds(oldCompared, cancellationToken);
        var newIds = numbering.GetIds(newCompared, cancellationToken);
        var flags = new bool[numbering.Count];
        var isHistogram = algorithm == LineAlgorithm.Histogram;
        var changes = isHistogram
            ? HistogramMatcher.FindChanges(oldIds, newIds, flags, cancellationToken)
            : LineMatcher.FindChanges(oldIds, newIds, flags, cancellationToken);
        changes = new ChangePlacer(oldIds, newIds, useIndentation ? (oldLines, newLines) : null, isHistogram ? flags : null).Place(changes, cancellationToken);

        var ignoresBlankLines = whitespace.HasFlag(GitWhitespaceOptions.IgnoreBlankLines);
        return new GitTextDiff(
            oldLines,
            newLines,
            [.. changes.Select(c => new DetectedChange(c, ignoresBlankLines && IsBlank(c)))]);

        bool IsBlank(GitLineChange change) =>
            Whitespace.AreBlank(oldLines, change.OldStart, change.OldCount, whitespace)
            && Whitespace.AreBlank(newLines, change.NewStart, change.NewCount, whitespace);
    }

    /// <summary>
    /// Writes the changes as hunks of the unified format, which "git apply" and "patch" read. The names of the files,
    /// which come before the hunks in a patch, are not written.
    /// </summary>
    /// <param name="output">Receives the hunks, or nothing if there is no change.</param>
    /// <param name="contextLines">The number of unchanged lines to write around the changes.</param>
    /// <param name="cancellationToken">Stops the writing.</param>
    /// <remarks>
    /// When whitespace is ignored, unchanged lines are written as they are in the new content, as Git does. They can then differ
    /// from the old content, and "git apply" can refuse the patch. To get a patch that always applies, ignore nothing.
    /// </remarks>
    public void WriteHunks(IBufferWriter<byte> output, int contextLines = 3, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentOutOfRangeException.ThrowIfNegative(contextLines);
        new HunkWriter(_oldLines, _newLines, output, contextLines).Write(_detected, cancellationToken);
    }

    private static void CheckLength(ReadOnlyMemory<byte> content, string parameterName)
    {
        if (content.Length > MaxContentLength)
        {
            throw new ArgumentException("The content is larger than 512 MB. Git handles such files as binary.", parameterName);
        }
    }
}
