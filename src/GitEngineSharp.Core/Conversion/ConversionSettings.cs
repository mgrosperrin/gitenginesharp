namespace GitEngineSharp.Conversion;

/// <summary>What the configuration says about the conversion of files.</summary>
internal sealed record ConversionSettings
{
    private static readonly char[] ListSeparators = [',', ' ', '\t', '\r', '\n'];

    public AutomaticCrlf AutomaticCrlf { get; private init; }

    /// <summary>Whether text files have CRLF in the working tree when their attributes do not say it.</summary>
    public bool UsesCrlf { get; private init; }

    public IrreversibleConversion IrreversibleConversion { get; private init; }

    /// <summary>The encodings for which Git checks that a content is the same once converted in both directions.</summary>
    public IReadOnlyList<string> CheckedEncodings { get; private init; } = [];

    /// <exception cref="GitInvalidDataException">A value is invalid.</exception>
    public static ConversionSettings Read(GitConfiguration configuration)
    {
        var automatic = IsValue("core.autocrlf", "input") ? AutomaticCrlf.Input
            : configuration.GetBoolean("core.autocrlf") == true ? AutomaticCrlf.On
            : AutomaticCrlf.Off;
        return new ConversionSettings
        {
            AutomaticCrlf = automatic,
            UsesCrlf = automatic switch
            {
                AutomaticCrlf.On => true,
                AutomaticCrlf.Input => false,
                _ => IsValue("core.eol", "crlf") || (OperatingSystem.IsWindows() && !IsValue("core.eol", "lf")),
            },
            IrreversibleConversion = IsValue("core.safecrlf", "warn") ? IrreversibleConversion.Warn
                : configuration.GetBoolean("core.safecrlf") switch
                {
                    null => IrreversibleConversion.Warn,
                    true => IrreversibleConversion.Refuse,
                    false => IrreversibleConversion.Accept,
                },
            CheckedEncodings = (configuration.GetString("core.checkRoundtripEncoding") ?? "SHIFT-JIS")
                .Split(ListSeparators, StringSplitOptions.RemoveEmptyEntries),
        };

        bool IsValue(string key, string value) =>
            configuration.GetAll(key) is [.., var last] && string.Equals(last.Value, value, StringComparison.OrdinalIgnoreCase);
    }
}
