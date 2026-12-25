# The Controller tool and AI Menu's assistant protocol

The **Controller** is FloatingTools' fifth tool. You type an instruction such as "dock left", "make it larger" or "עגון שמאלה, מצב כהה ופתח את לוח שנה". FloatingTools hands it to Adaptive AI Menu, and AI Menu carries it out through FloatingTools' own Controller endpoint ([controller-protocol.md](controller-protocol.md)). The Controller tool is a lightweight client. AI Menu owns the provider, credentials, model, validation, turn lifecycle, receipts and Undo. FloatingTools has no second assistant and no second AI configuration for it.

This page describes the tool, the reverse protocol (FloatingTools → AI Menu) and the trust boundary. AI Menu's copy of the specification is its `docs/assistant-protocol.md`, and both test suites check the same golden fixture.

## Using it

- **Where.** The Controller is a normal tool. In the default order it is first: Controller, Translation, Notes, Quick Chat, Calendar. Ctrl+1 opens it, and it takes part in the header arrows, Alt+PageUp/PageDown, Alt+Q, the tool menu, the toolbar strip, and Settings → Tool order (drag and drop, Undo/Redo). An existing saved order keeps its four tools in place, with Controller added first. See [navigation-and-shortcuts.md](navigation-and-shortcuts.md).
- **Writing.** One instruction at a time, up to 2,000 characters. Enter sends; Shift+Enter starts a new line. While AI Menu works, the status line shows "AI Menu is working…" and then "Applying in FloatingTools…", and ■ stops the instruction. A change that FloatingTools already made stays made, and the receipt says so.
- **Floating.** The composer can float, and a draft from either floating composer can be sent to the Controller. It is the same instruction submission with the same approvals; see [quick-chat-floating-composer.md](quick-chat-floating-composer.md).
- **Answers.** Each instruction gets one short entry:
  - a receipt that says what is now true, such as "FloatingTools is docked left · FloatingTools appearance: Dark · Calendar is open in FloatingTools", with **Undo** when something can be put back;
  - a question with choices, where choosing one sends it as the next instruction;
  - an **approval card** when a step needs your permission first (see below);
  - or a plain explanation (not available here, AI Menu not running, nothing changed).
  The text is plain: nothing AI Menu sends is rendered as markup or links. A Hebrew line that opens with "FloatingTools" is still laid out right to left.
- **Undo.** It puts back the changes that were applied, newest first. A setting you changed by hand since is never overwritten: that put-back is refused, and the older ones stay available on the same Undo. Undo never promises an all-or-nothing rollback.
- **Switching tools.** The conversation, the draft and an instruction in progress belong to the app, not to the view. Opening Notes and coming back shows them unchanged, and the result of an instruction that finished meanwhile is already there.
- **New conversation** (`+` in the header) clears the conversation on both sides between instructions.
- **Approvals.** When an instruction includes a step that asks first (by default: adding to a note or the calendar, Quick Chat and Translation drafts, and every translation), FloatingTools brings the Controller forward and shows one card for the whole instruction, before anything runs. It lists each step in plain words with the text it would add or send. **Allow once** runs it; **Always allow** also stops asking for those kinds of steps from this AI Menu (never for sending text to a provider); **Deny** runs nothing. Only your own press on the button counts, and an unanswered card is declined after 60 seconds. Afterwards the tool or page you were on comes back. The rules and how to change or revoke them are in [controller-permissions.md](controller-permissions.md).
- **Copying.** Point at a message (or Tab to its copy button) and the copy button appears; right-click a message for **Copy**, **Copy conversation** or **Select messages**. In selection mode each message has a check box, and a floating bar shows the count with **Select all**, **Copy selected** and **Done**; it floats over the conversation, so nothing moves. Ctrl+A selects every message and Ctrl+C copies the selection while the conversation has focus (in the composer they keep their usual text meaning); Esc leaves selection mode. Copies are taken from the conversation's own message list, oldest first, each message labelled by who wrote it ("Me:" / "אני:" and "AI Menu:"), with Hebrew and mixed text kept as written; a copy is always the exact messages, never a summary.
- **Add to Notes.** The same menu offers **Add to Notes** (one message), **Add conversation to Notes**, and in selection mode **Add selected to Notes**. They open the shared Notes destination picker used by the other tools (a new note, or the end of a note you pick). The messages go in as written: AI Menu's answers keep their formatting (headings, lists, bold, formulas) through the same Markdown import Notes uses, and your own instructions are always plain text, so a "*" or "#" you typed stays a character. Nothing is sent to an AI provider to copy or transfer the conversation.
- **From an instruction.** You can also ask: "copy your last answer", "copy this whole conversation", "put this conversation in a new note", "add your last answer to my last note". AI Menu sends only which messages (all, the last answer, or the ones you selected) and where; FloatingTools takes the text from its own list. Copying runs without asking; adding to a note asks first by default and the card shows the exact text. A summary is different: ask for one and AI Menu writes it with a normal note step, saying it is a summary.
- **Formatted answers.** AI Menu's answers are shown with the same Markdown renderer as Quick Chat (with formulas). Your instructions are shown as plain text.
- **When AI Menu could not make a valid action.** If AI Menu's own check refuses the plan it wrote (after one chance to correct it), the Controller says so: "AI Menu couldn't turn that into a valid FloatingTools action, so nothing was sent or changed." That is different from FloatingTools refusing a step (not allowed, declined, no last note, the day is full…), which is reported with its own reason, and from AI Menu being unavailable.

