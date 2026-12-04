# ADR-005: On-Demand AI Visual Review, Bring-Your-Own-Key Providers, and an Honest Deterministic Score Beside It

## Status
Accepted (Implemented under `src/BoldMigrate.Engine/Ai/`, `src/BoldMigrate.Engine/Validation/InkImageComparer.cs`, and the Step 4 compare view)

## Date
2026-12-03

## Context

A migration is judged by one question: *is this report still the same report?* Until now the product answered it badly.

1. **The visible comparison was a lie by construction.** The compare view captured a source PNG and a migrated PNG and ran a client-side RGB pixel diff over them with no alignment (`wwwroot/js/modals.js`). The Bold Reports image is a snapshot of a scrolling web viewer, not a paginated page, so a four-pixel offset, a different margin, a different page break or different font rasterisation lit up the whole canvas red — while a genuinely wrong total, one digit different, barely registered. The feature that was supposed to build confidence destroyed it.
2. **The honest number did not exist.** `ValidationResult.VisualSimilarity` was hard-coded `null`, and `Validation.VisualSimilarityThreshold` / `Validation.PixelTolerance` were configurable settings that nothing read. Meanwhile `BoldMigrate.Crystal.Engine/Modules/Compare/ImageComparer.cs` was a good ink-F1 comparer with radius dilation and strip alignment — but net48/GDI+ only, reachable from the Crystal worker and nowhere else.
3. **The existing AI path could not be reused.** `AiSession` is welded to `JobResult`/`Ledger`/`DesignModel` inside the `net48` worker, the worker is spawned per conversion job and is long gone by the time an operator opens the compare view, its key arrives only as a child-process environment variable, and `RptToRdlAi` is bound to `PackageReference Anthropic`. Its `assess` task is batch-level and returns the wrong shape entirely.
4. **One key is not a strategy.** Operators arrive with whatever account their organisation already pays for. Shipping Anthropic only would have left most of them unable to use the feature at all.

One discovery shaped the design more than any other: **SSRS and Crystal already converge on one pair of PNG paths in `net10`.** `RenderValidationEngine.TryCopyCrystalPreviewSnapshotsAsync` copies `CrystalPreviewPng`/`CrystalDesignPng` → `{reportId}-source.png` and `BoldPreviewPng`/`BoldDesignerPng` → `{reportId}.png` into the same `screenshots/` directory the SSRS path uses. The judge therefore needs **no Crystal-specific code at all** — only a different image label and a different context block.

## Decision

### 1. Make the deterministic score real first

`InkImageComparer` ports the net48 ink-F1 comparer to `net10` on **SkiaSharp** — already a transitive dependency of `BoldReports.Net.Core 15.1.17`, so MIT-licensed, cross-platform, and already in the container. (`System.Drawing.Common` is Windows-only on .NET 8+ and would have broken the Linux target; `SixLabors.ImageSharp` would have introduced a commercial-licence question.) Only ink extraction and diff writing were GDI+-bound; `Score`, `Dilate`, `Strips`, `Profile`, `AlignStrips`, `AlignSequence` and `Move` are pure `bool[]` arithmetic and copied verbatim.

`VisualSimilarityScorer` resolves the two PNG paths, maps `Validation.PixelTolerance` onto the dilation radius, writes an aligned diff PNG beside the snapshots, and returns `null` on any failure. `RenderValidationEngine` now sets `ValidationResult.VisualSimilarity` and `LayoutShifts` from it, and the naive `PixelComparer` is deleted.

**This ships on its own, with no keys and no network** — and it is what makes an AI verdict worth anything, because the model is handed the aligned diff and the operator gets a real number next to the opinion.

### 2. A `net10` AI client over REST, not four vendor SDKs

`src/BoldMigrate.Engine/Ai/` holds one `IAiVisionProvider` abstraction and four implementations over `HttpClient`: Anthropic (`/v1/messages`, **forced tool use** — the most reliable structured output of the four), OpenAI and Azure OpenAI (`response_format: json_schema` with `strict: true`, sharing `OpenAiCompatibleVisionProvider`), and Gemini (`generationConfig.response_schema`, key in the **`x-goog-api-key` header, never `?key=`**, because a query-string key puts a secret in a URL and therefore in every log along the way).

One canonical verdict schema in `AiVerdictSchema.cs` has three adapters, because the three dialects genuinely differ: OpenAI strict mode demands `additionalProperties: false` and *every* property in `required` at every level, while Gemini's schema subset forbids `additionalProperties` and takes uppercase type names. `AiJsonExtractor` strips code fences and scans for the first balanced object, because every provider wraps its answer occasionally. `AiVerdictParser` normalises unknown enum values rather than throwing.

Model ids live in `AiModels.cs` so churn is a one-line edit. Anthropic defaults to `claude-sonnet-5-5`: judging two images is far cheaper work than the Crystal *repair* loop, so it deliberately does not inherit that path's `claude-opus-5-5`. Azure has no default, because the deployment name is whatever the operator called it. **Test key** validates the key *and* that the named model accepts images, so a wrong id fails loudly at configuration time rather than silently at review time.

### 3. The prompt names the problem it exists to solve

The system prompt states outright that the Bold Reports image is a scrolling-viewer snapshot, that a uniform offset, a different margin, a different page break, different font rasterisation or a different amount of visible content are **not** regressions, and that these must be classified `layout-shift` / `rendering-artifact` at low severity. What counts is: elements present on one side and absent on the other, text or numbers that read differently, totals that disagree, lost formatting, broken images, error banners. Never report a difference you cannot point at.

Attachments mirror the proven order in `AiSession.Images` — source render, migrated render, ink diff — each preceded by its own text label, then one context block carrying the deterministic numbers, the render status, up to fifteen `FidelityFinding` rows whose `Status != Mapped` (so a documented, intentional approximation is not re-reported as a regression) and the `DataDiffEngine` verdict when one exists.

