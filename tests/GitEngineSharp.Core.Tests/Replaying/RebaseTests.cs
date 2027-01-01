using System.Text;
using GitEngineSharp.Core.Tests.Diff;
using GitEngineSharp.Core.Tests.Merging;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.Replaying;

/// <summary>Rebases that Git also does, in a working tree. The IDs of the commits must be the same.</summary>
public sealed class RebaseTests : IDisposable
{
    private static readonly GitIdentity Committer = CommitReplayTests.CreateIdentity("Committer", "committer@example.com");
    private static readonly GitRebaseOptions Options = new() { Committer = Committer };

    private readonly MergeSample _sample = new();

    public RebaseTests() => Git.Git("config", "core.abbrev", "7");

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private TestRepository Git => _sample.Trees.Git;

    private GitRepository Repository => _sample.Repository;

    [Fact]
    public void Default_plan_is_the_list_of_git()
    {
        var ids = _sample.Create([
            new(Files("a=1 2 3 4 5 6 7 8 9")),
            new(Files("a=0 1 2 3 4 5 6 7 8 9"), 0), // 1: main
            new(Files("a=0 1 2 3 4 5 6 7 8 X"), 1), // 2: main, the same change as 5
            new(Files("a=0 1 2 3 4 5 6 7 8 X;b=1"), 2), // 3: main
            new(Files("a=1 2 3 4 5 6 7 8 9;c=1"), 0), // 4: topic
            new(Files("a=1 2 3 4 5 6 7 8 X;c=1"), 4),
            new(Files("a=1 2 3 4 5 6 7 8 X;c=1;d=1"), 5),
            new(Files("a=1 2 3 4 5 6 7 8 9;c=1;e=1"), 4),
            new(Files("a=1 2 3 4 5 6 7 8 X;c=1;d=1;e=1"), 6, 7), // 8: a merge
            new(Files("a=1 2 3 4 5 6 7 8 X;c=1;d=1;e=1"), 8), // 9: no change
            new(Files("a=1 2 3 4 5 6 7 8 X;b=1;c=1;d=1;e=1"), 9), // 10: the same change as 3
            new(Files("a=1 2 3 4 5 6 7 8 X;b=1;c=2;d=1;e=1"), 10)]);

        var plan = Repository.PlanRebase(ids[11], ids[3], cancellationToken: Cancellation);
        var rebase = Repository.Rebase(plan, Options, Cancellation);

        Assert.Equal([ids[8]], plan.MergeIds);
        Assert.Equal([ids[5], ids[10]], plan.AppliedIds);
        Assert.Equal(5, rebase.Commits.Count);
        AssertSame(ids[11], rebase, "rebase", $"{ids[3]}");

        // Another target than the branch with which commits are compared.
        plan = Repository.PlanRebase(ids[10], ids[4], ids[1], cancellationToken: Cancellation);
        AssertSame(ids[10], Repository.Rebase(plan, Options, Cancellation), "rebase", "--onto", $"{ids[1]}", $"{ids[4]}");

        // The last commits only.
        plan = Repository.PlanRebase(ids[11], ids[9], ids[3], cancellationToken: Cancellation);
        rebase = Repository.Rebase(plan, Options, Cancellation);
        Assert.Equal([ids[10]], rebase.EmptiedIds);
        Assert.Empty(plan.AppliedIds);
    }

    [Fact]
    public void Renames_of_other_files_are_not_the_same_changes()
    {
        var ids = _sample.Create([new(Files("a=1;b=1;x=1")), new(Files("a=1;c=1;x=1"), 0), new(Files("b=1;c=1;x=1"), 0), new(Files("b=1;c=1;x=2"), 2)]);

        var plan = Repository.PlanRebase(ids[3], ids[1], cancellationToken: Cancellation);

        Assert.Empty(plan.AppliedIds);
        Assert.Equal([ids[2], ids[3]], plan.Steps.Select(s => s.CommitId));
    }

