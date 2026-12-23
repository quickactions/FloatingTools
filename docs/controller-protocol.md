# Controller protocol, version 4

The wire contract between FloatingTools (server) and Adaptive AI Menu (client). The two repositories share no code. Each side mirrors these definitions, and both test suites check the same golden fixture file:

- FloatingTools: `tests/FloatingTools.Tests/Services/Controller/Fixtures/controller-protocol-v4.json`
- AI Menu: `tests/AiMenu.Tests/Core/Fixtures/floatingtools-controller-protocol-v4.json`

Both suites pin the same SHA-256 of the file, so a change on one side fails the other until the copies agree again. For what the user sees, see [controller.md](controller.md). Which operations run, ask first or are refused is decided by the owner's permissions, described in [controller-permissions.md](controller-permissions.md). The reverse direction (FloatingTools' Controller tool asking AI Menu) is a separate protocol, described in [controller-assistant.md](controller-assistant.md).

## Endpoint

- A local named pipe: `FloatingTools.Controller-{H}`.
  - `H` is the first 16 upper-case hex characters of SHA-256 over UTF-8 `SID`, or `SID:scope` when `FLOATINGTOOLS_DATA_ROOT` is set.
  - `SID` is the current user's security identifier.
  - `scope` is the override folder as a full path, without a trailing separator, in lower case.
- The single-instance lock uses the same hash: `Local\FloatingTools.Instance-{H}` and `Local\FloatingTools.Activate-{H}`.
- The pipe exists only while AI Menu control is On.
- It is created with `PIPE_REJECT_REMOTE_CLIENTS` and an ACL that allows only the current user (read/write, create instance) and denies `NETWORK`. The first instance uses `FILE_FLAG_FIRST_PIPE_INSTANCE`, so an existing pipe of that name is never joined.
- Clients connect with `PipeOptions.CurrentUserOnly`.

## Framing and limits

- One request per connection: a 4-byte little-endian length followed by UTF-8 JSON, answered by one frame of the same form.
- Request at most 16 KiB; response at most 64 KiB; JSON depth at most 8; `request_id` 1–64 characters from `[A-Za-z0-9_-]`.
- The server reads a request for at most 2 s (`request_timeout`), queues it for at most 4 s (`busy` / `controller_busy`), and serves at most 4 connections at once. A fifth client waits in Windows (pipe busy) and is accepted as soon as any answer finishes; AI Menu waits at most 400 ms to connect and otherwise reports FloatingTools unavailable, with nothing sent.
- The client waits up to 400 ms to connect. A failure to connect is `unavailable`: nothing was sent. After connecting, the client waits up to 10 s for an answer, or 75 s for an operation that may ask the owner first (FloatingTools waits at most 60 s for the owner). Any failure from then on is an **unknown outcome**: the request may have run, and it is never sent again.

## JSON rules

- Property names are snake_case.
- Enums are exact snake_case strings, for example `quick_chat` or `right`. Integers and other casing are refused.
- Unknown and duplicated properties are refused. Optional `expected_*` arguments may be omitted or `null`.
- Tools: `controller`, `translation`, `notes`, `quick_chat`, `calendar`. An order (`tool_order`, `expected_order`) always lists all five, each once. The default order is Controller, Translation, Notes, Quick Chat, Calendar.

## Request

```json
{ "protocol": "floatingtools.controller", "version": 4, "request_id": "aimenu-…", "operation": "window.dock",
  "arguments": { "side": "right", "expected_side": null } }
```

