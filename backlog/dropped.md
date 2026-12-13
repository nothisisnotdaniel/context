# Dropped items

These ideas were dropped with the terminal UI and with folder encryption, and were never numbered.
They were moved here from backlog.md unchanged, so the backlog can move to GitHub.

## Dropped with the terminal UI

These were about the interactive console, which the desktop move removes. Kept for reference; not picked up by the factory.

- Helpful empty todo sidebar: "No todos yet" doesn't say how to add one. Mention `/todo` in the empty sidebar, e.g. "No todos yet — add one with /todo".
- Spacing in /current: add a blank line between the "Today, <date>" title, the Due table, and the Linked notes table (or its "No linked notes" / "Can't read context.db" line).
- Better calendar-link failure line: add "see /calendar-link" to the red "Can't download the Exchange calendar" line, and show a "Downloading Exchange calendar…" hint while `/current` waits (up to 10 s).
- Shorter /calendar-link popup text: shorten the command description so it fits in a narrow terminal's popup.
- Masked link input: hide the link while it is typed after `/calendar-link` (e.g. show `•` per character), so it never lands on screen or in scrollback. Until then, mention the echo in `CLAUDE.md`.
- Encryption UX polish: `/encrypt` re-asks after a passphrase shorter than 12 characters, the `/decrypt` success message mentions that the tag index is rebuilt, and the encryption warnings and hints fit narrow terminals.

## Dropped with folder encryption

Whole-folder encryption is removed (see "Remove folder encryption"); only sensitive notes are encrypted. Kept for reference; not picked up by the factory.

- OS key store unlock: unlock encryption via macOS Keychain or Windows DPAPI as a second way besides the passphrase (the passphrase stays as recovery); spec to justify any new package.
- Block writes without key file: when encrypted files exist but `encryption.json` is missing, refuse commands that write (not just warn) until the key file is restored, and keep the warning visible instead of only on the first frame.
- Bind names, flag plain files: bind each encrypted note's and calendar file's name into its authentication data so encrypted contents can't be swapped between files, and warn about plain files found while encryption is on instead of reading them silently.
- Measure encrypted start-up: time the in-memory tag index rebuild with encryption on for 100, 1,000 and 5,000 notes; only if it is slow, keep an encrypted copy of the index between sessions without ever writing plain data to disk.
- Encrypt while another process writes: if the desktop app (or a second console) writes `context.db` while `/encrypt` runs, a plain `context.db` can be left behind. Make `Migrate` safe against another process writing at the same time (for example, delete `context.db*` again at the end and re-check `IsConfigured`). From the 053 security review.
- Unlock with a password manager: read the encryption passphrase from 1Password (its `op` CLI) or KeePassXC (`keepassxc-cli`) instead of typing it, chosen in the settings (the item's name is stored, never the passphrase); the CLI already takes `--passphrase-stdin`, so document piping `op read` into it. The setup and docs recommend keeping the passphrase in the password manager as recovery, since a lost passphrase loses the data. Decide next to OS key store unlock.
- no echo for --passphrase-stdin on a terminal (from 123-scriptable-cli)
