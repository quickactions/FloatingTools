# Navigation, shortcuts and item management

Moving between tools, ordering them, keyboard shortcuts (one registry, customizable), selecting and deleting items, and the operations the Controller uses ([controller.md](controller.md)). How deletion, Undo and Redo work is in [item-history.md](item-history.md).

## Moving between tools

- **Previous / Next** (the ‹ › arrows in the panel header, Alt+PageUp / Alt+PageDown) step through the tools in the configured order and wrap around at either end.
  - The panel keeps its position, size (Standard or Large) and dock (side or top). Only the content changes, with no close-and-open animation.
  - The arrows show only while a tool is open (not on the Settings page). Their tooltips name the tool they open and the current keys.
- **Return to the last tool** (Alt+Q) goes back to the tool used before the current one, and pressing it again returns. From Settings, and with a closed panel, it opens the current tool.
  - With the shortcut guide open, it closes the guide instead: the tool stays, and the keyboard goes back to where the guide was opened from (from the Controller, its instruction box).
  - A Controller approval shows the Controller for a moment and then puts your view back. That visit is not counted, so Alt+Q still leads to the tool you chose before it. If you open or switch tools yourself while the question is up, your choice stands.
- **Ctrl+1 … Ctrl+5** open the tool at that position in the order. In the default order these are Controller, Translation, Notes, Quick Chat and Calendar. An order saved before the Controller existed keeps its four tools in place with the Controller first, so Ctrl+1 opens the Controller and the other tools move one key up.
- The toolbar's tool menu shows the five tools in two rows (four columns), and the expanded toolbar strip has five tiles.

The toolbar view model (`FloatingToolbarViewModel`: `NextToolCommand`, `PreviousToolCommand`, `ReturnToPreviousToolCommand`, `SelectToolAtCommand`) owns navigation. The header arrows, the shortcuts and `NavigationOperations` all use these same commands.

### Opening from another program

Two global shortcuts, **Open Controller** and **Open current tool**, have no keys until you give them some (Settings → Keyboard shortcuts).

