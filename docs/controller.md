# AI Menu control (the Controller)

Adaptive AI Menu is a separate assistant app. With **AI Menu control** on, it can operate FloatingTools when you ask it in English or Hebrew, for example "open Notes", "dock FloatingTools right", "open the shortcut settings" or "מצב כהה ל-FloatingTools". From the Controller tool it can also open and add to notes, add calendar events, start or draft a Quick Chat conversation, and prepare or translate text, within the permissions you set ([controller-permissions.md](controller-permissions.md)). FloatingTools does the work with its own commands and reports back what actually happened. AI Menu never clicks, types into or reads FloatingTools' windows. The exact wire format is in [controller-protocol.md](controller-protocol.md). You can also type instructions in FloatingTools itself, in the **Controller** tool; see [controller-assistant.md](controller-assistant.md).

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
| Reading | the active tool, the previous tool, the panel and page shown, visibility, the tool order, dock side, appearance (the setting and the theme shown), the colour style, whether Quick Chat's floating composer is open, panel size, zoom, undo and redo counts; the capabilities and your permissions; languages, shortcuts, and AI providers and models | Never any content: no notes, chats, translations, OCR results, calendar entries, keys or file paths. Reading note or calendar text is a separate permission that is not available yet. |
| Tools | open a tool (including the Controller); next, previous, return to the previous tool | The same commands as the header arrows, Alt+PageUp/PageDown and Alt+Q. |
| Panel | open, close, Standard or Large size, zoom in, out or reset | |
| App | show, hide | Hide keeps FloatingTools running. AI Menu never starts FloatingTools. |
| Window | dock left, right or top | |
| Appearance | System, Dark, Light | The colour style stays as it is. |
| Style | Slate, Paper, Ink, Mono, Graphite Tint ("the colourful style", "הסגנון הצבעוני") | A setting of its own: System, Dark or Light stays as it is. |
| Floating composer | open Quick Chat's floating composer ("תפתח את התיבה הצפה"), or bring it forward | Nothing is sent, and AI Menu learns only that it is open. With images attached or a question being edited it stays in the panel, and the answer says why. |
| Tool order | move a tool to a position (1–5); reset to the default order | Recorded in the tool-order history, like a drag in Settings. |
| History | Undo and Redo in the tool order; Undo of the Controller's own latest change in an item history, with its receipt | Redoing an item step would delete again, so it stays in FloatingTools' own UI. Your own changes are never undone from AI Menu: there is no receipt for them. |
| Pages | open a settings page, the shortcut guide, the formula guide, or a tool's page | Settings is one page: a section is scrolled into view. |
| Shortcuts | set one shortcut to keys you name, restore its default, or turn it off | The same checks as Settings → Keyboard shortcuts (conflicts are refused). Undo puts the earlier keys back. |
| Notes (Controller only) | open the last opened note ("open my last notebook") or a note by its title; start a new note; add text to the end of a note | Opening the last note never falls back to the Notes overview: with no last note the answer says so. Adding text asks you first by default. Undo it in Notes with Ctrl+Z. |
| Calendar (Controller only) | show a date; add one event | Dates like "tomorrow" are resolved from today in your time zone; a missing date is asked about. Your next message can complete or change the request ("ביום שני רופא שיניים" after an event for Sunday adds it on Monday). Adding asks you first by default. |
| Quick Chat (Controller only) | start a new conversation; put a draft in the composer | A draft is never sent. |
| Translation (Controller only) | put text in the input (not sent); translate it with your provider, into a language you name ("translate Beautiful into Hebrew"); start a text capture that you draw | Translating sends the text to your translation provider and asks you every time, once per instruction. A question about what a word means may simply be answered. A translation can be added to a note in the same instruction. |
| Conversation (Controller only) | copy AI Menu's last answer, the selected messages or the whole conversation; put them in a new note or at the end of a note | FloatingTools copies its own messages exactly; AI Menu sends only which messages. Adding to a note asks you first by default. |
| Several changes | up to three of the changes above in one `batch.run`, in order, stopping at the first that does not succeed | Each step is checked against the real state; partial completion is reported as such and nothing is retried or rolled back. |

