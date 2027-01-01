# Release, CI and build rules

Read this before you prepare a release, or change a workflow, a changelog entry, a package or lock file,
the strong-name signing, the hang timeout or a timing test.

## Strong name

- **Strong name:** (job 161) every assembly is public-signed (`PublicSign`) with the committed `Context.snk`, which
  holds the public key only; no private key exists anywhere, so no real signing happens. Its purpose is that
  `InternalsVisibleTo` names friends by name and `PublicKey`, so an assembly that only copies a friend's name gets no
  access to internals. It is not a security boundary: the key is public, anyone can public-sign with it, and .NET does
  not verify strong-name signatures. `Context.Desktop` suppresses CS8002 (Photino has no strong name); no other project does.

## Package lock files

- **Package lock files:** every project commits its `packages.lock.json` (`RestorePackagesWithLockFile` in
  `Directory.Build.props`; direct and transitive packages with their `contentHash`; each published project lists
  the RIDs `release.yml` publishes it for as `RuntimeIdentifiers`, so the lock files hold those runtime sections
  too: `Context.Desktop` `osx-arm64;osx-x64;win-x64`, `Context` (job 838) `linux-x64;linux-arm64;linux-musl-x64;
  linux-musl-arm64`, and `Context.Core`, which both reference, all seven). `Context.csproj` sets its RIDs only for a
  restore or a RID-specific build (`'$(MSBuildIsRestoring)' == 'true' Or '$(RuntimeIdentifier)' != ''`): with them
  set, .NET 10 would pack RID-specific tool packages and leave the implementation out of `Context.<version>.nupkg`.
  `Context` and `Context.Core` set `EnableSingleFileAnalyzer` to `false`: the Linux single-file publish would
  otherwise add the SDK's ILLink package to the restore, which the lock files don't hold. On GitHub Actions (`CI=true`) every restore runs locked
  (`RestoreLockedMode`), so a lock file that doesn't match fails CI and the release; locally restores update them.
  A package change has to commit the updated lock files (run `dotnet restore`). `PackageLockTests.cs` checks them.
- **Package source (job 1125):** `nuget.config` has two sources, nuget.org and `github` (GitHub Packages), and its
  `packageSourceMapping` lets `Verdict.DecisionUi` come only from `github` and every other package only from nuget.org.
  GitHub Packages needs a token for reading too. It comes from the environment variable
  `NuGetPackageSourceCredentials_github` (`Username=<name>;Password=<token>`) and is in no file: on a developer's machine
  a `read:packages` token (README, Building Context), in the workflows a token that can only read, in the `env:` of the
  restore steps only (decision record 750). In `ci.yml` that is `github.token` with `packages: read`. In `release.yml`
  `github.token` can write (`contents: write`, for the release), so its three restore steps use the repository secret
  `VERDICT_PACKAGES_READ_TOKEN` instead; when it is missing or empty, the step stops with a message that names it.
  A command that runs the repository's code after the restore uses `--no-restore` or `--no-build`.
  Setup by hand:
  - **For `ci.yml`:** in the package's settings, `Manage Actions access`, give the Context repository the role Read.
  - **For `release.yml`:** create a classic personal access token with only the `read:packages` scope, on an account that
    can read the package, and store it as the repository secret `VERDICT_PACKAGES_READ_TOKEN` (the Context repository's
    Settings, Secrets and variables, Actions). When the token expires, every release fails in `Restore`: create a new
    one before that and overwrite the secret.
- **Security pin (job 591):** NuGetAudit stays on at its default level and no advisory is suppressed
  (`PackageLockTests` fails on any `NuGetAudit*` setting or `NU1903` in a warning list). `Context.Desktop.Tests`
  pins `Microsoft.Extensions.Validation` 10.0.16 directly (GHSA-rqwp-67g9-2w53: bunit 2.13.3 brings 10.0.13);
  drop the pin once bunit asks for 10.0.16 or later. `PackageLockTests` fails on any lock file below 10.0.16.
- **Two target frameworks (job 583):** `Context.Desktop` targets `net10.0` (macOS, and every test) and
  `net10.0-windows10.0.19041.0` (Windows, `EnableWindowsTargeting` so Linux CI restores it). Only the Windows target
  references `Microsoft.WindowsAppSDK.InteractiveExperiences` (a `PackageReference` with a `$(TargetFramework)`
  condition), so its lock file has a `net10.0-windows10.0.19041` section (the key drops the trailing `.0`) with its
  own RID sections. `PackageLockTests` reads each reference's condition and checks the direct entries per framework,
  and checks that the lock file holds both frameworks. `release.yml` publishes macOS with `-f net10.0` and Windows
  with `-f net10.0-windows10.0.19041.0`; the Windows build is unpackaged (`WindowsPackageType` `None`) and carries
  the App SDK runtime itself (`WindowsAppSDKSelfContained`, no bootstrapper, nothing to install). That property is
  set only when the build runs on Windows (`$([MSBuild]::IsOSPlatform('Windows'))`): its deployment step runs
  Windows tools such as `mt.exe`, which fail with `Exec format error` on the Linux CI. Off Windows both target
  frameworks still compile (title bar code included) without that step; the shipped self-contained app comes only
  from `release.yml`'s Windows job. `DesktopDependencyTests` pins the condition and the App SDK versions; before you
  change a version, follow the Windows App SDK update checklist below. Measured on job
  583 (self-contained `win-x64` publish folder): 97,869,085 bytes in 271 files for `net10.0` before, 139,638,051
  bytes in 294 files for the Windows target after (+41.8 MB, of which `Microsoft.Windows.SDK.NET.dll` is 24.9 MB;
  new: `Microsoft.UI*.dll`, `Microsoft.UI.Windowing*.dll`, `Microsoft.InteractiveExperiences.Projection.dll`,
  `CoreMessagingXP.dll`, `dcompi.dll`, `WinRT.Runtime.dll` and others).

