using GitEngineSharp.Attributes;
using GitEngineSharp.Features;

namespace GitEngineSharp.Conversion;

/// <summary>How a file changes between the working tree and the repository, according to its attributes and the configuration.</summary>
/// <remarks>
/// Only for files, not for symbolic links. A content to convert is held in memory: its size is limited to 2 GB. When
/// <see cref="IsChangedByAdd"/> or <see cref="IsChangedByCheckout"/> is false, there is no conversion, and thus no need to read it whole.
/// Git does the same, whatever "core.bigFileThreshold".
/// </remarks>
internal sealed class FileConversion
{
    private readonly GitPath _path;
    private readonly GitConfiguration _configuration;
    private readonly ConversionSettings _settings;
    private readonly GitRepositoryOptions _options;
    private readonly AttributeValue _filter;
    private readonly LineEndings? _lineEndings;
    private readonly bool _hasIdent;

    // Null if the file is in UTF-8. The encoding is null if it is not available.
    private readonly string? _encodingName;
    private readonly WorkingTreeEncoding? _encoding;

    /// <param name="path">The path of the file.</param>
    /// <param name="attributes">Its attributes.</param>
    /// <param name="configuration">The configuration, which defines the filters.</param>
    /// <param name="settings">What this configuration says about the conversion.</param>
    /// <param name="options">What to do with filters.</param>
    /// <exception cref="GitInvalidDataException">The attribute "working-tree-encoding" has no value. Git refuses it too.</exception>
    public FileConversion(
        GitPath path, AttributeSet attributes, GitConfiguration configuration, ConversionSettings settings, GitRepositoryOptions options)
    {
        _path = path;
        _configuration = configuration;
        _settings = settings;
        _options = options;
        _filter = attributes[FilterAttribute.Name];
        _hasIdent = attributes["ident"].IsSet;
        TextRule = GetTextRule(attributes);
        _lineEndings = CreateLineEndings(TextRule, settings);

        var encoding = attributes["working-tree-encoding"];
        if (encoding.IsSet)
        {
            throw new GitInvalidDataException($"The attribute 'working-tree-encoding' of '{ShownPath}' has no value.");
        }

        if (encoding.Text is { Length: > 0 } name && !WorkingTreeEncoding.IsUtf8(name))
        {
            _encodingName = name;
            _encoding = WorkingTreeEncoding.Find(name);
        }
    }

    /// <summary>
    /// Whether Git converts the file piece by piece during a checkout, and not as a whole. The attribute "ident" then has other rules.
    /// </summary>
    private bool IsStreamed =>
        _encodingName is null
        && TextRule is not (TextRule.Auto or TextRule.AutoCrlf)
        && !(TextRule == TextRule.Unspecified && _settings.AutomaticCrlf == AutomaticCrlf.On);

    /// <summary>What the attributes say about line endings, without the configuration.</summary>
    public TextRule TextRule { get; }

    /// <summary>Whether adding the file can change its content.</summary>
    public bool IsChangedByAdd => _lineEndings is not null || _hasIdent || _encodingName is not null;

    /// <summary>Whether a checkout can change the content.</summary>
    public bool IsChangedByCheckout => _lineEndings is { UsesCrlf: true } || _hasIdent || _encodingName is not null;

    private string ShownPath => UntrustedText.Neutralize(_path.ToString());

    /// <summary>
    /// Whether adding the file stores its content as it is, according to statistics that do not need the whole content in memory. False if
    /// this is not known.
    /// </summary>
    /// <param name="measure">Computes the statistics of the content. Not called if they are useless.</param>
    public bool IsKeptByAdd(Func<TextStatistics> measure) =>
        !_hasIdent && _encodingName is null && (_lineEndings is null || _lineEndings.IsKeptByAdd(measure()));

    /// <summary>Records what prevents the file from being added.</summary>
    /// <param name="support">The operation.</param>
    /// <param name="isLfsContent">Whether the file is what Git LFS would store in Git, such as a pointer.</param>
    /// <exception cref="GitInvalidDataException">The configuration of the filter is invalid.</exception>
    public void CheckAdd(OperationSupport support, bool isLfsContent) => Check(support, "clean", isLfsContent, _encoding is { CanRead: true });

