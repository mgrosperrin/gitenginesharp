using System.Text;
using GitEngineSharp.Core.Tests.Diff;

namespace GitEngineSharp.Core.Tests.Merging;

/// <summary>
/// One case for each kind of conflict and for each rule. The result is given here, and must also be that of "git merge-tree".
/// </summary>
public sealed class TreeMergeTests : IDisposable
{
    private readonly MergeSample _sample = new();

    /// <summary>
    /// The files are written "path=lines", where each word is a line, separated by ";". The word before "!" is the type: "x" for an executable, "l"
    /// for a link, "s" for a submodule, "b" for a binary file. The sides are "O" and "T" in the results.
    /// </summary>
    [Theory]
    [InlineData("a=1 2 3 4;b=1", "a=0 1 2 3 4;b=1", "a=1 2 3 5;b=1;c=1", "a b c", "")]
    [InlineData("a=1 2 3", "a=1 2 3", "", "", "")]
    [InlineData("a=1 2 3", "a=1 5 3", "a=1 6 3", "a", "Content:a")]
    [InlineData("", "a=1", "a=2", "a", "Content:a")]
    [InlineData("a=1 2 3", "", "a=1 2 4", "a", "ModifiedAndDeleted:a")]
    [InlineData("a=b!1", "a=b!2", "a=b!3", "a", "Binary:a")]
    [InlineData("a=l!1", "a=l!2", "a=l!3", "a", "Content:a")]
    [InlineData("a=s!1", "a=s!2", "a=s!3", "a", "Submodule:a")]
    [InlineData("a=1 2 3", "a=x!1 2 3", "a=1 2 4", "a", "")]
    [InlineData("a=1", "a=l!1", "a=2", "a a~T", "DifferentTypes:a")]
    [InlineData("a=1", "a=l!1", "a=s!1", "a~O a~T", "DifferentTypes:a")]
    [InlineData("b=1", "b=1;a/b=1", "b=1;a=1", "a/b a~T b", "FileAndDirectory:a~T")]
    [InlineData("a=1 2 3 4", "b=1 2 3 4", "a=0 1 2 3 4", "b", "")]
    [InlineData("a=1 2 3 4", "b=1 2 3 4 5", "a=0 1 2 3 4", "b", "")]
    [InlineData("a=1 2 3 4", "b=1 2 3 4", "", "b", "RenamedAndDeleted:b")]
    [InlineData("a=1 2 3 4", "b=1 2 3 4", "c=0 1 2 3 4", "b c", "RenamedTwice:a")]
    [InlineData("a=1 2 3 4", "b=1 2 3 5", "a=1 2 3 6;b=7", "b", "RenamedToSamePath:b Content:b")]
    [InlineData("a=1 2 3 4;b=5 6 7 8", "c=1 2 3 4;b=5 6 7 8", "a=1 2 3 4;c=5 6 7 8", "c", "Content:c")]
    [InlineData("a/1=1;a/2=2", "b/1=1;b/2=2", "a/1=1;a/2=2;a/3=3", "b/1 b/2 b/3", "DirectoryRenameToConfirm:b/3")]
    [InlineData("a/1=1;a/2=2", "b/1=1;c/2=2", "a/1=1;a/2=2;a/3=3", "a/3 b/1 c/2", "DirectorySplit:a")]
    [InlineData("a/1=1;a/2=2", "b/1=1;b/2=2", "a/1=1;a/2=2;a/3=3;b/3=4", "a/3 b/1 b/2 b/3", "DirectoryRenameBlocked:b/3")]
    [InlineData(
        "a/1=1;a/2=2;b/1=3;b/2=4", "c/1=1;c/2=2;c/4=3;c/5=4", "a/1=1;a/2=2;b/1=3;b/2=4;a/3=5;b/3=6",
        "a/3 b/3 c/1 c/2 c/4 c/5", "DirectoryRenameToSamePath:c/3")]
    public void Trees_are_merged_like_git(string @base, string ours, string theirs, string files, string conflicts)
    {
        var ids = CreateCommits(@base, ours, theirs);
        var merges = new[] { (ids[0], ids[1], ids[2]), (ids[0], ids[2], ids[1]) };

        var results = merges.Select(m => Merge(m.Item1, m.Item2, m.Item3)).ToList();

        Assert.Equal(
            _sample.MergeWithGit(merges.Select(m => ((ObjectId?)m.Item1, m.Item2, m.Item3))).Select(m => m.ToString()),
            results.Select(r => MergeSample.Summarize(r).ToString()));
        Assert.Equal(files, Shorten(string.Join(' ', List(results[0]).Select(f => f.Path))));
        Assert.Equal(conflicts.Split(' ').Order(StringComparer.Ordinal), GetConflicts(results[0]).DefaultIfEmpty("").Select(Shorten).Order(StringComparer.Ordinal));
        Assert.All(results, r => Assert.Equal(conflicts.Length == 0, r.IsClean));

        string Shorten(string text) => text.Replace(ids[1].ToString(), "O").Replace(ids[2].ToString(), "T");
    }

