namespace GitEngineSharp;

/// <summary>An object is not in the repository.</summary>
public sealed class GitObjectNotFoundException : GitException
{
    /// <summary>Creates the exception with a default message.</summary>
    public GitObjectNotFoundException()
        : base("The object is not in the repository.")
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">What went wrong.</param>
    public GitObjectNotFoundException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    /// <param name="message">What went wrong.</param>
    /// <param name="innerException">The error that caused this one.</param>
    public GitObjectNotFoundException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    internal GitObjectNotFoundException(ObjectId id)
        : base($"The object {id} is not in the repository.") => ObjectId = id;

    /// <summary>The ID of the missing object, if it is known.</summary>
    public ObjectId? ObjectId { get; }
}