    /// <summary>Records what prevents the file from being checked out.</summary>
    /// <param name="support">The operation.</param>
    /// <exception cref="GitInvalidDataException">The configuration of the filter is invalid.</exception>
    public void CheckCheckout(OperationSupport support) => Check(support, "smudge", isLfsContent: false, _encoding is not null);

    /// <summary>Converts the content of the working tree to what Git stores.</summary>
    /// <param name="content">The content of the file.</param>
    /// <param name="isStored">
    /// Whether the result will be stored. Otherwise, it is only compared: an invalid content is left as it is, and nothing tells that the
    /// conversion is not reversible.
    /// </param>
    /// <param name="readIndexed">
    /// Gives the content that the index has for the file, or null if there is none. The parameter itself is null to normalize line endings whatever
    /// the index has.
    /// </param>
    /// <param name="warn">Receives a text for each thing that Git reports without failing.</param>
    /// <returns>The new content, or the same one if nothing changes.</returns>
    /// <exception cref="GitFeatureNotSupportedException">The file needs a filter, or an encoding that is not available.</exception>
    /// <exception cref="GitInvalidDataException">The content is stored, but is not valid in its encoding.</exception>
    /// <exception cref="GitException">The conversion is not reversible, and "core.safecrlf" forbids it.</exception>
    public ReadOnlyMemory<byte> ToRepository(
        ReadOnlyMemory<byte> content, bool isStored, Func<ReadOnlyMemory<byte>?>? readIndexed, Action<string> warn)
    {
        var support = new OperationSupport(_options);
        CheckAdd(support, LfsPointer.IsStoredAsIs(content.Span));
        support.ThrowIfUnsupported();
        if (content.IsEmpty)
        {
            return content;
        }

        content = Decode(content, isStored, warn);
        if (_lineEndings is not null && !content.IsEmpty)
        {
            var isChecked = isStored && _settings.IrreversibleConversion != IrreversibleConversion.Accept;
            content = _lineEndings.ToRepository(content, readIndexed, isChecked ? ReportIrreversible : null);
        }

        return _hasIdent ? IdentKeyword.ToRepository(content) : content;

        void ReportIrreversible(string change)
        {
            if (_settings.IrreversibleConversion == IrreversibleConversion.Refuse)
            {
                throw new GitException($"{change} in '{ShownPath}', which the configuration 'core.safecrlf' forbids.");
            }

            warn($"{change} in '{ShownPath}' by a checkout.");
        }
    }

    /// <summary>Converts what Git stores to the content of the working tree, like "git cat-file --filters".</summary>
    /// <param name="content">The content of the blob.</param>
    /// <param name="id">The ID of the blob.</param>
    /// <param name="warn">
    /// Receives a text for each thing that Git reports without failing. In particular, a content that cannot be written in the encoding of the
    /// file is left in UTF-8.
    /// </param>
    /// <returns>The new content, or the same one if nothing changes.</returns>
    /// <exception cref="GitFeatureNotSupportedException">The file needs a filter, or an encoding that is not available.</exception>
    public ReadOnlyMemory<byte> ToWorkingTree(ReadOnlyMemory<byte> content, ObjectId id, Action<string> warn) =>
        ToWorkingTree(content, id, isStreamed: false, warn);

    /// <summary>Converts what Git stores to the content of the working tree, like "git checkout".</summary>
    /// <inheritdoc cref="ToWorkingTree(ReadOnlyMemory{byte}, ObjectId, Action{string})"/>
    public ReadOnlyMemory<byte> CheckOut(ReadOnlyMemory<byte> content, ObjectId id, Action<string> warn) =>
        ToWorkingTree(content, id, IsStreamed, warn);

