using System.Text;
using GitEngineSharp.Configuration;
using GitEngineSharp.Files;
using GitEngineSharp.References;

namespace GitEngineSharp.Repositories;

/// <summary>Creates the files of an empty repository, the same ones as "git init", without its examples of hooks.</summary>
internal static class RepositoryCreator
{
    private const string Description = "Unnamed repository. Edit this file to give it a name.\n";
    private const string Exclude = "# Patterns of files to ignore in this repository only. The syntax is that of \".gitignore\".\n";

    /// <summary>Creates a repository.</summary>
    /// <param name="path">The working tree, or the directory of the repository if it is bare. Created if needed.</param>
    /// <param name="isBare">Whether the repository has no working tree.</param>
    /// <param name="branch">The short name of the first branch, or null to use the configuration.</param>
    /// <param name="algorithm">The hash algorithm, or null to use the configuration.</param>
    /// <param name="environment">What the environment variables say.</param>
    /// <exception cref="ArgumentException">The name of the branch is invalid.</exception>
    /// <exception cref="GitException">There is already a repository, or the configuration asks for something that is not supported.</exception>
    public static void Create(string path, bool isBare, string? branch, GitHashAlgorithm? algorithm, RepositoryEnvironment environment)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var gitDirectory = isBare ? directory : Path.Join(directory, ".git");
        var configuration = new GitConfiguration(environment.Sources);

        // Everything is checked before the first change.
        var head = ReferenceNameRules.GetBranchName(branch ?? configuration.GetString("init.defaultBranch") ?? "master");
        var hash = algorithm ?? GetDefaultHash(configuration, environment);
        var referenceFormat = environment.DefaultReferenceFormat ?? configuration.GetString("init.defaultRefFormat") ?? "files";
        if (referenceFormat != "files")
        {
            throw new GitFeatureNotSupportedException(
                GitFeature.RepositoryFormat, $"the default format of references '{UntrustedText.Neutralize(referenceFormat)}'", "Use the format 'files'.");
        }

        var permissions = SharedPermissions.Read(configuration);
        var template = environment.TemplateDirectory ?? configuration.GetPath("init.templateDir");
        if (template is { Length: > 0 } && !Directory.Exists(template))
        {
            throw new GitException($"The template of new repositories '{UntrustedText.Neutralize(template)}' does not exist.");
        }

        if (File.Exists(gitDirectory) || RepositoryLocation.Find(directory) is not null)
        {
            throw new GitException($"There is already a repository in '{directory}'.");
        }

        var exists = Directory.Exists(gitDirectory);
        if (exists && Directory.EnumerateFileSystemEntries(gitDirectory).Any())
        {
            throw new GitException($"The directory '{gitDirectory}' is not empty.");
        }

