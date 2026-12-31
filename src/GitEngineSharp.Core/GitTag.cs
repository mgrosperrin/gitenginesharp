using GitEngineSharp.Objects;
using GitEngineSharp.References;

namespace GitEngineSharp;

/// <summary>An annotated tag: a name given to an object, with an author, a date and a message.</summary>
/// <remarks>A lightweight tag has no such object: it is only a reference to a commit.</remarks>
public sealed class GitTag : GitObject
{
    private GitTag(ReadOnlyMemory<byte> content, TagFields fields, GitHashAlgorithm algorithm)
        : base(GitObjectType.Tag, content, algorithm)
    {
        TargetId = fields.TargetId;
        TargetType = fields.TargetType;
        Name = fields.Name;
        Tagger = fields.Tagger;
        Message = fields.Message;
        AdditionalHeaders = Array.AsReadOnly(fields.AdditionalHeaders);
    }

    /// <summary>The object that is tagged, usually a commit.</summary>
    public ObjectId TargetId { get; }

    /// <summary>The type of the object that is tagged. It can be another tag.</summary>
    public GitObjectType TargetType { get; }

    /// <summary>The short name, such as "v1.0.0". Nothing guarantees that the reference has the same name.</summary>
    public string Name { get; }

    /// <summary>Who created the tag, or null for very old tags.</summary>
    public GitIdentity? Tagger { get; }

    /// <summary>The message, usually ending with a line feed. If the tag is signed, it ends with the signature, which is not verified.</summary>
    public string Message { get; }

    /// <summary>The headers that have no property of their own, in order.</summary>
    public IReadOnlyList<GitObjectHeader> AdditionalHeaders { get; }

    /// <summary>Creates a tag.</summary>
    /// <param name="name">The short name, such as "v1.0.0".</param>
    /// <param name="targetId">The object to tag. It sets the hash algorithm.</param>
    /// <param name="tagger">Who creates the tag.</param>
    /// <param name="message">The message. As with Git, a line feed is added at the end if there is none.</param>
    /// <param name="targetType">The type of the object to tag.</param>
    /// <returns>The tag.</returns>
    /// <exception cref="ArgumentException">
    /// The name is not valid for a tag, the ID is null, the type is unknown, the message contains NUL or invalid Unicode, or an
    /// identity read from a malformed object cannot be written.
    /// </exception>
    public static GitTag Create(
        string name, ObjectId targetId, GitIdentity tagger, string message, GitObjectType targetType = GitObjectType.Commit)
    {
        ReferenceNameRules.ThrowIfCreationRefused(ReferenceNameRules.GetTagName(name), nameof(name));
        ArgumentNullException.ThrowIfNull(tagger);
        tagger.ThrowIfNotWritable(nameof(tagger));
        ArgumentNullException.ThrowIfNull(message);
        if (targetId.IsNull)
        {
            throw new ArgumentException("The ID of the target is null.", nameof(targetId));
        }

        if (targetType is not (GitObjectType.Commit or GitObjectType.Tree or GitObjectType.Blob or GitObjectType.Tag))
        {
            throw new ArgumentException("The type of the target is unknown.", nameof(targetType));
        }

        var fields = new TagFields(targetId, targetType, name, tagger, GitText.PrepareMessage(message, nameof(message)), []);
        return new GitTag(TagFormat.Write(fields), fields, targetId.Algorithm);
    }

    /// <summary>Reads a tag from its serialized content.</summary>
    /// <param name="content">The content of the object. It must not change afterwards.</param>
    /// <param name="algorithm">The hash algorithm of the repository.</param>
    /// <returns>The tag.</returns>
    /// <remarks>The name is not checked, and a malformed author or date gives an empty value, not an error.</remarks>
    /// <exception cref="GitInvalidDataException">The content is not a tag.</exception>
    /// <exception cref="GitHashCollisionException">The content is part of a SHA-1 collision attack.</exception>
    public static GitTag Parse(ReadOnlyMemory<byte> content, GitHashAlgorithm algorithm = GitHashAlgorithm.Sha1) =>
        new(content, TagFormat.Read(content.Span, algorithm), algorithm);
}