AI Menu cannot delete anything, read note or calendar text, export, import, change API keys, file locations, Controller access or its own permissions. Requests for these are refused because no such operation exists in the protocol (or, for reading content, because it is not available yet). The "Controller only" rows run only during an instruction you are giving in the Controller tool, never from AI Menu's quick input. Whether each kind of operation runs, asks you first or is refused is your choice in Settings; see [controller-permissions.md](controller-permissions.md). Only a press on a button in FloatingTools counts as approval. A value sent by another process, text in a note, or a model's output never does. The button refuses clicks raised by code or UI Automation, but it cannot tell a person from input synthesized by a program running as you.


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
- Any program running as you can use this endpoint while AI Menu control is on. Without an instruction of yours, that is limited to reversible, non-sensitive changes (navigation, appearance, settings such as shortcuts) and reading settings without secrets. Notes, events, chats and translation run only for the AI Menu process that is answering your instruction in the Controller tool right now (Windows reports the process on both pipes), and ask you first by default. Turn AI Menu control off when you don't use it. The opposite direction, instructions from the Controller tool that cost money at AI Menu's provider, is guarded in AI Menu: off by default, only the FloatingTools you allowed there, at most 10 a minute and 120 an hour. See [controller-assistant.md](controller-assistant.md#trust-boundary).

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

### Verification: Controller tool and multi-step control (3 December 2026, unlocked desktop)

| Check | Result |
|---|---|
| Full FloatingTools suite | 6,653 of 6,653 passed (a run alone; an earlier run made at the same time as AI Menu's WPF suite hung on the shared test dispatcher and was discarded) |
| Controller tool, client, protocol v2, batch, navigation, shortcut and tool-strip tests | Included above |
| Two-process: the real Release FloatingTools and AI Menu's real assistant endpoint (Demo, isolated data, UI Automation only) | Passed in English and Hebrew. Covered: recovery when AI Menu isn't running, then Retry; "dock left" with no question, receipt and Undo; "make it larger"; a three-step plan with one receipt; the conversation kept across tool switches; Undo after a manual change refused without overwriting, and a second Undo restoring the rest; 40 tool switches; AI Menu stopping, with the instruction kept and nothing changed; normal shutdown |
| Found by that run and fixed | The header printed "False" and could take focus; a Hebrew receipt starting with "FloatingTools" was laid out left to right; after Undo, focus fell to the conversation list; the toolbar strip assumed four tools |
| Measured | Controller first open 56–85 ms; Controller endpoint round trip about 1 ms; warm instruction to applied 139 ms (Demo); 40 switches median 3.3–3.6 ms; private memory +1 to +7 MB over 40 switches; shutdown 0.2–0.3 s. Details are in AI Menu's `docs/floatingtools-controller.md`. |
| Real-provider accuracy | Not measured. The Controller evaluation is prepared and needs separate authorization. |

### Verification: paid-request trust boundary (4 December 2026, unlocked desktop)

| Check | Result |
|---|---|
| Controller tool, client and protocol tests | 194 of 194 passed (new: AI Menu's access answers keep the instruction and an Undo handle; "Not sent" lines; recovery naming AI Menu's Settings → FloatingTools in English and Hebrew) |
| Panel runtime, design-system ratchet and text-history inventory tests | 256 of 256 passed on two consecutive runs (focus returns to the composer after a used button). An earlier run of the same set reported one failure without details and was not reproduced. |
| Two-process, English and Hebrew (Release FloatingTools, AI Menu's endpoint with access on, Demo) | Passed: refused until allowed in AI Menu (AI Menu saw this exact Release executable path for the FloatingTools process), the full earlier scenario, then Forget refusing the next instruction before the model with the instruction kept, then AI Menu stopping, then normal close |
| Found by that run and fixed | After Send or Retry, focus fell to the tool's frame (dotted outline); every button in the Controller now hands focus back to the composer. The not-allowed instructions appeared twice; the conversation now shows a short "Not sent" line. |
| Paid evaluations | Not run |

### Verification: self-awareness, permissions and workflows, protocol version 3 (4 December 2026, unlocked desktop)

| Check | Result |
|---|---|
| FloatingTools, full suite | 6,760 passed, 0 failed |
| AI Menu, full suite | 1,363: 1,345 passed, 0 failed, 18 explicit tests skipped (run separately below) |
| Two-process, one at a time, against this FloatingTools build (Debug, isolated data folder) | All five passed: the fake-endpoint executor, the smoke run, control Off, and the Controller tool in English and Hebrew |
| Version 3 boundaries in the real process | Capabilities report content disclosure and destructive as unavailable and sending as Ask. Settings reads contain no keys. Notes, events and translation from a process that is not answering an instruction are refused `instruction_required` before anything runs. A batch with a dock step and an event refused the whole batch (the dock did not change). Note and calendar reads are refused `stage_gated`. |
| Found by that run and fixed | `settings.read shortcuts` was 13.5 KB, over the 12 KB that AI Menu passes to its model, because each Hebrew name character is escaped as six bytes. The Hebrew names were dropped from the wire (now 8.2 KB), and a test holds the whole catalog under 10 KB. Two shortcut codes and four item codes had no matching text in AI Menu; they now do. |
| Measured sizes | `capabilities.read` data 3.1 KB (34 operations); settings: languages 165 B, shortcuts 8.2 KB, AI models 703 B; state 649 B. AI Menu's Controller instructions are 4,262 characters, and its four Controller tool definitions are 5,571 characters. Reads are sent only when the model asks for them. |
| Evaluation | 486 corpus cases validated offline (72 FloatingTools, 50 Controller and 48 new version 3 cases). Offline Demo harness runs completed with 0 provider errors. No paid run. |

## Not in this version

- **Reading note or calendar text** (`notes.read`, `calendar.read`) is implemented and tested but unavailable: it would give your content to AI Menu's AI provider, and it stays off until its real-provider evaluation has passed.
- **Deleting** anything is not an operation. **Always allowing** translation is not offered: each send asks.
- The limits of same-user protection are in [controller-permissions.md](controller-permissions.md#limits-honest).

The Controller is the fifth tool, first in the default order (Controller → Translation → Notes → Quick Chat → Calendar).
