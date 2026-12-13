# 542 Delete images from a note

As a user, I want to delete an image in a note, so that I can get rid of pictures I no longer need.

Category: feature

## What

An image in the editor can be selected and deleted with a button or the Delete key. The image link leaves the note. The stored image file is removed only when nothing else uses it under the existing rules of `NoteAttachments.DiscardUnlinked` (sensitive notes, unreadable notes and history versions, the note's own included, count as users), and only a name that `NoteAttachments.TryResolve` accepts is ever deleted, after the user confirms.

## Why

Today an image can be added but not cleanly removed, and unused files stay in the folder.

## Notes

Related: attachments and the removal of unlinked attachments.
