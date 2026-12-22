# Application Settings

Application Settings opens from the toolbar's right-click menu and from links inside tools. It has eight categories, each with one page:

| Category | What is on it |
|---|---|
| General | Theme, style (Slate, Paper, Ink, Mono or Graphite Tint; saved separately from the theme), panel size and zoom (the same state as the panel's own size menu and Ctrl+Plus/Minus), app language, my language, second language |
| Tools | The tool order (drag, arrows, Alt+Up/Down) and links to each tool's own settings page |
| Keyboard shortcuts | The changeable shortcuts and their recorder. A global shortcut that Windows refused is reported first. |
| AI providers | API keys, the default provider and model, models per tool (collapsed), token usage this session (collapsed) |
| AI spending | Status, Stop and Resume, unresolved costs, the limits with Save, how amounts are estimated (collapsed), recent activity (collapsed) |
| AI Menu control | On or off, pairing (Pair, Ignore and Forget) and the permissions |
| Privacy & security | What each provider publishes about the text it is sent. Whether a provider is used, and why not, is always shown. The full terms open on request. |
| Help & about | The shortcut and formula guides, the version, the license, third-party notices, the licenses folder and how to report a security problem. The files open locally from beside the app. |

A tool's own settings stay in that tool. Settings → Tools links to them.

## Layout

- **One list and one view per page.** The category list is `SettingsNavigationViewModel.Categories`. The pages are in `Views/Settings/`, and AI providers is `AiSettingsView`.
- **Narrow (the 300-wide side panel).** The list is the home page, with a short description under each category. A page has a header with Back. Back returns focus to the category it came from.
- **Wide (460, 560 and 720).** The list is a 150-wide sidebar beside the page, with the shown category selected. The header's ☰ button hides or shows the sidebar. The choice is saved as `SettingsSidebarHidden`, and only when the sidebar is hidden.
- **Breakpoint.** The layout is wide from 440 logical units. Zoom does not change the logical width: the panel grows with zoom and its content is scaled back. The logical width is therefore always the preset's own width (300, 460, 560 or 720), and every preset has one fixed layout at every zoom. There is no hysteresis, because nothing resizes continuously.
- **State survives size changes.** A page is built the first time it is shown and is then only shown or hidden. A size change changes only column widths. The page, its scroll position, its open sections and unsaved text therefore stay. A page shown in a wide panel stays shown when the panel becomes narrow.
- **A typed API key** is discarded when its page or the panel is hidden. That is an existing security behaviour. A size change keeps it.
- **Attention dots.** A dot appears beside AI spending (stopped, unresolved costs, a damaged record or an old price list), AI Menu control (a program waiting for Pair or Ignore) and Keyboard shortcuts (a refused global shortcut). The warning itself is never inside a collapsed section.
- **Ctrl+Z** in Settings reorders tools only on the Tools page. A focused text box keeps its own undo everywhere.
- **The Controller's `page.open settings_*`** opens the matching category ([controller-protocol.md](controller-protocol.md)).
- **Back** is the header's Back button, Alt+Left or the mouse's back button. It only applies to a page in the narrow layout. It is ignored while a shortcut is being recorded, a drop-down is open, or a text box or another control has already handled the key.

## Search

- **Where.** The search box is at the top of the category list: the home page when narrow and the sidebar when wide. The results replace the list in the same place. Ctrl+F focuses it. On a narrow page it first goes back to the list. With the sidebar hidden it shows the sidebar until the search ends, and the saved choice does not change.
- **What is indexed.** `SettingsSearch` is a fixed index of each setting:
  - its English and Hebrew name;
  - everyday words for it in both languages;
  - its category;
  - each changeable shortcut by its own name;
  - each AI Menu permission, API key provider and provider's privacy terms.

  It holds labels only. It never reads values from the pages, so keys, paths, notes, conversations, calendar content and other personal data cannot be found.
- **Matching.** Every word must match the start of a word in the name, the synonyms or the category. A longer form of an indexed word also matches ("keys", "מפתחות"). Hebrew words also match without a leading ה, ו, ב, ל, מ, ש or כ. Final letters, niqqud and case are ignored. The name ranks above synonyms, and a setting ranks above its category. At most 12 results are shown, each with its category, in the app language.
- **Keys.**
  - Down moves into the results, and the arrows move within them. Up from the first result returns to the box.
  - Enter opens the first result.
  - Esc clears the words, then ends the search. A further Esc closes the panel as before.
  - Leaving an empty box ends the search.
- **Choosing a result:**
  - opens its page and opens the section that holds the setting;
  - scrolls the setting to the top of the page;
  - ends the search.
- **Focus after a result.** A plain input (a drop-down or text box) gets focus. Everything else, and every security setting (AI Menu control, pairing, the permissions, Stop/Resume, unresolved costs), focuses the page title. Enter can therefore never press Pair, Resume, Acknowledge or any other button.
- **A tool's own setting** (Translation, Notes, Quick Chat, Calendar) opens that tool's settings page, like the links on the Tools page.

## Links from messages

A message that a setting can fix carries a button that opens Settings at that setting (`SettingsLinks`). The button only navigates. Pair, Ignore, Forget, Stop, Resume, Acknowledge and the permissions keep their single command on their page, and focus lands on the page title.

| Message | Opens |
|---|---|
| No API key, a refused key, no permission for the model (Translation, Quick Chat) | AI providers → API keys |
| Model not available, or no listed price | AI providers → default model |
| A provider not used under its published terms | Privacy & security → provider privacy |
| External AI stopped (`ai_disabled`), old price list | AI spending → status |
| A daily, monthly, per-request or provider limit reached | AI spending → limits |
| Unresolved costs | AI spending → unresolved costs |
| A damaged or inconsistent spending record | AI spending → status (recovery) |
| Controller tool: not paired, or another program answered for AI Menu | AI Menu control → pairing |
| Controller tool: control is off | AI Menu control |
| Controller tool: steps refused by the owner's own Deny | AI Menu control → permissions |
| A global shortcut that Windows refused | Keyboard shortcuts → its status (through the attention line) |

The Controller counts Deny refusals only for the owner's running instruction (`ControllerInstructionScope.PermissionDenials`, a count with no step details). Busy, rate-limited or network failures have no link, because no setting fixes them. Notes AI shows the same links in its strip (see Notes AI below).

**The attention line.** While something waits for the owner on another page, one line at the bottom of every other Settings page says what it is and opens that page:

- AI stopped;
- unresolved costs;
- a damaged spending record;
- an old price list;
- a pairing request;
- a refused global shortcut.

Spending comes first. The line has no approve button.

**Opening Settings from a link** (`WindowCoordinator.OpenSettings`) first saves and leaves Notes, as the toolbar's Settings button does. It then opens Settings directly at the place, because a direct link always wins over the last page.

## Language

Settings follows the app language (General → App language), in English and Hebrew.

- **Everything is translated.** Page titles, names, descriptions, buttons, tooltips, accessible names, the permission labels and explanations, the provider privacy details, the spending status, limits and recovery messages, validation and result messages, search results and the empty state, the attention line and Help & About. Provider names, model IDs, file paths, URLs and key names (`Ctrl+Shift+T`) stay as they are.
- **Direction.** In Hebrew the category list, the page header and every page body read right to left (`SettingsPageShell.ContentFlowDirection`; its default is left to right, so the tools' own settings pages are unchanged). URLs, key names, the zoom buttons and the model ID box stay left to right, on the start edge.
- **One text object per Settings instance.** `SettingsNavigationViewModel.Text` (a `SettingsStrings`) is the only language state. XAML reads it with `{vm:SettingsText Name}`, which binds to the Settings view's current text and falls back to English. The sub-models (spending, AI Menu control, providers, tool order, shortcuts, Help) take it through `ISettingsText.UseText`.
- **Switching keeps the work.** `SettingsViewModel.ApplyLanguage` changes no setting and saves nothing. The page, its scroll position, keyboard focus, a typed limit or key, a shortcut being recorded, and the search text stay. The choice lists keep the same items and only rename them, so a drop-down's selection never changes. A message on screen is kept as a function of the text and is re-worded.
- **Search** matches English and Hebrew words in either language; results show in the app language.
- **Tools.** The panel title, and the Translation and Quick Chat link buttons, follow the app language. The Controller tool's link follows that tool's language.
- **Tests.** `SettingsLocalizationTests` checks that every text exists in both languages, that no Settings page XAML has a hard-coded word, and that switching keeps choices and pending edits. `SettingsLocalizationRuntimeTests` checks every page in Hebrew on the real view.

## Notes AI

A Notes AI failure that a setting can fix says what happened and shows one more compact button, **Settings**, in the same strip as Retry and Close. The strip keeps its size. The button:

- appears for a spending limit or stop, a provider blocked by its terms, a missing or refused key, and a model that is not available (the same `SettingsLinks` as Translation and Quick Chat). It does not appear for busy, offline, timeout or an unreadable reply;
- has a tooltip and accessible name that say where it goes ("Open AI spending limits");
- leaves AI mode (the note text and selection are unchanged; nothing is sent) and opens Settings at that place through `WindowCoordinator.OpenSettings`, which saves and leaves Notes first.

Retry or Close stays the focused button, so Enter never opens Settings. The messages name the cause (for example "Today's AI spending limit was reached. Nothing was sent.") and never include the provider's raw text.