### When AI Menu is not available

| Situation | What the Controller shows | Recovery |
|---|---|---|
| AI Menu is not running, or its FloatingTools access is off (both look the same from here: nothing is listening) | "AI Menu isn't running, or FloatingTools access is off in AI Menu. Start AI Menu, turn on Settings → FloatingTools there, then select Retry." | **Open AI Menu** (below), or start it yourself and select **Retry** |
| AI Menu runs, but has not allowed this FloatingTools | "AI Menu hasn't allowed this FloatingTools yet. In AI Menu, open Settings → FloatingTools and select Allow, then select Retry here." An instruction sent then gets "Not sent: AI Menu hasn't allowed this FloatingTools." | Allow it in AI Menu's Settings (only there), then **Retry** |
| Too many instructions in a short time (AI Menu allows 10 a minute and 120 an hour) | "AI Menu is pausing instructions from FloatingTools: too many were sent in a short time. Try again in a minute." | Wait, then send again |
| AI Menu is starting or closing | "AI Menu is starting or closing. Try again in a moment." | **Retry** |
| AI Menu control is Off in FloatingTools | "AI Menu control is off in FloatingTools, so AI Menu can't change anything." | **Turn on AI Menu control**: your click, the same switch as Settings → Application |
| The two apps speak different protocol versions | "This AI Menu version doesn't match this FloatingTools. Update both apps." | Update both apps |

An instruction that never reached AI Menu goes back into the composer, so nothing you typed is lost. The same applies to an instruction AI Menu refused before running anything (not allowed, access off, too many), and an Undo refused that way keeps its handle. An instruction that reached AI Menu but got no answer is reported as "may or may not have happened" and is **never sent again** automatically.

### Open AI Menu

While AI Menu does not answer, the recovery strip offers **Open AI Menu** beside **Retry**. It runs only on that click: showing the tool, Retry and sending an instruction never start anything.

- The click first checks again, so an AI Menu started by hand just connects.
- The only program it can start is the one you paired (Settings → AI Menu control): a local `.exe` path, with no arguments and no search for another. The same Windows checks as a double-click apply.
- Nothing paired, or a path that is not a local `.exe` or no longer exists: nothing is started; the strip says what to do and links to the pairing setting.
- That program already running in your Windows session: nothing is started; turn on Settings → FloatingTools in AI Menu.
- Windows refuses the start: the strip shows its reason. Try again, or start AI Menu yourself.
- After a start, FloatingTools checks every half second for up to 30 seconds through the ordinary path: pairing before anything is sent, then AI Menu's access answer and protocol version. AI Menu's own connection back is checked as always. The click pairs, allows and turns on nothing, and the text in the composer is not sent.