- **Open Controller** opens the Controller wherever it is in the tool order. **Open current tool** opens the tool you used last.
- Each shows the app if it is hidden, opens the panel, brings it forward and puts the keyboard in the page's input. This also happens when the tool is already on screen.
  - An input of that tool that already has the keyboard (a name being changed, an event being written, a search) keeps it.
  - Otherwise: the Controller's instruction box; Translation's text box (or the saved words search); the Quick Chat message box; in Notes, the note's text where you were, or the overview's search; in Calendar, an open event editor or events search.
  - A page without an input (a tool's settings, the PDF reader, the calendar month) stays as it is, and the panel itself takes the keyboard, so Esc and the shortcuts work. Nothing is switched or expanded to find a box.
- They only navigate: nothing is typed, sent or approved. They do nothing while a screen capture is in progress or the toolbar is being dragged.

### Escape, and Escape again

Esc first closes what is open on top (a menu, the guide, a find bar, a rename, an editor), then the panel. When Esc closes the panel, the toolbar takes the keyboard, and **a second press reopens** the tool or Settings. The offer ends as soon as the toolbar loses the keyboard or anything else opens something. A held key counts once. Esc is not a global shortcut: it does nothing while you work in another program.

## Docking the panel

The toolbar cube moves the panel between the top edge and the two sides.

| Gesture on the cube | Docked on a side | Docked on top |
|---|---|---|
| Click | opens or closes the panel | opens or closes the panel |
| Double-click | moves to Top | moves to the preferred side |
| Triple-click | moves to the other side | moves to the side opposite the preferred one |
| Drag | docks on the edge you drop it next to | docks on the edge you drop it next to |

- The **preferred side** follows the app language: left in English, right in Hebrew. It is not a separate setting.
- A click waits for the Windows double-click time before it acts, and so does a double-click, so that a triple-click moves the panel once. A fourth click does nothing. A drag that starts on the second press cancels the double-click.
- A double- or triple-click centres the panel along the new edge, with the toolbar attached to that edge beside it. A drag to a side keeps the height you drop it at.
- A move keeps the tool, whether the panel is open, its size and zoom, and what you were typing: drafts, the caret and selection, and an unfinished note title, image title, formula or calendar event. Closing the panel, or switching tool, still cancels an unfinished note or image title.
- If the keyboard was in the panel when you pressed the cube, it goes back there after the move. The panel comes back without taking the foreground, so a window you switched to mid-drag keeps it; opening the panel yourself still activates it.
- An API key typed but not saved in AI settings is cleared whenever the panel is hidden, a move included.

## Tool order

**Settings → Tools** lists the tools in order:

- **Drag** a row to a new place. A line shows where it will land.
- **Keyboard:** click a row or Tab to it, then press Alt+Up / Alt+Down; Up / Down move between rows. The ↑ ↓ buttons do the same.
- **Reset** restores the default order: Controller, Translation, Notes, Quick Chat, Calendar.
- **Undo:** each change is one action, so Ctrl+Z on the Settings → Tools page undoes it and Ctrl+Y redoes it (on the other Settings pages Ctrl+Z never reorders tools out of sight; a text box keeps its own undo) (see [item-history.md](item-history.md)).
- Reordering never opens or activates a tool.

The order is saved as `ToolOrder` in the settings file.

- It is the single source of truth: the toolbar, the arrows and Ctrl+1…5 all read it.
- A saved order is normalized when loaded:
  - Unknown names are ignored and duplicates are dropped.
  - A tool missing from it (for example one added in a later version) is placed after the tool that comes before it in the default order. The user's order for the other tools is kept.
- The Controller is part of the order like any other tool. An order saved by an earlier version (four tools) gets the Controller first, because no tool comes before it in the default order. AI Menu can move tools through `order.move` and `order.reset`, recorded in the same tool-order history as a change in Settings ([controller.md](controller.md)).

## Keyboard shortcuts

All shortcuts are listed in one registry (`Services/Shortcuts/ShortcutCatalog.cs`). The guide is generated from it, Settings edits it, and the panel's shortcut router and the global hotkeys read their keys from it.

| Scope | Shortcuts | Can be changed |
|---|---|---|
| Anywhere in Windows (global) | Show or hide (Ctrl+Alt+H), capture and translate (Ctrl+Alt+T), capture text (Ctrl+Alt+C), Open Controller (not set), Open current tool (not set) | Yes |
| In FloatingTools | Next / previous tool (Alt+PageDown / Alt+PageUp), return to the last tool (Alt+Q), tool 1–5 (Ctrl+1…5), shortcut guide (F1) | Yes |
| In FloatingTools | Zoom (Ctrl+Plus / Ctrl+Minus / Ctrl+0), close a menu then the panel (Esc), Undo (Ctrl+Z), Redo (Ctrl+Y, Ctrl+Shift+Z), move a tool in Settings → Tools (Alt+Up / Alt+Down) | No |
| In a tool | Search (Ctrl+F, also in Settings), lists (Ctrl+A, Ctrl+Click, Shift+Click, Delete, Esc), Notes, Quick Chat, Translation and PDF reader keys, Back in narrow Settings (Alt+Left, mouse back button) | No |
| In a text box | Typing, select all, copy and paste, Notes formatting (Ctrl+B, Ctrl+I, Ctrl+K, Alt+F10) | No |

### Choices made in the audit

- **Kept** every established shortcut with its keys: the three global ones, Ctrl+1…4 (now 1…5), zoom, Ctrl+F, Esc, F3, Notes formatting, Enter to send or translate, and text editing.
- **Alt+PageDown / Alt+PageUp** for next and previous. Nothing else in the app used them, they are not typing keys, and Windows does not reserve them.
- **Alt+Q** for the last tool. It was unused and is easy to reach with one hand.
- **F1** opens the guide. It was unused, and F1 is the expected key for help.
- **Alt+1…9 were not added.** Ctrl+1…4 (Ctrl+1…5 since the Controller became a tool) is already established for the same job, and a second set would only add conflicts with menu access keys.
- **Ctrl+Z / Ctrl+Y** are not customizable: text editing in every input uses them, and the item history follows the same keys.

### Customizing

In **Settings → Keyboard shortcuts**, only the shortcuts marked "can be changed" above are listed, each with its scope.

- **Change a shortcut:** click its keys and press the new combination.
  - Esc cancels and Backspace turns the shortcut off.
  - Leaving the field (a click elsewhere, Tab) cancels recording.
  - While recording, every key goes to the recorder, so no shortcut runs.
- **Reset** returns one shortcut to its default, and **Reset all** returns every shortcut to its default.
- **Conflicts are refused, never resolved silently.** The message names the shortcut that already uses the combination, and nothing changes. Combinations that Windows owns (Alt+F4, Alt+Tab, Ctrl+Esc and others) are refused.
- **Rules that keep typing safe:**
  - An in-app shortcut needs Ctrl or Alt, or a function key.
  - Ctrl+Alt with a letter or digit is refused because it is AltGr on some keyboards.
  - A global shortcut needs two modifiers, so other programs keep their keys.
- **Not set and Off:** a shortcut that never had keys shows **Not set**; one you turned off shows **Off**.
- **Saving:** changes are saved as `Shortcuts` in the settings file, and only customized entries are written.
- **Loading:** saved entries are checked against each other and against the fixed keys, not against other shortcuts' defaults, so swapped keys come back as you set them.
  - If a later version makes one of your keys the default of another shortcut, your choice keeps the key and that shortcut shows Not set until you move yours.
  - An entry that is unreadable, breaks the rules or uses a fixed key is ignored, and the default applies. Of two saved entries with the same keys, the one listed first in the registry keeps them.
  - A key that was saved for an app shortcut before it became fixed (Alt+Up, Alt+Down) is ignored in the same way.
- **Global hotkeys:** changing one re-registers the global hotkeys at once. If another program already holds a combination, Settings says which shortcut is unavailable, and the others keep working.
- **Keyboard layouts:** shortcuts match Windows virtual keys, not the characters typed. Switching between the standard US English and Hebrew layouts keeps the same virtual key on each letter, digit and navigation key, so those shortcuts stay where they are.
  - A virtual key is not a physical position: on layouts that move letters (AZERTY, Dvorak and others) a shortcut follows the letter.
  - Punctuation keys can sit elsewhere in another layout, and the name shown for one (for example "Semicolon") is the US layout's.
  - The automated tests use virtual keys only. They do not switch the Windows layout, so layouts are checked by hand.

### The shortcut guide

The guide's shortcut (F1 unless you change it), or **All shortcuts** in **Settings → Keyboard shortcuts** or **Keyboard shortcuts guide** in **Settings → Help & about**, opens the guide. It is a compact overlay anchored inside the panel.

- **Content:** it is grouped (Global, Navigation, Panel, Undo, Lists, Notes, Quick Chat, Translation, PDF reader, Text) and shows the current keys, because it is generated from the registry.
- **Language:** it has its own English / עברית switch. Hebrew lays it out right-to-left, while keys keep their left-to-right order.
- **Search** filters by name or key.
- **Scrolling** uses the panel's shared scroll bar and smooth wheel. The bar sits at the reading end: the right in English, the left in Hebrew. It never covers the rows.
- **Closing:** Esc, Alt+Q (or the key you gave "return to the last tool"), a click outside or the close button closes it, and focus returns to where it was, or to the page's input when that is gone. It never changes the panel's layout.

## Selecting and deleting items

Every deletable item has the same small X button, using the shared style.

| Collection | The X | Multi-selection |
|---|---|---|
| Notes overview | At the end of each row, always visible | Yes |
| Quick Chat conversations | At the end of each row, always visible | Yes |
| Translation history | At each entry's corner, shown on hover or keyboard focus | Yes |
| Calendar day events | At the end of each event, shown on hover or keyboard focus | No: a day has at most five events |

Other collections were evaluated and left as they are:

- **Attachments in the Quick Chat composer** and **image, formula or PDF blocks in a note** are parts of something being edited. They keep their own remove actions and the composer's or note's own Undo.
- **Saved words** keep their "Remove" text action next to "Copy" in the expanded word. Saving a word again takes one click from any translation, so saved words were not added to the item history in this batch. That is a possible follow-up.

**Selecting:**

- **Ctrl+Click** adds an item to the selection or removes it.
- **Shift+Click** selects the range from the last clicked item, and Ctrl+Shift+Click adds a range.
- **Select** in the tool's menu or list footer starts selection mode, in which a plain click toggles an item.
  - In Notes and Quick Chat each row shows a check box. Clicking the box or the row toggles that item, once per click.
  - Translation history shows the selection as a tint on the entry.
- In selection mode a bar above the list shows the count with **All**, **Clear**, **Delete n** and **Done**.
- **Ctrl+A** selects all items in the list, but never while typing in a text box. There it selects the text as usual.
- **Delete** deletes the selection and **Esc** leaves selection mode.
- Space or Enter on a focused row toggles it.

**Safeguards:**

- Only visible items can be selected. A search that hides an item deselects it, so Delete never removes something hidden.
- Closing the list (the Notes overview, the chats list) ends selection mode.
- Deleting is one undoable action, and the undo notice ("3 notes deleted — Undo") replaces a confirmation dialog.
- Read-only notes cannot be deleted.

The behaviour lives in `Services/Selection/ItemSelection.cs` (the model, shared by all three lists), `SharedUi/Controls/ItemSelectionBehavior.cs` (clicks and keys) and `Controls/ItemSelectionBar.xaml`.

## Overlays

The guide, the undo notice and the selection bar follow one set of rules:

- They are anchored in the panel or header and never move other content.
- Esc closes them, and so does a click outside where it applies.
- Focus returns to where it was.

## Operations used by the Controller

The Controller ([controller.md](controller.md)) lets Adaptive AI Menu call a closed set of these operations over a current-user named pipe while **AI Menu control** is on. It uses navigation, tool order and the tool-order and item Undo, but never deletion. The operations are in `Services/Operations/NavigationOperations.cs`; window and appearance operations are in `WindowOperations.cs` and `AppearanceOperations.cs`. These operations validate their input and return a structured `OperationResult`: a status, a value, a message and a failure code.

- **`NavigationOperations`**
  - Open a tool, next, previous and last tool.
  - Read the order and set it (every tool exactly once, otherwise `InvalidInput`).
  - Read the navigation state: the active tool, whether the panel is open, the order and the previous tool. It never returns tool content.
- **`ItemOperations`**
  - Preview a deletion by item ids.
  - Delete after approval, as one undoable action.
  - Undo and redo per context, and read history counts (no titles or content).
  - A deletion needs an `IItemDeletionApprover`, the person's decision. No approver exists today, so every operation deletion is refused (`approval-unavailable`).
  - Model output is never an approval, and no operation runs arbitrary code or controls the computer.

## Performance

### Switching tools

Two findings, both fixed:

- **Calendar looped its layout on every switch.** When Calendar became visible again, its reading-position restore re-applied the scroll offset on every layout pass until it completed. Each call invalidates layout even when the offset is unchanged, so WPF ran about 150 layout passes on each warm switch to Calendar (Translation needs 2).
  - The restore now scrolls only when the offset actually differs.
  - The regression test `WarmSwitchToCalendar_SettlesInAFewLayoutPasses` counts layout passes rather than milliseconds.
- **Settings file write.** Switching wrote the settings file synchronously, on the UI thread, on every switch, to remember the last tool. That write is now deferred to an idle moment (and to exit at the latest), so the next tool appears without waiting for the disk.

**What did not change:**

- Each tool's view is still created on its first activation and kept while the app runs. Keeping the views is what preserves each tool's state: scroll position, drafts, an open note and its editor history, a Quick Chat reply streaming in the background.
- The PDF reader's engine is still released after a quiet minute, and OCR after two (see [ocr-and-translation.md](ocr-and-translation.md)).
- The measurements below show the kept views' memory does not grow with repeated switching. Releasing a hidden view would make the next switch to it as slow as the first and risk losing state, so views are not released.

**Measurements.** The opt-in probe `tests/FloatingTools.Tests/Views/PanelVisibilityRuntimeTests.SwitchProbe.cs` (`FLOATINGTOOLS_SWITCH_PROBE=1`) drives a real toolbar, panel and window coordinator. It times each switch from the command until the dispatcher is idle.

The probe ran three times on the build before this batch and three times on this build, back to back under the same load, in Release, locally on Windows 11 (December 2026). Ranges are across the three runs:

| | before | after |
|---|---:|---:|
| first activation: Notes / Quick Chat / Calendar (ms) | 343–398 / 124–166 / 156–183 | 336–364 / 142–236 / 155–185 |
| warm switch, median of 160 (ms) | 12.9–13.2 | 7.8–8.2 |
| warm switch, 95th percentile / max (ms) | 90–109 / 106–132 | 17–19 / 26–29 |
| warm switch to Calendar, median / 95th percentile (ms) | 66–88 / 98–123 | 8.0–8.5 / 10–13 |
| warm switch to Translation / Notes / Quick Chat, median (ms) | 6.0–6.2 / 5.4–5.7 / 15.3–15.8 | 7.3–7.8 / 6.1–6.2 / 13.8–14.8 |
| managed heap change over 160 switches (MB) | +1.0 to +1.2 | +0.8 |
| private bytes change over 160 switches (MB) | +34 to +44 | +26 to +31 |

- **Calendar** now switches as fast as the other tools. That removes the slow tail of switching overall: the 95th percentile fell from about 100 ms to under 20 ms.
- **Translation and Notes** take about 1 ms longer than before. The header now has the navigation arrows and the undo notice, which lay out on every switch.
- **First activations** vary with load and did not change measurably. Absolute times depend on the machine: an earlier, quieter session measured about half these first-activation times, with the same before/after pattern.
- **The deferred settings write** makes no measurable difference on this machine's fast disk. It removes disk I/O from the UI thread on every switch, which matters on slower or busy disks.
- **Memory is stable.** Kept views do not grow the managed heap with repeated switching.

### History memory

History is bounded at 20 actions per context. Retained notes are the objects that were already in memory, and retained Quick Chat conversations are summaries only (their files are on disk). Nothing is kept after exit.

### No forced cleanup

There is no periodic forced garbage collection and no working-set trimming in the product. The full collections in the probes are part of the measurement only.
