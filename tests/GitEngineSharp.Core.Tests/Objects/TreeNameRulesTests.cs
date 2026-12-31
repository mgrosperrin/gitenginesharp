using GitEngineSharp.Objects;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.Objects;

public class TreeNameRulesTests
{
    private static readonly string[] Names =
    [
        ".", "..", ".git", ".GIT", ".git ", ".git.", ".git . .", ".git:x", ".git::$INDEX_ALLOCATION", ".git\\x", ".git/x",
        "git~1", "GIT~1", "git~1 ", "git~1.", "git~1:x", "git~2", ".gitx", ".git x", ".git\t", "a\\.git", "a\\..", "a\\git~1", "..\\x",
        "a\\.git\\b", "...", ".. ", ". ", ":x", ".git\u200c", ".g\u200cit", "\u200c.git", "\ufeff.git", ".\u202agit", ".\u206fgit", ".g\u200bit",
        ".git\u200c ", ".\u200c", "git\u200c~1", ".g\u0131t", ".gi\u212at", "a:b", "con", "a\\b", "a\\", "\\",
        ".gitmodules", ".GITMODULES", ".gitmodules ", ".gitmodules:x", ".gitmod\u200cules", "a\\.gitmodules",
        "gitmod~1", "gitmod~4", "gitmod~5", "gitmod~0", "GITMOD~1", "gitmod~1.", "gitmod~1x", "gitmo~10", "gi7eba", "gi7eba~1", "gi7eba~9",
        "gi7eba~0", "gi7eba~10", "gi7eba~1 ", "gi7eb~10", "gi7eb~1", "gi7eb~1x", "gi7e~123", "gi~12345", "g~123456", "~1234567", "~12345678",
        new('a', 4096),
        ".git\uFFFD", ".git\uFFFE", ".git\uFFFF", ".git\uFDCF", ".git\uFDD0", ".git\uFDEF", ".git\uFDF0", ".git\U0001FFFE", ".git\U0010FFFF",
        ".gitmodules\uFFFE", ".gi\uFFFEt",
    ];

    private static readonly byte[][] InvalidNames =
    [
        [.. ".git"u8, 0x8B],
        [.. ".git"u8, 0xBE, .. "modules"u8],
        [.. ".git"u8, 0xCF, .. "\\"u8],
        [.. ".git"u8, 0xED, 0xA0, 0x80],
        [.. ".git"u8, 0xF4, 0x90, 0x80, 0x80],
        [.. ".git"u8, 0xC0, 0xAF],
        [.. ".git"u8, 0xE2, 0x80],
        [.. ".gitmodules"u8, 0xFF],
        [.. ".gi"u8, 0xFF, .. "t"u8],
        [.. ".g"u8, 0xFF],
    ];

    [Theory]
    [InlineData(GitFileMode.File)]
    [InlineData(GitFileMode.SymbolicLink)]
    public void Refuses_the_same_names_as_git_fsck(GitFileMode mode)
    {
        using var repository = new TestRepository();
        var blob = ObjectId.Parse(repository.GitWithInput("x"u8, "hash-object", "-w", "--stdin"));
        var names = Names.Select(n => new GitPath(n)).Concat(InvalidNames.Select(n => new GitPath(n))).ToList();
        var trees = names.ToDictionary(
            name => repository.GitWithInput(
                TreeFormat.Write([new(name, mode, blob)]), "hash-object", "-t", "tree", "-w", "--literally", "--stdin"),
            name => name);

        var refused = repository.GetFsckErrors().Where(trees.ContainsKey).Select(id => trees[id]);

        Assert.Equal(refused.Order(), names.Where(n => !TreeNameRules.IsAllowed(n.Bytes, mode)).Order());
    }

    // The limit on the length only exists since Git 2.44, so it is not compared.
    [Fact]
    public void Names_that_are_too_long_are_refused() =>
        Assert.False(TreeNameRules.IsAllowed(new byte[4097].Select(_ => (byte)'a').ToArray(), GitFileMode.File));

    // Git only refuses them on Windows, but a tree created elsewhere can be checked out there.
    [Theory]
    [InlineData(".gitmodules\\x")]
    [InlineData("gitmod~1\\x")]
    public void Windows_separators_are_considered_on_every_platform(string name) =>
        Assert.False(TreeNameRules.IsAllowed(new GitPath(name).Bytes, GitFileMode.SymbolicLink));
}
