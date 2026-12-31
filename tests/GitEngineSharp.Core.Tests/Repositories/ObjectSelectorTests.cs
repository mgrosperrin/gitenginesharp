using System.Globalization;
using System.Text;
using GitEngineSharp.Configuration;
using GitEngineSharp.Objects;
using GitEngineSharp.Packs;
using GitEngineSharp.Repositories;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.Repositories;

public sealed class ObjectSelectorTests : IDisposable
{
    private readonly TestRepository _git = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _git.Dispose();

    [Fact]
    public void Selection_is_complete_and_close_to_that_of_Git()
    {
        var commits = ImportRandomHistory(60);
        using var store = OpenStore();
        var random = new Random(3);
        for (var i = 0; i < 25; i++)
        {
            var tip = commits[random.Next(commits.Count)];
            var known = Enumerable.Range(0, random.Next(4)).Select(_ => commits[random.Next(commits.Count)]).ToList();
            var selected = new ObjectSelector(store).Select(ObjectId.Parse(tip), [.. known.Select(k => ObjectId.Parse(k))], Token);
            var ids = selected.Select(o => o.Id.ToString()).ToList();
            Assert.Equal(ids.Count, selected.Count);
            Assert.Equal(ids.Count, ids.Distinct().Count());
            Assert.All(selected, o => Assert.Equal(o.Id, ObjectHeader.ComputeId(o.Type, o.Memory!.Value.Span, o.Id.Algorithm)));

            var missing = List([tip]).Except(ids).Except(List(known));
            Assert.Empty(missing);

            // The commits are the same. Git also avoids some of the files that the server has elsewhere.
            string[] range = [tip, .. known.Select(k => "^" + k)];
            Assert.Equal(
                _git.Git(["rev-list", .. range]).Split('\n', StringSplitOptions.RemoveEmptyEntries).Order(),
                selected.Where(o => o.Type == GitObjectType.Commit).Select(o => o.Id.ToString()).Order());
            var expected = List([.. range]).Count;
            Assert.InRange(ids.Count, 0, expected + (expected / 4));
        }
    }

    [Fact]
    public void Missing_objects_and_truncated_histories_are_errors()
    {
        var commits = ImportRandomHistory(12);
        var tip = ObjectId.Parse(commits[^1]);
        var parent = _git.Git("rev-list", "--min-parents=1", "--skip=1", "-1", commits[^1]);
        File.WriteAllText(Path.Join(_git.Path, ".git", "shallow"), parent + "\n");
        using (var store = OpenStore())
        {
            Assert.Throws<GitTruncatedHistoryException>(() => new ObjectSelector(store).Select(tip, [], Token));
            Assert.NotEmpty(new ObjectSelector(store).Select(tip, [ObjectId.Parse(parent)], Token));
        }

        File.Delete(Path.Join(_git.Path, ".git", "shallow"));
        var tree = _git.GitWithInput(Encoding.ASCII.GetBytes($"100644 blob {new string('1', 40)}\tmissing\n"), "mktree", "--missing");
        var commit = _git.Git("commit-tree", "-m", "m", tree);
        using (var store = OpenStore())
        {
            var error = Assert.Throws<GitObjectNotFoundException>(() => new ObjectSelector(store).Select(ObjectId.Parse(commit), [], Token));
            Assert.Equal(new string('1', 40), error.ObjectId.ToString());
        }
    }

    private DiskObjectStore OpenStore() =>
        new(Path.Join(_git.Path, ".git"), GitHashAlgorithm.Sha1, DiskObjectOptions.Read(new GitConfiguration(new ConfigurationSources())), PackLimits.Default);

    private List<string> List(List<string> revisions) => revisions.Count == 0
        ? []
        : [.. _git.Git(["rev-list", "--objects", "--no-object-names", .. revisions]).Split('\n', StringSplitOptions.RemoveEmptyEntries)];

    /// <summary>Creates commits with merges, moved directories, submodules and files that come back to an old content.</summary>
    private List<string> ImportRandomHistory(int count)
    {
        var random = new Random(count);
        var input = new StringBuilder();
        for (var i = 1; i <= count; i++)
        {
            input.Append(CultureInfo.InvariantCulture, $"commit refs/heads/b{i}\nmark :{i}\ncommitter a <a@a> {1_700_000_000 + (i * 10)} +0000\ndata 1\nm");
            for (var parent = 0; i > 1 && parent < random.Next(1, 4); parent++)
            {
                var other = Math.Max(1, i - random.Next(1, 6));
                input.Append(CultureInfo.InvariantCulture, $"\n{(parent == 0 ? "from" : "merge")} :{other}");
            }

            input.Append('\n');
            for (var change = 0; change < random.Next(1, 4); change++)
            {
                var path = $"d{random.Next(3)}/e{random.Next(3)}/f{random.Next(3)}";
                input.Append(random.Next(8) switch
                {
                    0 => $"M 160000 {i:x40} s{random.Next(2)}\n",
                    1 => $"D d{random.Next(3)}\n",
                    2 => $"M 100755 inline {path}\ndata 1\n{random.Next(3)}\n",
                    _ => $"M 100644 inline {path}\ndata 1\n{random.Next(6)}\n",
                });
            }
        }

        var marks = Path.Join(_git.Root, "marks");
        _git.GitWithInput(Encoding.ASCII.GetBytes(input.ToString()), "fast-import", "--quiet", $"--export-marks={marks}");
        return [.. File.ReadAllLines(marks).OrderBy(l => int.Parse(l.AsSpan(1, l.IndexOf(' ', StringComparison.Ordinal) - 1), CultureInfo.InvariantCulture)).Select(l => l.Split(' ')[1])];
    }
}
