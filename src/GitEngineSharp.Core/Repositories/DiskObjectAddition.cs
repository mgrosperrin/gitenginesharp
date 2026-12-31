using System.Text;
using GitEngineSharp.Files;

namespace GitEngineSharp.Repositories;

/// <summary>What protects new objects until references designate them: the lock of the file "shallow", and one ".keep" file per pack.</summary>
/// <param name="shallowPath">The file "shallow".</param>
/// <param name="permissions">The permissions of a shared repository, or null for the default ones.</param>
internal sealed class DiskObjectAddition(string shallowPath, SharedPermissions? permissions) : IObjectAddition
{
    private const int Timeout = 1000;

    private readonly List<string> _keepPaths = [];
    private LockFile? _lock;
    private bool _isEmpty;

    /// <summary>Locks the file "shallow" and prepares its new content.</summary>
    /// <param name="expected">The IDs that it must contain.</param>
    /// <param name="shallow">The new ones.</param>
    /// <param name="read">Reads the file.</param>
    /// <param name="cancellationToken">Stops waiting for another program.</param>
    /// <exception cref="GitLockedException">Another program is changing the file.</exception>
    /// <exception cref="GitException">The file does not contain what was expected.</exception>
    public void LockShallow(
        IReadOnlySet<ObjectId> expected, IReadOnlySet<ObjectId> shallow, Func<IReadOnlySet<ObjectId>> read, CancellationToken cancellationToken)
    {
        _lock = LockFile.Wait(shallowPath, Timeout, cancellationToken);
        if (!read().SetEquals(expected))
        {
            throw new GitException("Another program has changed the limits of the history (the file \"shallow\") in the meantime. Try again.");
        }

        _isEmpty = shallow.Count == 0;
        _lock.Content.Write(Encoding.ASCII.GetBytes(string.Concat(shallow.Select(id => $"{id}\n").Order(StringComparer.Ordinal))));
        _lock.Content.Flush(flushToDisk: true);
        _lock.Content.Dispose();
        permissions?.Apply(shallowPath + ".lock");
    }

    /// <summary>Takes charge of a ".keep" file.</summary>
    public void AddKeepFile(string path) => _keepPaths.Add(path);

    public void ApplyShallow()
    {
        if (_isEmpty)
        {
            // As in Git, a complete history has no such file.
            FileRetry.Run(() => File.Delete(shallowPath));
        }
        else
        {
            _lock?.Commit();
        }
    }

    public void Dispose()
    {
        _lock?.Dispose();
        foreach (var path in _keepPaths)
        {
            FileRetry.Run(() => File.Delete(path));
        }

        _keepPaths.Clear();
    }
}
