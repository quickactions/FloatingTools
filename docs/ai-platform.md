# AI platform

How Translation, word hover, Notes AI actions and Quick Chat reach an AI provider: one routing layer, one key store, one client. For the overall application structure see the [README](../README.md).

## Shape

```mermaid
flowchart LR
    subgraph Tools
        TR[Translation<br/>AiTranslationService]
        HV[Word hover]
        NA[Notes AI<br/>AiNoteService]
        QC[Quick Chat<br/>QuickChatAiService]
    end
    TR & HV & NA & QC --> CL[AiClient<br/>readiness, limits, retry, usage]
    RT[AiRouting<br/>settings → provider + model] --> CL
    VA[AiCredentialVault<br/>one DPAPI file per provider] --> CL
    MC[AiModelCatalog<br/>known + refreshed models] --> CL
    CL --> OA[OpenAI<br/>Responses API]
    CL --> AN[Anthropic<br/>Messages API]
    CL --> GE[Gemini<br/>generateContent]
```

Tools never talk to a provider directly. They build a provider-neutral `AiRequest` (instructions, messages, optional images, optional JSON schema, output limit, reasoning effort) and the client sends it through the adapter of the provider the route names. Prompts, output schemas and the validation of each tool's results are unchanged by the platform; only the transport moved.

## Providers

| Provider | Endpoint | Authentication | Structured output | Streaming |
|---|---|---|---|---|
| OpenAI | `https://api.openai.com/v1/responses` | `Authorization: Bearer` | strict `json_schema` | SSE |
| Anthropic | `https://api.anthropic.com/v1/messages` (`anthropic-version: 2026-10-21`) | `x-api-key` | `output_config.format` | SSE |
| Gemini | `https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent` / `:streamGenerateContent?alt=sse` | `x-goog-api-key` header | `responseJsonSchema` | SSE |

Only these three providers and only their public endpoints are supported: there is no local hosting, custom base URL or plugin mechanism. Reasoning or effort parameters are sent only to models documented to accept them; temperature is not sent.

The model list for each provider starts from a short known list (marked legacy where a model is kept only for existing settings). **Refresh list** in Settings → AI asks the provider for its current models (a free metadata request, made only on that click) and keeps the result in `ai-models.json`, at most 200 per provider. A model identifier can also be typed; it is checked for form (letters, digits, `. _ - : /`, no `..`) and the provider decides whether it exists. Gemini's `models/` prefix is removed.

Images are sent only to models known to accept them. A model whose capabilities are unknown (typed or listed without details) is treated as text-only, and Quick Chat says so instead of sending.

## Routing

Settings hold one application default (provider and model) and an optional override per purpose:

| Purpose | Used by |
|---|---|
| Quick Chat | Quick Chat answers |
| Translation | Translation and alternatives |
| Hover | Word meanings on hover |
| Notes editing | Rewrite, Correct, Translate in Notes |
| Notes formula | Formula from text in Notes |
| Notes other | Notes "Other" instructions |

A purpose without an override uses the application default, so changing the default moves every inherited tool. An override names its own provider and model and is not affected by the default. The same selector appears in Settings → AI (Model per tool) and in a tool's own settings page; both write the same setting. A request always goes to the provider its route names. If that provider has no key the request is refused with a message saying which key is missing; it is never sent to another provider instead.

**Upgrade.** Settings written before the platform had one OpenAI model per tool. On first start they are migrated once (`ConfigurationVersion` 2): the default becomes OpenAI with the earlier application model, and a tool whose model differed is kept as an OpenAI override for that tool. Hover takes Translation's earlier model; the Notes purposes take Quick Chat's. A legacy model kept this way is shown as the current value and cannot be chosen again once something else is selected.

## Keys

