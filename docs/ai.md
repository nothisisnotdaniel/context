# AI requests

Read this before you build a feature that sends anything to an AI, or change the `AI` section of Settings (job 1087).

Context can send text to Claude, Anthropic's AI service. It is off in every graph until the user turns it on there, and
no request leaves the computer until the user has seen its exact text and model and pressed `Send`. Each graph has a
monthly budget, and a request that could go over it isn't sent (job 1094).

## The layer

Every AI feature goes through `AiRequests` (Core, one per graph, `DesktopState.Ai`). Nothing else sends to an AI.

1. Build an `AiRequest`: the feature's name, the text, the most reply tokens, and **every note the text came from**.
   `AiRequest.WithoutNotes` is only for a text with nothing of a note in it (the test request). Thinking counts towards
   the reply tokens, so even a one-word reply needs about 1,024.
2. `DesktopState.PrepareAi` gives an `AiPreview` to ask about, or the reason it can't be sent. It sends nothing.
3. Show `AiRequestDialog` with the preview (as `AskedAiRequest`). It shows the feature, the model, the note names and
   the whole text, and its `Send` gives the `Confirmation`.
4. `DesktopActions.SendAiRequest(confirmation, preview)` checks the switch, the notes, the key and the budget again and
   sends the preview once. A second call sends nothing, nor does a preview the layer didn't make: the `AiPreview`
   constructor is open to the app's own code, so this check, not the type, guards it. The call doesn't hold the busy
   flag of the other actions. The `AiResult` holds a refusal (nothing was sent) or a reply; `DesktopText.AiRefusalText`
   and `AiFailureText` are their texts. A refusal about costs has its amounts in `Detail`, which goes to `AiRefusalText`
   too.

**Refused, never shortened:** AI off, `settings.json` unreadable, no key store or key, a blank text, more than 200,000
characters, a sealed note (`.ctxs`), a note that is `#private` or sits under one, a note that can't be read or is
gone, and a text with `#private` in it (a tag just typed is not in the saved note yet). While AI is off neither the key
store nor a note is read. The refusals about costs are in [Budget and cost log](#budget-and-cost-log).

**What is shown is what is sent:** `AiText.Clean` makes line breaks `\n` and tabs 4 spaces, and removes control and
invisible characters, code points reserved for them, and characters that look blank without being a space (the blank
braille pattern too). The preview holds the result, and that string is the request's one user message. There is no
system prompt.

## The client

`ClaudeClient.cs` is the only file that names the package `Anthropic`. One send is one HTTP request to
`https://api.anthropic.com/v1/messages`: no retries, no redirects, no proxy, 2 minutes for the whole reply. At
most 4 MiB of a reply are read, error replies too (`MaxBodyBytes`); a longer one is the general failure. The address,
the key and the telemetry switch (off) are set in code, because the package would otherwise take them from environment
variables. `ANTHROPIC_CUSTOM_HEADERS` can still add headers, but it can't change the host or the body.

Only a finished reply (`end_turn`) with text is a success. Everything else is an `AiFailure` with one fixed text. The
package's exceptions hold the server's text, so they are never shown or logged.

## Budget and cost log

`AiCosts.cs` counts what the requests of a graph cost, in US dollars and with `decimal` only. `AiRequests` is the only
caller of `ClaudeClient.SendAsync`, in one place, after the budget check, so no feature can go around it.

**The check:** before sending, Context works out the highest cost on this computer. The input tokens are the UTF-8 bytes
of the text plus 1,000 for what the API adds, the output tokens are the request's most reply tokens. That is several
times too high for normal text, so near the end of a budget a request is refused somewhat early. If the cost is more than
the budget has left, nothing is sent. `Prepare` checks this, so no dialog opens, and `SendAsync` checks it again. The
budget counts the log lines of the current month in UTC.

**The log:** `ai-costs.jsonl` in the graph's folder has one line per request that was sent, the test request included:

    {"date":"2026-12-28T13:25:01.123Z","feature":"Test request","model":"claude-sonnet-5-6","inputTokens":14,"outputTokens":5,"cost":0.000078}

It never holds note text, a note name, a reply, the key or a server text. Context only ever adds to it: no code deletes,
moves, shortens or rewrites it. What a request that didn't work costs:

| How it ended | Line |
|---|---|
| A reply with `usage`, also a declined or cut-off one | the real tokens, those of the cache included |
| An HTTP error or redirect status, whatever its body | 0 tokens, cost 0 |
| No connection was made | 0 tokens, cost 0 |
| Anything else (timeout, lost connection, an unreadable or too long reply) | the highest tokens and cost, with `"estimated":true` |

**The lock:** `.ai-costs.lock` is held from the check until the line is in the log, so a second request in the same graph
is refused, also from another window. Before sending, the line with the highest cost is written there. If Context ends
before the real line is in the log, the next request adds the waiting one first, with its old date. A backup leaves this
file out ([backup.md](backup.md)).

**No request goes out** while the log can't be read or written, is a link or no regular file, or has a damaged line (the
text names its number; the user corrects or removes it), while the lock file can't be used, or while the stored budget or
a stored price is not valid. A missing log counts as no costs.

