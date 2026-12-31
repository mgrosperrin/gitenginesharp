namespace GitEngineSharp;

/// <summary>The content was built to collide with another one under SHA-1. It must not be trusted or stored.</summary>
public sealed class GitHashCollisionException : GitException
{
    /// <summary>Creates the exception with a default message.</summary>
    public GitHashCollisionException()
        : base("The content is part of a SHA-1 collision attack.")
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">What went wrong.</param>
    public GitHashCollisionException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    /// <param name="message">What went wrong.</param>
    /// <param name="innerException">The error that caused this one.</param>
    public GitHashCollisionException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
