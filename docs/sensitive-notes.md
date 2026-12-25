# Sensitive notes

Read this before you touch sensitive (sealed) notes: the file format, the keys, the recovery file, the actions, the UI and the rules the tests enforce.

## Sensitive notes

- **Sensitive notes:** (job 136, desktop only) a single note can be marked sensitive; it is then a sealed top-level
  `<Title>.ctxs` file instead of `<Title>.md`. The command line, `context.db` and search see only its
  name, marked `locked`.
  - **Top-level only** (job 152): a `.ctxs` below the top level is never listed. `MarkSensitive` is Refused/`Invalid`
    with no key call for a subpage (`Only top-level notes can be sensitive.`) and for a note with subpages (`A note
    with subpages can't be sensitive.`). A sensitive name blocks only top-level titles; a sensitive note's More actions
    menu has no `New subpage` and no `Move`.
  - **Core (managed, no crypto):** `NoteStore.SensitiveExtension` (`.ctxs`), `ListSensitive()` (top-level `*.ctxs` as
    `NoteInfo`), `TryFindSensitive(name, out NoteInfo?)` (matched against `ListSensitive()` only, exact then ignoring
    case, never turned into a path) and `DeleteSensitive(name)`. `List()`, `TryFind` and `Delete` stay `.md`-only;
    `Create`, `CreateWithText`, `Save` and `Rename` treat a sensitive name as taken (ignoring case). A `.ctxs` is never
    moved (its name is sealed in). `TagIndex` never reads one, so its tags and links are in no table and a `[[link]]`
    to it shows as missing.
  - **Command line:** `notes` prints `<name>\tlocked`; `note show` and `export` on one answer
    `<name> is sensitive. Open it in the desktop app.` (`Cli.SensitiveText`, exit 1); `import` and `capture` onto a
    sensitive name exit 1 and write nothing.
  - **File format (`SealedNote.cs`, v1):** UTF-8 JSON, at most 8 MB, read through `BoundedFile`:
    `{"v":1,"nonce":b64(12),"tag":b64(16),"text":b64,"keys":[{"id","kind":"machine"|"recovery","epk":b64(65),"nonce","tag","key":b64(32)}]}`
    with 1 to 8 keys. The text is sealed with AES-256-GCM under a fresh random note key on every save; AAD is UTF-8
    `context-note-v1\n<Name>` (the file stem, exact case). Each entry in `keys` wraps the note key for one recipient:
    ephemeral P-256 ECDH with the recipient's public key, HKDF-SHA256 (salt `epk || recipient public point`, info
    `context-note-key-v1`) to a 32-byte key, AES-256-GCM with AAD = `id`. `id` is the lower-case hex SHA-256 of the
    recipient's SubjectPublicKeyInfo (`SealedNote.KeyId`). `Seal(name, text, recipients)`,
    `Open(name, file, recipientSpki, agree)` (uses only the wrap whose `id` is that key's; `agree` is called at most
    once), `HasKey`, `AddRecipient`, `CanOpen(name, file, recipientSpki, agree)` (opens like `Open` into a buffer
    that is zeroed afterwards, returns only true or false and never throws). Every other failure is one
    `SealedNoteException` without a text. Key bytes are zeroed with `CryptographicOperations.ZeroMemory` after use.
    The sealed text is the note as a plain file would hold it (a leading U+FEFF stands for a byte order mark, line
    endings are kept); only valid UTF-8 notes can be marked. No private key, password or plain text is ever written to the data
    folder.
  - **Keys (`IKeyStore`):** `Supported`, `MachinePublicKey()`, `RecoveryPublicKey()` (SubjectPublicKeyInfo, `null`
    when absent; read from the OS store, never from the data folder, so a planted file can't add a recipient),
    `CreateMachineKey()`, `StoreRecoveryPublicKey(spki)`, `MachineKeyDetails()` (public data for the settings page:
    `KeyDetails` with `Name`, `Fingerprint`, `ExpiresUtc`; `null` without a machine key, never a prompt; Windows gives
    the certificate's common name, thumbprint and `NotAfter`, macOS `KeyDetails.FromPublicKey`, the upper-case hex
    SHA-256 of the public key with no expiry) and `Agree(peerPoint)` (the one private-key call; the OS may
    prompt), failing with `KeyStoreException`. `WindowsKeyStore` (`CurrentUser\My`, .NET classes only): a P-256 CNG
    key with `ExportPolicy.None`, in the TPM provider when it can agree, else in the software provider behind a
    UI-protected key, tied to the self-issued certificate `CN=Context sensitive notes`; the recovery public key is
    the certificate `CN=Context sensitive notes recovery` without a private key. `MacKeyStore` (the only file with
    P/Invoke: Security.framework and CoreFoundation): a non-extractable P-256 key from `SecKeyCreateRandomKey`, in the
    Secure Enclave with a user-presence access control when macOS allows it (an ad-hoc signed build, which is what
    ships while the release's `MACOS_SIGNING` switch is not `on`, often isn't allowed; a Developer ID signed and
    notarized build is not yet checked here), else a non-extractable login-Keychain key; `SecKeyCopyKeyExchangeResult` for `Agree`; the recovery
    public key is a generic-password item. `UnsupportedKeyStore` on every other OS (`Supported` false). `Program.cs`
    picks the store; nothing else names the real ones.
  - **Recovery file (`RecoveryFile.cs`):** `Create(password, out publicKey)` makes a new P-256 key in memory and
    returns it as PKCS#12 bytes (one shrouded key bag: PBES2, AES-256-CBC, PBKDF2-HMAC-SHA256 with 600,000
    iterations; integrity PBMAC1 with the same PBKDF2), built with `AsnWriter`; `Read(file, password)` returns the
    key (file at most 1 MB) or throws `RecoveryFileException`, also for a file with fewer than 600,000 PBKDF2
    iterations. It touches no file itself. Both normalise the password to Unicode form C first
    (`RecoveryFile.Normalized`; text without such a form is refused), so a password typed composed on one machine
    and decomposed on another gives the same key. The password needs at least 12 characters (`MinPasswordLength`),
    counted on that form; the dialog compares its two entries on it as well.
  - **Actions (`DesktopActions`, the only write path):** `SetUpSensitive(password, path)` (creates the machine key if
    missing, writes the `.pfx` with `FileMode.CreateNew` and `0600` off Windows, and only then stores the recovery
    public key; refused for a short password, a path inside the data folder or that exists, or when recovery is
    already set up), `MarkSensitive(name, confirmation)` (seals for the machine and the recovery key through a `0600`
    temp file and a no-overwrite move, then deletes the `.md`; zero `Agree` calls; refused without a confirmation, for
    `inbox`, without recovery `Set up recovery first.`, over 5 MB, and on an unsupported OS `Sensitive notes need
    macOS or Windows.`), `MakePlain(name, confirmation)`, `RestoreFromRecovery(path, password)` (reads the `.pfx`;
    a wrong password or file: Failed `Can't read that recovery file.`, nothing changed. When a recovery public key is
    stored and the file's key differs: Refused `That recovery file belongs to a different recovery key. Nothing was
    restored.`, nothing read or changed. Then a read-only trial reads each `.ctxs` once and tries the recovery key on
    it with `SealedNote.CanOpen`, a note with a machine wrap too; when none opens (or there are none): Failed `That
    recovery file opens none of your sensitive notes.`, no key created or stored, nothing changed. Only then it
    creates the machine key and stores the file's recovery public key when missing, and adds a machine wrap to each
    opened note that has none, written from the trial bytes only while the note is still that version; an opened
    note that already has a machine wrap is counted and never rewritten. Done `Restored <n> of <m> notes.`, plus
    ` <m-n> can't be opened with this recovery file.` when n < m; zero `Agree` calls). `SaveNote` on a sensitive note re-seals with a new note key (zero
    `Agree` calls, same changed-on-disk check, never a `.md` or a plain temp file); `RenameNote` seals the open text under the
    new name and then removes the old file through `DeleteSensitive` (only while the note is open, else `Unlock <name>
    first.`). A case-only `RenameNote` ("Plan" to "plan", job 903) is carried out, not refused as a taken name: the
    open text is sealed under the new name into a private temp, the old file moves aside to a temp (never removed by
    name), the sealed temp moves to `<new>.ctxs` with that exact case, the history moves with it as for a plain
    note's case-only rename (versions keep their old sealed titles), and a failed step puts the old file back;
    `DeleteNote` removes a `.ctxs` through `DeleteSensitive` (locked or open, zero `Agree` calls);
    `OpenExternally` refuses a sensitive note. Results hold fixed texts only, never a key, a password or an exception
    message. `SetUpSensitive` first (after the unsupported-OS check) refuses an empty or all-whitespace password:
    Refused `Enter a recovery password. A password of only spaces can't be used.`, nothing written, while
    `RestoreFromRecovery` tries every password as typed, blank included, so recovery files sealed earlier with a
    blank password still open; the password is never trimmed.
  - **Open and lock:** `DesktopState.ReadSensitive(name)` is the only caller of `IKeyStore.Agree` for opening (once
    per open); the text then lives only in `SensitiveSession` (one open note, no key) and in the page's editor.
    `NoteEditor` (`Sensitive`) shows red `Can't unlock <name>.` when that fails. The session locks through the `Lock`
    button, `Tick()` after 5 minutes without an open, a save or editor input (`Program.cs` ticks every 15 s; the
    clock is injected) and when the window closes; leaving the note drops the text as well. On idle `Main` saves a
    dirty note first and keeps it open when that save is refused. Reopening asks the OS again.
  - **UI:** `NotesPanel` lists sensitive notes with plain ones by name, with the visible word `locked`, and has
    `Set up sensitive notes` (until recovery is set up) and `Restore from recovery file`, which open `SensitiveSetup`
    (password fields without a value, the loss warning, the OS file dialog through `IFileDialog` /
    `PhotinoFileDialog`; `The passwords don't match.`). On an OS without a key store the panel shows the muted line
    `Sensitive notes need macOS or Windows.` (`p.sensitive-unsupported grey`) in their place (job 903). The More
    actions menu of a plain note has `Mark sensitive`, of a
    sensitive note `Make plain` and `Lock` instead of `Open in default editor`; both mark and make-plain ask in a
    `ConfirmDialog` and need a saved note.
  - **Rules (tests):** no file in `src/Context.Core/` or `src/Context/` mentions `AesGcm`, `ECDiffieHellman`,
    `IKeyStore` or `SealedNote`; `DllImport`/`LibraryImport`/`extern ` appear only in `MacKeyStore.cs`,
    `OutlookComSource.cs`, (job 260, 282) `MacGlobalHotkey.cs`, (job 334) `SessionEndWatcher.cs`, (job 518)
    `WindowsFrontWindow.cs` (user32's restore, raise, flash and `AllowSetForegroundWindow`), (job 367)
    `MacLicenceStore.cs` and `WindowsLicenceStore.cs`, (PR #7) `JournalDirectory.cs` (the editor file layer's
    and the journal's handle calls: `ntdll`/`kernel32` on Windows, `libc` elsewhere), and (job 920) Core's
    `RegularFile.cs` (libc `open`, `fstat`/`statx` and `flock` only, for the log, lock and import files and, job
    939, the type check of `Open in default editor`); `X509Store`
    and `CngKey` only in `WindowsKeyStore.cs`; no test references `WindowsKeyStore`, `MacKeyStore` or
    `PhotinoFileDialog` (tests use `FakeKeyStore`, which counts `Agree` and can throw, and `FakeFileDialog`), so
    `dotnet test` never touches a real key store, Keychain or file dialog; no new NuGet package.
  - **Not covered:** rollback to an older sealed file, a wrap dropped from a sealed file's `keys` by someone who can
    write the data folder (the list is under no tag; the next save writes both wraps again), plain remnants of the
    deleted `.md` (disk, backups), text in process and web-view memory while a note is open. Losing both the machine key and the recovery file (or its
    password) loses the notes. A second machine is enrolled with the recovery file; notes it creates are not readable
    on the first machine.
  - **Logseq-notation backup** (job 602): the one-off todo migration (run by the desktop app only, never by the
    command line) copies every note it changes, as plain text, to `.migrations/todo-logseq-backup/` in the data folder
    (files `0600`, see [storage.md](storage.md)). Since #602 the desktop removes a note's old plain copy there once
    the note is marked sensitive (after `<Title>.ctxs` is written; a note with sub pages is never sealed, so only
    `<Title>.md` goes) or deleted (sub pages' copies included; a sensitive note's `<stem>.md` unless a plain note with
    that stem exists), and moves it with the note on a rename or move. A copy under a link (the copy, a folder on the
    way or `.migrations` itself), at another real path or that can't be removed stays; the seal or delete is still
    done and its red status line adds `The old plain copy in .migrations/todo-logseq-backup/ couldn't be removed.`
    Copies of notes sealed before #602 stay, and the command line never touches the folder. Delete
    `.migrations/todo-logseq-backup/` once you are happy with the migration.
  - **Manual checks (no test can cover them):** on macOS and on Windows run setup, mark, open (the OS prompt
    appears), lock, restart, restore from the `.pfx`.
