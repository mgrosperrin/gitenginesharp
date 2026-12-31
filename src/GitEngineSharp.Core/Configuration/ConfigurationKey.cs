namespace GitEngineSharp.Configuration;

/// <summary>The name of a configuration value: a section, an optional subsection, and a name in the section.</summary>
/// <param name="Section">As it was given. Its case does not matter.</param>
/// <param name="Subsection">Its case matters.</param>
/// <param name="Name">As it was given. Its case does not matter.</param>
internal readonly record struct ConfigurationKey(string Section, string? Subsection, string Name)
{
    /// <summary>The form in which keys are compared.</summary>
    public string Canonical => $"{CanonicalSection}.{Name.ToLowerInvariant()}";

    /// <summary>The form in which sections are compared.</summary>
    public string CanonicalSection => GetCanonicalSection(Section, Subsection);

    /// <exception cref="ArgumentException">Git does not accept this name.</exception>
    public static ConfigurationKey Parse(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var first = key.IndexOf('.', StringComparison.Ordinal);
        var last = key.LastIndexOf('.');
        if (first <= 0 || !key[..first].All(IsNameCharacter) || !IsName(key[(last + 1)..]))
        {
            throw new ArgumentException(
                $"'{RemoveCredentials(key)}' is not a configuration key. A key looks like \"section.name\" or \"section.subsection.name\".", nameof(key));
        }

        var subsection = first == last ? null : key[(first + 1)..last];
        return subsection is not null && subsection.AsSpan().ContainsAny('\n', '\0')
            ? throw new ArgumentException("A configuration key cannot contain a line feed or a null character.", nameof(key))
            : new ConfigurationKey(key[..first], subsection, key[(last + 1)..]);
    }

    /// <summary>Gives a key in a form that can be shown: "url.*.insteadOf", among others, can contain a URL with a password.</summary>
    public static string RemoveCredentials(string key)
    {
        var at = key.LastIndexOf('@');
        var start = at < 0 ? -1 : key.IndexOf("://", StringComparison.Ordinal);
        return start < 0 || start > at ? key : $"{key[..(start + 3)]}...{key[at..]}";
    }

    public static string GetCanonicalSection(string section, string? subsection) =>
        subsection is null ? section.ToLowerInvariant() : $"{section.ToLowerInvariant()}.{subsection}";

    /// <summary>Whether sections and names can contain this character.</summary>
    public static bool IsNameCharacter(char value) => char.IsAsciiLetterOrDigit(value) || value == '-';

    private static bool IsName(string name) => name.Length > 0 && char.IsAsciiLetter(name[0]) && name.All(IsNameCharacter);
}