    [Theory]
    [InlineData(GitDirectoryRenameBehavior.Conflict, "b/3", false)]
    [InlineData(GitDirectoryRenameBehavior.Follow, "b/3", true)]
    [InlineData(GitDirectoryRenameBehavior.Ignore, "a/3", true)]
    public void Files_can_follow_a_renamed_directory(GitDirectoryRenameBehavior behavior, string path, bool isClean)
    {
        var ids = CreateCommits("a/1=1;a/2=2", "b/1=1;b/2=2", "a/1=1;a/2=2;a/3=3");

        var merge = Merge(ids[0], ids[1], ids[2], new() { DirectoryRenames = behavior });

        Assert.Equal(isClean, merge.IsClean);
        Assert.Contains(path, List(merge).Select(f => f.Path));
        Assert.Equal(path == "a/3" ? [] : [new GitRelocatedFile(new GitPath("a/3"), new GitPath(path))], merge.RelocatedFiles);
    }

    [Fact]
    public void A_file_can_come_back_to_its_path_by_following_a_directory()
    {
        // Git 2.43 loses this file.
        var ids = CreateCommits("b=1 2 3 4;d/a=5 6 7 8", "b=1 2 3 4 5;a=5 6 7 8", "d/b=0 1 2 3 4;d/a=5 6 7 8");

        var merge = Merge(ids[0], ids[1], ids[2], new() { DirectoryRenames = GitDirectoryRenameBehavior.Follow });

        Assert.True(merge.IsClean);
        Assert.Equal(["a", "b"], List(merge).Select(f => f.Path));
        Assert.Equal("line 0\nline 1\nline 2\nline 3\nline 4\nline 5\n", Read(merge, "b"));
    }

    [Theory]
    [InlineData(GitDirectoryRenameBehavior.Follow, false)]
    [InlineData(GitDirectoryRenameBehavior.Follow, true)]
    [InlineData(GitDirectoryRenameBehavior.Conflict, false)]
    [InlineData(GitDirectoryRenameBehavior.Conflict, true)]
    public void An_unchanged_file_gives_way_to_a_directory_that_follows_another_one(GitDirectoryRenameBehavior behavior, bool isSwapped)
    {
        // Git 2.43 loses the file "b/sub".
        var ids = CreateCommits("a/x=1;a/y=2;b/sub=3", "b/x=1;b/y=2;b/sub=3", "a/x=1;a/y=2;a/w=4;a/sub/z=5;b/sub=3");
        var (ours, theirs) = isSwapped ? (ids[2], ids[1]) : (ids[1], ids[2]);

        var merge = Merge(ids[0], ours, theirs, new() { DirectoryRenames = behavior });

        Assert.Equal(["b/sub/z", $"b/sub~{ours}", "b/w", "b/x", "b/y"], List(merge).Select(f => f.Path).Order(StringComparer.Ordinal));
        Assert.Equal("line 3\n", Read(merge, $"b/sub~{ours}"));
        Assert.Contains($"FileAndDirectory:b/sub~{ours}", GetConflicts(merge));
        Assert.Contains(merge.ConflictedFiles, f => f.Path == new GitPath($"b/sub~{ours}"));
    }

