# FloatingTools

A floating desktop workspace for Windows: small tools that open beside whatever you are working on, without switching windows.

FloatingTools started as a compact always-on-top menu and grew into a modular WPF application with notes, mathematical notation, PDF reading, OCR, translation and AI-assisted editing. It is also an engineering sandbox: independent ideas are developed as separate modules and then integrated into one coherent application.

> **Status:** in active development. New public releases are on hold while the application changes substantially. Build from source to try it.

![Translation panel floating beside a web page (earlier build)](assets/screenshots/translation.png)

## The problem

Everyday desktop work is full of small interruptions. You need to translate a sentence, keep a note with a formula in it, read a PDF, pull text from an image, or ask a quick question. Each one means another application, another window and a lost context.

Students and bilingual users have a harder version of this. Hebrew and English are mixed in the same line, and mathematics is hard to type quickly in either language.

## The approach

FloatingTools keeps a small toolbar on screen. Each tool opens as a panel docked to the left, right or top of the screen, in a Standard or Large size, and closes again without taking over the desktop. Each tool owns its state, while shared infrastructure provides theming, layout, text direction, persistence and AI access. This lets the tools work together, for example sending OCR text to translation or handing a Notes selection to Quick Chat.

| Tool | What it does today |
|---|---|
| **Notes** | Rich-text notes with inline mathematical formulas, editable tables, images and attached PDFs. Markdown and HTML import; Word, Markdown and PDF export; find in note; contextual AI actions on the selected text. |
| **PDF reader** | Reads PDFs attached to notes inside the app, with zoom, search and text selection. |
| **Translation** | Translation between your two chosen languages (19 supported), or into a fixed target, with history and saved words. Word meanings on hover. Results can go to Notes (a new note or the note opened last) or Quick Chat. |
| **Screen OCR** | Select a screen region; text is recognized locally using the bundled Latin-script models and placed in the Translation input, keeping symbols, paths, formulas and paragraphs. Optional automatic translation (off by default). |
| **Quick Chat** | A streaming AI chat with saved conversations, Markdown and math answers, image attachments, editing, regenerating and per-chat drafts. Answers can be added to Notes (a new note or the note opened last, tables as Notes tables) or go to Translation; formulas copy as their LaTeX source. |
| **Calendar** | Month and week views in Hebrew or English, with Jewish holidays and events. |
| **Controller** | Type an instruction such as "dock left", "open the shortcut settings", "add milk to my last note" or "translate this and add it to my note" (up to three steps). Adaptive AI Menu carries it out in FloatingTools and answers with one receipt and Undo. It reads FloatingTools' real state and capabilities instead of guessing, and a card asks you before it adds items or sends text. Answers are formatted like Quick Chat. You can copy one message, chosen messages or the whole conversation exactly, or add them to Notes through the usual destination picker (or just ask: "copy your last answer", "put this conversation in a new note"). Needs AI Menu running, AI Menu control on here, and in AI Menu, Settings → FloatingTools on with this FloatingTools allowed (each instruction can cost money at AI Menu's provider, so that is off by default and limited to 10 a minute and 120 an hour). When AI Menu is closed, the Controller can start the paired executable through the explicit **Open AI Menu** button. The instruction stays unsent until you choose Send. |

Moving between tools keeps the panel where it is: the header's ‹ › arrows (Alt+PageUp / Alt+PageDown) step through the tools in an order you set in Settings, Alt+Q returns to the last tool, and Ctrl+1…5 open a tool by position. Shortcuts come from one registry: they can be changed in Settings (conflicts are refused), and F1 shows them all in English or Hebrew. Two further global shortcuts, unassigned until you choose keys, open the Controller or the current tool from any program, and a second Esc right after Esc closed the panel opens it again. Notes, chats, translations and calendar events share one delete button, and notes, chats and translations can be selected several at a time (Ctrl+Click, Shift+Click). Deleting is undoable: Ctrl+Z restores what was deleted, after undoing the text you were typing first.

