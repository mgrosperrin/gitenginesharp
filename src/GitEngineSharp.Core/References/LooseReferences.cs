using System.Buffers;
using System.Text;
using GitEngineSharp.Files;
using GitEngineSharp.Repositories;

namespace GitEngineSharp.References;

/// <summary>The references that have their own file.</summary>
internal sealed class LooseReferences(RepositoryLocation location, GitHashAlgorithm algorithm)
{
    /// <summary>Longer than any path. Some files, such as "FETCH_HEAD", have more lines, but only the first one counts.</summary>
    private const int MaxLength = 8192;

    /// <summary>
    /// Links can form loops, in which the number of paths would grow exponentially. Beyond 32 links in a path, macOS says that the file does
    /// not exist: the limit is lower, to give an error on all systems.
    /// </summary>
    private const int MaxDirectoryLinks = 30;

    private static ReadOnlySpan<byte> WhiteSpace => " \t\r\n"u8;

    /// <summary>Reads a reference, without following it if it is symbolic.</summary>
    /// <returns>The content, or null if there is no file.</returns>
    /// <exception cref="GitInvalidDataException">The file does not contain a reference.</exception>
    /// <exception cref="IOException">The file cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The file cannot be read.</exception>
    public ReferenceValue? Read(ReferenceFile file) => file.CanExist ? Read(file.Path) : null;

    /// <summary>Gives the short name of the current branch, or null if "HEAD" does not designate a branch.</summary>
    public string? FindBranch()
    {
        GitPath name = "HEAD";
        for (var i = 0; i <= ReferenceValue.MaxDepth; i++)
        {
            if (ReferenceFile.Find(location, name) is not { } file || Read(file) is not { Target: { } target })
            {
                break;
            }

            name = target;
        }

        return name.Bytes.StartsWith("refs/heads/"u8) ? name.ToString()["refs/heads/".Length..] : null;
    }

    /// <summary>Lists the files whose names start with a prefix, sorted by name. Those that disappear in the meantime are left out.</summary>
    /// <exception cref="GitInvalidDataException">A file does not contain a reference, or its name is invalid.</exception>
    /// <exception cref="IOException">A file cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">A file cannot be read.</exception>
    public List<(GitPath Name, ReferenceValue Value)> List(GitPath prefix)
    {
        var result = new List<(GitPath, ReferenceValue)>();
        var directories = new Stack<(string Path, string Name)>();
        directories.Push((Path.Join(location.CommonDirectory, "refs"), "refs/"));
        if (location.IsLinkedWorktree)
        {
            foreach (var name in ReferenceFile.WorktreePrefixes)
            {
                directories.Push((Path.Join(location.GitDirectory, name), name));
            }
        }

        var links = 0;
        while (directories.TryPop(out var directory))
        {
            foreach (var item in GetItems(directory.Path))
            {
                var name = directory.Name + item.Name;
                if (item.Name.StartsWith('.') || item.Name.EndsWith(".lock", StringComparison.Ordinal) || !CanStartWith(name, prefix))
                {
                    continue;
                }

                // .NET puts this character in place of the bytes that it cannot decode, and then does not find the file.
                if (item.Name.Contains('\uFFFD', StringComparison.Ordinal))
                {
                    throw CreateInvalidName(name);
                }

                if (item is DirectoryInfo)
                {
                    if (item.LinkTarget is not null && ++links > MaxDirectoryLinks)
                    {
                        throw new GitInvalidDataException($"The directory '{directory.Path}' contains too many links. They may form a loop.");
                    }

                    // The references of the main worktree are not those of this one.
                    if (!location.IsLinkedWorktree || !ReferenceFile.WorktreePrefixes.Contains(name + "/"))
                    {
                        directories.Push((item.FullName, name + "/"));
                    }
                }
                else if (Read(item.FullName) is { } value)
                {
                    result.Add((GetName(name), value));
                }
            }
        }

        result.Sort((x, y) => x.Item1.CompareTo(y.Item1));
        return result;
    }

    private static FileSystemInfo[] GetItems(string directory)
    {
        try
        {
            return FileRetry.Run(() => new DirectoryInfo(directory).GetFileSystemInfos());
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }
    }

    /// <summary>Whether a file or a directory can give a reference whose name starts with the prefix.</summary>
    private static bool CanStartWith(string name, GitPath prefix)
    {
        var bytes = Encoding.UTF8.GetBytes(name).AsSpan();
        return bytes.StartsWith(prefix.Bytes) || prefix.Bytes.StartsWith([.. bytes, (byte)'/']);
    }

    private static GitPath GetName(string name)
    {
        var bytes = Encoding.UTF8.GetBytes(name);
        return ReferenceNameRules.IsValid(bytes) ? new GitPath(bytes) : throw CreateInvalidName(name);
    }

    private static GitInvalidDataException CreateInvalidName(string name) =>
        new($"The repository contains a reference with an invalid name: '{UntrustedText.Neutralize(name)}'.");

    private ReferenceValue? Read(string path)
    {
        // Git formerly wrote symbolic references as links. Their target is a name, not the path of a file.
        const string References = "refs/";
        if (FileRetry.Run(() => new FileInfo(path).LinkTarget) is { } link
            && link.StartsWith(References, StringComparison.Ordinal)
            && new GitPath(link) is var target
            && ReferenceFile.Find(location, target) is not null)
        {
            return ReferenceValue.To(target);
        }

        try
        {
            FileOwner.ThrowIfNotOrdinaryFile(path);
            using var file = FileRetry.Run(() => File.OpenHandle(path, share: FileShare.ReadWrite | FileShare.Delete));
            return Read(file, path);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (UnauthorizedAccessException) when (Directory.Exists(path))
        {
            return null;
        }
    }

    private ReferenceValue Read(Microsoft.Win32.SafeHandles.SafeFileHandle file, string path)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(MaxLength);
        try
        {
            var length = 0;
            int read;
            while (length < MaxLength && (read = RandomAccess.Read(file, buffer.AsSpan(length, MaxLength - length), length)) > 0)
            {
                length += read;
            }

            return Parse(buffer.AsSpan(0, length)) ?? throw new GitInvalidDataException($"The file '{UntrustedText.Neutralize(path)}' does not contain a valid reference.");
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private ReferenceValue? Parse(ReadOnlySpan<byte> content)
    {
        if (content.StartsWith("ref:"u8))
        {
            var target = new GitPath(content[4..].Trim(WhiteSpace).ToArray());
            return content.Length < MaxLength && ReferenceFile.Find(location, target) is not null ? ReferenceValue.To(target) : null;
        }

        var length = 2 * ObjectId.GetByteLength(algorithm);
        return content.Length >= length
            && (content.Length == length || WhiteSpace.Contains(content[length]))
            && ObjectId.TryParse(content[..length], out var id)
            ? ReferenceValue.To(id)
            : null;
    }
}
