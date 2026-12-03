# AI Menu control (the Controller)

Adaptive AI Menu is a separate assistant app. With **AI Menu control** on, it can operate FloatingTools when you ask it in English or Hebrew, for example "open Notes", "dock FloatingTools right" or "מצב כהה ל-FloatingTools". FloatingTools does the work with its own commands and reports back what actually happened. AI Menu never clicks, types into or reads FloatingTools' windows. The exact wire format is in [controller-protocol.md](controller-protocol.md).

## Turning it on

**Settings → Application → AI Menu control** has two choices:

- **Off** (default): no connection point exists. AI Menu finds FloatingTools exactly as if it were not running.
- **On**: FloatingTools accepts requests from AI Menu running as the same Windows user on this computer.

The choice is saved as `controller.enabled` in the settings file. A settings file without it loads as Off. If saving fails, control stays Off.

The status line under the choice shows:

| Status | Meaning |
|---|---|
| Off. AI Menu cannot see or change FloatingTools. | Nothing is listening. |
| On. Waiting for AI Menu. | Listening; no request has arrived yet. |
| On. Last request … | The most recent request: when it arrived, what it was and how it ended. It never includes any content. |
| Another program already answers AI Menu, so this FloatingTools does not. | Another process holds the connection name. FloatingTools never shares or takes over that name. |
| The connection for AI Menu could not start. | Turn control off and on again, or restart FloatingTools. |

The section uses the shared compact form styles. It follows the Light and Dark themes and the application's text direction (English and Hebrew).

## What AI Menu can do

| Area | Requests | Notes |
|---|---|---|
| Reading | the active tool, the previous tool, the panel, visibility, the tool order, dock side, appearance, panel size, zoom, undo and redo counts | Never any content: no notes, chats, translations, OCR results, calendar entries, keys or file paths. |
| Tools | open a tool; next, previous, return to the previous tool | The same commands as the header arrows, Alt+PageUp/PageDown and Alt+Q. |
| Panel | open, close, Standard or Large size, zoom in, out or reset | |
| App | show, hide | Hide keeps FloatingTools running. AI Menu never starts FloatingTools. |
| Window | dock left, right or top | |
| Appearance | System, Dark, Light | |
| Tool order | move a tool to a position; reset to the default order | Recorded in the tool-order history, like a drag in Settings. |
| History | Undo in a tool's history or in the tool order; Redo in the tool order only | Redoing an item step would delete again, so it stays in FloatingTools' own UI. |

AI Menu cannot read content, delete anything, send anything to an AI provider, export, import, run OCR or change keys, shortcuts or other settings. Requests for these are refused because no such operation exists in the protocol. Sensitive or destructive operations need approval given in FloatingTools' own UI. A value sent by another process, or produced by a model, is never treated as approval.

## What FloatingTools guarantees

- **One request at a time, on the UI thread.** Requests are queued and run in order. A request that waits more than 4 seconds is answered `busy`.
- **Busy states are respected.** While a screen capture or a panel drag is in progress, or while FloatingTools is starting or stopping, changes are answered `busy` and nothing changes.
- **The answer is the truth.** Each answer includes the state read *after* the operation: changed or not, and whether it was saved. The possible outcomes are saved, applied without anything to save, applied but not yet saved, already so (`no_change`), and `unavailable`, `busy`, `invalid_input`, `conflict`, `denied`, `nothing_to_do` or `failed`.
- **Undo never overwrites a manual change.** Each change comes back with its inverse, for example "dock left, but only if it is still docked right". The expected value is checked inside the same UI-thread step that applies the change. If you changed it by hand in the meantime, the answer is `conflict` and nothing happens.
- **The tool order reuses the existing history.** A tool-order change from AI Menu is one step in the same history as Settings → Tool order, so Ctrl+Z on the Settings page undoes it too.
- **Unknown outcomes are not repeated.** If AI Menu gets no answer, it reports that the change may or may not have happened and does not send it again.

## Several copies and test isolation

- FloatingTools runs once per Windows user and data folder. Starting it again shows the running copy and exits before reading or writing anything.
- The connection name is derived from the Windows user (and the data folder, when overridden), so another user's AI Menu cannot reach your FloatingTools.
- `FLOATINGTOOLS_DATA_ROOT` points a process at another data folder. Tests use it: a test copy keeps its own settings and data, has its own single-instance lock and its own connection name, and never answers on your own FloatingTools' connection. AI Menu reads the same variable, so a test AI Menu reaches only the test FloatingTools.

