# Item history: audit and integration points

Groundwork for reversible deletion and a shared Undo/Redo for item management (notes, Quick Chat conversations, Translation history entries, Calendar events, tool order). It records how deletion and undo work today and where a shared history should connect. Nothing here is implemented yet. The implementation belongs to the Navigation, Shortcuts & Unified Item Management batch, together with multi-selection and bulk deletion.

## What exists today

### Undo that already exists

| History | Scope | Where | Notes |
|---|---|---|---|
| Text editing | One text input | `SharedUi/Text/GroupedTextHistory` (TextBoxes), the Notes rich editor's own history | Ctrl+Z/Ctrl+Y while the input has focus. Must keep priority. |
| Notes document | One note's blocks | `Notes/ActiveNoteEditor` (`PushUndoSnapshot`, `TryUndoDocumentOperation`, 30 steps per note) | Structural edits: images, PDFs, formulas, links, tables (inserting, deleting, adding or removing rows and columns), appended content. A step is valid only while the note's text revision matches, so it never fights text undo. Kept in memory per note id and dropped when a note is deleted (`DiscardUndoHistory`). |
| Notes shortcut routing | Notes view | `Notes/NotesHistoryShortcutRouter` | A focused text input owns Ctrl+Z. Otherwise document history is used, but only if it can act. This is the model for context-aware routing. |
| Translation composer | Composer text | `UndoableComposerChangeRequested` | Text placed by another tool can be undone in the composer. |

### How items are deleted

| Item | Path | Confirmation | What is removed, and when |
|---|---|---|---|
| Note | `NoteCollectionViewModel.DeleteNoteAsync` | Overview action | Removed from the list and saved. Its assets (images, PDFs) go to `DeleteUnreferencedAssetsAsync` immediately, which keeps any file still referenced by another note or an undo snapshot. The note's undo history is discarded. |
| Quick Chat conversation | `ActiveQuickChatConversation.DeleteConversationAsync` → `JsonQuickChatLibrary.DeleteConversationAsync` | Dialog ("Delete this chat?") | Removed from `index.json`. `{id}.json` and its image assets are deleted at once. |
| Translation entry | `TranslationToolViewModel.DeleteEntry` / `ClearHistory` | None | Removed from the history store immediately. |
| Calendar event | `CalendarToolViewModel.DeleteEventAsync` | None | A new entry list is persisted without it. Nothing changes if saving fails. |

None of these deletions can be undone today. In every case the data and its files are removed as part of the delete.

## Integration points for the shared history

1. **One application action history, per context.** A bounded history (for example 50 actions) whose entries carry a *context*: Notes overview, Quick Chat chats, Translation history, Calendar or toolbar. Ctrl+Z/Ctrl+Y act on the entries of the context that has focus. Routing follows the Notes router's rule: a focused text input or the note editor first, then the item context, then nothing. An action in another tool is never undone from here.
2. **Deletion becomes "remove, keep restorable".** Each tool's delete path is split into:
   - remove the item from what is shown and saved;
   - hand back an *undo record*: the item's full saved form (same identity, content, metadata, formatting, drafts) and the names of its files.

   Files are **not** deleted at that point. They are released only when the record leaves the history (evicted or on exit), through each tool's existing conservative cleanup. For Notes that is `DeleteUnreferencedAssetsAsync`, which already honours other references.
   - Notes: the record is the `NoteDocument` (blocks, images, PDFs, manual title, extension data) plus its document-undo snapshots if they are to survive.
   - Quick Chat: the conversation file content, its index summary (title, draft, times) and its image assets. `JsonQuickChatLibrary.DeleteConversationAsync` would move the file to a pending area instead of deleting it.
   - Translation: the `TranslationEntry` and its position.
   - Calendar: the cloned entry. Restoring persists the list with it again through `TryPersistEntriesAsync`.
3. **Restore must report honestly.** Undo restores the record and persists it. If persisting fails, the item is not shown as restored and the Undo is reported as failed, never as done.
4. **Multi-item deletion is one record** holding several items, restored together.
5. **Notification.** After a deletion, a small transient notice ("Note deleted — Undo") outside the panel's layout flow, dismissed automatically. Ctrl+Z keeps working after it disappears, for as long as the record is in the history.
6. **Tool reordering** and similar setting-level changes are records holding the previous value.

## Compatibility of current work

- The Quick Chat delete button now uses the shared `FloatingToolsSharedRemoveItemButtonStyle`. It only *asks*: the command opens the existing confirmation, and the tool decides what deletion means. When deletion becomes undoable, the same button and style stay; only the tool's delete path and the confirmation policy change.
- "Add to Notes" appends to the end of a note as one Notes document-undo step (`ActiveNoteEditor.AppendBlocks`). That is per-note history and needs no application-level record.
- No temporary or tool-specific deletion history was added in this batch.
