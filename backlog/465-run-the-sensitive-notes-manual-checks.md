# 465 Run the sensitive-notes manual checks on Windows

As the developer, I want to run the sensitive-notes checks by hand on Windows, so that the real key store is known to work.

Category: test

## What

Run the checklist below on Windows with a throw-away note and a throw-away recovery password, and tick each step.

## Checklist

- [ ] Setup: Notes > Set up sensitive notes, a password of 12+ characters twice, save the `.pfx` outside the data folder. The file exists.
- [ ] Mark: More actions > Mark sensitive on the note and confirm. The `.md` is gone, `<name>.ctxs` exists, the list shows `locked`.
- [ ] Open: open the note. Windows asks (Windows Hello or a key prompt) once and the text shows.
- [ ] Lock: press Lock. The editor closes and reopening asks again. Leave it 5 minutes idle: it locks by itself.
- [ ] Restart: quit and start. The note is still listed as locked and opens after the prompt.
- [ ] Restore: on another user account (or after deleting the certificate), Restore from recovery file with the `.pfx` and password. It says `Restored 1 of 1 notes.` and the note opens.
- [ ] Console: `context notes` lists `<name>` as `locked`; `context note show <name>` answers `<name> is sensitive. Open it in the desktop app.`
- [ ] `certutil -user -store My` lists `Context sensitive notes` and says the private key is not exportable.
- [ ] If any step fails, add a fix item that names the step and what you saw. (`WindowsKeyStore.cs`)

## Why

The real key stores (MacKeyStore, WindowsKeyStore) have never run; tests use FakeKeyStore only.

## Notes

- From job 136 (factory/jobs/136-sensitive-notes-cert/build.md).
- Split from #133 (one item per OS).

Backlog grooming 2026-12-06: #467 was merged into this item. Its story follows; do both.

### 467 Check desktop settings key details on Windows

As the developer, I want to check the key details in Settings on Windows, so that they match the real key.

Category: test

## What

Run the checklist below on Windows after sensitive notes are set up, and tick each step.

## Checklist

- [ ] Settings shows the name `Context sensitive notes`.
- [ ] The thumbprint equals the one certmgr.msc shows under Personal > Certificates for `Context sensitive notes`.
- [ ] The expiry equals that certificate's Expiration Date.
- [ ] Showing Settings never brings up a Windows Hello or key prompt.
- [ ] With no machine key yet (fresh user account), Settings shows no key details and no prompt.
- [ ] If any step fails, add a fix item that names the step and what you saw.

## Why

MachineKeyDetails reads the real key store, which no test touches.

## Notes

- From job 138.
- Split from #146 (one item per OS).
