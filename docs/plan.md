# GitEngineSharp: design and plan

Written on December 31, 2026.

This document describes the design and the decisions. The work to do is tracked in the issues of the [1.0.0 milestone](https://github.com/mgrosperrin/gitenginesharp/milestone/1): one issue per phase, one sub-issue per step, with their dependencies. The contribution rules are in `AGENTS.md`.

## 1. Goal

A Git client library written entirely in .NET. It depends only on .NET 11: no embedded native binary, no call to an installed `git` or `ssh`.

The target is the complete library, version 1.0. Three use cases serve to check that the scope is sufficient:

| Use case | What it requires from the engine |
|---|---|
| **Application generation**: publish generated code without writing anything to disk | In-memory commit, push |
| **Version calculation** from history, like GitVersion | Tags, branches, history walking, merge bases, commit distance |
| **Work management**: bring the current branch up to date with `main` | Fetch, working tree, merge, squash, rebase, conflicts, protected force push |

The library provides Git features. Rules specific to each application, such as how a version number is calculated, stay in the application.

### Out of scope

- The Git CLI and a Git server. The structure does not rule them out, but no code or abstraction is added in anticipation.
- Running external programs: hooks, `clean`/`smudge` filters, credential helpers, diff or merge drivers. Launching them would bring back a dependency on the machine. This choice holds for now and may be revisited.
- Git LFS, which is a separate protocol from Git.

When an operation depends on one of these, it fails by default with an explicit error (see below).

### What "100% compatible" means

For each shipped feature:

1. what GitEngineSharp writes is accepted by official Git, including `git fsck --strict`;
2. what official Git writes is read correctly;
3. for the same content, object IDs are identical;
4. **an on-disk repository is used the way Git would use it**, internal state files included: `ORIG_HEAD`, `FETCH_HEAD`, `MERGE_HEAD`, `MERGE_MSG`, reflogs, state of a rebase or cherry-pick in progress. An operation started by one tool can be finished by the other;
5. an unsupported feature produces an explicit error, never an approximate result, unless the application has asked to ignore it.

Packs will not be byte-for-byte identical to Git's: the format does not require it.

### Unsupported features: fail clearly

Nothing should suggest that an operation succeeded if part of it was skipped. The mechanism has three elements.

**1. An explicit error.** `GitFeatureNotSupportedException` states the feature involved, what revealed it (file, configuration key, URL) and, where possible, what to do. It is thrown **before any change** to the repository, the working tree or the server. It affects only the operations that depend on the feature: a repository with an SSH origin opens and reads normally.

**2. A property next to each affected method.** The application can tell, before calling, whether the operation is supported in this repository:

```csharp
if (remote.IsFetchSupported)          // false if the origin uses SSH
    await remote.FetchAsync(repository, cancellationToken: ct);
```

- The property takes the repository configuration and the chosen options into account.
- It performs no network access and no file scan, and does not throw.
- `false` guarantees that the call will fail. `true` means that no obstacle is known: a checkout may still discover an LFS file in the requested commit, and will then fail before changing anything.

**3. An option for optional features.** It is chosen when the entry point is created: opening, creating or cloning a repository, or creating an in-memory remote client.

```csharp
using var repository = GitRepository.Open(path, new GitRepositoryOptions
{
    Lfs = GitUnsupportedFeatureBehavior.Ignore,    // Error by default
    Hooks = GitUnsupportedFeatureBehavior.Ignore,
});
```

A feature is optional if the operation still makes sense without it. In "ignore" mode, the library acts as if the feature were not configured.

| Situation | Affected operations | Optional | If ignored |
|---|---|---|---|
| SSH, `git://` or remote-helper origin (URL evaluated after `insteadOf`, `pushInsteadOf` and `pushurl`) | Fetch, clone, push | No | |
| Origin designated by a local path or `file://` | Fetch, clone, push | No | |
| Origin whose configured URL uses HTTP without encryption, unless `GitHttpOptions.AllowUnencryptedHttp` is set | Fetch, push | No | |
| Setting that changes an exchange: `http.*` such as `proxy`, `extraHeader` or `sslCAInfo` (unless the application gives its `HttpClient`), `protocol.*.allow=never`, `transfer.credentialsInUrl=die`, `fsckObjects`, server or push options, `mirror`, `push.followTags`, `remote.<name>.push`, several push URLs, submodules to process | Fetch, push | No | |
| Submodule to update because of `submodule.recurse` | Switch, reset, restore, clone | No | |
| Git LFS (`filter=lfs`), even if LFS is not installed. Adding a pointer is accepted | Checkout, add, in-memory commit, status of a file that may have changed | **Yes** | Content is read and written as is: pointer on checkout, full file stored in Git on add |
| Other external filter. In memory, any name; on disk, only if the configuration defines a command for the operation or declares the filter as required | Checkout, add, in-memory commit, status of a file that may have changed | **Yes** | Content not transformed, even if the filter is declared as required |
| `working-tree-encoding` with an encoding that .NET lacks or converts differently from Git, such as SHIFT-JIS | Checkout, add, status of a file that may have changed | No | |
| Active hook that the operation should trigger | Add, remove, commit, merge, rebase, checkout, reset, creation or deletion of a branch or a tag, fetch, push | **Yes** | Hook not run |
| External diff or merge driver | Diff, merge, rebase | **Yes** | Built-in engine used |
| Signature required but no signing function supplied | Commit, tag, cherry-pick, revert, rebase | **Yes** | Object created without a signature |
| Replacement references (`refs/replace`) or grafts (`info/grafts`) | History reading, merge, status, remove, commit, checkout | **Yes** | Original objects used |
| `i18n.commitEncoding` other than UTF-8, or changes set aside by `git merge --autostash` | Commit | No | |
| `i18n.commitEncoding` other than UTF-8, or a commit in an encoding that .NET lacks or converts differently from Git | Cherry-pick, revert, rebase, squash | No | |
| Settings `trailer.*`, or `core.commentChar` other than `#` | Cherry-pick with the line "(cherry picked from commit ...)" | No | |
| `revert.reference=true`, if the application does not give the message | Revert | No | |
| `rebase.rebaseMerges`, or `rebase.backend=apply` | Rebase | No | |
| `notes.rewriteRef` | Amending a commit | No | |
| Submodule whose files must be deleted | Remove, unless only the index changes | No | |
| `merge.renormalize=true` | Merge | No | |
| Partial clone, sparse checkout, split or sparse index | Those whose result depends on it | No | |
| Unsupported rebase instruction, such as `exec` | Resuming the rebase | No | |
| Unknown extension or format version | Opening the repository | No | |

Five clarifications:

- Reading a raw object by its ID always returns its exact content, including an LFS pointer: that is what Git stored.
- The status does not examine the files of submodules before phase 7: it reports `NotExamined`, never "unchanged", unless the `ignore` settings hide these changes.
- An option that only speeds Git up, such as `fsmonitor`, is ignored without an error, because the result stays the same. An unknown configuration key is ignored, as in Git.
- An in-memory commit is checked by `GitTreeBuilder`, with its own options, against the `.gitattributes` files of the tree being built. Files identical to those of the original commit are left alone. There is no repository configuration in memory: line endings and encodings are not converted.
- An in-memory merge reads the attributes `merge` and `conflict-marker-size` in the `.gitattributes` files of our version and, for a repository on the disk, in the files outside it that Git also reads. An external driver is one that the configuration defines; for a repository in memory, it is any name other than `text`, `binary` and `union`. Only the merge tells which files need one: `IsMergeTreesSupported` cannot report it, but the merge that fails has changed nothing.
- Ignoring LFS on add can bring large files into the history. The documentation of the option must say so.

At the start of each phase, the Git options that affect the shipped features are inventoried. Each one is either supported, reported with an error, or classified as having no effect on the result. A test covers each error case.

## 2. Decisions

| Topic | Decision |
|---|---|
| Platform | `net11.0` only |
| Packages | `GitEngineSharp.Core` and `GitEngineSharp.Client` |
| Transport | HTTPS with a token first; SSH later, behind the same abstraction |
| Reference scope | Version 1.0; phases only set a construction order |
| Forges tested | GitHub and Azure DevOps |
| Hooks, external filters, Git LFS | Excluded for now: error by default, can be ignored through an option |
| Work tracking | GitHub issues: phases, steps and dependencies |
| Branches | `<type>/<target version>/<name>`, with `features` or `bugfixes` |
| Language | English for everything in the repository and on GitHub |
| On-disk repository | Same behavior as Git, internal state files included |
| Stash, submodules, worktrees | Included in version 1.0 |
| Hashing | SHA-1 and SHA-256 supported from the start in the `ObjectId` type |
| Official Git | Reference in tests, never used at runtime |
| License | MIT, already in place |

SHA-256 is supported from the start because Git has announced that it will become the default format for new repositories in Git 3.0, as will `reftable` for references. Adding it later would mean changing a public type used everywhere.

### License: a rule to follow

Git is under GPLv2, GitEngineSharp under MIT. Translating Git's code into C# could place the library under the GPL. Therefore:

- we implement from the **specifications** (`gitformat-*`, `gitprotocol-*`) and from **observed behavior**;
- Git's code may be read to resolve an ambiguity, but it is neither copied nor transposed;
- Git's tests help list the cases to cover; our own tests are written from scratch;
- Git's diff engine, `xdiff`, is under the LGPL: same rule;
- exception: `sha1dc`, the collision detector used by Git, is under MIT. It may be ported, keeping its notice.

## 3. What has been verified

Tests run with the .NET SDK 11.0.101, Git 2.43.0 and the Git sources (`b8df996`).

| Question | Result | Consequence |
|---|---|---|
| Reading a compressed object inside a pack | `ZLibDecoder` returns the exact number of bytes consumed | Basis of the pack reader |
| Using `ZLibStream` instead | While reading, it goes past the end of the object (5,057 bytes read instead of 5,011) | Ruled out for packs |
| Pushing a commit whose parent exists only on the server | Accepted, with `receive.fsckObjects` enabled | Phase 1 works without a fetch |
| Pushing after the branch has moved | Refused by the server (`ng`) | No silent overwrite |
| .NET SHA-1 throughput on this machine | About 1,070 MB/s | Baseline for the version with collision detection |
| IDs on NuGet | Neither is published | Names available to date |

The third result is the most important. The server advertises the ID of the latest commit at the start of the push. An application that regenerates the **whole** tree can therefore publish a new version without downloading anything. Changing **a few files** of an existing repository, however, requires reading the tree: that is phase 2.

Not verified at this stage: the precise behavior of each forge and the throughput of a `sha1dc` written in C#.

## 4. Architecture

```
GitEngineSharp.Client     Public API: commit, push, then fetch, clone…
        │                 HTTPS transport and authentication
        ▼
GitEngineSharp.Core       Objects, hashing, packs, references, pkt-line,
                          protocol messages. No network access.
```

`Core` knows nothing about HTTP or credentials. This is what would allow another project to reuse it.

### Transport

A connection opens an exchange with a Git service (`git-receive-pack` or `git-upload-pack`) and returns the server's advertisement. It then sends a request and returns the response as a stream.

```csharp
public interface IGitTransport
{
    ValueTask<IGitConnection> ConnectAsync(
        GitService service, CancellationToken cancellationToken);
}

public interface IGitConnection : IAsyncDisposable
{
    PipeReader Advertisement { get; }

    ValueTask<PipeReader> ExchangeAsync(
        Func<PipeWriter, CancellationToken, ValueTask> writeRequest,
        CancellationToken cancellationToken);
}
```

HTTP makes one request per exchange; SSH would keep a channel open. The contract is checked from phase 1 by two implementations: HTTPS and an in-memory test transport. It stays internal until SSH arrives, to avoid freezing a public API too early.

### In-memory and on-disk repositories

Objects and references are read through two abstractions, each with an in-memory version and an on-disk version. History, merge bases, merge and rebase build on them, so they also work **without a working tree**. Only the index, status and checkout require a disk.

### API for phase 1

The [README](../README.md#what-works-today) shows it in full.

- The tree is the whole content of the branch: files that it does not contain are removed. `GitTreeBuilder.FromCommit` starts from the tree of an existing commit, in order to change some files. Only new objects are then sent, and `GitTreeSnapshot.IsUnchanged` tells that a commit would change nothing. `Clear` allows supplying a complete set of files with the same benefits.
- `GitRemote.GetBranchAsync` gives the expected state of the branch, or its absence. If it has changed when `PushAsync` runs, the result says so and nothing is overwritten.
- The last commit of the branch must be a parent of the new one. `ForcePushAsync` replaces the history instead, always tied to the state that was read. There is no unconditional force push.
- A server rejection is a **result** (`Rejected`, with the reason). A network failure or an invalid response is an **exception**.
- If the connection drops after sending, the state is unknown. The library reports it with `GitPushOutcomeUnknownException` and does not resend on its own.
- Secrets that a server sends back are removed from messages and exceptions.

### API for the in-memory fetch

- `GitRemote.CloneAsync` returns a `GitRepository` in memory, with the same references as `git clone`. `FetchAsync` updates one.
- Reading an object is synchronous: the data are local. Only operations that use the network are asynchronous.
- As in Git, references change only once it is certain that nothing is missing. Objects that nothing needs stay unknown to the repository.
- A repository does not become truncated without a request: if the history of the server is itself truncated, the fetch fails unless a depth is given.
- A tag that exists with another value is reported as rejected, not replaced.

### API for repositories on the disk

- `GitRepository.Open`, `Find` and `Create` are synchronous: they only read or write local files. `GitRemote.CloneAsync` with a path creates a repository, and deletes what it created if it fails.
- `GitRemote.Open` finds the server in the configuration of a repository. A URL that cannot be used is only an error for fetches and pushes.
- With a URL only, the configuration of the remotes is not used and no tracking reference changes, even if a remote has the same URL: this is what Git does. A name in the options designates a remote.
- As Git 2.48 and later, a fetch that uses the rules of the configuration creates `refs/remotes/<name>/HEAD`. `fetch.followRemoteHEAD` and `remote.<name>.followRemoteHEAD` are applied; an invalid value is an error, whereas Git ignores it with a warning.
- `url.*.insteadOf` applies to the URLs of the configuration. If it would replace a URL given by the application, a clone to the disk, a fetch or a push fails, since the credentials are for that URL.
- Each URL has its own credentials. Those of the application are used for the push URL only if its scheme, host and port are those of the fetch URL.
- `http.sslVerify=false` is never applied, since it would only weaken security. `http.sslCAInfo` is ignored at the system level, where the installer of Git for Windows sets it to its own copy of the public authorities.
- After a push, a tracking reference that could not be changed is reported in `GitPushResult.TrackingFailure`: the push itself has succeeded.

### API for the in-memory merge

- `GitRepository.MergeTrees` merges two commits like `git merge-tree --write-tree`, or two versions whose common ancestor is given. Cherry-pick, revert and rebase use the second form, or the third one, in which our version is the result of a previous merge.
- A conflict is a **result**. The merged tree, the kinds of conflicts and the versions of each file are those of Git, which random histories check.
- An option that is null takes the value of the configuration (`merge.*`, then `diff.*` where Git does so), then the default value of Git.
- Nothing is written: the new objects are in a `GitTreeSnapshot`, ready for `GitRemote.PushAsync`. `GitTreeMerge` reads the files of the result and the versions of the conflicts, which the repository does not have.
- A result without conflict can be our version of a next merge. Its tree then has all that the repository lacks, so each step of a rebase stands alone. The result is not exposed as a repository: its other methods would write references to objects that do not exist on the disk.
- Lines are compared and placed like Git 2.54 and later, which compares them again once the changes of the `histogram` algorithm have moved. Older versions rarely give another result.
- Known differences with Git: a file is never lost when it follows a renamed directory, a directory with a dangerous name is not written, and the ID of the common ancestor in the markers always has 7 digits.

### API for cherry-pick and revert

- `GitRepository.CherryPick` and `Revert` merge with the parent of the commit, or with the commit itself, as the common ancestor. They give a commit with the same ID as Git, the conflicts, or nothing to change.
- No branch moves and nothing is written, so no hook is run. The commit is pushed with the tree of its merge.
- The author and the message are copied as bytes, after a conversion to UTF-8. The signature and the other headers are not kept.
- After a conflict, `GitCommitReplay.CreateCommit` creates the commit from the tree that solves it.
- Known differences with Git: short IDs in the markers always have 7 digits and at most 4,096 characters of the title, a commit after which the history is truncated is refused instead of being taken for a first commit. If both sides add a file that one of them has renamed, Git can commit conflict markers without reporting them: here, this is a conflict.

### API for rebase and squash

- `GitRepository.PlanRebase` gives the list of `git rebase`, as data that the caller can change. Merges and commits whose changes are already in the other branch are left out and reported. Like `git patch-id`, this comparison ignores whitespace and line numbers.
- `Rebase` applies the list, where each step merges into the tree of the previous one, and stops at the first conflict. `GitRebase.Continue` takes the tree that solves it and gives another result.
- `GitRemote.ForcePushAsync` sends all the new commits with the trees and files of each of them, and replaces the branch with a lease.
- `Squash` merges a branch into a single commit whose only parent is the target.
- The number of commits is limited by `GitRebaseOptions`, and the created objects to 2 GB.
- `rebase.autoSquash` only concerns `git rebase --interactive`, and `rebase.updateRefs` and `notes.rewriteRef` only references: they have no effect.
- Known differences with Git, all with a changed list: if the first of several combined commits no longer changes anything, the next ones are not combined with the commit before it. If the combination changes nothing, it is left out instead of stopping. If the last one no longer changes anything, its message is left out without the comments that Git then forgets in the message. Comments are kept in a message that the caller gives.
- The attributes `diff` and `binary` are not read when commits are compared. A commit that is not recognized for this reason usually becomes empty, and is then left out.

## 5. Security

Everything that comes from the network or from a repository is considered hostile.

| Risk | Measure |
|---|---|
| SHA-1 collision (SHAttered) | `sha1dc` detection for every object ID; failure if a collision is detected |
| Decompression bomb | Configurable limits; no allocation based on an advertised size |
| Cyclic or overly deep deltas | Iterative resolution, cycle detection, bounded depth |
| Dangerous paths (`..`, `.git` and its NTFS and HFS+ variants) | Refused when the tree is created, then on checkout |
| Commit injection | `<`, `>`, NUL and line feeds refused in names and email addresses |
| Token leak | Never in logs, exceptions or `ToString()`; sent only to the configured origin |
| Malicious redirect | Followed on the first request only; never from HTTPS to HTTP; no token to another origin |
| Cleartext connection | HTTP refused by default |
| Checkout outside the repository through a symbolic link | Each parent directory checked before writing |
| Loss of local work | Checkout, merge and rebase refused if they would overwrite unsaved changes |
| Force push that erases someone else's work | Always tied to the expected state of the branch; no unconditional force push |
| Hostile submodule (malicious name, path or URL) | Names and paths validated, URLs limited to allowed transports, bounded nesting depth |
| Token sent to a submodule's server | Credentials requested from the application for each origin, never reused across origins |
| Hostile repository configuration | No program launched; repository ownership checked, like `safe.directory` |
| Hostile text from the server | Messages exposed as untrusted data, control characters neutralized |

.NET's fast SHA-1 is reserved for pack checksums, which do not identify an object. Git allows the same distinction.

## 6. Performance

- Streaming reads and writes with `System.IO.Pipelines`: a push never holds the whole pack in memory.
- `ObjectId` is an allocation-free struct; buffers come from `ArrayPool`; parsing works on `Span<byte>`.
- Parallel compression of large objects if measurements justify it.
- Deltas are not produced in phase 1: the protocol does not require them. The pack is larger but valid.
- History walking uses Git's `commit-graph` when present.

Measurements with BenchmarkDotNet: push of 100 files, of 10,000 small files and of one 500 MB file; walk of 100,000 commits; status on 50,000 files. The first run serves as the baseline. Numeric targets will be set afterwards, comparing with `git` and LibGit2Sharp in the benchmark project only.

If speed and security conflict, security wins: collision detection cannot be disabled.

## 7. Scope of version 1.0 and phases

Each phase delivers a usable NuGet prerelease (`1.0.0-alpha.1`, `1.0.0-alpha.2`…), but only version 1.0.0 covers the three use cases in a stable way.

| Phase | Issue | Content | Done when |
|---|---|---|---|
| **1. Create and push** | [#2](https://github.com/mgrosperrin/gitenginesharp/issues/2) | Git objects, in-memory commit, pack writing and HTTPS push. | An application publishes two successive versions to a real server without writing anything to disk. |
| **2. Read and walk history** | [#3](https://github.com/mgrosperrin/gitenginesharp/issues/3) | In-memory fetch and clone, pack reading, tags, history and merge bases. | A single file of a remote repository is changed and pushed, without a disk. |
| **3. On-disk repository** | [#4](https://github.com/mgrosperrin/gitenginesharp/issues/4) | Configuration, objects, references, reflog and locks, behaving the same as Git. | Git and GitEngineSharp take turns using the same repository. |
| **4. Working tree** | [#5](https://github.com/mgrosperrin/gitenginesharp/issues/5) | Index, status, checkout, worktrees and file rules. | Status matches Git's on the test repositories. |
| **5. Compare and merge** | [#6](https://github.com/mgrosperrin/gitenginesharp/issues/6) | Diff, renames, three-way merge and conflicts. | Trees and conflicts match Git's on the merge corpus. |
| **6. Rewrite history** | [#7](https://github.com/mgrosperrin/gitenginesharp/issues/7) | Cherry-pick, revert, squashing, rebase and stash. | Trees match Git's on the rebase corpus, conflicts included. |
| **7. Submodules** | [#8](https://github.com/mgrosperrin/gitenginesharp/issues/8) | Adding, updating, status and merging of submodules. | Git and GitEngineSharp take turns managing the same submodules, nested ones included. |
| **8. Stabilize and release 1.0.0** | [#9](https://github.com/mgrosperrin/gitenginesharp/issues/9) | Performance, security, documentation and final API. | Each of the three use cases has a complete example tested in CI, and version 1.0.0 is published. |

The detailed content, completion criteria and dependencies of each step are in the sub-issues. One step is one pull request, tests included. Dependencies between steps take precedence over the order of phases: a phase 5 step may start early if nothing blocks it.

Version calculation is covered by step 3.9 ([#37](https://github.com/mgrosperrin/gitenginesharp/issues/37)), work management by step 6.8 ([#61](https://github.com/mgrosperrin/gitenginesharp/issues/61)).

### Design points specific to some phases

- **Phase 1**: the application supplies the complete tree for each version, all files are sent again, and an identical version still creates a commit. Step 2.8 ([#27](https://github.com/mgrosperrin/gitenginesharp/issues/27)) has lifted these three limits.
- **Phase 2**: a truncated history is reported. Many CI systems fetch only the latest commits, which would give a wrong version number without warning.
- **Phase 6**: rebase and cherry-pick also exist in memory. The application can know whether there will be a conflict before touching the working tree.
- **Phase 7**: until this phase, an operation that should update a submodule fails with an explicit error.
- **Signing**: creation and verification go through functions supplied by the application, since launching `gpg` is excluded.

### After version 1.0

SSH, partial clone, sparse checkout, hooks, filters and Git LFS if the need is confirmed.

## 8. Test strategy

1. **Unit**: formats, edge cases, invalid input.
2. **Cross-checks**: GitEngineSharp writes and Git verifies, then the reverse, on the oldest Git version selected and the newest.
3. **Fuzzing**: no input may cause a loop, a crash or an unbounded allocation.
4. **Real forges**: GitHub and Azure DevOps, in scheduled runs on dedicated repositories, outside pull requests to avoid exposing a token.
5. **Scenarios**: one example per use case (generation, version, work management), run in CI as soon as its last step is delivered.
6. **Explicit errors**: for each row of the table in section 1, a test of the property, the error, the absence of changes and the "ignore" mode.
7. **Cross-tool resume**: an operation stopped on a conflict by one tool is finished by the other, both ways.

## 9. Risks

| Risk | Response |
|---|---|
| `sha1dc` too slow in C# | Measure from step 1.2; vectorize the check; hash several objects in parallel |
| Behavior differences between forges | Tests on real forges before the first prerelease |
| Merges that differ from Git's | Corpus of real merges replayed by both engines; any unexplained difference blocks CI |
| Rebase state files changed by a new Git version | Cross-checks on the newest version; unknown state refused |
| Azure DevOps without protocol v2 (not verified) | Original protocol supported from phase 2 |
| GPL contamination | Rule in section 2, repeated in `AGENTS.md` and `CONTRIBUTING.md` and checked in review |
| Breadth of "100% compatible" | Compatibility guaranteed per shipped feature, with a public table of supported features |