It is not a Controller operation: AI Menu cannot ask for it (there is no AI Menu to ask while it is closed, and the protocol starts no programs). Starting AI Menu with Windows, or automatically, is not offered.

## Origin and target

- **Origin by place, never by payload.** Every instruction that arrives on AI Menu's assistant endpoint is a Controller-origin turn because of *where* it arrived. The request has no origin, target or approval field, and an unknown property is refused. The model, a pasted document or OCR text cannot claim a different origin.
- **FloatingTools is the default target.** "dock left" and "make it larger" (and "עגון שמאלה", "תגדיל את זה") change FloatingTools without a "which app?" question.
- **Another app stays out of scope.** A Controller turn is offered only FloatingTools' state and control tools, a clarification and the "not available" answer. AI Menu's own body tools are not offered, and the validator refuses them. If your own words name only AI Menu ("make AI Menu dark"), nothing is changed and the Controller says to use AI Menu itself. A model's statement about the target is never evidence.
- **AI Menu itself** (its own window, not the Controller) keeps self-control. A request that either app could take, typed there while FloatingTools is running and naming neither app, asks which app before changing anything.

## Several changes in one instruction

AI Menu proposes the complete plan of at most three changes, then validates the whole plan before anything runs. An invalid plan or more than three changes is refused and nothing is sent; AI Menu tells the model exactly which value to change (for example "open_note with note last_opened takes no title") and it may correct the plan once. A read and an absolute change in the same answer are allowed: the read runs first. A change that depends on what the read shows (a position, the tool open now) must wait for the read. FloatingTools then runs the plan as one `batch.run`: in order, checking each step's real result and stopping at the first that does not succeed. The receipt is one entry and reports partial completion plainly: each step that ran with its result, then "… 2 of 3 steps done; the rest were not run." Nothing is retried. Undo restores only the steps that were applied.

## What the Controller cannot do

These are not in the protocol (or not available), so a request for them is answered "not available here" and nothing is sent:

- read notes, chats, translations, OCR results or calendar entries (note and calendar reads exist but are unavailable until their real-provider evaluation);
- delete or export anything;
- send anything to an AI provider other than a translation you approve;
- open files or paths, run commands or code, or automate the desktop;
- see or change keys, credentials, Controller access or its own permissions;
- see the screen: it knows FloatingTools only from what FloatingTools reports, and reads that again before saying what is open or set;
- history steps that would delete (Redo of an item deletion).

AI Menu does not add unrelated data to a Controller turn: no screen context, no memory and no AI Menu conversation. The provider receives the Controller's own short conversation and FloatingTools' typed state, which has no content fields.

## Assistant protocol, version 1 (`aimenu.assistant`)

- **Endpoint.** A local named pipe `AiMenu.Assistant-{H}`, hosted by AI Menu while it runs and its Settings → FloatingTools access is on (off by default). `H` is computed as for FloatingTools' own endpoint: the first 16 upper-case hex characters of SHA-256 over UTF-8 `SID`, or `SID:scope` when `FLOATINGTOOLS_DATA_ROOT` is set. A test FloatingTools on an isolated data folder therefore reaches only a test AI Menu on the same folder.
- **Access.** AI Menu creates the pipe for the current user only, refuses remote clients and denies the network. FloatingTools connects with `PipeOptions.CurrentUserOnly`. Before running anything, AI Menu checks the connected program as Windows reports it: only the FloatingTools executable the owner allowed in AI Menu's Settings may send instructions. Its answers before running anything use these codes (version 1 unchanged): `unavailable`/`integration_off`, `refused`/`unknown_client`, `refused`/`client_not_allowed`, `busy`/`rate_limited`, `invalid_input`/`duplicate_request`. FloatingTools sends a new request id every time, so it never meets `duplicate_request`.
- **Framing.** One request per connection: a 4-byte little-endian length and UTF-8 JSON, then one answer of the same form. Requests are at most 16 KiB, answers at most 64 KiB, with JSON depth at most 8. Properties are snake_case, enums are exact, and unknown or duplicated properties are refused.
- **Time limits.**
  - The client waits 600 ms to connect. A failure is "not running", and nothing was sent.
  - `submit` is answered within 140 s (the turn's 120 s limit plus FloatingTools' answers); the client waits 150 s.
  - The other operations wait 10 s.
  - Any failure after connecting is an unknown outcome and is never resent.