**AI Menu control (off by default).** The separate *Adaptive AI Menu* assistant can operate FloatingTools when you ask in English or Hebrew, for example "open Notes", "dock FloatingTools right" or "move Notes first". Turn it on in **Settings → Application → AI Menu control**. AI Menu can open and step through tools, open settings pages and guides, open or close the panel, show or hide the app, dock it, and change the appearance, panel size, zoom, tool order and shortcuts, and undo those changes. From the Controller tool it can also open and add to notes, add calendar events, start or draft Quick Chat conversations and translate text, within permissions you set (Allow, Ask, Deny; see [docs/controller-permissions.md](docs/controller-permissions.md)). It cannot read notes or events, delete anything, change its own permissions or see your screen. FloatingTools answers each request with what actually happened. An undo never overwrites a change you made by hand in the meantime, and in Notes, Calendar and the other item histories AI Menu can undo only its own latest change, with the receipt FloatingTools gave for it. Your own changes are never undone from AI Menu. You can also type the request in FloatingTools' own **Controller** tool, which hands it to AI Menu; FloatingTools stays the target unless you name AI Menu. See [docs/controller.md](docs/controller.md) and [docs/controller-assistant.md](docs/controller-assistant.md).

FloatingTools stores notes, settings and history locally under `%LocalAppData%\FloatingTools`. Translation, Quick Chat and Notes AI send the relevant request content to the AI provider chosen for that tool (OpenAI or Anthropic), using your key for that provider; it is never sent to another provider instead. Screen captures never leave the machine; only recognized text is sent, and only when you translate it or turn on automatic translation of captured text. Keys saved in Settings are encrypted with Windows DPAPI, one per provider. DPAPI protects them from other Windows users, not from a program running as you. Gemini is not used: unpaid Gemini API use may be used to improve Google's products, and FloatingTools cannot verify that a key belongs to a paid Google project, so Gemini requests are refused before anything is sent. See [SECURITY.md](SECURITY.md).


**AI spending limits.** Every AI request in FloatingTools and AI Menu first reserves its worst-case cost in one shared spending record, and a request that would pass a limit is not sent. The defaults are $1 a day, $10 a month and $0.50 a request, and you change them in **Settings → AI spending & privacy**, which also has **Stop all AI requests** for both apps. The stop also blocks connection tests and model lists, and stays on until you choose Resume. Amounts are estimates from token counts, not your provider's bill, so set a limit in the provider's billing console too. See [docs/ai-spending.md](docs/ai-spending.md) and [SECURITY.md](SECURITY.md).

## How it is built

C# on .NET 10 and WPF, organized as MVVM with CommunityToolkit.Mvvm. Code-behind is used only where WPF input and layout require it.

```mermaid
flowchart TB
    subgraph Shell["Windows shell"]
        TB[ToolbarWindow] --- WC[WindowCoordinator<br/>docking, panel sizes, placement] --- PW[PanelWindow]
        OS[Platform services<br/>global hotkeys, screen capture,<br/>clipboard, theme watcher]
    end

    subgraph UI["Presentation"]
        V[Tool views<br/>Notes, Translation, Quick Chat, Calendar]
        SU[Shared UI<br/>theme tokens, popups, scrolling,<br/>text direction, grouped undo]
        VM[View models<br/>CommunityToolkit.Mvvm]
    end

    subgraph Core["Notes core"]
        ED[ActiveNoteEditor<br/>document operations, undo/redo]
        DM[Block document model<br/>text, image, formula, PDF]
        MI[Math input<br/>shorthand grammar, LaTeX]
        PS[Tolerant JSON persistence<br/>versioning, migration]
    end

    subgraph Engines["Engines and integrations"]
        PF[PDFium<br/>dedicated thread, render cache]
        OCR[RapidOCR<br/>ONNX Runtime]
        AI[AI platform<br/>OpenAI, Anthropic, Gemini<br/>routing, DPAPI keys, structured outputs]
        EX[Exporters<br/>SkiaSharp PDF, Open XML Word, Markdown]
    end

    PW --> V
    V --- SU
    V --> VM
    VM --> ED --> DM
    ED --> MI
    DM --> PS
    VM --> PF & OCR & AI & EX
    OS --> VM
```

