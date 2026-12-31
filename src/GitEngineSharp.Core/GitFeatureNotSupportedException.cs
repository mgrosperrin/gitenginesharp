using GitEngineSharp.Features;

namespace GitEngineSharp;

/// <summary>
/// The operation needs a feature of Git that this library does not support.
/// It was refused before any change to the repository, the files or the server.
/// </summary>
public sealed class GitFeatureNotSupportedException : GitException
{
    /// <summary>Creates the exception.</summary>
    /// <remarks>Control and invisible characters are replaced, because the texts can come from a hostile repository.</remarks>
    /// <param name="feature">The feature involved.</param>
    /// <param name="detectedBy">What revealed it: a file, a configuration key or a URL without its credentials.</param>
    /// <param name="advice">What can be done, if anything.</param>
    public GitFeatureNotSupportedException(GitFeature feature, string detectedBy, string? advice = null)
        : base(CreateMessage(feature, detectedBy, advice))
    {
        Feature = feature;
        DetectedBy = UntrustedText.Neutralize(detectedBy);
        Advice = advice is null ? null : UntrustedText.Neutralize(advice);
    }

    /// <summary>The feature involved.</summary>
    public GitFeature Feature { get; }

    /// <summary>What revealed the feature: a file, a configuration key or a URL without its credentials.</summary>
    public string DetectedBy { get; }

    /// <summary>What can be done, if anything.</summary>
    public string? Advice { get; }

    private static string CreateMessage(GitFeature feature, string detectedBy, string? advice)
    {
        ArgumentException.ThrowIfNullOrEmpty(detectedBy);
        var message = $"{FeatureText.GetName(feature)} is not supported (detected by {detectedBy}). Nothing was changed.";
        return UntrustedText.Neutralize(advice is null ? message : $"{message} {advice}");
    }
}
