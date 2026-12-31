using GitEngineSharp.References;
using GitEngineSharp.Repositories;
using GitEngineSharp.Staging;

namespace GitEngineSharp.WorkingTree;

/// <summary>A repository in a directory of the working tree of another one: a submodule, or just an independent repository.</summary>
internal static class NestedRepository
{
    /// <summary>Finds the repository of a directory, which is not a symbolic link.</summary>
    /// <param name="directory">The full path of the directory.</param>
    /// <param name="parent">The repository whose working tree contains the directory.</param>
    /// <returns>The repository, or null if there is none or if it is invalid. Git then sees an ordinary directory.</returns>
    public static RepositoryLocation? Find(string directory, DiskRepository parent)
    {
        try
        {
            // The search also accepts a bare repository, which is not one for this purpose.
            return HasGitEntry(directory)
                && RepositoryLocation.Find(directory) is { ParentDirectory: not null } location
                && location.GitDirectory != parent.Location.GitDirectory
                ? location
                : null;
        }
        catch (GitInvalidDataException)
        {
            return null;
        }
    }

    /// <summary>Whether a directory contains ".git", even if it is invalid.</summary>
    public static bool HasGitEntry(string directory) => FileState.Read(Path.Join(directory, ".git")) is not null;

    /// <summary>Reads the current commit.</summary>
    /// <returns>The ID, or null if there is no commit yet.</returns>
    /// <exception cref="GitException">The repository is invalid, or its format is not supported.</exception>
    public static ObjectId? ReadHead(RepositoryLocation location)
    {
        var format = RepositoryFormat.Read(location);
        RepositoryFormat.ThrowIfReftable(location, format);
        var loose = new LooseReferences(location, format.HashAlgorithm);
        var packed = new PackedReferenceFile(location, format.HashAlgorithm);
        return Read("HEAD")?.Resolve(Read);

        ReferenceValue? Read(GitPath name) =>
            ReferenceFile.Find(location, name) is not { } file ? null
            : loose.Read(file) ?? (packed.Read().Find(name) is { } id ? ReferenceValue.To(id) : null);
    }
}
