namespace GitEngineSharp;

/// <summary>Data from a repository or a server does not follow the format Git defines.</summary>
public sealed class GitInvalidDataException : GitException
{
    /// <summary>Creates the exception with a default message.</summary>
    public GitInvalidDataException()
        : base("The data does not follow Git's format.")
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">What went wrong.</param>
    public GitInvalidDataException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    /// <param name="message">What went wrong.</param>
    /// <param name="innerException">The error that caused this one.</param>
    public GitInvalidDataException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