    [Fact]
    public void Commits_that_change_nothing_are_never_already_applied()
    {
        var ids = _sample.Create([new(Files("a=1")), new(Files("a=1"), 0), new(Files("a=1;b=1"), 1), new(Files("a=1"), 0), new(Files("a=1;c=1"), 3)]);

        var plan = Repository.PlanRebase(ids[4], ids[2], cancellationToken: Cancellation);

        Assert.Empty(plan.AppliedIds);
        AssertSame(ids[4], Repository.Rebase(plan, Options, Cancellation), "rebase", $"{ids[2]}");
    }

    [Theory]
    [InlineData("", null, true)]
    [InlineData("a -diff", null, false)]
    [InlineData("a binary", null, false)]
    [InlineData("a diff", null, true)]
    [InlineData("a diff=x", null, true)]
    [InlineData("a diff=x", "true", false)]
    [InlineData("a diff=x", "auto", true)]
    public void Whitespace_counts_in_binary_files_only(string attributes, string? isBinary, bool isApplied)
    {
        if (isBinary is not null)
        {
            Git.Git("config", "diff.x.binary", isBinary);
        }

        var ids = _sample.Create([Create("1\n", "1"), Create("2\n", "1", 0), Create("2\t\n", "1", 0), Create("2\t\n", "2", 2)]);
        using var repository = CommitReplayTests.Open(Git);

        var plan = repository.PlanRebase(ids[3], ids[1], cancellationToken: Cancellation);

        Assert.Equal(isApplied ? [ids[2]] : [], plan.AppliedIds);
        Git.Git("reset", "-q", "--hard", $"{ids[3]}");
        Assert.Equal(isApplied, RunAll(Git, "rebase", $"{ids[1]}").Contains("skipped previously applied commit", StringComparison.Ordinal));

        TestCommit Create(string content, string other, params int[] parents) =>
            new(new Dictionary<string, TestFile> { ["a"] = content, ["b"] = other, [".gitattributes"] = attributes + "\n" }, parents);
    }

    [Fact]
    public void Commits_that_already_have_the_right_parent_are_kept()
    {
        var ids = _sample.Create([new(Files("a=1")), new(Files("a=2"), 0), new(Files("a=2;b=1"), 1), new(Files("a=2;b=1;c=1"), 2)]);

        var plan = Repository.PlanRebase(ids[3], ids[0], cancellationToken: Cancellation);
        var same = Repository.Rebase(plan, Options, Cancellation);
        Assert.Equal(ids[3], same.TipId);
        Assert.Empty(same.Commits);

        // Only what follows a change is created again.
        var changed = Repository.Rebase(plan with { Steps = [plan.Steps[0], plan.Steps[2]] }, Options, Cancellation);
        Assert.Equal(ids[1], Assert.Single(changed.Commits).ParentIds[0]);
        AssertSame(ids[3], changed, "rebase", "--onto", $"{ids[1]}", $"{ids[2]}");

        // Nothing to do gives the target.
        Assert.Equal(ids[3], Repository.Rebase(Repository.PlanRebase(ids[1], ids[3], cancellationToken: Cancellation), Options, Cancellation).TipId);
    }

    [Fact]
    public void Unrelated_histories_are_rebased_from_their_first_commit()
    {
        var ids = _sample.Create([new(Files("a=1")), new(Files("a=1;c=1"), 0), new(Files("b=1")), new(Files("b=2"), 2)]);

        var rebase = Repository.Rebase(Repository.PlanRebase(ids[3], ids[1], cancellationToken: Cancellation), Options, Cancellation);

        Assert.Equal(2, rebase.Commits.Count);
        AssertSame(ids[3], rebase, "rebase", $"{ids[1]}");
        Assert.Throws<GitException>(() => Repository.Squash(ids[3], ids[1], new GitReplayOptions { Committer = Committer, Message = "m" }, Cancellation));
    }

