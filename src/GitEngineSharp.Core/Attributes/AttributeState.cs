namespace GitEngineSharp.Attributes;

internal enum AttributeState
{
    /// <summary>No rule gives the attribute, or the last one removes it with "!name".</summary>
    Unspecified,

    /// <summary>"name".</summary>
    Set,

    /// <summary>"-name".</summary>
    Unset,

    /// <summary>"name=value".</summary>
    Value,
}
