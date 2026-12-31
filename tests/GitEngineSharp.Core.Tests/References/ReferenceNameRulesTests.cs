using GitEngineSharp.References;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.References;

public class ReferenceNameRulesTests
{
    private static readonly string[] Names =
    [
        "refs/heads/main", "main", "refs/heads/", "/refs/heads/a", "refs//a", "refs/heads/a.", "refs/heads/.a", "refs/.a/b", "refs/a./b",
        "refs/heads/a..b", "refs/heads/a.lock", "refs/a.lock/b", "refs/heads/a.lockx", "refs/heads/.lock", "refs/heads/a b", "refs/heads/a~",
        "refs/heads/a^b", "refs/heads/a:b", "refs/heads/a?", "refs/heads/a*", "refs/heads/a[b", "refs/heads/a]b", "refs/heads/a\\b",
        "refs/heads/a@{b", "refs/heads/a@b", "refs/heads/@", "@", "a/@", "refs/heads/{a}", "refs/heads/a\tb", "refs/heads/a\u007f", "refs/heads/a\n",
        "refs/heads/\u00e9t\u00e9", "refs/heads/-a", "refs/heads/a.LOCK", "refs/heads/HEAD", "a/b", "refs/heads/a@", "refs/heads/a.b.c",
    ];

    [Fact]
    public void Accepts_the_same_names_as_git()
    {
        using var repository = new TestRepository();
        var expected = Names.Where(name =>
        {
            using var process = repository.StartProcess("check-ref-format", name);
            process.WaitForExit();
            return process.ExitCode == 0;
        });

        Assert.Equal(expected, Names.Where(name => ReferenceNameRules.IsValid(new GitPath(name).Bytes)));
    }

    [Fact]
    public void Empty_name_is_refused() => Assert.False(ReferenceNameRules.IsValid(default));
}
