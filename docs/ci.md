# CI

`.github/workflows/ci.yml` runs the test suites of every component on GitHub-hosted runners: `ubuntu-latest` for Go and C#, `macos-15-intel` for Swift. The arm64 macOS runners (`macos-latest`) often never picked up a job; the job was cancelled after 15 minutes as "not acquired by a hosted runner". The Swift jobs switch to the newest release Xcode on the runner first (`.github/actions/xcode`): the image's default can be older than Swift 6.2, which swift-protobuf needs.

- **When it runs:** on every pull request, on every push to `main`, and by hand (`gh workflow run ci.yml --repo thalmesh/thalmesh --ref <branch>`).
- **What a run tests:** a pull request tests only the components its paths touch. A push to `main` and a manual run test everything.
- **Cancelling:** a newer push to a pull request cancels the pull request's older run. Each push to `main` runs to the end.

## What runs where

| Job | Runner | What it does |
|---|---|---|
| `changes` | Linux | Decides which components to test, and checks the Swift messaging pin |
| `identity-go` | Linux | `go vet` and `go test` in `identity/`, with nats-server |
| `testbed-vet` | Linux | `go vet` in `test/integration/` (the testbed compiles; the scenarios run by hand) |
| `identity-csharp` | Linux | `identity/csharp` tests |
| `agent` | Linux | `agent` tests, with nats-server |
| `hub` | Linux | `hub` tests, with nats-server |
| `identity-swift` | macOS | `swift test --filter ThalmeshIdentityTests` at the repository root (needs CryptoKit) |
| `client-swift` | macOS | `swift test --filter ThalmeshClientTests` at the repository root, with nats-server; also runs when `identity/swift` or the root `Package.swift` changes |
| `gate` | Linux | One result over all jobs; the check to require |

- **Tools.** Every tool is pinned by SHA-256 for macOS arm64, Linux x64 and Linux arm64:
  - the .NET SDK comes from `fetch-tools.sh` (in `hub/scripts` or `agent/scripts`; `fetch-tools.sh nats` fetches nats-server only);
  - the Go toolchain comes from `.github/scripts/fetch-go.sh`, with `GOTOOLCHAIN=local` so go never fetches another one. A bump of the `go` line in `identity/go.mod` or `test/integration/go.mod` needs the new version and hashes there; the script fails until then;
  - every NATS test uses a pinned nats-server: from `fetch-tools.sh` (the Go `thalmesh-id` tests too), or from `client/swift/scripts/fetch-nats-server.sh` for client-swift.
- **No silent skips.** `.github/scripts/go-test.sh` and `dotnet-test.sh` fail when a test is skipped. `dotnet-test.sh` also fails when nats-server is missing, because some hub tests pass without running anything then.
- **Path filter.** On a pull request, `.github/scripts/changed.sh` maps changed paths to jobs. The submodule, `.github`, `identity/testdata` and any path it does not know run everything. Markdown alone runs nothing.
- **Gate.** It fails when a job fails, is cancelled, or is skipped although the change needs it.

## Caches

The jobs keep downloads in GitHub's Actions cache:

| Cache | Path | Key |
|---|---|---|
| Tool archives | `.tools/dl` | the fetch script and the platform. Each archive is checked against its pinned SHA-256 again after a restore |
| NuGet packages | `.tools/nuget-packages` | the job and the `packages.lock.json` files it restores (restores run in locked mode) |

Go modules and Swift packages are not cached: an unpacked module in Go's cache is not checked again, and the Swift jobs have one small dependency.

GitHub scopes caches by ref. A pull request's run reads the caches of its merge ref, its base branch and the default branch, and saves only to its own merge ref. So only runs on `main` save caches that other pull requests restore, and a pull request, from a fork or not, can never plant one.

## Forks

Pull requests from forks run like any other: on GitHub's runners, with a read-only `GITHUB_TOKEN` and no secrets (CI uses none). Set Settings, Actions, General, "Require approval for all external contributors" before the repository goes public. A pull request can change `ci.yml` itself and GitHub runs its version, so without that setting anyone whose first pull request was approved could run any code on GitHub's runners.

## Access to the submodule

`external/thalmesh-messaging` (public) is fetched in one place, `.github/actions/messaging`, with the job's `GITHUB_TOKEN`.

The Swift packages do not read the submodule: the root `Package.swift` fetches thalmesh-messaging by URL at the submodule's commit, so an app can depend on this repository. `scripts/check-swift-messaging-pin.sh` (in the `changes` job, whenever CI runs) fails when `Package.swift`, `Package.resolved` and the submodule differ. Bump all three together, and only to a commit that is pushed to thalmesh-messaging.

## Branch protection

Require the check `gate` on `main`. GitHub's Free plan offers branch protection for public repositories only.
