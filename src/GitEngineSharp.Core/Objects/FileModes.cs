namespace GitEngineSharp.Objects;

internal static class FileModes
{
    /// <summary>Whether this is a regular file, executable or not.</summary>
    public static bool IsRegular(this GitFileMode mode) => mode is GitFileMode.File or GitFileMode.Executable;

    /// <summary>Whether two modes designate the same type of thing: a file, a symbolic link, a submodule or a directory.</summary>
    public static bool HasSameType(this GitFileMode mode, GitFileMode other) => mode == other || (mode.IsRegular() && other.IsRegular());
}
