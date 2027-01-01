# 760 CONTEXT_DESKTOP_HOME starts the desktop app on a separate folder, cut off from the user's keys and other apps

Status: accepted
From: Context #568, 2027-01-01

## Context

Builders skipped looking at the running app, because it always used the user's own settings, notes, keys and Verdict folder. CONTEXT_HOME only works for the command-line tool (record 731). This answer was taken overnight by the Coordinator session under the user's standing instruction to go with the recommended answer; the user has not seen the question yet and can still change it.

## Decision

The environment variable CONTEXT_DESKTOP_HOME names the folder that the desktop app uses instead of its normal one for settings, themes, notes, logs and the running lock. Every build reads it. The desktop app still ignores CONTEXT_HOME, so record 731 stays. In such a start everything outside the folder is off, for reading and for writing: keychain keys and the licence, the Verdict folder, the SuitePro file, Outlook, system-wide shortcuts and updates. Nothing is registered with the system either, such as start at login or file and link types. A missing folder is created. When the value is empty, not a full path, not a usable folder, or the normal folder itself, one inside or above it, or a link to one of these, the app does not start, says why in the terminal and never falls back to the normal folder.
