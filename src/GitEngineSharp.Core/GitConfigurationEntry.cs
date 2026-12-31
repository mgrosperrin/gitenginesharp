namespace GitEngineSharp;

/// <summary>A value in the configuration of Git.</summary>
/// <param name="Key">
/// The full name, such as "branch.main.remote". The first and last parts are in lowercase: Git ignores their case. The case of the middle
/// part matters.
/// </param>
/// <param name="Value">
/// The value, or null if the key has no "=", which means true for a Boolean. Bytes that are not valid UTF-8 are replaced.
/// </param>
/// <param name="Level">Where the value comes from.</param>
/// <param name="FilePath">The file that contains it, possibly an included one. Null for an environment variable.</param>
/// <remarks>A value can contain a secret, such as the password of a URL: <see cref="ToString"/> does not show it.</remarks>
public sealed record GitConfigurationEntry(string Key, string? Value, GitConfigurationLevel Level, string? FilePath)
{
    /// <summary>Gives the key and its origin, without the value nor the password of a URL.</summary>
    /// <returns>The key and its origin.</returns>
    public override string ToString() => $"{Configuration.ConfigurationKey.RemoveCredentials(Key)} ({FilePath ?? "environment"})";
}
