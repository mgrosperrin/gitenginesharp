namespace GitEngineSharp;

/// <summary>An additional header of a commit, such as a signature.</summary>
/// <param name="Name">The name of the header.</param>
/// <param name="Value">The value, possibly on several lines.</param>
public sealed record GitObjectHeader(string Name, string Value);
