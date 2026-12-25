# Floating composers: Quick Chat and Controller (FT-09)

The Quick Chat composer can be taken out of the panel into a small always-on-top window and holds up
to five unsent drafts. This page records the rules; the code is
`ViewModels/QuickChatDetachedComposerViewModel.cs` (the drafts),
`ViewModels/QuickChatViewModel.DetachedComposer.cs` (the only place that talks to the conversation),
`Views/QuickChatFloatingComposerWindow.xaml` (the window) and
`Views/QuickChatFloatingComposerPresenter.cs` (opens and closes it).

The Controller's composer floats in the same window, and **Send to…** takes one draft to another tool;
both are described at the end. The window, tabs and layout classes keep their `QuickChat…` names.
`ViewModels/FloatingComposerContracts.cs` is what the window needs from either tool.

## Detaching and returning

- The **float** button in the composer footer takes the composer, with its unsent text, out of the
  panel. Once the window is up the **panel closes** and the keyboard is in the floating draft. It is unavailable while images are attached or a question is being edited: both belong to
  the panel's composer.
- If the user opens the Quick Chat panel by hand while the composer floats, the panel shows a notice ("Composer is floating · drafts go to
  “…”") with **Return** in place of the composer. Sending from the panel is off until it returns.
- The window is dragged by its title bar and resized by its edges or corner grip (see Size and position). Double-click the title bar, the chevron, or Esc folds it to a
  slim bar (drafts count and the chat they go to); the chevron or double-click unfolds it to the size it
  had. Its place and expanded size are kept for the next time within the session. Alt+F4 is the same as **Return**: text is never discarded
  by closing.
- **Return** (title bar, or the panel's notice) combines the drafts into editable text in the panel
  composer, moves their images into the composer's own attachment strip (in tab order) and sends
  nothing; the panel opens again on the originating conversation. One draft with text comes back exactly as written; several come back
  with a heading each (`Draft 1:` …, numbered as displayed, empty drafts skipped).
- The conversation the drafts came from is opened again by Return when it can be (not while a reply is
  being written elsewhere, not if it was deleted); otherwise the text lands in the open chat's composer
  with a status line saying so. Return never sends.

## Drafts and the anchor

- **+** adds a draft (at most five), selects it and focuses its text. Tabs (1–5) switch drafts; each
  draft keeps its own text; switching starts a fresh undo history so Ctrl+Z never edits another draft.
- Every draft belongs to the conversation that was open when the composer was detached (the
  *anchor*). Changing the visible conversation in the panel does not change it.
- A conversation with nothing sent is not in the saved list. Its anchor is remembered as a blank chat
  and a send opens a blank chat again under the **same identifier**. A *saved* conversation that was
  deleted is never replaced silently: the send is refused and the drafts stay.

## Layout

Title bar: **Return** and the title at the leading edge, **Close (X)** at the opposite edge with **Fold** beside
it. One action row under it: the numbered tabs and **+** at the leading edge (+ is disabled at five drafts), and at
the opposite edge the **three-dot menu** (Send to…, Reset size, Reset text size), the active draft's paperclip and count, **Send all drafts**
(stacked-drafts icon and count; shown only when two or more drafts have text or an image) and the accent send arrow,
which sends only the active draft. A flat editor fills the rest; a thin shared focus border marks the keyboard. No
divider lines. A subtle grip in the bottom-end corner resizes the window. All text is localized (English and
Hebrew from `NotesStrings`) and the whole window, including the send arrow and the grip, mirrors for Hebrew.

## Close, Return and Escape

- **X** closes directly when every draft is empty. If any draft has text or an image it asks "Discard all
  drafts and their images?" with **Discard drafts** (removes the draft images, closes, opens nothing, sends
  nothing) and **Keep editing**. **Return** is unchanged: the drafts go back to the Quick Chat composer unsent.
- **Esc** in the floating composer: each distinct press folds it, the next unfolds it (a held key is ignored; the
  keyboard moves to the window when it folds). While the discard question is up Esc answers "Keep editing". It
  never discards or sends. Editor and menu Escape handling is unchanged.
- The main panel keeps its own Esc flow: Esc closes the panel and takes the keyboard to the toolbar; another
  distinct Esc there reopens it; the next closes it again. The sequence ends when focus leaves FloatingTools or
  anything else happens (`ToolbarWindow.ArmEscapeReopen`).

## Size and position

- **First open of the app session:** next to the launcher cube. Top dock: below the cube, centered on it. Left/right
  dock: beside the cube toward the middle of the screen, top-aligned with it. If it cannot sit there comfortably
  (less than a margin from the work-area edge, or under ~300 DIP of room below a top-docked cube) it is centered in
  that monitor's work area (`FloatingComposerPlacement.FirstOpen`, cube geometry from
  `WindowCoordinator.GetFloatingComposerLauncher`).
- **Default size** 420 DIP wide; the height is *measured*: title bar + action row + exactly one line of the editor
  at its font (about 134 DIP at 100 % scale). No other minimum height; minimum width 400 so five tabs and every
  icon stay usable. Never larger than the usable area of its screen.
