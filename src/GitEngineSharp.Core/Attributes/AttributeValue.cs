namespace GitEngineSharp.Attributes;

/// <summary>The state of an attribute for a path.</summary>
/// <param name="State">The state.</param>
/// <param name="Text">The value, only for <see cref="AttributeState.Value"/>.</param>
internal readonly record struct AttributeValue(AttributeState State, string? Text = null)
{
    public bool IsSet => State == AttributeState.Set;

    /// <summary>As "git check-attr" shows it.</summary>
    public override string ToString() => State switch
    {
        AttributeState.Set => "set",
        AttributeState.Unset => "unset",
        AttributeState.Value => Text!,
        _ => "unspecified",
    };
}
