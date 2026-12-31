using System.Globalization;
using GitEngineSharp.Attributes;
using GitEngineSharp.Features;

namespace GitEngineSharp.Merging;

/// <summary>How the contents of a file are merged.</summary>
internal enum MergeMethod
{
    /// <summary>Line by line.</summary>
    Text,

    /// <summary>Not at all: one of the versions must be chosen.</summary>
    Binary,

    /// <summary>Line by line. In case of conflict, the lines of both sides are kept.</summary>
    Union,
}

/// <summary>What the attributes of a file say about its merge.</summary>
/// <param name="Method">How to merge it.</param>
/// <param name="MarkerSize">The number of characters of a conflict marker.</param>
internal readonly record struct MergeDriver(MergeMethod Method, int MarkerSize)
{
    private const int DefaultMarkerSize = 7;

    /// <summary>Reads the attributes "merge" and "conflict-marker-size".</summary>
    /// <param name="attributes">The attributes of the file.</param>
    /// <param name="path">The file.</param>
    /// <param name="options">What to do if an external program should merge the file.</param>
    /// <exception cref="GitFeatureNotSupportedException">An external program should merge the file, and the options do not ignore it.</exception>
    public static MergeDriver Read(AttributeSet attributes, GitPath path, GitRepositoryOptions options)
    {
        var size = attributes["conflict-marker-size"] is { State: AttributeState.Value, Text: { } text } ? ParseSize(text) : DefaultMarkerSize;
        return new MergeDriver(ReadMethod(attributes["merge"], path, options), size);
    }

    private static MergeMethod ReadMethod(AttributeValue value, GitPath path, GitRepositoryOptions options)
    {
        switch (value)
        {
            case { State: AttributeState.Unset } or { State: AttributeState.Value, Text: "binary" }:
                return MergeMethod.Binary;
            case { State: AttributeState.Value, Text: "union" }:
                return MergeMethod.Union;
            case { State: AttributeState.Value, Text: not "text" }:
                var support = new OperationSupport(options);
                support.Require(GitFeature.ExternalDiffOrMergeDriver, $"the attribute 'merge={value.Text}' of '{path}'");
                support.ThrowIfUnsupported();
                break;
        }

        return MergeMethod.Text;
    }

    /// <summary>Reads the number at the start of a text. As in Git, anything else gives the default size.</summary>
    private static int ParseSize(string text)
    {
        var digits = text.AsSpan().TrimStart();
        digits = digits.StartsWith("+") ? digits[1..] : digits;
        var length = digits.IndexOfAnyExceptInRange('0', '9');
        return int.TryParse(length < 0 ? digits : digits[..length], NumberStyles.None, CultureInfo.InvariantCulture, out var size) && size > 0
            ? size
            : DefaultMarkerSize;
    }
}
