# GitEngineSharp

A Git client library written entirely in .NET 11. No native dependency: it runs wherever .NET runs, without an installed `git` or `ssh`.

> **Status: under construction.** Files can be published to a server over HTTPS. Local repositories cannot be opened yet. The design is in [`docs/plan.md`](https://github.com/mgrosperrin/gitenginesharp/blob/main/docs/plan.md) and progress is tracked in the [1.0.0 milestone](https://github.com/mgrosperrin/gitenginesharp/milestone/1).

| Package | Content |
|---|---|
| `GitEngineSharp.Client` | Client API: commit, push, fetch, working tree, merge, rebase |
| `GitEngineSharp.Core` | Objects, packs, references and protocol messages, with no network access |

## What works today

| Feature | Status |
|---|---|
| Object IDs, SHA-1 with collision detection, SHA-256 | Available |
| Blobs, trees and commits, read and written in memory with the same IDs as Git | Available |
| Complete trees built in memory, from contents or streams, with dangerous paths refused | Available |
| Push of a new commit to a server over HTTPS, without a local repository | Available |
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

- Commits of someone else are never overwritten: if the branch changed after `GetBranchAsync`, it is left as it is and the status is `BranchMoved`.
- A refusal by the server is a result, with its reason. If everything was sent but the answer was lost, `GitPushOutcomeUnknownException` says so: look for the commit in the history before you publish again.
- Files are stored exactly as given: `.gitattributes` rules, such as Git LFS, are not applied yet.
- Credentials are sent only to the server of the URL, and are removed from error messages.

## Unsupported features

Nothing is skipped silently. An operation that needs something this library does not support, such as an SSH remote, Git LFS or a hook, throws `GitFeatureNotSupportedException` before changing anything. A property next to each such operation tells in advance whether it can run.

Some features can be ignored on purpose with `GitRepositoryOptions`: operations then act as if they were not configured. The [plan](https://github.com/mgrosperrin/gitenginesharp/blob/main/docs/plan.md#unsupported-features-fail-clearly) lists them. The operations concerned by these options are still to come, and files pushed with `GitRemote` are not checked for Git LFS yet. For a remote, see `GitRemote.IsPushSupported`.

## Third-party software

SHA-1 collision detection is a port of [sha1collisiondetection](https://github.com/cr-marcstevens/sha1collisiondetection), under the MIT license. See [`THIRD-PARTY-NOTICES.txt`](https://github.com/mgrosperrin/gitenginesharp/blob/main/THIRD-PARTY-NOTICES.txt).

## License

[MIT](https://github.com/mgrosperrin/gitenginesharp/blob/main/LICENSE)
