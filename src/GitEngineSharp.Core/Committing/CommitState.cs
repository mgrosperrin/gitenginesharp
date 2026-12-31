using System.Text;
using GitEngineSharp.Configuration;
using GitEngineSharp.Files;
using GitEngineSharp.Objects;
using GitEngineSharp.Repositories;

namespace GitEngineSharp.Committing;

/// <summary>What an operation in progress, such as a merge, has left for the next commit.</summary>
internal sealed class CommitState
{
    private const int MaxLength = 64 * 1024 * 1024;
    private const string MergeHead = "MERGE_HEAD";
    private const string CherryPickHead = "CHERRY_PICK_HEAD";
    private const string RevertHead = "REVERT_HEAD";

    private readonly string _directory;

    /// <exception cref="GitInvalidDataException">A file is invalid.</exception>
    public CommitState(RepositoryLocation location, GitHashAlgorithm algorithm)
    {
        _directory = location.GitDirectory;
        MergeIds = ReadIds(MergeHead, algorithm);
        CherryPickId = ReadIds(CherryPickHead, algorithm) is [var id, ..] ? id : null;
        ReducesParents = ReadText("MERGE_MODE") != "no-ff";

        // After "git merge --squash", a conflict can add a second text.
        var (squash, merge) = (ReadText("SQUASH_MSG"), ReadText("MERGE_MSG"));
        Message = squash is null && merge is null ? null : squash + merge;
    }

    /// <summary>The commits or annotated tags being merged, or nothing if there is no merge in progress.</summary>
    public IReadOnlyList<ObjectId> MergeIds { get; }

    /// <summary>The commit being cherry-picked, whose author is kept, or null.</summary>
    public ObjectId? CherryPickId { get; }

    /// <summary>Whether a parent that is an ancestor of another one is left out.</summary>
    public bool ReducesParents { get; }

    /// <summary>The message that the operation has prepared, or null.</summary>
    public string? Message { get; }

    /// <summary>The changes that "git merge --autostash" must bring back after the commit, or null.</summary>
    public static string? FindAutostash(RepositoryLocation location) =>
        Path.Join(location.GitDirectory, "MERGE_AUTOSTASH") is var path && File.Exists(path) ? path : null;

    /// <summary>Writes the file in which Git leaves the last message.</summary>
    public void WriteLastMessage(string message) => FileRetry.Run(() => File.WriteAllBytes(GetPath("COMMIT_EDITMSG"), GitText.StrictUtf8.GetBytes(message)));

    /// <summary>Deletes the files of the operation, which the commit has finished. "ORIG_HEAD" remains.</summary>
    public void Clear()
    {
        var isPicking = File.Exists(GetPath(CherryPickHead)) || File.Exists(GetPath(RevertHead));
        foreach (var name in new[] { CherryPickHead, RevertHead, MergeHead, "MERGE_MSG", "MERGE_MODE", "SQUASH_MSG", "AUTO_MERGE" })
        {
            FileRetry.Run(() => File.Delete(GetPath(name)));
        }

        // In a series, Git continues with the next commits.
        var sequencer = GetPath("sequencer");
        if (isPicking && ReadText("sequencer/todo") is { } todo && todo.IndexOf('\n', StringComparison.Ordinal) is var end && (end < 0 || end == todo.Length - 1))
        {
            FileRetry.Run(() => Directory.Delete(sequencer, recursive: true));
        }
    }

    private string GetPath(string name) => Path.Join(_directory, name);

    private string? ReadText(string name)
    {
        var path = GetPath(name);
        if (!File.Exists(path))
        {
            return null;
        }

        FileOwner.ThrowIfNotOrdinaryFile(path);
        return ConfigurationLoader.ReadFile(path, MaxLength) is { } content ? GitText.Decode(content, null) : null;
    }

    private List<ObjectId> ReadIds(string name, GitHashAlgorithm algorithm)
    {
        var ids = new List<ObjectId>();
        foreach (var line in ReadText(name)?.Split('\n', StringSplitOptions.RemoveEmptyEntries) ?? [])
        {
            ids.Add(ObjectId.TryParse(line.AsSpan().TrimEnd('\r'), out var id) && id.Algorithm == algorithm
                ? id
                : throw new GitInvalidDataException($"The file '{name}' is corrupted."));
        }

        return ids;
    }
}