    [Theory]
    [InlineData("pick 0;squash 1;squash 2")]
    [InlineData("pick 0;fixup 1;fixup 2")]
    [InlineData("pick 1;fixup 0;squash 3")]
    [InlineData("pick 1;squash 0;fixup 3;pick 2")]
    [InlineData("pick 2;squash 4;pick 3;squash 5;squash 6")]
    [InlineData("pick 6;fixup 5;pick 0")]
    [InlineData("pick 3;pick 1;pick 0")]
    [InlineData("reword 0")]
    [InlineData("reword 1;pick 3;reword 0")]
    [InlineData("pick 0;squash 7;squash 1")]
    public void Changed_plan_gives_the_commits_of_git(string text)
    {
        string[] messages =
        [
            "  A title  \n\n\n# comment\nbody  \n\n\n", "B\n\n# x\n\nbb\n\n", "fixup! B\n", "No line feed", "squash! B\nmore\n\nbody\n", "amend! \u00C3\u00A9\n\n\u00E9\n", "",
            "already there\n",
        ];
        var commits = new List<TestCommit> { new(Files("a=1")), new(Files("a=1;f7=1;m=1"), 0) };
        var files = "a=1";
        for (var i = 0; i < messages.Length; i++)
        {
            files += i == 6 ? "" : $";f{i}=1";
            commits.Add(new TestCommit(Files(files), i == 0 ? 0 : i + 1));
        }

        var trees = _sample.Create(commits);
        var ids = new List<ObjectId>();
        foreach (var message in messages)
        {
            var tree = Repository.ReadCommit(trees[ids.Count + 2], Cancellation).TreeId;
            var parent = ids.Count == 0 ? trees[0] : ids[^1];
            var content = $"tree {tree}\nparent {parent}\nauthor N{ids.Count} <n@x> 150000000{ids.Count} -0330\ncommitter C <c@x> 1600000000 +0000\n\n{message}";
            ids.Add(ObjectId.Parse(Git.GitWithInput(Encoding.Latin1.GetBytes(content), "hash-object", "-t", "commit", "-w", "--stdin")));
        }

        // Once on another branch, and once where the first commit already is.
        foreach (var onto in new[] { trees[1], trees[0] })
        {
            const string Message = "New  \n\n\ntext\n";
            var steps = text.Split(';').Select(s => s.Split(' ')).Select(p => (Action: p[0], Id: ids[p[1][0] - '0'])).ToList();
            var plan = new GitRebasePlan(onto, [.. steps.Select(s => new GitRebaseStep(s.Id, ParseAction(s.Action)) { Message = s.Action == "reword" ? Message : null })]);
            var file = Path.Join(Git.Root, "message").Replace('\\', '/');
            File.WriteAllText(file, Message);

            var rebase = Repository.Rebase(plan, Options, Cancellation);

            Assert.True(rebase.IsComplete);
            var editor = text.Contains("reword", StringComparison.Ordinal) ? $"cp '{file}'" : "true";
            AssertSame(ids[^1], rebase, ["-c", $"core.editor={editor}", .. WritePlan(steps), "rebase", "-i", "--empty=drop", $"{onto}"]);
        }
    }

    [Fact]
    public void Given_message_replaces_that_of_combined_commits()
    {
        var ids = _sample.Create([new(Files("a=1")), new(Files("a=1;b=1"), 0), new(Files("a=1;b=1;c=1"), 1), new(Files("a=1;b=1;c=1;d=1"), 2)]);
        var plan = new GitRebasePlan(ids[0], [new(ids[1]), new(ids[2], GitRebaseAction.Fixup) { Message = "# Title \u00E9 " }, new(ids[3], GitRebaseAction.Fixup)]);

        Assert.Equal("# Title \u00E9\n", Assert.Single(Repository.Rebase(plan, Options, Cancellation).Commits).Message);
    }

