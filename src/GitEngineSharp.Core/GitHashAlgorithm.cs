namespace GitEngineSharp;

/// <summary>The hash algorithm that identifies the objects of a repository.</summary>
public enum GitHashAlgorithm
{
    /// <summary>SHA-1, 20 bytes. Computed with collision detection.</summary>
    Sha1,

    /// <summary>SHA-256, 32 bytes.</summary>
    Sha256,
}
