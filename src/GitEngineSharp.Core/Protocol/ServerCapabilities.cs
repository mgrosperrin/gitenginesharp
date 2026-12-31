using System.Text;

namespace GitEngineSharp.Protocol;

/// <summary>What the server says it can do, as "name" or "name=value". A name can appear several times.</summary>
internal sealed class ServerCapabilities
{
    private readonly HashSet<string> _all;

    private ServerCapabilities(HashSet<string> all) => _all = all;

    public static ServerCapabilities None { get; } = new([]);

    public static ServerCapabilities Parse(ReadOnlySpan<byte> text) =>
        new([.. Encoding.UTF8.GetString(text).Split(' ', StringSplitOptions.RemoveEmptyEntries)]);

    public bool Contains(string name) => _all.Contains(name) || GetValue(name) is not null;

    public string? GetValue(string name) =>
        _all.FirstOrDefault(c => c.Length > name.Length && c[name.Length] == '=' && c.StartsWith(name, StringComparison.Ordinal))
            ?[(name.Length + 1)..];
}