Engines that are expensive to load are created only when first needed and released after a quiet period (OCR after 2 minutes, PDFium after 1 minute), never while in use. PDFium runs on a single dedicated thread that owns every native call. Translation, screen-text capture and handoffs between tools are application operations with validated input and structured results, shared by the GUI and any future controller. See [docs/ocr-and-translation.md](docs/ocr-and-translation.md). The AI tools share one routing layer, key store and client with time limits, a single bounded retry and usage counts; see [docs/ai-platform.md](docs/ai-platform.md). Deletions are recorded in a bounded, per-tool item history that keeps deleted items (and their files) restorable for the current session; see [docs/item-history.md](docs/item-history.md). Navigation, tool order, shortcuts, selection and the controller-ready navigation and deletion operations are described in [docs/navigation-and-shortcuts.md](docs/navigation-and-shortcuts.md). The Controller lets Adaptive AI Menu call a closed set of these operations over a current-user named pipe. It uses a versioned protocol, strict validation and guarded undo, and exists only while AI Menu control is on; see [docs/controller.md](docs/controller.md) and [docs/controller-protocol.md](docs/controller-protocol.md). All views share one set of styles and theme tokens, which new UI reuses; see [docs/design-system.md](docs/design-system.md). Long-running work (AI requests, PDF rendering, OCR, import and export) is asynchronous and accepts cancellation.

## Engineering challenges

**Formulas that behave like text.** Formulas are stored in a note's text as inline LaTeX spans and drawn with WpfMath, so they wrap, select, copy and undo together with the text around them. A shorthand grammar recognizes math typed in plain text or Hebrew words and converts it only when the reading is unambiguous; otherwise the text is left as typed. The original input is kept, so a conversion can be reverted.

**Exports that stay documents.** PDF export lays the note out with WPF and replays it into a vector PDF through SkiaSharp. Text stays selectable and searchable, and right-to-left runs keep their reading order and mirrored brackets. Word export writes formulas as native, editable Office Math (OMML), falling back to an image when a formula can be rendered but not converted, or to its source text when rendering also fails.

**Tables without a second editor.** A Notes table is one block of rows whose cells are ordinary Notes text, edited by the same rich editor as a paragraph, so formatting, inline formulas, find, titles and saving work in cells unchanged. Adding or removing a row or column replaces the table as one step, so Undo restores the previous structure. Tables come in from Markdown, HTML and Quick Chat answers, and go out as native Word tables, standard Markdown pipe tables and vector PDF tables that continue across pages. Limits (60 rows, 10 columns, 360 cells, 4,000 characters per cell) keep large or malformed input from becoming an unusable grid; a table past them is imported as readable text. Merged cells, nested tables, per-cell styling and formulas that compute are out of scope. See [docs/notes-tables.md](docs/notes-tables.md).

**A PDF reader that renders pages on demand.** The reader draws only the pages near the viewport on a single surface, rendering them through a bounded cache. At high zoom it renders a sharper version of just the visible region. All PDFium access is serialized on one thread, because the library is not thread-safe.

**AI edits that cannot damage a note.** AI actions work on the selected text and use structured outputs. Every response is validated before anything is offered. Answers are shown but never applied automatically, and an accepted edit is one undo step.

**Right-to-left and mixed-direction text.** Hebrew and English share paragraphs, titles, formulas and exports. Direction is resolved per paragraph. Caret behaviour at the edges of mixed lines was corrected where WPF's own hit-testing picks the wrong logical position.

**Memory under long sessions.** Switching notes repeatedly retained whole editor trees. The cause was a property-change subscription stored in a static WPF table, which kept every text box alive. Replacing it reduced the managed heap after 60 note switches from 277 MiB to 69 MiB. Images are also decoded at their displayed size rather than full resolution: a note with twelve 1920×1080 pictures held 6.8 MiB of decoded image data compared with 94.9 MiB at full resolution.

<sub>Memory figures come from the opt-in probe in `tests/FloatingTools.Tests/Diagnostics/NotesMemoryProbeTests.cs`, run locally on Windows 11 in the test host with a synthetic 30-note data set (November 2026). They show relative improvement, not absolute application memory.</sub>

**Responsive images.** A picture's size is saved as a share of the page, so it keeps its proportion across dock positions and panel sizes. Panel changes never modify the note. Notes saved by older builds remain readable, and older builds can still read new notes.

## Testing

The xUnit suite covers services, view models, persistence and migrations, exports (checked by reading the generated PDF and Word files back), math parsing, and WPF behaviour in real windows.

