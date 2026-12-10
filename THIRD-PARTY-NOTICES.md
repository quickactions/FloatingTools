# Third-party notices

## Open XML SDK 3.5.1

FloatingTools uses the Open XML SDK to generate local Microsoft Word `.docx`
exports without requiring Microsoft Word or COM automation. This pulls in two
NuGet packages from the same upstream project, both MIT-licensed under the
same Microsoft copyright:

- `DocumentFormat.OpenXml` 3.5.1
- `DocumentFormat.OpenXml.Framework` 3.5.1 (a dependency of the package
  above; shipped in the publish output as `DocumentFormat.OpenXml.Framework.dll`)

- Project: https://github.com/dotnet/Open-XML-SDK
- NuGet: https://www.nuget.org/packages/DocumentFormat.OpenXml/3.5.1
- License: MIT
- Copyright: © Microsoft Corporation. All rights reserved.

The license text is included at `licenses/Open-XML-SDK-MIT.txt`.

## CommunityToolkit.Mvvm 8.4.0

FloatingTools uses `CommunityToolkit.Mvvm` (the .NET Community Toolkit's MVVM
library) for observable view-model state and commands.

- Project: https://github.com/CommunityToolkit/dotnet
- NuGet: https://www.nuget.org/packages/CommunityToolkit.Mvvm/8.4.0
- License: MIT
- Copyright: (c) .NET Foundation and Contributors

The license text is included at `licenses/CommunityToolkit-Mvvm-MIT.txt`,
copied verbatim from the package's own bundled `License.md`.

Note: the package also bundles a broader `ThirdPartyNotices.txt` covering
components used elsewhere in the wider .NET Community Toolkit source tree
(e.g. UWP notification helpers, a Markdown control). Those components are
not part of the `CommunityToolkit.Mvvm`-only feature set FloatingTools
references (`ObservableObject`, `RelayCommand`, `AsyncRelayCommand`, and
related MVVM helpers), so that broader notices file is not reproduced here
to avoid attributing components FloatingTools does not actually use. This
could not be fully verified against the package's compiled contents, so it
is noted here rather than asserted as certain.

## PDFsharp-WPF 6.2.4

FloatingTools uses `PDFsharp-WPF` to generate the local Saved Words PDF
export. (Notes PDF export is written with SkiaSharp, below.)

- Project: https://github.com/empira/PDFsharp
- NuGet: https://www.nuget.org/packages/PDFsharp-WPF/6.2.4
- License: MIT
- Copyright: (c) 2026 empira Software GmbH

The license text is included at `licenses/PDFsharp-WPF-MIT.txt`. The package
itself does not bundle a standalone `LICENSE` file; the copyright holder and
year above are taken from the package's own NuGet metadata (`nuspec`
`<copyright>` field), and the license type is taken from its declared SPDX
license expression (`MIT`).

## RapidOcrNet 4.2.0

FloatingTools includes `RapidOcrNet`, a .NET implementation of the RapidOCR
pipeline using PaddleOCR ONNX models and SkiaSharp image processing.

- Authors: BobLd, RapidOCR
- Project: https://github.com/BobLd/RapidOcrNet
- NuGet: https://www.nuget.org/packages/RapidOcrNet/4.2.0
- License: Apache License 2.0

The Apache License 2.0 text is included at `licenses/Apache-2.0.txt`.

## Bundled PP-OCRv5 Latin models and dictionary

The RapidOcrNet package bundles these PaddleOCR model assets:

- `ch_PP-OCRv5_mobile_det.onnx`
- `ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx`
- `latin_PP-OCRv5_rec_mobile_infer.onnx`
- `ppocrv5_latin_dict.txt`

- Project: https://github.com/PaddlePaddle/PaddleOCR
- Model source referenced by RapidOcrNet:
  https://github.com/RapidAI/RapidOCR/blob/main/python/rapidocr/default_models.yaml
- License: Apache License 2.0

The Apache License 2.0 text is included at `licenses/Apache-2.0.txt`.

## Microsoft.ML.OnnxRuntime 1.29.0

RapidOcrNet uses the `Microsoft.ML.OnnxRuntime` and
`Microsoft.ML.OnnxRuntime.Managed` packages to execute its ONNX models.

