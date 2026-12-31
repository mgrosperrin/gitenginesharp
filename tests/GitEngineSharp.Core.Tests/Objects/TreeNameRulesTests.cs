using System.Text;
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
        ".gitmodules", ".GITMODULES", ".gitmodules ", ".gitmodules:x", ".gitmod\u200cules", ".gitmodules\\x", "a\\.gitmodules",
        "gitmod~1", "gitmod~4", "gitmod~5", "gitmod~0", "GITMOD~1", "gitmod~1.", "gitmod~1x", "gitmo~10", "gi7eba", "gi7eba~1", "gi7eba~9",
        "gi7eba~0", "gi7eba~10", "gi7eba~1 ", "gi7eb~10", "gi7eb~1", "gi7eb~1x", "gi7e~123", "gi~12345", "g~123456", "~1234567", "~12345678",
    ];

    [Theory]
    [InlineData(GitFileMode.File)]
    [InlineData(GitFileMode.SymbolicLink)]
    public void Refuses_the_same_names_as_git_fsck(GitFileMode mode)
    {
        using var repository = new TestRepository();
        var blob = ObjectId.Parse(repository.GitWithInput("x"u8, "hash-object", "-w", "--stdin"));
        var trees = Names.ToDictionary(
            name => repository.GitWithInput(
                TreeFormat.Write([new(name, mode, blob)]), "hash-object", "-t", "tree", "-w", "--literally", "--stdin"),
            name => name);

        var refused = repository.GetFsckErrors().Where(trees.ContainsKey).Select(id => trees[id]);

        Assert.Equal(
            refused.Order(StringComparer.Ordinal),
            Names.Where(n => !TreeNameRules.IsAllowed(Encoding.UTF8.GetBytes(n), mode)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Names_that_are_not_utf8_are_allowed() =>
        Assert.True(TreeNameRules.IsAllowed([(byte)'.', (byte)'g', 0xFF], GitFileMode.File));
}
