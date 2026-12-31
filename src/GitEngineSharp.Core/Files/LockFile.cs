namespace GitEngineSharp.Files;

/// <summary>
/// Replaces a file like Git: the new content is written to "name.lock", whose existence prevents any other program from changing the file,
/// then takes the place of the file at once. Without <see cref="Commit"/>, the file is left as it is.
/// </summary>
internal sealed class LockFile : IDisposable
{
    private readonly string _path;
    private readonly string _lockPath;
    private bool _isOpen = true;

    /// <param name="path">The file to replace, which may not exist. If it is a symbolic link, its target is replaced.</param>
    /// <exception cref="GitLockedException">The file is already locked.</exception>
    public LockFile(string path)
    {
        var file = new FileInfo(path);
        _path = file.LinkTarget is null ? file.FullName : file.ResolveLinkTarget(returnFinalTarget: true)!.FullName;
        _lockPath = _path + ".lock";
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.Read | FileShare.Delete };
        UnixFileMode? mode = null;
        if (!OperatingSystem.IsWindows() && File.Exists(_path))
        {
            // The file can be private because it contains a password: the new one must never be readable, even for a moment.
            mode = File.GetUnixFileMode(_path);
            options.UnixCreateMode = mode.Value & (UnixFileMode)0x1FF;
        }

        try
        {
            Content = new FileStream(_lockPath, options);
        }
        catch (IOException e) when (File.Exists(_lockPath))
        {
            throw new GitLockedException(
                $"'{_path}' is locked: '{_lockPath}' already exists. If no program is using the repository, delete this file.", e);
        }

        if (!OperatingSystem.IsWindows() && mode is { } original)
        {
            File.SetUnixFileMode(_lockPath, original);
        }
    }

    /// <summary>The new content of the file.</summary>
    public FileStream Content { get; }

    /// <summary>Puts the new content in place, and unlocks the file.</summary>
    public void Commit()
    {
        Content.Dispose();
        File.Move(_lockPath, _path, overwrite: true);
        _isOpen = false;
    }

    public void Dispose()
    {
        if (_isOpen)
        {
            _isOpen = false;
            Content.Dispose();
            File.Delete(_lockPath);
        }
    }
}
