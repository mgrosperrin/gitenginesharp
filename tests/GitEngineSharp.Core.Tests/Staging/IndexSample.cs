using GitEngineSharp.Configuration;
using GitEngineSharp.Repositories;
using GitEngineSharp.Staging;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.Staging;

/// <summary>What the tests of the index have in common.</summary>
internal static class IndexSample
{
    public static CancellationToken Token => TestContext.Current.CancellationToken;

    public static string GetIndexPath(this TestRepository git) => Path.Join(git.Path, ".git", "index");

    public static GitConfiguration GetConfiguration(this TestRepository git) =>
        new(new ConfigurationSources { GitDirectory = Path.Join(git.Path, ".git"), CommonDirectory = Path.Join(git.Path, ".git") });

    public static IndexFile OpenIndex(this TestRepository git, GitHashAlgorithm algorithm = GitHashAlgorithm.Sha1) =>
        new(git.GetIndexPath(), algorithm) { Settings = IndexSettings.Read(git.GetConfiguration()) };

    public static LooseObjectStore OpenObjects(this TestRepository git, GitHashAlgorithm algorithm = GitHashAlgorithm.Sha1) =>
        new(Path.Join(git.Path, ".git", "objects"), algorithm) { Options = new LooseObjectOptions() };

    public static StagingIndex Parse(byte[] content, GitHashAlgorithm algorithm = GitHashAlgorithm.Sha1) =>
        IndexReader.Read(content, algorithm, DateTime.UnixEpoch, Token);

    public static byte[] Write(StagingIndex index, int? version = null, bool skipsHash = false)
    {
        using var stream = new MemoryStream();
        IndexWriter.Write(stream, index, version ?? index.Version ?? 2, skipsHash, Token);
        return stream.ToArray();
    }

    public static void Change(this IndexFile file, Action<StagingIndex> change)
    {
        using var locked = file.Lock(Token);
        change(locked.Index);
        locked.Commit(Token);
    }

    public static void WriteFile(this TestRepository git, string path, string content)
    {
        var file = Path.Join(git.Path, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
    }
}
