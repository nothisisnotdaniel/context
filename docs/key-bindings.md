# Key bindings

Job 688 (story #695): the six in-window app shortcuts can be changed in Settings. The OS-wide hotkeys (screenshot,
command bar), the editor's own ProseMirror keys and keys inside lists or dialogs are not part of it.

## Registry

`Context.Core/KeyBindings.cs` holds the registry. `KeyAction` lists the actions in registry order, which is also the
order of the Settings rows; `KeyBindings.Id` is the stored id and `KeyBindings.Default` the default key:

| Action | Id | Default | Used by |
|--------|----|---------|---------|
| Command palette | `commandPalette` | Mod+K | `Main.OpenPalette` |
| Quick switcher | `quickSwitcher` | Mod+P | `Main.OpenSwitcher` |
| Focus mode | `focusMode` | Mod+Shift+F | `Main.FocusKey`, the `Focus mode` tooltip (`Main.FocusLeaveHintFor`) |
| Search notes | `search` | Mod+Shift+U | `Main.SearchKey` |
| Open first source | `openSource` | Mod+Shift+O | `Main.LayoutKey` |
| Save note | `saveNote` | Mod+S | `NoteEditor.Save` through the `SaveKey` parameter |

A `KeyBinding` is Ctrl or Cmd, an optional Shift and one letter A–Z: nothing else can be bound (no digits, function
keys or Alt). It is stored as `Mod+F` or `Mod+Shift+F` (`Parse` accepts only that exact form with an uppercase letter)
and shown as `Cmd+Shift+F` on a Mac and `Ctrl+Shift+F` elsewhere (`Text(mac)`).

`KeyBinding.Matches` is exact: Ctrl or Cmd down, Alt up, Shift exactly as bound, and a one-character key equal to the
letter in either case. So with the defaults Ctrl+Shift+K opens no palette and Ctrl+Alt+Shift+F toggles no focus mode.

**Reserved keys** (`KeyBindings.Reserved`) can't be bound, because the system, the web view or the editor already use
them: Mod+A B C E F G H I J L M N Q R T U V W X Y Z and Mod+Shift+C I J N Q T V W X Z. The defaults are not in the
list; D and O without Shift and most Shift letters are free.

`KeyBindingMap` is the whole set: the defaults plus the overrides. `With` replaces one action's key (a default removes
the override), `UsedBy` names the action that holds a key, and `IsValid` is false when a key is reserved or two actions
share one.

## Storage

`settings.json` keeps only the overrides, under `keyBindings`, by id: `"keyBindings":{"focusMode":"Mod+Shift+G"}`.
`SettingsStore.SaveKeyBindings` writes that object (other properties kept), removes `keyBindings` when everything is
default, and throws `ArgumentException` for an invalid map without writing. `ReadKeyBindings` is tolerant: an unknown
id, a value that is not a string, a malformed or reserved value, and a value equal to the default are ignored; then
`KeyBindingMap.Resolve` drops every override whose key another action also has, again until no key is shared. A saved
swap (focusMode `Mod+Shift+U`, search `Mod+Shift+F`) shares nothing and is kept. A file that is not a JSON object
still throws `SettingsStoreException`.

The desktop reads it with `DesktopState.KeyBindingSetting()` (off the renderer; any failure gives the defaults) and
writes it with `DesktopActions.SetKeyBindings` (`refresh: false`; a refused or failed save is `Can't save the key
bindings.`, `DesktopActions.KeyBindingsNotSavedText`). `Main` applies the saved map at its first render, before the
saved sidebars, unless Settings has already changed it.

## Settings

The `Key bindings` section comes right after `Command bar`. Each `li.key-binding` (`data-action` = id, `aria-live`)
shows the name, a `button.key` with the key text and a `button.reset` `Reset`, disabled while the row has its default.
`button.reset-all` `Reset all to defaults` is disabled while everything is default.

A click on `.key` shows `Press keys…` and records the next key down on that button; while recording the key down
doesn't reach `Main` (`stopPropagation`, `preventDefault`). A bare modifier is ignored, Escape cancels, a key that is not
Ctrl or Cmd with a letter shows red `.key-binding-error` `Use Cmd (and Shift if you like) with a letter.` (`Ctrl or
Cmd` elsewhere, as AC-7 words it) and keeps recording. A key another action holds shows `<text> is used by <name>. Choose another.`, a
reserved key `<text> is reserved by the system or the editor. Choose another.`; nothing is saved and recording goes
on. The same key ends recording without a save. An allowed key saves through `SetKeyBindings`; on `Done` the row shows
it and `OnKeyBindingsChanged` hands the map to `Main` (a `BoundKeys`), which uses it at once and passes the save key to
`NoteEditor` (a `BoundKey`). On a failed save the red line says `Can't save the key bindings.`, the old key stays and recording ends.
`Reset` saves that action's default (blocked with the used-by text when another action now holds it) and `Reset all`
saves the defaults. `BoundKeys` and `BoundKey` exist because component parameters are public and the Core types are
internal.

The editor bundle still swallows `Mod-k`, `Mod-p` and `Mod-s`, and `index.js` still blocks Ctrl/Cmd+P printing, so a
rebound key frees the old one only for the app, not for the editor.

Tests: `KeyBindingsTests`, `SettingsStoreTests.*KeyBindings*`, `KeyBindingSettingsTests`.