Two fields in the returned verdict earn their place. **`layoutOnly`** is the single boolean the UI leads with — the direct answer to "is this pixel diff lying to me?". **`Unusable`** is the escape hatch for a blank, cropped or error-banner render; without it a model invents differences rather than admitting it cannot see.

### 4. On demand only

Nothing calls a provider during a run. The operator opens a report's compare view and asks. Cost is zero until somebody wants an answer, there is no per-run budget to tune, and **a failed AI call can never turn a `Passed` report into `Failed`** — asserted in a test. `Ai.Visual.MaxPerRun` remains as a runaway guard on on-demand calls.

### 5. Keys, storage and egress

Provider keys go to `ICredentialStore` as `AiProviderCredentialSet`, added to `PersistedVaultDto` as a new nullable property so existing vaults still deserialize, and cleared in `ClearAll` and `Dispose`. They never reach SQLite, `settings.json` or a log. `CrystalCredentialSet.AnthropicApiKey` is left untouched — the net48 worker depends on it — and the Anthropic provider falls back through `AiProviderCredentials["anthropic"]` → `CrystalCredentials.AnthropicApiKey` → `ANTHROPIC_API_KEY`, so an operator who already pasted a key for Crystal repair gets visual review for free.

A key the machine already holds is used rather than asked for again. `LocalClaudeKeyLocator` extends that Anthropic fallback chain with the `ANTHROPIC_API_KEY` environment variable, `env.ANTHROPIC_API_KEY` in the operator's **own** `~/.claude/settings.json`, and the `apiKeyHelper` command those settings may name — whose documented job is to print an API key on stdout. A project-level `.claude/settings.json` is deliberately not read: a file inside a repository being migrated is not the operator's configuration, and `apiKeyHelper` runs a command. Two settings govern it, `Ai.AllowLocalClaudeKey` and `Ai.AllowLocalClaudeHelper`, the second separate because it executes rather than reads. The scan is cached for five minutes, the key is used in process and never returned by an endpoint, and `GET ai/providers` reports only where it came from.

**What is deliberately not read is the sign-in.** Claude Code and the Claude desktop app store an OAuth token in `~/.claude/.credentials.json`. That token authenticates a Claude.ai subscription, not the Anthropic API — api.anthropic.com will not accept it, and using it as an API key would be a misuse of the sign-in. The locator only notes whether the file exists, so the UI can tell an operator *why* nothing was picked up instead of silently finding nothing. A test asserts that a credentials file present and readable still yields no key.

The Anthropic, OpenAI and Gemini hosts are compile-time constants, so there is no SSRF surface. The Azure endpoint is the only operator-supplied host and passes `OutboundUrlGuard.Check` at save time **and** again before every call, https required. `Redactor` gained `apiKey` in its JSON alternation, a generic `\bsk-[A-Za-z0-9\-_]{16,}\b` and `\bAIza[0-9A-Za-z\-_]{30,}\b`.

### 6. A table, not columns

Verdicts live in a new `AiVisualVerdicts` table rather than on `ValidationResult`, because `ValidationResults` is append-only and read newest-first, judging happens on demand and repeatedly, a verdict has a child collection, and a Crystal run can want a verdict with no validation row at all. Created by `CREATE TABLE IF NOT EXISTS` in the existing startup block in `Program.cs`, beside `FidelityFindings` and `ConversionArtifacts`; no `ALTER TABLE` was needed anywhere, since `VisualSimilarity` and `LayoutShifts` are original `ValidationResult` columns. Verdicts are deleted by the clear-validation path that already wipes `screenshots/`.

New codes, never repurposed: `VALD-AI-START`, `VALD-AI-VERDICT`, `VALD-AI-FAIL`; `AI-001` (no key configured), `AI-002` (provider rejected the request), `AI-003` (unreachable or timed out). The request body, the images and the key are never logged.

## Alternatives Considered

1. **Extending the existing net48 `AiSession`.** Wrong lifetime (per conversion job), wrong shape (batch-level `assess`), wrong dependency (hard-bound to one vendor SDK), and its key reaches it only as a child-process environment variable. Multi-provider would have meant rewriting its client anyway. The Crystal repair path is left exactly as it is.
2. **Four vendor SDKs.** Four dependency trees, four release cadences and four auth models, to send two images and read one JSON object back. The REST surface each provider exposes is small and stable; the SDKs are not.
3. **Judging every report automatically during a run.** The operator pays per report for an answer to a question they have not asked. The groundwork is in the design — judge only reports below `Validation.VisualSimilarityThreshold`, concurrency 2, capped by `Ai.Visual.MaxPerRun` — but it is deliberately not built.
4. **Keeping the pixel diff as the headline.** It stays, relabelled "Pixel Diff (raw)" with a caption saying it does not align the two images, because an unaligned diff is still useful for spotting *where* something moved. It is no longer presented as a verdict.

## Consequences

- **A number and an opinion, each honest about what it is.** The ink score is deterministic, offline and free; the verdict is on demand, costs money and says what it is uncertain about. The compare view shows both.
- **The compare view becomes the place a report is proved.** *Prove this report* (generate the Crystal evidence set) and *Ask AI* now sit beside the existing swipe, side-by-side, pixel-diff, data-diff, Crystal-design, Crystal-preview, fidelity and evidence tabs.
- **The feature is inert without a key.** With none configured, the AI tab shows one link to Settings → AI Review, and validation behaves exactly as it did before.
- **Model ids will rot.** They are free-text fields with shipped defaults, in one file, validated by **Test key** — the cost of churn is an edit, not a release.
