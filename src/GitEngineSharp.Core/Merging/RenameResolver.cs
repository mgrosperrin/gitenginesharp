using GitEngineSharp.Objects;

namespace GitEngineSharp.Merging;

/// <summary>Brings together the versions of the renamed files, at their new path.</summary>
/// <param name="input">What is being merged.</param>
/// <param name="table">The versions. They are changed.</param>
/// <param name="files">Merges the contents that must be before the others.</param>
/// <param name="report">Receives the conflicts.</param>
internal sealed class RenameResolver(TreeMergeInput input, MergeTable table, FileMerger files, MergeReport report)
{
    public void Resolve(IReadOnlyList<MergeRename> renames, CancellationToken cancellationToken)
    {
        foreach (var group in renames.GroupBy(r => r.OldPath).OrderBy(g => g.Key))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var old = table[group.Key];
            if (group.ToList() is [var ours, var theirs])
            {
                if (ours.NewPath == theirs.NewPath)
                {
                    // As in Git, the labels of conflicts then ignore the old path.
                    table[ours.NewPath].Base = old.Base is { } version ? version with { Path = ours.NewPath } : null;
                    old.Base = null;
                }
                else
                {
                    ResolveBoth(old, ours.NewPath, theirs.NewPath, cancellationToken);
                }
            }
            else
            {
                ResolveOne(old, group.Single(), cancellationToken);
            }
        }
    }

    /// <summary>Both sides have renamed a file to different paths. Both of them receive what the sides have changed.</summary>
    private void ResolveBoth(MergeEntry old, GitPath ourPath, GitPath theirPath, CancellationToken cancellationToken)
    {
        var (ourEntry, theirEntry) = (table[ourPath], table[theirPath]);
        var (ours, theirs) = (ourEntry[MergeSide.Ours]!.Value, theirEntry[MergeSide.Theirs]!.Value);
        var merged = files.Merge(
            old.Path, old.Base, ours with { Path = ourPath }, theirs with { Path = theirPath }, isMergedAgain: true, cancellationToken);
        report.Add(
            GitTreeConflictKind.RenamedTwice,
            old.Path,
            [ourPath, theirPath],
            $"'{old.Path}' was renamed to '{ourPath}' in {input.Labels.Ours} and to '{theirPath}' in {input.Labels.Theirs}.");
        ReportBinary(old.Path, merged);

        // The merge of a binary file is our version. As in Git, each path then keeps its own one, unless their side has changed the mode.
        if (merged.Conflict != GitTreeConflictKind.Binary || merged.Mode != ours.Mode)
        {
            ourEntry[MergeSide.Ours] = ours with { Mode = merged.Mode, Id = merged.Id };
            theirEntry[MergeSide.Theirs] = theirs with { Mode = merged.Mode, Id = merged.Id };
        }

        old.HasPathConflict = ourEntry.HasPathConflict = theirEntry.HasPathConflict = true;
    }

    /// <summary>Only one side has renamed a file. What the other side did with it goes to the new path.</summary>
    private void ResolveOne(MergeEntry old, MergeRename rename, CancellationToken cancellationToken)
    {
        var (side, other) = (rename.Side, rename.Side.GetOther());
        var target = table[rename.NewPath];
        var renamed = target[side]!.Value;
        var isTargetFree = target[other] is null;
        if (old[other] is not { } unmoved)
        {
            report.Add(
                GitTreeConflictKind.RenamedAndDeleted,
                rename.NewPath,
                [old.Path],
                $"'{old.Path}' was renamed to '{rename.NewPath}' in {input.Labels[side]}, but deleted in {input.Labels[other]}.");
            target.HasPathConflict = true;
            if (isTargetFree)
            {
                target.Base = old.Base;
            }
        }
        else if (unmoved.Mode.IsRegular() != renamed.Mode.IsRegular())
        {
            // The other side has replaced the file by something else, which stays there.
            target.Base = old.Base;
            target.IsReplaced = true;
            old.Base = null;
            return;
        }
        else if (isTargetFree)
        {
            target.Base = old.Base;
            target[other] = unmoved;
            target.IsReplaced = !unmoved.Mode.HasSameType(renamed.Mode);
        }
        else
        {
            var named = renamed with { Path = rename.NewPath };
            var (ours, theirs) = side == MergeSide.Ours ? (named, unmoved) : (unmoved, named);
            var merged = files.Merge(rename.NewPath, old.Base, ours, theirs, isMergedAgain: true, cancellationToken);
            target[side] = renamed with { Mode = merged.Mode, Id = merged.Id };
            ReportBinary(old.Path, merged);
            if (merged.Conflict is not null)
            {
                report.Add(
                    GitTreeConflictKind.RenamedToSamePath,
                    rename.NewPath,
                    [old.Path],
                    $"'{old.Path}', renamed to '{rename.NewPath}', has conflicts and is also at the path of another file.");
            }
        }

        old.Base = null;
        old[other] = null;
    }

    private void ReportBinary(GitPath path, MergedFile merged)
    {
        if (merged.Conflict == GitTreeConflictKind.Binary)
        {
            report.Add(GitTreeConflictKind.Binary, path, $"'{path}' cannot be merged line by line.");
        }
    }
}
