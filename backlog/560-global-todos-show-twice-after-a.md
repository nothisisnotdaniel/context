# 560 Global todos show twice after a meeting note is copied

As a Context user, I want each open global todo to show once in my todo views, so that making the next meeting note does not fill my todo list with duplicates.

Category: bug

## What

When a new occurrence of a recurring meeting is created, the agenda carry-over copies the open points of the previous meeting note, including open global todos (`- { } text`). The copy is a second `- { }` line in a second note, so every todo view (todo list, Todos page, person page, briefings) shows the same todo once per meeting note it was copied into, and the list grows with every new occurrence. Fix it so an open global todo shows only once after any number of carry-overs, and so completing it marks it done everywhere it shows. Nothing that is a todo today may silently drop out of the todo views, and note-local checkboxes (`- [ ]`) keep carrying over as they do now. Fix the duplicates that already exist in the user's notes too, or say in the spec why they need no fix.

## Why

The user sees the same global todo several times after new meeting copies are made, which makes the todo list unreliable.

## Notes

Reported by the user on 2026-12-06. The copy is made in `MeetingCarryOver.Extract` (src/Context.Core/MeetingCarryOver.cs, job 245; `- { }` carry-over from #407). The spec writer picks the fix, for example: carry the todo over as a reference or a plain line instead of a second `- { }`; mark the old line as moved; or have the todo views drop a todo whose text equals an open todo in an earlier occurrence of the same meeting. Mind completing (`NoteTodos.Complete`) and `due:` dates. Add a test that creates three occurrences and counts the todo once.
