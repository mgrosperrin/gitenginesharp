namespace GitEngineSharp.Fetching;

/// <summary>The directory of a clone. Unless <see cref="Keep"/> is called, what was created is deleted, and nothing else.</summary>
internal sealed class NewDirectory : IDisposable
{
    private readonly string _gitDirectory;

    /// <summary>The directories that did not exist, the deepest first, except the one of the repository.</summary>
    private readonly List<string> _parents = [];
    private bool _hadGitDirectory;
    private bool _isCreated;
    private bool _isKept;

    /// <param name="path">The directory of the clone.</param>
    /// <param name="isBare">Whether the repository is the directory itself, instead of ".git".</param>
    /// <exception cref="GitException">There is already something.</exception>
    public NewDirectory(string path, bool isBare)
    {
        FullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (File.Exists(FullPath) || (Directory.Exists(FullPath) && Directory.EnumerateFileSystemEntries(FullPath).Any()))
        {
            throw new GitException($"'{FullPath}' already exists and is not an empty directory.");
        }

        _gitDirectory = isBare ? FullPath : Path.Join(FullPath, ".git");
    }

    public string FullPath { get; }

    /// <summary>Creates the repository.</summary>
    /// <param name="create">Must fail without a trace if there is already something in the directory of the repository.</param>
    public void Create(Action create)
    {
        _hadGitDirectory = Directory.Exists(_gitDirectory);
        for (var parent = Path.GetDirectoryName(_gitDirectory); parent is not null && !Directory.Exists(parent); parent = Path.GetDirectoryName(parent))
        {
            _parents.Add(parent);
        }

        create();
        _isCreated = true;
    }

    public void Keep() => _isKept = true;

    public void Dispose()
    {
        if (_isKept)
        {
            return;
        }

        if (_isCreated && Directory.Exists(_gitDirectory))
        {
            Clear(_gitDirectory);
            if (!_hadGitDirectory)
            {
                Directory.Delete(_gitDirectory);
            }
        }

        // Someone else can have written something there in the meantime.
        try
        {
            foreach (var parent in _parents.Where(Directory.Exists).TakeWhile(p => !Directory.EnumerateFileSystemEntries(p).Any()))
            {
                Directory.Delete(parent);
            }
        }
        catch (IOException)
        {
            // This has just happened. The cause of the failure of the clone matters more.
        }
    }

    private static void Clear(string directory)
    {
        if (OperatingSystem.IsWindows())
        {
            // Windows does not delete the files that are read-only, such as the packs.
            foreach (var file in new DirectoryInfo(directory).EnumerateFiles("*", SearchOption.AllDirectories).Where(f => f.IsReadOnly && f.LinkTarget is null))
            {
                file.IsReadOnly = false;
            }
        }

        foreach (var item in new DirectoryInfo(directory).EnumerateFileSystemInfos())
        {
            // The target of a link stays.
            if (item is DirectoryInfo { LinkTarget: null } child)
            {
                child.Delete(recursive: true);
            }
            else
            {
                item.Delete();
            }
        }
    }
}
