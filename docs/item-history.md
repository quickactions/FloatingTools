# Item history: deletion, Undo and Redo

How FloatingTools deletes items so that Ctrl+Z can bring them back. It covers notes, Quick Chat conversations, Translation history entries, Calendar events and the tool order. It explains how Ctrl+Z chooses between the text you are typing and the tool's items, how long deleted items stay restorable, and what is cleaned up and when.

The code is in `Services/History` (`ApplicationHistory`, `ReversibleAction`, `UndoNoticeModel`), each tool's deletion path (`NotesToolViewModel.Deletion.cs`, `TranslationToolViewModel.Deletion.cs`, `QuickChatViewModel`, `CalendarToolViewModel`) and the panel's key routing (`Views/PanelWindow.Navigation.cs`).

## Guarantees

- **A deletion is one action.** Deleting one item, a selection of items, or clearing the Translation history is recorded as one action, and a single Undo restores all of it.
- **Undo restores the item itself.** The same identity, content, formatting, metadata and position come back:
  - **Notes:** blocks, images, PDFs, formulas, tables, title, dates, extension data and the note's own document-undo history. A note that was open opens again.
  - **Quick Chat:** messages, images, draft, title, dates and the conversation's place in the list.
  - **Translation:** each entry at its place in the date order.
  - **Calendar:** the event with its date, text and order within the day.
- **Files are kept while Undo is possible.** Images, PDFs and Quick Chat conversation files stay on disk until the deletion becomes final.
- **No silent overwrite.** If an item with the same identity exists again, Undo refuses and reports a conflict instead of replacing it. A Translation restore that would push the history past its limit is also refused, because it would silently drop the oldest entries.
- **Honest results.**
  - A restore is reported only after it has been saved.
  - If saving fails, the item is not shown as restored, the step stays in history and the notice says the Undo failed.
  - If a deletion's own save fails, nothing is deleted and nothing is recorded.
- **Deleted items stay deleted.**
  - Notes saves the in-memory list, which no longer holds a deleted note, so a later save does not bring it back.
  - Notes AI requests are cancelled when the note leaves the editor, and AI results are never applied without a click.
  - Deleting the Quick Chat conversation that is streaming stops the reply first and saves the partial answer into the set-aside file. Undo then restores it as it was, and no late chunk can recreate the conversation.
  - A late Translation result adds a new entry; it never restores a deleted one.
- **Undo never reaches another tool.** Each tool has its own history.

## Architecture

`ApplicationHistory` keeps one bounded undo/redo stack per `HistoryContext`: Notes, Quick Chat, Translation, Calendar and Tool order. Each entry is an `IReversibleAction` with four parts:

- **Description:** "Note deleted", "3 chats deleted", "Translation history cleared".
- **Undo and Redo:** each returns a `HistoryResult`: Succeeded, NothingToDo, Failed or Conflict, with a message.
- **Release:** called exactly once, when the action leaves history for good.

When the action is still in effect at that point, Release makes the deletion final:

- Notes deletes asset files that no other note or undo snapshot uses.
- Quick Chat deletes the `{id}.deleted` file and the images only that conversation used.

When the action had been undone, Release has nothing left to do.

Other rules:

- Only one Undo or Redo step runs at a time. A key press during a step's save is ignored rather than queued.
- An exception from a step becomes a Failed result; it never crashes the app.
- A new action clears that context's redo steps, and those steps are released.

The tools record their deletions:

| Item | What deletion does now | What Undo does |
|---|---|---|
| Note | Removed from the list and saved. The note object stays in memory, and its asset files count as in use. | Inserted at its old index, saved, and opened again if it was open. |
| Quick Chat conversation | Removed from `index.json`. `{id}.json` is renamed to `{id}.deleted`, and images stay. | The file is renamed back, the summary is put back at its index, and the list is saved. |
| Translation entry | Removed from the history store. | Restored to the store and reinserted in date order. |
| Calendar event | Saved without it. | Saved with it again. |
| Tool order | The new order is saved. | The previous order is saved. |

