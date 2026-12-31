namespace GitEngineSharp.Attributes;

/// <summary>The attributes of a path.</summary>
internal sealed class AttributeSet(IReadOnlyDictionary<string, AttributeValue> values)
{
    /// <summary>The attributes that a rule mentions, including those that it makes unspecified.</summary>
    public IReadOnlyDictionary<string, AttributeValue> Values { get; } = values;

    /// <summary>Gives the state of an attribute, such as "merge" or "export-ignore".</summary>
    public AttributeValue this[string name] => Values.GetValueOrDefault(name);
}