    [Fact]
    public void Renames_can_be_ignored_or_limited()
    {
        var ids = CreateCommits("a=1 2 3 4;b=5 6 7 8", "c=1 2 3 4 0;d=5 6 7 8 0", "a=0 1 2 3 4;b=0 5 6 7 8");

        var all = Merge(ids[0], ids[1], ids[2]);
        var none = Merge(ids[0], ids[1], ids[2], new() { DetectRenames = false });
        var limited = Merge(ids[0], ids[1], ids[2], new() { RenameLimit = 1 });
        var similar = Merge(ids[0], ids[1], ids[2], new() { MinimumSimilarity = 95 });

        Assert.True(all.IsClean);
        Assert.False(all.IsRenameDetectionLimited);
        Assert.Equal(["ModifiedAndDeleted:a", "ModifiedAndDeleted:b"], GetConflicts(none));
        Assert.False(none.IsRenameDetectionLimited);
        Assert.Equal(["ModifiedAndDeleted:a", "ModifiedAndDeleted:b"], GetConflicts(limited));
        Assert.True(limited.IsRenameDetectionLimited);
        Assert.Equal(["ModifiedAndDeleted:a", "ModifiedAndDeleted:b"], GetConflicts(similar));
    }

    [Theory]
    [InlineData(GitConflictStyle.Merge, "merge")]
    [InlineData(GitConflictStyle.Diff3, "diff3")]
    [InlineData(GitConflictStyle.ZealousDiff3, "zdiff3")]
    public void Names_and_style_are_those_of_git(GitConflictStyle style, string name)
    {
        var ids = CreateCommits("a=1 2 3;d=1;e=1 2 3 4", "a=1 5 3;d=1;c/x=1;c~their_side=1;f=1 2 3 5", "a=1 6 7 3;d=1;c=1;e=1 2 3 6");
        _sample.Trees.Git.Git("branch", "my/side", $"{ids[1]}");
        _sample.Trees.Git.Git("branch", "their/side", $"{ids[2]}");

        var merge = Merge(ids[0], ids[1], ids[2], new() { OursLabel = "my/side", TheirsLabel = "their/side", BaseLabel = "start", ConflictStyle = style });

        _sample.Trees.Git.Git("branch", "start", $"{ids[0]}");
        Assert.Equal(MergeWithGit("-c", $"merge.conflictStyle={name}", "merge-tree", "--write-tree", "--merge-base=start", "my/side", "their/side"), merge.TreeId);
        Assert.Equal(["Content:a", "FileAndDirectory:c~their_side_0", "Content:f"], GetConflicts(merge));
        Assert.Contains("<<<<<<< my/side:f\n", Read(merge, "f"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(GitConflictResolution.Ours, "ours")]
    [InlineData(GitConflictResolution.Theirs, "theirs")]
    public void Conflicts_inside_files_can_be_solved_with_a_side(GitConflictResolution resolution, string name)
    {
        var ids = CreateCommits("a=1 2 3 4 5 6;b=b!1;c=l!1;d=1", "a=0 1 2 3 7 5 6;b=b!2;c=l!2;d=2", "a=1 2 3 8 5 6 9;b=b!3;c=l!3");

        var merge = Merge(ids[0], ids[1], ids[2], new() { ContentResolution = resolution });

        Assert.Equal(["ModifiedAndDeleted:d"], GetConflicts(merge));
        Assert.Equal(MergeWithGit("merge-tree", "--write-tree", $"-X{name}", $"--merge-base={ids[0]}", $"{ids[1]}", $"{ids[2]}"), merge.TreeId);
    }

    [Fact]
    public void Whitespace_can_be_ignored()
    {
        var ids = _sample.Create([Create("a\nb c\nd\n"), Create("a\nb   c\nd\n"), Create("a\nb e\nd\n")]);

        Assert.False(Merge(ids[0], ids[1], ids[2]).IsClean);
        var merge = Merge(ids[0], ids[1], ids[2], new() { Whitespace = GitWhitespaceOptions.IgnoreAmount });

        Assert.True(merge.IsClean);
        Assert.Equal(
            MergeWithGit("merge-tree", "--write-tree", "-Xignore-space-change", $"--merge-base={ids[0]}", $"{ids[1]}", $"{ids[2]}"), merge.TreeId);

        static TestCommit Create(string text) => new(new Dictionary<string, TestFile> { ["f"] = new("100644", Encoding.ASCII.GetBytes(text)) });
    }

    [Fact]
    public void Attributes_of_our_version_are_used()
    {
        const string Attributes = "*.bin -merge\n*.uni merge=union\n*.big conflict-marker-size=12\n*.txt merge=text\n*.set merge\n";
        var files = "a.bin=1 2;a.uni=1 2;a.big=1 2;a.txt=1 2;a.set=1 2;d/a.bin=1 2";
        List<Dictionary<string, TestFile>> commits = [Parse(files), Parse(files.Replace("1 2", "1 3")), Parse(files.Replace("1 2", "1 4"))];
        commits[1][".gitattributes"] = new TestFile("100644", Encoding.ASCII.GetBytes(Attributes));
        commits[1]["d/.gitattributes"] = new TestFile("100644", "*.bin merge=union\n"u8.ToArray());
        var ids = _sample.Create(commits.Select(c => new TestCommit(c)));

        var merge = Merge(ids[0], ids[1], ids[2]);

        Assert.Equal(["Content:a.big", "Binary:a.bin", "Content:a.set", "Content:a.txt"], GetConflicts(merge));
        Assert.Equal("line 1\nline 3\nline 4\n", Read(merge, "a.uni"));
        Assert.Equal(
            MergeWithGit($"--attr-source={ids[1]}", "merge-tree", "--write-tree", $"--merge-base={ids[0]}", $"{ids[1]}", $"{ids[2]}"), merge.TreeId);
        Assert.Equal(["Content:a.big", "Content:a.bin", "Content:a.set", "Content:a.txt", "Content:a.uni", "Content:d/a.bin"],
            GetConflicts(Merge(ids[0], ids[2], ids[1])));
    }

    [Fact]
    public void An_external_driver_is_an_error_unless_it_is_ignored()
    {
        List<Dictionary<string, TestFile>> commits = [Parse("a=1 2"), Parse("a=1 3;b=1"), Parse("a=1 4")];
        commits[1][".gitattributes"] = new TestFile("100644", "* merge=ours\n"u8.ToArray());
        var ids = _sample.Create([new TestCommit(commits[0]), new TestCommit(commits[1], 0), new TestCommit(commits[2], 0)]);
        var repository = _sample.Repository;
        var token = TestContext.Current.CancellationToken;
        var ignored = new GitTreeMergeOptions
        {
            RepositoryOptions = new() { ExternalDiffAndMergeDrivers = GitUnsupportedFeatureBehavior.Ignore },
        };

        var exception = Assert.Throws<GitFeatureNotSupportedException>(() => repository.MergeTrees(ids[1], ids[2], null, token));
        Assert.Equal(GitFeature.ExternalDiffOrMergeDriver, exception.Feature);
        Assert.Contains("'merge=ours' of 'a'", exception.Message, StringComparison.Ordinal);
        Assert.Throws<GitFeatureNotSupportedException>(() => repository.MergeTrees(ids[0], ids[1], ids[2], null, token));

        // The property does not examine the files.
        Assert.True(repository.IsMergeTreesSupported);
        Assert.Equal(["Content:a"], GetConflicts(repository.MergeTrees(ids[1], ids[2], ignored, token)));
        Assert.True(repository.MergeTrees(ids[1], ids[0], null, token).IsClean);
    }

    [Fact]
    public void Two_histories_without_common_ancestor_must_be_allowed()
    {
        var ids = CreateCommits("a=1;b=1", "a=1;b=2");
        var repository = _sample.Repository;
        var token = TestContext.Current.CancellationToken;

        Assert.Throws<GitException>(() => repository.MergeTrees(ids[0], ids[1], null, token));
        var merge = repository.MergeTrees(ids[0], ids[1], new() { AllowUnrelatedHistories = true, ConflictStyle = GitConflictStyle.Diff3 }, token);

        Assert.Equal(["Content:b"], GetConflicts(merge));
        Assert.Equal(
            MergeWithGit("-c", "merge.conflictStyle=diff3", "merge-tree", "--write-tree", "--allow-unrelated-histories", $"{ids[0]}", $"{ids[1]}"),
            merge.TreeId);
        Assert.Equal(merge.TreeId, repository.MergeTrees(null, ids[0], ids[1], new() { ConflictStyle = GitConflictStyle.Diff3 }, token).TreeId);
    }

    [Fact]
    public void The_result_has_exactly_the_new_objects()
    {
        var ids = CreateCommits("a/b/c=1 2 3 4;d/e=1;f=1", "a/b/c=0 1 2 3 4;d/e=1;f=1", "a/b/c=1 2 3 4 5;d/e=2;f=1");
        var before = _sample.Trees.Git.Git("count-objects", "-v");

        var merge = Merge(ids[0], ids[1], ids[2]);
        var trees = Merge(ids[0], GetTree(ids[1]), GetTree(ids[2]));

        Assert.Equal(before, _sample.Trees.Git.Git("count-objects", "-v"));
        Assert.Equal(merge.TreeId, trees.TreeId);

        // The file, its two directories and the root. The directory "d" is the one of the other side.
        Assert.Equal(4, merge.Tree.ObjectCount);
        Assert.False(merge.Tree.IsUnchanged);
        foreach (var source in merge.Tree.Objects)
        {
            var type = source.Type == GitObjectType.Tree ? "tree" : "blob";
            Assert.Equal($"{source.Id}", _sample.Trees.Git.GitWithInput(source.Memory!.Value.Span, "hash-object", "-w", "-t", type, "--stdin"));
        }

        _sample.Trees.Git.Git("fsck", "--strict", $"{merge.TreeId}");
        Assert.Equal(["a/b/c", "d/e", "f"], _sample.Trees.Git.Git("ls-tree", "-r", "--name-only", $"{merge.TreeId}").Split('\n'));
    }

    [Fact]
    public void Commits_are_applied_one_after_the_other_like_git_rebase()
    {
        // The second commit changes what the first one has created, and the third one leaves it alone.
        var ids = _sample.Create(
        [
            new TestCommit(Parse("d/a=1 2 3 4 5;b=1")),
            new TestCommit(Parse("d/a=0 1 2 3 4 5;b=1;e=1"), 0),
            new TestCommit(Parse("d/a=1 2 3 6 5;b=1"), 0),
            new TestCommit(Parse("d/a=1 2 3 6 5 7;b=1"), 2),
            new TestCommit(Parse("d/a=1 2 3 6 5 7;b=2"), 3),
        ]);
        var git = _sample.Trees.Git;
        var token = TestContext.Current.CancellationToken;

        var first = Merge(ids[0], ids[1], ids[2]);
        var second = _sample.Repository.MergeTrees(ids[2], first, ids[3], null, token);
        var third = _sample.Repository.MergeTrees(ids[3], second, ids[4], null, token);

        git.Git("checkout", "-q", "-B", "rebased", $"{ids[4]}");
        git.Git("rebase", "-q", "--onto", $"{ids[1]}", $"{ids[0]}");
        Assert.Equal(
            git.Git("rev-parse", "rebased~2^{tree}", "rebased~1^{tree}", "rebased^{tree}"),
            $"{first.TreeId}\n{second.TreeId}\n{third.TreeId}");
        Assert.Equal("line 0\nline 1\nline 2\nline 3\nline 6\nline 5\nline 7\n", Read(third, "d/a"));

        // The last result has all that the repository did not have: "d/a", "d" and the root.
        Assert.Equal(3, third.Tree.ObjectCount);
        Assert.Throws<ArgumentNullException>(() => _sample.Repository.MergeTrees(ids[2], null!, ids[3], null, token));
    }

    [Fact]
    public void A_merge_with_conflicts_cannot_be_merged_again()
    {
        var ids = CreateCommits("a=1", "a=2", "a=3");

        var merge = Merge(ids[0], ids[1], ids[2]);

        Assert.Throws<ArgumentException>(() => _sample.Repository.MergeTrees(ids[0], merge, ids[2], null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Versions_of_a_conflict_can_be_read_even_if_the_repository_does_not_have_them()
    {
        // The two merges cross, and their common ancestor is a conflict.
        var ids = _sample.Create(
        [
            new TestCommit(Parse("a=1")),
            new TestCommit(Parse("a=2"), 0),
            new TestCommit(Parse("a=3"), 0),
            new TestCommit(Parse("a=4"), 1, 2),
            new TestCommit(Parse("a=5"), 2, 1),
        ]);
        var token = TestContext.Current.CancellationToken;

        var merge = _sample.Repository.MergeTrees(ids[3], ids[4], null, token);

        var file = Assert.Single(merge.ConflictedFiles);
        Assert.Throws<GitObjectNotFoundException>(() => _sample.Repository.ReadBlob(file.Base!.Value.Id, token));
        Assert.StartsWith("<<<<<<<<< Temporary merge branch 1\n", ReadVersion(file.Base), StringComparison.Ordinal);
        Assert.Equal("line 4\n", ReadVersion(file.Ours));
        Assert.Equal("line 5\n", ReadVersion(file.Theirs));
        Assert.Throws<GitException>(() => merge.ReadFile(new GitPath("b"), token));
        Assert.Throws<GitException>(() => merge.ReadFile(default, token));

        string ReadVersion(GitFileVersion? version) => Encoding.UTF8.GetString(merge.ReadBlob(version!.Value.Id, token).Content.Span);
    }

    [Fact]
    public void Empty_trees_can_be_merged()
    {
        var ids = CreateCommits("a=1", "b=1");
        var empty = ObjectId.Parse("4b825dc642cb6eb9a060e54bf8d69288fbee4904");

        Assert.Equal(GetTree(ids[0]), Merge(empty, empty, ids[0]).TreeId);
        Assert.Equal(empty, Merge(ids[0], ids[0], empty).TreeId);
        Assert.Equal(["a", "b"], List(Merge(empty, ids[0], ids[1])).Select(f => f.Path));
    }

    [Fact]
    public void A_file_over_the_limit_of_git_is_binary()
    {
        // A file of zeros, which Git does not read and that takes little space once compressed.
        var git = _sample.Trees.Git;
        var path = Path.Join(git.Root, "large");
        using (var file = File.Create(path))
        {
            file.SetLength((512L << 20) + 1);
        }

        var large = ObjectId.Parse(git.Git("hash-object", "-w", "--no-filters", path));
        var ids = CreateCommits("a=1;b=1", "a=2;b=1", "a=3;b=1");
        var ours = CreateTree(large);

        var merge = Merge(ids[0], ours, ids[2]);

        Assert.Equal(["Binary:a"], GetConflicts(merge));
        Assert.Equal(ours, merge.TreeId);

        ObjectId CreateTree(ObjectId blob) => ObjectId.Parse(git.GitWithInput(
            Encoding.ASCII.GetBytes($"100644 blob {blob}\ta\n"), "mktree"));
    }

    [Fact]
    public void Nothing_to_merge_gives_the_same_tree()
    {
        var ids = _sample.Create([new TestCommit(Parse("a=1")), new TestCommit(Parse("a=1;b=1"), 0)]);
        var token = TestContext.Current.CancellationToken;

        var forward = _sample.Repository.MergeTrees(ids[0], ids[1], null, token);
        var backward = _sample.Repository.MergeTrees(ids[1], ids[0], null, token);
        var same = Merge(ids[0], ids[1], ids[1]);

        Assert.Equal(GetTree(ids[1]), forward.TreeId);
        Assert.Equal(0, forward.Tree.ObjectCount);
        Assert.Equal(forward.TreeId, backward.TreeId);
        Assert.True(backward.Tree.IsUnchanged);
        Assert.True(same.Tree.IsUnchanged);
    }

    [Theory]
    [InlineData("..")]
    [InlineData(".git")]
    [InlineData("a")]
    public void A_dangerous_directory_is_not_written(string name)
    {
        var git = _sample.Trees.Git;
        var blob = ObjectId.Parse(git.GitWithInput("x\n"u8, "hash-object", "-w", "--stdin"));
        var tree = (string content) => (byte[])[.. Encoding.ASCII.GetBytes($"100644 {content}\0"), .. Convert.FromHexString(blob.ToString())];
        var hostile = Write([.. tree("a"), .. tree(name)]);
        var ours = Write([.. tree("a"), .. tree(name), .. tree("b")]);
        var theirs = Write([.. tree("a"), .. tree(name), .. tree("c")]);

        Assert.Throws<GitInvalidDataException>(() => Merge(hostile, ours, theirs));

        ObjectId Write(byte[] content) => ObjectId.Parse(git.GitWithInput(content, "hash-object", "-w", "-t", "tree", "--stdin", "--literally"));
    }

    [Fact]
    public void Crossed_merges_are_limited()
    {
        var files = Parse("a=1");
        var commits = new List<TestCommit> { new(files), new(files, 0), new(files, 0) };
        while (commits.Count < 900)
        {
            var last = commits.Count - 1;
            commits.Add(new TestCommit(files, last - 1, last));
            commits.Add(new TestCommit(files, last, last - 1));
        }

        var ids = _sample.Create(commits);
        var token = TestContext.Current.CancellationToken;

        Assert.True(_sample.Repository.MergeTrees(ids[299], ids[300], null, token).IsClean);
        Assert.Throws<GitException>(() => _sample.Repository.MergeTrees(ids[^1], ids[^2], null, token));
    }

    [Fact]
    public void A_canceled_merge_stops()
    {
        var ids = CreateCommits("a=1", "a=2", "a=3");

        Assert.Throws<OperationCanceledException>(() => _sample.Repository.MergeTrees(ids[0], ids[1], ids[2], null, new CancellationToken(true)));
    }

    [Fact]
    public void Options_are_checked()
    {
        Assert.Throws<ArgumentException>(() => new GitTreeMergeOptions { OursLabel = "" });
        Assert.Throws<ArgumentException>(() => new GitTreeMergeOptions { TheirsLabel = "a\nb" });
        Assert.Throws<ArgumentException>(() => new GitTreeMergeOptions { BaseLabel = "a\0" });
        Assert.Throws<ArgumentOutOfRangeException>(() => new GitTreeMergeOptions { ConflictStyle = (GitConflictStyle)9 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new GitTreeMergeOptions { ContentResolution = GitConflictResolution.Union });
        Assert.Throws<ArgumentException>(() => new GitTreeMergeOptions { Whitespace = GitWhitespaceOptions.IgnoreBlankLines });
        Assert.Throws<ArgumentOutOfRangeException>(() => new GitTreeMergeOptions { MinimumSimilarity = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new GitTreeMergeOptions { MinimumSimilarity = 101 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new GitTreeMergeOptions { RenameLimit = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new GitTreeMergeOptions { DirectoryRenames = (GitDirectoryRenameBehavior)9 });
    }

    private GitTreeMerge Merge(ObjectId baseId, ObjectId oursId, ObjectId theirsId, GitTreeMergeOptions? options = null) =>
        _sample.Repository.MergeTrees(baseId, oursId, theirsId, options, TestContext.Current.CancellationToken);

    private ObjectId GetTree(ObjectId commitId) => _sample.Repository.ReadCommit(commitId, TestContext.Current.CancellationToken).TreeId;

    /// <summary>Merges with Git, whatever the exit code.</summary>
    private ObjectId MergeWithGit(params string[] arguments) => ObjectId.Parse(_sample.Trees.Git.TryRun(arguments).Output.Split('\n')[0]);

    private IEnumerable<(string Path, GitTreeEntry Entry)> List(GitTreeMerge merge) => MergeSample.ListFiles(_sample.Repository, merge);

    private static string Read(GitTreeMerge merge, string path) =>
        Encoding.UTF8.GetString(merge.ReadFile(new GitPath(path), TestContext.Current.CancellationToken).Content.Span);

    private static IEnumerable<string> GetConflicts(GitTreeMerge merge) => merge.Conflicts.Select(c => $"{c.Kind}:{c.Path}");

    private ObjectId[] CreateCommits(params string[] trees) => _sample.Create([.. trees.Select(t => new TestCommit(Parse(t)))]);

    internal static Dictionary<string, TestFile> Parse(string files) => files.Split(';', StringSplitOptions.RemoveEmptyEntries)
        .Select(f => f.Split('=')).ToDictionary(f => f[0], f => CreateFile(f[1]));

    private static TestFile CreateFile(string text)
    {
        var (type, lines) = text.Split('!') is [var first, var second] ? (first, second) : ("", text);
        var content = string.Concat(lines.Split(' ').Select(l => $"line {l}\n"));
        return type switch
        {
            "l" => new TestFile("120000", Encoding.ASCII.GetBytes(lines)),
            "s" => new TestFile("160000", Encoding.ASCII.GetBytes(new string(lines[0], 40))),
            "x" => new TestFile("100755", Encoding.ASCII.GetBytes(content)),
            "b" => new TestFile("100644", Encoding.ASCII.GetBytes(content + "\0")),
            _ => new TestFile("100644", Encoding.ASCII.GetBytes(content)),
        };
    }

    public void Dispose() => _sample.Dispose();
}
