using System.Text;
using GitEngineSharp.Files;
using GitEngineSharp.Repositories;

namespace GitEngineSharp.WorkingTree;

/// <summary>Finds the operations in progress from the files that Git and this library leave in the directory of the worktree.</summary>
internal static class OperationFinder
{
    private const int MaxCommandLength = 4096;

    public static GitOperations Find(RepositoryLocation location)
    {
        var operations = GitOperations.None;
        Add("MERGE_HEAD", GitOperations.Merge);
        if (Exists("rebase-apply"))
        {
            // Both commands use the same directory.
            operations |= Exists("rebase-apply/applying") ? GitOperations.ApplyMailbox : GitOperations.Rebase;
        }
        else
        {
            Add("rebase-merge", GitOperations.Rebase);
        }

        if (operations == GitOperations.None)
        {
            // The others use this file too, for the commit that is in conflict.
            Add("CHERRY_PICK_HEAD", GitOperations.CherryPick);
        }

        Add("REVERT_HEAD", GitOperations.Revert);
        Add("BISECT_LOG", GitOperations.Bisect);

        // Between two commits of a series, only the list of the next ones shows the operation.
        return operations | ReadSequence(Path.Join(location.GitDirectory, "sequencer", "todo"));

        void Add(string name, GitOperations operation) => operations |= Exists(name) ? operation : GitOperations.None;

        bool Exists(string name) => Path.Exists(Path.Join(location.GitDirectory, name));
    }

    private static GitOperations ReadSequence(string path)
    {
        if (!File.Exists(path))
        {
            return GitOperations.None;
        }

        FileOwner.ThrowIfNotOrdinaryFile(path);
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buffer = new byte[MaxCommandLength];
        var text = Encoding.UTF8.GetString(buffer.AsSpan(0, file.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false)));
        return text.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() switch
        {
            "pick" or "p" => GitOperations.CherryPick,
            "revert" => GitOperations.Revert,
            _ => GitOperations.None,
        };
    }
}