    private ReadOnlyMemory<byte> ToWorkingTree(ReadOnlyMemory<byte> content, ObjectId id, bool isStreamed, Action<string> warn)
    {
        var support = new OperationSupport(_options);
        CheckCheckout(support);
        support.ThrowIfUnsupported();
        if (content.IsEmpty)
        {
            return content;
        }

        content = !_hasIdent ? content
            : isStreamed ? IdentKeyword.CheckOut(content, id)
            : IdentKeyword.ToWorkingTree(content, id);
        content = _lineEndings?.ToWorkingTree(content) ?? content;
        if (_encoding is null)
        {
            return content;
        }

        if (_encoding.ToWorkingTree(content) is { } encoded)
        {
            return encoded;
        }

        warn($"'{ShownPath}' cannot be converted from UTF-8 to {UntrustedText.Neutralize(_encodingName!)}: it is left as it is.");
        return content;
    }

    private static TextRule GetTextRule(AttributeSet attributes)
    {
        // "crlf" is the old name of "text". It is ignored if "text" says something.
        var rule = Read(attributes["text"]);
        rule = rule == TextRule.Unspecified ? Read(attributes["crlf"]) : rule;
        return (rule, attributes["eol"].Text) switch
        {
            (TextRule.Binary, _) => rule,
            (TextRule.Auto, "lf") => TextRule.AutoLf,
            (TextRule.Auto, "crlf") => TextRule.AutoCrlf,
            (_, "lf") => TextRule.TextLf,
            (_, "crlf") => TextRule.TextCrlf,
            _ => rule,
        };

        static TextRule Read(AttributeValue value) => value switch
        {
            { State: AttributeState.Set } => TextRule.Text,
            { State: AttributeState.Unset } => TextRule.Binary,
            { Text: "auto" } => TextRule.Auto,
            { Text: "input" } => TextRule.TextLf,
            _ => TextRule.Unspecified,
        };
    }

    /// <summary>Returns null if nothing must be converted.</summary>
    private static LineEndings? CreateLineEndings(TextRule rule, ConversionSettings settings) => rule switch
    {
        TextRule.Binary => null,
        TextRule.Unspecified when settings.AutomaticCrlf == AutomaticCrlf.Off => null,
        TextRule.Unspecified or TextRule.Auto => new LineEndings(isAutomatic: true, settings.UsesCrlf),
        TextRule.AutoLf => new LineEndings(isAutomatic: true, usesCrlf: false),
        TextRule.AutoCrlf => new LineEndings(isAutomatic: true, usesCrlf: true),
        TextRule.TextLf => new LineEndings(isAutomatic: false, usesCrlf: false),
        TextRule.TextCrlf => new LineEndings(isAutomatic: false, usesCrlf: true),
        _ => new LineEndings(isAutomatic: false, settings.UsesCrlf),
    };

    private void Check(OperationSupport support, string command, bool isLfsContent, bool hasEncoding)
    {
        FilterAttribute.Check(_filter, _path, isLfsContent, name => FilterAttribute.IsConfigured(_configuration, name, command), support);
        if (_encodingName is not null && !hasEncoding)
        {
            support.Require(
                GitFeature.WorkingTreeEncoding,
                $"the attribute 'working-tree-encoding={_encodingName}' of '{_path}'",
                "Store the file in UTF-8, or use an encoding such as UTF-16LE-BOM or CP1252.");
        }
    }

    private ReadOnlyMemory<byte> Decode(ReadOnlyMemory<byte> content, bool isStored, Action<string> warn)
    {
        if (_encoding is null)
        {
            return content;
        }

        try
        {
            var decoded = _encoding.ToRepository(content);
            if (isStored
                && _settings.CheckedEncodings.Contains(_encodingName, StringComparer.OrdinalIgnoreCase)
                && _encoding.ToWorkingTree(decoded)?.Span.SequenceEqual(content.Span) != true)
            {
                throw new GitInvalidDataException($"It would not be the same after a conversion from {UntrustedText.Neutralize(_encodingName!)} to UTF-8 and back.");
            }

            return decoded;
        }
        catch (GitInvalidDataException e)
        {
            var message = $"'{ShownPath}' cannot be converted to UTF-8. {e.Message}";
            if (isStored)
            {
                throw new GitInvalidDataException(message, e);
            }

            warn(message);
            return content;
        }
    }
}
