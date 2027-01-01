using GitEngineSharp.Features;
using GitEngineSharp.Fetching;
using GitEngineSharp.Objects;
using GitEngineSharp.Protocol;
using GitEngineSharp.Pushing;
using GitEngineSharp.References;
using GitEngineSharp.Remotes;
using GitEngineSharp.Repositories;

namespace GitEngineSharp;

/// <summary>
/// A repository on a server. A local repository is not necessary, but <see cref="Open"/> can find the server in its configuration. Each
/// operation opens its own connection: an instance can be used by several threads.
/// </summary>
public sealed class GitRemote : IDisposable
{
    private const string MovedReason = "The branch has changed since it was read.";
    private const string TagExistsReason = "The tag already exists with another value.";

    private readonly RemoteEndpoint _fetch;
    private readonly RemoteEndpoint _push;
    private readonly Pusher _pusher;

    /// <summary>The repository whose configuration gave the URLs, or null.</summary>
    private readonly GitRepository? _repository;

    /// <summary>Prepares the access to a repository. Nothing is sent yet.</summary>
    /// <param name="url">
    /// The HTTPS URL of the repository, without credentials. The URL of an unsupported transport such as SSH is accepted,
    /// but every operation then fails: see <see cref="IsPushSupported"/>.
    /// </param>
    /// <param name="credentials">What to send to this server, and to no other, or null to stay anonymous.</param>
    /// <param name="options">
    /// What to do with features that are not supported, or null to fail. For operations on a repository, its own options apply. The filters
    /// of files, such as Git LFS, depend on the options of the <see cref="GitTreeBuilder"/>.
    /// </param>
    /// <param name="httpOptions">How to reach the server, or null for the default behavior.</param>
    /// <exception cref="ArgumentException">The URL is invalid, contains credentials or is not encrypted.</exception>
    public GitRemote(string url, GitCredentials? credentials = null, GitRepositoryOptions? options = null, GitHttpOptions? httpOptions = null)
    {
        _fetch = RemoteEndpoint.FromUrl(url, credentials, options ?? new GitRepositoryOptions(), httpOptions ?? new GitHttpOptions());
        _push = _fetch;
        _pusher = new Pusher(_push);
    }

    internal GitRemote(IGitTransport transport, GitCredentials? credentials = null)
    {
        _fetch = RemoteEndpoint.FromTransport(transport, credentials);
        _push = _fetch;
        _pusher = new Pusher(_push);
    }

    private GitRemote(GitRepository repository, string name, string pushName, RemoteEndpoint fetch, RemoteEndpoint push) =>
        (_repository, Name, PushName, _fetch, _push, _pusher) = (repository, name, pushName, fetch, push, new Pusher(push));

    /// <summary>The name of the server in the configuration of the repository, or null if <see cref="Open"/> was not used.</summary>
    public string? Name { get; }

    /// <summary>The name of the server for pushes, usually the same as <see cref="Name"/>.</summary>
    public string? PushName { get; }

    /// <summary>The URL for fetches and clones. If it contained credentials, they are removed.</summary>
    public string FetchUrl => _fetch.Url;

    /// <summary>The URL for pushes. If it contained credentials, they are removed.</summary>
    public string PushUrl => _push.Url;

    /// <summary>Whether <see cref="GetBranchAsync"/> can work with this URL. If false, it always fails. No network access.</summary>
    public bool IsGetBranchSupported => IsSupported(_push, () => CheckPush(null));

    /// <summary>
    /// Whether <see cref="PushAsync(GitCommit, GitTreeSnapshot, GitBranchTip, CancellationToken)"/> and
    /// <see cref="PushAsync(GitRepository, string, GitPushOptions, CancellationToken)"/> can work with this URL. If false, they always fail.
    /// No network access.
    /// </summary>
    /// <remarks>
    /// One obstacle depends on the options, and this is true nevertheless: if the configuration contains "remote.origin.push", the push of a
    /// repository fails unless <see cref="GitPushOptions.RemoteBranchName"/> is set.
    /// </remarks>
    public bool IsPushSupported => IsSupported(_push, () => CheckPush(null));

    /// <summary>
    /// Whether <see cref="ForcePushAsync(GitCommit, GitTreeSnapshot, GitBranchTip, CancellationToken)"/> can work with this URL. If false,
    /// it always fails. No network access.
    /// </summary>
    public bool IsForcePushSupported => IsSupported(_push, () => CheckPush(null));

    /// <summary>
    /// Whether <see cref="PushTagAsync(GitTag, CancellationToken)"/> can work with this URL. If false, it always fails. No network access.
    /// </summary>
    public bool IsPushTagSupported => IsSupported(_push, () => CheckPush(null));