### Windows App SDK update checklist

`src/Context.Desktop/Directory.Build.targets` replaces a target of the Windows App SDK. The target comes from the
package `Microsoft.WindowsAppSDK.Base`, which `Microsoft.WindowsAppSDK.InteractiveExperiences` brings in. When a new
version renames or changes that target, the Linux build can break, or a broken Windows app can ship. So do these steps,
in this order, on every update of either package:

1. **Compare the replaced target.** Compare the target `WindowsAppSDKFrameworkPackageDependentWithoutPackages` in
   `Directory.Build.targets` with the one in the new Base package's
   `buildTransitive/Microsoft.WindowsAppSDK.Base.targets`. To find that file, run `dotnet restore`, then
   `dotnet nuget locals global-packages -l`; the package is in `microsoft.windowsappsdk.base/<new version>/` below the
   folder it prints, and the new version is in `src/Context.Desktop/packages.lock.json`.
   - Name, condition and error text must be the same. Ours only adds the Windows condition
     (`$([MSBuild]::IsOSPlatform('Windows'))`) in front; carry over any other difference.
   - Check that the package's file still imports `Microsoft.WindowsAppSDK.SelfContained.targets` (the step that runs
     `mt.exe`) only when `WindowsAppSDKSelfContained` is `true`.
2. **Build on Linux without warnings.** Run `dotnet build --no-incremental -warnaserror` on Linux, or let the `build`
   job of `ci.yml` do it on the pull request (its `Build` step; the `Test` step fails until step 4).
3. **Make a self-contained build on Windows, before the merge** (`release.yml` builds Windows only after it). The
   command restores packages, so it needs the `read:packages` token (README, Building Context):

   ```sh
   dotnet publish src/Context.Desktop -c Release --self-contained -f net10.0-windows10.0.19041.0 -r win-x64
   ```

4. **Last, update the versions in `DesktopDependencyTests`** (`AppSdkVersion` and `AppSdkBaseVersion`). Its version test
   fails until then.

## Hang timeout

- **Watcher tests (job 570):** on macOS fseventsd can hand a write to a `FileSystemWatcher` 20 to 50 s late, or
  drop it, on a busy machine. So `DataWatcher`, `OpenRequestWatcher` and `ScreenshotFolderWatcher` take their events
  from an internal `IFolderWatch` made by their `Watches` factory (`FolderWatch.cs`; default `FolderWatch.Real`, one
  `FileSystemWatcher` with the same folder, subfolder and filter settings as before). Their tests set `Watches` to
  `FakeFolderWatches.Create` and raise the events of the files they wrote on the test's thread
  (`FakeFolderWatch.RaiseCreated`/`Changed`/`Deleted`/`Renamed`/`Error`); no test waits on the OS. Real-watcher event
  tests were dropped (not reliable under load); each class checks that `Watches` defaults to `FolderWatch.Real` and
  which folder spec it asks for. A negative check waits for `DataWatcher.Quiet`. The burst test retries a try in
  which raising the events took longer than the debounce, at most `ScaledTiming.Runs` times.
  Job 978: the `OpenRequestWatcher` tests set `ProbeInterval = Timeout.InfiniteTimeSpan` and call `ProbeTick()`
  themselves, so no test waits for the live probe's timer; they raise the probe's event like any other.
  `FakeFolderWatches.ThrowOnStart` (copied into each `FakeFolderWatch` it makes) makes a watch's `Start()` throw, and
  `DataWatcher.Refreshes` replaces the refresh with one that throws or never completes (waits on `Fired`).
  `FolderWatchTests` drives `FolderWatch`'s internal start-step constructor and starts no watcher that waits for events.
  `WatcherTestSourceTests` keeps `Task.Delay`, `Thread.Sleep` and `DateTime.Now`/`UtcNow` out of these four files
  (`FolderWatchTests.cs` too).
