# Contributing to GitEngineSharp

The project rules (language, branches, pull requests, code, tests) are in [`AGENTS.md`](AGENTS.md). They apply to everyone, human or agent.

## Origin of the code

Git is under GPLv2 and GitEngineSharp under MIT. Do not submit code copied or translated from Git, or from any project whose license is not compatible with MIT. Rely on public specifications and observed behavior.

## Security

Do not report a vulnerability in a public issue. Use **Report a vulnerability** in the repository's security tab.

## Releasing

Only the maintainer releases. Pushing a tag such as `v1.0.0-alpha.1` on a commit of `main` starts the `Release` workflow. It builds and tests the packages, then waits for an approval before publishing them on nuget.org.

| Setting | Value |
|---|---|
| Tag ruleset on `v*` | Creation, update and deletion restricted, with a bypass for the maintainer only |
| Environment `nuget` | Approval by the maintainer, tags `v*` only, variable `NUGET_USER` with the nuget.org profile name |
| Trusted publishing policy on nuget.org | Repository `mgrosperrin/gitenginesharp`, workflow `release.yml`, environment `nuget`, packages `GitEngineSharp.*`, new packages allowed |

No key is stored: nuget.org gives one that lasts an hour to this workflow only.

A tag runs the workflow file of its own commit, which could have been altered if the commit is not on `main`. The tag ruleset prevents it. Before approving, check anyway that the commit of the tag is on `main`.

## Tests on real servers

The `Scheduled` workflow pushes every week to three repositories that are only used for this: two on GitHub, one of which uses SHA-256, and one on Azure DevOps. It needs the environment `forges`, restricted to `main`, with the variables `URL_GITHUB_TEST_SHA1`, `URL_GITHUB_TEST_SHA256` and `URL_AZURE_TEST` and the secrets `TOKEN_GITHUB_TEST` and `TOKEN_AZURE_TEST`. Each token must give access to the test repositories of its server only. The repository variable `FORGE_TESTS` set to `true` enables these tests.