    [Fact]
    public void Conflict_stops_the_rebase_until_it_is_solved()
    {
        var ids = _sample.Create([
            new(Files("a=1;d/x=1")), new(Files("a=2;d/x=1"), 0), new(Files("a=1;b=1;d/x=1"), 0), new(Files("a=3;b=1;d/x=1;d/y=1"), 2), new(Files("a=3;b=1;c=1;d/x=1;d/y=1"), 3)]);

        var stopped = Repository.Rebase(Repository.PlanRebase(ids[4], ids[1], cancellationToken: Cancellation), Options, Cancellation);

        Assert.False(stopped.IsComplete);
        Assert.Equal(ids[3], stopped.StoppedStep!.CommitId);
        Assert.Equal("a", Assert.Single(stopped.Merge!.ConflictedFiles).Path.ToString());
        Assert.Equal(stopped.TipId, Assert.Single(stopped.Commits).Id);

        var builder = GitTreeBuilder.FromMerge(stopped.Merge);
        builder.SetFile("a", "solved\n"u8.ToArray());
        var solved = stopped.Continue(builder.Build(), Cancellation);

        Git.Git("checkout", "-q", "--detach", $"{ids[4]}");
        Git.TryRun("rebase", $"{ids[1]}");
        File.WriteAllText(Path.Join(Git.Path, "a"), "solved\n");
        Git.Git("add", "a");
        Git.Git("-c", "core.editor=true", "rebase", "--continue");
        AssertSameLog(solved);
        Assert.Equal(3, solved.Commits.Count);
        Assert.Throws<InvalidOperationException>(() => solved.Continue(builder.Build(), Cancellation));

        // The first result has not changed. With our version, the commit no longer changes anything.
        builder = GitTreeBuilder.FromMerge(stopped.Merge);
        builder.SetFile("a", "2\n"u8.ToArray());
        builder.Remove("d/y");
        Assert.Equal([ids[3]], stopped.Continue(builder.Build(), Cancellation).EmptiedIds);
        Assert.Single(stopped.Commits);
    }

    [Theory]
    [InlineData("default")]
    [InlineData("whitespace")]
    [InlineData("verbatim")]
    public void Message_is_cleaned_after_a_conflict_like_git(string cleanup)
    {
        Git.Git("config", "commit.cleanup", cleanup);

        // Git adds help for the editor, and recent versions the list of conflicts: they would stay in the message.
        Git.Git("config", "commit.status", "false");
        var ids = _sample.Create([new(Files("a=1")), new(Files("a=2"), 0), new(Files("a=3"), 0), new(Files("a=3;b=1"), 2)]);
        var tree = Repository.ReadCommit(ids[2], Cancellation).TreeId;
        var commit = ObjectId.Parse(Git.GitWithInput(
            Encoding.ASCII.GetBytes($"tree {tree}\nparent {ids[0]}\nauthor A <a@x> 1500000000 +0000\ncommitter A <a@x> 1500000000 +0000\n\nTitle  \n\n\n# c\ntext"),
            "hash-object", "-t", "commit", "-w", "--stdin"));
        using var repository = CommitReplayTests.Open(Git);
        (string, ObjectId)[] steps = [("pick", commit), ("fixup", ids[3])];

        var stopped = repository.Rebase(new(ids[1], [new(commit), new(ids[3], GitRebaseAction.Fixup)]), Options, Cancellation);

        Git.Git("checkout", "-q", "--detach", $"{ids[3]}");
        Git.TryRun([.. WritePlan(steps), "rebase", "-i", $"{ids[1]}"]);
        Git.Git("add", "a");
        Git.Git("-c", "core.editor=sed -i.old '/^# Conflicts:/,$d'", "rebase", "--continue");
        AssertSameLog(stopped.Continue(stopped.Merge!.Tree, Cancellation));
    }

