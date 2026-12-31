using GitEngineSharp.Configuration;
using GitEngineSharp.Files;

namespace GitEngineSharp.Attributes;

/// <summary>The attributes files that apply to all the directories.</summary>
internal sealed record AttributeSources
{
    /// <summary>That of all the users of the computer. It has the lowest precedence.</summary>
    public AttributeFile? System { get; init; }

    /// <summary>That of the user.</summary>
    public AttributeFile? User { get; init; }

    /// <summary>"info/attributes" in the repository. It has the highest precedence, even over ".gitattributes" files.</summary>
    public AttributeFile? Repository { get; init; }

    /// <summary>Reads the files.</summary>
    /// <param name="environment">What the environment variables say.</param>
    /// <param name="configuration">The configuration of the repository. It can designate the file of the user.</param>
    /// <param name="commonDirectory">The directory of the repository, shared by the worktrees.</param>
    /// <param name="workTree">The working tree, or null for a bare repository.</param>
    /// <param name="warn">Receives a text for each thing that is ignored.</param>
    public static AttributeSources Load(
        ConfigurationSources environment,
        GitConfiguration configuration,
        string commonDirectory,
        string? workTree,
        Action<string>? warn = null)
    {
        var ignoreCase = configuration.GetBoolean("core.ignoreCase") ?? false;

        // Git changes its current directory to the working tree.
        var user = configuration.GetPath("core.attributesFile") is { } configured
            ? configured.Length == 0 ? null : Path.Combine(workTree ?? commonDirectory, configured)
            : environment.UserDirectory is { } directory ? Path.Join(directory, "attributes") : null;
        return new AttributeSources
        {
            System = Read(environment.SystemAttributesFile),
            User = Read(user),
            Repository = Read(Path.Join(commonDirectory, "info", "attributes")),
        };

        AttributeFile? Read(string? path) =>
            path is not null && ReadFile(path, followsLinks: true, warn) is { } content
                ? AttributeFile.Parse(content, path, allowsMacros: true, ignoreCase, warn)
                : null;
    }

    /// <summary>Reads an attributes file. As in Git, a file that cannot be read is ignored, with a warning.</summary>
    /// <param name="path">The path of the file.</param>
    /// <param name="followsLinks">Whether the file can be a symbolic link. This is not the case in the working tree.</param>
    /// <param name="warn">Receives a text if the file is ignored.</param>
    /// <returns>The content, or null if there is none.</returns>
    public static AttributeContent? ReadFile(string path, bool followsLinks, Action<string>? warn = null)
    {
        try
        {
            const string NullDevice = "/dev/null";
            if (path == NullDevice)
            {
                return null;
            }

            // Fails if there is no file or if the access is denied.
            File.GetAttributes(path);
            if (!followsLinks && new FileInfo(path).LinkTarget is not null)
            {
                Warn("it is a symbolic link");
                return null;
            }

            // A pipe, on which a program could wait forever, or a device has a length of 0.
            var file = new FileInfo(followsLinks ? RealPath.Resolve(path) : path);
            if (!file.Exists || (file.Length == 0 && !FileOwner.IsOrdinaryFile(file.FullName)))
            {
                Warn("it is not an ordinary file");
                return null;
            }

            if (ReadBounded(file.FullName) is { } content)
            {
                return new AttributeContent(content, IsObject: false);
            }

            Warn("it is too large");
            return null;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Warn("it cannot be read");
            return null;
        }

        void Warn(string reason) => warn?.Invoke($"The attributes file '{UntrustedText.Neutralize(path)}' is ignored, because {reason}.");
    }

    /// <summary>Reads a file, or returns null if it is too large for Git. Its size can change in the meantime.</summary>
    private static byte[]? ReadBounded(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var content = new MemoryStream();
        var buffer = new byte[4096];
        int read;
        while (file.Length < AttributeFile.MaxLength && (read = file.Read(buffer)) > 0)
        {
            if (content.Length + read >= AttributeFile.MaxLength)
            {
                return null;
            }

            content.Write(buffer.AsSpan(0, read));
        }

        return file.Length < AttributeFile.MaxLength ? content.ToArray() : null;
    }
}