- WPF tests share one UI dispatcher through a gate that keeps tests from interleaving, which removed a class of focus and timing failures.
- An opt-in suite drives the **real OS mouse and keyboard** (`FLOATINGTOOLS_REAL_INPUT=1`) for behaviour that synthetic events cannot reproduce, such as drag-resizing near a scrolling edge or caret placement in right-to-left text. It sends input only while its own window is in the foreground.

In the most recent local run (9 December 2026, after the security review remediation), the complete Debug suite passed all 6,966 tests in one run, with none skipped. The opt-in real-input suite was not run that day: the workstation locked, and its foreground guard refused to send input. In the earlier runs (3 December 2026), the suite ran 6,571 tests. Release passed all 6,571. Debug passed 6,570, and the one failure passed when rerun.
 It came from a known intermittent group of Notes tests that type through WPF's input system: while the PC is in active use they can occasionally drop or misplace a typed character. That behaviour predates the current changes and is still being investigated; on an idle desktop these tests passed every time. Other occasional timing-sensitive WPF failures appeared when the machine was heavily loaded or another test process ran at the same time, and passed when rerun. In the opt-in real-input suite, all 34 tests passed, including real drag and drop, keyboard reordering, switching tools, selecting, deleting and Undo. The suite needs an unlocked desktop where its window can take the foreground. A separate opt-in probe (`FLOATINGTOOLS_ENGINE_PROBE=1`) measures the OCR and PDFium engines; see [docs/ocr-and-translation.md](docs/ocr-and-translation.md#measurements). There is no CI pipeline yet; these are local results.

```powershell
dotnet test FloatingTools.sln -c Release
```

## Getting started

Prerequisites: Windows 10 or 11 (x64) and the .NET 10 SDK (see `global.json`).

```powershell
dotnet build FloatingTools.sln -c Release
dotnet run --project src/FloatingTools.App -c Release
```

Notes, Calendar, the PDF reader and OCR work without any configuration. Translation, Quick Chat and Notes AI actions need an API key for OpenAI or Anthropic (Gemini is not used; see [SECURITY.md](SECURITY.md#provider-privacy)).
 Add it in **Settings → AI**, where it is encrypted with DPAPI, and choose the default provider and model there; each tool can use its own model. For OpenAI the `OPENAI_API_KEY` environment variable also works. Existing OpenAI keys and model choices carry over when upgrading.

## Roadmap

Planned, not yet implemented:

- Engine memory and lifecycle optimization beyond OCR and PDFium
- Calendar completion
- Whole-app performance and UX hardening, and localization
- Stable distribution and installation

Known issues, deferred:

- Copying a Quick Chat answer that contains a table loses the table's structure in the copied text.
- Deleting an image that sits between two paragraphs of a note joins the paragraphs.
- Some LaTeX that WpfMath cannot draw is shown as its source text.

**Natural-language control (in progress).** The long-term goal is a workspace you can drive with a compact interface and with natural language. FloatingTools exposes validated, permission-aware capabilities through a Controller boundary built on its existing commands, services and state, rather than simulating clicks.

The Controller batches so far are implemented (see [docs/controller.md](docs/controller.md), [docs/controller-assistant.md](docs/controller-assistant.md) and [docs/controller-permissions.md](docs/controller-permissions.md)). They cover state and capability reading, tool navigation, pages, the panel, showing and hiding, docking, appearance, panel size and zoom, tool order, shortcuts, undo, notes, calendar events, Quick Chat drafts, translation and text capture, plans of up to three steps, owner permissions with in-app approval, and the Controller tool itself, first in the tool order. Control is off by default.

Still planned:

- reading note and calendar content for AI Menu (implemented, unavailable until its real-provider evaluation), sending to Quick Chat, and deleting;
- the full real-provider evaluation of natural-language accuracy: the 72 original cases, the 50 Controller cases and the 70 version 3 Controller cases (22 of them real-use acceptance cases, runnable on their own) are prepared (a focused 19-case subset has been run; see AI Menu's docs);
- signed builds and publisher-based peer authentication, which must come before content disclosure or any destructive operation.


## Development

FloatingTools is developed by its author with AI coding assistants as part of the workflow. The author defines the product, requirements and architecture direction, and reviews and verifies the results.

## License

MIT, see [LICENSE](LICENSE). Third-party notices, including PDFium and its components, ONNX Runtime and the PaddleOCR models, are in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) and [licenses/](licenses/).
