namespace GitEngineSharp.Files;

/// <summary>
/// Windows refuses to open, replace or delete a file while another program uses it in some ways, which does not last. The operation is then
/// tried again.
/// </summary>
internal static class FileRetry
{
    private const int MaxAttempts = 10;

    /// <summary>Opens a file that another program can replace or delete at any time. What was opened can still be read.</summary>
    public static FileStream OpenRead(string path, int bufferSize = 4096) =>
        Run(() => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize));

    public static void Run(Action action) => Run(() =>
    {
        action();
        return true;
    });

    public static T Run<T>(Func<T> function)
    {
        for (var i = 1; ; i++)
        {
            try
            {
                return function();
            }
            catch (Exception e) when (OperatingSystem.IsWindows()
                && i < MaxAttempts
                && e is (IOException or UnauthorizedAccessException) and not (FileNotFoundException or DirectoryNotFoundException))
            {
                Thread.Sleep(i * 10);
            }
        }
    }
}
