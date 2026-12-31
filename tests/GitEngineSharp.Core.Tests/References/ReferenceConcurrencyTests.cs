using System.Collections.Concurrent;
using System.Diagnostics;
using GitEngineSharp.References;

namespace GitEngineSharp.Core.Tests.References;

public sealed class ReferenceConcurrencyTests : IDisposable
{
    private const string Counter = "refs/heads/dir/counter";
    private const int CommitCount = 20_000;

    private readonly ReferenceSample _sample = new();

    /// <summary>
    /// Git and this library move the same branch from a commit to the next one, only if it is still where they have read it. At the end,
    /// it must have moved as many times as there were successful changes. Meanwhile, Git packs all the references.
    /// </summary>
    [Fact]
    public async Task No_update_is_lost_when_Git_works_at_the_same_time()
    {
        _sample.Git.GitWithInput(
            System.Text.Encoding.ASCII.GetBytes(string.Concat(Enumerable.Range(1, CommitCount).Select(i =>
                $"commit refs/heads/all\nmark :{i}\ncommitter C <c@example.com> {1_700_000_000 + i} +0000\ndata 0\n\n"))),
            "fast-import", "--quiet");
        var ids = _sample.Git.Git("rev-list", "--reverse", "refs/heads/all").Split('\n').Select(l => ObjectId.Parse(l)).ToList();
        var indexes = ids.Select((id, i) => (id, i)).ToDictionary(p => p.id, p => p.i);
        _sample.Git.Git("update-ref", Counter, ids[0].ToString());
        _sample.Git.Git("symbolic-ref", "HEAD", Counter);

        // To look for ambiguous names, Git reads "packed-refs" before it locks the branch. On Windows, it then only compares the length and
        // the date, in seconds, to know whether the file has changed: it can accept an old value, and itself lose an update.
        _sample.Git.Git("config", "core.warnAmbiguousRefs", "false");

        var successes = 0;
        var gitSuccesses = 0;
        var packs = 0;
        var creations = 0;
        var failures = new ConcurrentBag<string>();
        var watch = Stopwatch.StartNew();
        bool IsRunning() => watch.Elapsed < TimeSpan.FromSeconds(4) && failures.IsEmpty;
        await Task.WhenAll(
            Start(IncrementWithLibrary),
            Start(IncrementWithLibrary),
            Start(IncrementWithGit),
            Start(IncrementWithGit),
            Start(CreateAndDelete),
            Start(CreateAndDelete),
            Start(Pack),
            Start(Look));

        Assert.True(failures.IsEmpty, string.Join("\n", failures));
        TestContext.Current.TestOutputHelper?.WriteLine($"library: {successes}, git: {gitSuccesses}, packs: {packs}, creations: {creations}");
        Assert.True(successes > 0 && gitSuccesses > 0 && packs > 0, $"{successes} {gitSuccesses} {packs}");
        var store = _sample.Open();
        var last = indexes[store.Find(Counter)!.TargetId!.Value];
        Assert.True(
            successes + gitSuccesses == last,
            $"{successes} + {gitSuccesses} updates, but the branch is at {last}:\n"
                + string.Join("\n", store.ReadLog(Counter).Select(e => $"{indexes.GetValueOrDefault(e.OldId, -1)} -> {indexes.GetValueOrDefault(e.NewId, -1)} {e.Message}")));
        Assert.Equal(ids[successes + gitSuccesses].ToString(), _sample.Git.Git("rev-parse", Counter));

        // The logs contain each move, in order.
        foreach (var name in new[] { "HEAD", Counter })
        {
            var moves = store.ReadLog(name).Reverse().SkipWhile(e => e.OldId != ids[0]).Select(e => (e.OldId, e.NewId)).ToList();
            Assert.Equal(ids.Take(moves.Count).Zip(ids.Skip(1)), moves);
            Assert.Equal(successes + gitSuccesses, moves.Count);
        }

        Assert.Empty(store.List("refs/heads/dir/temporary"));
        Assert.DoesNotContain(_sample.GetState().Keys, n => n.EndsWith(".lock", StringComparison.Ordinal));
        _sample.Git.Git("fsck", "--strict");

        Task Start(Action action) => Task.Factory.StartNew(
            () =>
            {
                try
                {
                    while (IsRunning())
                    {
                        action();
                    }
                }
                catch (Exception e)
                {
                    failures.Add(e.ToString());
                }
            },
            TestContext.Current.CancellationToken,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        int ReadIndex() => _sample.Store.Find(Counter) is { TargetId: { } id } ? indexes[id] : throw new InvalidOperationException("The branch has disappeared.");

        void IncrementWithLibrary()
        {
            var index = ReadIndex();
            if (index + 1 < ids.Count && TryUpdate(new ReferenceUpdate(Counter, ReferenceValue.To(ids[index + 1])) { Expected = ReferenceValue.To(ids[index]) }))
            {
                Interlocked.Increment(ref successes);
            }

            // Git waits longer and longer for a lock, and Windows needs a long time to start it: leave it a chance.
            Thread.Sleep(OperatingSystem.IsWindows() ? Random.Shared.Next(500) : 1);
        }

        void IncrementWithGit()
        {
            var index = ReadIndex();
            if (index + 1 < ids.Count && _sample.Git.TryRun("update-ref", Counter, ids[index + 1].ToString(), ids[index].ToString()).ExitCode == 0)
            {
                Interlocked.Increment(ref gitSuccesses);
            }
        }

        // Its directory appears and disappears with it. The value is never the same: "git pack-refs" itself loses a reference that is
        // deleted then created again with the same value between its two stages.
        void CreateAndDelete()
        {
            const string Name = "refs/heads/dir/temporary/x/y";
            var value = Interlocked.Increment(ref creations);
            if (value >= ids.Count
                || !TryUpdate(new ReferenceUpdate(Name, ReferenceValue.To(ids[value])) { Expected = ReferenceValue.To(ObjectId.Null(GitHashAlgorithm.Sha1)) }))
            {
                return;
            }

            do
            {
                if (_sample.Store.Find(Name)?.TargetId != ids[value])
                {
                    throw new InvalidOperationException("The new reference has disappeared.");
                }
            }
            while (!TryUpdate(new ReferenceUpdate(Name, null) { Expected = ReferenceValue.To(ids[value]) }));
        }

        void Pack()
        {
            if (_sample.Git.TryRun("pack-refs", "--all", "--prune").ExitCode == 0)
            {
                packs++;
            }
        }

        void Look()
        {
            var before = ReadIndex();
            var names = _sample.Store.List("refs/heads/").Select(r => r.Name.ToString()).ToList();
            if (!names.Contains(Counter) || !names.Contains("refs/heads/main") || !names.Contains("refs/heads/all") || ReadIndex() < before)
            {
                throw new InvalidOperationException("A reference has disappeared or has gone back.");
            }
        }

        bool TryUpdate(ReferenceUpdate update)
        {
            try
            {
                _sample.Store.Update([update], TestContext.Current.CancellationToken);
                return true;
            }
            catch (Exception e) when (e is GitLockedException or ReferenceChangedException)
            {
                return false;
            }
        }
    }

    public void Dispose() => _sample.Dispose();
}
