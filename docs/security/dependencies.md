# FloatingTools dependency inventory

NuGet packages resolved for every project and target framework (direct and transitive), generated with `dotnet list package --include-transitive --format json` on 2026-12-05; PDFium updated on 2026-12-09 (see below). The .NET runtime and Windows Desktop runtime are not listed. Regenerate after any package change.

| Package | Version | Reference | Projects |
|---|---|---|---|
| bblanchon.PDFium.Win32 | 160.0.8193 | direct, transitive | FloatingTools.App, FloatingTools.Tests |
| Clipper2 | 2.0.0 | transitive | FloatingTools.App, FloatingTools.Tests |
| CommunityToolkit.Mvvm | 8.4.0 | direct, transitive | FloatingTools.App, FloatingTools.Tests |
| coverlet.collector | 6.0.4 | direct | FloatingTools.Tests |
| DocumentFormat.OpenXml | 3.5.1 | direct, transitive | FloatingTools.App, FloatingTools.Tests |
| DocumentFormat.OpenXml.Framework | 3.5.1 | transitive | FloatingTools.App, FloatingTools.Tests |
| Markdig | 1.4.0 | direct, transitive | FloatingTools.App, FloatingTools.Tests |
| Microsoft.CodeCoverage | 17.14.1 | transitive | FloatingTools.Tests |
| Microsoft.Extensions.DependencyInjection.Abstractions | 8.0.2 | transitive | FloatingTools.App, FloatingTools.Tests |
| Microsoft.Extensions.Logging.Abstractions | 8.0.3 | transitive | FloatingTools.App, FloatingTools.Tests |
| Microsoft.ML.OnnxRuntime | 1.29.0 | transitive | FloatingTools.App, FloatingTools.Tests |
| Microsoft.ML.OnnxRuntime.Managed | 1.29.0 | transitive | FloatingTools.App, FloatingTools.Tests |
| Microsoft.NET.Test.Sdk | 17.14.1 | direct | FloatingTools.Tests |
| Microsoft.TestPlatform.ObjectModel | 17.14.1 | transitive | FloatingTools.Tests |
| Microsoft.TestPlatform.TestHost | 17.14.1 | transitive | FloatingTools.Tests |
| Newtonsoft.Json | 13.0.3 | transitive | FloatingTools.Tests |
| PdfPig | 0.1.16 | direct | FloatingTools.Tests |
| PDFsharp-WPF | 6.2.4 | direct, transitive | FloatingTools.App, FloatingTools.Tests |
| RapidOcrNet | 4.2.0 | direct | FloatingTools.App, FloatingTools.Tests |
| SkiaSharp | 3.119.1 | direct, transitive | FloatingTools.App, FloatingTools.Tests |
| SkiaSharp.NativeAssets.Linux.NoDependencies | 3.119.1 | transitive | FloatingTools.App, FloatingTools.Tests |
| SkiaSharp.NativeAssets.macOS | 3.119.1 | transitive | FloatingTools.App, FloatingTools.Tests |
| SkiaSharp.NativeAssets.Win32 | 3.119.1 | transitive | FloatingTools.App, FloatingTools.Tests |
| System.IO.Packaging | 10.0.2 | transitive | FloatingTools.Tests |
| System.Numerics.Tensors | 9.0.0 | transitive | FloatingTools.App, FloatingTools.Tests |
| System.Security.Cryptography.Pkcs | 8.0.2 | direct | FloatingTools.Tests |
| WpfMath | 2.1.0 | direct, transitive | FloatingTools.App, FloatingTools.Tests |
| XamlMath.Shared | 2.1.0 | transitive | FloatingTools.App, FloatingTools.Tests |
| xunit | 2.9.3 | direct | FloatingTools.Tests |
| xunit.abstractions | 2.0.3 | transitive | FloatingTools.Tests |
| xunit.analyzers | 1.18.0 | transitive | FloatingTools.Tests |
| xunit.assert | 2.9.3 | transitive | FloatingTools.Tests |
| xunit.core | 2.9.3 | transitive | FloatingTools.Tests |
| xunit.extensibility.core | 2.9.3 | transitive | FloatingTools.Tests |
| xunit.extensibility.execution | 2.9.3 | transitive | FloatingTools.Tests |
| xunit.runner.visualstudio | 3.1.4 | direct | FloatingTools.Tests |

36 packages.

## Advisory review, 2026-12-09

### Two kinds of coverage

