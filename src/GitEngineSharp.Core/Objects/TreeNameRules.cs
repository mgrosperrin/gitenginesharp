using System.Buffers;
using System.Text;

namespace GitEngineSharp.Objects;

/// <summary>
/// Names that must not appear in a tree because a checkout could write outside the working tree or inside ".git".
/// Same rules as "git fsck", on every platform: a tree created on Linux can be checked out on Windows or macOS.
/// </summary>
internal static class TreeNameRules
{
    // NTFS gives a file a short name: its first six letters or, after several conflicts, two letters and a hash.
    private const string GitModulesShortName = "gitmod";
    private const string GitModulesHashedShortName = "gi7eba";
    private const int ShortNameLength = 8;

    // Default value of "fsck.largePathname".
    private const int MaxNameLength = 4096;

    public static bool IsAllowed(ReadOnlySpan<byte> name, GitFileMode mode)
    {
        if (name.IsEmpty
            || name.Length > MaxNameLength
            || name.ContainsAny((byte)'/', (byte)0)
            || name.SequenceEqual("."u8)
            || name.SequenceEqual(".."u8))
        {
            return false;
        }

        if (IsHfsEquivalent(name, ".git"))
        {
            return false;
        }

        var isLink = mode == GitFileMode.SymbolicLink;
        if (isLink && IsHfsEquivalent(name, ".gitmodules"))
        {
            return false;
        }

        // Windows also separates directories with "\".
        while (true)
        {
            if (IsNtfsDotGit(name) || (isLink && IsNtfsDotGitModules(name)))
            {
                return false;
            }

            var separator = name.IndexOf((byte)'\\');
            if (separator < 0)
            {
                return true;
            }

            name = name[(separator + 1)..];
        }
    }

    /// <summary>
    /// macOS ignores the case and some invisible characters. As in "git fsck", an invalid character ends the name.
    /// </summary>
    private static bool IsHfsEquivalent(ReadOnlySpan<byte> name, string expected)
    {
        var position = 0;
        while (!name.IsEmpty)
        {
            if (Rune.DecodeFromUtf8(name, out var rune, out var length) != OperationStatus.Done
                || IsNonCharacter(rune.Value))
            {
                break;
            }

            name = name[length..];
            if (IsIgnoredByHfs(rune.Value))
            {
                continue;
            }

            if (position == expected.Length || !rune.IsAscii || char.ToLowerInvariant((char)rune.Value) != expected[position])
            {
                return false;
            }

            position++;
        }

        return position == expected.Length;
    }

    private static bool IsNonCharacter(int c) => (c & 0xFFFE) == 0xFFFE;

    private static bool IsIgnoredByHfs(int c) =>
        c is (>= 0x200C and <= 0x200F) or (>= 0x202A and <= 0x202E) or (>= 0x206A and <= 0x206F) or 0xFEFF;

    private static bool IsNtfsDotGit(ReadOnlySpan<byte> name) =>
        (StartsWith(name, ".git") && IsNtfsEnd(name[4..], orSeparator: true))
        || (StartsWith(name, "git~1") && IsNtfsEnd(name[5..], orSeparator: true));

    private static bool IsNtfsDotGitModules(ReadOnlySpan<byte> name)
    {
        const string LongName = ".gitmodules";
        if (StartsWith(name, LongName) && IsNtfsEnd(name[LongName.Length..], orSeparator: false))
        {
            return true;
        }

        if (name.Length < ShortNameLength || !IsNtfsEnd(name[ShortNameLength..], orSeparator: false))
        {
            return false;
        }

        name = name[..ShortNameLength];
        var tilde = name.IndexOf((byte)'~');
        if (tilde < 0)
        {
            return false;
        }

        var number = name[(tilde + 1)..];
        return (tilde == GitModulesShortName.Length && StartsWith(name, GitModulesShortName) && number[0] is >= (byte)'1' and <= (byte)'4')
            || (tilde <= GitModulesHashedShortName.Length
                && StartsWith(name, GitModulesHashedShortName[..tilde])
                && number[0] != '0'
                && !number.ContainsAnyExceptInRange((byte)'0', (byte)'9'));
    }

    private static bool StartsWith(ReadOnlySpan<byte> name, string prefix) =>
        name.Length >= prefix.Length && Ascii.EqualsIgnoreCase(name[..prefix.Length], prefix);

    /// <summary>NTFS ignores final spaces and dots, and ":" introduces a stream of the same file.</summary>
    private static bool IsNtfsEnd(ReadOnlySpan<byte> rest, bool orSeparator)
    {
        rest = rest.TrimStart(" ."u8);
        return rest.IsEmpty || rest[0] == ':' || (orSeparator && rest[0] == '\\');
    }
}
