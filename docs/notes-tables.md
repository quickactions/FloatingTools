# Notes tables

## Using a table

- **Insert.** Choose **Insert table** from a text block's context menu or from the insertion menu between blocks. A 3 × 3 table with a header row is inserted. Inserting inside text splits it at the caret, and the keyboard starts in the first cell.
- **Edit.** Every cell is ordinary Notes text, so the following work as in a paragraph:
  - bold, italic, links, size, alignment and the formatting toolbar;
  - inline formulas and the math shorthand;
  - find;
  - Cut, Copy and Paste.
- **Move.**
  - **Tab** and **Shift+Tab** go to the next or previous cell and select its contents.
  - **Tab** in the last cell adds a row.
  - **Up** and **Down** on a cell's first or last line go to the cell above or below.
- **Change the structure.**
  - Right-click a cell, or use the small **⋯** button on the table's top edge. The button appears while the pointer or keyboard is in the table.
  - The commands are: insert a row above or below, insert a column before or after, delete a row or column, turn the header row on or off, copy the table (tab-separated text), and delete the table.
  - The menu is an overlay anchored to the button and moves nothing.
- **Undo.**
  - Each structural change is one undo step, and so is deleting the whole table.
  - In a cell, **Ctrl+Z** first undoes the latest change: a structural step that no typing has followed, otherwise the cell's own typing.
  - After **Delete table** the keyboard is on the page, so **Ctrl+Z** brings the table back with all its cells.
- **Selection.** The note has one text selection, shared by its paragraphs and cells. Selecting in another cell or paragraph, moving the keyboard there (a click, **Tab**, an arrow), or pressing elsewhere on the note collapses the previous selection to its caret, so it is not shown, copied, formatted or restored again. The formatting and AI toolbar, a context menu, the page's scroll bar, the find bar and switching to another window keep the selection they act on.
- **Layout.**
  - Columns share the width by their content and wrap their text.
  - A table whose columns cannot fit the panel (each needs at least 84 px) scrolls sideways inside its own frame. The page never scrolls sideways.
  - A table whose cells are mostly Hebrew runs right to left (its first column on the right). Each cell keeps its own text direction.

## How it is built

- **Model.**
  - `TableNoteBlock` (`$type: "table"`) holds rows of `TextNoteBlock` cells and a header-row flag. Adding the block type was additive: the format version did not change.
  - Older builds keep an unknown block as `UnknownNoteBlock` and write it back unchanged. Unknown properties on a table or row are kept.
  - Rows of different lengths are padded with empty cells when loaded.
- **View.** `NoteTableControl` shows one `NoteRichTextEditor` per cell, bound to that cell. This is the same editor paragraphs use; there is no second document model.
- **Selection.** Each cell and paragraph is its own editor, and an editor keeps its selection when the keyboard leaves it (the inactive selection stays visible on purpose, for the toolbar, the Formula Inspector and menus). `NotesSelectionOwnership` (on `NotesToolView`) keeps at most one of them: the editor the keyboard entered last, or the one a selection was made in last, owns the selection. The previous owner's selection is collapsed (not hidden) when another editor takes over or a press lands elsewhere on the Notes page, except on the toolbar, the Formula Inspector, a popup menu or a scroll bar.
- **Change tracking.**
  - `ActiveNoteEditor` tracks cell edits like any text edit: they mark the note changed and make an older structural undo step stale.
  - Cells are not structural owners: images, PDFs and formulas cannot be inserted into a cell.
- **Structural edits.**
  - Each one is computed by `NoteTables` on a copy and applied by `ActiveNoteEditor.ReplaceTable` as a single block replacement.
  - Undo snapshots hold copies, so replaced tables and their editors are released (covered by tests).

## Limits

60 rows, 10 columns, 360 cells and 4,000 characters per cell. The editing commands are disabled at a limit. A Markdown or HTML table past any of them is imported as readable text (one line per row, cells separated by " | "), with nothing cut.

## Import, transfer and export

| Path | Result |
|---|---|
| Markdown import (pipe tables) | Notes table. The header row comes from the Markdown header. Cell formatting, links and `$formulas$` are kept, and centred columns stay centred. `\|` in a cell is a pipe, in code and math too. |
| HTML import | Notes table. The header row comes from `thead`, or from a first row of `th` cells. Other `th` cells are bold. A `colspan` becomes empty cells. A table nested in another stays text. |
| Quick Chat → Add to Notes | Notes table, as a new note or appended to the last opened note, between the paragraphs around it. It is one Undo step. |
| Quick Chat copy → paste | A table, as with Add to Notes (selected cells, or the whole answer with its Copy button). Into a table cell: text. |
| Translation, screen OCR | Plain text, unchanged. |
| Word | A native, editable table. It is right to left for a Hebrew table, and the header row repeats on each page. Cell formatting is kept, and formulas become Office Math. |
| Markdown | A standard pipe table. A table without a header row gets an empty header, so no cell becomes a heading. A cell's line breaks become `<br>`; `|` is escaped. Exported tables import back as the same tables. |
| PDF | A vector table with selectable text. It fits the page width, with smaller text when there are more than five columns. Rows continue across pages, so nothing is cut. |

## Not supported

Merged cells, nested tables, per-cell colours or borders, column resizing by dragging, sorting, and formulas that compute. Images and PDFs cannot be placed in cells.
