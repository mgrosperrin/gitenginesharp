namespace GitEngineSharp.Conversion;

/// <summary>The values of "core.autocrlf".</summary>
internal enum AutomaticCrlf
{
    Off,

    /// <summary>"true": LF in the repository, CRLF in the working tree.</summary>
    On,

    /// <summary>"input": LF in the repository, and nothing changes in the working tree.</summary>
    Input,
}
