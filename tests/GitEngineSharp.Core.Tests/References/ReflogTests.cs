using GitEngineSharp.References;

namespace GitEngineSharp.Core.Tests.References;

public sealed class ReflogTests : IDisposable
{
    private readonly ReferenceSample _sample = new();

    [Fact]
    public void Log_written_by_Git_is_read()
    {
        _sample.Git.Environment["GIT_COMMITTER_DATE"] = "1600000000 -0230";
        _sample.Git.Environment["GIT_COMMITTER_NAME"] = "Zoé";
        _sample.Git.Git("update-ref", "-m", "from\n here: é ", "HEAD", "HEAD~2");
        _sample.Git.Git("update-ref", "refs/heads/main", "HEAD");
        Check();

        // The lines that Git ignores.
        var id = _sample.Ids[0];
        _sample.Write("logs/HEAD", File.ReadAllText(Path.Join(_sample.GitDirectory, "logs", "HEAD")) + $"""

            bad
            {id} {id}
            {id} {id} name <email> 0 +0000	no date
            {id} {id} name <email> 12 0000	no sign
            {id} {id} name <email> 12 +00	short
            {id} {id} name <a>b> 12 +0000	strange
            {id} {id} name email 12 +0000	no email
            {id} {id}  <> 12 +0000	empty
            {id} {id} name <email> 13 +0000
            {id} {id} name <email> 14 +0000 without a tab
            {id} {id} name <email> 15 +0000	unfinished
            """);
        Check();
    }

    [Fact]
    public void Log_larger_than_the_buffer_is_read()
    {
        var id = _sample.Ids[0];
        var random = new Random(1);
        var messages = Enumerable.Range(0, 300).Select(i => $"{i}-{new string('x', random.Next(i % 50 == 0 ? 50_000 : 200))}").ToList();
        _sample.Write("logs/refs/heads/main", string.Concat(messages.Select(m => $"{id} {id} n <e> 12 +0000\t{m}\n")));
        Assert.Equal(Enumerable.Reverse(messages), Read("refs/heads/main").Select(e => e.Message));

        _sample.Write("logs/refs/heads/main", new string('x', 3_000_000));
        Assert.Throws<GitInvalidDataException>(() => Read("refs/heads/main"));
        Assert.Empty(Read("refs/heads/none"));
    }

    [Fact]
    public void Only_existing_logs_are_used_in_a_bare_repository()
    {
        _sample.Git.Git("clone", "-q", "--bare", ".", "../bare");
        var bare = Path.Join(_sample.Git.Root, "bare");
        var store = _sample.Open(bare);
        Update(0);
        Assert.False(Directory.Exists(Path.Join(bare, "logs")));
        Directory.CreateDirectory(Path.Join(bare, "logs"));
        File.WriteAllText(Path.Join(bare, "logs", "HEAD"), "");
        Update(1);
        Assert.Equal("m", Assert.Single(store.ReadLog("HEAD")).Message);
        Assert.Empty(store.ReadLog("refs/heads/main"));

        void Update(int id) => store.Update(
            [new ReferenceUpdate("HEAD", ReferenceValue.To(_sample.Ids[id])) { Message = "m" }], TestContext.Current.CancellationToken);
    }

    public void Dispose() => _sample.Dispose();

    private List<ReflogEntry> Read(string name) => [.. _sample.Store.ReadLog(name)];

    private void Check()
    {
        foreach (var name in new[] { "HEAD", "refs/heads/main" })
        {
            Assert.Equal(
                _sample.Git.Git("reflog", "show", "--format=%H|%gn|%ge|%gs", name, "--"),
                string.Join('\n', Read(name).Select(e => $"{e.NewId}|{e.Committer.Name}|{e.Committer.Email}|{e.Message}")));
        }

        Assert.Equal(
            _sample.Git.Git("reflog", "show", "--date=raw", "--format=%gd", "HEAD", "--"),
            string.Join('\n', Read("HEAD").Select(e => $"HEAD@{{{e.Committer.UnixTimeSeconds} {(e.Committer.OffsetMinutes < 0 ? '-' : '+')}{Math.Abs(e.Committer.OffsetMinutes) / 60:00}{Math.Abs(e.Committer.OffsetMinutes) % 60:00}}}")));
    }
}
