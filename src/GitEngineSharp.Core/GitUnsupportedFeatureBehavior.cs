namespace GitEngineSharp;

/// <summary>What to do when an operation would need an optional feature that is not supported.</summary>
public enum GitUnsupportedFeatureBehavior
{
    /// <summary>Throw <see cref="GitFeatureNotSupportedException"/> before changing anything.</summary>
    Error,

    /// <summary>Act as if the feature were not configured. The result can differ from Git's.</summary>
    Ignore,
}
