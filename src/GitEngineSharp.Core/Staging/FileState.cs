namespace GitEngineSharp.Staging;

/// <summary>What is on the disk at some path.</summary>
/// <param name="Mode">What it is. On Windows, a file is never executable.</param>
/// <param name="Stamp">Its properties.</param>
internal readonly record struct FileState(GitFileMode Mode, FileStamp Stamp)
{
    /// <summary>Reads the state of a file, a directory or a symbolic link, which is not followed.</summary>
    /// <returns>The state, or null if there is nothing.</returns>
    public static FileState? Read(string path)
    {
        var file = new FileInfo(path);
        try
        {
            var mode = file.Attributes switch
            {
                (FileAttributes)(-1) => GitFileMode.None,
                var attributes when attributes.HasFlag(FileAttributes.ReparsePoint) && file.LinkTarget is not null => GitFileMode.SymbolicLink,
                var attributes when attributes.HasFlag(FileAttributes.Directory) => GitFileMode.Directory,
                _ => !OperatingSystem.IsWindows() && file.UnixFileMode.HasFlag(UnixFileMode.UserExecute) ? GitFileMode.Executable : GitFileMode.File,
            };
            return mode == GitFileMode.None ? null : new FileState(mode, FileStamp.Create(file, mode));
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            // The file has just been deleted.
            return null;
        }
    }
}