    /// <summary>Whether <see cref="DeleteTagAsync"/> can work with this URL. If false, it always fails. No network access.</summary>
    public bool IsDeleteTagSupported => IsSupported(_push, () => CheckPush(null));

    /// <summary>Whether a clone can work with this URL. If false, it always fails. No network access.</summary>
    public bool IsCloneSupported => _fetch.Support.IsSupported;

    /// <summary>Whether <see cref="FetchAsync"/> can work with this URL. If false, it always fails. No network access.</summary>
    public bool IsFetchSupported => IsSupported(_fetch, () => CheckFetch(null, null));

    /// <summary>Uses a server that the configuration of a repository describes, such as "origin".</summary>
    /// <param name="repository">
    /// The repository, which must be on the disk. Its methods work even if the URL of the server uses an unsupported transport such as SSH:
    /// only fetches and pushes then fail. See <see cref="IsFetchSupported"/> and <see cref="IsPushSupported"/>.
    /// </param>
    /// <param name="name">
    /// The name of the server, or null to choose like Git: that of the current branch, the only one, or "origin". For pushes,
    /// "branch.main.pushRemote" and "remote.pushDefault" are also used.
    /// </param>
    /// <param name="credentials">
    /// What to send to the server of <see cref="FetchUrl"/>, and to no other, or null to use the credentials that its URL can contain. The
    /// programs that Git uses to find credentials are never run.
    /// </param>
    /// <param name="httpOptions">
    /// How to reach the server. Settings such as "http.proxy" and "http.extraHeader" are not applied: if there are some, fetches and pushes
    /// fail unless <see cref="GitHttpOptions.HttpClient"/> is set. "http.sslVerify" has no effect: certificates are always verified.
    /// </param>
    /// <param name="pushCredentials">
    /// What to send to the server of <see cref="PushUrl"/>, or null to use <paramref name="credentials"/> if it is the same server.
    /// </param>
    /// <returns>The server. The repository must stay open.</returns>
    /// <exception cref="ArgumentException">The repository is in memory.</exception>
    /// <exception cref="GitException">There is no such server in the configuration, or its URL is invalid.</exception>
    public static GitRemote Open(
        GitRepository repository,
        string? name = null,
        GitCredentials? credentials = null,
        GitHttpOptions? httpOptions = null,
        GitCredentials? pushCredentials = null)
    {
        ArgumentNullException.ThrowIfNull(repository);
        if (repository.Configuration is not { } configuration)
        {
            throw new ArgumentException("A repository in memory has no configuration. Use the constructor.", nameof(repository));
        }

        httpOptions ??= new GitHttpOptions();
        var (fetchName, pushName) = RemoteNames.Find(repository, name);
        var fetch = RemoteEndpoint.FromConfiguration(
            RemoteNames.GetUrls(configuration, fetchName, isPush: false)[0], fetchName, _ => credentials, repository.Options, httpOptions);
        try
        {
            var pushUrls = RemoteNames.GetUrls(configuration, pushName, isPush: true);
            var push = RemoteEndpoint.FromConfiguration(
                pushUrls[0],
                pushName,
                address => pushCredentials
                    ?? (fetch.Address is { } known && RemoteEndpoint.HasSameOrigin(known, address) ? credentials : null),
                repository.Options,
                httpOptions);
            if (pushUrls.Count > 1)
            {
                push.Support.Require(
                    GitFeature.TransferSetting,
                    $"the remote '{UntrustedText.Neutralize(pushName)}', which has several URLs for pushes",
                    "Push to each of them with the constructor of GitRemote.");
            }

            return new GitRemote(repository, fetchName, pushName, fetch, push);
        }
        catch
        {
            fetch.Dispose();
            throw;
        }
    }

    /// <summary>Reads the state of a branch, in order to push to it. The credentials must allow pushing.</summary>
    /// <param name="branchName">The short name of the branch, such as "main". It does not need to exist.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The state of the branch, to give to <see cref="PushAsync(GitCommit, GitTreeSnapshot, GitBranchTip, CancellationToken)"/>.</returns>
    /// <exception cref="ArgumentException">The name is not valid for a branch.</exception>
    /// <exception cref="GitFeatureNotSupportedException">The transport is not supported.</exception>
    /// <exception cref="GitException">The server refused the request or gave an invalid answer.</exception>
    /// <exception cref="HttpRequestException">The server could not be reached.</exception>
    /// <exception cref="IOException">The connection was lost during the answer.</exception>
    public async Task<GitBranchTip> GetBranchAsync(string branchName, CancellationToken cancellationToken = default)
    {
        CheckPush(null).ThrowIfUnsupported();
        var name = ReferenceNameRules.GetBranchName(branchName);
        var (id, algorithm) = await _pusher.ReadReferenceAsync(name, cancellationToken).ConfigureAwait(false);
        return new GitBranchTip(branchName, name, id, algorithm);
    }

