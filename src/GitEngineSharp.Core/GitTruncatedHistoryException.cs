namespace GitEngineSharp;

/// <summary>The result depends on commits that are not in the repository, whose history is truncated.</summary>
public sealed class GitTruncatedHistoryException : GitException
{
    private const string DefaultMessage =
        "The result depends on commits that are not in the repository, because its history is truncated. Fetch more history.";

    /// <summary>Creates the exception with a default message.</summary>
    public GitTruncatedHistoryException()
        : base(DefaultMessage)
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">What went wrong.</param>
    public GitTruncatedHistoryException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    /// <param name="message">What went wrong.</param>
    /// <param name="innerException">The error that caused this one.</param>
    public GitTruncatedHistoryException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
