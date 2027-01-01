using GitEngineSharp.Core.Tests.Diff;
using GitEngineSharp.Repositories;

namespace GitEngineSharp.Core.Tests.Merging;

/// <summary>The settings of a repository on the disk change how it is merged.</summary>
public sealed class MergeSettingsTests : IDisposable
{
    private readonly MergeSample _sample = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("merge.conflictStyle", "diff3", "Content:f DirectoryRenameToConfirm:b/3")]
    [InlineData("merge.conflictStyle", "zdiff3", "Content:f DirectoryRenameToConfirm:b/3")]
    [InlineData("merge.default", "union", "DirectoryRenameToConfirm:b/3")]
    [InlineData("merge.default", "binary", "Binary:b/1 Binary:f DirectoryRenameToConfirm:b/3")]
    [InlineData("merge.default", "unknown", "Content:f DirectoryRenameToConfirm:b/3")]
    [InlineData("merge.directoryRenames", "yes", "Content:f")]
    [InlineData("merge.directoryRenames", "false", "Content:f")]
    [InlineData("merge.directoryRenames", "other", "Content:f DirectoryRenameToConfirm:b/3")]
    [InlineData("merge.renames", "copies", "Content:f DirectoryRenameToConfirm:b/3")]
    [InlineData("merge.renameLimit", "1", "Content:f ModifiedAndDeleted:a/1")]
    [InlineData("diff.renameLimit", "1", "Content:f ModifiedAndDeleted:a/1")]
    [InlineData("merge.renameLimit", "0", "Content:f DirectoryRenameToConfirm:b/3")]
    [InlineData("core.attributesFile", "../given.attributes", "Binary:f DirectoryRenameToConfirm:b/3")]
    [InlineData("info/attributes", "", "Binary:f DirectoryRenameToConfirm:b/3")]
    public void Settings_have_the_same_effect_as_in_git(string key, string value, string conflicts)
    {
        // With a limit, a renamed file must not be found by its name only.
        var limited = key.EndsWith("renameLimit", StringComparison.Ordinal);
        var ids = CreateCommits(limited ? "b/4=1 2 3 4 0;b/5=5 6 7 8 0;f=1" : "b/1=1 2 3 4 0;b/2=5 6 7 8;f=1");
        var git = _sample.Trees.Git;
        File.WriteAllText(Path.Join(git.Root, "given.attributes"), "f -merge\n");
        if (value.Length > 0)
        {
            git.Git("config", key, value);
        }
        else
        {
            Directory.CreateDirectory(Path.Join(git.Path, ".git", "info"));
            File.WriteAllText(Path.Join(git.Path, ".git", "info", "attributes"), "f -merge\n");
        }

        using var repository = Open();
        var merge = repository.MergeTrees(ids[0], ids[1], ids[2], null, Token);

        Assert.Equal(conflicts, GetConflicts(merge));
        Assert.Equal(_sample.MergeWithGit([(ids[0], ids[1], ids[2])]).Single().ToString(), MergeSample.Summarize(merge).ToString());
    }

    [Theory]
    [InlineData("merge.renames")]
    [InlineData("diff.renames")]
    public void Renames_can_be_disabled(string key)
    {
        // Git 2.43 does not apply it to "merge-tree", only to "merge".
        var ids = CreateCommits("b/1=1 2 3 4 0;b/2=5 6 7 8;f=1");
        _sample.Trees.Git.Git("config", key, "false");

        using var repository = Open();

        Assert.Equal("Content:f ModifiedAndDeleted:a/1", GetConflicts(repository.MergeTrees(ids[0], ids[1], ids[2], null, Token)));
        Assert.Equal(
            "Content:f DirectoryRenameToConfirm:b/3",
            GetConflicts(repository.MergeTrees(ids[0], ids[1], ids[2], new() { DetectRenames = true }, Token)));
    }

    [Theory]
    [InlineData("merge.conflictStyle", "other")]
    [InlineData("merge.renames", "other")]
    [InlineData("merge.renameLimit", "other")]
    public void Invalid_settings_are_reported(string key, string value)
    {
        var ids = CreateCommits("f=1");
        _sample.Trees.Git.Git("config", key, value);

        using var repository = Open();

        Assert.Throws<GitInvalidDataException>(() => repository.MergeTrees(ids[0], ids[1], ids[2], null, Token));
    }

    [Theory]
    [InlineData("merge.ours.driver", "ours")]
    [InlineData("merge.union.name", "union")]
    public void A_configured_driver_is_an_error_unless_it_is_ignored(string key, string name)
    {
        var ids = CreateCommits("b/1=1 2 3 4;f=1");
        _sample.Trees.Git.Git("config", key, "true");
        _sample.Trees.Git.Git("config", "merge.default", name);

        using (var repository = Open())
        {
            var exception = Assert.Throws<GitFeatureNotSupportedException>(() => repository.MergeTrees(ids[0], ids[1], ids[2], null, Token));
            Assert.Equal(GitFeature.ExternalDiffOrMergeDriver, exception.Feature);
            Assert.True(repository.IsMergeTreesSupported);
        }

        using (var repository = Open(new() { ExternalDiffAndMergeDrivers = GitUnsupportedFeatureBehavior.Ignore }))
        {
            Assert.Equal(name == "ours", GetConflicts(repository.MergeTrees(ids[0], ids[1], ids[2], null, Token)).StartsWith("Content:f", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Renormalization_is_not_supported()
    {
        var ids = CreateCommits("f=1");
        _sample.Trees.Git.Git("config", "merge.renormalize", "true");
        var before = _sample.Trees.Git.Git("count-objects", "-v");

        using var repository = Open();

        Assert.False(repository.IsMergeTreesSupported);
        Assert.True(repository.IsHistorySupported);
        var exception = Assert.Throws<GitFeatureNotSupportedException>(() => repository.MergeTrees(ids[1], ids[2], null, Token));
        Assert.Equal(GitFeature.MergeRenormalization, exception.Feature);
        Assert.Throws<GitFeatureNotSupportedException>(() => repository.MergeTrees(ids[0], ids[1], ids[2], null, Token));
        Assert.Equal(before, _sample.Trees.Git.Git("count-objects", "-v"));
    }

    [Fact]
    public void Replaced_objects_are_not_supported()
    {
        var ids = CreateCommits("f=1");
        _sample.Trees.Git.Git("replace", $"{ids[1]}", $"{ids[2]}");

        using var repository = Open();

        Assert.False(repository.IsMergeTreesSupported);
        Assert.Throws<GitFeatureNotSupportedException>(() => repository.MergeTrees(ids[0], ids[1], ids[2], null, Token));
    }

    public void Dispose() => _sample.Dispose();

    /// <summary>Our side has what is given and has changed "f". The other one has changed "a/1", "a/2" and "f", and added "a/3".</summary>
    private ObjectId[] CreateCommits(string ours) => _sample.Create(
    [
        new TestCommit(TreeMergeTests.Parse("a/1=1 2 3 4;a/2=5 6 7 8;f=0")),
        new TestCommit(TreeMergeTests.Parse(ours), 0),
        new TestCommit(TreeMergeTests.Parse("a/1=0 1 2 3 4;a/2=5 6 7 8;a/3=9;f=2"), 0),
    ]);

    private GitRepository Open(GitRepositoryOptions? options = null)
    {
        var git = _sample.Trees.Git;
        var variables = new Dictionary<string, string>
        {
            ["GIT_CONFIG_NOSYSTEM"] = "1",
            ["GIT_CONFIG_GLOBAL"] = Path.Join(git.Root, "empty.config"),
        };
        return GitRepository.Open(git.Path, options, RepositoryEnvironment.Read(variables.GetValueOrDefault) with { IsOwned = _ => true });
    }

    private static string GetConflicts(GitTreeMerge merge) =>
        string.Join(' ', merge.Conflicts.Select(c => $"{c.Kind}:{c.Path}").Order(StringComparer.Ordinal));
}
