using System.Buffers;
using System.Text;
using GitEngineSharp.Committing;
using GitEngineSharp.Merging;
using GitEngineSharp.Objects;

namespace GitEngineSharp.Replaying;

/// <summary>Applies or undoes a commit with a three-way merge, and prepares the new commit.</summary>
internal sealed class CommitReplayer
{
    private const int ShortIdLength = 7;

    // Conflict markers repeat the title. A hostile one must not fill the memory.
    private const int MaxLabelTitleLength = 4096;

    private readonly GitRepository _repository;
    private readonly GitReplayOptions _options;

    /// <exception cref="ArgumentException">An identity cannot be written, or the message is invalid Unicode.</exception>
    public CommitReplayer(GitRepository repository, GitReplayOptions options)
    {
        options.Author?.ThrowIfNotWritable(nameof(options));
        options.Committer?.ThrowIfNotWritable(nameof(options));
        GitText.StrictUtf8.GetByteCount(options.Message ?? "");
        _repository = repository;
        _options = options;
    }

    public GitCommitReplay CherryPick(ObjectId commitId, ObjectId ontoId, CancellationToken cancellationToken)
    {
        var (source, parentId) = Read(commitId, cancellationToken);
        var author = _options.Author is { } given ? Write(given)
            : source.Author ?? throw new GitException("The commit has no author. The options must give one.");
        var message = GetMessage(source.Message);
        if (_options.RecordsOrigin)
        {
            var line = message.Length == 0 || message.EndsWith('\n') ? message : message + '\n';
            message = $"{line}{(MessageFooter.Exists(line) ? "" : "\n")}(cherry picked from commit {source.Commit.Id})\n";
        }

        message = new CommitMessage(_repository.Configuration).CleanCopy(message, _options.RecordsOrigin);
        ThrowIfNul(author);
        ThrowIfNul(message);
        var (label, parentLabel) = CreateLabels(source);
        return Replay(
            new Versions(parentId, parentLabel, source.Commit.Id, label), ontoId, id => new ReplayedCommit(id, message, () => author, GetCommitter), cancellationToken);
    }

    public GitCommitReplay Revert(ObjectId commitId, ObjectId ontoId, CancellationToken cancellationToken)
    {
        const string Start = "Revert \"";
        var (source, parentId) = Read(commitId, cancellationToken);

        // Git leaves the titles that already have several "Revert" as they are.
        var title = source.Title.StartsWith(Start, StringComparison.Ordinal) && !source.Title.AsSpan(Start.Length).StartsWith(Start, StringComparison.Ordinal)
            ? $"Reapply \"{source.Title[Start.Length..]}"
            : $"{Start}{source.Title}\"";
        var origin = source.Commit.ParentIds.Count > 1 ? $"{source.Commit.Id}, reversing\nchanges made to {parentId}" : $"{source.Commit.Id}";
        var message = new CommitMessage(_repository.Configuration).CleanCopy(GetMessage($"{title}\n\nThis reverts commit {origin}.\n"), hasNewLine: false);
        ThrowIfNul(message);

        // As for the committer, this error must not depend on the result of the merge.
        GetAuthor();
        var (label, parentLabel) = CreateLabels(source);
        return Replay(
            new Versions(source.Commit.Id, label, parentId, parentLabel), ontoId, id => new ReplayedCommit(id, message, () => Write(GetAuthor()), GetCommitter), cancellationToken);
    }

    /// <summary>Merges a branch into a single commit.</summary>
    public GitCommitReplay Squash(ObjectId branchId, ObjectId ontoId, CancellationToken cancellationToken)
    {
        var message = CombinedCommit.Prepare(_options.Message!, new CommitMessage(_repository.Configuration));
        GetAuthor();
        GetCommitter();
        var onto = _repository.ReadCommit(_repository.Objects.Peel(ontoId, cancellationToken), cancellationToken);
        var options = _options.Merge ?? new GitTreeMergeOptions();
        var merge = CommitMerger.Merge(_repository, onto.Id, branchId, options with { OursLabel = options.OursLabel ?? "HEAD" }, cancellationToken);
        return CreateResult(merge, onto, new ReplayedCommit(onto.Id, message, () => Write(GetAuthor()), GetCommitter));
    }

