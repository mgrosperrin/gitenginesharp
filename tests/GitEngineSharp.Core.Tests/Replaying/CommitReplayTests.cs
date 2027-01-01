using System.Globalization;
using System.Text;
using GitEngineSharp.Core.Tests.Diff;
using GitEngineSharp.Core.Tests.Merging;
using GitEngineSharp.Replaying;
using GitEngineSharp.Repositories;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.Replaying;

/// <summary>Cherry-picks and reverts that Git also does, in a working tree. The IDs of the commits must be the same.</summary>
public sealed class CommitReplayTests : IDisposable
{
    private const string Author = "author A U Thor <a@x> 1500000000 -0330";

    private static readonly GitIdentity Writer = CreateIdentity("Author", "author@example.com");

    private static readonly GitReplayOptions Options = new() { Author = null, Committer = CreateIdentity("Committer", "committer@example.com") };

    private readonly MergeSample _sample = new();

    public CommitReplayTests() => Git.Git("config", "core.abbrev", "7");

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private TestRepository Git => _sample.Trees.Git;

    private GitRepository Repository => _sample.Repository;

    // Each character is a byte.
    [Theory]
    [InlineData("Title\n")]
    [InlineData("Title without an end")]
    [InlineData("\n \n\n  Title  \n\n\n\nText  \n# not a comment\n\n\n")]
    [InlineData("Two lines\nof title\n\nText\r\n")]
    [InlineData("Revert \"Title\"\n\nThis reverts commit 1234.\n")]
    [InlineData("Revert \"Revert \"Title\"\"\n")]
    [InlineData("Reapply \"Title\"\n")]
    [InlineData("Revert \"Title without an end")]
    [InlineData("Title\n\nSigned-off-by: A <a@x>\n")]
    [InlineData("Title\n\nText: a\n\nFixes: 12\nSee-also : b\n  next\n\n")]
    [InlineData("Title\n\nFixes: 12\nhttps://example.com\n")]
    [InlineData("Title\n\nhttps: 1\nhttps://example.com\nc\nd\n(cherry picked from commit 12)\n")]
    [InlineData("Title\n\na\nb\nc\nd\nSigned-off-by: A <a@x>\n")]
    [InlineData("Title\n\na\nb\nc\nSigned-off-by: A <a@x>\n")]
    [InlineData("Title\n\n  a\nFixes: 12\n")]
    [InlineData("Title\n\nFixes: 12\n# comment\n\nConflicts:\n\ta\n")]
    [InlineData("Title: a\nFixes: 12\n")]
    [InlineData("\u00C3\u00A9t\u00C3\u00A9\n")]
    [InlineData("\u00E9t\u00C3\u00A9 \u00ED\u00A0\u0080 \u00EF\u00BF\u00BE \u00EF\u00B7\u0090 \u00C3\n")]
    [InlineData("\u00E9t\u00E9\n", "encoding ISO-8859-1\n")]
    [InlineData("\u00A4\n", "encoding ISO-8859-15\ngpgsig -----BEGIN PGP SIGNATURE-----\n \n a\n -----END PGP SIGNATURE-----\nother b\n")]
    [InlineData("Title\n", "", "author \u00C9 <a@x> 1500000000 +0000")]
    [InlineData("Title\n", "encoding ISO-8859-1\n", "author \u00C9 <a@x> 1500000000 +0000")]
    [InlineData("Title\n", "", "author  A  <a b> 12 +9")]
    public void Message_and_author_are_those_of_git(string message, string headers = "", string author = Author)
    {
        // Later versions no longer take a URL for a name and its value. This changes an empty line.
        if (message.Contains("://", StringComparison.Ordinal) && Git.Version >= new Version(2, 56))
        {
            return;
        }

        var ids = _sample.Create([new(Files("a=1 2 3")), new(Files("a=1 2 3 4"), 0), new(Files("a=1 2 3 4;b=1"), 1), new(Files("a=1 2 3;b=1"), 0)]);
        var commit = CreateCommit(ids[1], [ids[0]], message, headers, author);

        AssertSame(["cherry-pick", $"{commit}"], ids[3], Repository.CherryPick(commit, ids[3], Options, Cancellation));
        AssertSame(["cherry-pick", "-x", $"{commit}"], ids[3], Repository.CherryPick(commit, ids[3], Options with { RecordsOrigin = true }, Cancellation));
        AssertSame(["revert", "--no-edit", $"{commit}"], ids[2], Repository.Revert(commit, ids[2], Options with { Author = Writer }, Cancellation));
    }

