namespace GitEngineSharp.Features;

/// <summary>
/// Tells whether an operation is supported. The public property and the method both use the same instance,
/// so that they cannot disagree.
/// </summary>
/// <example>
/// <code>
/// public bool IsFetchSupported => _fetch.IsSupported;
///
/// public Task FetchAsync(CancellationToken cancellationToken)
/// {
///     _fetch.ThrowIfUnsupported(); // first line: nothing has been changed yet
///     ...
/// }
/// </code>
/// </example>
internal sealed class OperationSupport(GitRepositoryOptions options)
{
    private Obstacle? _obstacle;

    public bool IsSupported => _obstacle is null;

    /// <summary>Records a feature that the operation needs, unless the options ignore it. The first one is reported.</summary>
    public void Require(GitFeature feature, string detectedBy, string? advice = null)
    {
        if (!options.IsIgnored(feature))
        {
            _obstacle ??= new Obstacle(feature, detectedBy, advice ?? GetOptionAdvice(feature));
        }
    }

    public void ThrowIfUnsupported()
    {
        if (_obstacle is { } obstacle)
        {
            throw new GitFeatureNotSupportedException(obstacle.Feature, obstacle.DetectedBy, obstacle.Advice);
        }
    }

    private static string? GetOptionAdvice(GitFeature feature) =>
        FeatureText.GetOptionName(feature) is { } option
            ? $"To act as if it were not configured, set {nameof(GitRepositoryOptions)}.{option} to {nameof(GitUnsupportedFeatureBehavior.Ignore)}."
            : null;

    private sealed record Obstacle(GitFeature Feature, string DetectedBy, string? Advice);
}
