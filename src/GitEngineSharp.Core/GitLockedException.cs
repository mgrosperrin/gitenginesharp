namespace GitEngineSharp;

/// <summary>
/// Another program, or another part of this one, is changing the same file of a repository. Nothing was changed. The operation can be tried
/// again. If no program is running any more, the ".lock" file was left by an interrupted one and must be deleted by hand, as with Git.
/// </summary>
public sealed class GitLockedException : GitException
{
    /// <summary>Creates the exception with a default message.</summary>
    public GitLockedException()
        : base("The file is locked by another operation.")
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">What went wrong.</param>
    public GitLockedException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    /// <param name="message">What went wrong.</param>
    /// <param name="innerException">The error that caused this one.</param>
    public GitLockedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
