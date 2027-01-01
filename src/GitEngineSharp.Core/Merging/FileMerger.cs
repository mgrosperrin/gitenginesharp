using System.Buffers;
using GitEngineSharp.Attributes;
using GitEngineSharp.Diff;
using GitEngineSharp.Objects;

namespace GitEngineSharp.Merging;

/// <summary>Merges the versions of a single file: its mode and its content.</summary>
/// <param name="objects">The objects of the repository, to which the merged contents are added.</param>
/// <param name="attributes">The attributes of the files.</param>
/// <param name="settings">The settings of the merge.</param>
/// <param name="input">What is being merged.</param>
internal sealed class FileMerger(MergeObjects objects, AttributeReader attributes, MergeSettings settings, TreeMergeInput input)
{
    /// <summary>Merges a file that both sides have, with the same type.</summary>
    /// <param name="path">The path that determines the attributes.</param>
    /// <param name="base">The version of the common ancestor, if any.</param>
    /// <param name="ours">Our version.</param>
    /// <param name="theirs">Their version.</param>
    /// <param name="isMergedAgain">Whether the result can be merged with another file: its markers must then differ from those of this merge.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <exception cref="GitFeatureNotSupportedException">An external program should merge the file.</exception>
    public MergedFile Merge(
        GitPath path, GitFileVersion? @base, GitFileVersion ours, GitFileVersion theirs, bool isMergedAgain, CancellationToken cancellationToken)
    {
        var takesTheirMode = ours.Mode == theirs.Mode || ours.Mode == @base?.Mode;
        var mode = takesTheirMode ? theirs.Mode : ours.Mode;
        var isModeMerged = takesTheirMode || theirs.Mode == @base?.Mode;
        var (id, conflict) = ours.Id == theirs.Id || ours.Id == @base?.Id ? (theirs.Id, null)
            : theirs.Id == @base?.Id ? (ours.Id, null)
            : MergeContents(path, @base, ours, theirs, isMergedAgain, cancellationToken);
        return new MergedFile(mode, id, conflict ?? (isModeMerged ? null : GitTreeConflictKind.Content));
    }

    private (ObjectId Id, GitTreeConflictKind? Conflict) MergeContents(
        GitPath path, GitFileVersion? @base, GitFileVersion ours, GitFileVersion theirs, bool isMergedAgain, CancellationToken cancellationToken)
    {
        if (ours.Mode.IsRegular())
        {
            return MergeText(path, @base, ours, theirs, isMergedAgain, cancellationToken);
        }

        // The history of a submodule is in another repository.
        var isSubmodule = ours.Mode == GitFileMode.Submodule;
        if (input.IsAncestor && @base is { } ancestor)
        {
            return (ancestor.Id, GitTreeConflictKind.Content);
        }

        return settings.Options.ContentResolution is { } resolution && !isSubmodule
            ? (resolution == GitConflictResolution.Ours ? ours.Id : theirs.Id, null)
            : (ours.Id, isSubmodule ? GitTreeConflictKind.Submodule : GitTreeConflictKind.Content);
    }

    private (ObjectId Id, GitTreeConflictKind? Conflict) MergeText(
        GitPath path, GitFileVersion? @base, GitFileVersion ours, GitFileVersion theirs, bool isMergedAgain, CancellationToken cancellationToken)
    {
        var driver = MergeDriver.Read(attributes.Get(path), path, settings);

        // Something else than a file has no line in common with a file.
        var ancestor = @base is { } version && version.Mode.IsRegular() ? version : (GitFileVersion?)null;
        var isTooLarge = new[] { ancestor?.Id, ours.Id, theirs.Id }.Any(id => id is { } blob && objects.FindLength(blob) > GitTextDiff.MaxContentLength);
        if (driver.Method != MergeMethod.Binary && !isTooLarge)
        {
            var merge = GitContentMerge.Merge(
                ancestor is { } known ? Read(known.Id, cancellationToken) : default,
                Read(ours.Id, cancellationToken),
                Read(theirs.Id, cancellationToken),
                settings.Options.Whitespace,
                LineAlgorithm.Histogram,
                cancellationToken);
            if (merge.Status != GitContentMergeStatus.Binary)
            {
                return WriteText(path, merge, driver, @base, ours, theirs, isMergedAgain, cancellationToken);
            }
        }

        return input.IsAncestor ? (ancestor?.Id ?? Write(default), null)
            : settings.Options.ContentResolution is { } resolution ? (resolution == GitConflictResolution.Ours ? ours.Id : theirs.Id, null)
            : (ours.Id, GitTreeConflictKind.Binary);
    }

    private (ObjectId Id, GitTreeConflictKind? Conflict) WriteText(
        GitPath path,
        GitContentMerge merge,
        MergeDriver driver,
        GitFileVersion? @base,
        GitFileVersion ours,
        GitFileVersion theirs,
        bool isMergedAgain,
        CancellationToken cancellationToken)
    {
        // The conflicts of an ancestor are kept, since those that see the final result may have solved them in the same way.
        var resolution = driver.Method == MergeMethod.Union ? GitConflictResolution.Union : input.IsAncestor ? null : settings.Options.ContentResolution;
        var output = new ArrayBufferWriter<byte>();
        if (resolution is { } given)
        {
            merge.WriteMerged(output, given, cancellationToken);
            return (Write(output.WrittenMemory), null);
        }

        // If the file was renamed, the reader must know the path of each version.
        var hasSameName = ours.Path == theirs.Path && (@base is null || @base.Value.Path == ours.Path);
        var markers = new GitConflictMarkers
        {
            Style = settings.ConflictStyle,
            BaseLabel = GetLabel(input.Labels.Base, @base?.Path ?? path),
            OursLabel = GetLabel(input.Labels.Ours, ours.Path),
            TheirsLabel = GetLabel(input.Labels.Theirs, theirs.Path),
            Size = GitConflictMarkers.LimitSize((long)driver.MarkerSize + (2 * input.Depth) + (isMergedAgain ? 1 : 0)),
        };
        merge.WriteWithConflictMarkers(output, markers, cancellationToken);
        return (Write(output.WrittenMemory), merge.Status == GitContentMergeStatus.Merged ? null : GitTreeConflictKind.Content);

        string GetLabel(string name, GitPath versionPath) => hasSameName ? name : GitConflictMarkers.ToLabel($"{name}:{versionPath}");
    }

    private ReadOnlyMemory<byte> Read(ObjectId id, CancellationToken cancellationToken) => objects.Repository.ReadBlob(id, cancellationToken).Content;

    private ObjectId Write(ReadOnlyMemory<byte> content)
    {
        var blob = GitBlob.Create(content, objects.Algorithm);
        objects.Add(blob);
        return blob.Id;
    }
}
