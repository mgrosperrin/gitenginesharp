# GitEngineSharp

A Git client library written entirely in .NET 11. No native dependency: it runs wherever .NET runs, without an installed `git` or `ssh`.

> **Status: under construction.** No repository can be opened yet: only Git objects in memory are available. The design is in [`docs/plan.md`](https://github.com/mgrosperrin/gitenginesharp/blob/main/docs/plan.md) and progress is tracked in the [1.0.0 milestone](https://github.com/mgrosperrin/gitenginesharp/milestone/1).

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
| Everything else in the [plan](https://github.com/mgrosperrin/gitenginesharp/blob/main/docs/plan.md) | To come |

```csharp
using GitEngineSharp;

var files = new GitTreeBuilder();
files.AddFile("README.md", "# Hello\n"u8.ToArray());
files.AddFile("src/build.sh", "echo hello\n"u8.ToArray(), GitFileMode.Executable);
var tree = files.Build();

var author = new GitIdentity("Ada", "ada@example.com", DateTimeOffset.Now);
var commit = GitCommit.Create(tree.Id, [], author, author, "Say hello");

Console.WriteLine(commit.Id); // the ID that git would give
```

## Unsupported features

Nothing is skipped silently. An operation that needs something this library does not support, such as an SSH remote, Git LFS or a hook, throws `GitFeatureNotSupportedException` before changing anything. A property next to each such operation tells in advance whether it can run.

Some features can be ignored on purpose with `GitRepositoryOptions`: operations then act as if they were not configured. The [plan](https://github.com/mgrosperrin/gitenginesharp/blob/main/docs/plan.md#unsupported-features-fail-clearly) lists them. The operations concerned are still to come.

## Third-party software

SHA-1 collision detection is a port of [sha1collisiondetection](https://github.com/cr-marcstevens/sha1collisiondetection), under the MIT license. See [`THIRD-PARTY-NOTICES.txt`](https://github.com/mgrosperrin/gitenginesharp/blob/main/THIRD-PARTY-NOTICES.txt).

## License

[MIT](https://github.com/mgrosperrin/gitenginesharp/blob/main/LICENSE)
