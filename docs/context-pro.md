# Context Pro

Read this before you change the Context Pro licence.

## Context Pro

- **Context Pro** (job 367 as Suite Pro, renamed in job 634; desktop only): the paid tier's licence, in the key format
  Times#39 wrote.
  Core holds ports of Times' `src/Times/Licence*.cs` and `Pro.cs`: `LicenceKey.TryVerify` (`CTX1-<b64url payload>.<b64url
  sig>`, at most 1024 chars, ECDSA P-256 over the payload bytes in P1363 format, checked before the JSON is parsed;
  Times' fixed refusal reasons, never the key), `LicencePublicKeys` (`FromTable` drops the whole table when a PEM holds a
  private key, skips non-P-256 keys, bad ids and second PEM blocks), `LicenceRevocations`, `LicenceActivationFile`
  (`<ApplicationData>/SuitePro/activation.json`, `{"format":1,"licenceId","licensee","updatesUntil"}`, written through
  `PrivateFile` temp + move, `0700`/`0600`, read through `BoundedFile` at 4 KiB; shown only, never trusted), `ILicenceStore`
  (`UnsupportedLicenceStore`) and `Pro` (`IsUnlocked`: the stored key verifies, is not revoked and `until` >= the build
  date from `BuildInfo.BuildDate`, the `BuildDate` assembly metadata of `Directory.Build.props`, `-p:BuildDate=`
  overrides; the status is read once and cached until `Forget()`, which `ActivatePro`/`RemovePro` call; `LockedHint`
  without Times' CLI line). **The key table (`LicencePublicKeys.Embedded`) and the revocations must match Times'
  compiled lists, and the licensee name rule (`LicenceKey.IsValidName`, a copy of Times' title rules) must match Times'; change both apps together.** The files are verify-only: no private key import, no signing, no
  `HttpClient` (`DesktopSourceTests`). Desktop: `MacLicenceStore` (Keychain generic password `Context Pro licence`/`key`,
  access list only the resolved apphost, refuses the shared `dotnet` host) and `WindowsLicenceStore` (Credential Manager
  `Context/ProLicence`, UTF-8 blob), each given its service/target, built by `Program.cs` only;
  `DesktopState.ProStatus()` (off the UI thread, behind `Loading…`), `DesktopActions.ActivatePro(key)`/`RemovePro(confirmation)`, the *Context Pro* section (before job 396's *Version*) in
  `SettingsPanel` (`h3#pro-heading`, `p.pro-state`, `input.pro-key` password with no value, `button.pro-activate`,
  `button.pro-remove`) and `ProLockedHint` (`Feature`, `OnOpenSettings`; `Main.OpenProSettings` opens Settings and
  focuses `#pro-heading`). No feature is gated yet. Tests use `FakeLicenceStore` and `TestLicences` (fresh P-256 keys,
  signing only in the test projects, in `tests/Context.Tests`, linked into `Context.Desktop.Tests`); no test names the
  real stores.

## Moving the old item (job 634)

- The names live in `LicenceStoreNames` (`ILicenceStore.cs`): `MacService`/`WindowsTarget` are the Context Pro item,
  `OldMacService` (`Suite Pro licence`) and `OldWindowsTarget` (`Suite/ProLicence`) the item earlier builds (and Times)
  used; both accounts stay `key`. These two constants are the only places `src/` may name the old item
  (`DesktopSourceTests`).
- `Program.cs` builds both stores through one `LicenceStore(macService, windowsTarget)` helper: the current one goes
  into `Pro.ForBuild`, the old one into `DesktopState`'s `oldLicenceStore` (`DesktopState.OldLicenceStore`, `null` in
  tests unless `DesktopFixture.OldLicenceStore` is set). `actions.MovePro().GetAwaiter().GetResult()` runs once at
  start, before the window opens and before `ConvertTodoMarkers`; `MovePro` is named only in `Program.cs` and
  `DesktopActions.cs`.
- `LicenceMove.Run(target, old)` (Core) never throws and holds the key only in a local: either store unsupported →
  `Unsupported` (no call but `IsSupported`); the target holds a key → `AlreadyMoved` (nothing written or deleted); the
  target's `WriteRefusal` (the shared `dotnet` host) → `Refused` before the old item is read; the old item empty, or
  not shaped like a key (no `CTX1-` prefix or longer than `LicenceKey.MaxLength`, so a planted item is never copied) →
  `NothingToMove`; else the key is written to the target and read back: equal → the old item is deleted (`Moved`, or
  `MovedOldKept` when that delete throws); a read-back that differs or throws → the target item is removed again (best
  effort) and `Failed`; any read or the write throwing → `Failed`. The old item is deleted only after an equal
  read-back, so no failure loses the key.
- `DesktopActions.MovePro()` (`refresh: false`, no text, no status line): no old store → Done/Unchanged and nothing is
  touched; `Moved`/`MovedOldKept` → Done and `Pro.Forget()`; `Failed` → Failed and `Pro.Forget()`; `Refused` → Failed;
  the rest Done/Unchanged. A failed move leaves the old item and the app starts normally (Settings shows no licence).
- `RemovePro` deletes the current item and then the old one (when the state has one and it is supported), so a removed
  licence does not come back at the next start; a failure on the old item is ignored and never changes the result.
- On macOS, reading an old item that Times wrote may show one Keychain prompt at that start; the new item gets the usual
  access list (only the resolved apphost). The attempt is not remembered: while the old item exists and the new one is
  empty, a denied prompt (outcome `Failed`) comes back at every start until the user allows it or removes the old item.
- Unchanged: the key's edition stays `suite-pro` (`LicenceKey.Edition`, issued keys carry it) and the activation file
  stays in `<ApplicationData>/SuitePro/`.