    [Theory]
    [InlineData("whitespace")]
    [InlineData("strip")]
    [InlineData("verbatim")]
    public void Configured_cleanup_is_applied(string mode)
    {
        Git.Git("config", "commit.cleanup", mode);
        Git.Git("config", "user.name", "\u00C9");
        Git.Git("config", "user.email", "e@x");
        var ids = _sample.Create([new(Files("a=1")), new(Files("a=1;b=2"), 0), new(Files("a=2"), 0)]);
        var commit = CreateCommit(ids[1], [ids[0]], "\nTitle  \n\n\n# text\n\n");
        using var repository = Open(Git);

        AssertSame(["cherry-pick", $"{commit}"], ids[2], repository.CherryPick(commit, ids[2], Options, Cancellation));
        AssertSame(["cherry-pick", "-x", $"{commit}"], ids[2], repository.CherryPick(commit, ids[2], Options with { RecordsOrigin = true }, Cancellation));
        AssertSame(["revert", "--no-edit", $"{commit}"], commit, repository.Revert(commit, commit, Options with { Author = Writer }, Cancellation));
    }

    [Fact]
    public void Committer_comes_from_the_configuration()
    {
        Git.Git("config", "committer.name", "\u00C9");
        Git.Git("config", "committer.email", "e@x");
        Git.Git("config", "author.name", "W");
        Git.Git("config", "author.email", "w@x");
        var ids = _sample.Create([new(Files("a=1")), new(Files("a=1;b=2"), 0)]);
        using var repository = Open(Git);

        var replay = repository.Revert(ids[1], ids[1], cancellationToken: Cancellation);

        Assert.Equal(("W", "\u00C9"), (replay.Commit!.Author.Name, replay.Commit.Committer.Name));
        Assert.InRange(replay.Commit.Committer.When, DateTimeOffset.Now.AddMinutes(-5), DateTimeOffset.Now.AddMinutes(5));
    }

    [Fact]
    public void Merge_needs_a_parent()
    {
        var ids = _sample.Create([
            new(Files("a=1")), new(Files("a=1;b=1"), 0), new(Files("a=1;c=1"), 0), new(Files("a=1;b=1;c=1"), 1, 2), new(Files("a=1;d=1"), 0)]);

        for (var parent = 1; parent <= 2; parent++)
        {
            var options = Options with { Mainline = parent };
            AssertSame(["cherry-pick", "-m", $"{parent}", $"{ids[3]}"], ids[4], Repository.CherryPick(ids[3], ids[4], options, Cancellation));
            AssertSame(["revert", "--no-edit", "-m", $"{parent}", $"{ids[3]}"], ids[3], Repository.Revert(ids[3], ids[3], options with { Author = Writer }, Cancellation));
        }

        AssertSame(["cherry-pick", "-m", "1", $"{ids[1]}"], ids[4], Repository.CherryPick(ids[1], ids[4], Options with { Mainline = 1 }, Cancellation));
        Assert.Contains("is a merge", Assert.Throws<GitException>(() => Repository.CherryPick(ids[3], ids[4], Options, Cancellation)).Message, StringComparison.Ordinal);
        Assert.Contains("is a merge", Assert.Throws<GitException>(() => Repository.Revert(ids[3], ids[3], Options, Cancellation)).Message, StringComparison.Ordinal);
        Assert.Throws<GitException>(() => Repository.CherryPick(ids[3], ids[4], Options with { Mainline = 3 }, Cancellation));
        Assert.Throws<GitException>(() => Repository.CherryPick(ids[1], ids[4], Options with { Mainline = 2 }, Cancellation));
        Assert.Throws<ArgumentOutOfRangeException>(() => new GitReplayOptions { Mainline = 0 });
    }

