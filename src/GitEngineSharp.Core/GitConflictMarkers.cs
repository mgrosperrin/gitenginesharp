using System.Buffers;

namespace GitEngineSharp;

/// <summary>How conflicts are written in a content.</summary>
public sealed record GitConflictMarkers
{
    // Git has no limit, but the size can come from the repository. This is far more than any use of it.
    private const int MaxSize = 1000;

    private static readonly SearchValues<char> _forbiddenInLabels = SearchValues.Create("\0\r\n");

    /// <summary>What is written for a conflict.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The style is unknown.</exception>
    public GitConflictStyle Style
    {
        get;
        init => field = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The style is unknown.");
    }

    /// <summary>What follows the marker of our version, usually "HEAD" or the name of a branch.</summary>
    /// <exception cref="ArgumentException">The label contains a line break or a NUL.</exception>
    public string? OursLabel { get; init => field = CheckLabel(value); }

    /// <summary>What follows the marker of the common ancestor, in the styles that show it.</summary>
    /// <exception cref="ArgumentException">The label contains a line break or a NUL.</exception>
    public string? BaseLabel { get; init => field = CheckLabel(value); }

    /// <summary>What follows the marker of their version, usually the name of a branch or the title of a commit.</summary>
    /// <exception cref="ArgumentException">The label contains a line break or a NUL.</exception>
    public string? TheirsLabel { get; init => field = CheckLabel(value); }

    /// <summary>The number of characters of a marker, from 1 to 1,000. It is 7 by default.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The size is out of the limits.</exception>
    public int Size
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, MaxSize);
            field = value;
        }
    }

    = 7;

    /// <summary>Replaces in a text what a label cannot contain. A path that comes from a repository can have a line break.</summary>
    internal static string ToLabel(string text) => string.Create(text.Length, text, static (label, source) =>
    {
        source.CopyTo(label);
        label.ReplaceAny(_forbiddenInLabels, '?');
    });

    /// <summary>Reduces a size that comes from a repository to the largest one that is possible.</summary>
    internal static int LimitSize(long size) => (int)Math.Min(size, MaxSize);

    // A label with several lines could pass for a part of the file.
    private static string? CheckLabel(string? label) =>
        label is not null && label.AsSpan().ContainsAny(_forbiddenInLabels)
            ? throw new ArgumentException("A label cannot contain a line break or a NUL.", nameof(label))
            : label;
}
