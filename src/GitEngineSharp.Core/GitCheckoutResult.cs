namespace GitEngineSharp;

/// <summary>What a change of the working directory gave.</summary>
/// <param name="Warnings">
/// What Git also reports without failing, one text for each: the directory of a submodule that could not be deleted because it is not empty,
/// or a file that cannot be converted to the encoding that its attributes ask for. The names come from the repository, but control and
/// invisible characters are replaced.
/// </param>
public sealed record GitCheckoutResult(IReadOnlyList<string> Warnings);
