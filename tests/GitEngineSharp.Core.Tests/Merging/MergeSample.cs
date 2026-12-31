using System.Text;
using GitEngineSharp.Core.Tests.Diff;

namespace GitEngineSharp.Core.Tests.Merging;

/// <summary>Commits made in a repository on the disk, merged by Git and by GitEngineSharp.</summary>
internal sealed class MergeSample(GitHashAlgorithm algorithm = GitHashAlgorithm.Sha1) : IDisposable
{
    private const string Content = "CONFLICT (contents)";
    private const string FileInTheWay = "CONFLICT (file/directory): ";

    public TreeSample Trees { get; } = new(algorithm);

    public GitRepository Repository => Trees.Repository;

    public ObjectId[] Create(IEnumerable<TestCommit> commits) => Trees.Create(commits);

    /// <summary>Merges each pair with "git merge-tree". Without a base, Git looks for it in the history.</summary>
    /// <param name="merges">What to merge.</param>
    /// <param name="settings">The settings, and the options that start with a hyphen.</param>
    public MergeSummary[] MergeWithGit(IEnumerable<(ObjectId? Base, ObjectId Ours, ObjectId Theirs)> merges, params string[] settings)
    {
        var input = string.Concat(merges.Select(m => m.Base is { } @base ? $"{@base} -- {m.Ours} {m.Theirs}\n" : $"{m.Ours} {m.Theirs}\n"));
        var output = Encoding.UTF8.GetString(Trees.Git.Run(
            Encoding.ASCII.GetBytes(input), [.. settings.Where(c => c[0] != '-').SelectMany(c => new[] { "-c", c }), "merge-tree", "--stdin", "--allow-unrelated-histories", .. settings.Where(c => c[0] == '-')]));
        var fields = new Queue<string>(output.Split('\0'));
        var results = new List<MergeSummary>();
        while (fields.Count > 1)
        {
            var isClean = fields.Dequeue().TrimStart('\n') == "1";
            var tree = fields.Dequeue();
            var files = new List<string>();
            while (fields.Peek().Length > 0)
            {
                files.Add(fields.Dequeue());
            }

            fields.Dequeue();
            var messages = new List<string>();
            while (!isClean && int.TryParse(fields.Peek(), out var count) && count > 0)
            {
                fields.Dequeue();
                var paths = Enumerable.Range(0, count).Select(_ => fields.Dequeue()).ToList();
                var kind = fields.Dequeue();
                messages.Add($"{kind}: {paths[0]}");
                fields.Dequeue();
            }

            if (!isClean)
            {
                fields.Dequeue();
            }

            results.Add(new MergeSummary(tree, isClean, files, [.. messages.Where(IsConflict).Order(StringComparer.Ordinal)]));

            // Git also reports a file in the way of a directory when it is finally deleted: then, there is nothing to decide. And it says twice
            // that a binary file has a conflict.
            bool IsConflict(string message) =>
                message.StartsWith("CONFLICT", StringComparison.Ordinal)
                && !(message.StartsWith(Content, StringComparison.Ordinal) && messages.Exists(m => m == $"CONFLICT (binary){message[Content.Length..]}" || (m.StartsWith("CONFLICT (submodule", StringComparison.Ordinal) && m.EndsWith($"){message[Content.Length..]}", StringComparison.Ordinal))))
                && (!message.StartsWith(FileInTheWay, StringComparison.Ordinal)
                    || files.Exists(f => f.EndsWith($"\t{message[FileInTheWay.Length..]}", StringComparison.Ordinal)));
        }

        return [.. results];
    }

    /// <summary>Lists the files of a merged tree, with all their directories.</summary>
    public static IEnumerable<(string Path, GitTreeEntry Entry)> ListFiles(GitRepository repository, GitTreeMerge merge)
    {
        var created = merge.Tree.Objects.ToDictionary(o => o.Id);
        return List(merge.TreeId, "");

        IEnumerable<(string, GitTreeEntry)> List(ObjectId id, string prefix)
        {
            var tree = created.TryGetValue(id, out var source) ? GitTree.Parse(source.Memory!.Value) : repository.ReadTree(id);
            return tree.Entries.SelectMany(e => e.Mode == GitFileMode.Directory ? List(e.Id, $"{prefix}{e.Name}/") : [($"{prefix}{e.Name}", e)]);
        }
    }

    /// <summary>What a merge gives, in the same form as for Git.</summary>
    public static MergeSummary Summarize(GitTreeMerge merge) => new(
        merge.TreeId.ToString(),
        merge.IsClean,
        [.. merge.ConflictedFiles.SelectMany(f => new[] { f.Base, f.Ours, f.Theirs }.Select((v, i) => (Version: v, Stage: i + 1))
            .Where(v => v.Version is not null)
            .Select(v => $"{Convert.ToString((int)v.Version!.Value.Mode, 8)} {v.Version!.Value.Id} {v.Stage}\t{f.Path}"))],
        [.. merge.Conflicts.Select(c => $"{GetName(c.Kind)}: {c.Path}").Order(StringComparer.Ordinal)]);

    public void Dispose() => Trees.Dispose();

    private static string GetName(GitTreeConflictKind kind) => kind switch
    {
        GitTreeConflictKind.Content => "CONFLICT (contents)",
        GitTreeConflictKind.Binary => "CONFLICT (binary)",
        GitTreeConflictKind.ModifiedAndDeleted => "CONFLICT (modify/delete)",
        GitTreeConflictKind.RenamedAndDeleted => "CONFLICT (rename/delete)",
        GitTreeConflictKind.RenamedTwice => "CONFLICT (rename/rename)",
        GitTreeConflictKind.RenamedToSamePath => "CONFLICT (rename involved in collision)",
        GitTreeConflictKind.FileAndDirectory => "CONFLICT (file/directory)",
        GitTreeConflictKind.DifferentTypes => "CONFLICT (distinct modes)",
        GitTreeConflictKind.Submodule => "CONFLICT (submodule not initialized)",
        GitTreeConflictKind.DirectoryRenameToConfirm => "CONFLICT (directory rename suggested)",
        GitTreeConflictKind.DirectoryRenameBlocked => "CONFLICT (file in way of directory rename)",
        GitTreeConflictKind.DirectoryRenameToSamePath => "CONFLICT(directory rename collision)",
        GitTreeConflictKind.DirectorySplit => "CONFLICT(directory rename unclear split)",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };
}

/// <summary>What must be the same for Git and GitEngineSharp.</summary>
internal sealed record MergeSummary(string Tree, bool IsClean, IReadOnlyList<string> Files, IReadOnlyList<string> Conflicts)
{
    public override string ToString() => $"{Tree} {IsClean}\n  {string.Join("\n  ", Files)}\n  {string.Join("\n  ", Conflicts)}";
}
