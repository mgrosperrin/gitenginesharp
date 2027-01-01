using System.Text;
using GitEngineSharp.Attributes;
using GitEngineSharp.Conversion;
using GitEngineSharp.Features;
using GitEngineSharp.Objects;
using GitEngineSharp.Packs;
using GitEngineSharp.Staging;

namespace GitEngineSharp.WorkingTree;

/// <summary>Gives the content of the files to write, converted according to their attributes.</summary>
internal sealed class CheckoutContents
{
    // The longest path that Linux accepts.
    private const int MaxTargetLength = 4095;

    private readonly GitRepository _repository;
    private readonly ConversionSettings _settings;
    private readonly AttributeReader _attributes;
    private readonly bool _hasSymbolicLinks;

    /// <param name="repository">The repository, which must have a working tree.</param>
    /// <param name="readAttributes">Gives the content of a ".gitattributes" file, or null if there is none.</param>
    /// <exception cref="GitInvalidDataException">A setting is invalid.</exception>
    public CheckoutContents(GitRepository repository, Func<GitPath, AttributeContent?> readAttributes)
    {
        _repository = repository;
        var disk = repository.Disk!;
        _settings = ConversionSettings.Read(disk.Configuration);
        var sources = AttributeSources.Load(disk.Configuration.Sources, disk.Configuration, disk.Location.CommonDirectory, disk.WorkTree);
        _attributes = new AttributeReader(readAttributes, sources, disk.Configuration.GetBoolean("core.ignoreCase") ?? false);
        _hasSymbolicLinks = disk.Configuration.GetBoolean("core.symlinks") ?? true;
    }

    /// <summary>Whether an entry is written as a real symbolic link, and not as a file that contains the target.</summary>
    public bool IsLink(IndexEntry entry) => entry.Mode == GitFileMode.SymbolicLink && _hasSymbolicLinks;

    /// <summary>Checks that an entry can be written, as far as possible without reading it. Its attributes are read now.</summary>
    /// <param name="entry">The entry.</param>
    /// <param name="support">Records what the file needs and that is not supported.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <exception cref="GitException">The object is missing, is not a file, is too large or is an invalid link.</exception>
    public void Check(IndexEntry entry, OperationSupport support, CancellationToken cancellationToken)
    {
        if (entry.Mode == GitFileMode.Submodule)
        {
            return;
        }

        var type = _repository.Objects.FindType(entry.Id) ?? throw new GitObjectNotFoundException(entry.Id);
        if (type != GitObjectType.Blob)
        {
            throw new GitInvalidDataException($"The object {entry.Id} of '{Show(entry)}' is of type {type}, not {GitObjectType.Blob}.");
        }

        var length = _repository.ReadLength(entry.Id);
        if (length > PackLimits.Default.MaxContentLength)
        {
            throw new GitException($"The file '{Show(entry)}' is too large to be written: its size exceeds 1 GB.");
        }

        if (!IsLink(entry))
        {
            if (entry.Mode != GitFileMode.SymbolicLink)
            {
                CreateConversion(entry.Path).CheckCheckout(support);
            }

            return;
        }

        if (length > MaxTargetLength)
        {
            throw new GitInvalidDataException($"The target of the symbolic link '{Show(entry)}' is too long.");
        }

        ReadTarget(entry, cancellationToken);
    }

    /// <summary>Reads the content of a file.</summary>
    /// <param name="entry">The entry.</param>
    /// <param name="warn">Receives a text for each thing that Git reports without failing.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <exception cref="GitException">The object is corrupted.</exception>
    public ReadOnlyMemory<byte> Read(IndexEntry entry, Action<string> warn, CancellationToken cancellationToken)
    {
        var content = _repository.ReadBlob(entry.Id, cancellationToken).Content;
        return entry.Mode == GitFileMode.SymbolicLink ? content : CreateConversion(entry.Path).CheckOut(content, entry.Id, warn);
    }

    /// <summary>Reads the target of a symbolic link.</summary>
    /// <exception cref="GitInvalidDataException">No link can have this target, or .NET cannot create it.</exception>
    public string ReadTarget(IndexEntry entry, CancellationToken cancellationToken)
    {
        try
        {
            var target = GitText.StrictUtf8.GetString(_repository.ReadBlob(entry.Id, cancellationToken).Content.Span);
            if (target.Length == 0 || target.Contains('\0', StringComparison.Ordinal))
            {
                throw new GitInvalidDataException($"The target of the symbolic link '{Show(entry)}' is invalid.");
            }

            return OperatingSystem.IsWindows() ? target.Replace('/', '\\') : target;
        }
        catch (DecoderFallbackException e)
        {
            throw new GitInvalidDataException($"The target of the symbolic link '{Show(entry)}' is not valid UTF-8, which is not supported.", e);
        }
    }

    private static string Show(IndexEntry entry) => UntrustedText.Neutralize(entry.Path.ToString());

    private FileConversion CreateConversion(GitPath path) =>
        new(path, _attributes.Get(path), _repository.Configuration!, _settings, _repository.Options);
}
