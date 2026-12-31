using System.Text;
using GitEngineSharp.Files;
using GitEngineSharp.Repositories;

namespace GitEngineSharp.Ignoring;

/// <summary>
/// Tells which entries of a directory of the working tree are ignored. A walk starts from <see cref="Open"/> and calls <see cref="Enter"/>
/// for each directory: the files of the parents are read only once.
/// </summary>
/// <remarks>
/// Whether an entry is tracked is not taken into account: a tracked file is never ignored. With a sparse checkout, Git also reads in the
/// index the ".gitignore" files that are missing from the working tree. This class does not. Unlike Git, which only prints a warning, it
/// throws if a file is too large or if access to it is denied: otherwise, files to ignore could be added.
/// This class can be used by several threads at the same time.
/// </remarks>
internal sealed class IgnoreDirectory
{
    /// <summary>
    /// The total length of the files that apply to a directory. Git accepts 100 MB for each one, but the time of each query depends on it.
    /// </summary>
    private const int MaxTotalLength = 1024 * 1024;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly IgnoreDirectory? _parent;

    /// <summary>The path for the file system, or null if it is not needed because everything in the directory is ignored.</summary>
    private readonly string? _filePath;

    /// <summary>The path relative to the working tree, with a slash at the end. Empty for the working tree itself.</summary>
    private readonly byte[] _path;
    private readonly bool _ignoreCase;
    private readonly int _totalLength;

    /// <summary>The rule that ignores this directory or one of its parents: it applies to all that they contain.</summary>
    private readonly IgnoreRule? _ignoredBy;

    /// <summary>The rules of this directory. The last one that matches decides.</summary>
    private readonly List<IgnoreRule> _rules = [];

    /// <summary>The rules that apply to the whole working tree but do not come from it. They are examined after all the others.</summary>
    private readonly List<IgnoreRule> _sharedRules;

    private IgnoreDirectory(string workTree, List<IgnoreRule> sharedRules, int totalLength, bool ignoreCase)
    {
        _filePath = workTree;
        _path = [];
        _sharedRules = sharedRules;
        _ignoreCase = ignoreCase;
        _totalLength = totalLength;
        ReadRules(ref _totalLength);
    }

    private IgnoreDirectory(IgnoreDirectory parent, GitPath name)
    {
        _parent = parent;
        _path = [.. parent._path, .. name.Bytes, (byte)'/'];
        _sharedRules = parent._sharedRules;
        _ignoreCase = parent._ignoreCase;
        _totalLength = parent._totalLength;
        _ignoredBy = parent.Find(name, isDirectory: true) is { IsNegated: false } rule ? rule : null;
        if (_ignoredBy is null)
        {
            _filePath = Path.Join(parent._filePath, Decode(name));
            ReadRules(ref _totalLength);
        }
    }

    /// <summary>Reads the rules that apply to the working tree itself.</summary>
    /// <param name="repository">The repository. It must have a working tree.</param>
    /// <exception cref="GitInvalidDataException">A file is too large, or the configuration is invalid.</exception>
    /// <exception cref="IOException">A file cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">A file cannot be read.</exception>
    public static IgnoreDirectory Open(DiskRepository repository)
    {
        var workTree = repository.WorkTree ?? throw new ArgumentException("The repository has no working tree.", nameof(repository));
        var configuration = repository.Configuration;
        var ignoreCase = configuration.GetBoolean("core.ignoreCase") ?? false;
        var userFile = configuration.GetPath("core.excludesFile")
            ?? (configuration.UserDirectory is { } directory ? Path.Join(directory, "ignore") : "");
        var totalLength = 0;
        var rules = new List<IgnoreRule>();
        foreach (var path in new[] { userFile, Path.Join(repository.Location.CommonDirectory, "info", "exclude") })
        {
            if (path.Length > 0)
            {
                // A relative path starts from the working tree, as in Git.
                var content = IgnoreFile.ReadDesignated(RealPath.Resolve(path, workTree), MaxTotalLength - totalLength);
                totalLength += content.Length;
                rules.AddRange(IgnoreFile.Parse(content, path, ignoreCase));
            }
        }

        return new IgnoreDirectory(workTree, rules, totalLength, ignoreCase);
    }

    /// <summary>Reads the rules of a directory that this one contains. If it is ignored, all its content is, and its file is not read.</summary>
    /// <param name="name">The name of the directory. It must not be a symbolic link.</param>
    /// <exception cref="ArgumentException">This is not the name of an entry.</exception>
    /// <exception cref="GitInvalidDataException">The file is too large.</exception>
    /// <exception cref="IOException">The file cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The file cannot be read.</exception>
    public IgnoreDirectory Enter(GitPath name) => new(this, name);

    /// <summary>Finds the rule that decides for an entry of this directory, like "git check-ignore -v".</summary>
    /// <param name="name">The name of the entry.</param>
    /// <param name="isDirectory">Whether the entry is a directory. A symbolic link is not one.</param>
    /// <returns>
    /// The rule, or null if there is none. The entry is ignored if there is a rule that is not negated. The rule can be the one of a parent
    /// directory that is ignored.
    /// </returns>
    /// <exception cref="ArgumentException">This is not the name of an entry.</exception>
    public IgnoreRule? Find(GitPath name, bool isDirectory)
    {
        CheckName(name);
        if (_ignoredBy is not null)
        {
            return _ignoredBy;
        }

        byte[] path = [.. _path, .. name.Bytes];
        for (var directory = this; directory is not null; directory = directory._parent)
        {
            if (FindLast(directory._rules, path.AsSpan(directory._path.Length), isDirectory) is { } rule)
            {
                return rule;
            }
        }

        return FindLast(_sharedRules, path, isDirectory);
    }

    private static IgnoreRule? FindLast(List<IgnoreRule> rules, ReadOnlySpan<byte> path, bool isDirectory)
    {
        for (var i = rules.Count - 1; i >= 0; i--)
        {
            if (rules[i].IsMatch(path, isDirectory))
            {
                return rules[i];
            }
        }

        return null;
    }

    private static void CheckName(GitPath name)
    {
        if (name.IsEmpty
            || name.Bytes.ContainsAny((byte)'/', (byte)0)
            || (OperatingSystem.IsWindows() && name.Bytes.Contains((byte)'\\'))
            || name.Bytes.SequenceEqual("."u8)
            || name.Bytes.SequenceEqual(".."u8))
        {
            throw new ArgumentException($"'{UntrustedText.Neutralize(name.ToString())}' is not the name of an entry.", nameof(name));
        }
    }

    /// <summary>Converts a name for the file system. .NET cannot designate a name that is not valid UTF-8: its rules would be missed.</summary>
    private static string Decode(GitPath name)
    {
        try
        {
            return StrictUtf8.GetString(name.Bytes);
        }
        catch (DecoderFallbackException e)
        {
            throw new IOException($"The directory '{UntrustedText.Neutralize(name.ToString())}' cannot be read: its name is not valid UTF-8.", e);
        }
    }

    private void ReadRules(ref int totalLength)
    {
        const string FileName = ".gitignore";
        var content = IgnoreFile.ReadFromWorkTree(Path.Join(_filePath, FileName), MaxTotalLength - totalLength);
        totalLength += content.Length;
        _rules.AddRange(IgnoreFile.Parse(content, Encoding.UTF8.GetString(_path) + FileName, _ignoreCase));
    }
}
