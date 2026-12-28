# AI requests

Read this before you build a feature that sends anything to an AI, or change the `AI` section of Settings (job 1087).

Context can send text to Claude, Anthropic's AI service. It is off in every graph until the user turns it on there, and
no request leaves the computer until the user has seen its exact text and model and pressed `Send`.

## The layer

Every AI feature goes through `AiRequests` (Core, one per graph, `DesktopState.Ai`). Nothing else sends to an AI.

1. Build an `AiRequest`: the feature's name, the text, the most reply tokens, and **every note the text came from**.
   `AiRequest.WithoutNotes` is only for a text with nothing of a note in it (the test request). Thinking counts towards
   the reply tokens, so even a one-word reply needs about 1,024.
2. `DesktopState.PrepareAi` gives an `AiPreview` to ask about, or the reason it can't be sent. It sends nothing.
3. Show `AiRequestDialog` with the preview (as `AskedAiRequest`). It shows the feature, the model, the note names and
   the whole text, and its `Send` gives the `Confirmation`.
4. `DesktopActions.SendAiRequest(confirmation, preview)` checks the switch, the notes and the key again and sends the
   preview once. A second call sends nothing, nor does a preview the layer didn't make: the `AiPreview` constructor is
   open to the app's own code, so this check, not the type, guards it. The call doesn't hold the busy flag of the other
   actions. The `AiResult` holds a refusal (nothing was sent) or a reply; `DesktopText.AiRefusalText` and
   `AiFailureText` are their texts.

**Refused, never shortened:** AI off, `settings.json` unreadable, no key store or key, a blank text, more than 200,000
characters, a sealed note (`.ctxs`), a note that is `#private` or sits under one, a note that can't be read or is
gone, and a text with `#private` in it (a tag just typed is not in the saved note yet). While AI is off neither the key
store nor a note is read.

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

## Settings

The `AI` section holds, in this order:

- `Use AI in this graph`: `ai.enabled` in the graph's `settings.json`, off by default.
- The model, also per graph (`ai.model`): Sonnet 5.6 (`claude-sonnet-5-6`, the default), Opus 5.6 (`claude-opus-5-6`)
  or Haiku 5.5 (`claude-haiku-5-5`). Opus 5.6 needs 30-day data retention at Anthropic, which standard accounts have.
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