    [Fact]
    public void First_commit_can_be_replayed()
    {
        var ids = _sample.Create([new(Files("a=1")), new(Files("b=1")), new(Files("a=1;b=1"), 0), new(Files("a=2"))]);

        AssertSame(["cherry-pick", $"{ids[0]}"], ids[1], Repository.CherryPick(ids[0], ids[1], Options, Cancellation));
        AssertSame(["revert", "--no-edit", $"{ids[0]}"], ids[2], Repository.Revert(ids[0], ids[2], Options with { Author = Writer }, Cancellation));
        AssertSame(["cherry-pick", $"{ids[0]}"], ids[3], Repository.CherryPick(ids[0], ids[3], Options, Cancellation));
        AssertSame(["revert", "--no-edit", $"{ids[0]}"], ids[3], Repository.Revert(ids[0], ids[3], Options with { Author = Writer }, Cancellation));
    }

    [Fact]
    public void Commit_that_changes_nothing_is_only_created_on_demand()
    {
        var ids = _sample.Create([new(Files("a=1")), new(Files("a=2"), 0), new(Files("a=2;b=1"), 0), new(Files("a=1"), 0)]);

        foreach (var commit in new[] { ids[1], ids[3] })
        {
            var replay = Repository.CherryPick(commit, ids[2], Options, Cancellation);

            Assert.Equal(GitReplayStatus.Unchanged, replay.Status);
            AssertSame(["cherry-pick", $"{commit}"], ids[2], replay);
            Git.Git("cherry-pick", "--abort");
            Git.Git("cherry-pick", "--allow-empty", "--keep-redundant-commits", $"{commit}");
            Assert.Equal(Git.Git("rev-parse", "HEAD"), $"{replay.CreateCommit(replay.Merge.TreeId).Id}");
        }
    }

    [Theory]
    [InlineData("merge")]
    [InlineData("diff3")]
    [InlineData("zdiff3")]
    public void Conflict_is_then_solved_like_git(string style)
    {
        Git.Git("config", "merge.conflictStyle", style);
        var ids = _sample.Create([new(Files("a=1 2 3;d=1")), new(Files("a=1 4 3;d/e=1"), 0), new(Files("a=1 5 3;d=2"), 0)]);
        var commit = CreateCommit(ids[1], [ids[0]], "\u00C3\u00A9/Title\n\nText  \n");
        using var repository = Open(Git);

        foreach (var (arguments, options) in new[]
        {
            (new[] { "cherry-pick", $"{commit}" }, Options),
            (["cherry-pick", "-x", $"{commit}"], Options with { RecordsOrigin = true }),
            (["revert", "--no-edit", $"{commit}"], Options with { Author = Writer }),
        })
        {
            var reverts = arguments[0] == "revert";
            var replay = reverts ? repository.Revert(commit, ids[2], options, Cancellation) : repository.CherryPick(commit, ids[2], options, Cancellation);

            Assert.Equal(GitReplayStatus.Conflicts, replay.Status);
            Assert.Null(replay.Commit);
            AssertSame(arguments, ids[2], replay);

            File.WriteAllText(Path.Join(Git.Path, "a"), "solved\n");
            Git.Git("add", "-A");
            var tree = ObjectId.Parse(Git.Git("write-tree"));
            Git.Git("-c", "core.editor=true", arguments[0], "--continue");
            var solved = replay.CreateCommit(tree);
            if (arguments.Length == 2)
            {
                // To continue, Git removes the spaces at the end of the lines.
                Assert.Equal("\u00E9/Title\n\nText  \n", solved.Message);
                continue;
            }

            Assert.Equal(Git.Git("rev-parse", "HEAD"), $"{solved.Id}");
        }
    }

    [Fact]
    public void Options_replace_the_choices_of_git()
    {
        var ids = _sample.Create([new(Files("a=1")), new(Files("a=2"), 0), new(Files("a=3"), 0)]);
        var merge = new GitTreeMergeOptions { OursLabel = "main", TheirsLabel = "topic" };
        var message = Options with { Message = "New", Merge = merge with { ContentResolution = GitConflictResolution.Theirs } };

        var conflict = Repository.CherryPick(ids[1], ids[2], Options with { Merge = merge }, Cancellation);
        var picked = Repository.CherryPick(ids[1], ids[2], message with { RecordsOrigin = true, Author = Writer }, Cancellation);
        var reverted = Repository.Revert(ids[1], ids[2], message, Cancellation);

        Assert.Equal("<<<<<<< main\n3\n=======\n2\n>>>>>>> topic\n", Encoding.UTF8.GetString(conflict.Merge.ReadFile("a", Cancellation).Content.Span));
        Assert.Equal($"New\n\n(cherry picked from commit {ids[1]})\n", picked.Commit!.Message);
        Assert.Equal(Writer, picked.Commit.Author);
        Assert.Equal(("New\n", "Committer"), (reverted.Commit!.Message, reverted.Commit.Author.Name));
        Assert.Throws<ArgumentException>(() => Repository.Revert(ids[1], ids[2], message with { RecordsOrigin = true }, Cancellation));
        Assert.Throws<ArgumentException>(() => new GitReplayOptions { Message = "a\0b" });
        Assert.Throws<ArgumentException>(() => picked.CreateCommit(default));
    }

