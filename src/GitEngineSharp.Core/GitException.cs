namespace GitEngineSharp;

/// <summary>Base class of the errors specific to Git data, repositories and servers.</summary>
public class GitException : Exception
{
    /// <summary>Creates the exception with a default message.</summary>
    public GitException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">What went wrong.</param>
    public GitException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    /// <param name="message">What went wrong.</param>
    /// <param name="innerException">The error that caused this one.</param>
    public GitException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
