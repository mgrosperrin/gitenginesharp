namespace GitEngineSharp.Attributes;

/// <summary>An attribute on a line of an attributes file.</summary>
internal readonly record struct AttributeAssignment(string Name, AttributeValue Value);
