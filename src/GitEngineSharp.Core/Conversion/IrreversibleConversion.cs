namespace GitEngineSharp.Conversion;

/// <summary>
/// The values of "core.safecrlf": what to do when a file is added whose line endings would not be the same after a checkout.
/// </summary>
internal enum IrreversibleConversion
{
    Accept,

    /// <summary>The default value.</summary>
    Warn,

    Refuse,
}