- Project: https://github.com/microsoft/onnxruntime
- NuGet: https://www.nuget.org/packages/Microsoft.ML.OnnxRuntime/1.29.0
- Managed NuGet:
  https://www.nuget.org/packages/Microsoft.ML.OnnxRuntime.Managed/1.29.0
- License: MIT

The package license is included verbatim at
`licenses/OnnxRuntime-MIT.txt`. Its packaged third-party notices are included
verbatim at `licenses/OnnxRuntime-THIRD-PARTY-NOTICES.txt`.

## SkiaSharp 3.119.1

FloatingTools uses `SkiaSharp` and `SkiaSharp.NativeAssets.Win32` directly to
write exported Notes PDFs (text in embedded font subsets, vector graphics,
images and links). RapidOcrNet also uses them for bitmap decoding and image
processing.

- Project: https://github.com/mono/SkiaSharp
- NuGet: https://www.nuget.org/packages/SkiaSharp/3.119.1
- Native assets NuGet:
  https://www.nuget.org/packages/SkiaSharp.NativeAssets.Win32/3.119.1
- License: MIT

The package license is included verbatim at `licenses/SkiaSharp-MIT.txt`.
The packaged native-assets third-party notices are included verbatim at
`licenses/SkiaSharp-THIRD-PARTY-NOTICES.txt`.

## Clipper2 2.0.0

RapidOcrNet uses `Clipper2` for polygon clipping and offsetting during text
detection.

- Author: Angus Johnson
- Project: https://github.com/AngusJohnson/Clipper2
- NuGet: https://www.nuget.org/packages/Clipper2/2.0.0
- License: Boost Software License 1.0

The package license is included verbatim at
`licenses/Clipper2-BSL-1.0.txt`.

## WPF-Math (XAML-Math) 2.1.0

FloatingTools uses WPF-Math to render LaTeX formula blocks in Notes and in
Notes exports. This pulls in two NuGet packages from the same upstream
project:

- `WpfMath` 2.1.0 (declared license: `MIT AND OFL-1.1`)
- `XamlMath.Shared` 2.1.0 (a dependency of the package above; MIT)

- Project: https://github.com/ForNeVeR/xaml-math
- NuGet: https://www.nuget.org/packages/WpfMath/2.1.0
- NuGet: https://www.nuget.org/packages/XamlMath.Shared/2.1.0
- License: MIT
- Copyright: (c) 2010 Alex Regueiro; (c) 2023 WPF-Math Contributors;
  (c) 2023 XAML-Math Contributors

The MIT license text is included at `licenses/WpfMath-MIT.txt`, copied
verbatim from the upstream `LICENSE.md` at the commit the 2.1.0 packages were
built from (`d6f576345998777dcf7ad112da1add9bd7ad9674`).

### Fonts embedded in WPF-Math

`WpfMath.dll` embeds these fonts as unmodified resources:

- `cmex10.ttf`, `cmmi10.ttf`, `cmr10.ttf`, `cmsy10.ttf` (Computer Modern by
  Donald E. Knuth), distributed under the Knuth License: unlimited copying
  and redistribution without modification.
- `jlm_msam10.ttf` (Copyright (c) 1997, 2009, American Mathematical Society,
  with Reserved Font Names `eufb10`, `eufm10`, `msam10`, `msbm10`), licensed
  under the SIL Open Font License, Version 1.1.

FloatingTools neither modifies nor renames these fonts and does not sell them
on their own. The package's font notices, including the full SIL Open Font
License 1.1 text, are included verbatim at `licenses/WpfMath-FONT-LICENSES.txt`.

## Markdig 1.4.0

FloatingTools uses Markdig to read Markdown files the user imports into Notes
(CommonMark, with pipe tables, task lists and `$…$` math). The Markdown is
parsed only into Notes content: nothing is rendered as HTML, executed or
fetched. On .NET 10 the package has no dependencies of its own.

- Project: https://github.com/xoofx/markdig
- NuGet: https://www.nuget.org/packages/Markdig/1.4.0
- License: BSD-2-Clause
- Copyright: (c) 2016-2026, Alexandre Mutel