**Limits:**

- A Claude workspace set to US-only inference pays 1.1 times the filled-in prices. The user has to enter the higher ones.
- A wrong computer clock counts in the wrong month.
- The lock doesn't reach a second computer that syncs the same folder, nor does it work on a network share without file
  locks.
- Deleting the log frees the budget.
- Some requests that Claude declines are not billed, but their reply still reports `usage`, so they count.
- The highest cost relies on a token never being shorter than one byte, with the 1,000 tokens as a margin.
- An HTTP error reply is taken to be free. Anthropic's documentation doesn't say so.

## Note summary

More actions `Summarize` (`button.summarize`, right after `Focus mode`, plain and sensitive notes) sums up the open note
(job 1096). It is the first feature on the layer: `Main.AskSummary` prepares the request, `AiRequestDialog` asks, and
`SummaryDialog` waits for the reply and shows it.

- **What is sent** (`AiSummary.RequestText`): fixed English instructions, then the editor's whole text
  (`NoteEditor.CurrentTextAsync`: unsaved edits and earlier summaries included), with the note as the source and 8,192 reply
  tokens. A note with nothing below its title line gives a blank text, so the layer says there is nothing to send. For a
  sensitive note the request holds the instructions only: its source refuses it, and its text is never read.
- **The reply** (`AiSummary.Read`): a text, then at most two `### <label>` lists with `- ` items, all in the note's language.
  A label without items is dropped. Without any text, or with more lists, the dialog closes and the status bar shows
  `Main.SummaryUnreadableText` in red, as it does with the reason of a failed request.
- **Nothing in it acts.** The reader takes out, until none is left, what the editor or a parser would act on: at the start of
  a line, label or item a task marker, `#`s, a code fence, another bullet marker or `>`, and anywhere `!d`, `?d`, `::`,
  `[=>`, `![` and the `#` of `#private`. A line of only `-`, `=`, `*` or `_` goes too. So the text shown, copied and
  inserted is the same one and makes no todo, decision, attribute, heading or image, and never turns the note private. A
  new marker in the app that works inside running text belongs in `AiSummary`'s patterns.
- **A number at the start stays**, because it can be a date (`15. November`, `15. 11. 2026`) or an ordinal. It goes only when it
  is 0, when nothing follows it, or when what follows goes too (`1. 2. LATER send` gives `send`). The editor reads it as a
  numbered list, so the reader gives the form the editor writes back: no leading zeros, `.` and one space (`01) Mai` gives
  `1. Mai`, `15. 01. 2027` gives `15. 1. 2027`). When a text line starts with a number, all text lines become one, else the
  editor would count them on; below a label, a line that starts with a number is an item of its own.
- **Insert** hands both forms of the section (`SectionJson`) to the editor ([desktop-editor.md](desktop-editor.md)), which adds
  one at the end as one undo step, below any earlier one; it is saved like typed text, and no action writes it. In a
  prose note: `## Summary`, the text, each list below `### <label>`, then `*Written by Claude on yyyy-MM-dd*` (today,
  `DesktopState.Today`). In an outline note: one bullet `- ## Summary` with all of that as bullets below it, the labels
  without `###`. The heading and the Claude line are always English.
