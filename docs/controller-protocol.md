# Controller protocol, version 1

The wire contract between FloatingTools (server) and Adaptive AI Menu (client). The two repositories share no code. Each side mirrors these definitions, and both test suites check the same golden fixture file:

- FloatingTools: `tests/FloatingTools.Tests/Services/Controller/Fixtures/controller-protocol-v1.json`
- AI Menu: `tests/AiMenu.Tests/Core/Fixtures/floatingtools-controller-protocol-v1.json`

Both suites pin the same SHA-256 of the file, so a change on one side fails the other until the copies agree again. For what the user sees, see [controller.md](controller.md).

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
- The client waits up to 400 ms to connect. A failure to connect is `unavailable`: nothing was sent. After connecting, the client waits up to 10 s for an answer. Any failure from then on is an **unknown outcome**: the request may have run, and it is never sent again.

## JSON rules

- Property names are snake_case.
- Enums are exact snake_case strings, for example `quick_chat` or `right`. Integers and other casing are refused.
- Unknown and duplicated properties are refused. Optional `expected_*` arguments may be omitted or `null`.

## Request

```json
{ "protocol": "floatingtools.controller", "version": 1, "request_id": "aimenu-…", "operation": "window.dock",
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
| `appearance.set` | `mode` (`system`, `dark`, `light`), `expected_mode?` | Appearance. |
| `panel.set_size` | `size` (`standard`, `large`), `expected_size?` | Panel size. |
| `panel.zoom` | either `change` (`in`, `out`, `reset`) or `percent` (80–140, used by inverses), `expected_percent?` | Zoom. |
| `order.move` | `tool`, `position` (1–4), `expected_order?` | Move a tool in the order. |
| `order.reset` | `expected_order?` | Default order. |
| `history.undo` | `context` (`notes`, `quick_chat`, `translation`, `calendar`, `tool_order`), `expected_order?`, `expected_undo_count?` | Undo in that history. |
| `history.redo` | `context` (`tool_order` only), `expected_order?`, `expected_undo_count?` | Redo in the tool order. Any other context is `denied` / `redo_not_allowed`. |

Each `expected_*` value is checked on the UI thread, in the same step that applies the change. A mismatch is `conflict` / `state_changed`, and nothing changes.

## Response

```json
{ "protocol": "floatingtools.controller", "version": 1, "request_id": "aimenu-…",
  "status": "succeeded", "code": null, "message": null, "changed": true, "persistence": "saved",
  "before": { … }, "state": { … },
  "inverse": { "operation": "window.dock", "arguments": { "side": "left", "expected_side": "right" } },
  "hello": null }
```

- `status`: `succeeded`, `invalid_input`, `unsupported_operation`, `unsupported_version`, `denied`, `unavailable`, `busy`, `conflict`, `nothing_to_do` or `failed`.
- `code`: a short snake_case reason:
  - `no_change`, `state_changed`, `controller_busy`, `controller_disabled`, `starting`;
  - `invalid_arguments`, `invalid_envelope`, `invalid_request_id`, `malformed_json`, `request_size`, `request_timeout`;
  - `wrong_protocol`, `unsupported_operation`, `unsupported_version`, `redo_not_allowed`, `internal_error`.
- `message`: English text for logs only. AI Menu never shows it or gives it to a model.
- `persistence`:
  - `saved`;
  - `not_saved`: applied, but the settings file could not be written yet;
  - `not_applicable`: nothing to save, such as whether the panel is open.
- `before` and `state`: the state before and after the operation. A succeeded answer always carries `state`.
  - Fields: `active_tool`, `previous_tool`, `panel` (`closed`, `tool_menu`, `active_tool`, `application_settings`), `panel_visible`, `app_visible`, `busy` (`stopping`, `capture_active`, `drag_active`, `not_ready` or null), `tool_order`, `default_tool_order`, `dock_side`, `appearance`, `applied_theme`, `panel_size`, `zoom_percent`, `zoom_minimum`, `zoom_maximum`, `application_language`, `history` (per context: `undo` and `redo` counts).
  - It never contains content.
- `inverse`: present when something changed and a guarded put-back exists.

| Change | Inverse |
|---|---|
| `navigation.*` from an open tool | `navigation.activate` to the earlier tool, `expected_tool` = the new tool |
| `navigation.*` or `panel.open` from a closed panel | `panel.close`, `expected_tool` = the new tool |
| `panel.close` of an open tool | `panel.open`, `expected_tool` |
| `app.show` / `app.hide` | the other one |
| `window.dock`, `appearance.set`, `panel.set_size` | the earlier value, with `expected_*` = the new value |
| `panel.zoom` | `percent` = the earlier zoom, `expected_percent` = the new zoom |
| `order.move` / `order.reset` | `history.undo` `tool_order`, with the complete new order and undo count |
| `history.undo` `tool_order` | `history.redo` `tool_order` |
| item `history.undo` | none (Redo of a deletion stays in FloatingTools' UI) |

AI Menu accepts only the guarded inverses from its own closed table (see its `FloatingToolsPlanner.ReadInverse`) and never sends an inverse from another source.

## Versioning

The version is an integer. A request for any other version is answered `unsupported_version`, and `hello` lists the supported versions. Adding an operation or an optional argument requires a new version, because both sides refuse anything unknown.