    [Fact]
    public void What_cannot_be_copied_is_an_error()
    {
        var ids = _sample.Create([new(Files("a=1")), new(Files("a=2"), 0)]);
        var message = CreateCommit(ids[1], [ids[0]], "Title\0\n");
        var author = CreateCommit(ids[1], [ids[0]], "Title\n", author: "other a");

        Assert.Throws<GitException>(() => Repository.CherryPick(message, ids[0], Options, Cancellation));
        Assert.Throws<GitException>(() => Repository.CherryPick(author, ids[0], Options, Cancellation));
        Assert.Throws<GitException>(() => Repository.CherryPick(ids[1], ids[0], cancellationToken: Cancellation));
        Assert.Throws<GitObjectNotFoundException>(() => Repository.CherryPick(ObjectId.Parse(new string('1', 40)), ids[0], Options, Cancellation));
        Assert.Equal("New\n", Repository.CherryPick(message, ids[0], Options with { Message = "New" }, Cancellation).Commit!.Message);
        Assert.Equal(Writer, Repository.CherryPick(author, ids[0], Options with { Author = Writer }, Cancellation).Commit!.Author);
    }

    [Fact]
    public void Truncated_history_is_an_error()
    {
        var ids = _sample.Create([new(Files("a=1")), new(Files("a=2"), 0), new(Files("a=3"), 1)]);
        File.WriteAllText(Path.Join(Git.Path, ".git", "shallow"), $"{ids[1]}\n");
        using var repository = Open(Git);

        Assert.Throws<GitTruncatedHistoryException>(() => repository.CherryPick(ids[1], ids[2], Options, Cancellation));
        Assert.Equal(GitReplayStatus.Created, repository.Revert(ids[2], ids[2], Options, Cancellation).Status);
    }

    [Theory]
    [InlineData("commit.gpgSign", "true", GitFeature.RequiredSignature, false)]
    [InlineData("i18n.commitEncoding", "ISO-8859-1", GitFeature.CommitSetting, false)]
    [InlineData("merge.renormalize", "true", GitFeature.MergeRenormalization, false)]
    [InlineData("revert.reference", "true", GitFeature.CommitSetting, true)]
    public void Unsupported_settings_are_announced_then_refused(string key, string value, GitFeature feature, bool canPick)
    {
        var ids = _sample.Create([new(Files("a=1")), new(Files("a=2"), 0)]);
        Assert.True(Repository.IsCherryPickSupported);
        Assert.True(Repository.IsRevertSupported);
        Git.Git("config", key, value);
        using var repository = Open(Git);

        Assert.Equal(canPick, repository.IsCherryPickSupported);
        Assert.False(repository.IsRevertSupported);
        Assert.Equal(feature, Assert.Throws<GitFeatureNotSupportedException>(() => repository.Revert(ids[1], ids[1], Options, Cancellation)).Feature);
        if (canPick)
        {
            Assert.NotNull(repository.CherryPick(ids[1], ids[0], Options, Cancellation).Commit);
            Assert.NotNull(repository.Revert(ids[1], ids[1], Options with { Message = "New" }, Cancellation).Commit);
        }
        else
        {
            Assert.Equal(feature, Assert.Throws<GitFeatureNotSupportedException>(() => repository.CherryPick(ids[1], ids[0], Options, Cancellation)).Feature);
        }
    }

