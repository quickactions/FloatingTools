# Security and privacy

This page says what FloatingTools protects, how, and where that protection ends. It covers FloatingTools on its own and with Adaptive AI Menu (AI Menu), the companion app it can be paired with.

## Reporting a problem

Report a suspected vulnerability privately to the repository owner. Don't open a public issue, and don't include real API keys, notes or other personal data in the report; use synthetic data to reproduce. Nothing in this repository is published as a release yet (see [Release prerequisites](#release-prerequisites)).

## Security model in one paragraph

FloatingTools is a single-user Windows desktop app. It trusts the Windows account it runs in and nothing beyond it. It defends against:
- other Windows users;
- remote content (AI answers, imported files, PDFs, links);
- runaway or mistaken AI cost;
- private content reaching a model without a request that names it;
- a program impersonating AI Menu on its pipes when you have not paired it.

It does **not** defend against malware running as the same Windows user. Such a program can:
- read the user's files;
- decrypt anything DPAPI protects for that user;
- drive the app's UI;
- edit its settings and spending files;
- replace its executable.

## What is protected

### Credentials

- **Storage:**
  - API keys entered in **Settings → AI** are encrypted with Windows DPAPI for the current user, one file per provider, under `%LocalAppData%\FloatingTools`.
  - For OpenAI, `OPENAI_API_KEY` is read from the environment if no key is saved.
- **Where keys go:**
  - only in the HTTPS request header to that provider;
  - never into notes, settings, logs, the spending record, error messages, or text sent to AI Menu.
- **Tests:**
  - A synthetic canary key is checked against messages, usage records and spending files.
  - The repository history was scanned for key shapes, and only synthetic test values were found.
- **Limit:** DPAPI stops other Windows users and accidental copying of the files to another machine or into source control. It does not stop a program running as you.

### Private content and the model

Opening a tool or an item sends nothing to any model. A request is sent only when you start an AI action, and it carries only that action's content:

| Action | What is sent |
|---|---|
| Quick Chat: Send | the open conversation, with the images attached to its messages |
| Notes AI action | the selected text and, for Custom, your instruction (the request type has no other content field) |
| Translate | the text to translate; hover translation also sends the sentence around the word |
| Text capture | nothing until you translate: the screenshot and OCR stay on the computer; only recognized text is sent, with Translate |
| Controller tool instruction | your instruction, to AI Menu, which sends it to its provider |

- **Never sent by opening or browsing:** notes, note titles, saved conversations, calendar events, translation history, the clipboard (read only when you paste), PDFs in notes.
- **AI Menu's model sees FloatingTools' state, not its content:** the tool open, panel, dock side, theme, sizes, undo counts, the permission table, languages, shortcuts and AI model names with whether a key exists (never a key).
- **Reading note text or calendar events is unavailable** to AI Menu. No setting, environment variable or data folder can turn it on. Only test code with synthetic data can, through an internal constructor, and a source test checks this.
- **Reading, changing and sending are separate:**
  - *Local reading and navigation* (open a note or a date; finding a note by its title) happen inside FloatingTools; the text is not returned. Opening is allowed by default.
  - *Local changes* (create or append to a note, add an event, draft a chat) ask you by default.
  - *External disclosure*: only Translate sends text to a provider. It always asks; it cannot be set to Allow.
  - All of these run only during your own instruction typed in the Controller tool, never on a request AI Menu starts by itself.
  - An **Allow** covers only the category it is set for; no permission covers reading note or event content.
  - **Approvals are bound** to the request and its parameters, the AI Menu process, your instruction and the permission table, and for a translation to the provider and model shown. All of this is checked again before every step. Turning access off, changing the pairing or a permission, or ending the instruction stops the steps not yet run and cancels the one running. Steps already done are reported as done; nothing is recalled.
  - **Undo from AI Menu** reaches only the Controller's own latest change, with the receipt FloatingTools issued for it. Your own changes have no receipt and are never undone from AI Menu.
  - **Note names stay local:** AI Menu learns only whether a title matched exactly one note, at most 3 times per instruction.

- **Evidence:** tests with synthetic canary text inspect the fake provider's recorded requests and the Controller's answers, through state and capability reads, plans of several steps, handoffs, conversation history and refused reads, and show that unrelated canaries never appear. See [docs/security/security-review-handoff.md](docs/security/security-review-handoff.md).

### Provider privacy

These are the providers' published API terms (checked 2026-12-06), not a check of your account. Settings shows them per provider, separately for training, retention, abuse monitoring, caching, your account and eligibility.

- **Routing:** each tool sends its request only to the provider chosen for it. If that provider can't be used, the request fails. It is never moved to another provider.
- **OpenAI:**
  - Training: API data is not used for training by default.
  - Retention: requests are sent with `store=false`, so OpenAI keeps no stored response object. That is **not** zero data retention: abuse-monitoring logs may be kept up to 30 days. Zero retention needs OpenAI's approval for your organization.
  - Caching: OpenAI may cache long prompts automatically; FloatingTools sets no cache options.
- **Anthropic:**
  - Training: API data is not used for training by default.
  - Retention: up to 30 days by default; content flagged by safety classifiers may be kept longer (up to 2 years).
  - Caching: only when a request asks for it; FloatingTools never does.
- **Google Gemini: not used.**
  - Unpaid Gemini API use may be used to improve Google products and read by human reviewers; paid use is not.
  - Whether a key is paid depends on its Google Cloud billing account, which FloatingTools cannot verify. Your own statement is not verification, so there is no confirmation setting and no override. Gemini requests are refused before anything is sent.
  - Google's terms also require users to be 18 or older, and allow only paid services to be offered in the EEA, UK and Switzerland.
- **What is not claimed:**
  - FloatingTools does not claim zero data retention.
  - FloatingTools does not claim that a request parameter overrides your account settings or contract.
  - Your provider account settings (for example, data-sharing programs you joined) still apply.
- **No collection for training or evaluation:** FloatingTools has no telemetry, analytics or upload of your content, and builds no training, fine-tuning or evaluation dataset. Evaluation runs use synthetic cases only.

### Spending

Every model request reserves its worst-case cost in a spending record shared with AI Menu before it is sent. A refusal sends nothing.

- **Default limits:** $1 a day, $10 a month, $0.50 a request, 120 requests an hour, 4 at once.
- **Unknown results:** they count at full cost.
- **Unknown or stale prices:** the request is refused with an explanation. A guessed ceiling is not a reliable maximum, so none is used.
- **Emergency stop:** **Stop all AI requests** (in either app) stops running requests in both apps, and blocks all provider traffic until you resume. That includes connection tests and model lists. Stopping ends the wait for an answer. It cannot recall what a provider already received, so an interrupted request stays counted at its full reservation.
- **Missing, damaged or inconsistent spending files** keep AI stopped in both apps, model lists and connection tests included, and so does a deleted spending folder. They never bring back the defaults with AI on. You recover in Settings: save the limits, start a new record, then Resume. Recovery never resumes by itself, and the amounts in a lost record cannot be counted again.
- **Unresolved costs:** a request without a reliable cost (no token counts from the provider, a prompt above every listed price, or a result that could not be saved, for example because the app closed while it ran) is counted cautiously, and no new AI request is sent until you acknowledge it in Settings.
- **Who changes it:** only you, in Settings. No assistant or request can raise a limit, reset a counter or resume. Saving limits never changes the stop.
- **What the limits are:** app-side limits on *estimated* cost. They are not the provider's billing controls, and they guarantee nothing about the provider's bill.

Details: [docs/ai-spending.md](docs/ai-spending.md). Set a hard limit in each provider's billing console as well. It is the only limit that also covers other programs using the same key.

### AI Menu control (the Controller pipe)

AI Menu can operate FloatingTools over a named pipe only when you turn **Settings → AI Menu control** on (off by default).

- **The pipe:**
  - it accepts the current Windows user only;
  - it serves only the AI Menu you paired (below), in your own logon session;
  - it enforces a per-operation permission table;
  - it asks you, in FloatingTools' own UI, before anything not already allowed;
  - it never deletes;
  - it is bounded: one request per connection, a size limit and a read deadline on each request, and a 5-second deadline for writing each answer. A client that never reads is dropped, and it never holds up FloatingTools' exit.
- **What AI Menu receives from reads:** only typed state fields. AI Menu passes each read topic to its model through a fixed projection, so a field FloatingTools did not define never reaches a provider.
- **What AI Menu cannot do:** request text cannot grant itself a permission, and reading note or calendar content is not available.
- **Background:** [docs/controller-permissions.md](docs/controller-permissions.md) and [docs/controller-protocol.md](docs/controller-protocol.md).

### Pairing with AI Menu (both directions)

FloatingTools trusts one AI Menu, which you pair explicitly. Nothing is trusted because it answered first.

- **First contact:** when an AI Menu that is not paired connects (or answers the Controller tool), FloatingTools sends it nothing and serves it nothing. It shows the program's full path in **Settings → AI Menu control**, with **Pair** and **Ignore**. Pairing happens only when you select **Pair** for that exact path.
- **Every connection after that:** the peer's process is identified from the pipe (Windows reports its process id), and its full executable path and logon session are checked against the pairing before a byte is written or a request is served. A different path, an unidentifiable process or another session is refused, both when FloatingTools is the server (AI Menu control) and when it is the client (the Controller tool).
- **AI Menu checks FloatingTools the same way**, with its own **Pair** in its Settings.
- **Forget AI Menu** removes the pairing; the next AI Menu must be paired again.
- **Open AI Menu** (Controller tool) starts only the paired program, only on your click, with no arguments. The path is matched, not verified as signed, so a file replaced at that path would be started (see the limits below). The pairing, access and version checks above still apply to what answers.
- **What it stops:** a program that takes AI Menu's pipe name (for example while AI Menu is not running) or connects to FloatingTools' pipe; it is refused before any instruction, note or event text is exchanged.
- **What it does not stop** (the same-user boundary):
  - a program running as you that replaces the paired executable at the same path (a build folder in your profile is writable by you), injects into the paired process, or clicks **Pair** through UI automation;
  - a process that exits between the identity check and the exchange, with its id reused (a narrow race).

  Path matching is not proof of identity, and code signing would not be either against malware running as you: it would make a replaced file detectable, not stop a program that already runs with your rights. See [Release prerequisites](#release-prerequisites).

### Untrusted content

AI answers, imported Markdown, HTML and Word files, PDFs, `notes.json` and pasted text are all treated as data.

- **Links:**
  - only `http`/`https` links can be opened;
  - only by Ctrl+Click or an explicit action;
  - they are handed to the shell in canonical form.
- **Other schemes:** `javascript:`, `file:` and others become plain text.
- **Images:**
  - images in AI answers and imported Markdown are never downloaded;
  - HTML import accepts only embedded `data:` images, up to 10 MB each and 40 MB in total.
- **Import size limits:**
  - Markdown: 512 KB;
  - HTML: 4 MB.
- **Open externally:**
  - only works for a note's own PDF copy inside the Notes asset store;
  - the file must have a `.pdf` name and start with the PDF signature;
  - so a tampered `notes.json` cannot make it launch a program, shortcut or script.
- **Commands:** model output is never run as a command. AI features return typed results that FloatingTools validates.

### Approvals and synthesized input

FloatingTools' approval buttons ignore clicks raised by code, UI Automation's Invoke or a command, a press on another button, and a press in the first 400 ms. This stops accidental activation and simple automation. It does **not** prove that a person pressed the button. WPF cannot tell input synthesized by a program running as you (SendInput) from a physical mouse or keyboard. The tests drive the guard with WPF input sequences, which shows the guard's rules, not physical origin.

### Local data

- **Where:** notes and their assets, saved conversations and their images, translation history, saved and frequent words, calendar events, settings, the PDF reader state and the AI model list stay under `%LocalAppData%\FloatingTools`. The shared spending files are under `%LocalAppData%\AiSpending`, with the marker `%LocalAppData%\AiSpending.in-use` beside them.
- **Encryption at rest:** only the API keys (DPAPI, per user). Everything else is plain JSON protected only by your profile's file permissions (you, SYSTEM and administrators). Full-disk encryption (BitLocker or Device Encryption) is what protects these files on a lost or stolen computer. A proposal for encrypting content is in [docs/security/local-encryption-proposal.md](docs/security/local-encryption-proposal.md). It is not implemented.
- **Backups:** before a notes format upgrade, a one-time copy of `notes.json` is kept beside it; a damaged spending ledger is kept aside under another name. They are as sensitive as the originals and are not encrypted. Windows File History or OneDrive backups of your profile, if you use them, copy these files too.
- **Temporary files:** writes go to a `.tmp` file in the same folder and are then moved into place; an interrupted asset copy (`.partial`) is removed at the next start. FloatingTools writes nothing to `%TEMP%`.
- **Logs and crash reports:** FloatingTools writes no log file and no crash report of its own. Diagnostic lines go to the Windows debug output (visible to a debugger or a debug-output viewer running as you): AI failures record only the provider and error kind, never prompt text or keys (tested with canaries); a few file-operation failures include the exception text, which can contain file paths. An unhandled crash is handled by Windows Error Reporting under your Windows settings; a memory dump, if your system is configured to collect one, can contain anything the app held in memory, including decrypted keys and open notes.
- **Spending files and the activity list:** app, tool, provider, model, times, token counts and amounts only; no prompt, answer or key (tested with canaries).
- **Screen captures:** they never leave the machine. Only recognized text is sent, and only when you translate it.
- **Network:** FloatingTools has no telemetry and no update check. It contacts nothing but the AI provider you chose, and only for a feature you used.

## Known limits (residual risk)

| Area | Status |
|---|---|
| Malware running as the same Windows user | Out of scope: it can read data, decrypt keys, edit settings and spending files, and drive the UI. |
| PDF parsing | PDFium parses PDFs inside the FloatingTools process. A malicious PDF exploiting a PDFium bug could run code as you. PDFium was updated to build 8193 on 2026-12-09 for four advisories, three of Chromium severity High and one Medium (see [docs/security/dependencies.md](docs/security/dependencies.md)). Check it again before every release. |
| Skia | SkiaSharp 3.119.1 is out of support upstream. Its known SkSL advisory is not reachable from FloatingTools, which uses no runtime effects, but future Skia fixes will not reach this line. |
| Approvals | They refuse code and automation clicks, but cannot tell a person from input synthesized by a program running as you. |
| Gemini | Not used: whether a key is paid cannot be verified. |
| Spending amounts | Estimates from token counts and a dated price list, not the provider's bill. Input is reserved at one token per UTF-8 byte, which is above what byte-level tokenizers produce, but no tokenizer guarantees it. A completed request that cost more than its reservation counts its real cost, and can take a day past its limit; the next request is then refused. |
| Spending files | A program running as you can delete the spending folder *and* its marker, or edit the files. The protection is against accidents and runaway loops, not same-user malware. |
| Cancellation | Stops waiting; cannot recall a request a provider already received. |
| Unsigned builds | Executables are not code-signed, so Windows cannot verify where a copy came from. |
| Pairing | Owner-approved, by full path and logon session. Same-user malware can replace the paired file, inject into it or click Pair through UI automation. |
| Note titles | A Controller plan that names a note by title learns only whether exactly one note matched, at most 3 times per instruction, and never its text. |

| Debug output and crash dumps | Not files FloatingTools writes, but readable by programs running as you; a configured crash dump can contain decrypted keys and open content. |
| Local files | Plain JSON except the keys; protected by profile permissions and disk encryption, not by FloatingTools. |

## Release prerequisites

None of these is done yet. They are grouped by the step they block. The earlier steps' requirements apply to later steps too.

### Before publishing the source

1. **History review:** no keys, personal data or personal paths in the history to be published. FloatingTools' history was scanned for key shapes, and only synthetic test values were found. Adaptive AI Menu's history contains personal folder paths; its SECURITY.md describes the options. History is rewritten only with the owner's approval.
2. **Clean working tree:** the current changes reviewed and committed, with `git diff --check` clean, and no local settings, logs or test output committed.
3. **Documentation:** this page, [docs/ai-spending.md](docs/ai-spending.md) and the Controller documents match the code, and claim no zero data retention, signing or protection against same-user malware.
4. **Third-party notices:** complete for every shipped component. The PDFium license texts were checked against the `chromium/8193` release archive on 2026-12-09 and match it byte for byte (see [docs/security/dependencies.md](docs/security/dependencies.md)). `.gitattributes` keeps Git from converting them. Copies committed earlier were converted, so stage them once with `git add --renormalize licenses/PDFium` (and `git add licenses/PDFium` for the new one); a plain `git add` skips files that did not change on disk.

### Before distributing executables

1. **Code signing:**
   - an Authenticode certificate (OV or EV) held by the publisher;
   - every shipped executable and DLL signed;
   - timestamping.

   A certificate is a purchase that needs the owner's approval.
2. **Signed pairing:** pair the apps by signer as well as by path once both are signed, so that a moved or updated copy stays trusted and a different signer is refused. Install to a folder only administrators can write (Program Files), so the paired file cannot be replaced by a program running as you. Neither step protects against malware already running as you.
3. **Dependencies:**
   - regenerate [docs/security/dependencies.md](docs/security/dependencies.md);
   - run `dotnet list package --vulnerable --include-transitive` (managed packages only);
   - check the native components (PDFium, Skia, ONNX Runtime) against their upstream advisories;
   - move off SkiaSharp 3.x, which is out of support.
4. **Release checklist:**
   - a reproducible Release build from a clean checkout;
   - the full test suite, and the real-process tests run one at a time on an unlocked, idle workstation;
   - the manual acceptance pass in Light and Dark, English and Hebrew.
5. **Privacy notice:** a user-facing notice that matches the provider terms shown in Settings, re-checked against the providers' current pages.
6. **Provider billing:** the documentation and Settings tell users to set a hard limit in each provider's billing console, because the app-side limits are estimates.

### Before expanding sensitive Controller capabilities

This covers reading note or event content, deleting, and any send without a per-request approval.

1. Signed pairing (above) on both pipes, checked against a pinned publisher.
2. A real-provider evaluation of the capability with synthetic data, and canary tests showing that unrelated content never reaches the provider.
3. Least data: per-request scopes, size limits, and a record of what was shared that the owner can see.
4. A new protocol version, with fixtures and a failing test for each rule.
5. Content encryption at rest decided (see [docs/security/local-encryption-proposal.md](docs/security/local-encryption-proposal.md)). Content that may leave the app should not be the least protected data on disk.

### Before AI Menu may start automatically

Automatic startup of the assistant (AI Menu starting with FloatingTools, or answering without being opened) is **not implemented**. It must not be added until all of these hold:

1. **Signatures:** both apps are code-signed, and each checks the other's signature, not only its path, before talking to it.
2. **Spending:** spending protection is on, with limits you set, and the emergency stop works when the other app isn't running.
3. **Opt-in:** you turn automatic startup on explicitly, in each app's Settings, with the cost and privacy consequences shown. It is never on by default, and never enabled by a request or a model.
4. **Visibility:** a visible indicator shows while the assistant is running in the background, with a one-click stop.
5. **Separate tests:** the startup path has its own tests, including that a refused or stopped state survives a restart.
6. **Stop on start:** an assistant started automatically checks the spending stop before any provider traffic, including metadata, as both apps already do.
