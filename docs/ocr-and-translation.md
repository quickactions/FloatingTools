# OCR and Translation

How screen text capture, translation, language preferences and the engines behind them fit together. For the overall application structure see the [README](../README.md).

## Flow

```mermaid
flowchart LR
    HK[Ctrl+Alt+C / Ctrl+Alt+T<br/>or Capture button] --> CAP[Screen region capture<br/>BMP in memory]
    CAP --> OCR[RapidOCR<br/>PP-OCRv5 Latin, ONNX Runtime]
    OCR --> NORM[OcrTextNormalizer<br/>layout + character policy]
    NORM --> COMP[Translation composer<br/>origin: Captured]
    COMP -->|Send, Ctrl+Alt+T, or<br/>automatic translation on| OPS[TranslationOperations<br/>validate, route]
    OPS --> SVC[AiTranslationService<br/>cache, in-flight dedup,<br/>provider from the Translation route]
    SVC --> FEED[Translation feed entry<br/>original + translation]
    FEED --> HOVER[Word meaning popup]
    FEED --> HAND[Copy original · Add to Notes ·<br/>Ask in Quick Chat]
    LANG[LanguagePreferencesService] -.-> OPS & HOVER & NAI[Notes AI Translate]
```

The captured image never leaves the machine. Its buffer is cleared when the recognition finishes.

## Text normalization

`OcrTextNormalizer` keeps content by Unicode category rather than an allow-list:

- **Kept:** every letter, mark, number, punctuation mark, math operator, currency sign and modifier symbol. Paths, code, formulas, temperatures, prices, arrows, Greek and mixed Hebrew technical text survive.
- **Removed:** recognition noise only, such as emoji, pictographs, box drawing, geometric shapes, dingbats, and control or private-use characters.
- **Decided by context:** a cent sign that is not attached to a number, and a lone `|` that stands for the word "I" in capital-letter prose.

Layout comes from the recognizer's line boxes:
- Wrapped prose joins into one paragraph.
- Indented or code-like lines keep their breaks.
- Vertical gaps become paragraph breaks.
- Side-by-side columns are read one column at a time.

Character confidence is not used to delete characters. On rendered code, legitimate quotes and pipes scored 0.29–0.63.

## Languages

`LanguagePreferencesService` holds one set of preferences, persisted in `settings.json` as `languages`:

| Setting | Default | Notes |
|---|---|---|
| Interface language | System | Separate from the translation languages. |
| My language | Hebrew | Text goes into it by default. |
| Second language | English | Text already in my language goes here. |
| Translate into | Automatic | Or one explicit target language. |
| Translate captured text automatically | Off | Off: captured text waits in the composer. |
| Show word meanings on hover | On | |

There are 19 supported languages. A settings file without `languages` is migrated from the old he/en `languageMode`. The old field is still written, so an older build reads the same direction.

**Routing** (`LanguagePreferences.ResolveTranslation`). The script detector counts **words**, not letters. Paths, file names, addresses and identifiers are not counted as Latin words, so a Hebrew sentence with a file path is still Hebrew.
- **Automatic:** my language goes to the second language, the second language goes to mine, and anything else goes into mine.
- **Explicit target:** text already in the target goes to the other language of the pair. Text is never "translated" into its own language.
- **Same-script languages** (for example English and French): the provider receives the target plus a fallback target, and decides.

Translation, captured text, word hover and Notes AI Translate all read the same preferences.

## Operations

GUI commands and any future controller call the same operations. Each validates its input and returns an `OperationResult<T>`, a status plus value or message, and never an exception:

| Operation | Purpose |
|---|---|
| `TranslationOperations.TranslateTextAsync` | Typed and captured text up to 400 words or 4,000 characters. |
| `TranslationOperations.TranslateWordAsync` | One word with its sentence as context. |
| `ScreenTextOperations.CaptureTextAsync` | Region selection, OCR and normalization. |
| `IToolHandoff` | Notes (a new note, or the end of the note opened last, chosen from **Add to Notes**; recognized and translated text is kept as plain text, so a "$" never becomes a formula), a Quick Chat draft (never sent), or Translation composer text (never sent). |
| `IApplicationStateReader` | Active tool, panel visibility, capture and translation state, languages, OCR engine loaded. |