- **Operations.**

| Operation | Arguments | Answer |
|---|---|---|
| `hello` | `{}` | App, version, supported protocol versions, operations, `ready` |
| `submit` | `text` (1–2,000 characters), `ui_language` (`en`, `he`) | `status`, and `answer`, `clarification` (`question`, `options`) or `receipt` (`text`, `outcome`, `undo_id`, `steps`) |
| `cancel` | `target_request_id` | Stops that instruction if it is still running |
| `undo` | `undo_id`, `ui_language` | A receipt with `undone` or `partially_undone` |
| `conversation.reset` | `{}` | Starts a new Controller conversation (only between instructions) |

- **Statuses.** `completed`, `clarification`, `refused`, `failed`, `busy`, `unavailable`, `cancelled`, `invalid_input`, `unsupported_operation`, `unsupported_version`.
- **Receipt outcomes.** `applied`, `partial`, `not_applied`, `unknown`, `undone`, `partially_undone`.
- **Strict answers.** The client accepts only an answer with the same protocol, version and request id, and text within 4,000 characters. Anything else is `invalid_response`, treated as an unknown outcome.
- **Versioning.** A different version is refused with `unsupported_version` in the version it named. The Controller shows the version-mismatch recovery.
- **Not blocking.** All client I/O is asynchronous. While AI Menu works on an instruction, it calls back into FloatingTools' Controller endpoint, which runs on FloatingTools' UI thread, so the UI thread is never held waiting for AI Menu. The real two-process test depends on this: it would deadlock otherwise.

## Trust boundary

The two pipes admit **the same Windows user on the same computer**. On top of that, AI Menu's endpoint, whose instructions can cost money at the AI provider, admits only the program the owner allowed:

| Layer | Stops | Does not stop |
|---|---|---|
| Pipe ACL plus `PipeOptions.CurrentUserOnly`, remote clients refused | Other users, other computers, the network | Any program running as you. These identify the *user*, not the program. |
| AI Menu's Settings → FloatingTools: off by default, then only the allowed FloatingTools executable, as Windows reports the connected process | Scripts and other programs connecting directly, programs in another logon session, a FloatingTools you did not allow | A program running as you that starts or drives the allowed FloatingTools (UI Automation, synthetic input), replaces its files or injects into it. FloatingTools is unsigned, so there is no publisher to check. |
| 10 instructions a minute, 120 an hour; reused request ids refused | Silent, unbounded spending and replays | Spending up to those limits |
| Approval only in the owning app's UI | A field, model output, OCR or document text, or an answer's text counting as your approval | — |

A secret shared by the two apps would not help against such a program: anything FloatingTools can read, a program running as you can read too. Turn FloatingTools access off in AI Menu when you are not using the Controller.

FloatingTools' own Controller endpoint (AI Menu → FloatingTools) still admits any program running as you while AI Menu control is on, for reversible, non-sensitive changes. Since protocol version 3, anything that creates items or sends text runs only for the AI Menu process answering your current Controller instruction (Windows reports the process on both pipes) and, by default, after your approval in the Controller tool. See [controller-permissions.md](controller-permissions.md).

**Status of the prerequisites for sensitive operations** (content access, deletion, provider sends):

1. **Stronger peer authentication** on both endpoints, for example Authenticode verification of the connected process's executable against a pinned publisher, once both apps are signed. **Not met:** both apps are unsigned. This is why content disclosure stays unavailable and deleting is not offered.
2. **Approval in the acting app's own UI.** The owner approves each sensitive request in the window of the app that owns the data. Approval is never carried as a protocol field. **Met** in version 3. The approval card refuses clicks raised by code or UI Automation, and each approval is bound to the request, its parameters, the peer, the instruction and the permission table, and checked again before every step. That is not proof a person pressed the button: input synthesized by a program running as you passes.
3. **Least data.** Per-request scopes, size limits and redaction for any content that leaves its app, and a record of what was shared. **Partly met:** per-category scopes, size limits (4,000 characters, 50 events, 12 KB to the model), content marked as untrusted; no shared-content record yet, because nothing is shared.
4. **A new protocol version**, with these rules in the golden fixtures and a failing test for each. **Met:** version 3 (and every later one).