- **Hang timeout (job 491):** both test `.csproj` files set `VSTestBlameHang` `true`, `VSTestBlameHangTimeout` `60s`
  and `VSTestBlameHangDumpType` `none`, so plain `dotnet test` (locally and in CI, `ci.yml` unchanged) aborts a run
  in which a test runs 60 s and prints that test's name; no dump is written. Desktop tests and fakes never block a
  thread without a bound: no `.Wait()`/`.WaitOne()` without a timeout, no one-argument `SpinWait.SpinUntil(`, no
  `.GetAwaiter().GetResult()` without `.WaitAsync(` in its statement (`BoundedWait.Result(task, bound, what)`), no
  `await` while a `Monitor` is held (`GateHold.Take(gate)` holds it on its own thread); a bound that runs out throws
  a message naming what it waited for. Recorded JS calls are read on the renderer's dispatcher
  (`DesktopFixture.JsCalls(identifier?)`, `EditorJs.Calls`), never by enumerating `JSInterop.Invocations` from the
  test thread. Every event a test fires on an element it found goes through `StaleClick` (`ClickAsync`/`InputAsync`/...,
  `FireAsync(cut, finder, fire)`, or the blocking `Fire(finder, fire)` instead of bUnit's synchronous `Click()`), which
  finds the element again when a render dropped its handler; finding and firing inside `cut.InvokeAsync` needs none.
  Element reference ids are read from the component's field (`ElementRefs.Id<TComponent, TRoot>(cut, path)`), never
  from the markup's `blazor:elementReference`. `UnboundedWaitSourceTests` checks the waits, the events and the csproj
  properties.

## Tests under load

- **Tests under load (job 539):** the linear-time checks on hostile input in `PersonParserTests`, `TagParserTests`
  and `NoteLinkParserTests` use `ScaledTiming.AssertWithin(bound, limit, text, work)` (Context.Tests): up to 5
  tries, each after a plain reference loop over the same text; it passes on the first try within
  `ScaledTiming.HostileBound` (2 s, the old bound) or, when longer, `ScaledTiming.HostileLimit` (25) times the fastest
  reference, so one stall fails nothing.
  Every Jint engine of the editor-bundle tests comes from `BundleEngine.Create()`: a runaway script stops at
  `BundleEngine.MaxStatements` (10,000,000 statements per call) instead of a clock, and a regex match at 45 s, below
  the hang timeout; `BundleEngineTests` checks the count and that no other test file makes its own `Engine`.

## CI

- **CI:** `.github/workflows/ci.yml` (GitHub Actions, `ubuntu-latest`) runs on every push to `develop` and `main`
  and on every pull request (also after an edit of its title or text, `types` `edited`, since a release's version is in
  the title): `dotnet restore --force` (the one step with the package credential, see Package source),
  `dotnet build --no-restore -warnaserror`, `dotnet test --no-build`,
  at the repo root. `--force` (job 535) re-checks the lock files even when an `obj/` is left over; `CiWorkflowTests`
  fails on any `dotnet restore` line in `ci.yml` or `release.yml` without it.
  Read-only token, no secrets, actions pinned to commit SHAs; `CiWorkflowTests.cs` checks the file as text.
  It has three jobs. `changes` (job 529, 2 min, full-history checkout) runs `.github/scripts/ci_changes.py`, a copy of the
  factory's script; `build` (`needs: changes`) runs only when it outputs `tests=true`. It outputs `tests=false` only
  when every changed file is `backlog.md`, under `backlog/`, or the root `CLAUDE.md` changed only inside `## Lessons`
  (a push compares `before..GITHUB_SHA`, a pull request from the merge base); any doubt runs the tests, and a skipped
  `build` still leaves the run green. No `paths` filter, so every pushed commit gets a run. `CiChangesScriptTests.cs`
  runs the script in temp git repos. `changelog` (job 1060, 2 min) runs `.github/scripts/changelog.py check`, only for
  pull requests from this repository's `develop` into `main` (see Changelog). The title reaches it only as the
  environment variable `PR_TITLE`. `main` has no required checks, so a red `changelog` job shows on the pull request
  but GitHub does not block the merge.

## Changelog

- **Entries:** (job 1060) every job adds one file `changelog/<job number>-<slug>.md` (digits, `-`, then `a-z`, `0-9` and
  `-`): one or two plain sentences on what changed for the user, at most 300 characters, UTF-8, no heading or bullet, no
  private data. An entry file over 4 KB or a `CHANGELOG.md` over 1 MB is refused. A job without a visible change writes `Small improvements behind the scenes.` One file per job means
  open pull requests never conflict; no job edits `CHANGELOG.md`.
- **Collect:** before the release pull request, run this at the repo root on a branch off `develop`, commit the result
  and merge it into `develop` by pull request:

  ```
  python3 .github/scripts/changelog.py collect X.Y.Z
  ```

  It moves every waiting entry into the `## X.Y.Z` section of `CHANGELOG.md` (one `- ` line each, in job number order,
  equal lines once) and deletes the entry files. The first run creates the file; sections are ordered by number, newest
  on top, and all other text stays as it is. It checks everything first: a bad version, file name or entry exits 1,
  names the file and changes nothing. Run it again when more jobs merged: their entries go to the end of the section.
- **Check:** the `changelog` job in `ci.yml` fails a release pull request unless its title is exactly `release vX.Y.Z`
  and that section has at least one entry; the message names the command to run. Entries still waiting in `changelog/`
  give only a warning with their count.
- **The version changed before the release:** the entries are already collected, so `collect` with the new version finds
  nothing and exits 1. Rename the `## X.Y.Z` heading of the unreleased version in `CHANGELOG.md` by hand first, then
  collect any entries that wait, commit, and change the pull request's title; the edit runs the check again.
- **In the app:** (job 1062) the desktop build embeds `CHANGELOG.md` and shows a new version's section as a note at its
  first start, so collect before the release: a version without a section shows nothing (see
  [changelog-notes.md](changelog-notes.md)).
- The release workflow itself does not read or commit any of this. `ChangelogScriptTests.cs` runs the script in temp
  folders.

## Release

- **Release:** `.github/workflows/release.yml` (next to `ci.yml` there is no third workflow; `contents: write`; secrets only in the macOS signing step, see Signing, and the three restore steps, see Package source)
  has two triggers: a push to `develop` and a merged `develop` -> `main` pull request titled exactly
  `release vX.Y.Z`. A pushed tag starts no release; proper releases come only from a merged release PR on main (any
  other event reaching the Version step is refused). Four jobs: `release` (`ubuntu-latest`), then `desktop-macos`
  (`macos-latest`) and `desktop-windows` (`windows-latest`, `shell: bash`), which both `needs: release`, then
  `publish` (`ubuntu-latest`, `needs` all three). Each job has a `timeout-minutes` (`release` 30, `desktop-macos` 60,
  `desktop-windows` 45, `publish` 15). The workflow-level `concurrency` group `release` (`cancel-in-progress: false`)
  covers both triggers, so two runs never create, upload, publish or prune at once; GitHub keeps only one pending run
  per group, so a newer push cancels an older pending run (for example a queued release-PR run): re-run the cancelled
  run. The Version step and the three `Check version` steps refuse a version, tag or target that holds a line feed or
  carriage return before anything is written to `$GITHUB_ENV`/`$GITHUB_OUTPUT`. The root `nuget.config` has
  `<clear />` and maps every package to one of its two sources (Package source, above). Steps of `release`: check out,
  set up .NET, Version, `Restore` (`dotnet restore --force`), `dotnet test -c Release --no-restore`,
  `dotnet pack src/Context -c Release -p:Version="$VERSION"`, smoke check, `Publish Linux tools`, `Smoke check the
  Linux tool` (job 838, see What ships), `Write checksums` (job 935, see What ships), create the GitHub release (notes
  start with the output of `.github/scripts/release-notes.sh <macos>`, written to `$RUNNER_TEMP/release-notes.md`: how to
  open the desktop builds), created with `--draft`. Before the create, stale-draft deletion: the step lists the drafts
  of this exact tag (`gh api "repos/$GITHUB_REPOSITORY/releases" --paginate`, jq `select(.draft == true and .tag_name
  == env.TAG)`), checks every id is all digits, deletes each (`gh api -X DELETE`, printing `Deleted stale draft <id> of
  <tag>`) and fails before the create when the list, a check or a delete fails; drafts of other tags stay.
  - **Draft, then publish:** The release is a draft until `publish` runs: `release` creates it, the desktop jobs upload
    into the draft, and `publish` (no `if:`, so it is skipped when a needed job fails) makes it public. Its steps: check
    out, the version re-check, `Publish GitHub release`, `Prune old prereleases`. The publish step reads the release
    once (`sh .github/scripts/gh-retry.sh release view "$TAG" --json isDraft,targetCommitish,assets`, counting only assets whose `state` is
    `uploaded`) and fails, publishing nothing, unless it is
    a draft whose `targetCommitish` is the release's commit and that holds `Context.<version>.nupkg`, the four Linux archives, `context-<version>-SHA256SUMS`, both macOS zips,
    the Windows `Setup.exe`, this version's full `.nupkg` and `releases.<channel>.json`, and the macOS package and feed
    of both architectures (jobs 1066 and 1099). Then the tag check: `git ls-remote` of
    `refs/tags/$TAG` (the token only through `gh auth git-credential` as the credential helper, never in argv); when the
    tag exists and its commit (the peeled `^{}` one when present) is not the draft's, it prints
    `Tag <tag> points at <sha>, not at <target>; nothing is published` and fails. A tag pushed between that check and
    the publish is not caught. Only then it runs `gh release edit "$TAG" --draft=false` (plus `--prerelease` for a
    prerelease version). A failed desktop job leaves an unpublished draft that neither users nor the updater see (re-run
    the failed job; `publish` then runs). This is what makes immutable releases work: GitHub refuses uploads into a
    published immutable release, so every asset is uploaded first. A draft has no git tag until it is published (develop
    and release-PR runs); GitHub then creates the tag on the draft's commit. Re-running the whole workflow works: the
    release job deletes this tag's stale draft first.
  - **Retries (job 521):** both Upload steps and the publish step's read run `gh` through
    `.github/scripts/gh-retry.sh` (POSIX `sh`; up to 3 tries, `GH_RETRY_WAIT` seconds between them, default 20, all
    digits or refused with exit 2; each failed try prints `gh <subcommand> failed (try <n> of 3); retrying`, the last
    `gh <subcommand> failed after 3 tries`, exit 1; stdout is only the successful try's). The create, stale-draft
    delete, edit, list and download calls are not retried. Why: in Release run 46264808539 (29 November) the
    `desktop-windows` Upload of `v0.2.1-develop.225` ended with `release not found` although the draft existed (the
    macOS zips had gone into it 23 s earlier); gh looks a draft up by REST (always 404 for a draft) and GraphQL at
    once and, when both fail, shows only the 404, so a transient GraphQL failure was masked as "not found" and the
    single, unretried upload failed the run. The leftover draft: re-run the failed jobs of run 46264808539, which
    uploads the Windows files (`--clobber`) and then publishes `v0.2.1-develop.225`; if a newer develop prerelease
    has been published by then, delete that draft by hand in the GitHub UI instead. Nothing deletes it automatically.
  - **Versions:** a `develop` push makes a prerelease `X.Y.(Z+1)-develop.<run number>`, one patch above the highest
    release tag (`.github/scripts/develop-version.sh`; `0.0.1-develop.<n>` while there is no tag). A push whose changes
    are all in the root `backlog.md` and/or `backlog/**` (the user stories) is skipped (`paths-ignore`) and makes no
    prerelease. A release PR takes its version from
    the title (`.github/scripts/release-pr-version.sh`: a plain `X.Y.Z`, no prerelease label, tag not there yet); the release and its tag are
    made on the merge commit, and closed-unmerged PRs, PRs from other branches and fork PRs never reach a step. A pushed
    tag starts no release. The version is checked against SemVer
    in the Version step and again by the `ValidateVersion` target in `Context.csproj` (`<Version>0.1.0</Version>` there
    is only the local default).
  - **What ships:** on every release, four things. (1) The command-line tool as the .NET tool package
    `Context.<version>.nupkg` (`PackAsTool`, command `context`, written to the ignored `nupkg/` folder). The smoke
    check installs it from a throwaway nuget.config that knows only the local folder, requires
    `context --version` to print `Context <version>`, and runs `context tags` on a fresh data folder so a missing
    SQLite native library fails the release. Nothing goes to nuget.org. (2, job 838) The command-line tool for Linux
    containers: `context-<version>-linux-x64.tar.gz`, `-linux-arm64`, `-linux-musl-x64` and `-linux-musl-arm64`
    (`.tar.gz`), each holding only `context`, a self-contained, single-file, untrimmed binary (`dotnet publish
    src/Context ... --self-contained -r <rid> -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
    -p:PublishTrimmed=false`, the published `Context` renamed to `context`). `Smoke check the Linux tool` fails unless
    each archive lists exactly `context`, then runs the linux-x64 one on the runner: `context --version` must print
    `Context <version>`, and on a fresh `CONTEXT_HOME` (`mktemp -d` under `$RUNNER_TEMP`) `new Smoke`, `notes` (must
    list `Smoke`) and `tags` must exit 0 and leave `context.db`, so a missing e_sqlite3 library fails the release. The
    other three are only built. `Write checksums` (job 935) then writes `context-<version>-SHA256SUMS` with
    `sha256sum` in plain shell: five lines, the four Linux archives and `Context.<version>.nupkg`, each a lowercase
    SHA-256 and a plain asset name with no folder (`sha256sum -c` format), uploaded with them in `gh release create`;
    a missing file fails the step. The macOS and Windows assets are not in it. A user checks a download with
    `sha256sum -c --ignore-missing context-<version>-SHA256SUMS` in the folder it sits in; it proves the download is
    intact, not who made it. Running them in a container: [cli.md](cli.md). (3) The desktop app for macOS:
    `Context-<version>-osx-arm64.zip` and `Context-<version>-osx-x64.zip`, each a `Context.app` built by
    `.github/scripts/macos-app.sh <publish-dir> <version> <out-dir>` (see Bundle layout; it neither signs nor
    zips), then either ad-hoc signed (`codesign -s -`) and zipped with
    `ditto`, or signed with a Developer ID and notarized (see Signing); the asset names are the same either way. For
    each `<rid>` of `osx-arm64` and `osx-x64` there is also the updater's package and feed (see macOS updates): in a
    develop prerelease `Context-<rid>-<version>-develop-<rid>-full.nupkg` and `releases.develop-<rid>.json`, in a proper
    release `Context-stable-<rid>-<version>-stable-<rid>-full.nupkg` and `releases.stable-<rid>.json`. (4) The desktop app for Windows, packed by `vpk` (`--packId ContextDesktop`, `--mainExe
    Context.Desktop.exe`): `Setup.exe`, the portable zip, this version's full `.nupkg`, a delta `.nupkg` when an
    earlier published release of the channel came down, and the feed
    files (`releases.<channel>.json`, `assets.<channel>.json`, `RELEASES*`); never a package of an older version.
    The delta base is published-only: `Pack` lists `gh release list --exclude-drafts --limit 10` (plus
    `--exclude-pre-releases` for a proper release), skips lines that are not `v`+SemVer and the run's own tag, and
    runs `gh release download <tag> --pattern "releases.<channel>.json" --pattern "ContextDesktop-*-full.nupkg"
    --dir Releases` per tag until one exits 0 with both kinds of file (else `Releases/` is emptied and the next tag
    tried). With none it warns `No earlier release downloaded; packing without a delta` and still packs; `vpk pack`
    runs without `GH_TOKEN`; no `--token` appears anywhere in the workflow.
    The desktop jobs get version, tag and commit from the `release` job's outputs (job-level `env:` `VERSION`,
    `TAG`; checkout `ref`), re-check the version against SemVer before any `dotnet` call, and upload with
    `sh .github/scripts/gh-retry.sh release upload "$TAG" ... --clobber`, so re-running a failed desktop job works.
  - **Channels and updater:** on Windows there are two channels. A prerelease version is packed with `--channel develop`, a proper
    release with vpk's default channel (`win`). A copy installed by `Setup.exe` updates itself at start-up
    (`StartupUpdate`, see the desktop layout) from the channel it was installed from; the portable copy
    never updates. On macOS develop and release copies update, each from its own channel (see macOS updates).
    **Windows lookup (job 1121, story #851):** a proper release on Windows reads its feed (`releases.win.json`) and
    package from the address of the latest proper release, as on macOS (see *Where a copy looks* below), so it finds a
    newer release however many develop builds came out since. A develop copy asks GitHub for the list of releases.
    **One-time manual install:** a Windows release made before job 1121 still has the old lookup, which reads only the
    10 newest releases, so it can miss the next release once ten newer develop builds exist. Then install `Setup.exe`
    of that release once by hand; later updates come on their own. **Trust model:** the macOS app can be signed
    and notarized, the Windows build is unsigned, and the updater checks no signature (no signature check in the
    updater; Windows signing is a later backlog item). An update is trusted only as an HTTPS download from this
    repository's GitHub releases, which only the release workflow writes, so whoever can write a release here
    can run code on every installed copy, on Windows and on macOS (since job 1066 a develop copy on a Mac updates itself
    too, since job 1099 a release copy as well). The repository URL is fixed in every installed copy: never rename, transfer or
    delete the repository or the account while installed copies exist (whoever registers the old name afterwards
    controls their update feed); ship a build with the new URL first. No token is embedded in the app; while the repository is private the
    unauthenticated updater finds nothing and stays silent apart from the Settings *Version* section and `.logs/update.log` (job 396). The installer cannot run in `dotnet test`: after a change
    to the desktop jobs, the next develop run is the real check.
  - **When the updater runs (Windows and macOS, job 1066):** Velopack's updater waits only 60 seconds for the app to
    end. After that it does not give up: it replaces the app that is still open, and on Windows it first ends every
    program that runs from the install folder and doesn't start Context again (Context closed by itself about a minute
    after an update was downloaded, and the next start said that it closed unexpectedly). So Context never starts it
    while it is open, however long that is. It starts it as the last step when it closes, after the session is marked as
    closed normally; on macOS from the system's quit notification (closing the window, Quit, logging out), because the
    app's own code gets no turn after that. A quit that hangs on macOS is ended after 20 seconds, before the updater
    stops waiting; on Windows everything is saved and closed by then, and the updater itself ends a hanging Context.
    When Context was killed, crashed, ended with the Windows session, or closed before the download was complete, the
    next start puts the downloaded build in place and reopens Context once. While another copy of the same app is open
    for the same user (another user's copy isn't seen), nothing is put in place: the copy that closes last does it, or
    the next start (`StartupUpdate.Closing`, `MacAppQuit`, `RunningCopies`). Copies from before this change still start
    the updater right after the download, so their last update to a newer build can still end or replace an open
    Context.
  - **Bundle layout (macOS, job 1133):** `macos-app.sh` writes `Contents/Info.plist` and `Contents/Resources/Context.icns`,
    and puts every published file in `Contents/MacOS/`, but `wwwroot`: that goes to `Contents/Resources/wwwroot`, and
    `Contents/MacOS/wwwroot` is the relative link `../Resources/wwwroot`, so the app still finds its pages next to the
    executable. The reason: `codesign` takes a folder below `Contents/MacOS` with a dot anywhere in its name for a nested
    bundle and refuses the whole app (`bundle format unrecognized, invalid, or unsuitable`), and `wwwroot/_content`
    has a folder per package, such as `Verdict.DecisionUi`. Below `Contents/Resources` such names are allowed. The script
    exits 1 and creates nothing when the publish folder has no `Context.Desktop`, `Assets/Context.icns` or
    `wwwroot/index.html`, or has a folder with a dot in its name outside `wwwroot` (it prints the path; dots in file
    names are fine). `MacBundleLayoutTests` bundles the app's real published names in `dotnet test`, and on a Mac also
    signs the result with the real `codesign`.
  - **macOS updates (job 1066, story #800; releases: job 1099, story #802):** a `Context.app` from a zip updates
    itself by the Windows rules: it looks for a newer build at start-up, downloads it in the background and puts it in
    place after the app closes, with no dialog and no forced restart. A develop copy follows only develop builds, a
    release copy only proper releases. Changing between develop and release builds takes a manual download.
    **Moving to it:** a copy that holds no updater needs one last manual download; put it in the Applications folder.
    Only two kinds of copy hold none: a release copy from before job 1099, and a develop copy from before develop builds
    updated themselves (#800). Every later copy keeps updating. A copy that macOS runs from a read-only place, or whose file permissions
    don't let the user write it and its folder, is not checked for updates (`MacAppBundle.CanReplace`), so it never asks
    for administrator rights; Settings then says to move it. That check reads file permissions only: whether macOS's App
    Management protection stops an update of an app in `/Applications` has not been tried.
    **Permissions:** macOS may ask again for permissions after an update (the Keychain, screen recording and changing
    other apps), because the builds are ad-hoc signed and each one looks like a new app to macOS.
    **How it is made:** `.github/scripts/macos-update-pack.sh` (`parts`, `add`, `pack`) with the same exact `vpk` version as Windows, installed by `Install vpk for macOS`.
    `Get the updater files` packs an unsigned bundle once, only to keep the updater's own files (`UpdateMac`,
    `sq.version` and its link); both bundle steps `add` them before signing, so the signature covers them. After
    either bundle step `Pack the updates` packs the signed bundle, with no delta and no `.pkg` installer: a develop
    build with package id `Context-<rid>` and channel `develop-<rid>`, a proper release with package id
    `Context-stable-<rid>` and channel `stable-<rid>`. The own id and channel per architecture keep an Apple silicon
    copy from ever taking an Intel build. The two ids differ because on macOS Velopack keeps downloaded packages in
    `~/Library/Caches/velopack/<package id>/packages` and at start-up installs the highest version there without looking
    at the channel: with one id, a release copy would install a develop build that a develop copy on the same Mac had
    downloaded. vpk runs only in steps with no secret and no token; a failed step uploads
    nothing. `vpk` still runs on the same runner before the signing step and could change the scripts or files that step
    uses, so it is trusted there like the Velopack package itself (look at this before signing is turned on, #164).
    Velopack's portable zip is not uploaded.
    **Where a copy looks (macOS and Windows):** a develop copy asks GitHub for the list of releases (`GithubSource`). A
    release copy reads its feed and package from
    `https://github.com/nothisisnotdaniel/context/releases/latest/download/` (`SimpleWebSource`), which GitHub points at
    the latest proper release. It doesn't use `GithubSource`, because that reads only the 10 newest releases and drops
    the prereleases afterwards: once 10 newer develop prereleases exist, it finds no release. The request also carries
    the architecture, the system, the package id and the version of the copy, and goes only to GitHub. When a release
    is published between the check and the download, the download fails, is logged, and the next start tries again.
    **Known limits:** the package drops the signatures that `codesign` keeps in extended attributes (the managed DLLs),
    so an updated copy starts but fails `codesign --verify --deep --strict`; look at this before signed builds go out
    (#164). What goes wrong after Context has closed is only in `~/Library/Logs/velopack_<package id>.log`; everything
    before that is in `.logs/update.log`.
    **Testing with a local folder:** build with `-p:ContextTestUpdateFeed=<folder>` (off by default, never set by a
    workflow) and the app reads its feed and packages from that folder instead of GitHub. MSBuild also reads an
    environment variable of that name as the property, so don't set one on a build machine; the built app takes no
    environment variable, argument or setting for its feed. Bundle and pack it with the scripts above.
  - **Signing (macOS only):** the switch is the repository variable `MACOS_SIGNING` (empty, `off` or `on`, exact
    case). `vars.` appears only as `vars.MACOS_SIGNING` in the job-level `env:` of `release` and `desktop-macos`;
    scripts and step `if:`s read `env.MACOS_SIGNING`. Each job reads the variable when it starts, so change it only
    between runs (else the notes can name the other kind of build). The macOS `Check version` step fails on any other value, and
    `release-notes.sh` refuses it too. The README section `Installing the desktop app` repeats the unsigned steps of
    `.github/scripts/release-notes.sh`, so both change together (also when the switch is set to `on`).
    Not `on` (the default): the step `Bundle, ad-hoc sign and zip`
    (`if: env.MACOS_SIGNING != 'on'`) runs as before and no signing secret is read. `on`: the step
    `Bundle, sign, notarize and zip` (`if: env.MACOS_SIGNING == 'on'`) runs instead; it is the only place a signing
    secret appears (its `env:`, no `GH_TOKEN`): `MACOS_CERTIFICATE_P12` (base64 of the Developer ID Application `.p12`),
    `MACOS_CERTIFICATE_PASSWORD`, `NOTARY_KEY_P8` (the text of the App Store Connect API key file), `NOTARY_KEY_ID`,
    `NOTARY_ISSUER_ID`. The step checks that all five are set (one stderr line with the name, never a value), then
    under `umask 077` (put back before the first bundle is built, so the shipped app keeps the ad-hoc build's file
    modes) makes a folder in `$RUNNER_TEMP` with the decoded `.p12`, the `.p8` and a new keychain with a
    random password (`security create-keychain`, `import -P` with the password in argv on the single-use runner,
    `set-key-partition-list`, `list-keychains -s`), requires exactly one `Developer ID Application:` identity and
    passes its SHA-1 hash on; a `trap` deletes the keychain and the folder on every exit. Per architecture:
    `macos-app.sh`, `macos-update-pack.sh add`, then
    `.github/scripts/macos-sign.sh <Context.app> <identity> <entitlements>` (every regular file under `Contents/MacOS`
    except the main executable, then the main executable, then the bundle, whose signature also covers
    `Contents/Resources` with the `wwwroot` files (the link to them is not followed); each `codesign
    --force --timestamp --options runtime --entitlements <file> -s <identity>`; never `--deep` for signing, identity
    `-` refused; then `codesign --verify --deep --strict`; exit 2 sign, 3 verify) with
    `.github/scripts/macos-entitlements.plist` (one key, `com.apple.security.cs.allow-jit`), then
    `.github/scripts/macos-notarize.sh <Context.app> <zip> <key.p8> <key-id> <issuer-id>` (`ditto` zip, `xcrun
    notarytool submit --wait` whose reported status must be `Accepted`, `xcrun stapler staple` and `validate`, `spctl
    --assess --type execute`, then the final zip again from the stapled app, moved into place last; exit 2 notarize,
    3 staple, 4 assess, 5 final zip). It fails closed: a failure prints `macOS signing failed: <stage>
    (<architecture>); nothing is uploaded` (stages `import`, `bundle`, `sign`, `verify`, `notarize`, `staple`,
    `assess`), leaves no file at that architecture's asset name, starts no later architecture, skips `Upload` and
    never falls back to ad-hoc, so the release stays an unpublished draft. The signing secrets are reachable by
    every `develop` push, as the release token is; setting the variable back to `off` (repository admins only)
    quietly ships ad-hoc builds again. Real signing, notarization and the first start under the hardened runtime
    cannot run in `dotnet test`: the first develop run with the switch `on` is the real check.
    **Environment (job 885):** `desktop-macos` runs with `environment: macos-signing`, so the five secrets live in
    that GitHub environment, not at repository level, where every workflow can read them. Setup (repository admin,
    once): Settings, Environments, New environment `macos-signing`, with no required reviewer and no
    deployment-branch rule (a release-PR run's ref is `refs/pull/<n>/merge`, which a branch rule would refuse). Add
    the five secrets there under the same names, then delete the repository-level copies, because a repository
    secret stays readable by every workflow while it exists. The environment keeps the secrets from workflows that
    do not name it; a branch push can still name it, as it could already read repository secrets. Until they are
    deleted the job falls back to the repository secrets of the same names, so the workflow works before, during and
    after the move; a job that names an environment that does not exist yet makes GitHub create it with no rules.
    `MACOS_SIGNING` stays a repository variable, never an environment variable, so `release` and `desktop-macos`
    read the same value.
    **Tool paths:** the signed path calls its tools by absolute path, never by name from `PATH`, so an earlier
    step cannot shadow them: `SECURITY` (default `/usr/bin/security`) in the signing step, `CODESIGN`
    (`/usr/bin/codesign`) in `macos-sign.sh`, and `DITTO` (`/usr/bin/ditto`), `XCRUN` (`/usr/bin/xcrun`) and
    `SPCTL` (`/usr/sbin/spctl`, where macOS keeps it) in `macos-notarize.sh`. Each is `${X:-<path>}`, so it
    defaults when unset or empty; the tests set all five to their stubs (and put shadowing tools first on `PATH`
    to show they are not used). The ad-hoc step still calls `codesign` and `ditto` by name.
  - **Pruning:** after a proper release `vX.Y.Z` is published the `Prune old prereleases` step (`continue-on-error`;
    it runs in `publish`, after the publish step) deletes the
    `-develop` prereleases with core <= X.Y.Z and their tags (`.github/scripts/old-prereleases.sh`); proper releases
    and higher prereleases stay. With immutable releases on, GitHub may refuse the delete; the step then only warns.
  - **Rules:** actions pinned to commit SHAs (the same two as `ci.yml`, tag in the trailing comment); no `${{ }}`
    inside a `run:` script: PR fields, refs and the token reach the shell only through `env:` and the runner's own
    variables. `github.token` is the only credential of every other step than the signing step and the restore steps (the create, publish and prune steps, the Windows `Pack` and the two uploads as `GH_TOKEN`); the restore steps get only `VERDICT_PACKAGES_READ_TOKEN`, as `NuGetPackageSourceCredentials_github` (job 1125). The new scripts (also `.github/scripts/gh-retry.sh`) are POSIX `sh` in the style of `macos-app.sh` (`set -eu`, usage refusal before anything is created, arguments never evaluated, no `set -x`). The three version scripts came from another app of the suite (`release-pr-version.sh` differs in one pattern: it refuses every prerelease label, the original only `-develop`). `ReleaseWorkflowTests.cs` reads `release.yml`
    only through the small YAML reader `tests/Context.Tests/WorkflowYaml.cs` (block mappings and sequences, plain and
    quoted scalars, `|` and `>` blocks, comments; anything else throws), so reformatting the YAML does not break the
    tests, and it runs the scripts with `bash` (also the Version, `Check version` and create steps, the Windows `Pack`
    and `Upload` steps and the publish step, against stub `vpk`, `gh` and `git` commands, and the macOS signing step and
    scripts and the macOS update steps against stub `codesign`, `security`, `xcrun`, `spctl`, `ditto` and `vpk` that log
    their calls and can fail or answer `Invalid`; never a real keychain, certificate or Apple account).
    `/factory release --project Context` opens the release PR.
