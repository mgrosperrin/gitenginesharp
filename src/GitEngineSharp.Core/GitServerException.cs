namespace GitEngineSharp;

/// <summary>The server reported an error instead of answering.</summary>
public sealed class GitServerException : GitException
{
    /// <summary>Creates the exception with a default message.</summary>
    public GitServerException()
        : base("The server reported an error.")
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">What went wrong. Control and invisible characters are replaced.</param>
    public GitServerException(string message)
        : base(UntrustedText.Neutralize(message))
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    /// <param name="message">What went wrong. Control and invisible characters are replaced.</param>
    /// <param name="innerException">The error that caused this one.</param>
    public GitServerException(string message, Exception innerException)
        : base(UntrustedText.Neutralize(message), innerException)
    {
    }
}