- **Copy** gives the text and the lists without the heading, `###` and the Claude line.
- **Close** (and Esc) while Claude writes gives up on the reply: it is dropped when it arrives, but its cost still counts.
  When another note is open by then, Insert changes nothing and names the note to open; when the editor could not add the
  section, the dialog says `Main.SummaryNotInsertedText`. Copy still works in both cases.

## Todo suggestions

More actions `Suggest todos` (`button.suggest-todos`, right after `Summarize`, plain and sensitive notes) lists the open tasks
Claude finds in the open note (job 1101). `Main.PrepareNoteAi` prepares the request, for the summary too; `AiRequestDialog`
asks, and `TodoSuggestionsDialog` waits for the reply and shows one row per suggestion. Only a row's Add stores a todo;
Add to note and Add as checkbox write one line into the note instead (job 1102).

- **What is sent** (`AiTodoSuggestions.RequestText`): fixed English instructions, today's date, the note's name and the editor's
  whole text, with 8,192 reply tokens. A title-only note and a sensitive one are handled as for the summary. The instructions
  ask for a JSON array of `{"todo", "line", "due"}`, and say how to work out `by Friday` or `15 January`: from the day the note
  is about when its name or text says so, otherwise from today.
- **The reply** (`AiTodoSuggestions.Read`, off the UI thread through `DesktopState.ReadTodoSuggestions`): a code fence around the
  array is fine. Anything else than an array closes the dialog with `Main.TodosUnreadableReplyText` in red, as a failed request
  does with its reason. An entry without a text and a line is dropped; a missing or unreal `due` is today.
- **Evidence.** The quoted line must be in the text that was sent: its words (letters and digits, NFC, case ignored) next to each
  other and in order within one line. It may be a part of the line. A Markdown link counts as its shown text, on both sides,
  and `*`, `~` and backticks inside a word don't split it. The row shows the note's own whole line without its list marker, not
  Claude's copy. The date is Claude's and is not checked against the line, so the row shows both.
- **Already todos.** A suggestion is dropped when any line its quote matches is a list item that starts with a task marker
  (`TaskRe` in `editor/src/markdown.js`, open or done; `AiTodoSuggestions.Task` is its copy, so change both), or when its text
  equals that of an open stored todo, read when the reply arrives, or of an earlier suggestion (spaces and case ignored).
- **A row** has the text, the due date (a cleared one keeps the last date), Add (`DesktopActions.AddTodo`, status
  `Added: <text>`) and Ignore, which is not remembered. A refused Add keeps the row and says why in it. While an Add runs
  the rows can't be changed. The focus starts on Close and goes to the next row's text after Add or Ignore, else to Close.
- **Add to note** writes `- GLATER <text> due:<date>`, a todo the todo views show; **Add as checkbox** writes `- LATER <text>`,
  which stays in its note (`AiTodoSuggestions.NoteLine`). The line goes into the open editor right below the quoted line, as a
  child when that is a list item, as one undo step that is saved like typed text; `todos.json` is not touched. Then the row
  goes, with the status `Added to the note: <text>`. Rows are locked and focused as for Add. The `title` of each of the
  three buttons says where the todo goes, and that a checkbox leaves out the due date.
- **The quoted line** is looked up in the editor's text at the click (`AiTodoSuggestions.FindLine`): the whole line with the
  same words in the same order, compared as for the evidence. Of equal lines it is the one with as many above it as in the
  text that was sent, else the last. A changed line is not found, and nothing is written (`Main.TodoLineGoneText`).
- **Refused**, with the reason in the row and nothing written: a text Add refuses too (empty, over 200 characters); a text with
  a marker that does more in a note, `!d` or `?d` at the start, `[=>`, `![`, `#private` or `due:<date>`
  (`HasNoteMarker`, which Add still accepts); another note or page open; and an editor that could not add the line.
  Other tags, links and mentions go in as typed.
- **Close** (and Esc) while Claude writes drops the reply, as for the summary. The list is not kept: asking again is a new,
  paid request.

## Rewrite

While AI is on, a selected passage in a note shows a small popup, `Rewrite: Clearer, Shorter, More formal` (job 1116, see
[desktop-editor.md](desktop-editor.md)). A pick asks about the request (`Main.AskRewrite`, `AiRequestDialog`); after `Send`,
`RewriteDialog` shows the original beside the rewrite, and only `Accept` puts it into the note.

