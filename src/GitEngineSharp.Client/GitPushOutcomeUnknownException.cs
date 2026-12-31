namespace GitEngineSharp;

/// <summary>
/// The push was sent in full, but the answer of the server was not received or not understood:
/// the branch may or may not have changed.
/// </summary>
/// <remarks>
/// Nothing is sent again automatically. Calling the method again with the same arguments is safe: it reads the branch first,
/// and gives <see cref="GitPushStatus.AlreadyUpToDate"/> if the first push succeeded.
/// </remarks>
public sealed class GitPushOutcomeUnknownException : GitException
{
    private const string DefaultMessage =
        "The push was sent, but its result is unknown: the branch may or may not have changed. Push again with the same arguments to find out.";

    /// <summary>Creates the exception with a default message.</summary>
    public GitPushOutcomeUnknownException()
        : base(DefaultMessage)
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">What went wrong.</param>
    public GitPushOutcomeUnknownException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    /// <param name="message">What went wrong.</param>
    /// <param name="innerException">The error that caused this one.</param>
    public GitPushOutcomeUnknownException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    internal GitPushOutcomeUnknownException(Exception innerException)
        : base(DefaultMessage, innerException)
    {
    }
}
