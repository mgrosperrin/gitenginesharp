using GitEngineSharp.Repositories;
using GitEngineSharp.Staging;

namespace GitEngineSharp.WorkingTree;

/// <summary>
/// Tells which paths designate the same file: some file systems ignore the case, and those of macOS also the way in which accents are
/// written.
/// </summary>
internal sealed class FileNameFolding
{
    private readonly bool _ignoresCase;

    private FileNameFolding(bool ignoresCase) => _ignoresCase = ignoresCase;

    /// <summary>Examines the file system of a working tree, without writing anything.</summary>
    /// <exception cref="GitInvalidDataException">The setting "core.ignoreCase" is invalid.</exception>
    public static FileNameFolding Detect(DiskRepository repository)
    {
        var ignoresCase = repository.Configuration.GetBoolean("core.ignoreCase");
        if (FileState.Read(Path.Join(repository.WorkTree, ".git")) is not null)
        {
            return new FileNameFolding(ignoresCase == true || FileState.Read(Path.Join(repository.WorkTree, ".GIT")) is not null);
        }

        return new FileNameFolding(ignoresCase ?? !OperatingSystem.IsLinux());
    }

    /// <summary>Whether different paths can designate the same file.</summary>
    public bool IsNeeded => _ignoresCase || OperatingSystem.IsMacOS();

    /// <summary>Gives a path that is the same for all those that designate the same file.</summary>
    public GitPath Fold(GitPath path)
    {
        if (!IsNeeded)
        {
            return path;
        }

        var text = OperatingSystem.IsMacOS() ? path.ToString().Normalize() : path.ToString();
        return _ignoresCase ? text.ToUpperInvariant() : text;
    }
}