The package does not bundle a license file. The license text is included at
`licenses/Markdig-BSD-2-Clause.txt`, copied verbatim from the upstream
`license.txt` at the commit the 1.4.0 package was built from
(`56e9c238584a44a169f174c881855c049768634c`, the commit named in the
package's own `nuspec`).

## PDFium (bblanchon.PDFium.Win32 160.0.8193)

FloatingTools reads PDF documents attached to Notes inside the app with PDFium,
the PDF library of the Chromium project: it renders pages, reads their text for
search and selection, and reports page sizes. PDFium is used to parse and
render only. This build has no JavaScript engine (V8 and XFA are disabled), and
FloatingTools never runs PDF actions, follows links, opens attachments or
fetches anything a PDF refers to.

- PDFium: https://pdfium.googlesource.com/pdfium/ (Chromium build 8193)
- Prebuilt binaries: https://github.com/bblanchon/pdfium-binaries, release
  `chromium/8193`. The NuGet package's x64 `pdfium.dll` has SHA-256
  `c77f05e64e9f096bf2f1259cb0223510463c895232e4aa4eca210a4f5c972341`, byte-identical
  to `bin/pdfium.dll` in the release archive `pdfium-win-x64.tgz` (SHA-256
  `7af887b8d1644395b5b2f536c67e58c8901e6cd5d3ae78b6d1aa94e6cb92017f`, as GitHub
  publishes it for that asset; `VERSION` 160.0.8193.0). Checked on 2026-12-09. Every
  license text below is byte-identical to that archive's `licenses/` folder.
- NuGet: https://www.nuget.org/packages/bblanchon.PDFium.Win32/160.0.8193
- License: BSD-3-Clause and Apache-2.0 (PDFium); the package is published under
  Apache-2.0
- Copyright: (c) 2014 The PDFium Authors

PDFium links these libraries into `pdfium.dll`. Their license texts, as the
binaries' release ships them, are included verbatim in `licenses/PDFium/`:

- PDFium itself: `pdfium.txt` (BSD-3-Clause, then Apache License 2.0)
- Abseil: `abseil.txt` (Apache-2.0)
- Anti-Grain Geometry 2.3: `agg23.txt`
- dragonbox: `dragonbox-Apache2-LLVM.txt`, `dragonbox-Boost.txt`
- fast_float: `fast_float.txt` (MIT)
- FreeType: `freetype.txt` (The FreeType Project License). Portions of this
  software are copyright © The FreeType Project (www.freetype.org). All rights
  reserved.
- HarfBuzz: `harfbuzz.txt` (Old MIT)
- Highway (google/highway): `highway.txt` (Apache License 2.0). This is the
  Highway license file of the revision PDFium 8193 builds with
  (`third_party/highway/LICENSE`), as the release archive ships it: the
  standard Apache License 2.0 text, with no copyright line of its own.

- ICU: `icu.txt` (Unicode License V3)
- Little CMS: `lcms.txt` (MIT)
- libjpeg-turbo: `libjpeg_turbo-md.txt`, `libjpeg_turbo-ijg.txt` (IJG, BSD-3-Clause,
  zlib). This software is based in part on the work of the Independent JPEG Group.
- OpenJPEG: `libopenjpeg.txt` (BSD-2-Clause)
- libpng: `libpng.txt` (PNG Reference Library License v2)
- LLVM libc: `llvm-libc.txt` (Apache-2.0 with LLVM exceptions)
- simdutf: `simdutf.txt` (MIT)
- zlib: `zlib.txt` (zlib License)

The release archive names two of these files `libjpeg_turbo.md` and
`libjpeg_turbo.ijg`; they are included unchanged under the names above so that
the license folder holds only `.txt` files.

## Scope of this document

This document covers every third-party NuGet package and native library that
lands in a self-contained `win-x64` publish output, verified directly against
`FloatingTools.App.deps.json` and the publish folder's file listing.

Two thin, Microsoft-published packages are pulled in transitively —
`Microsoft.Extensions.DependencyInjection.Abstractions` and
`Microsoft.Extensions.Logging.Abstractions` (both MIT-licensed, copyright ©
Microsoft Corporation) — along with the .NET and WPF runtime redistributables
themselves (`System.*`, `Presentation*`, `clr*`, `mscor*`, `hostfxr`,
`hostpolicy`, etc.), all part of the .NET SDK/runtime and licensed under the
same MIT terms as .NET itself. These are not given individual notice entries
here, consistent with standard practice for framework/runtime redistributables
in a self-contained .NET publish.
