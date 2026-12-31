using System.Net;

namespace GitEngineSharp;

/// <summary>The server refused an HTTP request, or did not answer as a Git server.</summary>
public sealed class GitHttpException : GitException
{
    /// <summary>Creates the exception with a default message.</summary>
    public GitHttpException()
        : base("The server refused the HTTP request.")
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">What went wrong.</param>
    public GitHttpException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    /// <param name="message">What went wrong.</param>
    /// <param name="innerException">The error that caused this one.</param>
    public GitHttpException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Creates the exception with a message and the status that the server returned.</summary>
    /// <param name="message">What went wrong.</param>
    /// <param name="statusCode">The status of the response.</param>
    public GitHttpException(string message, HttpStatusCode statusCode)
        : base(message) => StatusCode = statusCode;

    /// <summary>
    /// The status of the response, such as <see cref="HttpStatusCode.Unauthorized"/> if the credentials are missing or
    /// refused. Null if the status is not the problem.
    /// </summary>
    public HttpStatusCode? StatusCode { get; }
}