Item creation and translation run with the instruction binding and approvals; content reading and deleting do not run.

## Implementation

| Part | File |
|---|---|
| Client: framing, strict parsing, unavailable vs unknown outcome, no resend | `Services/Controller/AiMenuAssistantClient.cs` (`AiMenuAssistantPipeClient`; `DisconnectedAiMenuAssistant` for panels built without the app) |
| State: conversation, draft, running instruction, availability, Undo handles | `ViewModels/ControllerToolViewModel.cs` (owned by the app, shared by every panel) |
| View | `Views/ControllerToolView.xaml(.cs)`: shared tool header, scroll viewer, action buttons, composer surface and text box, with grouped text history and mixed-direction input |
| Fifth tool | `Models/ToolId.cs`, `Services/Navigation/ToolOrder.cs` (order, migration), `Services/Shortcuts/ShortcutCatalog.cs`, `Views/PanelWindow.xaml(.cs)` (tile, lazy host), `Views/ToolbarWindow.xaml(.cs)` (strip tile, five-tile layout) |
| Wiring | `App.xaml.cs`: one view model, its language, and Controller activity shown on the status line |

Tests:

- `tests/FloatingTools.Tests/Services/Controller/AiMenuAssistantClientTests.cs`: the shared fixture (pinned hash), pipe names, strict answers, and real-pipe cases: not running, connection lost, wrong id, cancel, version refusal.
- `tests/FloatingTools.Tests/ViewModels/ControllerToolViewModelTests.cs`: availability and recovery, AI Menu's access answers (not allowed, access off, too many: the instruction kept, an Undo handle kept), one instruction at a time, Stop, partial receipts, unknown outcomes never resent, clarification choices, other-app refusal, Undo with partial results, language and direction.
- `tests/FloatingTools.Tests/Views/PanelVisibilityRuntimeTests.Controller.cs`: lazy creation on first show, recovery shown, header, focus back to the composer after a used button, and the draft kept across tool switches.
- Navigation, shortcuts, tool strip and settings tests cover the five-tool order and migration.
- `tests/FloatingTools.Tests/Services/Controller/ControllerDispatcherPermissionTests.cs`: capabilities, settings reads without secrets, the instruction binding (same process only), Allow once and Always allow (bound to one AI Menu path; never for sending), the stage gate, a denied step refusing the whole batch, the approval shown before any step and the view restored after, translate-then-append, note matching, shortcuts with guarded Undo, calendar dates, and the shortcut answer staying under AI Menu's 12 KB limit.
- `tests/FloatingTools.Tests/Views/ControllerToolViewRuntimeTests.cs`: approvals answered only by a WPF input-sequence press (code, UI Automation Invoke and commands refused; an early press ignored), in Light and Dark, English and Hebrew; copying one message or chosen messages with the shared controls and a floating selection bar. The press in these tests is synthesized: it shows that the guard accepts input-system presses and refuses the rest, not that a person pressed it.
- `tests/FloatingTools.Tests/Services/Controller/ControllerDispatcherTests.Authorization.cs`: receipts (single use, stale after an owner change, other program, forged); revocation and instruction end between steps; cancellation reaching the running step; Always allow refused after the instruction or table changed; the full external payload and the bound route; the note-lookup limit.


AI Menu's explicit tests `ControllerToolWithRealFloatingTools_English` and `_Hebrew` run the real FloatingTools Release build on an isolated data folder against AI Menu's real assistant endpoint (Demo provider). They drive the Controller tool through UI Automation, with no keyboard or mouse; see AI Menu's `docs/floatingtools-controller.md`.
