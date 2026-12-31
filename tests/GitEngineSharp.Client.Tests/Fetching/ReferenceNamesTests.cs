using GitEngineSharp.Fetching;

namespace GitEngineSharp.Client.Tests.Fetching;

public class ReferenceNamesTests
{
    [Fact]
    public void Names_that_cannot_exist_together_are_found()
    {
        var names = new ReferenceNames(["refs/heads/a/b", "refs/heads/Main"], ignoresCase: false);
        Assert.NotNull(names.FindConflict("refs/heads/a"));
        Assert.NotNull(names.FindConflict("refs/heads/a/b/c"));
        Assert.Null(names.FindConflict("refs/heads/a/c"));
        Assert.Null(names.FindConflict("refs/heads/main"));
        names.Remove("refs/heads/a/b");
        Assert.Null(names.FindConflict("refs/heads/a"));

        names = new ReferenceNames(["refs/heads/a/b", "refs/heads/Main"], ignoresCase: true);
        Assert.NotNull(names.FindConflict("refs/heads/main"));
        Assert.NotNull(names.FindConflict("refs/heads/A/c"));
        Assert.Null(names.FindConflict("refs/heads/a/c"));
        Assert.Null(names.FindConflict("refs/heads/Main"));
        names.Remove("refs/heads/Main");
        Assert.Null(names.FindConflict("refs/heads/main"));
    }
}