## How Ctrl+Z is routed

`PanelWindow` sees Ctrl+Z, Ctrl+Y and Ctrl+Shift+Z before the tool views do (`PreviewKeyDown`). It decides in this order:

1. **The shortcut recorder.** While Settings records a shortcut, every key belongs to the recorder.
2. **A focused text box** with something to undo (or redo) handles the key itself. This covers native and grouped text history, the Notes editor and every input. Text undo always comes first.
3. **A shown note** gives the key to the Notes document history (images, formulas, tables, PDFs) when it can act, exactly as before.
4. **The active tool's item history.** On the Settings page this is the tool-order history.
5. Otherwise the key is not handled.

Redo follows the same order, so Ctrl+Y first re-types text before it redoes an item action. Ctrl+Z on a closed panel does nothing.

## Lifetime and cleanup

- **This session only.** History lives in memory, with at most 20 actions per context (`MaximumEntriesPerContext`).
  - When a 21st action is recorded, the oldest one is released and its deletion becomes final.
  - **Nothing is restorable after a restart.**
- **At exit**, the exit workflow runs "Item history cleanup" (`ReleaseAllAsync`) while every store is still open. All deletions become final, and the history accepts no new actions.
- **After a crash**, the exit cleanup did not run:
  - Quick Chat deletes leftover `*.deleted` files at the next start, before the library is used, and then removes images no conversation uses (its existing startup sweep).
  - The asset files of a deleted note can remain in the Notes assets folder, unreferenced. They take only disk space. Notes has no startup sweep, on purpose: it removes an asset only when a specific deletion becomes final and nothing else uses it. A file that a newer build's data may mention is never deleted.
  - A crash never brings a deleted item back, because the saved lists no longer hold it.
- **Memory:**
  - A retained note is the same object that was shown. A retained Quick Chat conversation is a summary only, since its messages are in the set-aside file.
  - Translation and Calendar keep the plain entries.
  - The bound of 20 actions per context caps what is held. See [navigation-and-shortcuts.md](navigation-and-shortcuts.md#performance) for measurements.

## The undo notice

After a deletion, the panel header shows a compact notice in place of the tool title, for example "Note deleted — Undo" or "3 notes deleted — Undo".

- **Layout:** it never moves or covers tool content, and the header keeps its size.
- **Duration:**
  - About 7 seconds after an action.
  - About 4 seconds after a successful Undo or Redo (no button).
  - About 9 seconds for a failure.
  - It stays while the pointer is on it or it has keyboard focus.
- **Undo button:** reachable with Tab, and it undoes the action the notice names, in that notice's context.
- **One at a time:** a new notice replaces the current one instead of stacking.
- **Ctrl+Z** keeps working after the notice disappears, for as long as the action is in history.
- **Switching tools** dismisses the notice, but the history is unchanged.

## Multi-selection and the safeguard

Notes, Quick Chat and the Translation history can select several items (see [navigation-and-shortcuts.md](navigation-and-shortcuts.md#selecting-and-deleting-items)). Deleting a selection is one action, and the undo notice with Ctrl+Z is the safeguard, so there is no confirmation dialog.

Selection covers only the visible items: a search that hides an item deselects it, so Delete never removes something the person cannot see. Calendar has an X per event but no multi-selection, because a day holds at most five events.

## Operations used by the Controller

`ItemOperations` (in `Services/Operations/NavigationOperations.cs`) deletes items identified by id, previews a deletion, and reads the history counts (no titles or content). It also runs Undo and Redo for a context.

A deletion runs only after an `IItemDeletionApprover`, the person, approves the preview. No approver is configured today, so every operation deletion is refused with `approval-unavailable`. Nothing generated by a model can delete on its own.

The Controller ([controller.md](controller.md)) exposes only `history.undo` for these contexts: AI Menu can undo a deletion (restore), but cannot delete or redo one (`redo_not_allowed`). A Redo that would delete again stays in FloatingTools' own UI. The tool-order history accepts both Undo and Redo, each guarded by the expected order.