## Security

- The connection is a local named pipe. Only the current Windows user is allowed, the network is denied, and remote clients are refused by the operating system (`PIPE_REJECT_REMOTE_CLIENTS`).
- Requests are strict: limited in size (16 KiB) and nesting depth, with unknown or duplicated properties refused, exact enum names, and a known operation with its own arguments. Anything else is answered as invalid before any operation runs.
- No request can run code, start programs, open paths or read content. Internal errors are answered without details, and the endpoint keeps running.

## Implementation

| Part | File |
|---|---|
| Protocol constants, records, strict JSON | `Services/Controller/ControllerProtocol.cs` |
| Request validation | `Services/Controller/ControllerRequestParser.cs` |
| Operations, queue, busy states, expected-state checks, inverses | `Services/Controller/ControllerDispatcher.cs` |
| Named pipe (ACL, remote clients refused, framing, time limits) | `Services/Controller/ControllerPipeServer.cs` |
| On/off lifecycle | `Services/Controller/ControllerHost.cs` |
| Settings section | `ViewModels/ControllerSettingsViewModel.cs`, `Views/ApplicationSettingsView.xaml` |
| Data folder and instance names | `Services/AppDataLocation.cs`, `Services/SingleInstanceGuard.cs` |
| Window operations (dock, show, hide, size, zoom) | `Services/Operations/WindowOperations.cs` |
| Appearance | `Services/Operations/AppearanceOperations.cs` |

The dispatcher calls the same application operations the GUI uses: `NavigationOperations`, `WindowOperations`, `AppearanceOperations` and the item-history operations.

Tests are in `tests/FloatingTools.Tests/Services/Controller/`:

- **Protocol:** golden fixtures shared with AI Menu.
- **Dispatcher:** each operation, busy, conflict, persistence and undo.
- **Endpoint:** access control, remote paths, limits, concurrency, start and stop.
- **Settings UI:** `tests/FloatingTools.Tests/Views/ControllerSettingsRuntimeTests.cs`, in both themes and both text directions.

AI Menu's two-process smoke test starts a real FloatingTools on a temporary data folder and drives it through AI Menu's real executor. See AI Menu's `docs/floatingtools-controller.md`.

### Verification (3 December 2026, unlocked desktop)

| Check | Result |
|---|---|
| Controller and settings tests (117) | Passed, five consecutive runs of the Controller classes |
| Endpoint concurrency | A full Debug run exposed that, with all four instances busy, the server answered the fourth connection on its accept loop, so no new client was accepted until that answer finished, even after other instances were free. Fixed: answers always run on their own, and the loop listens again as soon as any answer finishes. `ASlowAnswer_WhileEveryInstanceIsBusy_DoesNotStopListening` fails on the old loop and passes on the new one. |
| Two-process smoke (Release exe, isolated data, Demo provider) | Passed: 19 AI Menu requests in English and Hebrew; the state after each step; panel and toolbar geometry, including docking left and right and the Large panel; hidden means nothing on screen; Undo refused after a change made elsewhere; a second launch on the same data folder exits and the first keeps the endpoint; after a normal close AI Menu reports FloatingTools unavailable and starts nothing. Captures contain only FloatingTools' own windows (each window renders itself), with synthetic data. |
| Control Off, real process | No endpoint while it runs; the setting stays Off |
| Remote clients, other users, network logons | Refused (endpoint tests against the real pipe; not reproducible with a second computer here) |

Changing the setting through the real Settings page, and a manual change made with the mouse in FloatingTools, are covered by in-process tests (`ControllerSettingsRuntimeTests`, `StateRead_ReflectsManualChanges`, `Inverse_AfterAManualChange_IsAConflictAndChangesNothing`). They are also part of the owner's manual acceptance.

## Not in this version

Reading content, deleting, sending to an AI provider, and any other operation that needs approval in FloatingTools' own UI are not available. Controller is also not yet a tool in the tool order. The planned long-term order is Controller → Translation → Notes → Quick Chat → Calendar, and nothing here rules that out.
