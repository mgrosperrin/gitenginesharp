# GitEngineSharp

A Git client library written entirely in .NET 11. No native dependency: it runs wherever .NET runs, without an installed `git` or `ssh`.

> **Status: under construction.** Files can be published to a server over HTTPS, and repositories cloned, fetched and pushed, in memory or on the disk. The changes of a working directory can be committed, and branches switched. The design is in [`docs/plan.md`](https://github.com/mgrosperrin/gitenginesharp/blob/main/docs/plan.md) and progress is tracked in the [1.0.0 milestone](https://github.com/mgrosperrin/gitenginesharp/milestone/1).

| Package | Content |
|---|---|
| `GitEngineSharp.Client` | Client API: commit, push, fetch, working tree, merge, rebase |
| `GitEngineSharp.Core` | Objects, packs, references and protocol messages, with no network access |

## What works today

| Feature | Status |
|---|---|
| Object IDs, SHA-1 with collision detection, SHA-256 | Available |
| Blobs, trees, commits and annotated tags, read and written in memory with the same IDs as Git | Available |
| Complete trees built in memory, from contents or streams, with dangerous paths refused | Available |
| Push of a new commit to a server over HTTPS, without a local repository | Available |
| A branch replaced, only if it has not changed since it was read (like `--force-with-lease`) | Available |
| Tags created and deleted on a server over HTTPS, never replaced | Available |
| History listed like `git log`: order, range, paths, first parent; a truncated history is reported | Available |
| Nearest tag and number of commits, as `git describe` and `git rev-list --count` give them | Available |
| Merge bases, as `git merge-base --all` gives them | Available |
| Some files of a commit changed or removed, and only what is new sent | Available |
| Clone and fetch in memory over HTTPS: chosen branches, tags, limited depth | Available |
| Files that differ between two commits, tags or directories, as `git diff --raw` lists them, with a choice of paths | Available |
| Renamed and copied files found with the same rules as Git: similarity, limit on the number of files, which is reported | Available |
| Repositories on the disk found, opened and created; Git can use them at the same time | Available |
| Clone to the disk, with its files or bare, and fetch into a repository on the disk, over HTTPS | Available |
| Push of a branch from a repository over HTTPS, with the commits that the server lacks | Available |
| State of the working directory, like `git status`, without the detection of renamed files | Available |
| Files added to the index and removed, commits created or amended, merges finished, like `git add`, `git rm` and `git commit` | Available |
| `git switch`, `git reset` and `git restore`; branches and lightweight tags created and deleted | Available |
| Configuration of Git read and changed like `git config`: levels, includes, conditions, comments kept | Available |
| Comparison of two contents line by line, written as hunks that `git apply` accepts. The whitespace options of Git are available; as with Git, a patch made with them may not apply | Available |
| Three-way merge of a content: conflicts as ranges of lines, markers in the styles `merge`, `diff3` and `zdiff3`, resolution with `ours`, `theirs`, `union` or your own choice | Available |
| Merge of two commits in memory, with the tree and the conflicts of `git merge-tree --write-tree`: renamed files and directories, crossed histories, conflicts listed with their three versions | Available |
| Commits cherry-picked and reverted in memory, with the same IDs as `git cherry-pick` and `git revert` | Available |
| Rebase in memory, with the same IDs as `git rebase`: commits reordered, reworded, combined or left out, conflicts solved one after the other. Branch squashed into one commit | Available |
| Everything else in the [plan](https://github.com/mgrosperrin/gitenginesharp/blob/main/docs/plan.md) | To come |

This publishes a complete set of files to a branch without writing anything to disk. **Files of the branch that are not in the set are removed**, so use a branch that your application owns:

```csharp
using GitEngineSharp;

using var remote = new GitRemote("https://github.com/ada/application.git", GitCredentials.Basic("ada", token));
var main = await remote.GetBranchAsync("main", cancellationToken);

var files = new GitTreeBuilder(main.HashAlgorithm);
files.AddFile("README.md", "# Hello\n"u8.ToArray());
files.AddFile("src/build.sh", "echo hello\n"u8.ToArray(), GitFileMode.Executable);
var tree = files.Build();

var author = new GitIdentity("Ada", "ada@example.com", DateTimeOffset.Now);
ObjectId[] parents = main.CommitId is { } last ? [last] : [];
var commit = GitCommit.Create(tree.Id, parents, author, author, "Say hello");

var result = await remote.PushAsync(commit, tree, main, cancellationToken);
if (result.Status is not (GitPushStatus.Updated or GitPushStatus.AlreadyUpToDate))
{
    Console.WriteLine($"{result.Status}: {result.Reason}");
}
```

- `PushAsync` never overwrites the commits of someone else: if the branch changed after `GetBranchAsync`, it is left as it is and the status is `ReferenceMoved`. Nothing bypasses this check.
- `ForcePushAsync` replaces the history: commits that the branch had when it was read are lost if the new history lacks them, including those of others. Read the branch before the history that you rewrite.
- A refusal by the server is a result, with its reason. If everything was sent but the answer was lost, `GitPushOutcomeUnknownException` says so: look for the commit in the history before you publish again.
- Files are stored exactly as given: line endings and encodings are not converted. A new or changed file that the `.gitattributes` files of the tree assign to Git LFS or to another filter is refused when it is added or when the tree is built, and so is the replacement of a file that the original commit stores with Git LFS. LFS pointers are accepted. `IsAddFileSupported` and `IsBuildSupported` tell it in advance, and the `GitRepositoryOptions` of the builder can ignore it.
- Credentials are sent only to the server of the URL, and are removed from error messages.

This retrieves the last commit of a branch, in memory too, and lists its files:

```csharp
using var repository = await remote.CloneAsync(new GitFetchOptions { Branches = ["main"], Depth = 1 }, cancellationToken);
var latest = repository.ReadCommit(repository.Head.TargetId!.Value, cancellationToken);
foreach (var entry in repository.ReadTree(latest.TreeId, cancellationToken).Entries)
{
    Console.WriteLine($"{entry.Mode} {entry.Name}");
}
```

This then changes some files of the branch. The others are neither sent again nor removed:

```csharp
var branch = await remote.GetBranchAsync("main", cancellationToken);
await remote.FetchAsync(repository, new GitFetchOptions { Branches = ["main"], Depth = 1 }, cancellationToken);

var edit = GitTreeBuilder.FromCommit(repository, branch.CommitId!.Value, cancellationToken: cancellationToken);
edit.SetFile("version.txt", "2.0.0\n"u8.ToArray());
edit.Remove("src/build.sh");
var newTree = edit.Build();
if (!newTree.IsUnchanged)
{
    var ada = new GitIdentity("Ada", "ada@example.com", DateTimeOffset.Now);
    var change = GitCommit.Create(newTree.Id, [branch.CommitId.Value], ada, ada, "Version 2.0.0");
    var published = await remote.PushAsync(change, newTree, branch, cancellationToken);
    Console.WriteLine(published.Status);
}
```

This retrieves the new version, and lists the files that differ from the previous one:

```csharp
await remote.FetchAsync(repository, new GitFetchOptions { Branches = ["main"], Depth = 1 }, cancellationToken);
var newest = repository.FindReference("refs/remotes/origin/main")!.TargetId;
foreach (var file in repository.GetChanges(latest.Id, newest, cancellationToken: cancellationToken))
{
    Console.WriteLine($"{file.Kind} {file.Path}");
}
```

This merges the branch `topic` into `main`, without a working tree. The new commit has two parents, and only what the server lacks is sent:

```csharp
var target = await remote.GetBranchAsync("main", cancellationToken);
using var history = await remote.CloneAsync(new GitFetchOptions { Branches = ["main", "topic"] }, cancellationToken);
var topic = history.FindReference("refs/remotes/origin/topic")!.TargetId!.Value;

var labels = new GitTreeMergeOptions { OursLabel = "main", TheirsLabel = "topic" };
var merge = history.MergeTrees(target.CommitId!.Value, topic, labels, cancellationToken);
if (merge.IsClean)
{
    var merger = new GitIdentity("Ada", "ada@example.com", DateTimeOffset.Now);
    var mergeCommit = GitCommit.Create(merge.TreeId, [target.CommitId.Value, topic], merger, merger, "Merge branch 'topic'");
    var sent = await remote.PushAsync(mergeCommit, merge.Tree, target, cancellationToken);
    Console.WriteLine(sent.Status);
}

foreach (var conflict in merge.Conflicts)
{
    Console.WriteLine($"{conflict.Kind}: {conflict.Message}");
}
```

- `MergeTrees` changes nothing in the repository: a conflict is a result, and `merge.Tree` then contains the files with their conflict markers. `ConflictedFiles` gives the versions to choose from. `merge.ReadFile` and `merge.ReadBlob` give their contents.
- The full history of the two branches is needed to find their common ancestor. If a truncated history prevents it, this is an error, not a wrong merge.
- For a repository on the disk, the settings of Git such as `merge.conflictStyle` and `merge.renames` apply, unless the options give another value.
- A second form of `MergeTrees` takes the common ancestor. With the parent of a commit, it applies the changes of this commit to another one. Our version can also be the result of a previous merge: several commits are then applied one after the other in memory, as `git rebase` does.
- The references are those of `git clone`: `refs/remotes/origin/main`, `refs/tags/v1` and so on. `FetchAsync` then retrieves only what is missing, and tells which references changed.
- Everything received is checked before any reference changes. A truncated history is never hidden: see `IsShallow`.
- The repository is held in memory. `MaxPackLength` limits what a server can send, 2 GB by default.

This copies the last commit of `main` to the branch `release`, like `git cherry-pick -x`:

```csharp
var release = await remote.GetBranchAsync("release", cancellationToken);
using var history = await remote.CloneAsync(new GitFetchOptions { Branches = ["main", "release"] }, cancellationToken);
var fix = history.FindReference("refs/remotes/origin/main")!.TargetId!.Value;

var options = new GitReplayOptions { Committer = new GitIdentity("Ada", "ada@example.com", DateTimeOffset.Now), RecordsOrigin = true };
var picked = history.CherryPick(fix, release.CommitId!.Value, options, cancellationToken);
if (picked.Commit is { } copy)
{
    var sent = await remote.PushAsync(copy, picked.Merge.Tree, release, cancellationToken);
    Console.WriteLine(sent.Status);
}
```

- `picked.Status` tells why there is no commit: conflicts, or nothing to change. Once the conflicts are solved, `CreateCommit` takes the tree, and gives the commit that Git would have created.
- `Revert` undoes a commit in the same way. For a merge commit, `Mainline` tells with which parent to compare it.
- The author, its date and the message are kept. The signature is not, since it would no longer be valid.

This rebases the branch of a pull request onto `main`, and replaces it on the server unless someone else has changed it in the meantime, like `git rebase` and `git push --force-with-lease`:

```csharp
var topic = await remote.GetBranchAsync("topic", cancellationToken);
using var history = await remote.CloneAsync(new GitFetchOptions { Branches = ["main", "topic"] }, cancellationToken);
var main = history.FindReference("refs/remotes/origin/main")!.TargetId!.Value;

var plan = history.PlanRebase(topic.CommitId!.Value, main, cancellationToken: cancellationToken);
var options = new GitRebaseOptions { Committer = new GitIdentity("Ada", "ada@example.com", DateTimeOffset.Now) };
var rebase = history.Rebase(plan, options, cancellationToken);
if (rebase.IsComplete)
{
    var sent = await remote.ForcePushAsync(rebase, topic, cancellationToken);
    Console.WriteLine(sent.Status);
}
```

- `plan.Steps` can be changed first: remove or reorder commits, give another `Message`, or combine a commit with the previous one with `GitRebaseAction.Squash` or `Fixup`.
- `plan.AppliedIds` and `plan.MergeIds` tell which commits were left out: those whose changes `main` already has, and the merges.
- After a conflict, `rebase.StoppedStep` and `rebase.Merge` tell where it is. `GitTreeBuilder.FromMerge` prepares the tree without the conflicts, and `rebase.Continue` takes it.
- `Squash` makes a single commit from the whole branch, like "squash and merge" on a server.

This clones to the disk, then uses the server that the configuration of the repository names, like `git fetch` and `git push`. A `GitRemote` created from a URL does as `git fetch` and `git push` with a URL: `refs/remotes/` does not change unless you give `RemoteName`. To open an existing repository, use `GitRepository.Open` or `GitRepository.Find`:

```csharp
using var local = await remote.CloneAsync(path, cancellationToken: cancellationToken);
using var origin = GitRemote.Open(local, "origin", GitCredentials.Basic("ada", token));
if (origin.IsFetchSupported)
{
    var fetched = await origin.FetchAsync(local, cancellationToken: cancellationToken);
    Console.WriteLine($"{fetched.Updates.Count} references");
}

var pushed = await origin.PushAsync(local, "main", new GitPushOptions { RemoteBranchName = "copy-of-main" }, cancellationToken);
Console.WriteLine($"{pushed.Status} {pushed.Reason}");
```

- References, reflogs, `FETCH_HEAD` and tracking references are those that Git would write. A fetch never changes the working directory: one that would move the branch checked out in it is refused.
- `GitRemote.Open` applies `insteadOf`, `pushInsteadOf`, `pushurl`, `remote.pushDefault` and `branch.<name>.pushRemote`. A repository whose origin uses SSH opens and reads normally: only fetches and pushes fail.
- Credentials go to the server of `FetchUrl`, and to that of `PushUrl` only if it is the same one or if you give them for it. Check these URLs if you did not write the configuration yourself. Credential helpers are never run.
- `PushAsync` with a repository never replaces the history, unless `GitPushOptions.ReplacedCommitId` names the commit that the branch of the server must have.
- Settings such as `http.proxy`, `http.extraHeader` or `push.followTags` are not applied: they give an error rather than a different result. Give your own `HttpClient` in `GitHttpOptions` for those of HTTP. Certificates are always verified, even with `http.sslVerify=false`.

This lists what changed in a working directory, like `git status`:

```csharp
using var repository = GitRepository.Open(path);
var status = repository.GetStatus(cancellationToken: cancellationToken);
foreach (var entry in status.Entries)
{
    Console.WriteLine($"{entry.IndexStatus} {entry.WorkingTreeStatus} {entry.Path}");
}
```

- The files of submodules are not examined yet: a submodule at the expected commit is `NotExamined`, and `IsClean` is then false, unless its `ignore` setting is `dirty` or `all`.
- A file or a directory that cannot be read is an error, where Git only prints a warning.

This commits everything that changed, then pushes it:

```csharp
if (repository.IsAddSupported && repository.IsCommitSupported && !repository.GetStatus(cancellationToken: cancellationToken).IsClean)
{
    await repository.AddAllAsync(cancellationToken: cancellationToken);
    var commit = await repository.CommitAsync("Describe the change", cancellationToken: cancellationToken);
    var sent = await origin.PushAsync(repository, "main", cancellationToken: cancellationToken);
    Console.WriteLine($"{commit.Id} {sent.Status}");
}
```

- `AddAsync` and `RemoveAsync` take paths, not patterns, and change nothing if one of them is refused. Where Git would only print a warning or skip a file, for a repository inside another one for example, they give an error.
- `RemoveAsync` refuses to lose changes that no commit contains, unless `GitRemoveOptions.LosesChanges` is set.
- The author comes from the same variables and settings as with Git, or from `GitCommitOptions`. Without a message, `CommitAsync` uses the one of the merge in progress. Resolutions of conflicts are not recorded for `git rerere`.

This creates a branch, undoes the changes of a file, then goes back:

```csharp
using var repository = GitRepository.Open(path);
await repository.SwitchAsync("topic", new GitSwitchOptions { CreatesBranch = true }, cancellationToken);
await repository.RestoreAsync(["README.md"], cancellationToken: cancellationToken);
await repository.SwitchAsync("main", cancellationToken: cancellationToken);
```

- If changes or untracked files would be lost, `SwitchAsync` changes nothing, and `GitCheckoutConflictException` lists them. As in Git, ignored files are not protected. `RestoreAsync`, `ResetAsync` with `Hard` and `DiscardsChanges` lose changes on purpose.
- A commit can never write outside the working directory or in `.git`. Two files that would have the same name on the disk, such as `a` and `A` on Windows, are an error, where Git keeps only one.
- A submodule only gets an empty directory, as with Git by default.

This finds the nearest version tag in the history of the current commit, like `git describe`, and the number of commits since then. This is what a tool needs to calculate the next version:

```csharp
using var project = GitRepository.Open(path);
var head = project.Head;
var options = new GitNearestTagOptions
{
    IncludesLightweightTags = true,
    Filter = t => t.Name.ToString().StartsWith("refs/tags/v", StringComparison.Ordinal),
};
var nearest = project.FindNearestTag(head.TargetId!.Value, options, cancellationToken);
Console.WriteLine(nearest is null ? "No version yet" : $"{nearest.Tag.Name}, {nearest.Distance} commits ago");
Console.WriteLine(head.SymbolicTarget?.ToString() ?? "No current branch");
```

If the clone is shallow and the missing commits could change the result, `FindNearestTag` throws `GitTruncatedHistoryException` instead of giving a wrong version. The tags must have been fetched: some build servers leave them out.

## Unsupported features

Nothing is skipped silently. An operation that needs something this library does not support, such as an SSH remote, Git LFS or a hook, throws `GitFeatureNotSupportedException` before changing anything. A property next to each such operation tells in advance whether it can run.

Some features can be ignored on purpose with `GitRepositoryOptions`: operations then act as if they were not configured. The [plan](https://github.com/mgrosperrin/gitenginesharp/blob/main/docs/plan.md#unsupported-features-fail-clearly) lists them. For now, `Lfs` and `ExternalFilters` have an effect on `GitTreeBuilder`, `GetStatus`, `AddAsync` and checkouts, `Hooks` on commits, changes of the index, checkouts, branches, tags, fetches and pushes of a repository on the disk, `RequiredSignatures` on commits, and `ReplacementReferences` on the history, `MergeTrees`, `GetStatus`, `RemoveAsync`, `CommitAsync` and checkouts, `ExternalDiffAndMergeDrivers` on `MergeTrees`: the other operations concerned are still to come. For a remote, see `GitRemote.IsPushSupported`.

## Third-party software

SHA-1 collision detection is a port of [sha1collisiondetection](https://github.com/cr-marcstevens/sha1collisiondetection), under the MIT license. See [`THIRD-PARTY-NOTICES.txt`](https://github.com/mgrosperrin/gitenginesharp/blob/main/THIRD-PARTY-NOTICES.txt).

## License

[MIT](https://github.com/mgrosperrin/gitenginesharp/blob/main/LICENSE)