- **Auto-grow:** the window grows with the active draft's text (whole-pixel steps, so a fraction of a pixel never
  shows a scroll bar), up to 420 DIP or the usable height if smaller, then the editor scrolls. It shrinks back
  toward the size the user chose. A taller size chosen by hand is never limited by that cap.
- **Chosen size vs temporary growth:** only a manual resize (grip or edges) or Reset size changes the saved
  size. After either, auto-grow waits for the next edit.
- **No resize jitter:** the grip is dragged with the mouse captured and absolute screen positions (size = size at
  the start + movement, no accumulated deltas). Every movement is **one** native change of place and size together:
  setting width, height and left one after the other moved the window several times per step, and in Hebrew the
  right edge, which must stay still, jumped out and back each time. A drag stops at the work area's edge. Windows'
  own edge drags are limited the same way inside `WM_SIZING`; the window is never moved back during the loop,
  because Windows would put its own rectangle back at the next mouse move and the two would alternate. Auto-grow is
  off for the whole grip drag and for Windows' size-move loop (`WM_ENTERSIZEMOVE`…`WM_EXITSIZEMOVE`), and a
  growth still due when the button is released happens once, after it.
- **Reset size** (menu item, or **Ctrl+0** while the floating composer has focus) restores the compact default at
  once and keeps the same physical top-left (Left/Top never change, in Hebrew too; clamped only if it would leave
  the screen). Tab, text and attachments are untouched. The panel's own Ctrl+0 (panel zoom) is unchanged.
- **Text size:** pinching on a touchpad (Windows sends it as Ctrl + wheel, so Ctrl + mouse wheel does the same)
  makes the editor's text larger or smaller, 10 to 32 px; the title bar, tabs and icons keep their size. A plain
  two-finger scroll scrolls the draft. The steps are the panel's own (`SharedUi/Controls/PinchSteps.cs`). The window
  then grows or shrinks for the new text by the auto-grow rules above, from the size the user chose. Pinching while
  the window is being resized, or folded, does nothing. **Reset text size** in the three-dot menu restores the
  default text and leaves the window's chosen size; Ctrl+0 resets the window's size and leaves the text. The text size is kept for the
  app session.
- Once the user moves or resizes it, position and chosen size are remembered for the app session across
  fold/unfold, Return and the next detach (a window never touched opens by the cube again); nothing is stored on
  disk, so they reset when the application exits.

## Images

- Ctrl+V in the floating editor pastes the clipboard image into the **active** draft with the same image
  import and limit as the panel (PNG/JPEG, at most 3 per message). Quick Chat supports images only —
  documents are not a Quick Chat attachment type, so they are not accepted here either.
- The paperclip shows the count for the active draft only. Clicking it opens the originating conversation
  in the panel. While the panel shows that conversation, the draft's images appear in its existing preview
  area with **Return** in place of the composer (and the preview's own × removes one). They are never shown
  under another conversation.
- **Send** sends the draft's own text and images only. **Send all** and **Return** carry the images of the
  drafts they combine, in tab order (Return may hold more than 3 images; the panel's own limit then applies
  to new additions). A draft with only an image counts as content.
- Text and images of every draft are kept when a send is refused or fails before the message is saved. On
  exit the images of unsent drafts are removed with the draft text saved for the conversation.

- The paperclip, its count and a small **X** are one control. The X shows only while the pointer is over the group
  or the keyboard is in it (or its menu is open); its room is always kept, so nothing moves, and Tab reaches it from
  the paperclip. The two are separate buttons (`FloatingToolsSharedRevealGroupStyle` and
  `FloatingToolsSharedGroupRevealIconButtonStyle`).
- The **X** removes images of the draft on screen, never another draft's. With one image
  it removes it at once; with several it opens a menu that names each (with its picture) and **Remove all images**.
  It uses the panel's own cleanup (`RemovePendingAttachmentAsync`), so the unsent file is deleted. Nothing can be
  sent or returned while a removal is running, whether it started at the X or at the × of the panel's preview:
  the panel's **Return** buttons follow the composer's `CanReturn`, and Return asks again after it has waited for
  the chat to open, then reads the drafts as they are at that moment.

## Sharp text

The shadow is cast by a separate surface behind the window's content. Do not put an `Effect` on an element that
contains text: WPF then draws the whole subtree through an off-screen bitmap, and at 125 % display scale the 10 px
margin around the surface is 12.5 device pixels, so the bitmap was half a pixel off and all text came out soft.

## Messages under the editor

A refusal or notice under the editor (an image pasted into a Controller draft, a send refused, a reply still being
written) gets its own room: the window grows by its height and gives it back when it goes, so the editor keeps its
height, caret and selection. This also applies after **Reset size** or a resize by hand.

## Sending

- **Send** (the arrow, or Enter) sends the draft on screen to its anchor: the anchor is opened in the
  panel (the current composer text is saved first), the message goes through
  `IActiveQuickChatConversation.SendAsync` exactly as the panel's own composer does (same persistence,
  streaming, retry and error display), and the panel is brought to the conversation. The other drafts
  stay, and the panel shows the conversation. The floating composer closes when the sent draft was the last
  one; if any other draft remains — even an empty one — it stays open.