    [Fact]
    public void Squash_gives_a_single_commit()
    {
        var ids = _sample.Create([
            new(Files("a=1")), new(Files("a=1;m=1"), 0), new(Files("a=2"), 0), new(Files("a=2;m=1"), 2, 1), new(Files("a=2;b=1;m=1"), 3), new(Files("a=1;m=2"), 1), new(Files("a=3"), 0)]);
        var options = new GitReplayOptions { Committer = Committer, Author = CommitReplayTests.CreateIdentity("Author", "author@example.com"), Message = "Title  \n\n\ntext" };

        var squash = Repository.Squash(ids[4], ids[5], options, Cancellation);

        Git.Git("checkout", "-q", "--detach", $"{ids[5]}");
        Git.Git("merge", "-q", "--squash", $"{ids[4]}");
        Git.Git("commit", "-q", "-m", "Title  \n\n\ntext");
        Assert.Equal(Git.Git("rev-parse", "HEAD"), $"{squash.Commit!.Id}");
        Assert.Equal(GitReplayStatus.Conflicts, Repository.Squash(ids[4], ids[6], options, Cancellation).Status);
        Assert.Equal(GitReplayStatus.Unchanged, Repository.Squash(ids[1], ids[5], options, Cancellation).Status);
        Assert.Throws<ArgumentException>(() => Repository.Squash(ids[4], ids[5], options with { Message = null }, Cancellation));
        Assert.Throws<ArgumentException>(() => Repository.Squash(ids[4], ids[5], options with { Mainline = 1 }, Cancellation));
        Assert.Throws<ArgumentException>(() => Repository.Squash(ids[4], ids[5], options with { RecordsOrigin = true }, Cancellation));
    }

    [Fact]
    public void Invalid_plans_and_limits_are_errors()
    {
        var ids = _sample.Create([new(Files("a=1")), new(Files("a=2"), 0), new(Files("a=1;b=1"), 0), new(Files("a=2;b=1"), 1, 2), new(Files("a=2;b=2"), 3)]);

        Assert.Throws<ArgumentException>(() => Repository.Rebase(new(ids[0], [new(ids[1], GitRebaseAction.Squash)]), Options, Cancellation));
        Assert.Throws<ArgumentException>(() => Repository.Rebase(new(ids[0], [new(ids[1], (GitRebaseAction)9)]), Options, Cancellation));
        Assert.Contains("is a merge", Assert.Throws<GitException>(() => Repository.Rebase(new(ids[0], [new(ids[3])]), Options, Cancellation)).Message, StringComparison.Ordinal);
        Assert.Throws<GitException>(() => Repository.Rebase(new(ids[0], [new(ids[1])]), cancellationToken: Cancellation));
        Assert.Throws<GitException>(() => Repository.Rebase(new(ids[0], [new(ids[1]), new(ids[2])]), Options with { MaxCommits = 1 }, Cancellation));
        Assert.Throws<GitException>(() => Repository.PlanRebase(ids[4], ids[0], options: new() { MaxCommits = 3 }, cancellationToken: Cancellation));
        Assert.Throws<GitException>(() => Repository.PlanRebase(ids[2], ids[1], options: new() { MaxComparedCommits = 0 }, cancellationToken: Cancellation));
        Assert.Throws<ArgumentOutOfRangeException>(() => new GitRebaseOptions { MaxCommits = -1 });
        Assert.Throws<OperationCanceledException>(() => Repository.PlanRebase(ids[4], ids[0], cancellationToken: new CancellationToken(canceled: true)));
        Assert.Throws<OperationCanceledException>(() => Repository.Rebase(new(ids[0], [new(ids[2])]), Options, new CancellationToken(canceled: true)));

        File.WriteAllText(Path.Join(Git.Path, ".git", "shallow"), $"{ids[1]}\n");
        using var truncated = CommitReplayTests.Open(Git);
        Assert.Throws<GitTruncatedHistoryException>(() => truncated.Rebase(new(ids[2], [new(ids[1])]), Options, Cancellation));
    }