        // Everything is prepared elsewhere. If another program creates the same repository in the meantime, its files are not touched.
        var temporary = Path.Join(exists ? gitDirectory : Directory.CreateDirectory(Path.GetDirectoryName(gitDirectory)!).FullName, $".git-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(temporary);
            Fill(temporary, isBare, hash, template, permissions);
            permissions?.Apply(temporary);

            // On Windows, Git does not use symbolic links unless the user asks for them.
            if ((OperatingSystem.IsWindows() && configuration.GetBoolean("core.symlinks") != true) || !HasLinks(temporary))
            {
                new GitConfiguration(new ConfigurationSources { CommonDirectory = temporary, GitDirectory = temporary }).Set("core.symlinks", "false");
            }

            WriteFile(Path.Join(temporary, "HEAD"), $"ref: {head}\n", permissions);
            if (exists)
            {
                MoveContent(temporary, gitDirectory, () => permissions?.Apply(gitDirectory));
            }
            else
            {
                Move(temporary, gitDirectory);
            }
        }
        finally
        {
            if (Directory.Exists(temporary))
            {
                Directory.Delete(temporary, recursive: true);
            }
        }
    }

    /// <summary>Fills a directory that was empty. If it no longer is, or if something fails, it is left as it is.</summary>
    /// <param name="source">The directory whose content is moved.</param>
    /// <param name="target">The directory to fill.</param>
    /// <param name="complete">The last step.</param>
    internal static void MoveContent(string source, string target, Action complete)
    {
        // First a directory with a content, that the system never replaces. Last, the file without which this is not a repository.
        var names = Directory.EnumerateFileSystemEntries(source).Select(e => Path.GetFileName(e)!)
            .OrderBy(n => n switch { "objects" => 0, "HEAD" => 2, _ => 1 }).ToList();
        var moved = new List<string>();
        try
        {
            foreach (var name in names)
            {
                Move(Path.Join(source, name), Path.Join(target, name));
                moved.Add(name);
                if (moved.Count == 1 && Directory.EnumerateFileSystemEntries(target).Count() != 2)
                {
                    throw new GitException($"The directory '{target}' is not empty.");
                }
            }

            complete();
        }
        catch
        {
            foreach (var name in moved)
            {
                Move(Path.Join(target, name), Path.Join(source, name));
            }

            throw;
        }
    }

    /// <exception cref="GitException">The target exists, or cannot be written.</exception>
    private static void Move(string source, string target)
    {
        try
        {
            FileRetry.Run(() =>
            {
                if (Directory.Exists(source))
                {
                    Directory.Move(source, target);
                }
                else
                {
                    File.Move(source, target);
                }
            });
        }
        catch (IOException e) when (Path.Exists(source))
        {
            throw new GitException($"'{target}' cannot be created. Another program has perhaps just created it.", e);
        }
    }

    private static GitHashAlgorithm GetDefaultHash(GitConfiguration configuration, RepositoryEnvironment environment)
    {
        var name = environment.DefaultHash ?? configuration.GetString("init.defaultObjectFormat") ?? "sha1";
        return name switch
        {
            "sha1" => GitHashAlgorithm.Sha1,
            "sha256" => GitHashAlgorithm.Sha256,
            _ => throw new GitInvalidDataException($"The default hash algorithm '{UntrustedText.Neutralize(name)}' is unknown."),
        };
    }

    private static void Fill(string directory, bool isBare, GitHashAlgorithm algorithm, string? template, SharedPermissions? permissions)
    {
        if (template is null)
        {
            WriteFile(Path.Join(directory, "description"), Description, permissions);
            CreateDirectory(directory, "info", permissions);
            WriteFile(Path.Join(directory, "info", "exclude"), Exclude, permissions);
            CreateDirectory(directory, "hooks", permissions);
        }
        else if (template.Length > 0)
        {
            CopyTemplate(new DirectoryInfo(template), directory, permissions);
        }

        foreach (var name in new[] { "objects", "objects/info", "objects/pack", "refs", "refs/heads", "refs/tags" })
        {
            CreateDirectory(directory, name, permissions);
        }

        var path = Path.Join(directory, "config");
        var isNew = !File.Exists(path);
        if (isNew)
        {
            WriteFile(path, "", permissions);
        }

        // The template can contain a configuration, which is completed.
        var configuration = new GitConfiguration(new ConfigurationSources { CommonDirectory = directory, GitDirectory = directory });
        configuration.Set("core.repositoryformatversion", algorithm == GitHashAlgorithm.Sha1 ? "0" : "1");
        configuration.Set("core.filemode", HasFileMode(path) ? "true" : "false");
        configuration.Set("core.bare", isBare ? "true" : "false");
        if (permissions is not null)
        {
            configuration.Set("core.sharedrepository", permissions.ConfigurationText);
            configuration.Set("receive.denyNonFastforwards", "true");
        }

        if (!isBare)
        {
            configuration.Set("core.logallrefupdates", "true");
        }

        if (File.Exists(Path.Join(directory, "CoNfIg")))
        {
            configuration.Set("core.ignorecase", "true");
        }

        if (OperatingSystem.IsMacOS())
        {
            // The file system can change the form of accented letters in names.
            configuration.Set("core.precomposeunicode", "true");
        }

        if (algorithm == GitHashAlgorithm.Sha256)
        {
            configuration.Set("extensions.objectformat", "sha256");
        }

        if (OperatingSystem.IsWindows() && !isBare)
        {
            File.SetAttributes(directory, File.GetAttributes(directory) | FileAttributes.Hidden);
        }
    }

    private static void CreateDirectory(string parent, string name, SharedPermissions? permissions)
    {
        var path = Path.Join(parent, name);
        Directory.CreateDirectory(path);
        permissions?.Apply(path);
    }

    private static void WriteFile(string path, string content, SharedPermissions? permissions)
    {
        File.WriteAllBytes(path, Encoding.UTF8.GetBytes(content));
        permissions?.Apply(path);
    }

    /// <summary>Copies the files whose name does not start with a dot, as Git. Links are copied as links.</summary>
    private static void CopyTemplate(DirectoryInfo source, string target, SharedPermissions? permissions)
    {
        foreach (var item in source.EnumerateFileSystemInfos().Where(i => !i.Name.StartsWith('.')))
        {
            var path = Path.Join(target, item.Name);
            if (item.LinkTarget is { } link)
            {
                File.CreateSymbolicLink(path, link);
            }
            else if (item is DirectoryInfo directory)
            {
                Directory.CreateDirectory(path);
                CopyTemplate(directory, path, permissions);
                permissions?.Apply(path);
            }
            else
            {
                File.Copy(item.FullName, path);
                permissions?.Apply(path);
            }
        }
    }

    /// <summary>Whether the file system keeps the permission to execute.</summary>
    private static bool HasFileMode(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return false;
        }

        var mode = File.GetUnixFileMode(path);
        File.SetUnixFileMode(path, mode ^ UnixFileMode.UserExecute);
        var hasChanged = File.GetUnixFileMode(path) != mode;
        File.SetUnixFileMode(path, mode);
        return hasChanged;
    }

    private static bool HasLinks(string directory)
    {
        var path = Path.Join(directory, $"link-{Guid.NewGuid():N}");
        try
        {
            File.CreateSymbolicLink(path, "testing");
            return new FileInfo(path).LinkTarget is not null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            File.Delete(path);
        }
    }
}
