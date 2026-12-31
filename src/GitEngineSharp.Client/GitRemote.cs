using System.Net;
using GitEngineSharp.Features;
using GitEngineSharp.Fetching;
using GitEngineSharp.Objects;
using GitEngineSharp.Protocol;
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
    }

    internal GitRemote(IGitTransport transport, GitCredentials? credentials = null)
    {
        _fetch = RemoteEndpoint.FromTransport(transport, credentials);
        _push = _fetch;
    }

    private GitRemote(GitRepository repository, string name, string pushName, RemoteEndpoint fetch, RemoteEndpoint push) =>
        (_repository, Name, PushName, _fetch, _push) = (repository, name, pushName, fetch, push);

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

    /// <summary>Whether <see cref="PushAsync"/> can work with this URL. If false, it always fails. No network access.</summary>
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
    /// <returns>The state of the branch, to give to <see cref="PushAsync"/>.</returns>
    /// <exception cref="ArgumentException">The name is not valid for a branch.</exception>
    /// <exception cref="GitFeatureNotSupportedException">The transport is not supported.</exception>
    /// <exception cref="GitException">The server refused the request or gave an invalid answer.</exception>
    /// <exception cref="HttpRequestException">The server could not be reached.</exception>
    /// <exception cref="IOException">The connection was lost during the answer.</exception>
    public async Task<GitBranchTip> GetBranchAsync(string branchName, CancellationToken cancellationToken = default)
    {
        CheckPush(null).ThrowIfUnsupported();
        var name = ReferenceNameRules.GetBranchName(branchName);
        var (id, algorithm) = await ReadReferenceAsync(name, cancellationToken).ConfigureAwait(false);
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

        return await UpdateAsync(
            branch.ReferenceName, branch.CommitId, commit.Id, [ObjectSource.FromObject(commit), .. tree.Objects], MovedReason, cancellationToken)
            .ConfigureAwait(false);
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
        return UpdateAsync(
            branch.ReferenceName, branch.CommitId, commit.Id, [ObjectSource.FromObject(commit), .. tree.Objects], MovedReason, cancellationToken);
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
            : UpdateAsync(branch.ReferenceName, branch.CommitId, commitId, [], MovedReason, cancellationToken);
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
            : UpdateAsync(fullName, null, targetId, [], TagExistsReason, cancellationToken);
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
        return UpdateAsync(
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
            : UpdateAsync(fullName, expectedId, null, [], "The tag has another value than expected.", cancellationToken);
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
    /// Clones the repository to the disk, like "git clone": the result can be used by Git too. For now, the files of the working directory
    /// are not written: see <see cref="GitCloneOptions.WithoutFiles"/>.
    /// </summary>
    /// <param name="path">The directory to create. If it exists, it must be empty.</param>
    /// <param name="options">How to create the repository.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The repository, to dispose of after use. Credentials are never written in it.</returns>
    /// <remarks>If the method fails, it deletes what it created.</remarks>
    /// <exception cref="ArgumentException">An option is invalid.</exception>
    /// <exception cref="GitFeatureNotSupportedException">
    /// The transport is not supported, the configuration of the user asks for something that is not supported, or files would have to be
    /// written.
    /// </exception>
    /// <exception cref="GitException">
    /// The directory is not empty, or the server refused the request, gave an invalid or incomplete answer, or does not have a requested
    /// branch.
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
        if (!options.IsBare && !options.WithoutFiles)
        {
            throw new GitFeatureNotSupportedException(
                GitFeature.Checkout, "a clone with a working directory", $"Set {nameof(GitCloneOptions)}.{nameof(GitCloneOptions.WithoutFiles)}, or clone a bare repository.");
        }

        var configuration = new GitConfiguration(environment.Sources);
        var settings = FetchSettings.CreateForClone(options.Fetch ?? new GitFetchOptions(), configuration, options.IsBare);
        var support = new OperationSupport(options.RepositoryOptions ?? new GitRepositoryOptions());
        TransferSettings.CheckTransport(configuration, null, _fetch, support);
        support.ThrowIfUnsupported();
        using var directory = new NewDirectory(path, options.IsBare);
        var result = await OpenFetchAsync(
            session => new Cloner(session, settings).CloneToDiskAsync(
                directory,
                options,
                environment,
                _fetch.Url,
                repository => CheckFetch(repository, settings.RemoteName).ThrowIfUnsupported(),
                cancellationToken),
            cancellationToken).ConfigureAwait(false);
        directory.Keep();
        return result;
    }

    /// <summary>
    /// Retrieves what a repository lacks. Only "refs/remotes/" and "refs/tags/" change: the local branches stay as they are.
    /// </summary>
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
        var settings = FetchSettings.Read(options ?? new GitFetchOptions(), Name, repository);
        CheckFetch(repository, settings.RemoteName).ThrowIfUnsupported();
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
            TransferSettings.CheckFetch(disk, remoteName ?? Name ?? FetchSettings.DefaultRemoteName, _fetch, support);
        }

        return support;
    }

    /// <inheritdoc cref="CheckFetch"/>
    private OperationSupport CheckPush(GitRepository? repository)
    {
        _push.Support.ThrowIfUnsupported();
        repository ??= _repository;
        var support = new OperationSupport(repository?.Options ?? new GitRepositoryOptions());
        if (repository?.Disk is { } disk)
        {
            TransferSettings.CheckPush(disk, PushName ?? FetchSettings.DefaultRemoteName, _push, support);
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

    /// <summary>Changes a reference of the server, only if it has the expected value.</summary>
    /// <param name="name">The full name of the reference.</param>
    /// <param name="expected">The value that it must have, or null if it must not exist.</param>
    /// <param name="wanted">The new value, or null to delete the reference.</param>
    /// <param name="objects">What the server lacks.</param>
    /// <param name="movedReason">What to say if the reference has another value than expected.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    private async Task<GitPushResult> UpdateAsync(
        GitPath name,
        ObjectId? expected,
        ObjectId? wanted,
        IReadOnlyCollection<ObjectSource> objects,
        string movedReason,
        CancellationToken cancellationToken)
    {
        if (expected is null)
        {
            ReferenceNameRules.ThrowIfCreationRefused(name, nameof(name));
        }

        await using var connection = await _push.Transport.ConnectAsync(GitService.ReceivePack, cancellationToken).ConfigureAwait(false);
        var server = await ReadAdvertisementAsync(connection, cancellationToken).ConfigureAwait(false);
        if ((wanted ?? expected)!.Value.Algorithm != server.Algorithm)
        {
            throw new GitException($"The server uses {server.Algorithm}, but not the ID that was given.");
        }

        var current = GetCurrentId(server, name);
        if (current == wanted)
        {
            return new GitPushResult(GitPushStatus.AlreadyUpToDate, current);
        }

        if (current != expected)
        {
            return new GitPushResult(GitPushStatus.ReferenceMoved, current, movedReason);
        }

        var none = ObjectId.Null(server.Algorithm);
        var command = new PushCommand(name, current ?? none, wanted ?? none);
        var request = PushRequest.Create(server, [command], objects);
        var messages = new ServerMessages();
        GitPushResult result;
        try
        {
            var response = await connection.ExchangeAsync(request.WriteAsync, cancellationToken).ConfigureAwait(false);
            var report = await PushReport.ReadAsync(response, request, messages, cancellationToken).ConfigureAwait(false);
            result = CreateResult(report, command, messages);
        }
        catch (Exception e) when (request.MayBeApplied && !IsRefusal(e))
        {
            throw new GitPushOutcomeUnknownException(_push.Credentials?.IsShownBy(e) == true ? _push.Credentials.Redact(e) : e);
        }

        return result.Status == GitPushStatus.Rejected
            ? await ExplainRejectionAsync(result, name, expected, wanted, movedReason, cancellationToken).ConfigureAwait(false)
            : result;
    }

    /// <summary>
    /// Finds out whether the push was refused because someone else changed the reference at the same moment. The reason that
    /// the server gives does not tell: its text varies.
    /// </summary>
    private async ValueTask<GitPushResult> ExplainRejectionAsync(
        GitPushResult result, GitPath name, ObjectId? expected, ObjectId? wanted, string movedReason, CancellationToken cancellationToken)
    {
        try
        {
            var (current, _) = await ReadReferenceAsync(name, cancellationToken).ConfigureAwait(false);
            return current == expected ? result
                : current == wanted ? new GitPushResult(GitPushStatus.AlreadyUpToDate, current, null, result.ServerMessages)
                : new GitPushResult(
                    GitPushStatus.ReferenceMoved, current, $"{movedReason} The server says: {result.Reason}", result.ServerMessages);
        }
        catch (Exception e) when (e is GitException or HttpRequestException or IOException or OperationCanceledException)
        {
            // The refusal is certain. Only its explanation is missing.
            return result;
        }
    }

    private async ValueTask<(ObjectId? Id, GitHashAlgorithm Algorithm)> ReadReferenceAsync(GitPath name, CancellationToken cancellationToken)
    {
        await using var connection = await _push.Transport.ConnectAsync(GitService.ReceivePack, cancellationToken).ConfigureAwait(false);
        var server = await ReadAdvertisementAsync(connection, cancellationToken).ConfigureAwait(false);
        return (GetCurrentId(server, name), server.Algorithm);
    }

    private async ValueTask<ReferenceAdvertisement> ReadAdvertisementAsync(IGitConnection connection, CancellationToken cancellationToken)
    {
        try
        {
            return await ReferenceAdvertisement.ReadAsync(new PacketReader(connection.Advertisement), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (_push.Credentials?.IsShownBy(e) == true)
        {
            throw _push.Credentials.Redact(e);
        }
    }

    /// <summary>
    /// Whether the server refused the request itself. Statuses from 500 are not a proof: a gateway can lose the answer
    /// of a server that did the work.
    /// </summary>
    private static bool IsRefusal(Exception error) =>
        error is GitHttpException { StatusCode: >= HttpStatusCode.Ambiguous and < HttpStatusCode.InternalServerError };

    private string Redact(string text) => _push.Credentials?.Redact(text) ?? text;

    private static ObjectId? GetCurrentId(ReferenceAdvertisement server, GitPath name) =>
        server.References.TryGetValue(name, out var id) ? id : null;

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

    private GitPushResult CreateResult(PushReport report, PushCommand command, ServerMessages messages)
    {
        var result = report.Commands[0];
        var lines = messages.GetLines().Select(Redact).ToList();
        if ((result.Error ?? report.UnpackError) is { } error)
        {
            // The first error is often only a consequence of the second.
            var reason = report.UnpackError is null || report.UnpackError == error ? error : $"{error} ({report.UnpackError})";
            return new GitPushResult(GitPushStatus.Rejected, null, Redact(reason), lines);
        }

        var others = result.Rewrites
            .Where(r => (r.Name ?? command.Name) != command.Name || (r.NewId ?? command.NewId) != command.NewId)
            .Select(r => $"'{UntrustedText.Neutralize((r.Name ?? command.Name).ToString())}' to {r.NewId ?? command.NewId}")
            .ToList();
        return others.Count == 0
            ? new GitPushResult(GitPushStatus.Updated, command.NewId.IsNull ? null : command.NewId, serverMessages: lines)
            : new GitPushResult(
                GitPushStatus.AcceptedDifferently, null, Redact($"The server changed {string.Join(", ", others)} instead."), lines);
    }
}
