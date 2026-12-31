# GitEngineSharp

A Git client library written entirely in .NET 11. No native dependency: it runs wherever .NET runs, without an installed `git` or `ssh`.

> **Status: under construction.** Files can be published to a server and repositories retrieved in memory, over HTTPS. Local repositories cannot be opened yet. The design is in [`docs/plan.md`](https://github.com/mgrosperrin/gitenginesharp/blob/main/docs/plan.md) and progress is tracked in the [1.0.0 milestone](https://github.com/mgrosperrin/gitenginesharp/milestone/1).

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
| Configuration of Git read and changed like `git config`: levels, includes, conditions, comments kept. Outside a repository for now | Available |
| Files that differ between two commits, tags or directories, as `git diff --raw` lists them, with a choice of paths | Available |
| Renamed and copied files found with the same rules as Git: similarity, limit on the number of files, which is reported | Available |
| Comparison of two contents line by line, written as hunks that `git apply` accepts. The whitespace options of Git are available; as with Git, a patch made with them may not apply | Available |
| Three-way merge of a content: conflicts as ranges of lines, markers in the styles `merge`, `diff3` and `zdiff3`, resolution with `ours`, `theirs`, `union` or your own choice | Available |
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

- The references are those of `git clone`: `refs/remotes/origin/main`, `refs/tags/v1` and so on. `FetchAsync` then retrieves only what is missing, and tells which references changed.
- Everything received is checked before any reference changes. A truncated history is never hidden: see `IsShallow`.
- The repository is held in memory. `MaxPackLength` limits what a server can send, 2 GB by default.

## Unsupported features

Nothing is skipped silently. An operation that needs something this library does not support, such as an SSH remote, Git LFS or a hook, throws `GitFeatureNotSupportedException` before changing anything. A property next to each such operation tells in advance whether it can run.

Some features can be ignored on purpose with `GitRepositoryOptions`: operations then act as if they were not configured. The [plan](https://github.com/mgrosperrin/gitenginesharp/blob/main/docs/plan.md#unsupported-features-fail-clearly) lists them. For now, only `Lfs` and `ExternalFilters` have an effect, on `GitTreeBuilder`: the other operations concerned are still to come. For a remote, see `GitRemote.IsPushSupported`.

## Third-party software

SHA-1 collision detection is a port of [sha1collisiondetection](https://github.com/cr-marcstevens/sha1collisiondetection), under the MIT license. See [`THIRD-PARTY-NOTICES.txt`](https://github.com/mgrosperrin/gitenginesharp/blob/main/THIRD-PARTY-NOTICES.txt).

## License

[MIT](https://github.com/mgrosperrin/gitenginesharp/blob/main/LICENSE)
