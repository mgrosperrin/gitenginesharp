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
        ".gitattributes", ".GitAttributes", ".gitattributes .", ".gitattributes:x", ".git\u200cattributes",
        "gitatt~1", "gitatt~4", "gitatt~5", "gi7d29~1", "gi7d29~9", "gi7d29~0", "gi7d2~10", "gi7d2~1", "gi7d~123", "gi7e2~10",
        ".gitignore", ".mailmap", "gitign~1", "mailma~1",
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
    [InlineData(GitFileMode.Executable)]
    [InlineData(GitFileMode.SymbolicLink)]
    [InlineData(GitFileMode.Directory)]
    public void Refuses_the_same_names_as_git_fsck(GitFileMode mode)
    {
        using var repository = new TestRepository();
        var file = ObjectId.Parse(Write(repository, "x"u8, "blob"));
        var names = Names.Select(n => new GitPath(n)).Concat(InvalidNames.Select(n => new GitPath(n))).ToList();

        // Git reports some errors on the tree and others on the entry: each directory needs an ID of its own.
        var entries = names.Select((name, i) => new GitTreeEntry(name, mode, mode == GitFileMode.Directory
            ? ObjectId.Parse(Write(repository, TreeFormat.Write([new($"unique{i}", GitFileMode.File, file)]), "tree"))
            : file)).ToList();
        var trees = entries.ToDictionary(entry => Write(repository, TreeFormat.Write([entry]), "tree"), entry => entry.Name);
        if (mode == GitFileMode.Directory)
        {
            entries.ForEach(entry => trees.Add($"{entry.Id}", entry.Name));
        }

        var refused = repository.GetFsckErrors().Where(trees.ContainsKey).Select(id => trees[id]).Distinct();

        Assert.Equal(refused.Order(), names.Where(n => !TreeNameRules.IsAllowed(n.Bytes, mode)).Order());
    }

    // The limit on the length only exists since Git 2.44, so it is not compared.
    [Fact]
    public void Names_that_are_too_long_are_refused() =>
        Assert.False(TreeNameRules.IsAllowed(new byte[4097].Select(_ => (byte)'a').ToArray(), GitFileMode.File));

    // Git does not refuse them all, or only on Windows, but a tree created elsewhere can be checked out there.
    [Theory]
    [InlineData(".gitmodules\\x")]
    [InlineData("gitmod~1\\x")]
    [InlineData("a\\.gitattributes")]
    public void Windows_separators_are_considered_on_every_platform(string name) =>
        Assert.False(TreeNameRules.IsAllowed(new GitPath(name).Bytes, GitFileMode.Directory));

    private static string Write(TestRepository repository, ReadOnlySpan<byte> content, string type) =>
        repository.GitWithInput(content, "hash-object", "-t", type, "-w", "--literally", "--stdin");
}
