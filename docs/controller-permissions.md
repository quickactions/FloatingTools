# Controller permissions

Which Controller operations (see [controller-protocol.md](controller-protocol.md)) run, ask the owner first, or are refused. FloatingTools decides this itself, from the owner's settings and the owner's own answers in FloatingTools' UI. Nothing that arrives over the pipe can change it: not a request, not AI Menu's model output, and not text from a note, a document, OCR or a web page. AI Menu asks; FloatingTools decides.

Code: `src/FloatingTools.App/Services/Controller/ControllerPermissions.cs` (policies, the instruction scope and approvals) and `ControllerDispatcher.cs` (enforcement before anything runs).

## Categories

Every operation has one category (`ControllerOperations.Category`). `hello`, `state.read` and `capabilities.read` have none: they carry no content and are always answered.

| Category | Operations | Default | Owner can choose | Needs the owner's running instruction |
|---|---|---|---|---|
| App control | navigation, panel, show/hide, pages, `calendar.show_date`, `text_capture.start`, history undo | Allow | Allow, Ask, Deny | No |
| Settings read | `settings.read` (languages, shortcuts, AI providers and models; never keys) | Allow | Allow, Ask, Deny | No |
| Settings change | dock, appearance, panel size, zoom, tool order, `shortcut.set` | Allow | Allow, Ask, Deny | No |
| Local content | `notes.open`, `conversation.copy` (the Controller's own messages to the clipboard) | Allow | Allow, Ask, Deny | Yes |
| Item create | `notes.create`, `notes.append`, `calendar.add_event`, `quick_chat.new_conversation`, `quick_chat.draft`, `translation.prepare`, `conversation.to_note` | Ask | Allow, Ask, Deny | Yes |
| External send | `translation.translate` (sends text to the owner's translation provider) | Ask | Ask, Deny | Yes |
| Content disclosure | `notes.read`, `calendar.read` (gives note or event text to AI Menu, and so to its AI provider) | Unavailable | none | Yes |
| Destructive | nothing: deleting is not an operation | Unavailable | none | Yes |

- **Least privilege.** Opening a note is not reading it: `notes.open` shows the note to the owner and returns nothing. Reading (`notes.read`) is a separate category and is not available yet.
- **Content disclosure is gated.** It stays unavailable until its real-provider evaluation has passed. Only isolated synthetic test fixtures can turn it on, with the environment variable `FLOATINGTOOLS_CONTROLLER_STAGE=content-preview`. FloatingTools itself never sets it.
- **External send is never always-allowed.** Each send is asked for. "Always allow" in an approval does not include it.
- **Destructive is never available.** There is no delete operation, and an item history's redo (which would delete again) is refused.
- **Settings the Controller can never change.** Its own permissions, Controller access, API keys and credentials, file locations, and any safeguard. No operation exists for them, so no request can reach them.
- **The owner's choices are applied exactly.** A category set to Always allow runs without a card; one set to Ask first shows the card every time, whatever the request is. A refused or failed request never changes a policy, and nothing the model, a note, OCR text or an IPC answer says counts as the owner's approval. A real-use check (Always allow for app control, settings read, settings change and local content; Ask first for item create and external send) is covered by `ControllerDispatcherPermissionTests` ("real-use acceptance").
- **The conversation is copied from FloatingTools' own messages.** `conversation.copy` and `conversation.to_note` take the messages from the Controller's message list at the moment the request runs; the card for `conversation.to_note` shows that exact text. AI Menu sends only the scope, so the transcript never goes to an AI provider to be copied.

## The owner's running instruction

Categories marked "Yes" above run only during an instruction the owner is giving right now, in FloatingTools' Controller tool:

1. When the owner sends an instruction, the Controller tool begins an instruction scope (`ControllerInstructionScope.Begin`).
2. The assistant client connects to AI Menu's assistant pipe and records the process that answers it, as Windows reports it (`GetNamedPipeServerProcessId`).
3. A request on the Controller pipe is covered only while the scope is open, and only when Windows reports the same process ID for it (`Covers(peer)`).
4. When the instruction ends (answered, stopped, failed or timed out), the scope closes. A pending approval is then denied, and later requests are `denied` / `instruction_required`.

So AI Menu cannot add notes, events or chats, or send text, on its own: not from its quick input, not from its panel, and not between instructions. AI Menu also refuses these actions outside the Controller conversation before sending anything (`BodyActionValidator`).

## Approvals

When any step of a request (or of a whole `batch.run`) is in a category set to Ask, FloatingTools asks the owner **once, before anything runs**:

1. The Controller tool is brought forward if another tool or settings page was showing (`ControllerApprovals.Reveal`).
2. A card in the conversation lists each step in plain words (for example "Add text to the end of "Journal"") with the text it would add or send. The card offers **Allow once**, **Always allow** (only when every category asked for may be always-allowed) and **Deny**.
3. When the card is answered, the previous tool or panel state comes back (`restore`) before any step runs.
4. Declined, unanswered for 60 seconds, or unable to show: `denied` / `approval_declined`, `approval_timeout` or `approval_unavailable`. Nothing runs, and AI Menu reports it in one sentence and never retries.

**Only the owner's own press answers an approval.** A button counts only when it received a real mouse press (or Space/Enter key press, not a repeat) on that same button within 2 seconds of its click, and at least 400 ms after the card appeared. A click raised by code, by UI Automation's Invoke, or by a command is ignored. So is a press on one button followed by a click on another. A model's text, a typed "yes" in the conversation, or anything in a note is never an approval.

**Always allow** stores Allow for those categories, bound to the AI Menu program that asked (its full path, as Windows reports the pipe server). Another AI Menu program, at another path, is asked again. Settings → Application → AI Menu control shows the bound program under Permissions.

## Changing and revoking

Settings → Application → AI Menu control → Permissions has one row per category with its current policy. Unavailable categories show "Off" and offer no choice. Changing a row takes effect for the next request. **Reset permissions** sets every category back to its default and forgets the bound AI Menu program. Turning AI Menu control off removes the pipe altogether.

AI Menu can read the policies (`capabilities.read`), so it can tell the owner what needs approval. It cannot change them.

## Limits (honest)

These measures stop a confused or manipulated model, injected document text, and other apps sending requests on their own. They are **not** complete protection against other malware running as the same Windows user:

- Same-user malware can synthesize real input (SendInput) and so press an approval button, or drive FloatingTools' UI directly.
- Both apps are unsigned. The program path that an always-allow is bound to identifies a file location, not a verified publisher; a program that can replace that file can act as AI Menu.
- The pipes are restricted to the current user, but another process of the same user could create the assistant pipe name first (pipe-name squatting) while AI Menu is not running.

For this reason, content disclosure stays unavailable and external send is ask-only. Deleting is not offered at all.