    [Theory]
    [InlineData("trailer.separators", "=:")]
    [InlineData("trailer.ack.key", "Acked-by")]
    [InlineData("core.commentChar", ";")]
    public void Settings_that_change_the_last_lines_are_refused_with_the_origin(string key, string value)
    {
        var ids = _sample.Create([new(Files("a=1")), new(Files("a=2"), 0)]);
        Git.Git("config", key, value);
        using var repository = Open(Git);

        Assert.NotNull(repository.CherryPick(ids[1], ids[0], Options, Cancellation).Commit);
        var error = Assert.Throws<GitFeatureNotSupportedException>(() => repository.CherryPick(ids[1], ids[0], Options with { RecordsOrigin = true }, Cancellation));
        Assert.Equal(GitFeature.CommitSetting, error.Feature);
    }

    [Theory]
    [InlineData("Shift_JIS", "m")]
    [InlineData("ISO-8859-8", "m")]
    [InlineData("unknown", "m")]
    [InlineData("cp932", "\u0087\u0090")]
    public void Encoding_that_may_differ_from_git_is_refused(string encoding, string message)
    {
        var ids = _sample.Create([new(Files("a=1")), new(Files("a=2"), 0)]);
        var content = Git.Git("cat-file", "commit", $"{ids[1]}");
        var headers = content.IndexOf("\n\n", StringComparison.Ordinal);
        var id = ObjectId.Parse(Git.GitWithInput(Encoding.Latin1.GetBytes($"{content[..headers]}\nencoding {encoding}\n\n{message}\n"), "hash-object", "-t", "commit", "-w", "--stdin"));
        using var repository = Open(Git);

        Assert.Equal(GitFeature.CommitSetting, Assert.Throws<GitFeatureNotSupportedException>(() => repository.CherryPick(id, ids[0], Options, Cancellation)).Feature);
        Assert.Equal(GitFeature.CommitSetting, Assert.Throws<GitFeatureNotSupportedException>(() => repository.Revert(id, ids[1], Options, Cancellation)).Feature);
    }

    [Fact]
    public void Required_signature_can_be_ignored()
    {
        var ids = _sample.Create([new(Files("a=1")), new(Files("a=2"), 0)]);
        Git.Git("config", "commit.gpgSign", "true");
        using var repository = Open(Git, new GitRepositoryOptions { RequiredSignatures = GitUnsupportedFeatureBehavior.Ignore });

        Assert.True(repository.IsCherryPickSupported);
        Assert.Empty(repository.CherryPick(ids[1], ids[0], Options, Cancellation).Commit!.AdditionalHeaders);
    }

    [Theory]
    [InlineData(1, GitHashAlgorithm.Sha1)]
    [InlineData(2, GitHashAlgorithm.Sha256)]
    public void Random_commits_are_replayed_like_git(int seed, GitHashAlgorithm algorithm)
    {
        // The random names and types of files need a file system that accepts all of them.
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        const int Count = 40;
        using var sample = new MergeSample(algorithm);
        sample.Trees.Git.Git("config", "core.abbrev", "7");
        sample.Trees.Git.Git("config", "merge.directoryRenames", "false");
        var random = new RandomTrees(seed) { SpecialFiles = 0 };
        var commits = new List<TestCommit>();
        for (var i = 0; i < Count; i++)
        {
            var start = random.Create();
            var ours = random.Change(start, maxChanges: 3);
            commits.AddRange(new TestCommit(start), new TestCommit(random.Change(start, maxChanges: 3), commits.Count), new TestCommit(ours, commits.Count));
        }

        var ids = sample.Create(commits);
        using var repository = Open(sample.Trees.Git);
        var found = new HashSet<GitReplayStatus>();
        for (var i = 0; i < ids.Length; i += 3)
        {
            var (commit, onto) = (ids[i + 1], ids[i + 2]);
            var reverts = i % 2 == 1;
            var replay = reverts
                ? repository.Revert(commit, onto, Options with { Author = Writer }, Cancellation)
                : repository.CherryPick(commit, onto, Options, Cancellation);
            found.Add(replay.Status);
            AssertSame(sample.Trees.Git, reverts ? ["revert", "--no-edit", $"{commit}"] : ["cherry-pick", $"{commit}"], onto, replay);
        }

        Assert.Contains(GitReplayStatus.Created, found);
        Assert.Contains(GitReplayStatus.Conflicts, found);
    }

