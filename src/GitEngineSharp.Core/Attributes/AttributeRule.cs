using GitEngineSharp.Files;

namespace GitEngineSharp.Attributes;

/// <summary>A line of an attributes file: the files concerned and what they receive.</summary>
internal readonly record struct AttributeRule(PathPattern Pattern, AttributeAssignment[] Assignments);