`App.Operations` exposes all of them. The first Controller batch ([controller.md](controller.md)) does not expose translation, OCR or handoffs; they remain GUI-only until the content and approval rules for them exist. There is no remote access.

## Reliability

- **Stale results:** a new translation request cancels the previous one, and only the latest result is shown.
- **Duplicates:** the same captured text twice within 15 seconds adds one entry. Identical concurrent provider requests share one HTTP call. The shared call is cancelled only when every caller has stopped waiting.
- **Caches:** 256 translations and 128 alternatives in the provider, and 200 word meanings on hover, all least-recently-used. Failures are never cached.
- **Errors:** missing credentials, unauthorized, rate limit or quota, timeout, network and provider failures each have their own message. Unexpected exceptions are not shown raw.
- **Minimum text:**
  - Only the recognized text, or one word plus at most its sentence (±160 characters), is sent.
  - Screenshots are never sent.
  - `store: false` is set on every request.
  - Automatic translation of captured text is off until the user turns it on.

## Hover translation

The popup:
- Opens after the pointer rests on one word for 550 ms, and Ctrl+D opens it for the word at the caret. There is never a request per pointer movement.
- Closes on leaving the word, on a click, on Esc, on scrolling or when the panel hides. Closing cancels the request.
- Covers only the Translation feed. There is no global hover.

Word boundaries follow the lookup script: the second language's script when it differs from mine, otherwise mine. Hebrew words include niqqud, geresh and gershayim. Chinese, Japanese and Thai have no word boundaries here and are not offered.

## Engine lifetime

| Engine | Load | Idle release | Never released while |
|---|---|---|---|
| RapidOCR (ONNX Runtime) | First recognition | 2 minutes after the last recognition | A recognition is running or queued |
| PDFium | First document open | 1 minute after the last document closes | A document is open, opening or closing |

Both use a generation-checked timer (`IdleReleaseTimer`), so a timer that fires late cannot release an engine that was just used again. There is no forced garbage collection or working-set trimming.

ONNX Runtime runs with the CPU memory arena and memory pattern disabled. Each session uses `clamp(processors / 4, 1, 3)` intra-op threads, with two parallel recognitions.

### Measurements

Measured on Windows 11 with 12 logical processors, Debug test host, November 2026. Run them with `FLOATINGTOOLS_ENGINE_PROBE=1` and `tests/FloatingTools.Tests/Diagnostics/EngineLifetimeProbeTests.cs`. The fixtures are deterministic rendered text: a sentence, symbols and math, a Windows path, and a two-line paragraph. The figures compare configurations on one machine and are not absolute application numbers.

| Change | Before | After |
|---|---|---|
| CPU arena and memory pattern off: private bytes after 20 recognitions | 586 MB | 257 MB |
| Same, after one large region | 346 MB | 177 MB |
| Threads: two parallel recognitions, each session using all cores vs 2 threads | 246 ms warm | 66 ms warm |
| OCR idle release: private bytes after 21 recognitions → released | 171 MB | 144 MB |
| OCR reload after release | — | about 1.1 s |
| PDFium library release / re-initialization | under 2 MB | 2–4 ms |

All fixtures were recognized exactly in every configuration tested. The default configuration (3 threads, recognition parallelism 2) had the lowest median.

PDFium's idle release is lifecycle hygiene rather than a memory saving. The library itself is small, and rendered pages are bounded by the reader's own cache.

## Tests

Fakes stand in for providers, so normal test runs never call a paid API:
- Language routing and migration.
- The provider-neutral translation request (each provider's wire format is covered by the adapter fixtures): language enums, fallback target, output budget, cache bounds, deduplication and cancellation.
- The capture workflow: automatic translation on and off, duplicate and stale captures, handoffs.
- Hover: delay, cache, cancellation, and row layout at every panel width.
- Engine lifetime races, using a manual time provider.

`FLOATINGTOOLS_ENGINE_PROBE=1` runs the real-engine measurements above, and `FLOATINGTOOLS_REAL_INPUT=1` runs the real-input suite.
