using System.Text;

namespace GitEngineSharp.Protocol;

/// <summary>What the server says it can do, as "name" or "name=value". A name can appear several times.</summary>
internal sealed class ServerCapabilities
{
    private readonly HashSet<string> _all;

    private ServerCapabilities(HashSet<string> all) => _all = all;

    public static ServerCapabilities None { get; } = new([]);

    public static ServerCapabilities Parse(ReadOnlySpan<byte> text) =>
        new([.. Encoding.Latin1.GetString(text).Split(' ', StringSplitOptions.RemoveEmptyEntries)]);

    /// <summary>In protocol v2, each capability has its own packet, and its value can contain spaces.</summary>
    public static ServerCapabilities Create(IEnumerable<string> capabilities) => new([.. capabilities]);

    /// <summary>The exact bytes of a value given by <see cref="Parse"/>: a reference name is not necessarily valid UTF-8.</summary>
    public static byte[] GetBytes(string value) => Encoding.Latin1.GetBytes(value);

    public bool Contains(string name) => _all.Contains(name) || GetValue(name) is not null;

    public string? GetValue(string name) => GetValues(name).FirstOrDefault();

    public IEnumerable<string> GetValues(string name) => _all
        .Where(c => c.Length > name.Length && c[name.Length] == '=' && c.StartsWith(name, StringComparison.Ordinal))
        .Select(c => c[(name.Length + 1)..]);

    /// <summary>Whether the value, seen as a list of words, contains one of them.</summary>
    public bool HasFeature(string name, string feature) => GetValues(name).Any(v => v.Split(' ').Contains(feature));

    public GitHashAlgorithm GetHashAlgorithm() => GetValue("object-format") switch
    {
        null or "sha1" => GitHashAlgorithm.Sha1,
        "sha256" => GitHashAlgorithm.Sha256,
        _ => throw new GitInvalidDataException("The server uses an unknown hash algorithm."),
    };
}