    [Theory]
    [InlineData("rebase.rebaseMerges", "true", false)]
    [InlineData("rebase.rebaseMerges", "rebase-cousins", false)]
    [InlineData("rebase.rebaseMerges", "false", true)]
    [InlineData("rebase.backend", "apply", false)]
    [InlineData("rebase.backend", "merge", true)]
    [InlineData("rebase.autoSquash", "true", true)]
    public void Settings_that_give_other_commits_are_announced_then_refused(string key, string value, bool isSupported)
    {
        var ids = _sample.Create([new(Files("a=1")), new(Files("a=2"), 0), new(Files("a=1;b=1"), 0)]);
        Git.Git("config", key, value);
        using var repository = CommitReplayTests.Open(Git);

        Assert.Equal(isSupported, repository.IsRebaseSupported);
        Assert.True(repository.IsSquashSupported);
        if (isSupported)
        {
            AssertSame(ids[2], repository.Rebase(repository.PlanRebase(ids[2], ids[1], cancellationToken: Cancellation), Options, Cancellation), "rebase", $"{ids[1]}");
            return;
        }

        Assert.Equal(GitFeature.CommitSetting, Assert.Throws<GitFeatureNotSupportedException>(() => repository.PlanRebase(ids[2], ids[1], cancellationToken: Cancellation)).Feature);
        Assert.Throws<GitFeatureNotSupportedException>(() => repository.Rebase(new(ids[1], []), Options, Cancellation));
    }

    [Theory]
    [InlineData(1, GitHashAlgorithm.Sha1, false)]
    [InlineData(2, GitHashAlgorithm.Sha256, false)]
    [InlineData(3, GitHashAlgorithm.Sha1, true)]
    public void Random_branches_are_rebased_like_git(int seed, GitHashAlgorithm algorithm, bool changesPlan)
    {
        // The random names and types of files need a file system that accepts all of them.
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var sample = new MergeSample(algorithm);
        var git = sample.Trees.Git;
        git.Git("config", "core.abbrev", "7");
        git.Git("config", "merge.directoryRenames", "false");
        var trees = new RandomTrees(seed) { SpecialFiles = 0 };
        var random = new Random(seed);
        var (conflicts, completed) = (0, 0);
        for (var round = 0; round < 12; round++)
        {
            var start = trees.Create();
            var commits = new List<TestCommit> { new(start) };
            var main = start;
            for (var i = 0; i < 2; i++)
            {
                main = trees.Change(main, maxChanges: 1);
                commits.Add(new TestCommit(main, i));
            }

            // Some commits change nothing, or come from a small merged branch.
            var topic = start;
            for (var i = 0; i < 4; i++)
            {
                var parent = i == 0 ? 0 : commits.Count - 1;
                topic = random.Next(5) == 0 ? topic : trees.Change(topic, maxChanges: 1);
                commits.Add(new TestCommit(topic, parent));
                if (random.Next(4) == 0)
                {
                    commits.Add(new TestCommit(trees.Change(start, maxChanges: 1), 0));
                    commits.Add(new TestCommit(topic, commits.Count - 2, commits.Count - 1));
                }
            }

            var ids = sample.Create(commits);
            using var repository = CommitReplayTests.Open(git);
            var plan = repository.PlanRebase(ids[^1], ids[2], cancellationToken: Cancellation);
            string[] arguments = ["rebase", $"{ids[2]}"];
            if (changesPlan)
            {
                string[] actions = ["pick", "squash", "fixup"];
                var steps = plan.Steps.OrderBy(_ => random.Next()).Select((s, i) => (Action: i == 0 ? "pick" : actions[random.Next(3)], Id: s.CommitId)).ToList();
                plan = plan with { Steps = [.. steps.Select(s => new GitRebaseStep(s.Id, ParseAction(s.Action)))] };
                arguments = ["-c", "core.editor=true", .. WritePlan(git, steps), "rebase", "-i", "--empty=drop", $"{ids[2]}"];
            }

            var rebase = repository.Rebase(plan, Options, Cancellation);
            git.Git("checkout", "-q", "-f", "--detach", $"{ids[^1]}");
            git.Git("clean", "-q", "-ffdx");
            var output = RunAll(git, arguments);
            var isSame = true;
            while (!rebase.IsComplete)
            {
                conflicts++;
                if (!Directory.Exists(Path.Join(git.Path, ".git", "rebase-merge"))
                    || (rebase.Merge!.Conflicts.Any(c => c.Kind == GitTreeConflictKind.RenamedToSamePath) && git.Git("rev-parse", "AUTO_MERGE") != $"{rebase.Merge.TreeId}"))
                {
                    // Git can commit the conflict markers as if there were no conflict.
                    Assert.Contains(rebase.Merge!.Conflicts, c => c.Kind == GitTreeConflictKind.RenamedToSamePath);
                    isSame = false;
                    break;
                }

                // The markers are kept as if they were the solution.
                Assert.Equal(git.Git("rev-parse", "AUTO_MERGE"), $"{rebase.Merge!.TreeId}");
                git.Git("read-tree", "--reset", "-u", $"{rebase.Merge.TreeId}");
                output += RunAll(git, "-c", "core.editor=true", "rebase", "--continue");
                rebase = rebase.Continue(rebase.Merge.Tree, Cancellation);
            }

            // When a commit of a changed plan becomes empty, Git combines the next one with the commit before it, or leaves its comments in the message.
            var log = git.Git("log", "--format=raw");
            if (isSame && !(changesPlan && (output.Contains("dropping ", StringComparison.Ordinal) || log.Contains("# This is a combination", StringComparison.Ordinal))))
            {
                Assert.Equal(log, Describe(git, rebase));
                completed++;
            }

            git.TryRun("rebase", "--abort");
        }

        Assert.InRange(conflicts, 1, int.MaxValue);
        Assert.InRange(completed, 6, int.MaxValue);
    }

