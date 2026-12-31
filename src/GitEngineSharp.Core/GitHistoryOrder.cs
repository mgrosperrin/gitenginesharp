namespace GitEngineSharp;

/// <summary>The order in which commits are listed. They are those of "git log".</summary>
public enum GitHistoryOrder
{
    /// <summary>The most recent commits first, as they are discovered. Only this order, and without exclusion, gives the first commits without reading all.</summary>
    Default,

    /// <summary>The most recent commits first, but never a commit before those that come from it: "--date-order".</summary>
    Date,

    /// <summary>Never a commit before those that come from it, and without mixing parallel branches: "--topo-order".</summary>
    Topological,
}
