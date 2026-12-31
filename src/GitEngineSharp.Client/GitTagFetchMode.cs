namespace GitEngineSharp;

/// <summary>Which tags a fetch retrieves.</summary>
public enum GitTagFetchMode
{
    /// <summary>
    /// As Git by default: the tags of the commits that are retrieved. A clone of all the branches retrieves all the tags.
    /// </summary>
    Following,

    /// <summary>All the tags, with what they designate.</summary>
    All,

    /// <summary>No tag.</summary>
    None,
}