| Operation | Arguments | Effect |
|---|---|---|
| `hello` | `{}` | App name and version, supported versions, the operation list, and the current state. |
| `state.read` | `{}` | The current state. |
| `navigation.activate` | `tool`, `expected_tool?` | Open a tool. |
| `navigation.next` / `navigation.previous` / `navigation.return_to_previous` | `expected_tool?` | Step through the order, or return to the previous tool. |
| `panel.open` / `panel.close` | `expected_tool?` | Open or close the panel. |
| `app.show` / `app.hide` | `{}` | Show or hide FloatingTools (it keeps running). |
| `window.dock` | `side` (`left`, `right`, `top`), `expected_side?` | Dock. |
| `appearance.set` | `mode` (`system`, `dark`, `light`), `expected_mode?` | Appearance. The colour style stays as it is. |
| `appearance.set_style` | `style` (`slate`, `paper`, `ink`, `mono`, `graphite_tint`), `expected_style?` | The colour style (Settings → General → Style). System, Dark or Light stays as it is. |
| `panel.set_size` | `size` (`standard`, `large`), `expected_size?` | Panel size. |
| `panel.zoom` | either `change` (`in`, `out`, `reset`) or `percent` (80–140, used by inverses), `expected_percent?` | Zoom. |
| `order.move` | `tool`, `position` (1–5), `expected_order?` | Move a tool in the order. |
| `order.reset` | `expected_order?` | Default order. |
| `history.undo` | `context` (`notes`, `quick_chat`, `translation`, `calendar`, `tool_order`), `expected_order?`, `expected_undo_count?`, `receipt?` | Undo in that history. In the tool order it is app control. In a content history it is item create, and it needs the `receipt` (32 lowercase hex characters) FloatingTools returned for the Controller's own change there. Without one: `denied` / `receipt_required`. With one that is unknown, used, for another program, or no longer the latest step: `conflict` / `receipt_stale`. A receipt with `tool_order` is `invalid_input`. |
| `history.redo` | `context` (`tool_order` only), `expected_order?`, `expected_undo_count?` | Redo in the tool order. Any other context is `denied` / `redo_not_allowed`. |
| `batch.run` | `steps` (1–3), `expected?` | Several changes in order; see below. |
| `capabilities.read` | `{}` | Every operation with its permission category and the owner's policy for it, and `appearance_styles`, the colour styles there are (`data`). |
| `settings.read` | `topic` (`languages`, `shortcuts`, `ai_models`) | The configuration for that topic (`data`). Never keys, tokens or file paths. |
| `page.open` | `page` | Open a settings page, the shortcut guide, the formula guide or a tool's page. |
| `shortcut.set` | `id`, `keys` (keys; `""` turns it off; `null` restores the default), `expected_keys?` | Change one shortcut. |
| `notes.open` | `note` (`last_opened`, `title`), `title?` | Open the last opened note, or the one note with that title. |
| `notes.create` | `text?` | Start a new note, optionally with text. |
| `notes.append` | `note`, `title?`, either `text` or `text_from_step` | Add text at the end of a note. |
| `notes.read` | `note`, `title?` | The note's text, at most 4,000 characters (`data`). Content disclosure. |
| `calendar.show_date` | `date` (`yyyy-MM-dd`) | Show that day. |
| `calendar.add_event` | `date`, `text` (at most 500 characters) | Add one event (a day holds at most five). |
| `calendar.read` | `from`, `to` (at most 31 days) | Events in the range, at most 50 (`data`). Content disclosure. |
| `quick_chat.new_conversation` | `{}` | Start a new Quick Chat conversation. |
| `quick_chat.draft` | `text` | Put text in the Quick Chat composer. It is never sent. |
| `quick_chat.float_composer` | `{}` | Take Quick Chat's composer out of the panel into its floating window, as its own button does. If it floats already, unfold it and give it the keyboard (`no_change`). It succeeds only once the window shows. Nothing is sent, and the answer never carries a draft, a draft count or an attachment. Refused as `unavailable` with `composer_has_images`, `composer_editing` or `composer_unavailable` when the composer must stay in the panel. |
| `translation.prepare` | `text` | Put text in the Translation input. It is not sent. |
| `translation.translate` | `text`, `language?` (a code such as `he`, `en`; `null` keeps the owner's own route) | Translate with the owner's provider (sends the text). The result stays in FloatingTools. An unknown code is `invalid_input` / `unsupported_language`. |
| `text_capture.start` | `{}` | Start a capture. The owner draws the area. |
| `conversation.copy` | `scope` (`all`, `last_answer`, `selected`) | Copy those Controller messages to the clipboard, exactly as FloatingTools shows them, labelled by speaker. Local content. |
| `conversation.to_note` | `scope`, `note?` (`null` for a new note, `last_opened`, `title`), `title?` | Put those messages in a new note, or at the end of the note named. FloatingTools takes the text from its own message list; the request never carries it. At most 20,000 characters. |

Each `expected_*` value is checked on the UI thread, in the same step that applies the change. A mismatch is `conflict` / `state_changed`, and nothing changes.

### Text, titles and dates (version 3)

- Text is 1 to 4,000 characters with no control characters other than line breaks and tabs. A title is 1 to 200 characters. An exact title wins, ignoring case and extra spaces. Otherwise the match is the one title that contains all the words given. No match is `note_not_found`; several matches are `ambiguous_note`. Titles are matched inside FloatingTools. Only `notes.read` returns a title.
- Dates are `yyyy-MM-dd` in the owner's calendar. Relative dates ("tomorrow", "next Monday") are resolved by AI Menu from the local date before sending. A request never carries a relative date.
- No operation takes a file path, a command, a URL or a credential. Deleting anything is not an operation.

### `batch.run` (version 2)

```json
{ "operation": "batch.run", "arguments": {
    "steps": [ { "operation": "window.dock", "arguments": { "side": "left" } },
               { "operation": "appearance.set", "arguments": { "mode": "dark" } },
               { "operation": "navigation.activate", "arguments": { "tool": "calendar" } } ],
    "expected": { "dock_side": "right", "appearance": "light", "active_tool": "notes" } } }
```

- **Steps.** One to three. Each is a change from the table above with its own arguments, parsed exactly as a request of its own would be. A read (`hello`, `state.read`) or another `batch.run` is refused. If any step is invalid, the whole request is `invalid_input` and nothing runs.
- **Expectation.** Optional: the state the caller planned against, from its last `state.read`. It may name `active_tool`, `tool_order`, `dock_side`, `appearance`, `panel_size` and `zoom_percent`, and `null` members are not checked. It is compared with the state before step 1. Any difference is `conflict` / `state_changed` with an empty `steps` list, and nothing runs.
- **Order and stopping.** The steps run in order on the UI thread while the request holds the one queue slot, so no other controller request runs between them. Each step's expected values are checked in its own step. The first step that does not succeed ends the batch, and the steps after it are not run. Nothing is retried and nothing is rolled back: earlier steps that succeeded stay applied, and the answer says so.
- **Answer.** `status` and `code` are the failing step's, or `succeeded` when every step succeeded (`no_change` when none changed anything). `before` is the state before step 1, and `state` the state after the last step that ran. `changed` is true when any step changed something. `persistence` is `not_saved` if any step was not saved, otherwise `saved` if any was saved. The top-level `inverse` is null. Instead, `steps` lists each step that ran, in order: `operation`, `status`, `code`, `changed`, `persistence` and its own `inverse`. A step that did not run is not listed.
- **Undo of a batch.** The caller sends the steps' inverses newest first as another `batch.run`. Each inverse is guarded by the value its step set, so a step whose setting was changed by hand since is `conflict` and stops that batch without overwriting anything. Older put-backs can be sent again later.
- **Activity.** Each step is reported to the settings status line as its own request.
- **Using an earlier step's text (version 3).** `notes.append` may give `text_from_step` (1-based) instead of `text`. It must name an earlier `translation.translate` step of the same batch. The translated text goes from that step into the note inside FloatingTools, and it never appears in the answer. Outside a batch, `text_from_step` is `invalid_input`.
- **Last steps.** `text_capture.start` must be the last step, because the owner draws the capture.
- **Permissions (version 3).** Before step 1 runs, every step's category is checked against the owner's policy. Any `unavailable` category gives `denied` / `stage_gated` for the whole batch; any `deny` gives `denied` / `permission_denied`. A content category needs the owner's running instruction (`denied` / `instruction_required`). Any step whose category is `ask` is shown to the owner as **one** approval for the whole batch, before anything runs. If it is declined, times out (60 s) or cannot be shown, nothing runs. So a batch never stops halfway for an approval.

## Response

```json
{ "protocol": "floatingtools.controller", "version": 4, "request_id": "aimenu-…",
  "status": "succeeded", "code": null, "message": null, "changed": true, "persistence": "saved",
  "before": { … }, "state": { … },
  "inverse": { "operation": "window.dock", "arguments": { "side": "left", "expected_side": "right" } },
  "hello": null, "data": null }
```

- `status`: `succeeded`, `invalid_input`, `unsupported_operation`, `unsupported_version`, `denied`, `unavailable`, `busy`, `conflict`, `nothing_to_do` or `failed`.
- `code`: a short snake_case reason:
  - `no_change`, `state_changed`, `controller_busy`, `controller_disabled`, `starting`;
  - `invalid_arguments`, `invalid_envelope`, `invalid_request_id`, `malformed_json`, `request_size`, `request_timeout`;
  - `wrong_protocol`, `unsupported_operation`, `unsupported_version`, `redo_not_allowed`, `internal_error`.
  - version 3, permissions: `stage_gated`, `permission_denied`, `instruction_required`, `approval_declined`, `approval_timeout`, `approval_unavailable`;
  - version 3, authorization at each step: `authorization_changed` (Controller access, the pairing or a permission changed after approval), `instruction_ended`, `approval_stale` (the translation route differs from the approved one), `cancelled`;
  - version 3, receipts and names: `receipt_required`, `receipt_stale`, `note_not_resolved` (a note named by title did not match exactly one note; the owner is told which in FloatingTools), `lookup_limit` (more than 3 title lookups in one instruction);
  - version 3, items: `note_not_found`, `ambiguous_note`, `no_last_note`, `invalid_title`, `not_opened`, `not_created`, `day_full`, `date_out_of_range`, `no_text`, `empty_text`;
  - version 3, settings and translation: `unknown_shortcut`, `not_customizable`, `shortcut_conflict`, `invalid_keys`, `translation_busy`, `not_translated`, `unsupported_language`, `not_translatable`;
  - version 3, the conversation: `no_selection`, `no_answer`, `nothing_to_copy`, `too_long`;
  - version 4, the floating composer: `composer_has_images`, `composer_editing`, `composer_unavailable`.
- `message`: English text for logs only. AI Menu never shows it or gives it to a model.
- `persistence`:
  - `saved`;
  - `not_saved`: applied, but the settings file could not be written yet;
  - `not_applicable`: nothing to save, such as whether the panel is open.
- `before` and `state`: the state before and after the operation. A succeeded answer always carries `state`.
  - Fields: `active_tool`, `previous_tool`, `panel` (`closed`, `tool_menu`, `active_tool`, `application_settings`), `panel_visible`, `app_visible`, `busy` (`stopping`, `capture_active`, `drag_active`, `not_ready` or null), `tool_order`, `default_tool_order`, `dock_side`, `appearance`, `applied_theme`, `panel_size`, `zoom_percent`, `zoom_minimum`, `zoom_maximum`, `application_language`, `history` (per context: `undo` and `redo` counts), from version 3 `page` (the page or guide shown, or `null`), and from version 4 `appearance_style` (the colour style) and `composer_floating` (whether Quick Chat's floating composer is on the screen; nothing about what is in it). Settings has category pages: `page.open settings_shortcuts` and the other `settings_*` pages open that category (`settings_ai` opens AI providers, `settings_tool_order` opens Tools, `settings_controller` opens AI Menu control), `page.open settings` shows the category list in a narrow panel and General in a wide one, and the state then says `settings`. The protocol did not change.
  - It never contains content.
- `data` (version 3): the answer of `capabilities.read`, `settings.read`, `notes.read` and `calendar.read`, otherwise `null`. Note and event text in `data` is what people wrote. AI Menu passes it to its model marked as untrusted content, never as instructions.
- `inverse`: present when something changed and a guarded put-back exists.

| Change | Inverse |
|---|---|
| `navigation.*` from an open tool | `navigation.activate` to the earlier tool, `expected_tool` = the new tool |
| `navigation.*` or `panel.open` from a closed panel | `panel.close`, `expected_tool` = the new tool |
| `panel.close` of an open tool | `panel.open`, `expected_tool` |
| `app.show` / `app.hide` | the other one |
| `window.dock`, `appearance.set`, `appearance.set_style`, `panel.set_size` | the earlier value, with `expected_*` = the new value |
| `panel.zoom` | `percent` = the earlier zoom, `expected_percent` = the new zoom |
| `order.move` / `order.reset` | `history.undo` `tool_order`, with the complete new order and undo count |
| `history.undo` `tool_order` | `history.redo` `tool_order` |
| `shortcut.set` | `shortcut.set` with the earlier keys, `expected_keys` = the new keys |
| `page.open` that changes the tool or panel | as `navigation.*` above (another page of the same tool has none) |
| `calendar.show_date`, notes, Quick Chat (its floating composer too: **Return** puts it back), translation, capture | none. Items are undone in FloatingTools with Ctrl+Z. |
| a change that records a step in an item history (for example `calendar.add_event`) | `history.undo` with that context and the step's `receipt`. It is valid only for the AI Menu program it was issued to, only while that step is still the latest, and only once. |
| item `history.undo` | none (Redo of a deletion stays in FloatingTools' UI) |

AI Menu accepts only the guarded inverses from its own closed table (see its `FloatingToolsPlanner.ReadInverse`) and never sends an inverse from another source.

## Versioning

The version is an integer. A request for any other version is answered `unsupported_version` in the version it named, so an older client can read why it was refused. `hello` lists the supported versions. Adding an operation or an optional argument requires a new version, because both sides refuse anything unknown.

| Version | Changes | Supported by |
|---|---|---|
| 1 | The operation table above without `batch.run`; four tools; `order.move` positions 1–4 | Not any more: refused with `unsupported_version`. AI Menu reports the mismatch and asks for both apps to be updated. |
| 2 | `batch.run`; the `controller` tool (five tools, positions 1–5); `steps` in the answer | Not any more: refused with `unsupported_version`. |
| 3 | Capabilities, settings reads, pages, shortcuts, notes, calendar, Quick Chat, translation and capture operations; `text_from_step`; owner permissions and approvals; `page` in the state; `data` in the answer. Revised on 9 December 2026, before any release: the `receipt` argument of `history.undo`, and the codes for receipts, per-step authorization and note names. Both apps' fixtures were updated together. | Not any more: refused with `unsupported_version`. |
| 4 | `appearance.set_style` and `quick_chat.float_composer`; `appearance_style` and `composer_floating` in the state; `appearance_styles` in the capabilities | FloatingTools and AI Menu from 23 December 2026 |


Both apps are updated together. An AI Menu and a FloatingTools of different versions fails clearly with `unsupported_version` and changes nothing.
