# Controller permissions

Which Controller operations (see [controller-protocol.md](controller-protocol.md)) run, ask the owner first, or are refused. FloatingTools decides this itself, from the owner's settings and the owner's own answers in FloatingTools' UI. Nothing that arrives over the pipe can change it: not a request, not AI Menu's model output, and not text from a note, a document, OCR or a web page. AI Menu asks; FloatingTools decides.

Code: `src/FloatingTools.App/Services/Controller/ControllerPermissions.cs` (policies, the instruction scope and approvals) and `ControllerDispatcher.cs` (enforcement before anything runs).

## Categories

Every operation has one category (`ControllerOperations.Category`). `hello`, `state.read` and `capabilities.read` have none: they carry no content and are always answered.

| Category | Operations | Default | Owner can choose | Needs the owner's running instruction |
|---|---|---|---|---|
| App control | navigation, panel, show/hide, pages, `calendar.show_date`, `text_capture.start`, `quick_chat.float_composer` (shows the window; its text is not shared), undo and redo of the tool order | Allow | Allow, Ask, Deny | No |
| Settings read | `settings.read` (languages, shortcuts, AI providers and models; never keys) | Allow | Allow, Ask, Deny | No |
| Settings change | dock, appearance, colour style, panel size, zoom, tool order, `shortcut.set` | Allow | Allow, Ask, Deny | No |
| Local content | `notes.open`, `conversation.copy` (the Controller's own messages to the clipboard) | Allow | Allow, Ask, Deny | Yes |
| Item create | `notes.create`, `notes.append`, `calendar.add_event`, `quick_chat.new_conversation`, `quick_chat.draft`, `translation.prepare`, `conversation.to_note`, and the Undo of the Controller's own content change (with its receipt, below) | Ask | Allow, Ask, Deny | Yes |
| External send | `translation.translate` (sends text to the owner's translation provider) | Ask | Ask, Deny | Yes |
| Content disclosure | `notes.read`, `calendar.read` (gives note or event text to AI Menu, and so to its AI provider) | Unavailable | none | Yes |
| Destructive | nothing: deleting is not an operation | Unavailable | none | Yes |

- **Least privilege.** Opening a note is not reading it: `notes.open` shows the note to the owner and returns nothing. Reading (`notes.read`) is a separate category and is not available yet.
- **Content disclosure is gated.** It stays unavailable until its real-provider evaluation has passed. Nothing in FloatingTools can turn it on: no setting, environment variable or data folder. Only an internal constructor that test code uses can, with synthetic data. A source test checks that no production file mentions the old test switch, and that the app builds its permissions with the public constructor.
- **External send is never always-allowed.** Each send is asked for. "Always allow" in an approval does not include it.
- **Destructive is never available.** There is no delete operation, and an item history's redo (which would delete again) is refused.
- **Undo is split in two.** Undo and redo of the *tool order* are app control. An Undo in a *content* history (Notes, Calendar, Quick Chat, Translation) is item create, needs the owner's running instruction, and needs a **receipt**:
  - FloatingTools returns a receipt (32 random hex characters) with each Controller change that records a step in an item history. The receipt is bound to the exact step that change recorded, as the change returns it, never to whichever step happens to be latest when the change finishes. An owner's change recorded meanwhile (for example while Calendar was opening) never gets a receipt.

  - The receipt is valid only for the AI Menu program it was issued to, in that history, and only while that change is still the latest step there. It is single use and kept in memory only (the 20 most recent).
  - Without a receipt: `receipt_required`. With a receipt that is unknown, used, for another program, or no longer the latest step (for example because the owner made a change after it): `receipt_stale`, and nothing changes.
  - So the Controller can only take back its own latest change. It never undoes the owner's work, and it never deletes generically. The owner's own Ctrl+Z, Undo and Redo work as before.
- **Note names stay in FloatingTools.** A plan that names a note by title is resolved inside FloatingTools. AI Menu learns only whether exactly one note matched (`note_not_resolved` otherwise; *not found* and *several* are not distinguished), at most 3 times per instruction (`lookup_limit` after that). The owner sees the precise reason in FloatingTools, and can open the right note there.
- **Settings the Controller can never change.** Its own permissions, Controller access, API keys and credentials, file locations, and any safeguard. No operation exists for them, so no request can reach them.
- **The owner's choices are applied exactly.** A category set to Always allow runs without a card; one set to Ask first shows the card every time, whatever the request is. A refused or failed request never changes a policy, and nothing the model, a note, OCR text or an IPC answer says counts as the owner's approval. A real-use check (Always allow for app control, settings read, settings change and local content; Ask first for item create and external send) is covered by `ControllerDispatcherPermissionTests` ("real-use acceptance").
- **The conversation is copied from FloatingTools' own messages.** `conversation.copy` and `conversation.to_note` take the messages from the Controller's message list at the moment the request runs; the card for `conversation.to_note` shows that exact text. AI Menu sends only the scope, so the transcript never goes to an AI provider to be copied.

## The owner's running instruction

Categories marked "Yes" above run only during an instruction the owner is giving right now, in FloatingTools' Controller tool:

1. When the owner sends an instruction, the Controller tool begins an instruction scope (`ControllerInstructionScope.Begin`).
2. The assistant client connects to AI Menu's assistant pipe and records the process that answers it, as Windows reports it (`GetNamedPipeServerProcessId`).
3. A request on the Controller pipe is covered only while the scope is open, and only when Windows reports the same process ID for it (`Covers(peer)`).
4. When the instruction ends (answered, stopped, failed or timed out), the scope closes. A pending approval is then denied, steps still running are cancelled, and later requests are `denied` / `instruction_required`.

So AI Menu cannot add notes, events or chats, or send text, on its own: not from its quick input, not from its panel, and not between instructions. AI Menu also refuses these actions outside the Controller conversation before sending anything (`BodyActionValidator`).

## Approvals

When any step of a request (or of a whole `batch.run`) is in a category set to Ask, FloatingTools asks the owner **once, before anything runs**:

1. The Controller tool is brought forward if another tool or settings page was showing (`ControllerApprovals.Reveal`).
2. A card in the conversation lists each step in plain words (for example "Add text to the end of "Journal""), with the text it would add or send.
   - **External send:** the card shows the whole text that will be sent, with the provider and model it will go to.
   - **Local copies** (for example a conversation copied into a note): the card shows the first 280 characters, with "showing N of the M characters".
   - The card offers **Allow once**, **Always allow** (only when every category asked for may be always-allowed) and **Deny**.
3. When the card is answered, the previous tool or panel state comes back (`restore`) before any step runs.
4. Declined, unanswered for 60 seconds, or unable to show: `denied` / `approval_declined`, `approval_timeout` or `approval_unavailable`. Nothing runs, and AI Menu reports it in one sentence and never retries.

**What answers an approval.** A button counts only when it received a mouse press (or a Space or Enter key press that is not a repeat) on that same button, within 2 seconds of its click and at least 400 ms after the card appeared. A click raised by code, by UI Automation's Invoke or by a command is ignored. So is a press on one button followed by a click on another. A model's text, a typed "yes" in the conversation, or anything in a note is never an approval.

This guard stops accidental activation and automation that only invokes the button. It does **not** prove that a person pressed it. WPF sees synthesized input (SendInput, or a test's input sequence) the same as physical input, so a program running as you can produce a press that passes. See [Limits](#limits-honest).

**What an approval is bound to.** An answer approves exactly this:
- this request, with its steps and their parameters;
- the AI Menu process and path that asked;
- the owner's instruction that was running (its generation);
- the permission table as it stood (its revision).

For a translation, it also covers the provider and model shown on the card. The binding is checked again after the answer and **before each step runs**:
- If AI Menu control was turned off, the pairing changed or a permission changed in between, the remaining steps stop with `authorization_changed`.
- If the instruction ended, they stop with `instruction_ended`.
- If the translation route changed, they stop with `approval_stale`.
- If the request was cancelled (instruction stopped, owner revoked), the running step receives the cancellation and stops with `cancelled`.

- **Inside a step:** a step that waits (for example while Notes or Calendar opens) checks the same binding again after each wait and immediately before each change it makes: before selecting or creating a note, before moving the calendar, before showing a conversation, and before sending a translation. A revocation or an ended instruction during the wait stops the step there, so nothing later in that step happens. A change the step had already made (for example an event already added) stays and is reported as done.

Steps already done stay done and are reported as done. FloatingTools never claims to recall them. An outcome FloatingTools cannot confirm is reported as unknown and never retried automatically.

**Always allow** stores Allow for those categories, bound to the AI Menu program that asked (its full path, as Windows reports the pipe server). Another AI Menu program, at another path, is asked again. Settings → Application → AI Menu control shows the bound program under Permissions. An Always allow answered after the instruction ended, or after the permission table changed, stores nothing.

## Changing and revoking

Settings → Application → AI Menu control → Permissions has one row per category with its current policy. Unavailable categories show "Off" and offer no choice.

- **Changing a row** takes effect at once: steps of a request still running are re-checked before they run, and stop with `authorization_changed`. A change never silently authorizes more for a request that was already approved.
- **Reset permissions** sets every category back to its default, and forgets which AI Menu program its Always allow choices belong to. The pairing itself stays.
- **Forget AI Menu** removes the pairing; a new AI Menu is served only after you select **Pair** for its path.
- **Pairing, forgetting or turning AI Menu control off** also cancels the steps still running.
- **Turning AI Menu control off** removes the pipe altogether.

AI Menu can read the policies (`capabilities.read`), so it can tell the owner what needs approval. It cannot change them.

## Limits (honest)

These measures stop a confused or manipulated model, injected document text, and other apps sending requests on their own. They are **not** complete protection against other malware running as the same Windows user:

- Same-user malware can synthesize input (SendInput) and so press an approval button, or drive FloatingTools' UI directly. The approval guard cannot tell synthesized input from a person.

- Both apps are unsigned. The program path that an always-allow is bound to identifies a file location, not a verified publisher; a program that can replace that file can act as AI Menu.
- The pipes are restricted to the current user, but another process of the same user could create the assistant pipe name first (pipe-name squatting) while AI Menu is not running.

For this reason, content disclosure stays unavailable and external send is ask-only. Deleting is not offered at all.
