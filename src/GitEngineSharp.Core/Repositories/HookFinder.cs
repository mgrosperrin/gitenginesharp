using GitEngineSharp.Configuration;
using GitEngineSharp.Features;

namespace GitEngineSharp.Repositories;

/// <summary>Finds the programs that Git would run at some points of its operations. This library never runs them.</summary>
internal static class HookFinder
{
    private const UnixFileMode Executable = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

    /// <summary>Records that Git would run a hook during an operation, if that is the case.</summary>
    /// <param name="repository">The repository.</param>
    /// <param name="name">The name of the hook, such as "pre-push".</param>
    /// <param name="support">The operation.</param>
    /// <exception cref="GitException">The configuration is invalid.</exception>
    public static void Check(DiskRepository repository, string name, OperationSupport support)
    {
        if (Find(repository, name) is { } place)
        {
            support.Require(GitFeature.Hook, place);
        }
    }

    private static string? Find(DiskRepository repository, string name)
    {
        // A relative path starts from the place where Git runs its hooks.
        var configured = repository.Configuration.GetPath("core.hooksPath");
        var directory = configured is null
            ? Path.Join(repository.Location.CommonDirectory, "hooks")
            : Path.Combine(repository.WorkTree ?? repository.Location.GitDirectory, configured);
        var path = Path.Join(directory, name);
        return IsActive(path) || (OperatingSystem.IsWindows() && File.Exists(path + ".exe"))
            ? $"the hook '{path}'"
            : FindConfigured(repository.Configuration, name);
    }

    private static bool IsActive(string path)
    {
        try
        {
            return File.Exists(path) && (OperatingSystem.IsWindows() || (File.GetUnixFileMode(path) & Executable) != 0);
        }
        catch (IOException)
        {
            // It has just been deleted.
            return false;
        }
    }

    /// <summary>Recent versions of Git also find hooks in the configuration, under "hook.name.command" and "hook.name.event".</summary>
    private static string? FindConfigured(GitConfiguration configuration, string name)
    {
        const string Start = "hook.";
        const string End = ".command";
        foreach (var entry in configuration.Entries.Where(e => e.Key.StartsWith(Start, StringComparison.Ordinal) && e.Key.EndsWith(End, StringComparison.Ordinal)))
        {
            if (entry.Key.Length <= Start.Length + End.Length)
            {
                continue;
            }

            var section = entry.Key[..^End.Length];
            var events = configuration.GetAll($"{section}.event").Select(e => e.Value).ToList();

            // An empty value removes the previous ones.
            if (events.LastIndexOf(name) > events.LastIndexOf("") && configuration.GetBoolean($"{section}.enabled") != false)
            {
                return $"the configuration '{UntrustedText.Neutralize(ConfigurationKey.RemoveCredentials(entry.Key))}'";
            }
        }

        return null;
    }
}
