using System.Globalization;
using System.Text;
using GitEngineSharp.Configuration;
using GitEngineSharp.Packs;
using GitEngineSharp.Repositories;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.Diff;

/// <summary>Trees made in a repository on the disk, compared by Git and by GitEngineSharp.</summary>
internal sealed class TreeSample : IDisposable
{
    public TreeSample(GitHashAlgorithm algorithm = GitHashAlgorithm.Sha1)
    {
        Git = new TestRepository(algorithm);
        var directory = Path.Join(Git.Path, ".git");
        var configuration = new GitConfiguration(new ConfigurationSources { GitDirectory = directory, CommonDirectory = directory });
        Repository = new GitRepository(new DiskObjectStore(directory, algorithm, DiskObjectOptions.Read(configuration), PackLimits.Default));
    }

    public TestRepository Git { get; }

    public GitRepository Repository { get; }

    /// <summary>Creates trees that are complete: each of them gives all its files.</summary>
    public ObjectId[] Create(IEnumerable<IReadOnlyDictionary<string, TestFile>> trees) => Create(trees.Select(t => new TestCommit(t)));

    /// <summary>Creates commits, each of them one second after the previous one.</summary>
    public ObjectId[] Create(IEnumerable<TestCommit> commits)
    {
        using var stream = new MemoryStream();
        var count = 0;
        foreach (var (tree, parents) in commits)
        {
            Write($"reset refs/heads/all\ncommit refs/heads/all\nmark :{++count}\ncommitter A <a@x> {1700000000 + count} +0000\ndata 1\nm\n");
            for (var i = 0; i < parents.Length; i++)
            {
                Write($"{(i == 0 ? "from" : "merge")} :{parents[i] + 1}\n");
            }

            Write("deleteall\n");
            foreach (var (path, (mode, content)) in tree)
            {
                if (mode == "160000")
                {
                    var length = Repository.HashAlgorithm == GitHashAlgorithm.Sha1 ? 40 : 64;
                    Write($"M {mode} {Encoding.Latin1.GetString(content).PadRight(length, '0')} {path}\n");
                    continue;
                }

                Write($"M {mode} inline {path}\ndata {content.Length}\n");
                stream.Write(content);
                Write("\n");
            }
        }

        var marks = Path.Combine(Git.Root, "marks");
        Git.GitWithInput(stream.ToArray(), "fast-import", "--quiet", "--force", $"--export-marks={marks}");
        var ids = new ObjectId[count];
        foreach (var parts in File.ReadLines(marks).Select(l => l.Split(' ')))
        {
            ids[int.Parse(parts[0][1..], CultureInfo.InvariantCulture) - 1] = ObjectId.Parse(parts[1]);
        }

        return ids;

        void Write(string text) => stream.Write(Encoding.UTF8.GetBytes(text));
    }

    /// <summary>What "git diff-tree -r --raw" writes for each pair.</summary>
    public string[] CompareWithGit(IEnumerable<(ObjectId Old, ObjectId New)> pairs, params string[] arguments)
    {
        var lines = pairs.Select(p => $"{GetTree(p.Old)} {GetTree(p.New)}\n").ToList();
        var output = Git.GitWithInput(
            Encoding.UTF8.GetBytes(string.Concat(lines)), ["-c", "core.quotePath=false", "diff-tree", "--stdin", "-r", "--raw", "--no-abbrev", .. arguments]) + "\n";

        // Git writes the IDs of the trees before their differences.
        var results = new string[lines.Count];
        for (var i = 0; i < results.Length; i++)
        {
            Assert.StartsWith(lines[i], output, StringComparison.Ordinal);
            output = output[lines[i].Length..];
            var end = output.Length == 0 || output[0] != ':' ? 0 : output.Split('\n').TakeWhile(l => l.StartsWith(':')).Sum(l => l.Length + 1);
            results[i] = output[..end];
            output = output[end..];
        }

        return results;
    }

    public string Compare(ObjectId? old, ObjectId? @new, GitDiffOptions? options = null) =>
        Format(Repository.GetChanges(old, @new, options, TestContext.Current.CancellationToken));

    /// <summary>The format of "git diff-tree --raw".</summary>
    public string Format(IEnumerable<GitFileChange> changes)
    {
        var none = new GitFileVersion(default, GitFileMode.None, ObjectId.Null(Repository.HashAlgorithm));
        return string.Concat(changes.Select(change =>
        {
            var (old, @new) = (change.Old ?? none, change.New ?? none);
            var from = change.Similarity is { } similarity ? $"{similarity:000}\t{old.Path}" : "";
            return $":{GetMode(old)} {GetMode(@new)} {old.Id} {@new.Id} {change.Kind.ToString()[0]}{from}\t{change.Path}\n";
        }));

        static string GetMode(GitFileVersion version) => Convert.ToString((int)version.Mode, 8).PadLeft(6, '0');
    }

    public void Dispose()
    {
        Repository.Dispose();
        Git.Dispose();
    }

    private ObjectId GetTree(ObjectId commit) => Repository.ReadCommit(commit, TestContext.Current.CancellationToken).TreeId;
}

/// <summary>A file of a tree, with its mode in octal. The content of a submodule is the ID of its commit.</summary>
internal sealed record TestFile(string Mode, byte[] Content)
{
    public static implicit operator TestFile(string content) => new("100644", Encoding.UTF8.GetBytes(content));
}

/// <summary>A commit to create.</summary>
/// <param name="Files">All its files.</param>
/// <param name="Parents">The positions of its parents among the created commits.</param>
internal sealed record TestCommit(IReadOnlyDictionary<string, TestFile> Files, params int[] Parents);
