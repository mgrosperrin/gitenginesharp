using System.Buffers;
using System.Text;
using GitEngineSharp.Configuration;

namespace GitEngineSharp.Repositories;

/// <summary>The directories of a repository on the disk.</summary>
/// <param name="GitDirectory">The directory of the current worktree in the repository, such as ".git" or ".git/worktrees/name".</param>
/// <param name="CommonDirectory">The directory of the repository, shared by all the worktrees.</param>
/// <param name="GitFile">The ".git" file that designates the directory, or null if there is none.</param>
/// <param name="ParentDirectory">The directory that contains ".git", or null if the repository was designated by its own directory.</param>
internal sealed record RepositoryLocation(string GitDirectory, string CommonDirectory, string? GitFile, string? ParentDirectory)
{
    private const int MaxFileLength = 1024 * 1024;
    private static readonly SearchValues<byte> HexDigits = SearchValues.Create("0123456789abcdefABCDEF"u8);

    /// <summary>Whether this is an additional worktree, which has only a part of the files of the repository.</summary>
    public bool IsLinkedWorktree => CommonDirectory != GitDirectory;

    /// <summary>Finds the repository in a directory, but not in its parents.</summary>
    /// <param name="path">A working tree, or the directory of the repository itself.</param>
    /// <returns>The repository, or null if there is none.</returns>
    /// <exception cref="GitInvalidDataException">A ".git" file is invalid, or does not lead to a repository.</exception>
    public static RepositoryLocation? Find(string path)
    {
        var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var gitPath = Path.Join(directory, ".git");
        if (File.Exists(gitPath))
        {
            var target = ReadGitFile(gitPath);
            return Create(target, gitPath, directory)
                ?? throw new GitInvalidDataException($"The file '{gitPath}' leads to '{UntrustedText.Neutralize(target)}', which is not a repository.");
        }

        if (Create(gitPath, null, directory) is { } location)
        {
            return location;
        }

        var parent = Path.GetFileName(directory) == ".git" ? Path.GetDirectoryName(directory) : null;
        return Create(directory, null, parent);
    }

    /// <summary>Finds the working tree.</summary>
    /// <param name="format">The format of the repository, which can contain settings of the working tree.</param>
    /// <returns>The path of the working tree, or null if there is none.</returns>
    /// <exception cref="GitInvalidDataException">The settings contradict each other.</exception>
    public string? GetWorkTree(RepositoryFormat format)
    {
        // Without a file of its own, an additional worktree does not use the settings of the main one.
        if (format.WorkTree is { } workTree)
        {
            return format.IsBare == true
                ? throw new GitInvalidDataException("The repository has both a working tree and the setting 'core.bare'.")
                : Path.TrimEndingDirectorySeparator(Path.GetFullPath(workTree, GitDirectory));
        }

        if (format.IsBare == true)
        {
            return null;
        }

        if (ParentDirectory is not null || !IsLinkedWorktree)
        {
            return ParentDirectory;
        }

        return ReadPath(Path.Join(GitDirectory, "gitdir")) is { } gitFile
            ? Path.GetDirectoryName(Path.GetFullPath(gitFile, GitDirectory))
            : null;
    }

    private static RepositoryLocation? Create(string gitDirectory, string? gitFile, string? parentDirectory)
    {
        if (!IsValidHead(Path.Join(gitDirectory, "HEAD")))
        {
            return null;
        }

        var common = ReadPath(Path.Join(gitDirectory, "commondir")) is { } path
            ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(path, gitDirectory))
            : gitDirectory;
        return Directory.Exists(Path.Join(common, "objects")) && Directory.Exists(Path.Join(common, "refs"))
            ? new RepositoryLocation(gitDirectory, common, gitFile, parentDirectory)
            : null;
    }

    private static string ReadGitFile(string path)
    {
        const string Prefix = "gitdir: ";
        var text = ReadPath(path);
        if (text is null || !text.StartsWith(Prefix, StringComparison.Ordinal) || text.Length == Prefix.Length)
        {
            throw new GitInvalidDataException($"The file '{path}' does not designate a repository.");
        }

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(text[Prefix.Length..], Path.GetDirectoryName(path)!));
    }

    /// <summary>Reads a file that contains a path, or returns null if it does not exist.</summary>
    private static string? ReadPath(string path)
    {
        if (ConfigurationLoader.ReadFile(path, MaxFileLength) is not { } content)
        {
            return null;
        }

        var text = Encoding.UTF8.GetString(content).TrimEnd('\n', '\r');
        return text.Length == 0 || text.Contains('\0', StringComparison.Ordinal)
            ? throw new GitInvalidDataException($"The file '{path}' does not contain a path.")
            : text;
    }

    /// <summary>Whether "HEAD" contains the name of a reference or an ID. The reference may not exist yet.</summary>
    private static bool IsValidHead(string path)
    {
        const string References = "refs/";
        if (new FileInfo(path).LinkTarget is { } target)
        {
            return target.StartsWith(References, StringComparison.Ordinal);
        }

        if (!File.Exists(path))
        {
            return false;
        }

        // Git reads no more than this.
        var buffer = new byte[256];
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var content = buffer.AsSpan(0, file.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false));
        if (content.StartsWith("ref:"u8))
        {
            return content[4..].TrimStart(" \t\r\n"u8).StartsWith("refs/"u8);
        }

        var length = content.IndexOfAnyExcept(HexDigits);
        return (length < 0 ? content.Length : length) >= 40;
    }
}
