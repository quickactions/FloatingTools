# Security review handoff: FloatingTools × Adaptive AI Menu

For an independent security audit. One document, kept identical in both repositories. Paths are given as `FloatingTools/…` and `AdaptiveAIMenu/…` (repository roots). State: uncommitted working trees on top of FloatingTools `236f950` and AdaptiveAIMenu `1a67b55`, dated 2026-12-07 and updated on 2026-12-09 after the independent review (section 12). Nothing is published.

## 1. Threat model

**Assets**
- Provider API keys.
- Private content: notes and their titles, saved Quick Chat conversations, calendar events, translation history, clipboard, screen captures and OCR text, attached images and PDFs, AI Menu conversations.
- The owner's money (paid provider APIs).
- The integrity of settings, permissions, pairing and spending rules.

**Adversaries in scope**
- Model output, prompt injection and remote content (AI answers, imported files, PDFs, links, text read from FloatingTools).
- Other Windows users on the same machine.
- A program running as the owner that has **not** compromised either app: it may take a pipe name first, connect to a pipe, or answer as a peer.
- The assistant itself: it must not raise budgets, reset counters, disable spending protection, grant itself permissions or read content it was not given.
- Mistakes and runaway loops (cost).

**Out of scope, documented as residual:** malware running as the same Windows user that reads files, decrypts DPAPI or Credential Manager data, injects into either process, replaces an executable, or drives the UI (including the Pair button). Provider-side handling beyond the published terms.

