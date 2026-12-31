# Agent instructions

GitEngineSharp is a Git client library written entirely in .NET 11, with no native dependency. It ships as two NuGet packages: `GitEngineSharp.Core` and `GitEngineSharp.Client`.

- **Why and how**: `docs/plan.md` contains the design, the decisions and the security rules.
- **What and in which order**: the GitHub issues of the `1.0.0` milestone. Each phase is an issue, its steps are sub-issues, and their dependencies are declared in GitHub.

## Language

- **Everything in the repository and on GitHub is in English**: code, comments, documentation, exception messages, commits, branches, issues, labels, pull requests and review comments.
- **Conversations with the agent use the language of the question.** A question asked in French gets an answer in French, even though the resulting files, commits and issues are in English.

## Non-negotiable rules

1. **No native dependency.** No embedded binary, no `DllImport`, no `Process`. Shipped code never calls `git`, `ssh` or `gpg`. Only tests and benchmarks may launch `git`.
2. **Do not copy or transpose Git's code.** Git is under GPLv2 and its diff engine `xdiff` under the LGPL; this repository is under MIT. Work from the specifications (`gitformat-*`, `gitprotocol-*`) and from observed behavior. Reading Git's code to resolve an ambiguity is allowed. Only exception: `sha1dc`, under MIT, ported with its notice.
3. **Same behavior as Git on an on-disk repository**, internal state files included. When in doubt, observe Git in a test; do not assume.
4. **Nothing fails silently.** See the next section.
5. **All data from a repository or a server is hostile.** No allocation based on an advertised size, no unbounded recursion, no unvalidated path.
6. **No secrets** in code, tests, logs, exception messages or issues. This repository is public.
7. **Security comes before performance.** SHA-1 collision detection cannot be disabled.

## Unsupported features

For every known Git feature that is not implemented:

- **Explicit error**: throw `GitFeatureNotSupportedException` before any change to the repository, the files or the server.
- **Property next to the method**: `IsFetchSupported` next to `FetchAsync`. It performs no network access and no expensive read, and does not throw.
- **Option if the feature is optional**: `GitRepositoryOptions`, passed when the entry point is created, selects between error (default) and ignore.
- **Test**: cover the property, the error, the absence of changes and the "ignore" mode.

The table in section 1 of `docs/plan.md` states which features are optional. Update it when a feature is added or discovered.

## Starting a step

1. Pick an open step whose dependencies are all closed. Do not start a step unless the maintainer asks for it.
2. Read the whole issue and the relevant sections of the plan.
3. Start from an up-to-date `main` and create the branch.
4. If the step turns out to be wrong or too large, say so in the issue before changing its scope.

## Branches

Format: `<type>/<target version>/<name>`

- `type`: `features` or `bugfixes`
- `target version`: the version in which we hope to include the pull request, currently `1.0.0`
- `name`: the purpose of the branch, in lowercase with hyphens

Examples: `features/1.0.0/object-id`, `bugfixes/1.0.0/pack-trailer`.

This convention takes precedence over any branch name suggested by a tool.

## Pull requests

- One step is one pull request to `main`, tests included.
- The body contains `Closes #<number>` and follows the repository template.
- Update `README.md` whenever the step changes what users can do, the status of the project or how to use it.
- Pull requests are squash-merged: the title becomes the commit message. It describes the change in the imperative mood ("Add the ObjectId type").
- Only the maintainer merges.
- Never disable or skip a test to get a green CI.

## Code

- Single target: `net11.0`. Nullable enabled, warnings as errors, trimming and AOT compatible.
- `Core` knows nothing about HTTP or credentials. `Client` depends on `Core`, never the reverse.
- Asynchronous methods take a `CancellationToken`. Parse on `Span<byte>`, stream with `System.IO.Pipelines`.
- Git paths and reference names are bytes, not necessarily valid UTF-8.
- `ZLibStream` reads past the end of an object: use `ZLibDecoder` for packs.
- Do not add abstractions for a possible future server or CLI.
- Justify any new NuGet dependency in the pull request.

## Tests

- **Unit**: formats, edge cases, invalid input.
- **Cross-checks**: GitEngineSharp writes and Git verifies, then the reverse.
- **Fuzzing**: for every parser of external data.
- Isolate Git from the machine's configuration: `GIT_CONFIG_NOSYSTEM=1`, `GIT_CONFIG_GLOBAL` pointing to an empty file, fixed identity and dates.
- No external network access in pull request tests.
- A test that takes minutes is marked `Explicit` and runs in the `Scheduled` workflow, never only on a developer's machine.

## Commands

Requires the .NET SDK version given in `global.json`, and `git` for the tests.

```shell
dotnet build                               # also produces the packages in artifacts/package
dotnet test                                # all tests
dotnet test --project tests/GitEngineSharp.Core.Tests
dotnet format --verify-no-changes          # formatting and code style
dotnet run -c Release --project benchmarks/GitEngineSharp.Benchmarks -- --filter '*'
```

The packaging tests fail if a package contains anything but the managed library, or if shipped code uses `Process`, `DllImport` or another native entry point.
