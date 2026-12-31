namespace GitEngineSharp.Diff;

/// <summary>A change, and whether the options ignore it.</summary>
internal readonly record struct DetectedChange(GitLineChange Lines, bool IsIgnored);