    /// <summary>Sends a commit with its tree, and makes a branch point to it, unless the branch has changed since it was read.</summary>
    /// <param name="commit">
    /// The commit. If the branch exists, its last commit must be a parent, so that nothing is lost.
    /// The server must already have all the parents.
    /// </param>
    /// <param name="tree">
    /// The tree of the commit. It is the whole content of the branch: files that it does not contain are removed.
    /// </param>
    /// <param name="branch">The state of the branch, from <see cref="GetBranchAsync"/>. The branch is created if it did not exist.</param>
    /// <param name="cancellationToken">
    /// Cancels the operation. Once everything has been sent, this gives a <see cref="GitPushOutcomeUnknownException"/>.
    /// </param>
    /// <returns>What the server did. A refusal is a result, not an exception.</returns>
    /// <remarks>
    /// Contents are sent as they were added: neither line endings nor encodings are converted. If the ".gitattributes" files of the tree assign a
    /// new or changed file to a filter, such as Git LFS, <see cref="GitTreeBuilder.Build"/> has already refused it, unless its options ignore the
    /// feature.
    /// </remarks>
    /// <exception cref="ArgumentException">The commit does not match the tree or the branch.</exception>
    /// <exception cref="GitFeatureNotSupportedException">The transport is not supported.</exception>
    /// <exception cref="GitPushOutcomeUnknownException">
    /// Everything was sent, but the result is unknown. This is also a <see cref="GitException"/>: catch it first.
    /// </exception>
    /// <exception cref="GitException">
    /// For any other type, the server refused the request or gave an invalid answer, and the branch was not changed.
    /// </exception>
    /// <exception cref="HttpRequestException">The connection failed before the end of the sending. The branch was not changed.</exception>
    /// <exception cref="IOException">The connection was lost before the sending. The branch was not changed.</exception>
    public async Task<GitPushResult> PushAsync(
        GitCommit commit, GitTreeSnapshot tree, GitBranchTip branch, CancellationToken cancellationToken = default)
    {
        CheckPush(null).ThrowIfUnsupported();
        Validate(commit, tree, branch);
        if (branch.CommitId is { } last && last != commit.Id && !commit.ParentIds.Contains(last))
        {
            throw new ArgumentException(
                "The last commit of the branch is not a parent of the commit: the history of the branch would be lost.", nameof(commit));
        }

        return await _pusher.UpdateAsync(
            branch.ReferenceName, branch.CommitId, commit.Id, [ObjectSource.FromObject(commit), .. tree.Objects], MovedReason, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Pushes a branch of a repository, with all the commits that the server lacks, like "git push". The local reference that follows the
    /// branch, such as "refs/remotes/origin/main", changes too if the name of the server is known: see <see cref="GitPushOptions.RemoteName"/>.
    /// </summary>
    /// <param name="repository">The repository, on the disk or in memory.</param>
    /// <param name="branchName">The short name of the branch in the repository, such as "main".</param>
    /// <param name="options">
    /// What to change on the server, or null to add commits to the branch of the same name, which is created if it does not exist.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the operation. Once everything has been sent, this gives a <see cref="GitPushOutcomeUnknownException"/>.
    /// </param>
    /// <returns>
    /// What the server did. If its branch has commits that the local one lacks, or another value than
    /// <see cref="GitPushOptions.ReplacedCommitId"/>, it is left as it is: the status is <see cref="GitPushStatus.ReferenceMoved"/>.
    /// </returns>
    /// <remarks>"push.default" and the server branch that the local one follows have no effect: the name is always the one given.</remarks>
    /// <exception cref="ArgumentException">A name is not valid, or an ID is null.</exception>
    /// <exception cref="GitFeatureNotSupportedException">
    /// The transport is not supported, or Git would do something else because of a hook or of the configuration.
    /// </exception>
    /// <exception cref="GitTruncatedHistoryException">
    /// The history of the repository is truncated, and what it lacks is necessary. Nothing was sent.
    /// </exception>
    /// <exception cref="GitPushOutcomeUnknownException">Everything was sent, but the result is unknown.</exception>
    /// <exception cref="GitException">
    /// For any other type, the branch does not exist in the repository, an object is missing or the server refused the request. The branch
    /// of the server was not changed.
    /// </exception>
    /// <exception cref="HttpRequestException">The connection failed before the end of the sending. The branch was not changed.</exception>
    /// <exception cref="IOException">The connection was lost before the sending, or a file cannot be read. The branch was not changed.</exception>
    public async Task<GitPushResult> PushAsync(
        GitRepository repository, string branchName, GitPushOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        options ??= new GitPushOptions();
        var remoteName = options.RemoteName ?? PushName;
        var support = CheckPush(repository, remoteName);
        var key = $"remote.{remoteName}.push";
        if (remoteName is not null && options.RemoteBranchName is null && repository.Configuration?.GetAll(key).Count > 0)
        {
            support.Require(
                GitFeature.TransferSetting,
                $"the configuration '{UntrustedText.Neutralize(key)}'",
                $"Set {nameof(GitPushOptions)}.{nameof(GitPushOptions.RemoteBranchName)}.");
        }

        support.ThrowIfUnsupported();
        var name = ReferenceNameRules.GetBranchName(branchName);
        var target = options.RemoteBranchName is { } other ? ReferenceNameRules.GetBranchName(other) : name;
        if (options.ReplacedCommitId is { } replaced && (replaced.IsNull || replaced.Algorithm != repository.HashAlgorithm))
        {
            throw new ArgumentException("The commit to replace is null or uses another hash algorithm than the repository.", nameof(options));
        }

        // As with "git push" and a URL, even that of a server of the configuration, nothing follows a branch without the name of the server.
        var tracking = remoteName is null ? null : FetchSettings.GetDestination(repository, remoteName, target);
        return await new RepositoryPush(_pusher, repository, name, target, options.ReplacedCommitId, tracking)
            .RunAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Sends a commit with its tree, and replaces the history of a branch with it, unless the branch has changed since it was read, like
    /// "git push --force-with-lease". <b>Commits that only this branch had are lost.</b>
    /// </summary>
    /// <param name="commit">The commit. The server must already have all its parents.</param>
    /// <param name="tree">
    /// The tree of the commit. It is the whole content of the branch: files that it does not contain are removed.
    /// </param>
    /// <param name="branch">
    /// The state of the branch, from <see cref="GetBranchAsync"/>. Read it before the history that you rewrite, not just before this call:
    /// it is what protects the commits that someone else has pushed in the meantime.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the operation. Once everything has been sent, this gives a <see cref="GitPushOutcomeUnknownException"/>.
    /// </param>
    /// <returns>What the server did. If the branch has changed, it is left as it is. Many servers refuse this for some branches.</returns>
    /// <remarks>There is no way to replace a branch whatever its state.</remarks>
    /// <exception cref="ArgumentException">The commit does not match the tree or the branch.</exception>
    /// <exception cref="GitFeatureNotSupportedException">The transport is not supported.</exception>
    /// <exception cref="GitPushOutcomeUnknownException">Everything was sent, but the result is unknown.</exception>
    /// <exception cref="GitException">For any other type, the server refused the request, and the branch was not changed.</exception>
    /// <exception cref="HttpRequestException">The connection failed before the end of the sending. The branch was not changed.</exception>
    /// <exception cref="IOException">The connection was lost before the sending. The branch was not changed.</exception>
    public Task<GitPushResult> ForcePushAsync(
        GitCommit commit, GitTreeSnapshot tree, GitBranchTip branch, CancellationToken cancellationToken = default)
    {
        CheckPush(null).ThrowIfUnsupported();
        Validate(commit, tree, branch);
        return _pusher.UpdateAsync(
            branch.ReferenceName, branch.CommitId, commit.Id, [ObjectSource.FromObject(commit), .. tree.Objects], MovedReason, cancellationToken);
    }

    /// <summary>
    /// Sends the new commits of a rebase, and replaces the history of a branch with them, unless the branch has changed since it was read, like
    /// "git push --force-with-lease". <b>Commits that only this branch had are lost.</b>
    /// </summary>
    /// <param name="rebase">The rebase, which must be complete. The server must already have the commits that were rebased and those that received them.</param>
    /// <param name="branch">
    /// The state of the branch, from <see cref="GetBranchAsync"/>. Read it before the history that you rebase, not just before this call:
    /// it is what protects the commits that someone else has pushed in the meantime.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the operation. Once everything has been sent, this gives a <see cref="GitPushOutcomeUnknownException"/>.
    /// </param>
    /// <returns>What the server did. If the branch has changed, it is left as it is. Many servers refuse this for some branches.</returns>
    /// <exception cref="ArgumentException">The rebase has conflicts, or uses another hash algorithm than the server.</exception>
    /// <exception cref="GitFeatureNotSupportedException">The transport is not supported.</exception>
    /// <exception cref="GitPushOutcomeUnknownException">Everything was sent, but the result is unknown.</exception>
    /// <exception cref="GitException">For any other type, the server refused the request, and the branch was not changed.</exception>
    /// <exception cref="HttpRequestException">The connection failed before the end of the sending. The branch was not changed.</exception>
    /// <exception cref="IOException">The connection was lost before the sending. The branch was not changed.</exception>
    public Task<GitPushResult> ForcePushAsync(GitRebase rebase, GitBranchTip branch, CancellationToken cancellationToken = default)
    {
        CheckPush(null).ThrowIfUnsupported();
        ArgumentNullException.ThrowIfNull(rebase);
        ArgumentNullException.ThrowIfNull(branch);
        return !rebase.IsComplete || rebase.TipId.Algorithm != branch.HashAlgorithm
            ? throw new ArgumentException("The rebase has conflicts, or uses another hash algorithm than the repository.", nameof(rebase))
            : _pusher.UpdateAsync(branch.ReferenceName, branch.CommitId, rebase.TipId, rebase.Objects, MovedReason, cancellationToken);
    }

    /// <summary>
    /// Makes a branch point to a commit that the server already has, unless the branch has changed since it was read, like
    /// "git push --force-with-lease". <b>Commits that only this branch had are lost.</b>
    /// </summary>
    /// <param name="commitId">The commit.</param>
    /// <param name="branch">
    /// The state of the branch, from <see cref="GetBranchAsync"/>. Read it before you choose the commit, not just before this call: it is
    /// what protects the commits that someone else has pushed in the meantime.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the operation. Once everything has been sent, this gives a <see cref="GitPushOutcomeUnknownException"/>.
    /// </param>
    /// <returns>What the server did. If the branch has changed, it is left as it is. Many servers refuse this for some branches.</returns>
    /// <exception cref="ArgumentException">The ID is null, or uses another hash algorithm than the repository.</exception>
    /// <exception cref="GitFeatureNotSupportedException">The transport is not supported.</exception>
    /// <exception cref="GitPushOutcomeUnknownException">Everything was sent, but the result is unknown.</exception>
    /// <exception cref="GitException">For any other type, the server refused the request, and the branch was not changed.</exception>
    /// <exception cref="HttpRequestException">The connection failed before the end of the sending. The branch was not changed.</exception>
    /// <exception cref="IOException">The connection was lost before the sending. The branch was not changed.</exception>
    public Task<GitPushResult> ForcePushAsync(ObjectId commitId, GitBranchTip branch, CancellationToken cancellationToken = default)
    {
        CheckPush(null).ThrowIfUnsupported();
        ArgumentNullException.ThrowIfNull(branch);
        return commitId.IsNull || commitId.Algorithm != branch.HashAlgorithm
            ? throw new ArgumentException("The ID is null or uses another hash algorithm than the repository.", nameof(commitId))
            : _pusher.UpdateAsync(branch.ReferenceName, branch.CommitId, commitId, [], MovedReason, cancellationToken);
    }

    /// <summary>Creates a lightweight tag on the server: a name for a commit that the server already has.</summary>
    /// <param name="name">The short name, such as "v1.0.0".</param>
    /// <param name="targetId">The commit.</param>
    /// <param name="cancellationToken">
    /// Cancels the operation. Once everything has been sent, this gives a <see cref="GitPushOutcomeUnknownException"/>.
    /// </param>
    /// <returns>
    /// What the server did. A tag that exists with another value is never replaced: the status is
    /// <see cref="GitPushStatus.ReferenceMoved"/>.
    /// </returns>
    /// <exception cref="ArgumentException">The name is not valid for a tag, or the ID is null.</exception>
    /// <exception cref="GitFeatureNotSupportedException">The transport is not supported.</exception>
    /// <exception cref="GitPushOutcomeUnknownException">Everything was sent, but the result is unknown.</exception>
    /// <exception cref="GitException">For any other type, the server refused the request, and the tag was not created.</exception>
    /// <exception cref="HttpRequestException">The connection failed before the end of the sending. The tag was not created.</exception>
    /// <exception cref="IOException">The connection was lost before the sending. The tag was not created.</exception>
    public Task<GitPushResult> PushTagAsync(string name, ObjectId targetId, CancellationToken cancellationToken = default)
    {
        CheckPush(null).ThrowIfUnsupported();
        var fullName = ReferenceNameRules.GetTagName(name);
        return targetId.IsNull
            ? throw new ArgumentException("The ID is null.", nameof(targetId))
            : _pusher.UpdateAsync(fullName, null, targetId, [], TagExistsReason, cancellationToken);
    }

    /// <summary>Sends an annotated tag, whose name is <see cref="GitTag.Name"/>. The server must already have what it designates.</summary>
    /// <param name="tag">The tag.</param>
    /// <param name="cancellationToken">
    /// Cancels the operation. Once everything has been sent, this gives a <see cref="GitPushOutcomeUnknownException"/>.
    /// </param>
    /// <returns>
    /// What the server did. A tag that exists with another value is never replaced: the status is
    /// <see cref="GitPushStatus.ReferenceMoved"/>.
    /// </returns>
    /// <exception cref="ArgumentException">The name is not valid for a tag.</exception>
    /// <exception cref="GitFeatureNotSupportedException">The transport is not supported.</exception>
    /// <exception cref="GitPushOutcomeUnknownException">Everything was sent, but the result is unknown.</exception>
    /// <exception cref="GitException">For any other type, the server refused the request, and the tag was not created.</exception>
    /// <exception cref="HttpRequestException">The connection failed before the end of the sending. The tag was not created.</exception>
    /// <exception cref="IOException">The connection was lost before the sending. The tag was not created.</exception>
    public Task<GitPushResult> PushTagAsync(GitTag tag, CancellationToken cancellationToken = default)
    {
        CheckPush(null).ThrowIfUnsupported();
        ArgumentNullException.ThrowIfNull(tag);
        return _pusher.UpdateAsync(
            ReferenceNameRules.GetTagName(tag.Name), null, tag.Id, [ObjectSource.FromObject(tag)], TagExistsReason, cancellationToken);
    }

    /// <summary>Deletes a tag from the server, unless it has another value than expected.</summary>
    /// <param name="name">The short name, such as "v1.0.0".</param>
    /// <param name="expectedId">
    /// What the tag must designate: the commit, or the ID of the <see cref="GitTag"/> itself if it is annotated. This is the
    /// <see cref="GitReference.TargetId"/> of the reference.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the operation. Once everything has been sent, this gives a <see cref="GitPushOutcomeUnknownException"/>.
    /// </param>
    /// <returns>
    /// What the server did: <see cref="GitPushStatus.Updated"/> if the tag was deleted, <see cref="GitPushStatus.AlreadyUpToDate"/>
    /// if it did not exist, <see cref="GitPushStatus.ReferenceMoved"/> if it has another value.
    /// </returns>
    /// <exception cref="ArgumentException">The name is not valid for a tag, or the ID is null.</exception>
    /// <exception cref="GitFeatureNotSupportedException">The transport is not supported.</exception>
    /// <exception cref="GitPushOutcomeUnknownException">Everything was sent, but the result is unknown.</exception>
    /// <exception cref="GitException">For any other type, the server refused the request, and the tag was not deleted.</exception>
    /// <exception cref="HttpRequestException">The connection failed before the end of the sending. The tag was not deleted.</exception>
    /// <exception cref="IOException">The connection was lost before the sending. The tag was not deleted.</exception>
    public Task<GitPushResult> DeleteTagAsync(string name, ObjectId expectedId, CancellationToken cancellationToken = default)
    {
        CheckPush(null).ThrowIfUnsupported();
        var fullName = ReferenceNameRules.GetTagName(name);
        return expectedId.IsNull
            ? throw new ArgumentException("The ID is null.", nameof(expectedId))
            : _pusher.UpdateAsync(fullName, expectedId, null, [], "The tag has another value than expected.", cancellationToken);
    }

    /// <summary>Retrieves the repository in memory, without writing anything to disk.</summary>
    /// <param name="options">What to retrieve, or null for all the branches and tags, with all their history.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>
    /// The repository, to dispose of after use, with the same references as after "git clone": the branches of the server are under "refs/remotes/origin/", and
    /// "HEAD" is the first requested branch, or the default one. An empty server gives an empty repository.
    /// </returns>
    /// <exception cref="ArgumentException">An option is invalid.</exception>
    /// <exception cref="GitFeatureNotSupportedException">The transport is not supported.</exception>
    /// <exception cref="GitException">
    /// The server refused the request, gave an invalid or incomplete answer, or does not have a requested branch.
    /// </exception>
    /// <exception cref="HttpRequestException">The server could not be reached.</exception>
    /// <exception cref="IOException">The connection was lost during the answer.</exception>
    public async Task<GitRepository> CloneAsync(GitFetchOptions? options = null, CancellationToken cancellationToken = default)
    {
        _fetch.Support.ThrowIfUnsupported();
        var settings = FetchSettings.Create(options ?? new GitFetchOptions());
        return await OpenFetchAsync(
            session => new Cloner(session, settings).CloneToMemoryAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Clones the repository to the disk, like "git clone", and writes the files of the current branch: the result can be used by Git too.
    /// </summary>
    /// <param name="path">The directory to create. If it exists, it must be empty.</param>
    /// <param name="options">How to create the repository.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The repository, to dispose of after use. Credentials are never written in it.</returns>
    /// <remarks>
    /// If the method fails, it deletes what it created. If the configuration of the user replaces the URL ("url.*.insteadOf"), it fails:
    /// give the URL that Git would use. The submodules are not cloned: each of them has an empty directory, as Git does by default.
    /// </remarks>
    /// <exception cref="ArgumentException">An option is invalid.</exception>
    /// <exception cref="GitFeatureNotSupportedException">
    /// The transport is not supported, the configuration of the user asks for something that is not supported, or a file needs a filter or an
    /// encoding that is not supported: see <see cref="GitCloneOptions.RepositoryOptions"/> and <see cref="GitCloneOptions.WithoutFiles"/>.
    /// </exception>
    /// <exception cref="GitException">
    /// The directory is not empty, the server refused the request, gave an invalid or incomplete answer, or does not have a requested
    /// branch, or the name of a file is not possible on this system.
    /// </exception>
    /// <exception cref="HttpRequestException">The server could not be reached.</exception>
    /// <exception cref="IOException">The connection was lost during the answer, or a file cannot be written.</exception>
    /// <exception cref="UnauthorizedAccessException">A file cannot be written.</exception>
    public Task<GitRepository> CloneAsync(string path, GitCloneOptions? options = null, CancellationToken cancellationToken = default) =>
        CloneAsync(path, options ?? new GitCloneOptions(), RepositoryEnvironment.Read(Environment.GetEnvironmentVariable), cancellationToken);

    internal async Task<GitRepository> CloneAsync(
        string path, GitCloneOptions options, RepositoryEnvironment environment, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        _fetch.Support.ThrowIfUnsupported();
        var configuration = new GitConfiguration(environment.Sources);
        var settings = FetchSettings.CreateForClone(options.Fetch ?? new GitFetchOptions(), configuration, options.IsBare);
        var support = new OperationSupport(options.RepositoryOptions ?? new GitRepositoryOptions());
        TransferSettings.CheckTransport(configuration, null, _fetch, support);
        if (Name is null)
        {
            TransferSettings.CheckUrl(configuration, _fetch.Url, isPush: false, support);
        }

        support.ThrowIfUnsupported();
        using var directory = new NewDirectory(path, options.IsBare);
        var result = await OpenFetchAsync(
            session => new Cloner(session, settings).CloneToDiskAsync(
                directory,
                options,
                environment,
                _fetch.Url,
                repository =>
                {
                    CheckFetch(repository, settings.RemoteName).ThrowIfUnsupported();
                    if (!options.IsBare && !options.WithoutFiles)
                    {
                        repository.CheckSwitch().ThrowIfUnsupported();
                    }
                },
                cancellationToken),
            cancellationToken).ConfigureAwait(false);
        directory.Keep();
        return result;
    }

    /// <summary>
    /// Retrieves what a repository lacks. Only "refs/remotes/" and "refs/tags/" change: the local branches stay as they are.
    /// </summary>
    /// <remarks>
    /// For a repository on the disk, the name of the server must be known, from <see cref="Open"/> or from
    /// <see cref="GitFetchOptions.RemoteName"/>. Otherwise, this does the same as "git fetch" with a URL, even if a server of the configuration
    /// has it: what was read is only written in "FETCH_HEAD", by default the current branch of the server, and tags are only stored if
    /// <see cref="GitFetchOptions.Tags"/> asks for all of them.
    /// <para>
    /// As recent versions of Git, a fetch into a repository on the disk without <see cref="GitFetchOptions.Branches"/> creates
    /// "refs/remotes/origin/HEAD" if it is missing. "remote.origin.followRemoteHEAD" and "fetch.followRemoteHEAD" can ask for something else.
    /// Their warning is a <see cref="GitReferenceUpdateStatus.Rejected"/> update of this reference.
    /// </para>
    /// </remarks>
    /// <param name="repository">The repository. If the method fails, its references are unchanged.</param>
    /// <param name="options">What to retrieve, or null for all the branches, with their tags.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>What has changed. A reference can be rejected: see <see cref="GitReferenceUpdateStatus.Rejected"/>.</returns>
    /// <exception cref="ArgumentException">An option is invalid.</exception>
    /// <exception cref="GitFeatureNotSupportedException">The transport is not supported.</exception>
    /// <exception cref="GitException">
    /// The server refused the request, gave an invalid or incomplete answer, does not have a requested branch or uses another hash
    /// algorithm.
    /// </exception>
    /// <exception cref="HttpRequestException">The server could not be reached.</exception>
    /// <exception cref="IOException">The connection was lost during the answer.</exception>
    public async Task<GitFetchResult> FetchAsync(
        GitRepository repository, GitFetchOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        _fetch.Support.ThrowIfUnsupported();
        options ??= new GitFetchOptions();
        var support = CheckFetch(repository, options.RemoteName);
        if ((options.RemoteName ?? Name) is null && options.Branches is null && repository.Configuration?.GetBoolean("fetch.pruneTags") == true)
        {
            support.Require(
                GitFeature.TransferSetting,
                "the configuration 'fetch.pruneTags', with which Git would delete tags",
                $"Set {nameof(GitFetchOptions)}.{nameof(GitFetchOptions.RemoteName)} or {nameof(GitFetchOptions.Branches)}.");
        }

        support.ThrowIfUnsupported();
        var settings = FetchSettings.Read(options, Name, _fetch.Url, repository);
        await repository.ChangeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var result = await OpenFetchAsync(
                session => new Fetcher(session, repository, settings, _fetch.Url).RunAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
            return new GitFetchResult(result.Updates, result.ReceivedObjectCount, [.. result.ServerMessages.Select(m => _fetch.Credentials?.Redact(m) ?? m)]);
        }
        finally
        {
            repository.ChangeLock.Release();
        }
    }

    /// <summary>Closes the connections, except those of an <see cref="HttpClient"/> supplied by the application.</summary>
    public void Dispose()
    {
        _fetch.Dispose();
        _push.Dispose();
    }

    private static bool IsSupported(RemoteEndpoint endpoint, Func<OperationSupport> check)
    {
        try
        {
            return endpoint.Support.IsSupported && check().IsSupported;
        }
        catch (Exception e) when (e is GitException or IOException or UnauthorizedAccessException)
        {
            // The method will give the same error.
            return false;
        }
    }

    /// <summary>Examines what depends on a repository, whose configuration can change at any time.</summary>
    private OperationSupport CheckFetch(GitRepository? repository, string? remoteName)
    {
        repository ??= _repository;
        var support = new OperationSupport(repository?.Options ?? new GitRepositoryOptions());
        if (repository?.Disk is { } disk)
        {
            // The fetch uses the settings of the current branch. This fails if its name is not valid UTF-8.
            _ = RemoteNames.GetCurrentBranchSection(repository);
            TransferSettings.CheckFetch(disk, remoteName ?? Name, _fetch, support);
            if (Name is null)
            {
                TransferSettings.CheckUrl(disk.Configuration, _fetch.Url, isPush: false, support);
            }
        }

        return support;
    }

    /// <inheritdoc cref="CheckFetch"/>
    private OperationSupport CheckPush(GitRepository? repository, string? remoteName = null)
    {
        _push.Support.ThrowIfUnsupported();
        repository ??= _repository;
        var support = new OperationSupport(repository?.Options ?? new GitRepositoryOptions());
        if (repository?.Disk is { } disk)
        {
            TransferSettings.CheckPush(disk, remoteName ?? PushName, _push, support);
            if (Name is null)
            {
                TransferSettings.CheckUrl(disk.Configuration, _push.Url, isPush: true, support);
            }
        }

        return support;
    }

    private async ValueTask<T> OpenFetchAsync<T>(Func<FetchSession, ValueTask<T>> fetch, CancellationToken cancellationToken)
    {
        await using var connection = await _fetch.Transport.ConnectAsync(GitService.UploadPack, cancellationToken).ConfigureAwait(false);
        try
        {
            var session = await FetchSession.OpenAsync(connection, cancellationToken).ConfigureAwait(false);
            return await fetch(session).ConfigureAwait(false);
        }
        catch (Exception e) when (_fetch.Credentials?.IsShownBy(e) == true)
        {
            throw _fetch.Credentials.Redact(e);
        }
    }

    private static void Validate(GitCommit commit, GitTreeSnapshot tree, GitBranchTip branch)
    {
        ArgumentNullException.ThrowIfNull(commit);
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(branch);
        if (commit.Id.Algorithm != branch.HashAlgorithm)
        {
            throw new ArgumentException($"The repository uses {branch.HashAlgorithm}, but not the commit.", nameof(commit));
        }

        if (commit.TreeId != tree.Id)
        {
            throw new ArgumentException("This is not the tree of the commit.", nameof(tree));
        }
    }
}
