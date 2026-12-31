namespace GitEngineSharp.Files;

/// <summary>
/// Creates the directories of a file, and removes those that became empty. Other programs do the same at any time: what was there a moment
/// ago can be missing, and the reverse.
/// </summary>
internal static class EmptyDirectories
{
    private const int MaxAttempts = 20;

    /// <summary>Creates a file in a directory, which is created if necessary, even if other programs keep removing it.</summary>
    /// <param name="directory">The directory.</param>
    /// <param name="permissions">The permissions of new directories, or null for the default ones.</param>
    /// <param name="create">Creates the file.</param>
    /// <exception cref="IOException">A file is in the way of a directory, or the file cannot be created.</exception>
    public static T CreateFile<T>(string directory, SharedPermissions? permissions, Func<T> create)
    {
        for (var i = 1; ; i++)
        {
            try
            {
                Create(directory, permissions);
                return create();
            }
            catch (IOException) when (i < MaxAttempts)
            {
                // The errors differ according to the moment when the directory disappears. Those that have another cause will happen again.
            }
            catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows() && i < MaxAttempts)
            {
                // Windows refuses access to a directory that is being deleted, until all the programs have closed it.
                Thread.Sleep(i * 5);
            }
        }
    }

    /// <summary>Removes a directory if it only contains empty directories. Otherwise, removes those of them that it can.</summary>
    /// <returns>Whether the directory is no longer there.</returns>
    public static bool Remove(string path)
    {
        // Deleting a link would succeed, even if its target is not empty.
        if (new FileInfo(path).LinkTarget is not null)
        {
            return false;
        }

        try
        {
            var isEmpty = true;
            foreach (var item in new DirectoryInfo(path).EnumerateFileSystemInfos())
            {
                isEmpty &= item is DirectoryInfo && Remove(item.FullName);
            }

            if (isEmpty)
            {
                Directory.Delete(path);
            }

            return isEmpty;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Removes the parents of a file as long as they are empty.</summary>
    /// <param name="path">The file, which no longer exists.</param>
    /// <param name="count">The maximum number of directories to remove.</param>
    public static void RemoveParents(string path, int count)
    {
        for (var directory = Path.GetDirectoryName(path); count > 0 && directory is not null; directory = Path.GetDirectoryName(directory))
        {
            if (new FileInfo(directory).LinkTarget is not null)
            {
                return;
            }

            try
            {
                Directory.Delete(directory);
            }
            catch (DirectoryNotFoundException)
            {
                // Its own parent can still be there.
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return;
            }

            count--;
        }
    }

    private static void Create(string path, SharedPermissions? permissions)
    {
        var missing = new Stack<string>();
        for (var current = path; current is not null && !Directory.Exists(current); current = Path.GetDirectoryName(current))
        {
            missing.Push(current);
        }

        while (missing.TryPop(out var directory))
        {
            Directory.CreateDirectory(directory);
            permissions?.Apply(directory);
        }
    }
}