    /// <summary>Finds who creates a commit.</summary>
    /// <exception cref="GitException">Nothing tells it.</exception>
    internal static GitIdentity GetCommitter(GitRepository repository, GitIdentity? given) => given ?? repository.Disk?.Identities.GetCommitter(isStrict: true)
        ?? throw new GitException("A repository in memory does not know who creates the commit. The options must give the committer.");

    private static GitCommitReplay CreateResult(GitTreeMerge merge, GitCommit onto, ReplayedCommit commit) => new(
        !merge.IsClean ? GitReplayStatus.Conflicts : merge.TreeId == onto.TreeId ? GitReplayStatus.Unchanged : GitReplayStatus.Created, merge, commit);

    private static string Write(GitIdentity identity)
    {
        var writer = new ArrayBufferWriter<byte>();
        IdentityFormat.Write(writer, identity);
        return Encoding.Latin1.GetString(writer.WrittenSpan);
    }

    internal static void ThrowIfNul(string text)
    {
        if (text.Contains('\0', StringComparison.Ordinal))
        {
            throw new GitException("The author or the message of the commit contains NUL. The options must give another one.");
        }
    }

    internal static (string Commit, string Parent) CreateLabels(SourceCommit source)
    {
        var title = GitText.Decode(Encoding.Latin1.GetBytes(source.Title), null).TrimEnd('\r');
        title = title.Length > MaxLabelTitleLength ? title[..MaxLabelTitleLength] : title;
        var label = GitConflictMarkers.ToLabel($"{source.Commit.Id.ToString()[..ShortIdLength]} ({title})");
        return (label, $"parent of {label}");
    }

    /// <summary>Reads the commit, and finds the parent with which to compare it, or null for a first commit.</summary>
    private (SourceCommit Source, ObjectId? ParentId) Read(ObjectId commitId, CancellationToken cancellationToken)
    {
        var commit = _repository.ReadCommit(_repository.Objects.Peel(commitId, cancellationToken), cancellationToken);
        var parents = commit.ParentIds;
        if (parents.Count > 1 && _options.Mainline is null)
        {
            throw new GitException(
                $"The commit {commit.Id} is a merge. {nameof(GitReplayOptions)}.{nameof(GitReplayOptions.Mainline)} must tell with which parent to compare it.");
        }

        // As in Git, the first parent can be given even if there is no choice.
        var number = _options.Mainline ?? 1;
        if (number > Math.Max(parents.Count, 1))
        {
            throw new GitException($"The commit {commit.Id} does not have a parent {number}.");
        }

        if (_repository.Objects.Shallow.Contains(commit.Id))
        {
            throw new GitTruncatedHistoryException();
        }

        return (new SourceCommit(commit), parents.Count == 0 ? null : parents[number - 1]);
    }

    private GitCommitReplay Replay(Versions versions, ObjectId ontoId, Func<ObjectId, ReplayedCommit> createCommit, CancellationToken cancellationToken)
    {
        // An identity that is not known must not depend on the result of the merge to be an error.
        GetCommitter();
        var onto = _repository.ReadCommit(_repository.Objects.Peel(ontoId, cancellationToken), cancellationToken);
        var options = _options.Merge ?? new GitTreeMergeOptions();
        options = options with
        {
            OursLabel = options.OursLabel ?? "HEAD",
            BaseLabel = options.BaseLabel ?? versions.BaseLabel,
            TheirsLabel = options.TheirsLabel ?? versions.TheirsLabel,
        };
        var theirs = versions.Theirs ?? GitTree.Create([], _repository.HashAlgorithm).Id;
        var merge = CommitMerger.Merge(_repository, versions.Base, onto.Id, theirs, options, cancellationToken);
        return CreateResult(merge, onto, createCommit(onto.Id));
    }

    private string GetMessage(string message) =>
        _options.Message is { } given ? Encoding.Latin1.GetString(GitText.StrictUtf8.GetBytes(given)) : message;

    private GitIdentity GetCommitter() => GetCommitter(_repository, _options.Committer);

    private GitIdentity GetAuthor() => _options.Author ?? _options.Committer ?? _repository.Disk!.Identities.GetAuthor();

    /// <summary>What to merge. Null is an empty directory.</summary>
    private sealed record Versions(ObjectId? Base, string BaseLabel, ObjectId? Theirs, string TheirsLabel);
}
