namespace GitEngineSharp.Files;

/// <summary>The files of objects and packs: they never change, and only appear under their final name once they are complete.</summary>
internal static class ReadOnlyFile
{
    /// <summary>Creates a file, which no one can change once it is closed.</summary>
    /// <param name="path">A path that does not exist.</param>
    /// <param name="options">Options of the file.</param>
    public static FileStream Create(string path, FileOptions options = FileOptions.None)
    {
        var settings = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite, Share = FileShare.Read, Options = options };
        if (!OperatingSystem.IsWindows())
        {
            settings.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
        }

        return new FileStream(path, settings);
    }

    /// <summary>Gives a file its final name. If another thread or program has already written the same file, that one is kept.</summary>
    public static void Install(string temporary, string path)
    {
        if (OperatingSystem.IsWindows())
        {
            File.SetAttributes(temporary, FileAttributes.ReadOnly);
        }

        try
        {
            File.Move(temporary, path, overwrite: false);
        }
        catch (IOException) when (File.Exists(path))
        {
        }
    }

    /// <summary>Deletes a temporary file, if it still exists.</summary>
    public static void Delete(string path)
    {
        if (File.Exists(path))
        {
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        }
    }
}