**Trust boundaries**
1. App → provider (HTTPS; the only network egress in either app).
2. FloatingTools ↔ AI Menu over two named pipes, both directions.
3. Owner input (mouse and keyboard in the app's own UI, with code and automation clicks refused) versus any text: model, document, OCR, IPC. Text is never owner approval. Input synthesized by a same-user program cannot be told apart from a person's.
4. Files in the owner's profile (settings, data, the shared spending folder).

## 2. Security-critical components changed

**Shared (byte-identical apart from the namespace line; hashes pinned in both test suites)**
- `FloatingTools/src/FloatingTools.App/Services/Ai/Spending/AiSpendingLedger.cs` = `AdaptiveAIMenu/src/AiMenu.Core/Spending/AiSpendingLedger.cs`: policy, ledger, prices, reservations, watcher.
- Fixture `ai-spending-v1.json` in both test projects.

**FloatingTools**
- `Services/Ai/AiClient.cs`: the only provider gateway, with spending, privacy check, stop token and retries.
- `Services/Ai/AiProviderPrivacy.cs`: per-provider terms and the Gemini block.
- `Services/Ai/Providers/*Adapter.cs`: payloads, `store=false`, usage parsing (cache writes).
- `Services/Controller/AiMenuServerTrust.cs`: pairing, in both client and server roles.
- `Services/Controller/ControllerDispatcher.cs`, `ControllerPermissions.cs`, `ControllerPipeServer.cs`: the Controller pipe, the permission table, peer identity and the content-disclosure gate.
- `App.xaml.cs`: composition and stop wiring.
- Settings UI: `ApplicationSettingsView.xaml`, `ControllerSettingsViewModel.cs`, `AiSpendingSettingsViewModel.cs`.

**AI Menu**
- `Core/Spending/BudgetedModelProvider.cs`: wraps every production provider.
- `App/Integrations/PairedFloatingToolsServer.cs`: client-side pairing.
- `Core/Settings/FloatingToolsAccessSettings.cs`, `Core/Assistant/AssistantAccess.cs`: allowed client and pending pairings.
- `App/Surfaces/SurfaceCoordinator.AiSpending.cs` and `SurfaceCoordinator.FloatingToolsAccess.cs`: stop, resume and owner pairing.
- `Core/Integrations/FloatingTools/FloatingToolsExecutor.cs`: what of FloatingTools' answers reaches the model.
- `App/Logging/*`, `Core/Security/SecretRedactor.cs`.

## 3. Provider-call entry points

**FloatingTools.** Everything goes through `AiClient`:
- `CompleteAsync` and `StreamAsync` are billed and reserved.
- `RefreshModelsAsync` and `TestConnectionAsync` read model metadata only; they are not billed and not reserved. They are still blocked, before any key is read, by the privacy rules and by the emergency stop (including unreadable spending rules).
- Callers: `QuickChatAiService` (Send), `AiNoteService` (Notes AI), `AiTranslationService` (Translate, hover translation, OCR translation, the Controller's translate step).
- Adapters: OpenAI Responses, Anthropic Messages, and Gemini (refused by `AiProviderPrivacy` before any send).

**AI Menu.** Every provider is created wrapped (`CompositionRoot` `.Wrap`, `ProviderManager.CreateProvider`), so all of the following pass `BudgetedModelProvider`:
- `TurnCoordinator` (panel, quick input and Controller turns, each tool round reserved separately);
- `ProviderManager` connection test (a real, billed request);
- evaluation harness (`EvalSpending`).

The Demo provider is local and not charged. OpenAI-compatible endpoints are refused (no price), loopback included, for requests and metadata alike. The connection test checks privacy and the stop (`BudgetedModelProvider.MetadataProblem`) before it registers or uses the credential.

## 4. Permission enforcement boundaries

- **FloatingTools is the authority** for every Controller operation. `ControllerPermissions` sets a per-category policy (Allow, Ask, Deny, Unavailable):
  - Destructive operations are Unavailable.
  - Content disclosure is Unavailable. No setting, environment variable or data root can change that; only an internal constructor used by tests can.
  - External send can only be Ask or Deny.
  - Item creation defaults to Ask.
- **Ask** is shown in FloatingTools' own window. Its buttons refuse code, UI Automation Invoke and command clicks, but not input synthesized with SendInput, which WPF cannot tell from a person. That is part of the same-user boundary.
- **Approvals are bound** to the request id and steps, the peer process and path, the instruction generation and the permission revision, and for a translation to the route shown. They are checked again before every step (`ControllerDispatcher.Revalidate`).
- **Content Undo** needs a receipt issued for the Controller's own change (`ControllerReceipts`).
- Content, item, external-send and disclosure categories run only during the owner's own instruction from the Controller tool (`NeedsInstruction`).
- "Always allow" is bound to the AI Menu program it was granted to.
- AI Menu validates plans (at most 3 steps, schema, values) before sending, but never decides permissions. No tool can change spending, permissions or AI Menu's own settings.

## 5. IPC authentication and pairing

| Direction | Server checks client | Client checks server |
|---|---|---|
| AI Menu → FloatingTools (Controller pipe) | FloatingTools: `ControllerDispatcher` with `ClientTrust` (`PairedAiMenuServer`) | AI Menu: `PairedFloatingToolsServer` |
| FloatingTools Controller tool → AI Menu (assistant pipe) | AI Menu: `AssistantAccessGate` (allowed FloatingTools, rate limits, duplicate ids) | FloatingTools: `PairedAiMenuServer` |

- **Pipes:** both are restricted to the current user by ACL.
- **Peer identity:** `GetNamedPipeClientProcessId` or `GetNamedPipeServerProcessId`, then the image path (`QueryFullProcessImageName`, normalized; UNC and relative paths refused), then the same logon session (`ProcessIdToSessionId`).
- **First contact (this batch):** no trust on first use in either app. An unpaired peer is refused, and is *offered* in the owner's Settings with its full path, with **Pair** and **Ignore**.
  - Pair succeeds only for the exact path shown (a stale Pair for a path that is no longer pending is refused).
  - Pairing never replaces an existing pairing.
  - Nothing is written to an unpaired server, and an unpaired client is not served.
  - Real-pipe and two-process tests show an unpaired peer receives nothing and no pairing is saved.
- **Limits:** path plus session is not identity proof.
  - Same-user malware can replace the paired file (build folders are user-writable), inject into it, or click Pair through UI automation.
  - The PID lookup is subject to a narrow reuse race.
  - Code signing plus a signer check plus an admin-only install folder would raise the bar, but not stop malware already running as the user.

## 6. Spending ledger and reservation lifecycle

- **Files:** `%LOCALAPPDATA%\AiSpending\{policy,ledger}.json` (or `AI_SPENDING_ROOT`), plus the marker `AiSpending.in-use` beside the folder. Once the marker exists, missing files are damage (stopped), never a first use.
- **Locking:** a session-local named mutex around every read-modify-write; atomic `.tmp` then move; fail-closed on an unreadable policy or ledger.
- **Reserve:** an upper bound, refused before sending when any of these hold:
  - the request would pass a daily, monthly, per-request, per-provider, rate or concurrency limit;
  - external AI is off (emergency stop);
  - the price is unknown (unlisted model, provider without prices, prompt above every tier);
  - the price list is stale (over 180 days).

  The upper bound is input × the highest input rate (1.25× on OpenAI GPT-5.6+ for automatic cache writes) plus the whole output allowance (reasoning included) × the output rate. Input is one token per UTF-8 byte of all text, plus 6,000 per image, 8 per message and 64 per request.
- **Settle:** from the provider's token counts, with uncached input, cache reads, cache writes (Anthropic, 2×) and output each at its own rate.
- **Release:** a rejection before processing counts 0.
- **Unknown:** cancel, timeout, lost connection, missing usage or the emergency stop counts the full reservation. A reservation whose outcome was never recorded (crash, or the record could not be written) also counts in full, and is unresolved: both apps refuse until the owner acknowledges. A completion above every tier is unpriced, and counts the larger of its reservation and its tokens at twice the dearest listed price.
- **Retries:** release the failed attempt, then reserve again. Every tool round is a separate reservation.
- **Clear activity:** removes entries, and keeps the totals and the hourly request count (`recent_starts`).
- **Save limits:** changes only the three amounts under the lock; the stop state is never written by it.
- **Start a new record:** owner-only, offered only when the ledger is unreadable; the old file is kept aside.
- **Emergency stop:** sets `external_ai_enabled=false` and increments `stop_generation`. Each app's watcher (folder events plus a poll) cancels its running requests when it sees the app stopped, a moved generation, or unreadable rules. Only the owner's Resume clears it. Cancellation cannot recall data already sent.
- **Known gap:** the byte estimate is above what byte-level tokenizers produce, but it is not a billing guarantee. Settlement uses the real counts, so a request's real cost can exceed its reservation, and a day can go over its limit by that request.

## 7. Privacy enforcement

- **Opening a tool or item sends nothing.** Each feature's request type carries only its action's content (Notes AI: the selection and an instruction).
- **Controller turns** get the instruction and FloatingTools' state, with:
  - no screen context;
  - no AI Menu conversation;
  - no note or calendar text (Unavailable);
  - content attached to a state answer dropped (`FloatingToolsExecutor`);
  - refused answers' data dropped;
  - key presence as a boolean only (typed record).
- **Provider privacy:**
  - no fallback between providers;
  - OpenAI `store=false`, never claimed as zero retention;
  - Anthropic default terms;
  - Gemini refused (paid status unverifiable; no owner override; 18+ and EEA/UK/CH restrictions noted);
  - compatible endpoints refused.
- **Settings** show training, retention, abuse monitoring, caching, account and eligibility separately, each with source and date.
- **No telemetry or analytics**, and no training, fine-tuning or evaluation data collection. Evaluation reports keep ids, outcomes and exception type names only.
- **Errors and logs:** provider error bodies are never surfaced; logs and trace record metadata; AI Menu logs are key-redacted.

## 8. Security regression tests

**FloatingTools (`tests/FloatingTools.Tests`)**
- `Services/Ai/AiSpendingLedgerTests`: pinned hashes; the fixture; unknown, stale and above-tier prices; cache, reasoning; lifecycle; rollover; restart; two instances at once; clear keeps totals.
- `Services/Ai/AiClientSpendingTests`: Gemini never used (even with an old confirmation, and only one source file may allow it); privacy subjects kept apart; key canary in errors and the usage log; StopAll; retry; the stop wiring in `App.xaml.cs`.
- `Services/Ai/PrivateContentPayloadTests`:
  - each feature sends only its own canaries through one shared client;
  - failures echoing content or the key leave no canary in shown errors, trace or debug output, the usage log or the spending files.
- `Services/Controller/ControllerDispatcherTests.PrivateContent`: canaries through state, capability and AI-model reads, multi-step plans, handoffs and refused reads; the stage switch honoured only on an isolated root.
- `Services/Controller/ControllerDispatcherTests.Pairing`, `AiMenuServerTrustTests`: offered, not paired; Pair, Ignore, Forget; other path, session or unidentifiable process refused; an unpaired real pipe receives nothing.
- Also: `ControllerDispatcherPermissionTests`, `ViewModels/ControllerToolViewModelTests`, `AiSpendingSettingsViewModelTests`, `Views/AiSpendingSettingsRuntimeTests`.
- `Services/Ai/CrossProcessEmergencyStopRole`: the FloatingTools side of the two-process tests (does nothing in a normal run).

**AI Menu (`tests/AiMenu.Tests`)**
- `Core/Spending/AiSpendingTests`: pinned hashes and fixture; every production provider wrapped; compatible endpoints refused; stop and lifecycle; the stop wiring in `SurfaceCoordinator`.
- `Core/ControllerTurnServiceTests.AControllerTurn_SendsTheModelOnlyTheInstructionAndState_NeverOtherPrivateContent`, mutation-checked (removing the state-answer filter fails it).
- `App/LogAndErrorCanaryTests`: provider failures echoing content and the key, through both adapters and the real logging stack.
- `App/FloatingToolsServerPairingTests`, `FloatingToolsAccessSettingsViewTests`, `AssistantAccessGateTests`, `AssistantHostAccessTests`, `Core/SecurityCorpusTests`.
- Explicit, real processes:
  - `App/CrossProcessEmergencyStopTests`: stop in each direction, refusal, Resume, unknown accounting, concurrent reservations from two processes;
  - `App/FloatingToolsIntegrationTests`: the Release FloatingTools; unpaired refusal; Controller-tool pairing.

## 9. Confirmed vulnerabilities and corrections

| # | Finding | Correction |
|---|---|---|
| 1 | Pairing trusted the first program to answer (trust on first use), in both directions. | Owner-approved pairing with the path shown, in both apps and both roles, plus a same-session check. |
| 2 | The test-only content-disclosure switch (an environment variable) also worked on the owner's real data. | Honoured only with an isolated data root; then removed from production entirely in the remediation (section 12, H1). |
| 3 | Unknown models were charged at a guessed ceiling that was not a guaranteed maximum. | Refused before sending (`price_unknown`), with an explanation. |
| 4 | A stale price list only warned. | Refused (`price_stale`). |
| 5 | OpenAI's automatic cache-write surcharge (GPT-5.6+) was not counted. | Uncached input reserved and settled at 1.25×. |
| 6 | Anthropic cache writes were not tracked. | Parsed and charged at 2×. |
| 7 | The owner's statement that a Gemini key was paid was treated as sufficient. | Gemini blocked; no override. |
| 8 | Local OpenAI-compatible endpoints in AI Menu had no bounded cost (and may proxy a paid service). | Refused. This changes behaviour for local-model users. |
| 9 | Verification defect, not a product defect: a canary test serialized message parts as `{}` and passed vacuously. | Rewritten to read every part, with a positive control and a mutation check. |

Earlier in this batch: the shared ledger, the PDF-only "Open externally", provider-error sanitising and the security evaluation corpus.

## 10. Residual risks

- **Same-user malware:** everything in section 1's out-of-scope list.
- **Pairing:** by path and session, not identity; there is a PID-reuse race.
- **Note-title probing:** a Controller plan naming a note by title learns only whether exactly one note matched, at most 3 times per instruction.
- **Hover translation** sends the surrounding sentence (an explicit action).
- **Input-token estimate:** one token per UTF-8 byte; above tokenizer output in practice, not guaranteed.
- **Approvals and Settings controls:** cannot tell a person from synthesized input.
- **Skia:** SkiaSharp 3.119.x is out of support; its SkSL advisory is not reachable from FloatingTools.
- **Prices:** a dated copy; batch, priority, regional and tax pricing not modelled (not requested by either app).
- **Cancellation:** cannot recall sent data.
- **Unencrypted local data** (except keys and AI Menu memory), including the notes upgrade backup and the kept-aside ledger; it relies on profile ACLs and disk encryption.
- **Crash data:** Windows Error Reporting dumps, if configured, contain memory (keys, content). FloatingTools' debug output and AI Menu's log can include exception text: key-redacted in AI Menu, not content-redacted.
- **PDFium** parses PDFs in-process.
- **Not exercised end to end:** the security corpus has not run against a real provider (no paid run authorized). The two-process stop tests use each app's production classes in test hosts, not the GUI apps with a fake provider; neither app has a provider-URL override, by design.

## 11. Release blockers

Each repository's SECURITY.md, under "Release prerequisites", lists them in four groups: before publishing the source, before distributing executables, before expanding sensitive capabilities, and before automatic startup. In short:

1. **Source:**
   - AI Menu's personal paths in documents and history (the owner decides between a fresh published repository, a history rewrite, or acceptance);
   - a clean, reviewed working tree;
   - documentation matching the code;
   - PDFium license texts re-checked against build 8193.
2. **Executables:**
   - code signing (a purchase needing the owner's approval), signer-based pairing, and an admin-only install folder;
   - native dependency checks, and SkiaSharp moved off 3.x;
   - full suites and the real-process tests on an unlocked, idle workstation;
   - both Release executables verified with isolated data;
   - manual acceptance;
   - a privacy notice.
3. **Sensitive capabilities:**
   - signer checks;
   - a real-provider evaluation;
   - least-data records;
   - a new protocol version;
   - a decision on content encryption ([local-encryption-proposal.md](local-encryption-proposal.md)).
4. **Automatic startup:** stays unimplemented until the conditions in each SECURITY.md hold.

## 12. Independent review remediation (2026-12-09)

| Finding | Disposition | Correction | Where |
|---|---|---|---|
| H1: content preview could be activated in production | **Fixed** | The environment switch was removed. Only the internal constructor (tests) can make content disclosure available. | `ControllerPermissions.cs`; `ControllerDispatcherTests.PrivateContent.NothingInFloatingTools_CanTurnContentDisclosureOn` |
| H2: authorization checked once, not at each side effect | **Fixed** | Approvals are bound to the request, steps, peer, instruction generation and permission revision, and checked again before every step. Revocation, a permission change or the end of the instruction stops later steps and cancels the running one. Cancellation reaches the operations. An Always allow after the instruction or table changed stores nothing. Completed steps are reported as done. Unknown outcomes are not retried. | `ControllerDispatcher.cs` (`Revalidate`, `CancelRunning`), `ControllerPermissions.cs`, `ControllerSettingsViewModel.AuthorizationChanged`; `ControllerDispatcherTests.Authorization` |
| H3: generic App control could undo content | **Fixed** | A content-history Undo is item create, and needs a single-use receipt for the Controller's own latest change, issued to the same AI Menu program. Manual Undo and Redo are unchanged. No content deletion was added. | `ControllerReceipts.cs`, `ControllerRequestParser.cs`, `ControllerProtocol.Category`; AI Menu `FloatingToolsTools.cs` |
| H4: budget saves could change the stop; Stop not robust | **Fixed** | Save limits changes only the amounts, under the lock. Only Resume resumes. `stop_generation` makes a missed Stop visible, and the watcher polls. A missing or unreadable policy, a missing ledger or a deleted folder counts as stopped. The stop covers metadata too. | `AiSpendingLedger.cs` (both apps), the watcher wiring in `App.xaml.cs` and `SurfaceCoordinator.AiSpending.cs`; two-process tests |
| Owner approval: payload and route not fully bound; synthetic-input claim | **Fixed / documented** | External sends show the whole text and are bound to the provider and model (`approval_stale` if they change). Docs now say a WPF input sequence does not prove a person. The intermittent approval test was a dispatcher race in the test (a continuation on the thread pool): fixed with bounded pumping, with no assertion weakened. | `ControllerDispatcher.cs`, `ControllerToolViewModel.cs`, `ControllerToolViewRuntimeTests.cs` |
| Provider policy after credential use and network | **Fixed** | Privacy and stop checks run before any key is read or sent, for metadata calls too. Compatible endpoints stay blocked (loopback included), Gemini stays blocked, and there is no override. | `AiClient.cs`, `BudgetedModelProvider.MetadataProblem`, `ProviderManager.TestAsync` |
| Spending accuracy and recovery | **Mitigated** | UTF-8 byte input estimate; 6,000 tokens per image; above-tier settlement at 2× the dearest price; hourly count kept apart from activity; missing or damaged files stay stopped, with owner recovery; the ledger shared byte-identically. The limits are documented as app-side estimates. | `AiSpendingLedger.cs`, `docs/ai-spending.md` |
| IPC robustness and disclosure | **Fixed** | A 5-second write deadline is not tied to shutdown; a client that never reads, or disconnects, does not hold up shutdown. Typed read projections in AI Menu. Note names are resolved locally, with an indistinguishable answer and a lookup limit. Canaries cover every read topic and provider request construction. | `ControllerPipeServer.cs`, `AssistantPipeServer.cs`, `FloatingToolsExecutor.Project` |
| Native dependencies | **Fixed (PDFium) / deferred (Skia)** | PDFium 157.0.8086 → 160.0.8193 (four PDFium advisories: three Chromium-severity High, one Medium; see dependencies.md). SkiaSharp's SkSL CVE is not reachable; the move off 3.x is deferred. | `docs/security/dependencies.md` |
| Local content unencrypted | **Deferred (proposal)** | Design only: DPAPI-wrapped key, AES-GCM, opt-in non-destructive migration. | [local-encryption-proposal.md](local-encryption-proposal.md) |
| Release verification touched real data | **Fixed** | `AIMENU_DATA_ROOT` isolates AI Menu's data, credentials, single-instance lock and spending folder. It enables no test behavior, and startup registration is a no-op. | `AppPaths.cs`, `CompositionRoot.cs`, `IsolatedDataRootTests` |

## 13. Closure fixes (2026-12-09)

| Finding | Correction | Where |
|---|---|---|
| H2: authorization not held across waits inside a step | A request-scoped `ControllerStepAuthority` (the run's token plus the same `Revalidate` binding) is checked after every wait and before each side effect: note selection and creation, calendar moves, showing a conversation, sending a translation. No new permission system. Completed effects are reported as done. | `ControllerStepAuthority.cs`, `ControllerWorkspace.cs`; `ControllerDispatcherTests.AsyncAuthorization` |
| H3: receipt bound to the latest step after an await | The mutation returns the exact `IReversibleAction` it recorded (`CalendarToolViewModel.AddEventRecordingAsync`); the receipt is issued for that action only. An owner action recorded meanwhile never gets a receipt. | `ControllerDispatcher.IssueReceipt`; the same test file |
| H4: damaged or inconsistent records not a full stop | The stop state, metadata calls, watchers and Settings in both apps treat a missing, damaged or inconsistent record as stopped. Recovery writes the rules stopped and never resumes. | `AiSpendingLedger.cs` (both apps), `AiSpendingRecoveryTests` (both apps) |
| Running metadata calls ignored the stop | Model lists and connection tests are linked to the stop token in both apps. | `AiClient.cs`, `BudgetedModelProvider.cs`; delayed fake-provider tests |
| Spending uncertainty | Completed requests that cannot be priced are unresolved and block billable requests until the owner acknowledges them. Images are bounded to 1,568 px and reserved per model. | `AiSpendingLedger.cs`, `QuickChatRequestBuilder.cs`, `docs/ai-spending.md` |
| PDFium notices and CVE text | The CVE classes and severities were corrected from the NVD and CVE records. `highway.txt` was taken from the `chromium/8193` archive `pdfium-win-x64.tgz` after its published SHA-256 was verified. That archive's `pdfium.dll` is identical to the shipped one, and every PDFium license file now matches it byte for byte. | `THIRD-PARTY-NOTICES.md`, `dependencies.md` |
