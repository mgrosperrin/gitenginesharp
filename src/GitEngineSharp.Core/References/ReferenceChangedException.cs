namespace GitEngineSharp.References;

/// <summary>A reference does not contain what the caller expected, probably because another program has changed it. Nothing was changed.</summary>
internal sealed class ReferenceChangedException(string message) : GitException(message);
