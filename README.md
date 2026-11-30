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
| **Notes** | Rich-text notes with inline mathematical formulas, images and attached PDFs. Markdown and HTML import; Word, Markdown and PDF export; find in note; contextual AI actions on the selected text. |
| **PDF reader** | Reads PDFs attached to notes inside the app, with zoom, search and text selection. |
| **Translation** | Translation between your two chosen languages (19 supported), or into a fixed target, with history and saved words. Word meanings on hover. Results can go to Notes or Quick Chat. |
| **Screen OCR** | Select a screen region; text is recognized locally using the bundled Latin-script models and placed in the Translation input, keeping symbols, paths, formulas and paragraphs. Optional automatic translation (off by default). |
| **Quick Chat** | A streaming AI chat panel with image attachments. |
| **Calendar** | Month and week views in Hebrew or English, with Jewish holidays and events. |

FloatingTools stores notes, settings and history locally under `%LocalAppData%\FloatingTools`. Translation, Quick Chat and Notes AI send the relevant request content to OpenAI using your API key. Screen captures never leave the machine; only recognized text is sent, and only when you translate it or turn on automatic translation of captured text. A key saved in Settings is encrypted with Windows DPAPI.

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
        AI[OpenAI over HttpClient<br/>structured outputs]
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

Engines that are expensive to load are created only when first needed and released after a quiet period (OCR after 2 minutes, PDFium after 1 minute), never while in use. PDFium runs on a single dedicated thread that owns every native call. Translation, screen-text capture and handoffs between tools are application operations with validated input and structured results, shared by the GUI and any future controller. See [docs/ocr-and-translation.md](docs/ocr-and-translation.md). Long-running work (AI requests, PDF rendering, OCR, import and export) is asynchronous and accepts cancellation.

## Engineering challenges

**Formulas that behave like text.** Formulas are stored in a note's text as inline LaTeX spans and drawn with WpfMath, so they wrap, select, copy and undo together with the text around them. A shorthand grammar recognizes math typed in plain text or Hebrew words and converts it only when the reading is unambiguous; otherwise the text is left as typed. The original input is kept, so a conversion can be reverted.

**Exports that stay documents.** PDF export lays the note out with WPF and replays it into a vector PDF through SkiaSharp. Text stays selectable and searchable, and right-to-left runs keep their reading order and mirrored brackets. Word export writes formulas as native, editable Office Math (OMML), falling back to an image when a formula can be rendered but not converted, or to its source text when rendering also fails.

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

In the most recent local runs (November 2026), all 6,064 tests passed in both Debug and Release, and the opt-in real-input run passed 23 tests with 302 of 302 checks passing. A separate opt-in probe (`FLOATINGTOOLS_ENGINE_PROBE=1`) measures the OCR and PDFium engines; see [docs/ocr-and-translation.md](docs/ocr-and-translation.md#measurements). There is no CI pipeline yet; these are local results.

```powershell
dotnet test FloatingTools.sln -c Release
```

## Getting started

Prerequisites: Windows 10 or 11 (x64) and the .NET 10 SDK (see `global.json`).

```powershell
dotnet build FloatingTools.sln -c Release
dotnet run --project src/FloatingTools.App -c Release
```

Notes, Calendar, the PDF reader and OCR work without any configuration. Translation, Quick Chat and Notes AI actions need an OpenAI API key. Add one in **Settings**, where it is encrypted with DPAPI, or set the `OPENAI_API_KEY` environment variable.

## Roadmap

Planned, not yet implemented:

- Engine memory and lifecycle optimization beyond OCR and PDFium
- AI platform and Quick Chat improvements
- Calendar completion
- Whole-app performance and UX hardening, and localization
- Stable distribution and installation

**Natural-language control (planned).** The long-term goal is a workspace you can drive with a compact interface and with natural language. FloatingTools will expose validated, permission-aware capabilities through a Controller boundary built on its existing commands, services and state, rather than simulating clicks. A separate project, *Adaptive AI Menu*, will interpret requests such as opening a tool, changing the dock or theme, translating text, running OCR or moving results between tools, and invoke those capabilities. The operations it would call exist (translation, screen text, tool handoffs, read-only state); the Controller itself, its permissions and its communication design do not exist yet.

## Development

FloatingTools is developed by its author with AI coding assistants as part of the workflow. The author defines the product, requirements and architecture direction, and reviews and verifies the results.

## License

MIT, see [LICENSE](LICENSE). Third-party notices, including PDFium and its components, ONNX Runtime and the PaddleOCR models, are in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) and [licenses/](licenses/).
