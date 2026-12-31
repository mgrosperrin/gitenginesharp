using System.Diagnostics;

namespace GitEngineSharp.Core.Tests.History;

public class GitHistoryTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(1, GitHashAlgorithm.Sha1)]
    [InlineData(2, GitHashAlgorithm.Sha1)]
    [InlineData(3, GitHashAlgorithm.Sha256)]
    [InlineData(4, GitHashAlgorithm.Sha1)]
    public async Task Commits_and_their_order_are_those_of_Git(int seed, GitHashAlgorithm algorithm)
    {
        using var sample = await HistorySample.CreateRandomAsync(seed, 150, algorithm, wrongDates: seed == 4 ? 0 : 5);
        var random = new Random(seed);
        for (var i = 0; i < 100; i++)
        {
            ObjectId Pick(int last) => sample.Ids[^random.Next(1, last)];
            ObjectId[] tips = [.. Enumerable.Range(0, random.Next(1, 4)).Select(_ => Pick(30))];
            var options = new GitHistoryOptions
            {
                Excluded = [.. Enumerable.Range(0, random.Next(3)).Select(_ => Pick(80))],
                Order = (GitHistoryOrder)random.Next(3),
                FirstParentOnly = random.Next(4) == 0,
                Paths = [.. new GitPath[] { "a", "d", "d/e/", "d/a", "missing/a" }.Where(_ => random.Next(6) == 0)],
            };

            var actual = sample.Repository.GetHistory(tips, options, Cancellation).Select(c => c.Id.ToString());

            var arguments = GetArguments(tips, options);
            Assert.True(sample.Git.Git(arguments) == string.Join('\n', actual), string.Join(' ', arguments));
        }
    }

    [Fact]
    public async Task Excluded_history_is_exact_even_with_wrong_dates()
    {
        // Git can list a few commits too many here: it stops looking for excluded commits earlier.
        using var sample = await HistorySample.CreateRandomAsync(7, 100, wrongDates: 40);
        var random = new Random(7);
        for (var i = 0; i < 100; i++)
        {
            var (tip, excluded) = (sample.Ids[^random.Next(1, 30)], sample.Ids[^random.Next(1, 80)]);
            var expected = GetAll(tip).Except(GetAll(excluded)).Order(StringComparer.Ordinal);
            var actual = sample.Repository.GetHistory(tip, new GitHistoryOptions { Excluded = [excluded] }, Cancellation);
            Assert.Equal(expected, actual.Select(c => c.Id.ToString()).Order(StringComparer.Ordinal));
        }

        string[] GetAll(ObjectId id) => sample.Git.Git("rev-list", $"{id}").Split('\n');
    }

    [Fact]
    public async Task Tags_can_be_given_and_only_what_is_needed_is_read()
    {
        using var sample = await HistorySample.CreateAsync((1, []), (2, [1]), (3, [2]));
        sample.Git.Git("tag", "-a", "-m", "m", "v1", $"{sample.Ids[2]}");
        var tag = ObjectId.Parse(sample.Git.Git("rev-parse", "v1"));
        using var repository = await sample.ReadTruncatedAsync([sample.Ids[1], sample.Ids[2], tag], new HashSet<ObjectId>());
        Assert.Equal(sample.Ids[2], repository.GetHistory(tag, cancellationToken: Cancellation).First().Id);

        var history = repository.GetHistory(sample.Ids[2], cancellationToken: Cancellation);
        Assert.Equal(sample.Ids[2], history.First().Id);
        Assert.Throws<GitObjectNotFoundException>(() => history.ToList());
        Assert.Throws<GitObjectNotFoundException>(() => repository.GetHistory(sample.Ids[0], cancellationToken: Cancellation));
        var tree = repository.ReadCommit(sample.Ids[2], Cancellation).TreeId;
        Assert.Throws<GitException>(() => repository.GetHistory(tree, cancellationToken: Cancellation));
    }

    [Theory]
    [InlineData("")]
    [InlineData("/a")]
    [InlineData("a//b")]
    [InlineData("a/../b")]
    [InlineData("./a")]
    public async Task Invalid_paths_are_refused(string path)
    {
        using var sample = await HistorySample.CreateAsync((1, []));
        Assert.Throws<ArgumentException>(
            () => sample.Repository.GetHistory(sample.Ids[0], new GitHistoryOptions { Paths = [path] }, Cancellation));
    }

    [Fact]
    public async Task Truncated_history_is_reported()
    {
        // 1 - 2 - 3 - 4 - 6
        //      \- 5 -----/
        using var sample = await HistorySample.CreateAsync((1, []), (2, [1]), (3, [2]), (4, [3]), (5, [2]), (6, [4, 5]));
        var ids = sample.Ids;
        using var repository = await sample.ReadTruncatedAsync([ids[3], ids[4], ids[5]], new HashSet<ObjectId> { ids[3], ids[4] });

        Assert.Equal([ids[5], ids[4]], repository.GetHistory(ids[5], cancellationToken: Cancellation).Take(2).Select(c => c.Id));
        Assert.Throws<GitTruncatedHistoryException>(() => repository.GetHistory(ids[5], cancellationToken: Cancellation).ToList());
        var sorted = new GitHistoryOptions { Order = GitHistoryOrder.Topological };
        Assert.Throws<GitTruncatedHistoryException>(() => repository.GetHistory(ids[5], sorted, Cancellation).ToList());
        Assert.Equal(3, repository.GetHistory(ids[5], new GitHistoryOptions { AllowTruncatedHistory = true }, Cancellation).Count());

        // Excluding both parents gives an exact result. With only one, the missing part of the other matters.
        var range = new GitHistoryOptions { Excluded = [ids[3], ids[4]] };
        Assert.Equal(ids[5], Assert.Single(repository.GetHistory(ids[5], range, Cancellation)).Id);
        range = new GitHistoryOptions { Excluded = [ids[3]] };
        Assert.Throws<GitTruncatedHistoryException>(() => repository.GetHistory(ids[5], range, Cancellation).ToList());
    }

    [Fact]
    public async Task Excluded_commit_with_a_missing_history_is_reported()
    {
        // The missing history of 4 contains 2, which is thus excluded for Git: 1 - 2 - 3 - 4, and 2 - 5.
        using var sample = await HistorySample.CreateAsync((1, []), (2, [1]), (3, [2]), (4, [3]), (5, [2]));
        var ids = sample.Ids;
        using var repository = await sample.ReadTruncatedAsync([ids[0], ids[1], ids[3], ids[4]], new HashSet<ObjectId> { ids[3] });

        var range = new GitHistoryOptions { Excluded = [ids[3]] };
        Assert.Equal($"{ids[4]}", sample.Git.Git("rev-list", $"{ids[4]}", $"^{ids[3]}"));
        Assert.Throws<GitTruncatedHistoryException>(() => repository.GetHistory(ids[4], range, Cancellation).ToList());
    }

    [Fact]
    public async Task Long_history_is_walked_in_linear_time()
    {
        const int Count = 50_000;
        using var sample = await HistorySample.CreateAsync(
            [.. Enumerable.Range(1, Count).Select(i => ((long)i, i == 1 ? Array.Empty<int>() : i % 3 == 0 ? [i - 1, i - 2] : [i - 1]))]);

        var time = Stopwatch.StartNew();
        foreach (var order in Enum.GetValues<GitHistoryOrder>())
        {
            Assert.Equal(Count, sample.Repository.GetHistory(sample.Ids[^1], new GitHistoryOptions { Order = order }, Cancellation).Count());
        }

        Assert.InRange(time.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(20));
    }

    private static string[] GetArguments(ObjectId[] tips, GitHistoryOptions options) =>
    [
        "rev-list",
        .. options.Order switch
        {
            GitHistoryOrder.Date => ["--date-order"],
            GitHistoryOrder.Topological => ["--topo-order"],
            _ => Array.Empty<string>(),
        },
        .. options.FirstParentOnly ? ["--first-parent"] : Array.Empty<string>(),
        .. tips.Select(t => $"{t}"),
        .. options.Excluded.Select(e => $"^{e}"),
        "--",
        .. options.Paths.Select(p => $"{p}"),
    ];
}
