using GitEngineSharp.Core.Tests.Diff;

namespace GitEngineSharp.Core.Tests.Merging;

/// <summary>Merges random commits. The merged tree, the versions in conflict and the kinds of conflicts must be those of "git merge-tree".</summary>
public sealed class TreeMergeComparisonTests
{
    // If the two sides have merged each other before, this gives as many levels of merged ancestors.
    [Theory]
    [InlineData(1, 1200, 0, GitDirectoryRenameBehavior.Ignore, GitConflictStyle.Merge)]
    [InlineData(2, 1200, 0, GitDirectoryRenameBehavior.Conflict, GitConflictStyle.Diff3)]
    [InlineData(3, 600, 0, GitDirectoryRenameBehavior.Follow, GitConflictStyle.ZealousDiff3)]
    [InlineData(4, 600, 1, GitDirectoryRenameBehavior.Ignore, GitConflictStyle.Diff3)]
    [InlineData(5, 300, 2, GitDirectoryRenameBehavior.Conflict, GitConflictStyle.Merge)]
    public void Random_commits_are_merged_like_git(int seed, int count, int crossedMerges, GitDirectoryRenameBehavior directoryRenames, GitConflictStyle style)
    {
        using var sample = new MergeSample(seed == 3 ? GitHashAlgorithm.Sha256 : GitHashAlgorithm.Sha1);
        var random = new RandomTrees(seed) { SpecialFiles = 5 };
        var wide = new RandomTrees(seed) { SpecialFiles = 2, IsWide = true };
        var commits = new List<TestCommit>();
        var merges = new List<(int Base, int Ours, int Theirs)>();
        for (var i = 0; i < count; i++)
        {
            merges.Add(AddHistory(commits, i % 4 == 0 ? wide : random, crossedMerges));
        }

        var ids = sample.Create(commits);
        var pairs = merges.Select(m => (Base: crossedMerges > 0 ? (ObjectId?)null : ids[m.Base], Ours: ids[m.Ours], Theirs: ids[m.Theirs])).ToList();
        var expected = sample.MergeWithGit(
            pairs,
            $"merge.directoryRenames={GetName(directoryRenames)}",
            $"merge.conflictStyle={(style == GitConflictStyle.ZealousDiff3 ? "zdiff3" : style == GitConflictStyle.Diff3 ? "diff3" : "merge")}",
            "core.abbrev=7");
        var options = new GitTreeMergeOptions { DirectoryRenames = directoryRenames, ConflictStyle = style };
        var token = TestContext.Current.CancellationToken;

        Assert.Equal(count, expected.Length);
        var ignored = 0;
        for (var i = 0; i < count; i++)
        {
            var (@base, ours, theirs) = pairs[i];
            var merge = @base is null
                ? sample.Repository.MergeTrees(ours, theirs, options, token)
                : sample.Repository.MergeTrees(@base, ours, theirs, options, token);
            if (HasLostFile(merge, commits[merges[i].Base..(merges[i].Theirs + 1)]))
            {
                ignored++;
                continue;
            }

            Assert.Equal($"{i} {expected[i]}", $"{i} {MergeSample.Summarize(merge)}");
        }

        Assert.InRange(ignored, 0, count / 20);
    }

    private static string GetName(GitDirectoryRenameBehavior behavior) => behavior switch
    {
        GitDirectoryRenameBehavior.Conflict => "conflict",
        GitDirectoryRenameBehavior.Follow => "true",
        _ => "false",
    };

    /// <summary>Adds a commit, and two others that follow it and that each merge the previous version of the other one several times.</summary>
    private static (int Base, int Ours, int Theirs) AddHistory(List<TestCommit> commits, RandomTrees random, int crossedMerges)
    {
        var start = commits.Count;
        var files = random.Create();
        var (ours, theirs) = (random.Change(files), random.Change(files));
        commits.AddRange(new TestCommit(files), new TestCommit(ours, start), new TestCommit(theirs, start));
        for (var i = 0; i < crossedMerges; i++)
        {
            var (first, second) = (commits.Count - 2, commits.Count - 1);
            (ours, theirs) = (random.Change(ours, maxChanges: 2), random.Change(theirs, maxChanges: 2));
            commits.AddRange(new TestCommit(ours, first, second), new TestCommit(theirs, second, first));
        }

        return (start, commits.Count - 2, commits.Count - 1);
    }

    /// <summary>
    /// Whether this is a case where Git 2.43 loses a file: one that follows a directory, and finds at its new path a directory, another file that must
    /// become a directory, or its own path before it was renamed.
    /// </summary>
    private static bool HasLostFile(GitTreeMerge merge, List<TestCommit> history) => merge.RelocatedFiles.Any(f =>
        history.Exists(c => c.Files.ContainsKey(f.NewPath.ToString()))
        || merge.Conflicts.Any(c => c.Kind == GitTreeConflictKind.FileAndDirectory
            && $"{f.NewPath}/".StartsWith($"{c.OtherPaths[0]}/", StringComparison.Ordinal)));
}
