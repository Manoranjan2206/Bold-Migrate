# ADR-008: On-Demand AI Restructure of Converted RDL, as Checked Edits to a Candidate

## Status
Accepted (Implemented under `src/BoldMigrate.Engine/Ai/AiRdlRestructurer.cs`, `RdlEditApplier.cs`, `AiRestructurePrompt.cs`, the `ai-restructure` endpoints in `MigrationController`, the Step 2 **AI Restructure** panel and the compare view's **AI Restructure** tab)

## Date
2026-12-04

## Context

Operators asked for two things. When a converted report comes out below 100%, AI should restructure its RDL. And the compare view should say how similar the source and Bold Reports renders are, and whether any data is missing.

The second request extends ADR-005's verdict. The first collides with three rules this repository already holds:

1. **AI runs on demand only (ADR-005, invariant 9).** Nothing may call a provider during a run. "Restructure every report below 100% automatically, as part of the conversion" would break this rule outright.
2. **Evidence is measured or absent (ADR-006, invariant 10).** A model saying it fixed a construct is a claim, not a measurement. Rewriting the fidelity ledger, or raising the conversion rate, on that claim would turn an opinion into evidence.
3. **The staged RDL is what gets published.** Anything that writes it must be reviewable and reversible, the way a designer save or a reference rebind is.

The Crystal worker already has an AI repair loop (`AiSession`, `RptToRdlAi`). It is Anthropic-only, it runs inside the net48 worker during conversion when `Conversion.AiEnabled` is set, and it does not exist for Word or PowerPoint. Its design constraints are not this feature's.

## Decision

### 1. An operator action, not a pipeline stage

The restructure starts from a button, in two places:

- **Step 2, AI Restructure panel.** *AI-restructure N report(s) below 100%* sends every eligible report, one at a time, in the background.
- **Compare view, AI Restructure tab.** One report at a time.

Eligible means a converted report (Crystal, Word or PowerPoint, per invariant 13) that has a staged RDL, a conversion rate measured below 100 or a finding the converter could not map exactly, and no accepted restructure. The bulk action counts against the same per-run AI limit as visual review (`Ai.Visual.MaxPerRun`). It stops at the first report that would fail for a reason every later report shares: no key, or the limit reached. The in-worker Crystal repair loop is unchanged.

### 2. The model returns edits, never a report

A rewritten RDL cannot be reviewed: nobody can tell which of its thousand lines the model meant to change, and a long one comes back cut off. So the schema (`rdl_restructure_plan`) asks for a list of edits, each aimed at one element by its `Name`:

- `setValue`: the text of one leaf element.
- `setStyle`: one whitelisted style property.
- `replaceElement`: the whole element, same type and same name.
- `setCode`: the report's custom code block.

Each edit names the finding it addresses. Anything RDL cannot express goes in `unresolved`, with a reason, instead of being approximated.

The schema goes through the same three dialect adapters as the verdict (`AiOutputSchema`), so every provider supports it.

### 3. Every edit is applied by a parser and checked

`RdlEditApplier` loads the RDL with DTDs prohibited and no resolver, the same as invariant 3 requires. It applies each edit to a copy, then checks the copy:

- the root is still a `Report`;
- `DataSources` and every `Query` are unchanged, byte for byte;
- no element name is duplicated that was not already;
- no expression refers to a field no dataset defines;
- no withheld or redacted marker was copied into the report.

An edit that fails a check is rolled back on its own and shown as skipped, with the reason. The next edit starts from the last good document. A replacement fragment is parsed with the report's namespace and `rd:` prefix supplied by the parser context, so the model never writes a namespace.

### 4. What leaves the machine

The model receives the converted RDL with every `ConnectString` replaced by a marker and then passed through `Redactor`. It also receives the findings the converter could not map, the datasets and their fields, and both renders when they exist. Mapped constructs are not sent. Nothing is sent for SSRS runs.

### 5. A candidate until accepted

The result is written to `ai-restructure/{reportId}.candidate.rdl` under the run's staging directory, with the plan beside it. Files are named by report id, never by anything from the report.

- **Accept** writes the candidate over the staged RDL. The first time, it keeps the converter's original as `{reportId}.original.rdl`. It then marks the report locally edited, as a designer save does.
- **Revert** puts the original back.

The fidelity ledger and the conversion rate are left as the converter measured them. After accepting, the operator checks the report in the viewer.

### 6. The compare view names what is missing

The verdict schema gains:

- `layoutSimilarity` and `contentSimilarity`;
- a data inventory: `sourceDataPoints`, `matchedDataPoints`, `dataComplete`, and `missingData[]` with kind, region, description and the source's text.

The prompt now gives the model an ordered procedure. Compare only the area both images show. Inventory the source's data. Count the items that read identically. List what is absent. Score layout and content separately.

The parser treats the specific claim as the one that counts. A named missing item, or fewer matches than items, makes `dataComplete` false whatever the model's boolean says, and it cancels `layoutOnly`. Verdicts recorded before the inventory existed keep these fields `null`, and the UI says so rather than reporting the data complete.

The same procedure is shown to the operator under the verdict, as the built-in instruction.

## Consequences

- An AI edit can never change what data a report reads or where from, and it can never reach the published report without an operator's accept. A provider failure, or a plan of bad edits, leaves the staged RDL exactly as the converter wrote it.
- Large reports (over 256 KB of RDL) are refused rather than truncated, because edits proposed against half a report are wrong edits. Those are edited in the designer.
- An accepted report is skipped by later bulk runs and refused for a second restructure until it is reverted. That way a second AI never edits on top of the first, and revert always returns to the converter's output.
- New event codes: `CONV-AI-RESTRUCTURE`, `CONV-AI-RESTRUCTURE-FAIL`, `CONV-AI-RESTRUCTURE-ACCEPT`, `CONV-AI-RESTRUCTURE-REVERT`. New error code: `AI-004` (a restructure was not applied).
- New nullable `AiVisualVerdicts` columns, each with a startup guard (invariant 7): `LayoutSimilarity`, `ContentSimilarity`, `SourceDataPoints`, `MatchedDataPoints`, `DataComplete`, `MissingDataJson`.

## 2026-12-10 Addendum: Unified AI Auto-Fix, Reversible Masking, Gated Query Repair & 3-Attempt Escalation

Following Phase 1 AI advancement approval, `AiRdlRestructurer`, `RdlEditApplier`, and `AiVisualValidator` were extended while preserving all credential, fidelity-ledger, and on-demand safety boundaries:

- **All Source Kinds Supported (Modify/Fix Only — No Scratch Report Creation):** On-demand repair now assists SSRS, Local RDL, Crystal, Word, and PowerPoint reports that have fidelity gaps, compatibility warnings, visual differences, runtime render errors, or an explicit operator/Designer Copilot prompt (`POST .../ai-fix` and `POST .../ai-auto-fix`). Clean reports with no findings/errors/prompt refuse without calling a provider. Creating brand-new reports from scratch stays out of scope.
- **Strict Reversible Privacy Masking (`AiMaskSession` / `RdlSkeletonExtractor`):** In addition to always stripping `<DataSources>`, `<ConnectString>`, DB hosts/databases, UNC/local paths, emails, IPs, and `<ImageData>`, `Ai.Privacy.StrictMasking` (default `true`) deterministically pseudonymizes dataset field names (`__FLD_##__`), parameters (`__PRM_##__`), SQL string literals (`__SQLSTR_##__`), and static text literals (`__LIT_##__`) across RDL, dataset schemas, findings, and render error logs, then remaps tokens back locally before `RdlEditApplier` runs. Reports exceeding 512 KB send a focused structural skeleton + targeted slices (`RdlSkeletonExtractor`).
- **New Safe XML Edits + Gated Read-Only Query Repair:** `RdlEditApplier` adds `setLayout`, `insertElement`, `removeElement`, and opt-in `setQuery`/`setFields` (`AllowQueryEdits = true`), enforcing read-only SQL checks (`DROP`/`DELETE`/`INSERT`/`UPDATE`/`ALTER` rejected) and missing-parameter inspection (`NeedsParameters`). `<DataSources>` and `<ConnectionProperties>` remain 100% immutable.
- **Verified 3-Attempt Self-Healing Loop & Auto-Apply Policy:** Candidate edits are verified by `BoldRdlVerificationGate` (`BoldReports.RDL.DOM` + local `ReportWriter`/Playwright execution, feeding errors back across up to `Ai.AutoFix.MaxAttempts = 3` attempts). When `Ai.AutoFix.AutoApplySafeFixes` is opted in, verified non-query fixes auto-apply (keeping `.original.rdl` for 1-click Revert), whereas any query/field modification **always** holds in `Ready` state for explicit operator approval.
- **1-Click Support Escalation Confirmation Banner:** Exhausting all 3 attempts writes `{reportId:N}.escalation.json` containing issue details, runtime errors, fidelity issues, all 3 Q&A attempts, and credential-redacted RDLs, surfaced via a 1-click confirmation banner (`POST .../ai-escalate` -> `smtp`, `mailclient`, or `download` `.zip`).
- **Zero-PII Single-Image Layout Audit & Lightweight Designer Copilot:** `POST .../ai-layout-audit` renders reports with synthetic sample data (`StagedSampleDataBuilder`) for layout-only visual audits, and the embedded `15.1.17` Designer modal includes a collapsible AI Copilot drawer.
