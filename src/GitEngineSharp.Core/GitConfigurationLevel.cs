namespace GitEngineSharp;

/// <summary>Where a configuration value comes from. Each level takes precedence over the previous ones.</summary>
public enum GitConfigurationLevel
{
    /// <summary>All the users of the computer.</summary>
    System,

    /// <summary>All the repositories of the user.</summary>
    Global,

    /// <summary>One repository, with all its worktrees.</summary>
    Local,

    /// <summary>One worktree, if the repository enables "extensions.worktreeConfig".</summary>
    Worktree,

    /// <summary>The environment variables GIT_CONFIG_COUNT, GIT_CONFIG_KEY_n and GIT_CONFIG_VALUE_n. Read only.</summary>
    Environment,
}
