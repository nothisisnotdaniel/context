# Suite Pro

Read this before you change the Suite Pro licence shared with Times.

## Suite Pro

- **Suite Pro** (job 367, desktop only): one licence for Times and Context, read byte for byte as Times#39 writes it.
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
  `HttpClient` (`DesktopSourceTests`). Desktop: `MacLicenceStore` (Keychain generic password `Suite Pro licence`/`key`,
  access list only the resolved apphost, refuses the shared `dotnet` host) and `WindowsLicenceStore` (Credential Manager
  `Suite/ProLicence`, UTF-8 blob), picked by `Program.cs` only; `DesktopState.ProStatus()` (off the UI thread, behind
  `Loading…`), `DesktopActions.ActivatePro(key)`/`RemovePro(confirmation)`, the *Suite Pro* section (before job 396's *Version*) in
  `SettingsPanel` (`h3#pro-heading`, `p.pro-state`, `input.pro-key` password with no value, `button.pro-activate`,
  `button.pro-remove`) and `ProLockedHint` (`Feature`, `OnOpenSettings`; `Main.OpenProSettings` opens Settings and
  focuses `#pro-heading`). No feature is gated yet. Tests use `FakeLicenceStore` and `TestLicences` (fresh P-256 keys,
  signing only in the test projects, in `tests/Context.Tests`, linked into `Context.Desktop.Tests`); no test names the
  real stores.
