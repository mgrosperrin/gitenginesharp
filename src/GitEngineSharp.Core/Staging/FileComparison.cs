namespace GitEngineSharp.Staging;

/// <summary>What the properties of a file tell about its content, compared with an entry of the index.</summary>
internal enum FileComparison
{
    /// <summary>The file is the one of the index.</summary>
    Same,

    /// <summary>The content must be compared: the properties are different, or changed too recently to be conclusive.</summary>
    Unknown,

    /// <summary>The size is different. So is the content, unless a filter or a conversion of line endings applies to the file.</summary>
    DifferentSize,

    /// <summary>The file is different whatever its content is: it does not have the same mode, or was never really added.</summary>
    Different,
}
