# AI spending protection (shared by FloatingTools and Adaptive AI Menu)

Both apps send requests to paid AI providers with the owner's own API keys. Every such request in either app passes one shared spending record first. The record decides before anything is sent, and it fails closed. The same source file (`AiSpendingLedger.cs`) is compiled into both apps; only its namespace line differs. Both test suites pin its hash and a shared fixture, so the two copies cannot drift.

## What is protected, and what is not

- **Counted:** every model request FloatingTools makes (Translation, Quick Chat, Notes AI) and every model request AI Menu makes, through every provider except AI Menu's local Demo provider. That includes AI Menu's connection test, which sends a real request, and the evaluation harness.
- **Metadata calls:** FloatingTools' connection test, and model lists in both apps, only read the provider's model metadata. That is not billed, so they are not counted. They are still provider traffic: the emergency stop blocks them, and so does any spending record that needs recovery (a missing, damaged or inconsistent policy or ledger; see [Emergency stop](#emergency-stop)). The emergency stop also cancels a model list or connection test that is already waiting on the provider; what was already sent is not recalled.
- **Not counted:**
  - requests other programs make with the same keys;
  - provider-side charges that do not come from these apps;
  - fixed fees.

  The provider's own dashboard and billing limits remain the authority. Set a hard limit there as well.
- **Amounts are estimates.** Each is computed from token counts and a built-in price list, rounded up to $0.000001. They are not the provider's bill. The limits here are app-side estimated limits. They are not the provider's billing controls, and they make no absolute guarantee about what a provider charges.
- **Only listed prices are used.** A request whose cost has no listed upper bound is refused, not estimated (see [Prices](#prices)).

## Files

- **Folder:**
  - `AI_SPENDING_ROOT` when set;
  - otherwise `{FLOATINGTOOLS_DATA_ROOT}\ai-spending` when that is set (isolated test instances);
  - otherwise, in AI Menu only, `{AIMENU_DATA_ROOT}\ai-spending` when that is set (an isolated AI Menu instance);
  - otherwise `%LOCALAPPDATA%\AiSpending`.
- **Files:**
  - `policy.json`: the owner's rules;
  - `ledger.json`: request entries and daily totals.

  Both are snake_case JSON. They hold no prompt, answer, document text or key; only:
  - app and tool names;
  - provider and model;
  - times;
  - token counts;
  - amounts.
- **Marker:** `{folder}.in-use`, a short text file beside the folder (for example `%LOCALAPPDATA%\AiSpending.in-use`). It is written with the first file and records that a spending record existed there.
- **Writes:** under a named mutex, `Local\AiSpending-{first 16 hex of SHA-256(lower-cased folder)}`, with a 5-second wait. Each write goes to a temporary file that is then moved into place, so a crash never leaves half a file.
- **Missing or damaged files never mean "start over with AI on":**
  - **First use** is only when neither file exists *and* the marker does not either. The defaults are written then.
  - **Policy unreadable, out of range, or missing** after first use: every request is refused (`policy_invalid`), and AI counts as **stopped**, including for metadata calls.
  - **Ledger unreadable or missing** after first use: every request is refused (`ledger_unreadable`), and AI counts as **stopped** in both apps, including for metadata calls, the stop watchers and Settings. The counts it held are not assumed to be zero.
  - **Inconsistent files:** the ledger records the highest stop generation it has seen (its own `stop_generation`, and that of every request it holds). A policy whose `stop_generation` is lower, for example rules restored from an older copy, is refused (`records_inconsistent`) and counts as stopped, even if it says AI is on.
  - **Folder deleted** (both files gone, marker present): the same as both of the above.
  - **Recovery, by the owner in Settings:**
    1. **Save** the limits. They are saved with AI still stopped, with a stop generation above every one seen, and the unreadable file is kept beside them under another name.
    2. **Start a new record**, if the ledger was damaged or missing. A damaged ledger is kept beside it under another name. The amounts in the old file cannot be recovered: today's and this month's totals start again from zero, and Settings says so. The rules are written stopped. This step is a decision only the owner makes.
    3. **Resume.** Recovery never resumes by itself. Resume refuses while either file is missing, invalid or inconsistent.
  - **What this does not cover:** a program running as you that deletes the marker as well as the folder. That is the same-user boundary below.

## Rules (defaults in brackets)

| Rule | Default | Allowed range |
|---|---|---|
| External AI on (the emergency stop turns it off; only Resume turns it on) | on | |
| Daily limit, local day | $1.00 | 0–1000 |
| Monthly limit | $10.00 | 0–10,000 |
| Most one request may cost | $0.50 | 0–100 |
| Requests per hour | 120 | 1–3600 |
| Requests at once | 4 | 1–16 |
| Warnings | at 50%, 80% and 100% of the day's or month's limit, once per period | |
| Per-provider monthly limits | none (file only) | |

A limit of 0 blocks every request. There is no "unlimited" setting.

**Saving limits never changes the stop.** Save reads the current policy under the lock and changes only the three amounts. AI stays stopped if it was stopped, and stays on if it was on. Saving limits at the same moment as a Stop in the other app cannot undo that Stop. A two-process test checks this.

The hourly request count is kept separately from the activity list (`recent_starts` in `ledger.json`, the start times of the last hour). **Clear activity** does not reset it.

## One request

1. **Reserve.** The request is priced at an upper bound, as if it used its whole output allowance:

   ```text
   estimated input tokens = UTF-8 bytes of all text (instructions, messages, tool definitions
                            and results, structured-output schema, attached state)
                          + each image's tokens (below) + 8 per message + 64
   output allowance       = the request's output limit, or a default bound
   reserved               = input tokens × the highest input rate that can apply
                          + output allowance × the output rate
   ```

   - **Why bytes:** both providers' tokenizers are byte-level, and a token covers at least one byte, so a prompt is not expected to have more tokens than bytes. This is a property of the tokenizers, not a billing guarantee. English is reserved at about four times its real size. Hebrew and other non-Latin scripts take 2–3 bytes per character, so they are not under-estimated, as the earlier character-based estimate could be.
   - **Images** (FloatingTools Quick Chat; AI Menu sends none): an image whose longer side is above 1,568 pixels is scaled down to fit, in the same format, before it is sent. An image whose size cannot be read is not sent. Each image is then reserved by its provider's published formula for its size: OpenAI, ⌈width/32⌉ × ⌈height/32⌉ patches times the model's multiplier from OpenAI's vision guide (1.2 for the GPT-5.6 models and gpt-5.4-nano). The guide does not list gpt-6-luna, gpt-6-sol, gpt-6.1-sol or gpt-6.1-terra, so they are reserved at the highest multiplier it lists, 2.46; that is a cautious assumption, not a documented bound. Anthropic, ⌈width/28⌉ × ⌈height/28⌉, which is at or above the count its vision guide gives for an image that is not resized. At 1,568 × 1,568 pixels that is at most 5,907 tokens, below the 6,000 used when the model is not known. These are estimates from published formulas, not billing guarantees; the settled cost uses the provider's own token counts.
   - **Output:** the default bound is 12,000 tokens in FloatingTools. Anthropic requests keep the adapter's 16,000. Reasoning (thinking) tokens are billed as output and count inside the same output limit, so the allowance covers them. Anthropic requests reserve 2,048 extra tokens for thinking.
   - **Headroom:** the reservation is the request's own upper bound. No extra margin is added. The byte count is the margin on the input side, and the output limit is a hard bound enforced by the provider.

   The reservation is refused, and nothing is sent, when it would pass a limit, break a rate rule, or has no listed price.
2. **Settle.** When the provider reports token counts, the entry is settled at the computed cost. Uncached input, cached input (cache reads), reported cache writes and output (reasoning included) are each charged at their own rate. The settled cost replaces the reservation. If the real cost is larger than the reservation, the larger cost counts. That can take a day's total past its limit, and the next request is then refused.
3. **Release.** When the provider rejected the request before processing it (for example invalid key, unknown model, rate-limited, context too long, or an HTTP error with no output), the reservation is released and counts 0.
4. **Unknown.** Anything else counts at the full reserved amount, so a lost answer is never treated as free. That covers cancel, timeout, lost connection, and the emergency stop. Cancelling stops waiting for the answer; it cannot recall a request the provider already received, which may still be processed and billed.
5. **Unresolved.** A request is counted cautiously (step 4, or the above-tier rule under [Prices](#prices)) and also recorded as **unresolved** (`spending_unresolved`) when either:
   - it completed but cannot be priced reliably (the provider reported no token counts, or the real prompt was above every listed tier); or
   - its outcome was never recorded: the app closed or crashed while it ran, or the record could not be written (see [When an outcome cannot be recorded](#when-an-outcome-cannot-be-recorded)).

   While any request is unresolved, no new billable request is reserved in either app. This is not a stop: model lists and Settings keep working. The owner reviews it in Settings and chooses **Acknowledge and continue**; acknowledging removes no amount and resets no counter.

- **Retries:** a retry reserves again after releasing the attempt it replaces. Only an attempt the provider rejected before processing it is retried automatically. An attempt with an unknown outcome is never retried automatically, because it may already be billed.
- **Multi-step turns:** each round of a multi-step (tool-calling) turn is a request of its own and is reserved on its own.

## Emergency stop

- **What it covers:** all provider traffic from both apps. That includes model requests, connection tests and model lists. Nothing is sent while it is on.
- **How it propagates:** each Stop writes `external_ai_enabled: false` and moves `stop_generation` up by one. Each app watches the folder, and also reads the stop state every few seconds in case a folder event is missed. It cancels its own running requests when it sees the app stopped, or sees that the generation moved. So a Stop followed quickly by a Resume in the other app still cancels requests that started before the Stop. Every new request also checks the policy under the lock before anything is sent.
- **A record that needs recovery counts as stopped.** A missing, invalid or inconsistent policy or ledger blocks requests and metadata calls, both watchers cancel the running requests, and Settings in both apps shows AI as stopped.
- **Running metadata calls:** the stop also cancels a model list or connection test already waiting on the provider (it reports that external AI was stopped while it ran).
- **Who can resume:** only the owner, with **Resume** in Settings. Saving limits, restarting an app, or a request or assistant tool cannot resume. In AI Menu, Resume also needs mouse or keyboard input: clicks raised by code or UI Automation are refused, though input synthesized by a program running as you is not told apart.
- **What it cannot do:** recall a request a provider already received. An interrupted request stays counted at its full reservation.

## When an outcome cannot be recorded

Failing to save a result never frees further requests. It blocks them:

- **Before sending:** the reservation is written through to disk first. If it cannot be written, or the shared lock cannot be taken, nothing is sent.
- **While the request runs:** its app holds a named Windows event for that reservation. Windows removes the event when the app closes, crashes or is ended. A held reservation is simply a running request, however long it takes, and other requests are reserved beside it as usual.
- **If the outcome cannot be written** (the lock is busy, or the file cannot be replaced): the app lets go of the event, and the reservation stays on disk. The app keeps the outcome in memory and tries again at its next use.
- **A reservation nobody holds** has no recorded outcome. Whichever app looks next counts it in full and lists it as unresolved, so both apps refuse until the owner chooses **Acknowledge and continue**. If the app that knows the outcome is still running and then saves a reliable cost, that cost replaces the reservation and the block clears by itself.

This is deliberately strict. Closing an app, or ending its process, while a request runs can ask for an acknowledgement at the next request, and so can a shutdown in the same moment. Acknowledging changes no amount, no counter and no Stop.

It has limits. The event is visible only within one Windows sign-in session, like the shared lock: a second session of the same user would see this session's running request as left behind, which refuses too much, never too little. A running copy of an app from before this change holds no event, so its running requests also look left behind; close both apps when updating. Writing through to disk relies on the drive honouring it. A power cut can still leave the file damaged, which refuses everything (`ledger_invalid`). And no local record can say what the provider will really bill.

## Prices

- **Source:** a built-in table of OpenAI, Anthropic and Gemini prices, retrieved 2026-12-06 from each provider's pricing page. Gemini rows are kept for the shared fixture; FloatingTools does not use Gemini (see SECURITY.md).
- **Unknown price: refused.** A model that is not in the table, a provider without listed prices (an OpenAI-compatible endpoint, local or remote, in AI Menu), or a prompt estimated above every listed tier is refused before anything is sent (`price_unknown`), with an explanation. A guessed ceiling is not a reliable maximum, so none is used.
- **Stale list: refused.** When the table is more than 180 days old, every request is refused (`price_stale`) until the app is updated. A request already running still settles.
- **A completed request above every tier:** its real prompt turned out larger than the estimate, so no listed price applies. It is recorded as *unpriced* (unknown). It counts the larger of two amounts: its reservation, or its reported tokens at **twice** the model's dearest listed price.
- **Caching:**
  - Neither app asks a provider to cache (no `cache_control`, no `prompt_cache_*` options).
  - OpenAI caches long prompts automatically, and on GPT-5.6 and later models a cache write costs 1.25× the input price without being reported separately. Every uncached input token on those models is therefore reserved and settled at 1.25× the input price, which over-counts when nothing was written.
  - Anthropic reports cache writes (`cache_creation_input_tokens`); they are charged at 2× the input price, the dearest (1-hour) write rate.
  - Cache reads are charged at the listed cached-input price.
- **Not modelled:** batch, flex or priority tiers, regional or promotional prices, taxes, and separately billed tools (web search, file search, code execution). Neither app requests any of them.

## Retention

- Request entries are kept for 35 days, or until there are 2,000 of them.
- Older entries are folded into daily totals, which are kept for 400 days.
- **Clear activity** removes entries but keeps the totals and the hourly request count, so clearing never resets a limit.

## Who can change it

| Change | Who |
|---|---|
| Limits, resume, clear activity, start a new record, acknowledge unresolved costs | Only the owner, in **Settings → AI spending & privacy** (FloatingTools) or **Settings → AI spending** (AI Menu, with mouse or keyboard input, not automation clicks). |
| Stop all AI requests (emergency stop) | Settings in either app, or AI Menu's tray menu. |

See [Emergency stop](#emergency-stop) for what it covers.

**No assistant tool, model output, IPC request or document can:**
- raise a limit;
- reset a counter;
- turn spending protection off.

Tests check that the assistant has no tool for it. Source tests also check that only the owner's Settings handler calls Resume or acknowledges unresolved costs, and that no production code writes a whole policy.

## Limits of this protection

The files are ordinary files in the owner's profile. A program running as the same Windows user can:
- edit or delete them;
- make requests with the owner's keys directly.

This protection guards against runaway loops, mistakes and accidental cost from these apps. It does not guard against malware running as the owner.

Some amounts are estimates that can be wrong. The image multipliers for models OpenAI's vision guide does not list are assumptions. An unresolved request is counted at a cautious amount that may differ from the bill. After a damaged or missing record is replaced, the amounts it held are lost to the limits for the rest of that day and month.

It is not a billing control.
 The provider's own spend limits (in each provider's billing console) are the only limits that also cover other programs, a lost answer the provider still billed, and price changes this version does not know about. Set them as well.

## How it is verified

- **Shared source and fixture:** both test suites pin the hash of `AiSpendingLedger.cs` and of `ai-spending-v1.json` (quotes, upper bounds, reservations and refusals).
- **Pricing:** unknown and stale prices are refused. Cache reads, cache writes and reasoning tokens are each charged at their own rate. An above-tier completion counts as unknown, at twice the dearest listed price. Hebrew text is estimated by its UTF-8 bytes.
- **Lifecycle:** settle, release, unknown, retry, continuation rounds, streaming cancellation, a crash (a reservation nobody holds), restart persistence, and daily and monthly rollover.
- **Clearing activity** keeps the totals and the hourly count. A cleared ledger still refuses past the limit.
- **Stop state:**
  - saving limits never changes it;
  - each Stop moves the generation;
  - a missing policy, a missing or damaged ledger, a deleted folder, or rules older than the record stay stopped until the owner recovers, and then until the owner's Resume (also across a restart and in a second ledger instance on the same folder);
  - the watcher raises a stop for a stop it missed, for unreadable rules and for a damaged ledger;
  - metadata calls are blocked while stopped or while the record needs recovery, before any key is read, and a model list or connection test waiting on a delayed fake provider is cancelled by the stop in both apps.
- **Unresolved costs:** a completion without token counts, or above every tier, blocks new requests in both apps until acknowledged, keeps its amount, and survives a restart.
- **Outcomes that cannot be recorded** (`AiSpendingUnrecordedOutcomeTests`, in both apps): with the shared lock really owned elsewhere, and with the record really not replaceable, a completion that cannot be saved blocks both apps, across a restart, until acknowledged. With two real processes and fake providers: a FloatingTools result that cannot be written blocks AI Menu, a FloatingTools process ended during a request blocks AI Menu and a restarted FloatingTools, and an AI Menu result that cannot be written blocks FloatingTools.
- **Images:** large images are scaled to fit 1,568 pixels in their own format; an image of unknown size is neither sent nor reserved; the per-model image estimates follow the formulas above.

- **Two processes** (explicit AI Menu tests, `CrossProcessEmergencyStopTests`, with FloatingTools' test assembly as the second process, an isolated folder and fake providers):
  - Stop pressed in AI Menu cancels a request running in FloatingTools, and the reverse;
  - new requests are refused in both apps until Resume, and then succeed;
  - the interrupted request stays counted as unknown at its full reservation;
  - both apps reserving at the same instant never pass the daily limit;
  - saving limits in FloatingTools while AI Menu presses Stop never undoes the Stop;
  - Stop then Resume in FloatingTools still stops the request running in AI Menu.
