namespace GitEngineSharp.Configuration;

/// <summary>Where the configuration is read, and what the conditions of "includeIf" depend on.</summary>
internal sealed record ConfigurationSources
{
    /// <summary>The file of all the users of the computer, or null if it must not be read.</summary>
    public string? SystemFile { get; init; }

    /// <summary>The files of the user, in the order in which they are read. The last one is ".gitconfig".</summary>
    public IReadOnlyList<string> GlobalFiles { get; init; } = [];

    /// <summary>The attributes file of all the users of the computer, or null if it must not be read.</summary>
    public string? SystemAttributesFile { get; init; }

    /// <summary>The directory of the default files of the user, such as "attributes", or null if it is unknown.</summary>
    public string? UserDirectory { get; init; }

    /// <summary>The directory of the current worktree in the repository, or null outside a repository.</summary>
    public string? GitDirectory { get; init; }

    /// <summary>
    /// The same directory as it was designated, possibly through symbolic links. Conditions can use both forms. Null if it is the same.
    /// </summary>
    public string? GivenGitDirectory { get; init; }

    /// <summary>The directory of the repository, shared by the worktrees. The same one if there is only one worktree.</summary>
    public string? CommonDirectory { get; init; }

    /// <summary>The working tree, or null for a bare repository.</summary>
    public string? WorkTree { get; init; }

    /// <summary>Gives the short name of the current branch, or null if there is none. Called only if a condition needs it.</summary>
    public Func<string?> GetBranch { get; init; } = () => null;

    public Func<string> GetHostName { get; init; } = ReadHostName;

    /// <summary>The home directory, which "~" designates, or null if it is unknown.</summary>
    public string? Home { get; init; }

    /// <summary>The keys and the values of the environment variables.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> EnvironmentValues { get; init; } = [];

    public string? LocalFile => CommonDirectory is null ? null : Path.Join(CommonDirectory, "config");

    public string? WorktreeFile => GitDirectory is null ? null : Path.Join(GitDirectory, "config.worktree");

    /// <summary>Finds the files of the computer and of the user, like Git.</summary>
    /// <param name="getVariable">Gives an environment variable, or null if it is not set.</param>
    /// <exception cref="GitInvalidDataException">The variables that contain values are not consistent.</exception>
    public static ConfigurationSources FromEnvironment(Func<string, string?> getVariable)
    {
        var home = GetHome(getVariable);
        var userDirectory = GetUserDirectory(getVariable, home);
        return new ConfigurationSources
        {
            Home = home,
            SystemFile = IsTrue(getVariable("GIT_CONFIG_NOSYSTEM")) ? null : getVariable("GIT_CONFIG_SYSTEM") ?? FindSystemFile(getVariable("PATH")),
            UserDirectory = userDirectory,
            GlobalFiles = GetGlobalFiles(getVariable, home, userDirectory),
            SystemAttributesFile = IsTrue(getVariable("GIT_ATTR_NOSYSTEM")) || Path.GetDirectoryName(FindSystemFile(getVariable("PATH"))) is not { } system
                ? null
                : Path.Join(system, "gitattributes"),
            EnvironmentValues = ReadValues(getVariable),
        };
    }

    /// <summary>
    /// Gives the name of the computer. Git uses the whole name that the system gives. .NET gives it only through its network library, that
    /// this package must not use: except on Linux, what follows the first dot is missing, and the case can differ on Windows.
    /// </summary>
    public static string ReadHostName()
    {
        const string LinuxFile = "/proc/sys/kernel/hostname";
        return OperatingSystem.IsLinux() && File.Exists(LinuxFile) ? File.ReadAllText(LinuxFile).TrimEnd('\n') : Environment.MachineName;
    }

    private static bool IsTrue(string? value) => value is not null && (ConfigurationValue.ParseBoolean(value) ?? false);

    private static string? GetHome(Func<string, string?> getVariable)
    {
        if (getVariable("HOME") is { } home || !OperatingSystem.IsWindows())
        {
            return getVariable("HOME");
        }

        // Git for Windows sets HOME this way.
        home = getVariable("HOMEDRIVE") + getVariable("HOMEPATH");
        return home.Length > 0 && Directory.Exists(home) ? home : getVariable("USERPROFILE");
    }

    private static string? GetUserDirectory(Func<string, string?> getVariable, string? home)
    {
        var directory = getVariable("XDG_CONFIG_HOME") is { Length: > 0 } configuration
            ? configuration
            : home is null ? null : Path.Join(home, ".config");
        return directory is null ? null : Path.Join(directory, "git");
    }

    private static string[] GetGlobalFiles(Func<string, string?> getVariable, string? home, string? userDirectory)
    {
        if (getVariable("GIT_CONFIG_GLOBAL") is { } file)
        {
            return [file];
        }

        string?[] files = [userDirectory is null ? null : Path.Join(userDirectory, "config"), home is null ? null : Path.Join(home, ".gitconfig")];
        return [.. files.OfType<string>()];
    }

    /// <summary>
    /// Finds the file of the computer. Its place is chosen when Git is compiled: it depends on where the program is. The program is not
    /// launched.
    /// </summary>
    private static string? FindSystemFile(string? path)
    {
        var name = OperatingSystem.IsWindows() ? "git.exe" : "git";
        var program = (path ?? "").Split(Path.PathSeparator)
            .Where(Path.IsPathFullyQualified)
            .Select(directory => Path.Join(directory, name))
            .FirstOrDefault(File.Exists);
        if (!OperatingSystem.IsWindows())
        {
            // Installed in "prefix/bin", it uses "prefix/etc", except in "/usr".
            var prefix = Path.GetDirectoryName(Path.GetDirectoryName(program));
            return prefix is null or "/" or "/usr" ? "/etc/gitconfig" : Path.Join(prefix, "etc", "gitconfig");
        }

        // "Git\cmd\git.exe", "Git\bin\git.exe" or "Git\mingw64\bin\git.exe".
        for (var directory = Path.GetDirectoryName(Path.GetDirectoryName(program)); directory is not null; directory = Path.GetDirectoryName(directory))
        {
            var file = Path.Join(directory, "etc", "gitconfig");
            if (File.Exists(file))
            {
                return file;
            }
        }

        return null;
    }

    private static List<KeyValuePair<string, string>> ReadValues(Func<string, string?> getVariable)
    {
        const int MaxCount = 10_000;
        var values = new List<KeyValuePair<string, string>>();
        if (getVariable("GIT_CONFIG_COUNT") is not { Length: > 0 } text)
        {
            return values;
        }

        if (!int.TryParse(text, out var count) || count is < 0 or > MaxCount)
        {
            throw new GitInvalidDataException("The environment variable GIT_CONFIG_COUNT is not a valid number.");
        }

        for (var i = 0; i < count; i++)
        {
            var key = getVariable($"GIT_CONFIG_KEY_{i}");
            var value = getVariable($"GIT_CONFIG_VALUE_{i}");
            if (key is null || value is null)
            {
                throw new GitInvalidDataException(
                    $"The environment variable GIT_CONFIG_{(key is null ? "KEY" : "VALUE")}_{i} is missing, although GIT_CONFIG_COUNT is {count}.");
            }

            values.Add(new(key, value));
        }

        return values;
    }
}