- **What is sent** (`AiRewrite.RequestText`): fixed English instructions for the kind, then the selection as Markdown, unsaved
  edits included, with 8,192 reply tokens. No other text of the note, nor its name, is in the request; the preview names the
  note as the source.
- **Refused**, with the reason in the status bar and no preview: everything the layer refuses. For a sensitive note neither
  its text nor the selection is read from the editor. The layer knows the saved note and the text to send, so
  `Main.RewriteProblem` adds what it can't see: a `#private` typed elsewhere in the note and not saved yet. It also refuses a
  selection over `AiRewrite.MaxPassageLength` (10,000 characters of Markdown), whose rewrite might not fit the reply.
- **The reply** (`AiRewrite.Read`) is cleaned (`SafeText`). A marker the app acts on goes when the selection holds none of its
  kind: a task marker, `!d`, `?d`, an attribute's `::`, `[=>`, the `!` of an image; the `#` of `#private` always goes, also
  straight behind a quote sign and in code. Otherwise code between fences in the first column stays as it is, except a `!d`
  or `?d` of a kind the selection holds neither in its text nor in its code. One held only in the selection's code stays
  only in code, and in code that `DecisionParser` reads as text (it knows no `~~~`, and every line that starts with three
  backticks opens or closes a block for it) only when it stood in such code. From an indented or quoted fence on, which the editor and
  the app may read differently, code counts as text, in the selection too, where a task marker without a bullet then
  counts as held. A reply equal to the selection stays as it is. What is shown is what goes into the note. A reply with nothing left closes the dialog
  with `Main.RewriteUnreadableText`, a failed request with its reason.
- **Accept** replaces the selection in the editor, and it is saved like typed text. When another note is open by then, or the
  editor refuses (another text is selected, or text outside the selection would change), nothing changes and the dialog
  stays open and says why.
- **Cancel** (and Esc) changes nothing at any stage. While Claude writes it drops the reply, whose cost still counts. The
  focus goes back to the text.
- **The switch.** `NoteEditor.LoadRewriteAsync` tells the editor whether AI is on (`DesktopState.AiOn`: `settings.json` only,
  unreadable is off) after every mount, and `Main` runs it for both panes when Settings was left.

## Settings

The `AI` section holds, in this order:

- `Use AI in this graph`: `ai.enabled` in the graph's `settings.json`, off by default.
- The model, also per graph (`ai.model`): Sonnet 5.6 (`claude-sonnet-5-6`, the default), Opus 5.6 (`claude-opus-5-6`)
  or Haiku 5.5 (`claude-haiku-5-5`). Opus 5.6 needs 30-day data retention at Anthropic, which standard accounts have.
- The monthly budget (`ai.budget`): $0 to $10,000 with at most 2 decimals, `.` or `,` as the decimal sign. A graph that has
  none stored has $5, and turning AI on stores 5 then. Below it: what is left this month, or in red why no request can go
  out.
- The prices per million input and output tokens (`ai.prices`), per graph too: more than $0 up to $1,000 with at most 4
  decimals. `Save prices` saves all or none and stores only those that differ from the filled-in ones
  (`AiPriceList.Defaults`): Sonnet 5.6 2/10, Opus 5.6 4/20, Haiku 5.5 0.10/0.50, and Haiku 5.5 over 100,000 input tokens
  0.50/2.50. A new price counts for later requests only; no log line changes. A stored budget or price that isn't valid
  is never replaced by a default: the user saves it again.
- The Claude API key, one for all graphs, only in the system's key store: the Mac Keychain item `Context Claude API key`
  or the Windows credential `Context/ClaudeApiKey`, by the rules of the Azure DevOps token. It is never shown again. A
  system without a key store (Linux) has no AI, and the section says so.
- `Send test request`: asks, then sends `Reply with the word OK.` The rest of Settings stays usable meanwhile.
  Closing Settings doesn't stop it: the status bar still says how it ended, and Settings opened again shows it running
  (`DesktopState.AiTest`).

## The log

A request that was sent and failed adds one line to `<app folder>/.logs/ai.log` (`AiLog.cs`): the UTC time and the fixed
reason. Refusals, cancels and successes add nothing. It never holds the key, a request, a note name, a reply or a server
text. The file follows the rules of `notify.log` ([desktop-features.md](desktop-features.md)).
