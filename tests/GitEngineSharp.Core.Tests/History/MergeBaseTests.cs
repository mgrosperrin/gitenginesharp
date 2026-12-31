using System.Diagnostics;

namespace GitEngineSharp.Core.Tests.History;

public class MergeBaseTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(1, 0, GitHashAlgorithm.Sha1)]
    [InlineData(2, 5, GitHashAlgorithm.Sha256)]
    [InlineData(3, 40, GitHashAlgorithm.Sha1)]
    public async Task Merge_bases_are_those_of_Git(int seed, int wrongDates, GitHashAlgorithm algorithm)
    {
        using var sample = await HistorySample.CreateRandomAsync(seed, 150, algorithm, wrongDates);
        Assert.Superset(new HashSet<int> { 0, 1 }, Compare(sample, seed));
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 5000)]
    public async Task Crossed_merges_give_the_same_bases_as_Git(int seed, int wrongDates)
    {
        var random = new Random(seed);
        using var sample = await HistorySample.CreateAsync(
            [.. Enumerable.Range(1, 150).Select(i => (10_000 + (i * 100L) - random.Next(wrongDates), GetParents(i)))]);
        Assert.Superset(new HashSet<int> { 1, 2, 3 }, Compare(sample, seed));

        int[] GetParents(int i) => i < 5 ? [] : [.. Enumerable.Range(0, random.Next(1, 4)).Select(_ => random.Next(Math.Max(1, i - 15), i)).Distinct()];
    }

    /// <returns>The different numbers of bases that were found.</returns>
    private static HashSet<int> Compare(HistorySample sample, int seed)
    {
        var random = new Random(seed);
        var counts = new HashSet<int>();
        for (var i = 0; i < 200; i++)
        {
            var (first, second) = (sample.Ids[random.Next(sample.Ids.Count)], sample.Ids[random.Next(sample.Ids.Count)]);

            var actual = sample.Repository.FindMergeBases(first, second, Cancellation).Select(id => id.ToString()).ToList();

            // Without a result, Git gives the exit code 1.
            var expected = sample.Git.Git("-c", "alias.bases=!f() { git merge-base --all \"$@\" || test $? = 1; }; f", "bases", $"{first}", $"{second}")
                .Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(expected.Order(StringComparer.Ordinal), actual.Order(StringComparer.Ordinal));
            counts.Add(actual.Count);
        }

        return counts;
    }

    [Fact]
    public async Task Truncated_history_is_reported_only_if_it_matters()
    {
        // 1 - 2 - 3 - 4 - 5
        //      \- 6 - 7
        using var sample = await HistorySample.CreateAsync((1, []), (2, [1]), (3, [2]), (4, [3]), (5, [4]), (6, [2]), (7, [6]));
        var ids = sample.Ids;
        using var shallow = await sample.ReadTruncatedAsync([ids[3], ids[4], ids[6]], new HashSet<ObjectId> { ids[3], ids[6] });
        Assert.Equal([ids[3]], shallow.FindMergeBases(ids[3], ids[4], Cancellation));
        Assert.Equal([ids[4]], shallow.FindMergeBases(ids[4], ids[4], Cancellation));
        Assert.Throws<GitTruncatedHistoryException>(() => shallow.FindMergeBases(ids[4], ids[6], Cancellation));

        // Only what comes before the result is missing.
        using var deeper = await sample.ReadTruncatedAsync(ids.Skip(1), new HashSet<ObjectId> { ids[1] });
        Assert.Equal([ids[1]], deeper.FindMergeBases(ids[4], ids[6], Cancellation));

        // One side is complete, but the other could contain anything.
        using var oneSide = await sample.ReadTruncatedAsync(ids.Except([ids[2]]), new HashSet<ObjectId> { ids[3] });
        Assert.Throws<GitTruncatedHistoryException>(() => oneSide.FindMergeBases(ids[4], ids[6], Cancellation));
    }

    [Fact]
    public async Task Truncated_history_before_several_bases_does_not_matter()
    {
        // 1 - 2 - 3, then 4 and 5 come from 3, 6 and 7 merge both, and 8 and 9 come from them.
        using var sample = await HistorySample.CreateAsync(
            (1, []), (2, [1]), (3, [2]), (4, [3]), (5, [3]), (6, [4, 5]), (7, [5, 4]), (8, [6]), (9, [7]));
        var ids = sample.Ids;
        using var before = await sample.ReadTruncatedAsync(ids.Skip(1), new HashSet<ObjectId> { ids[1] });
        Assert.Equal([ids[4], ids[3]], before.FindMergeBases(ids[7], ids[8], Cancellation));

        // One of the bases could come from the other.
        using var between = await sample.ReadTruncatedAsync(ids.Skip(2), new HashSet<ObjectId> { ids[2], ids[3] });
        Assert.Throws<GitTruncatedHistoryException>(() => between.FindMergeBases(ids[7], ids[8], Cancellation));
    }

    [Fact]
    public async Task Long_crossed_histories_take_linear_time()
    {
        // Two branches that merge each other at each step.
        const int Count = 50_000;
        var (repository, ids) = await HistorySample.BuildAsync(
            [.. Enumerable.Range(1, Count).Select(i => ((long)(i / 2), i <= 2 ? Array.Empty<int>() : [i - 1 - (i % 2 == 0 ? 1 : 0), i - 2 - (i % 2 == 0 ? 1 : 0)]))]);

        var time = Stopwatch.StartNew();
        using (repository)
        {
            Assert.Equal(2, repository.FindMergeBases(ids[^1], ids[^2], Cancellation).Count);
        }

        Assert.InRange(time.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(10));
    }
}
