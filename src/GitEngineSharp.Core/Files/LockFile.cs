namespace GitEngineSharp.Files;

/// <summary>
/// Replaces a file like Git: the new content is written to "name.lock", whose existence prevents any other program from changing the file,
/// then takes the place of the file at once. Without <see cref="Commit"/>, the file is left as it is.
/// </summary>
internal sealed class LockFile : IDisposable
{
    private const int MaxDelay = 50;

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

        Content = Create(_lockPath, options) ?? throw CreateLockedException(_path);
        if (!OperatingSystem.IsWindows() && mode is { } original)
        {
            File.SetUnixFileMode(_lockPath, original);
        }
    }

    private LockFile(string path, FileStream content)
    {
        _path = path;
        _lockPath = path + ".lock";
        Content = content;
    }

    /// <summary>The new content of the file.</summary>
    public FileStream Content { get; }

    /// <summary>
    /// Locks a file, waiting for other programs if needed. Unlike the constructor, replaces a symbolic link itself and ignores the
    /// permissions of the previous file.
    /// </summary>
    /// <param name="path">The file to lock, which may not exist.</param>
    /// <param name="timeout">How long to wait, in milliseconds, or a negative number to wait without limit.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <exception cref="GitLockedException">The file is still locked after this time.</exception>
    /// <exception cref="DirectoryNotFoundException">The directory does not exist.</exception>
    /// <exception cref="FileNotFoundException">The directory has just been removed.</exception>
    public static LockFile Wait(string path, long timeout, CancellationToken cancellationToken)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.Read | FileShare.Delete };
        var start = Environment.TickCount64;
        for (var maxDelay = 2; ; maxDelay = Math.Min(2 * maxDelay, MaxDelay))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (FileRetry.Run(() => Create(path + ".lock", options)) is { } content)
            {
                return new LockFile(path, content);
            }

            var elapsed = Environment.TickCount64 - start;
            if (timeout >= 0 && elapsed >= timeout)
            {
                throw CreateLockedException(path);
            }

            // Different delays prevent several programs from always trying at the same time.
            var delay = Random.Shared.Next(1, maxDelay + 1);
            cancellationToken.WaitHandle.WaitOne(timeout < 0 ? delay : (int)Math.Min(delay, timeout - elapsed));
        }
    }

    /// <summary>Puts the new content in place, and unlocks the file.</summary>
    public void Commit()
    {
        Content.Dispose();
        FileRetry.Run(() => File.Move(_lockPath, _path, overwrite: true));
        _isOpen = false;
    }

    public void Dispose()
    {
        if (_isOpen)
        {
            _isOpen = false;
            Content.Dispose();
            FileRetry.Run(() => File.Delete(_lockPath));
        }
    }

    private static GitLockedException CreateLockedException(string path) =>
        new($"'{path}' is locked: '{path}.lock' already exists. If no program is using the repository, delete this file.");

    /// <summary>Creates the lock, or returns null if it already exists.</summary>
    private static FileStream? Create(string lockPath, FileStreamOptions options)
    {
        try
        {
            return new FileStream(lockPath, options);
        }
        catch (IOException e) when (IsAlreadyThere(e))
        {
            return null;
        }
        catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows() && File.Exists(lockPath))
        {
            // Another program is deleting it.
            return null;
        }
    }

    /// <summary>Whether a file could not be created because it exists. It may no longer exist: checking it now would prove nothing.</summary>
    private static bool IsAlreadyThere(IOException error)
    {
        const int UnixCode = 17;
        const int WindowsCode = unchecked((int)0x80070050);
        return error.HResult == (OperatingSystem.IsWindows() ? WindowsCode : UnixCode);
    }
}