- The **sole empty draft**: Send returns the composer; nothing is sent (this also applies to the empty tab left
  after a partial send). An empty draft among several cannot be sent.
- **Send all drafts (N)** (the quiet footer action, and Ctrl+Enter) exists only when **at least two drafts
  have content** (text or a supported image); N counts exactly those drafts. It joins their texts in tab
  order with a `Draft N:` heading each (numbered as displayed; empty drafts and image-only drafts add no
  text), sends one message with all of their images to the anchor, shows the conversation and closes the
  floating composer. With zero or one draft with content neither the button nor the shortcut does anything.
- A draft is removed only after the message **has been saved** (which is before any request is made). The
  conversation announces a message (`MessageAdded`) only then, and both composers let go of their text and
  images on that. When the message or its list entry cannot be saved, the conversation, the list and the panel
  stay as they were, no request is made, every draft, image and the open tab stay, and sending again sends
  the message once. The panel's own composer follows the same rule. Refusals before that keep **every** draft and show the reason in the window: no key
  configured, a reply still being written (Quick Chat sends one message at a time; nothing is stopped
  for a draft), the anchor was deleted, or the conversation could not be opened. A provider error
  *after* the message was taken is the ordinary Quick Chat failure: the text is in the conversation
  with the error and **Retry** on its reply, and the drafts that were not part of that message stay.
- Duplicate sends: the window disables its actions while a send is being handed over, the view model
  refuses a second send while one is active or a reply is being written, and the command itself does not
  run twice at once.
- On exit the drafts of the floating composer are saved as the unsent text of their conversation
  (joined as for Return); a blank chat that was never saved cannot keep them.

## Controller

AI Menu can open the floating composer or bring it forward (`quick_chat.float_composer` in
[controller-protocol.md](controller-protocol.md)), through the same detach as the float button. The detach first saves that
the panel's draft is empty; the owner's permission is asked again after that, right before the text leaves the
panel and the window shows. If it was withdrawn (`cancelled`), or the save failed (`composer_unavailable`), the
composer and its saved draft stay as they were. It cannot send,
read, write or close drafts there, and learns only that the window is open.

## The Controller's floating composer

- The **float** button beside the Controller's composer moves its text into the first draft; the panel shows a
  notice with **Return** instead of the composer. Approvals, errors and recovery actions stay in the panel.
- Window, tabs, keys, geometry and the discard question are Quick Chat's. Each tool has its own window, so both
  can float at once; each remembers its own place for the session.
- **Send** / **Send all** open the Controller tool and submit through the ordinary instruction path
  (`ControllerToolViewModel.SubmitDraftAsync`), with the same approvals. The draft is removed when AI Menu carried
  it out or answered it (also when the outcome is unknown, as for the panel's own send: it may have run, so it is
  not offered again). It **stays** when AI Menu is unavailable, access is off or not granted, the request was
  refused, rate limited, cancelled or failed without doing anything, when another instruction is running, or when
  the text is over 2000 characters. **Retry** and **Open AI Menu** only reconnect; nothing is sent by itself.
- The Controller takes text only: pasting an image there says so and adds nothing.
- **Return** appends the drafts to the Controller's composer. Like that composer's text, the drafts are kept in
  memory only and are gone when FloatingTools exits.

## Send to…

- In the three-dot menu, for the draft on screen. A Quick Chat composer offers **Controller** and every saved
  chat except its own; the Controller's offers every saved chat. The origin is where the composer was detached from,
  whatever the panel shows now: **Send** already goes there, so it is never listed. A long list scrolls.
- Choosing sends nothing. The window asks "Send draft N to …?" with **Send** and **Cancel** (Esc cancels). If the
  destination cannot take the draft, the reason is shown there and **Send** is off: images to the Controller,
  text over the Controller's limit, more than 3 images, a Quick Chat model without image input, a question being
  edited in Quick Chat, or unsent text in a new, never saved chat (opening another chat would lose it).
- When the images are the reason, the question also offers **Remove images**. It removes them from that draft and
  keeps the destination and the text; sending still takes its own press on **Send** (the keyboard goes to
  **Cancel**). Switching drafts drops the question.
- Only that draft is sent; the others, and the composer's anchor, are unchanged, so **Send** and **Send all** still
  go where they did. The composer closes if it was the last draft. The destination's own composer stays in its
  panel.
- The destination's unsent text is kept: a chat keeps its saved draft
  (`IActiveQuickChatConversation.SendKeepingDraftAsync`, also used by the floating composer's ordinary send), and
  the Controller's composer is not touched. A refused send keeps the draft at its source.
- It adds no permission and no Controller operation: AI Menu cannot choose a destination or send a draft, so the
  Controller protocol is unchanged.

## Not yet

Other Controller actions on the drafts, AI writing suggestions, documents (Quick Chat has none), and drafts surviving a crash (only an
orderly exit saves them).
