using System.Globalization;

namespace GitEngineSharp.Core.Tests.History;

public class NearestTagTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(1, 6)]
    [InlineData(2, 15)]
    [InlineData(3, 40)]
    public async Task Nearest_tag_and_distance_are_those_of_Git(int seed, int tagCount)
    {
        // When commits have the same date, "git describe" can count too many of them. "git rev-list --count" does not.
        using var sample = await HistorySample.CreateRandomAsync(seed, 150, wrongDates: 0, uniqueDates: true);
        var random = new Random(seed);
        for (var i = 0; i < tagCount; i++)
        {
            // Some commits have several tags, whose dates are not in order.
            var commit = $"{sample.Ids[random.Next(50 + (i % 2 * 100))]}";
            sample.Git.Environment["GIT_COMMITTER_DATE"] = $"{1700000000 + random.Next(100)} +0000";
            sample.Git.Git(i % 3 == 0 ? ["tag", $"light{i}", commit] : ["tag", "-a", "-m", "m", $"{(i % 3 == 1 ? 'v' : 'w')}{i}", commit]);
        }

        await sample.ReloadAsync();
        var results = new HashSet<bool>();
        for (var i = 0; i < 100; i++)
        {
            var id = sample.Ids[random.Next(sample.Ids.Count)];
            var isFiltered = random.Next(4) == 0;
            var options = new GitNearestTagOptions
            {
                IncludesLightweightTags = random.Next(2) == 0,
                FirstParentOnly = random.Next(4) == 0,
                Filter = isFiltered ? r => r.Name.ToString().StartsWith("refs/tags/v", StringComparison.Ordinal) : null,
            };

            var actual = sample.Repository.FindNearestTag(id, options, Cancellation);

            string[] arguments =
            [
                .. options.IncludesLightweightTags ? ["--tags"] : Array.Empty<string>(),
                .. options.FirstParentOnly ? ["--first-parent"] : Array.Empty<string>(),
                .. isFiltered ? ["--match", "v*"] : Array.Empty<string>(),
            ];
            var expected = sample.Git.Git(
                ["-c", "alias.nearest=!f() { git describe --long \"$@\" 2>/dev/null || echo none-0-0; }; f", "nearest", .. arguments, $"{id}"]).Split('-');
            var text = actual is null ? "none 0" : $"{actual.Tag.Name.ToString()["refs/tags/".Length..]} {actual.Distance}";
            Assert.True($"{expected[0]} {expected[1]}" == text, $"{string.Join(' ', arguments)} {id}: {expected[0]} {expected[1]}, not {text}");
            results.Add(actual is null);
            if (actual is not null && !options.FirstParentOnly)
            {
                var count = sample.Git.Git("rev-list", "--count", $"{actual.CommitId}..{id}");
                Assert.Equal(int.Parse(count, CultureInfo.InvariantCulture), actual.Distance);
                Assert.Equal(actual.Distance, sample.Repository.CountHistory(id, new GitHistoryOptions { Excluded = [actual.CommitId] }, Cancellation));
            }
        }

        Assert.Equal(2, results.Count);
    }

    [Fact]
    public async Task Tags_that_do_not_designate_a_commit_are_ignored()
    {
        using var sample = await HistorySample.CreateAsync((1, []), (2, [1]));
        sample.Git.Git("tag", "-a", "-m", "m", "base", $"{sample.Ids[0]}");
        sample.Git.Git("tag", "-a", "-m", "m", "nested", "base");
        sample.Git.Git("tag", "-d", "base");
        sample.Git.Git("tag", "-a", "-m", "m", "tree", $"{sample.Ids[1]}^{{tree}}");
        await sample.ReloadAsync();

        var tag = sample.Repository.FindNearestTag(sample.Ids[1], new GitNearestTagOptions { IncludesLightweightTags = true }, Cancellation);

        Assert.Equal(("refs/tags/nested", sample.Ids[0], 1), (tag!.Tag.Name.ToString(), tag.CommitId, tag.Distance));
    }

    [Fact]
    public async Task Truncated_history_beyond_the_compared_tags_is_reported()
    {
        // 1 to 20 have a tag, 21 and 22 are an old branch that comes from 1, and 23 merges it. 21 is missing.
        using var sample = await HistorySample.CreateAsync(
            [.. Enumerable.Range(1, 20).Select(i => (100L + i, i == 1 ? Array.Empty<int>() : [i - 1])), (102, [1]), (103, [21]), (200, [20, 22])]);
        var ids = sample.Ids;
        foreach (var i in Enumerable.Range(1, 20))
        {
            sample.Git.Git("tag", "-a", "-m", "m", $"v{i}", $"{ids[i - 1]}");
        }

        await sample.ReloadAsync();
        Assert.Equal(3, sample.Repository.FindNearestTag(ids[22], cancellationToken: Cancellation)!.Distance);
        var tags = Enumerable.Range(4, 17).Select(i => ObjectId.Parse(sample.Git.Git("rev-parse", $"v{i}")));
        using var shallow = await sample.ReadTruncatedAsync(
            [.. ids.Skip(3).Where(id => id != ids[20]), .. tags], new HashSet<ObjectId> { ids[3], ids[21] });
        Assert.Throws<GitTruncatedHistoryException>(() => shallow.FindNearestTag(ids[22], cancellationToken: Cancellation));
        Assert.Equal(0, shallow.FindNearestTag(ids[19], cancellationToken: Cancellation)!.Distance);
    }

    [Fact]
    public async Task Truncated_history_is_reported_only_if_it_matters()
    {
        // 1 - 2 (v1) - 3 - 4 (v2) - 5 - 7
        //         \- 6 -------------/
        using var sample = await HistorySample.CreateAsync((1, []), (2, [1]), (3, [2]), (4, [3]), (5, [4]), (6, [2]), (7, [5, 6]));
        var ids = sample.Ids;
        sample.Git.Git("tag", "-a", "-m", "m", "v1", $"{ids[1]}");
        sample.Git.Git("tag", "-a", "-m", "m", "v2", $"{ids[3]}");

        // The version of a linear history does not depend on what comes before the tag.
        using var linear = await sample.ReadTruncatedAsync([ids[1], ids[2], ids[3], ids[4], Tag("v1"), Tag("v2")], new HashSet<ObjectId> { ids[1] });
        Assert.Equal((ids[3], 1), Describe(linear, ids[4]));
        Assert.Equal((ids[1], 1), Describe(linear, ids[2]));

        // No tag is known.
        using var none = await sample.ReadTruncatedAsync([ids[4]], new HashSet<ObjectId> { ids[4] });
        Assert.Throws<GitTruncatedHistoryException>(() => Describe(none, ids[4]));
        Assert.Throws<GitTruncatedHistoryException>(() => none.CountHistory(ids[4], cancellationToken: Cancellation));

        // The missing parent of 6 could be anything.
        using var branch = await sample.ReadTruncatedAsync(
            [ids[3], ids[4], ids[5], ids[6], Tag("v2")], new HashSet<ObjectId> { ids[3], ids[5] });
        Assert.Throws<GitTruncatedHistoryException>(() => Describe(branch, ids[6]));
        Assert.Equal((ids[3], 1), Describe(branch, ids[4]));

        // The end of the history is known, and gives the same result as Git.
        using var deeper = await sample.ReadTruncatedAsync([.. ids.Skip(1), Tag("v1"), Tag("v2")], new HashSet<ObjectId> { ids[1] });
        Assert.Equal((ids[3], 3), Describe(deeper, ids[6]));
        Assert.StartsWith("v2-3-", sample.Git.Git("describe", $"{ids[6]}"), StringComparison.Ordinal);

        ObjectId Tag(string name) => ObjectId.Parse(sample.Git.Git("rev-parse", name));

        static (ObjectId, int) Describe(GitRepository repository, ObjectId id)
        {
            var tag = repository.FindNearestTag(id, cancellationToken: Cancellation)!;
            return (tag.CommitId, tag.Distance);
        }
    }
}
