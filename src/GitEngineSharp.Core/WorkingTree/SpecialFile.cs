using GitEngineSharp.Files;

namespace GitEngineSharp.WorkingTree;

/// <summary>Recognizes pipes, sockets and devices. Git does not track them, and opening a pipe could block forever.</summary>
internal static class SpecialFile
{
    /// <summary>Whether a file, which is not a symbolic link, is a special one. False if it no longer exists.</summary>
    public static bool IsSpecial(string path)
    {
        try
        {
            // Among the others, only an empty file has no length.
            return new FileInfo(path).Length == 0 && !FileOwner.IsOrdinaryFile(path) && File.Exists(path);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            // Only an ordinary file is opened to be examined.
            return false;
        }
        catch (IOException) when (File.Exists(path))
        {
            // A socket cannot even be examined.
            return true;
        }
    }
}