- One key per provider, each in its own file under `%LocalAppData%\FloatingTools` (`openai-key.dat`, `anthropic-key.dat`, `gemini-key.dat`), encrypted with Windows DPAPI for the current user. Keys are never written to `settings.json`, logs, conversation files, usage records or operation results.
- A key is decrypted once per session and kept in memory; nothing is created on disk until a key is saved.
- Settings show only whether a key exists and its last four characters (`••••abcd`), and only for keys of at least 12 characters.
- `OPENAI_API_KEY` is used for OpenAI when no OpenAI key is saved. No environment variable is read for the other providers.
- **Upgrade.** Earlier builds could keep a separate Translation or Quick Chat OpenAI key. When there is no application OpenAI key yet, the first readable one becomes it. The old files are left in place (an older build still reads them) and an existing key is never overwritten.
- **Test** sends one metadata request (`GET models/{model}`) for the model in use with that provider. It runs only when the button is pressed; nothing is tested at start-up or when a key is saved.

## Requests

| Limit | Value |
|---|---|
| Non-streamed request (Translation, hover, Notes AI) | 60 s |
| Streamed reply, time with nothing arriving | 90 s (the whole reply may take longer) |
| Connection test | 20 s |
| Open requests per provider | 4 (more wait their turn) |

**Retry rule.** A non-streamed request is retried at most once, and only when the provider rejected it before doing any work: a connection that never opened (after 500 ms), or 429/503/529 with a `Retry-After` of 2 s or less. A 500, 502 or 504, a timeout or a reply that ended early is reported, not retried, because the provider may already have produced (and billed) an answer. A streamed reply is never retried automatically; Quick Chat offers **Retry** and **Regenerate** instead. Notes AI results are offered for the user to apply, so a retry can never apply an edit twice.

Cancellation reaches the HTTP request. Closing the application cancels requests in flight. Translation keeps bounded caches of results (256) and alternatives (128) and joins identical requests already in flight; a stale result for text that has since changed is discarded. Quick Chat messages are not cached; only the base64 form of the last 12 attached images is kept, to avoid re-encoding them on every turn.

## Quick Chat

- **Conversations.** `%LocalAppData%\FloatingTools\quickchat\index.json` lists conversations (title, time, message count, unsent draft); each conversation is `{id}.json` in the format the single `quickchat.json` always had. The first start after the upgrade moves the existing conversation into the list and leaves `quickchat.json` untouched. An index written by a newer build is never overwritten; a damaged index is rebuilt from the conversation files. New chat keeps the previous conversation; an empty chat is not listed. Deleting a conversation (after a confirmation) removes its file and its images.
- **Streaming.** Text is published to the view at most every 50 ms and saved at most every 500 ms while it streams. **Stop** keeps what arrived and marks it interrupted. The view follows new text only while it is scrolled to the end; scrolling up stops following and shows **Scroll to latest**.
- **Editing.** A sent question can be edited and asked again (later messages are replaced). The latest answer can be regenerated. Neither is possible while an answer is streaming.
- **Context budget.** Each turn sends at most the 60 most recent messages and about 200,000 characters of history. The newest question is always sent; older messages that do not fit are left out and the answer says how many. Failed and interrupted answers are not sent back. Images are resent for the last 3 turns that had them, only to an image-capable model; earlier ones are replaced by a short note.
- **Rendering.** Answers are Markdown (headings, lists, quotes, tables, code, links) with `$…$`, `$$…$$`, `\(…\)` and `\[…\]` math drawn by WpfMath through the Notes renderer and its `LatexCompatibility` layer. That layer spells common commands WpfMath lacks (spaces such as `\ ` and `~`, `\lvert`, `\dots`, `\operatorname`, `\implies`, `\displaystyle`…) in forms it can draw, without changing the source. A formula that still cannot be drawn is shown as its source. HTML is shown as text, images in answers are never downloaded, links open in the browser only when clicked and only for `http`/`https`. Code is shown as written, left to right, with its own Copy, and is never run. Each paragraph reads right to left when it starts with Hebrew or is mostly Hebrew. While an answer streams only the changed blocks are rebuilt. Questions are shown as typed.
- **Context.** Quick Chat sends only what is in the conversation. It never adds notes, translations or other tools' content on its own.

## Moving text between tools

