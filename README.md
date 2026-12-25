# FloatingTools

FloatingTools is a Windows app that keeps a small toolbar on your screen. Open a panel beside whatever you're working on to write a note, translate a sentence or ask a question, then close it and carry on.

It's written in C# with WPF on .NET 10 and is still in development. There's no download yet, so you [build it from source](#getting-started).

## Two ways I use it

### Pull text off the screen

Some text can't be selected: a slide in a video, a scanned page, an error inside an image. Press **Ctrl+Alt+C**, drag a box around it, and the text appears in Translation's input box.

![Translation panel with “Please save a copy before editing.” in the input box, ready to translate](assets/screenshots/screen-text-capture.png)

Recognition runs on your PC with [RapidOCR](https://github.com/RapidAI/RapidOCR), so this step needs no API key and the image never leaves the machine. It reads Latin script only (English, French, German and so on, not Hebrew).

From there, press Send to translate, or use **Ctrl+Alt+T** to capture and translate in one go. Translation needs an [API key](#ai-keys-privacy-and-cost). It starts out set to Hebrew and English, and you can choose from 19 languages.

### Keep notes beside what you're reading

Open Notes, and the handout, documentation or video stays where it was. Notes hold formatted text, tables, images, PDFs and math. Some math you can type as plain shorthand: type `sqrt9`, press Space, and it becomes √9.

![A sample lab handout about the simple pendulum next to the FloatingTools Notes panel, which shows the "Pendulum lab" note with its formulas and a table of string lengths and periods](assets/screenshots/notes-beside-handout.png)

*FloatingTools Notes alongside a sample lab handout (composite).*

A PDF attached to a note opens in a built-in reader. Notes export to PDF, Word or Markdown, and none of this needs an API key.

## Also in the panel

- **Quick Chat:** an AI chat with saved conversations, image attachments and formatted answers. You can float the message box in its own small window, with up to five drafts, and send them when you're ready.
- **Calendar:** month and week views in Hebrew or English, with Jewish holidays and your own events.
- **Controller:** type instructions such as "dock left" or "add milk to my last note". It needs Adaptive AI Menu, a separate assistant, and the connection to it is off by default. See [docs/controller.md](docs/controller.md).

The panel docks left, right or top, comes in two sizes, and follows light or dark mode. The interface is in English or Hebrew, including right-to-left layout. **F1** lists the keyboard shortcuts.

## Getting started

I've tested FloatingTools on Windows 11 (x64). To build it you need Git and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), version 10.0.302 or a later 10.0.3xx patch (see [global.json](global.json)).

```powershell
git clone https://github.com/quickactions/FloatingTools.git
```

```powershell
cd FloatingTools
```

```powershell
dotnet run --project src/FloatingTools.App -c Release
```

The toolbar appears on screen. Click an icon to open a tool.

## AI keys, privacy and cost

Notes, Calendar, the PDF reader and screen text capture work without an account. Translation, Quick Chat and the AI actions in Notes need your own OpenAI or Anthropic API key. Add it in **Settings → AI**. For OpenAI, the `OPENAI_API_KEY` environment variable also works.

- Notes, settings and history are stored on your PC, under `%LocalAppData%\FloatingTools`.
- An AI request sends the relevant text or attachment to the provider you chose for that tool, never to a different one.
- Keys saved in Settings are encrypted with Windows DPAPI. That protects them from other Windows users, not from programs running as you.
- FloatingTools limits AI use by its own estimate of API cost: by default $1 a day, $10 a month and $0.50 a request. It doesn't cap what your provider bills, so set a limit in their billing settings too. See [docs/ai-spending.md](docs/ai-spending.md).
- Gemini is turned off: FloatingTools can't check that a key belongs to a paid project, and Google may use unpaid API traffic to improve its products.

Details are in [SECURITY.md](SECURITY.md).

## How it's built

WPF with MVVM (CommunityToolkit.Mvvm). Each tool keeps its own state and shares theming, layout, text direction, storage and AI access. Math is drawn with WpfMath, PDFs with PDFium, and local OCR with RapidOCR on ONNX Runtime.

<details>
<summary>Architecture diagram</summary>

```mermaid
flowchart TB
    subgraph Shell["Windows shell"]
        TB[ToolbarWindow] --- WC[WindowCoordinator<br/>docking, panel sizes, placement] --- PW[PanelWindow]
        OS[Platform services<br/>global hotkeys, screen capture,<br/>clipboard, theme watcher]
    end

    subgraph UI["Presentation"]
        V[Tool views<br/>Controller, Translation, Notes,<br/>Quick Chat, Calendar]
        SU[Shared UI<br/>theme tokens, popups, scrolling,<br/>text direction, grouped undo]
        VM[View models<br/>CommunityToolkit.Mvvm]
    end

    subgraph Core["Notes core"]
        ED[ActiveNoteEditor<br/>document operations, undo/redo]
        DM[Block document model<br/>text, image, formula, table, PDF]
        MI[Math input<br/>shorthand grammar, LaTeX]
        PS[Tolerant JSON persistence<br/>versioning, migration]
    end

    subgraph Engines["Engines and integrations"]
        PF[PDFium<br/>dedicated thread, render cache]
        OCR[RapidOCR<br/>ONNX Runtime]
        AI[AI platform<br/>OpenAI, Anthropic<br/>routing, DPAPI keys, structured outputs]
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

</details>

More detail: [AI platform](docs/ai-platform.md), [OCR and translation](docs/ocr-and-translation.md), [Notes tables](docs/notes-tables.md), [floating composer](docs/quick-chat-floating-composer.md), [navigation and shortcuts](docs/navigation-and-shortcuts.md), [design system](docs/design-system.md).

To run the tests (they open real windows, so keep the desktop unlocked; there's no CI yet):

```powershell
dotnet test FloatingTools.sln -c Release
```

## License

MIT, see [LICENSE](LICENSE). Third-party notices, including PDFium and its components, ONNX Runtime and the PaddleOCR models, are in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) and [licenses/](licenses/).