    [Fact]
    public void Last_lines_are_recognized_like_git()
    {
        string[] lines = ["", "", " ", "# c", "text", "Name: v", "a-b : v", "a b: v", ": v", "  next", "Signed-off-by: A", "Conflicts:", "\ta"];
        var random = new Random(1);
        var found = 0;
        for (var i = 0; i < 300; i++)
        {
            var message = string.Concat(Enumerable.Range(0, random.Next(1, 9)).Select(_ => lines[random.Next(lines.Length)] + "\n"));
            var exists = Git.GitWithInput(Encoding.ASCII.GetBytes(message), "interpret-trailers", "--only-trailers", "--only-input", "--no-divider").Length > 0;

            Assert.Equal($"{message}{exists}", $"{message}{MessageFooter.Exists(message)}");
            found += exists ? 1 : 0;
        }

        Assert.InRange(found, 50, 250);
    }

    public void Dispose() => _sample.Dispose();

    private static void AssertSame(TestRepository git, string[] arguments, ObjectId onto, GitCommitReplay replay)
    {
        git.Git("reset", "-q", "--hard", $"{onto}");
        git.Git("clean", "-q", "-ffdx");
        git.TryRun(arguments);
        var head = git.Git("rev-parse", "HEAD");
        if (replay.Commit is { } commit)
        {
            Assert.Equal(git.Git("cat-file", "commit", head), Encoding.UTF8.GetString(commit.Content.Span).TrimEnd('\n'));
            Assert.Equal(head, $"{commit.Id}");
            return;
        }

        if (head != $"{onto}")
        {
            // When both sides add a file that one of them has renamed, Git can commit the conflict markers as if there were no conflict.
            Assert.Equal(GitReplayStatus.Conflicts, replay.Status);
            Assert.Contains(replay.Merge.Conflicts, c => c.Kind == GitTreeConflictKind.RenamedToSamePath);
            Assert.NotEmpty(git.Git("grep", "-E", "^<{7,} HEAD", head));
            return;
        }

        var files = git.Git("-c", "core.quotePath=false", "ls-files", "-u").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(files, MergeSample.Summarize(replay.Merge).Files);
        if (replay.Status == GitReplayStatus.Conflicts)
        {
            // What Git has written in the working tree, with the conflict markers.
            Assert.Equal(git.Git("rev-parse", "AUTO_MERGE"), $"{replay.Merge.TreeId}");
        }
    }

    /// <summary>Opens a repository without the configuration of the machine.</summary>
    internal static GitRepository Open(TestRepository git, GitRepositoryOptions? options = null)
    {
        var variables = new Dictionary<string, string> { ["GIT_CONFIG_NOSYSTEM"] = "1", ["GIT_CONFIG_GLOBAL"] = Path.Join(git.Root, "empty.config") };
        return GitRepository.Open(git.Path, options, RepositoryEnvironment.Read(variables.GetValueOrDefault) with { IsOwned = _ => true });
    }

    internal static GitIdentity CreateIdentity(string name, string email) =>
        new(name, email, DateTimeOffset.FromUnixTimeSeconds(1700000000).ToOffset(TimeSpan.FromHours(1)));

    /// <summary>The files are written "path=lines", where each word is a line, separated by ";".</summary>
    internal static Dictionary<string, TestFile> Files(string text) =>
        text.Split(';').Select(f => f.Split('=')).ToDictionary(p => p[0], p => (TestFile)(p[1].Replace(' ', '\n') + "\n"));

    private void AssertSame(string[] arguments, ObjectId onto, GitCommitReplay replay) => AssertSame(Git, arguments, onto, replay);

    /// <summary>Writes a commit that can be malformed, with the tree of another one.</summary>
    private ObjectId CreateCommit(ObjectId tree, ObjectId[] parents, string message, string headers = "", string author = Author)
    {
        var content = string.Create(
            CultureInfo.InvariantCulture,
            $"tree {Repository.ReadCommit(tree, Cancellation).TreeId}\n{string.Concat(parents.Select(p => $"parent {p}\n"))}{author}\ncommitter C <c@x> 1600000000 +0000\n{headers}\n{message}");
        return ObjectId.Parse(Git.GitWithInput(Encoding.Latin1.GetBytes(content), "hash-object", "-t", "commit", "-w", "--stdin", "--literally"));
    }
}