From an answer (or a selection in it): **Copy**, **Add to Notes** and **Translate** (the text is placed in the Translation composer; nothing is translated until the user sends it). Text moved into Quick Chat from another tool becomes a draft; Quick Chat never sends it by itself.

**Add to Notes** opens a small menu with two choices: the note opened last (shown by its title, disabled when there is none, or when Notes cannot be changed) and **New note**. Closing the menu changes nothing, and no note is created before a choice. Added content goes at the end of the chosen note; nothing in it is replaced. The addition is one Undo step in Notes and is saved at once. A note deleted in the meantime is not recreated. The last opened note is the saved note opened most recently. When the open note is temporary, it is the one opened before it. An answer is read as Markdown with the importer's compact mode: blocks are separate paragraphs without the blank paragraph a file import puts between them, and leading and trailing empty lines are dropped. A table in the answer becomes a Notes table (header row, formatting and formulas in its cells), between the paragraphs around it; one past the Notes table limits stays readable text. Translation and recognized text use the same menu (`NotesDestinationMenu`, `NotesDestinationSource`) but stay plain text, so a "$" in them is never read as a formula.

The menu is a floating overlay anchored to the button that opened it (`AnchoredMenu`): it pushes nothing aside, and the button shows an open state (`InteractionState.IsMenuOpen`) until the menu closes. That also covers a choice, an outside click, Escape, or the button leaving the screen (its panel hidden, the conversation switched, the answer removed). An answer's actions row is shown while the pointer is over the answer or while its menu is open, so the menu never loses its origin.

**Copying.** Ctrl+C, the context menu's **Copy** and dragging a selection out give each formula as its LaTeX source in reading order: `$…$` inline, `$$…$$` on a line of its own for display math, also when the formula is shown as source because it cannot be drawn. Prose-only selections use the normal copy. With formulas, the clipboard also holds the Notes format, so a paste into a note gives editable formulas. A formula Notes cannot draw arrives as its source text. **Tables** paste into a note as tables: copying selected cells (two or more), or an answer that holds a table with its **Copy** button, also puts the answer's Markdown on the clipboard in the Notes format. The plain text and other formats are unchanged. Selected cells arrive with the first selected row as the header row. Pasted into a table cell, they stay text (tables do not nest). **Add selection to Notes** keeps selected cells as a table too.

## Operations

`AiOperations` and `QuickChatOperations` (in `Services/Operations`) are validated paths shared by the GUI and future Controller operations. The first Controller batch ([controller.md](controller.md)) does not expose them: AI Menu cannot send anything to an AI provider through FloatingTools and never uses FloatingTools' keys.

| Operation | Notes |
|---|---|
| Routes, Providers | Route and readiness per purpose; whether each provider has a key and where it came from. Never key material. |
| SelectModel | The default or one purpose; saved like Settings and rolled back if saving fails. |
| Quick Chat State | Generating or not, conversation and message counts. Never message or draft text. |
| Open, CreateConversation, PrepareDraft | PrepareDraft fills the composer and sends nothing. |
| Send | Refused unless the caller states the user approved that exact text. |
| Cancel | Stops the current answer. |

Model output is never interpreted as an instruction to run an operation.

## Usage

Settings → AI → Usage lists this session's requests per provider and model: request count, the input (and cached input) and output token counts the providers reported, how many requests came back without counts, and the last request's tool, duration and outcome. The log holds the last 200 requests in memory only; it records no request or reply content. Costs are not shown: prices differ by account and change, so the application does not estimate them.

## Privacy

Request content goes only to the provider of the tool's route, using that provider's key. OpenAI requests are sent with `store: false`, so responses are not kept for later retrieval through the API. This does not change a provider's own retention or abuse-monitoring policies, which apply as described in each provider's terms; FloatingTools makes no claim that provider-side retention is disabled.

## Tests

Provider behaviour is tested with recorded request and response fixtures for each adapter and with fakes for the client, credentials and services. Automated tests never use a real provider key and never make a paid request.
