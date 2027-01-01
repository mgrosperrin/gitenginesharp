using GitEngineSharp.Merging;

namespace GitEngineSharp.Diff;

/// <summary>What a merge knows about the renames of one side, to find the useful ones faster.</summary>
/// <param name="isNeeded">
/// Tells whether it is useful to know where a deleted file went. The others are only used if a new file has the same content.
/// </param>
/// <param name="removedDirectories">The directories that this side no longer has.</param>
internal sealed class RenameHints(Func<GitPath, bool> isNeeded, IReadOnlySet<GitPath> removedDirectories)
{
    private readonly Dictionary<GitPath, Dictionary<GitPath, int>> _newDirectories = [];

    public bool IsNeeded(GitPath path) => isNeeded(path);

    /// <summary>Remembers where a file went: those of the same directory probably went with it.</summary>
    public void Add(GitPath oldPath, GitPath newPath)
    {
        var move = (Old: oldPath.GetDirectory(), New: newPath.GetDirectory());
        foreach (var (oldDirectory, newDirectory) in DirectoryRenames.GetMovesAbove(move.Old, move.New).Prepend(move))
        {
            if (removedDirectories.Contains(oldDirectory))
            {
                if (!_newDirectories.TryGetValue(oldDirectory, out var counts))
                {
                    _newDirectories.Add(oldDirectory, counts = []);
                }

                counts[newDirectory] = counts.GetValueOrDefault(newDirectory) + 1;
            }
        }
    }

    /// <summary>Guesses the new path of a deleted file, from the known renames.</summary>
    public GitPath? GuessNewPath(GitPath path)
    {
        if (!_newDirectories.TryGetValue(path.GetDirectory(), out var counts))
        {
            return null;
        }

        var directory = counts.MaxBy(c => c.Value).Key;
        var name = path.GetName();
        return directory.IsEmpty ? name : new GitPath((byte[])[.. directory.Bytes, (byte)'/', .. name.Bytes]);
    }
}