`dotnet list package --vulnerable --include-transitive` reports **no vulnerable packages** for FloatingTools.App and FloatingTools.Tests. It only matches NuGet package versions against the GitHub Advisory Database, which covers managed packages. It does **not** see vulnerabilities in the native libraries those packages ship (`pdfium.dll`, `libSkiaSharp.dll`, `onnxruntime.dll`). Those are tracked upstream (Chromium, Skia, ONNX Runtime), not as NuGet advisories. The native components were checked by hand against upstream advisories:

| Native component | Shipped in | Untrusted input reaching it | Finding | Action |
|---|---|---|---|---|
| PDFium (`pdfium.dll`) | bblanchon.PDFium.Win32 | Yes: PDFs the owner adds to Notes are parsed inside the FloatingTools process | Four PDFium advisories (NVD and CVE records, checked 2026-12-09) were fixed in Chrome builds after branch 8086: CVE-2026-121113, a heap buffer overflow (CWE-122), and CVE-2026-121166, a type confusion (CWE-843), both via a crafted PDF; CVE-2026-121179, a use-after-free (CWE-416) via a crafted HTML page. These three are Chromium severity High, fixed in 157.0.8103.38. CVE-2026-130976, a use-after-free (CWE-416) via a crafted PDF, is Chromium severity Medium, fixed in 158.0.8127.36. CISA-ADP scores all four CVSS 3.1 8.8 (High); the Chrome CNA publishes no CVSS score. Build 8086 predates all four fixes, and build 8193 follows them. | **Updated 157.0.8086 → 160.0.8193** (chromium/8193, 2026-11-30, the latest build). The PDF suites pass. The release archive `pdfium-win-x64.tgz` was checked on 2026-12-09 against its published SHA-256. Its `pdfium.dll` is byte-identical to the one the NuGet package ships, and `licenses/PDFium/` now matches its `licenses/` folder byte for byte. That added `highway.txt` (Apache-2.0) and restored a final blank line to `abseil.txt`. |
| Skia (`libSkiaSharp.dll`) | SkiaSharp 3.119.1 (a direct reference, also required by RapidOcrNet) | Screen captures for OCR, which FloatingTools makes itself. Images in notes are decoded by WPF, not by Skia. Skia also writes PDF exports. | CVE-2026-119261 (the SkSL compiler, CVSS 9.6) affects every 3.119.x release. No 3.119.x fix will ship, because SkiaSharp v3 is out of support (mono/SkiaSharp#5572). The bug is reachable only by compiling SkSL (`SKRuntimeEffect` or Skottie animations). FloatingTools uses neither, and a source search finds no runtime effect. SkiaSharp 3.119.4 updates libexpat (CVE-2025-59375, a denial of service in XML parsing), but Skia uses expat only for SVG and XML parsing, which FloatingTools does not use. | **No change:** neither CVE is applicable. Before distribution, move to a supported SkiaSharp (4.155 or later) once RapidOcrNet supports it, and repeat the OCR and PDF export tests. |
| ONNX Runtime (`onnxruntime.dll`) | Microsoft.ML.OnnxRuntime 1.29.0, through RapidOcrNet | No: it loads only the OCR models bundled with the app, never a model from a document or the network | The ONNX Runtime security page lists no published advisories. CVE-2026-28500 concerns the separate Python `onnx` package (`onnx.hub.load`), which is not shipped. | No change. |
| Bundled OCR models | RapidOcrNet 4.2.0 | No | These are data files, not code. | No change. |

Three managed packages parse untrusted input: Markdig (Markdown and AI answers), DocumentFormat.OpenXml (Word import) and PDFsharp (PDF assembly). None has an advisory in the managed audit above.

### Unresolved

- SkiaSharp 3.x is out of support, so future Skia advisories will not be fixed on this line. Moving to SkiaSharp 4.155 or later is a release prerequisite, and depends on RapidOcrNet compatibility.
- The PDFium advisories are "Unreviewed" GitHub entries derived from Chromium release notes. Chromium does not publish PDFium patches separately, so staying on a recent bblanchon build is the only practical remedy. Check PDFium again before every release.
- In-process PDF parsing remains the largest native attack surface (see SECURITY.md, Known limits).

Sources: the GitHub Advisory Database search "PDFium 2026"; https://github.com/mono/SkiaSharp/issues/5572; https://github.com/mono/SkiaSharp/pull/5574; https://github.com/microsoft/onnxruntime/security; https://www.nuget.org/packages/bblanchon.PDFium.Win32; https://github.com/bblanchon/pdfium-binaries/releases.