    public void Dispose() => _sample.Dispose();

    /// <summary>Runs a command that can fail, and also gives its error output.</summary>
    private static string RunAll(TestRepository git, params string[] arguments) =>
        git.TryRun(["-c", "alias.run=!f() { git \"$@\" 2>&1; }; f", "run", .. arguments]).Output;

    /// <summary>Gives the new commits to Git, which then lists them.</summary>
    private static string Describe(TestRepository git, GitRebase rebase)
    {
        foreach (var value in rebase.Objects)
        {
            git.GitWithInput(value.Memory!.Value.ToArray(), "hash-object", "-t", value.Type.ToString().ToLowerInvariant(), "-w", "--stdin", "--literally");
        }

        return git.Git("log", "--format=raw", $"{rebase.TipId}");
    }

    private static GitRebaseAction ParseAction(string name) => name switch
    {
        "squash" => GitRebaseAction.Squash,
        "fixup" => GitRebaseAction.Fixup,
        _ => GitRebaseAction.Pick,
    };

    private static string[] WritePlan(TestRepository git, IEnumerable<(string Action, ObjectId Id)> steps)
    {
        var file = Path.Join(git.Root, "plan").Replace('\\', '/');
        File.WriteAllText(file, string.Concat(steps.Select(s => $"{s.Action} {s.Id}\n")));
        return ["-c", $"sequence.editor=cp '{file}'"];
    }

    private static Dictionary<string, TestFile> Files(string text) => CommitReplayTests.Files(text);

    private string[] WritePlan(IEnumerable<(string Action, ObjectId Id)> steps) => WritePlan(Git, steps);

    private void AssertSame(ObjectId branch, GitRebase rebase, params string[] arguments)
    {
        Assert.True(rebase.IsComplete);
        Git.Git("checkout", "-q", "-f", "--detach", $"{branch}");
        Git.Git(arguments);
        AssertSameLog(rebase);
    }

    private void AssertSameLog(GitRebase rebase)
    {
        var log = Git.Git("log", "--format=raw");
        Describe(Git, rebase);
        Assert.Equal(log, Git.Git("log", "--format=raw", $"{rebase.TipId}"));
    }
}
