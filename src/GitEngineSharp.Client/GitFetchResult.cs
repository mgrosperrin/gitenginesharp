namespace GitEngineSharp;

/// <summary>The result of a fetch.</summary>
public sealed class GitFetchResult
{
    internal GitFetchResult(IReadOnlyList<GitReferenceUpdate> updates, int receivedObjectCount, IReadOnlyList<string> serverMessages)
    {
        Updates = updates;
        ReceivedObjectCount = receivedObjectCount;
        ServerMessages = serverMessages;
    }

    /// <summary>The references that differ from those of the server before the fetch, in the order of their names.</summary>
    public IReadOnlyList<GitReferenceUpdate> Updates { get; }

    /// <summary>How many objects were added to the repository.</summary>
    public int ReceivedObjectCount { get; }

    /// <summary>What the server said for humans, line by line. Safe to show.</summary>
    public IReadOnlyList<string> ServerMessages { get; }
}
