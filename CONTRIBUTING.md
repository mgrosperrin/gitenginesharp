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
| Environment `nuget` | Approval required, tags `v*` only, variable `NUGET_USER` with the nuget.org profile name |
| Trusted publishing policy on nuget.org | Repository `mgrosperrin/gitenginesharp`, workflow `release.yml`, environment `nuget` |

No key is stored: nuget.org gives one that lasts an hour to this workflow only.

## Tests on real servers

The `Scheduled` workflow pushes every week to two repositories that are only used for this, on GitHub and Azure DevOps. It needs the environment `forges`, restricted to `main`, with the variables `GITHUB_TEST_URL` and `AZURE_TEST_URL` and the secrets `GITHUB_TEST_TOKEN` and `AZURE_TEST_TOKEN`. Each token must give access to its test repository only. The repository variable `FORGE_TESTS` set to `true` enables these tests.
