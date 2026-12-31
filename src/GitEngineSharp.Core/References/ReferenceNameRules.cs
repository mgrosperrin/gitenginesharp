using System.Buffers;

namespace GitEngineSharp.References;

/// <summary>The names that Git accepts for a reference, as documented by "git check-ref-format".</summary>
internal static class ReferenceNameRules
{
    private static readonly SearchValues<byte> Forbidden = SearchValues.Create("~^:?*[\\\x7F"u8);

    /// <summary>Whether a full name, such as "refs/heads/main", is valid.</summary>
    public static bool IsValid(ReadOnlySpan<byte> name)
    {
        if (name.IndexOf((byte)'/') < 0
            || name[^1] == '.'
            || name.IndexOf(".."u8) >= 0
            || name.IndexOf("@{"u8) >= 0
            || name.ContainsAnyInRange((byte)0, (byte)' ')
            || name.ContainsAny(Forbidden))
        {
            return false;
        }

        foreach (var range in name.Split((byte)'/'))
        {
            var component = name[range];
            if (component.IsEmpty || component[0] == '.' || component.EndsWith(".lock"u8))
            {
                return false;
            }
        }

        return true;
    }
}
