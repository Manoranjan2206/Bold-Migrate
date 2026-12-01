# AI-Assisted Crystal Reports → Bold Reports Migration — Analysis, Workflow and Effort

| | |
|---|---|
| Scope | `rpt-to-rdl` converter (Crystal `.rpt` → RDL 2016) |
| Baseline analysed | branch `development`, commit `13dadbd` |
| Input | "Improving Crystal Reports migration results using AI" proposal |
| Status | Analysis / planning only, no source changes |
| Harness task | T-011 |

---

## 1. Summary

The proposal fits the codebase. The converter already does the deterministic Crystal → RDL mapping, so the proposed AI layer, validation loop and batch tooling can be **added around it** rather than replacing it.

However, the current engine has **no seams** that the AI layer and the validation loop need:

* There is no intermediate model.
* There are no structured edit operations.
* There are no per-report diagnostics.
* There is no headless RDL renderer.
* The engine has no measured, report-level success metric.

Much of the work is foundation work (P0) before any AI is added.

The **50–60% figure is not measured anywhere in the repo.** The only measured number is formula string accuracy: **154/230 = 67%** (`test-suite/output/conversion_report.txt`). Several high-impact features are also **dropped silently**, and the report still counts as `SUCCESS`, so the current console success rate overstates real migration success.

**Effort, full programme:** about **64–93 person-weeks** (including the limitation work in §3.5). With 3 engineers that is roughly **6–8 calendar months**, including integration and contingency.

**Effort, recommended prototype first:** formula conversion, cross-tab conversion and PDF/data comparison. This is about **21–25 person-weeks**, roughly **3 months for 2 engineers**. It produces the benchmark numbers the proposal asks for before the larger investment is committed.

**If the development itself is done with AI coding agents** (§4.1), the full programme is about **36–54 person-weeks**, roughly **4.5–6.5 months with 2 engineers**, and the prototype is about **12–15 person-weeks**, roughly **6–8 weeks**. That is about a 40% saving; external dependencies and real-report verification limit the gain.

The requirement's three diagrams (pipeline, output comparison, success targets) are mapped to work packages in §3.3.

---

## 2. Current state (what the code does today)

### 2.1 Current flow

```mermaid
flowchart LR
    A[console Program.Main<br/>bitness → license → OTel] --> B[RDLConverter.Run<br/>interactive prompt, file or folder]
    B --> C[Engine.Convert rpt, rdl]
    C --> D[ReportDocument.Load<br/>+ RAS ReportClientDocument]
    D --> E[GenerateRdlBytes<br/>static builders]
    E --> E1[DataSources]
    E --> E2[Parameters]
    E --> E3[DataSets: SQL / SP / Joins / XML]
    E --> E4[Page + PageFooter]
    E --> E5[Body → Rectangles + one Tablix<br/>ReportItemBuilder switch]
    E5 --> F[Formula text → 85 regex passes<br/>ExpressionConverterHelper]
    E --> G[SerializeReportDefinition<br/>XmlSerializer]
    G --> H[.rdl file]
    E -.limitations.-> L[OTel JSON-lines log<br/>shared per process]
```

* **Mapping style:** Crystal objects map straight to `BoldReports.RDL.DOM` objects. There is no intermediate model ([CrystalReportToSSRSConverterEngine.cs:181](../src/CrystalReportToSSRSConverterEngine.cs#L181)).
* **Builders:** all builders are `internal static`. There are no interfaces or DI, and item dispatch is a hard-coded switch ([ReportItemBuilder.cs:78](../src/reports/sections/ReportItemBuilder.cs#L78)).
* **Engine side effects:** the engine writes to the console and calls `Environment.Exit`.
* **Shared static state:** includes `Chart.internalStyle` and the report name in the logger. This blocks parallel conversion.
* **Serialization:** there is a single serialization point, [CrystalReportToSSRSConverterEngine.cs:307-326](../src/CrystalReportToSSRSConverterEngine.cs#L307-L326). This is the natural place to hook validation and edits.
* **Limitations:** a catalogue of 50 entries, with about 46 call sites. Each entry logs only a key, a method and a report name. It does not log the object, the section or the source formula, and nothing is written per report.
* **AI / HTTP / rendering:** none in any converter in the repo.

### 2.2 Capability gap against the proposal

| Proposal area | Current status | Key gap (evidence) |
|---|---|---|
| Record selection formula | **None (silent drop)** | Zero references to `RecordSelectionFormula`/`GroupSelectionFormula` in `src/` |
| Formula translation | Partial (67% on 230 cases) | Uses regex rewriting with no parser. No support for variables (`NumberVar`, `Shared`), `WhilePrintingRecords`, multi-statement formulas, Basic syntax or scoped summaries. Chart formulas are emitted as raw Crystal text ([Chart.cs:295](../src/reports/sections/itemModel/Chart.cs#L295)). |
| Conditional formatting | Partial | Only Textbox properties are mapped. Sections, images, lines, boxes and field-format conditions are dropped. |
| Formula-based grouping | Partial | Group expressions are supported. Sort is always ascending. Top-N, date-interval grouping and group selection are missing. Summaries are unscoped, and running totals are on an unmerged branch. |
| Parameters | Partial | Defaults are emitted as ValidValues. Ranges are dropped. The dynamic-list dataset is never created. Number is mapped to Integer, so decimals are lost. |
| Cross-tabs → Matrix | **None (silent drop)** | `CrossTabObject` falls to `default: return null` ([ReportItemBuilder.cs:103](../src/reports/sections/ReportItemBuilder.cs#L103)) |
| Charts | Partial (broad) | Many types are mapped. Formula fields are passed through raw, and there is static style state. |
| Embedded images | Placeholder only | The output is always a 1×1 GIF. `ExtractImageData` exists but has no callers. |
| Subreports | Stub | Only a reference is emitted. The subreport's content, parameters and links are not converted. |
| Underlay / pagination | Logged / partial | Page breaks are lost inside the Tablix. The page header is not repeated, and first/last-page footer settings are hard-coded. |
| Feature diagnostics | None per report | Results go to the global log only. |
| RDL compile check | None | There is no XSD validation and no render. |
| Crystal-side render | Possible | `ReportDocument.ExportToStream` is available. [samples/ConvertRPTtoXML](../samples/ConvertRPTtoXML) is a template. |
| RDL-side render | **Not in rpt-to-rdl** | `BoldReports.WPF` is used for the DOM only. Headless export needs the Bold Reports Writer. `BoldReports.Web` 8.1.6 exists in `ppt-to-rdl/` but must be verified and licensed. |
| Same-data rendering | Blocked | The DB password is never emitted. Credentials must be injected on both sides. |
| Test assets | Weak for this goal | 230 formula string cases, about 152 pure unit tests, **3 `.rpt` files**, and no end-to-end tests |

---

## 3. Target workflow (modified flow)

### 3.1 Pipeline

```mermaid
flowchart TD
    IN[.rpt batch] --> X[1 Extract<br/>Crystal → Intermediate Report Model]
    X --> D[2 Feature inventory + diagnostics<br/>per-report JSON]
    D --> R[3 Deterministic rules<br/>IR → RDL plan]
    R --> Q{Unconverted items?}
    Q -- yes --> AI[4 AI remediation<br/>returns structured edit ops only]
    AI --> V1[Validate op arguments<br/>parse expressions, check fields/scopes]
    V1 -- invalid --> AI
    V1 -- valid --> R
    Q -- no --> G[5 Generate RDL DOM<br/>deterministic generator]
    G --> C[6 Compile check<br/>RDL 2016 XSD + load]
    C --> RC[7 Render both sides, sandboxed<br/>Crystal ExportToStream / Bold Writer<br/>same data, same parameters]
    RC --> CMP[8 Compare<br/>rows, groups, totals, pages, layout, styles]
    CMP -- pass --> OK[Approved / auto-pass]
    CMP -- fail and attempts < N --> DIAG[9 AI diagnosis<br/>discrepancy → targeted edit op]
    DIAG --> G
    CMP -- fail and attempts = N --> EX[Exception queue<br/>human review]
    OK --> LEARN[10 Promote proven AI fixes<br/>to deterministic rules + regression tests]
    EX --> LEARN
```

### 3.2 What changes in the existing flow

| Step | Today | After | Main files touched |
|---|---|---|---|
| Entry | Interactive prompt; the engine calls `Environment.Exit` | Non-interactive CLI or API. The engine returns a `ConversionResult` and has no console or exit calls. | `console/modules/RDLConverter.cs`, `src/CrystalReportToSSRSConverterEngine.cs` |
| Read | Builders read Crystal and write RDL in the same method | **Extract stage** produces the Intermediate Report Model (IR) | new `src/model/**`, all builders split |
| Map | Static builders map to the RDL DOM | Rule engine produces an RDL plan from the IR. Builders go behind interfaces (`IItemConverter`, `IFormulaTranslator`). | `src/reports/**` |
| Formula | 85 regex passes | Tokenizer/AST parser plus emitter. Unparsed cases go to the AI fallback, then validation. | `ExpressionConverterHelper.cs` → new `src/formula/**` |
| Gaps | Silent drop | Every item is recorded in the inventory with a status: `converted` / `partial` / `ai` / `dropped` | `ReportItemBuilder.cs`, `Limitation/**` |
| Edits | None | Typed edit operations on the DOM, used by both the rules and the AI | new `src/edits/**` |
| Output | `XmlSerializer` writes the file | Serialize, then XSD validation, then render, compare and repair (in a separate process) | new `validation/` tool |
| Logging | Global JSON-lines log | Per-report diagnostics JSON, AI audit log and cost log | `OpenTelemetry/**` |

### 3.3 How the requirement's three diagrams map to this plan

**Diagram 1: the proposed pipeline.** Six stages: Crystal `.rpt` → existing converter → AI Migration Engine → RDL Validator + Renderer → Comparison + AI Repair Loop → Migration Approval. A dashed loop runs from Comparison back to the AI engine.

| Diagram stage | What exists today | Work packages | Notes |
|---|---|---|---|
| Crystal Reports (.rpt), "original report and dependent resources" | `.rpt` loading works. Dependent resources are not handled: subreport content, embedded images and DB credentials. | WP5.3, WP4.2 | "Dependent resources" also means the database and parameter values needed to render it. |
| Existing Bold Reports Converter | Exists (about 14k LOC) | WP0.1–WP0.4, WP2.1, WP2.4–WP2.7 | It needs refactoring so it emits an IR and diagnostics, not only an `.rdl`. |
| **AI Migration Engine**: formulas, matrices, parameters, layouts | None | WP2.2, WP3.1–WP3.3 | In the diagram it sits *after* the converter. Here it works through the **edit operations** on the IR/DOM, not by rewriting the RDL XML (requirement §3C). The result looks the same but is safer. |
| RDL Validator + Report Renderer | None (no XSD, no headless renderer) | WP0.4, WP4.1–WP4.3 | WP4.1, the Bold Writer spike, is the highest technical risk. |
| **Comparison + AI Repair Loop** (data, totals, pages, formatting) | None | WP4.4–WP4.6 | The dashed loop is the bounded retry: at most N attempts, then escalation. |
| Migration Approval (auto pass or exception review) | Only SUCCESS/FAILED in the console | WP5.1, WP5.2 | Needs a confidence score and a review queue. |

**Diagram 2: the output comparison.** It shows a Crystal "Sales Summary" (USA $125,000, Europe $84,000, Total $209,000) beside the matching Bold Reports output.

* This is what the **data comparator (WP4.4)** produces for each group and grand total.
* **Implementation detail:** the comparison should not read numbers from the picture. Values are taken from structured exports: Crystal `ExportToStream(Xml/CSV)` and Bold Writer CSV/Excel. They are then matched on group key (Region) with a numeric tolerance. Image and PDF diffs (WP4.5) are a separate check for layout only.
* A "matched" result requires the same DB snapshot and the same parameter values on both sides (risk #4 in §7).
* **Diagnosis example:** if USA came out as $118,000, the diagnosis prompt would get the group key, both values, the record-count delta, and the selection formula and group expression involved. The AI then proposes one operation, for example `AddDatasetFilter` or `ConfigureGroupExpression`.

**Diagram 3: the success targets.** 90% converted without manual editing, 85% passing automated validation, 80% reduction in manual effort.

| Target | How it will be measured | Prerequisite |
|---|---|---|
| 90% converted without manual editing | Reports approved with zero human edits, divided by total reports in the benchmark | Exception queue logs every human edit (WP5.2) |
| 85% passing automated validation | Reports passing compile + data + pagination + layout checks on the first full loop, divided by total | WP4.4–WP4.6 |
| 80% reduction in manual effort | Hours per report with the AI pipeline compared with today's converter on the **same** corpus | **A time study of today's manual fixes in Phase 1.** Add it to WP1.1, about 0.5 person-weeks; today there is no baseline. |

> **Note on the targets:** "90% without manual editing" is higher than "85% passing automated validation". That is only consistent if about 5% of reports need no edits but cannot be auto-validated, for example because there is no test data or because of unsupported compare cases, and are approved by a reviewer instead. Agree the metric definitions before Phase 1 so the benchmark reports them in the same way.

### 3.4 Structured edit operations (proposed internal API)

The AI never writes RDL XML. It returns one operation and its arguments as JSON. Deterministic code checks the arguments, then applies the change:

| Operation | Arguments (validated) | Enforced by code |
|---|---|---|
| `AddDatasetFilter` | dataset, expression, operator, values | Field exists in the dataset, operator is valid, expression parses |
| `ConvertCrystalFormula` | formulaId, rdlExpression, scope | VB expression parses, fields and scopes resolve |
| `CreateMatrix` | rowGroups, columnGroups, measures, totals | Group and aggregate expressions are valid |
| `SetReportItemVisibility` | itemId, hiddenExpression | Item exists, expression returns a Boolean |
| `ConfigureGroupExpression` | groupId, expression, sort, topN | Scope name is unique |
| `ConfigureParameterDefault` | name, defaults, validValues, range | Type matches, the dataset exists |
| `UpdateReportItemLayout` | itemId, top, left, width, height | Item stays inside its parent, schema bounds respected |

### 3.5 Solving today's limitations: how AI gets details out of the `.rpt`

The team asked whether AI can resolve the limitations users currently fix by hand, and how AI can extract details from an RPT file.

**Short answer: AI cannot read an `.rpt` file directly.** The file is a proprietary binary (OLE compound storage), and no LLM can parse it reliably. AI only reasons over the evidence our extractors give it.

The work therefore has two parts:

1. **Extract more from the `.rpt`, deterministically.** This is the job of the Crystal APIs and the Crystal renderer.
2. **Use AI on that evidence** to decide what it means and how to express it in RDL.

#### 3.5.1 Four sources of evidence per report (the "report dossier")

| # | Source | What it gives | Used today? |
|---|---|---|---|
| 1 | **Crystal Engine object model** (`ReportDocument`) | Sections, objects, fields, formulas, groups, parameters, connection info | Yes (most builders) |
| 2 | **RAS object model** (`ReportClientDocument`: `ReportDefController`, `DataDefController`, `SubreportController`) | Fuller definition, including record/group selection (filters), cross-tab definitions (row/column groups, summaries), subreport definitions and links, connection property bags, conditional-format formulas on every object | **Partly**, through reflection for a few properties |
| 3 | **Crystal's own rendered output** (`ExportToStream` → PDF / page images) | What the report actually looks like: embedded images (taken from the PDF), exact text positions, colours, underlay/overlap results, chart appearance, page breaks | **No** (only a sample project exports XML) |
| 4 | **Crystal's data export** (`ExportToStream` → CSV/XML) | Values actually produced: row counts, group totals, formula results | **No** |

These four sources are written to one **per-report dossier (JSON + page images)**; this extends WP0.2. The AI receives the dossier for the item it is fixing, never the raw `.rpt`:

* **A multimodal model** compares the Crystal page images with the definition. It recovers layout, style and underlay intent that the API does not explain.
* **A text model** translates formulas and selection logic, and proposes RDL workarounds.
* **Every AI answer** is an edit operation (§3.4), checked by validation and then by the render comparison (§3.6).

#### 3.5.2 Four kinds of limitation, each handled differently

| Category | Meaning | Who fixes it | Expected result |
|---|---|---|---|
| **A. Extraction gap** | The information is in the `.rpt`, but the converter does not read it | **Deterministic extraction** (more RAS calls, PDF export). AI is not needed to *get* the data. | Mostly eliminated |
| **B. Translation gap** | The information is extracted, but the rule-based converter cannot translate it | **AI fallback** with validation and render comparison, then promoted to rules | Mostly eliminated |
| **C. RDL has no equivalent** | RDL 2016 cannot express the feature exactly | **AI proposes a workaround.** The render comparison checks how close it is, and a person approves. | Reduced to approve/reject, not rebuilding |
| **D. Not in the file at all** | The `.rpt` never stores it (passwords, external XML/data files) | **One-time user input** (connection mapping file), not per report | Becomes configuration |

#### 3.5.3 Every current limitation, classified

The keys come from `src/reports/Limitation/limitations.json`. Rows marked *(silent)* are dropped today without any limitation being logged.

| Limitation | Cat. | How it is solved | Manual work left |
|---|---|---|---|
| Record / group selection formula *(silent)* | A + B | Read `DataDefinition.RecordSelectionFormula`/`GroupSelectionFormula` (or the RAS `RecordFilter`). AI plans the dataset filter, SQL WHERE or group filter, which the generator emits. The record-count comparison checks it. | None if the counts match |
| Cross-tab / OLAP grid *(silent)* | A + B | Read the RAS cross-tab definition (row/column groups, summaries). Build the Matrix deterministically (WP2.7). AI covers unusual totals and formatting. | Exceptions only |
| Subreport content and links *(silent)* | A | `OpenSubreport` / RAS `SubreportController`. Convert each subreport as its own RDL and map the links to subreport parameters. | None |
| `EmbeddedPictureData` | A | Take the image bytes from the RAS picture object if exposed; otherwise extract the image from Crystal's PDF export and embed it. Match it to the object by position. | None |
| `PictureCropping` | A + C | Crop the extracted image bytes before embedding them | None |
| `ProviderSpecificConnection`, `XMLDataset`, `XMLXsdSchema`, `XMLLinkedTable` | A + D | Read the RAS connection property bag (provider, file path, schema). The user confirms the target data source once in a mapping file. | One-time config |
| `DatabasePassword` | D | Never stored in the `.rpt`. Use a credential mapping file or the Bold server's shared data source. | One-time config |
| `UnresolvedEmbeddedField`, `UnresolvedLineSpacing` | A + B | Read the RAS paragraph and font data. AI matches the unresolved reference against the dossier's list of fields and formulas. | Rare |
| `ComplexProceduralFormulas` | B | AI rewrites loops and variables as a declarative expression where possible. Otherwise it generates **RDL custom code (`<Code>` VB function)**, which RDL supports. The formula value is compared with the Crystal data export. | Review of generated code |
| `UnresolvedConditionFormula`, `DeferredConditionalFormatting` | B | Formula parser first; AI fallback for the rest. Rendered colours, visibility and fonts are compared against the Crystal PDF. | Exceptions only |
| `ConditionalFormattingSpecialFunction` | B | `DefaultAttribute` is replaced by the static value inside the expression. `GridRowColumnValue` maps to the Matrix cell scope (`Fields`/`InScope`) once cross-tabs are converted. | Rare |
| `ParameterRangeValues` | B | Split each range into `From`/`To` parameters and rewrite the filters to use them | None |
| `StoredProcedureParameterBinding` | B | AI matches procedure parameters to report parameters by name, type and usage. Execution checks the result. | Confirm the match |
| `HideDuplicatesScope`, `MultipleDatasetfieldLimitation` | B | AI proposes a scope (`Lookup()` or an extra dataset). The render comparison checks it. | Approve |
| `BooleanOutputFormat`, `NumericRoundingFormat`, `NumericCustomSeparatorSymbols`, `CustomAmPmDesignators`, `FixedCurrencySymbolPosition` | B / C | Use an expression instead of a format mask, e.g. `=Round(x,-2)`, `=IIf(x,"Yes","No")`, `Replace(Format(...))`, custom AM/PM text | None once rules are promoted |
| `RichTextFormatContent` | C | Convert the RTF to HTML and set the textbox `MarkupType=HTML` (supported by RDL). Check the rendered look. | Approve |
| `KeepTogetherSection`, `UnderlayFollowingSections`, `UnsupportedPaperSize`, `MaxNumberOfLines`, `SuppressEmbedFieldBlankLines` | B / C | Map paper size from `PrintOptions` (deterministic). Use `KeepTogether` on Tablix members. AI rebuilds the underlay layout from the Crystal page images (overlapping rectangles); page-image comparison checks it. | Approve layout |
| `EmbeddedTabStop`, `JustifiedTextAlignment`, `DecimalTextAlignment`, `CombinedUnderlineStrikethrough` | C | Workarounds: tabs become spacing runs or separate textboxes; decimal alignment becomes right alignment with a fixed decimal format. Justify and combined decoration are approximated and flagged. | Approve |
| Chart types with no RDL type: `GanttChart`, `HistogramChart`, `StackedLineChart`, `PercentageLineChart`, `MultiplePieOrDoughnut`, `HighLowOpenStockChart`, `StockedHighLowOpenCloseChart`, `NumericAxisBarChart`, `ThreeD*Chart`, `ForAllRecordsScatterSeries`, `GaugeConversion` | C | AI picks the nearest equivalent, e.g. Gantt → range bar, histogram → buckets computed in the dataset + column, multi-pie → a Tablix of pies, multi-field gauge → several gauges. Compared visually with the Crystal chart image. | Approve |
| `CrossDatasetLabelValue`, `UnsupportedHyperlinkType`, `UnsupportedConditionalFormatting`, `ConditionalFormattingNotExpressible`, `MapReportItem` | C | Workaround where one exists: a joined dataset for labels; drill-down links become `Drillthrough` to the converted subreport. Otherwise the item is flagged with an explanation and a suggested redesign. | Redesign by a person (small set) |

#### 3.5.4 What this means for manual effort

* **Categories A and D** do not need AI. They need wider extraction (RAS + Crystal export) and a one-time mapping file. This is the cheapest gain and is P0.
* **Category B** is where AI removes most manual work: formulas, conditional formatting, parameters and binding. Each fix is checked against Crystal's own output before it is accepted.
* **Category C** cannot be fully automatic, because RDL lacks the feature. AI turns "the user rebuilds it" into "the user approves a proposed workaround" with a side-by-side comparison.
* **Fixes are promoted to rules.** Each accepted AI fix (e.g. histogram → bucket query) becomes a deterministic rule with a regression test, so the next report needs no AI call.

**Additional effort for this section:** the extraction widening and the workaround library.

| Work package | Conventional | With AI agents |
|---|---|---|
| WP0.5 RAS extraction widening: selection, cross-tab, subreport, connection properties, picture data | 2–3 pw | 1–1.5 pw |
| WP0.6 Crystal render evidence: PDF/page images, image extraction, text-position layer | 1–1.5 pw | 0.5–1 pw |
| WP3.5 Category-C workaround library (charts, RTF→HTML, format expressions, custom code) | 2–3 pw | 1–1.5 pw |
| **Total** | **5–7.5 pw** | **2.5–4 pw** |

These are included in the totals in §4.

### 3.6 Validation matrix

| Check | Technique | Data needed |
|---|---|---|
| Compile | RDL 2016 XSD plus a writer load | None |
| Record selection | Compare row counts and key sets (CSV/XML export) | Same DB and parameters |
| Calculations | Compare detail values, group subtotals and grand totals | Same DB |
| Pagination | Compare page count and page header/footer text | Rendered PDF |
| Layout | Rasterise the PDF, diff the images, compare text positions | Rendered PDF |
| Conditional formatting | Compare text colour, visibility and font from the PDF text layer | Rendered PDF |
| Parameters | Run a test-case matrix of 2–5 value sets per report | Parameter generator |
| Exports | Compare PDF and Excel separately | Both renderers |

The repair loop is bounded: a maximum of N attempts (default 3) per discrepancy, after which the report is escalated with its diff.

---

## 4. Work breakdown and effort

**Estimating assumptions:**

* Unit is the person-week of one experienced .NET engineer who knows this codebase. Ranges are low–high.
* Corpus collection and customer data access take calendar time, which is **not** counted in these figures.

### Phase 0 — Foundation (P0, deterministic)

| ID | Work package | Effort |
|---|---|---|
| WP0.1 | **Engine readiness.** Non-interactive CLI. Remove `Environment.Exit` and console writes from the engine. Dispose `ReportDocument`. Replace statics with a `ConversionContext` so conversion can run in parallel. Return a per-report `ConversionResult`. | 2–3 |
| WP0.2 | **Feature extraction and diagnostics.** Per-report JSON listing each formula, selection formula, cross-tab, subreport, group, parameter, chart and image, with object id, section, raw text and status. Stop silent drops. `SUCCESS` only when no critical item is dropped. | 2–3 |
| WP0.3 | Merge pending work: running totals branch, `optimise-formula-conversion` commits, and the T-058 test-suite fixes (re-baselines the 67% formula score). | 1–2 |
| WP0.4 | RDL compile check: XSD validation of RDL 2016 as a pipeline step and a harness gate | 1–1.5 |
| | **Subtotal** | **6–9.5** |

### Phase 1 — Benchmark

| ID | Work package | Effort |
|---|---|---|
| WP1.1 | Corpus of 200–500 representative reports plus anonymised databases. Tag each report by category and complexity. | 1–2 (plus calendar time) |
| WP1.2 | Batch benchmark runner, scoring per feature category, and a baseline report. This replaces the unmeasured "50–60%" with a real number. | 1.5–2 |
| | **Subtotal** | **2.5–4** |

### Phase 2 — Intermediate model and deterministic gap closure (P0/P1)

| ID | Work package | Effort |
|---|---|---|
| WP2.1 | **Intermediate Report Model.** Extract stage plus IR → RDL mapping. Build it incrementally: data, parameters, groups, formulas, selection and cross-tab first; layout stays direct at first. | 4–6 |
| WP2.2 | **Edit-operation API** (§3.3) with JSON schemas and argument validators | 2–3 |
| WP2.3 | **Formula parser.** Crystal tokenizer and AST, Basic-syntax detection, variables, `WhilePrintingRecords`, scoped summaries, `ToText` formats, `Date(y,m,d)`. Emits VB expressions. | 5–7 |
| WP2.4 | **Selection and grouping.** Record selection becomes a dataset filter or SQL WHERE, with parameter references. Group selection becomes a group filter. Add Top-N, sort direction and date-interval grouping. | 3–4 |
| WP2.5 | Conditional formatting for sections, images, lines, boxes and field-format conditions | 1.5–2 |
| WP2.6 | Parameters: real defaults, ranges, creation of the dynamic-list dataset, decimal type, cascading | 1.5–2 |
| WP2.7 | **Cross-tab → Matrix.** Deterministic structure: row/column groups, measures, totals. | 3–4 |
| | **Subtotal** | **20–28** |

### Phase 2b — AI layer (P0 fallback, P1 translation)

| ID | Work package | Effort |
|---|---|---|
| WP3.1 | **AI gateway.** Provider-agnostic interface with an on/off switch and endpoint/model config. Supports an approved or on-premises provider. Sends formula text and schema metadata only, never row data. Includes response caching, audit log and cost tracking. | 2–3 |
| WP3.2 | AI formula fallback. Prompt library with few-shot examples from the test suite. The output must pass the parser plus field and scope checks. | 2–3 |
| WP3.3 | AI plans for selection, conditional formatting, cross-tab and grouping, all through structured operations | 2–3 |
| WP3.4 | Rule-promotion pipeline. Accepted AI fixes become candidate deterministic rules plus regression cases. | 1–1.5 |
| | **Subtotal** | **7–10.5** |

### Phase 3 — Render, compare and repair (P0 compile, P1 compare)

| ID | Work package | Effort |
|---|---|---|
| WP4.1 | **Spike:** headless RDL export with the Bold Reports Writer (version, licensing, net48 compatibility) | 1 |
| WP4.2 | Crystal-side renderer: `ExportToStream` to PDF, CSV and XML, with `SetDatabaseLogon` and parameter injection, x86/x64 | 1.5–2 |
| WP4.3 | RDL-side renderer: export to PDF, Excel and CSV with credential and parameter injection, in a sandboxed process with least-privilege DB access | 2–3 |
| WP4.4 | Data comparator: rows, keys, subtotals and totals, plus the parameter test-case matrix | 2–3 |
| WP4.5 | Layout and pagination comparator: PDF rasterisation and image diff, text positions, page counts, header/footer, styles | 3–4 |
| WP4.6 | Repair-loop orchestrator: discrepancy → diagnosis → operation → re-render, bounded attempts, escalation | 2–3 |
| | **Subtotal** | **11.5–16** |

### Phase 4 — Batch migration and remaining P2

| ID | Work package | Effort |
|---|---|---|
| WP5.1 | Batch runner: parallel processes, retry and resume, confidence score per report | 2–3 |
| WP5.2 | Dashboard and HTML report, exception review queue, approvals, audit trail | 2–3 |
| WP5.3 | P2 conversions: subreport content plus links, image extraction, page-header repeat and group page breaks, underlay/overlap layout repair | 5–7 |
| | **Subtotal** | **9–13** |

### Cross-cutting

| ID | Work package | Effort |
|---|---|---|
| WPX | Harness gates (xunit run, XSD, an outer-lane render-compare gate), regression suite, documentation, OpenSpec changes | 3–4 |

### Totals

| Scope | Person-weeks | Calendar time |
|---|---|---|
| Full programme (all phases) | **64–93** (incl. WP0.5, WP0.6, WP3.5) | about 6–8 months with 3 engineers |
| Recommended prototype (§5) | **21–25** | about 3 months with 2 engineers |

### 4.1 Delivery time when the development is done with AI coding agents

The estimates above assume conventional hand-written development. This repo already uses AI agents for development: the `crystal-rdl-engineer` agent writes the code, and the `.agent/` harness gates check the evidence. With that approach, an engineer specifies each work package, reviews the output and runs the real `.rpt` checks, while the agent writes the code and tests.

Two things limit how much AI speeds this up:

* **Large gain:** well-specified code such as parsers, mappers, refactors, unit tests, comparators, dashboards and docs.
* **Small gain:** anything that waits on the outside world. That covers Crystal and Bold runtime behaviour on Windows (x86/x64), licensing, corpus and database collection, AI prompt tuning against real reports, reviews and decisions.

| Phase | Conventional (pw) | With AI agents (pw) | Saving | Why |
|---|---|---|---|---|
| 0 Foundation | 6–9.5 | 3–5 | about 50% | Mechanical refactor plus diagnostics, which agents do well. Golden-RDL snapshots protect against regressions. |
| 1 Benchmark | 2.5–4 (+0.5 time study) | 2–3 | about 25% | Corpus, databases and the time study are human work. Only the runner is accelerated. |
| 2 IR + deterministic gaps | 20–28 | 10–15 | about 45–50% | The parser, mappers and Matrix builder suit agents. Checking against real `.rpt` behaviour is still manual. |
| 2b AI layer | 7–10.5 | 4–6.5 | about 40% | Gateway code is fast to write. Prompt and eval tuning on the corpus is iterative and needs human judgment. |
| 3 Render / compare / repair | 11.5–16 | 7–10 | about 35–40% | Comparators are fast. Renderer integration, licensing and runtime quirks are not. |
| 4 Batch + P2 | 9–13 | 5–7.5 | about 45% | The dashboard and queue suit agents. Subreport and layout fidelity needs visual review. |
| Cross-cutting | 3–4 | 2–3 | about 30% | Gates and docs are fast to write. Reviews and approvals are not. |
| Limitation work (§3.5: WP0.5, WP0.6, WP3.5) | 5–7.5 | 2.5–4 | about 50% | RAS extraction and workaround rules are well specified. Checking against Crystal output is the slow part. |
| **Full programme** | **64–93** | **36–54** | **about 40%** | About **4.5–6.5 months with 2 engineers + agents**, versus 6–8 months with 3 engineers |
| **Prototype (§5)** | **21–25** | **12–15** | **about 40%** | About **6–8 weeks with 2 engineers + agents**, versus about 3 months |

**Caveats:**

* These are planning estimates, not measurements. Re-estimate after the first two work packages (WP0.1 and WP0.2) by comparing actual time with the estimate.
* The saving only holds if each work package is a harness task with acceptance criteria and passing gates. AI-written code without that evidence moves the effort into later debugging.
* The AI **inside the product** (WP3.x) also has a running cost per report, separate from development time. Track it with the cost log in WP3.1.

---

## 5. Recommended sequence (prototype first)

The proposal recommends prototyping three capabilities together. Mapped to the work packages above:

| Order | Work | Packages | Effort |
|---|---|---|---|
| 1 | Engine readiness (minimal) plus diagnostics and the compile check | WP0.1 (part), WP0.2, WP0.4 | 4.5–5 |
| 2 | Small benchmark: about 50 reports with databases, and a baseline score | WP1.2 (light) | 1.5 |
| 3 | **Render spike, then render both sides, then the data comparator** | WP4.1–WP4.4 | 6.5–9 |
| 4 | **Formula: AI fallback plus validator** on top of the existing converter. The full parser comes later. | WP3.1 (minimal), WP3.2 | 3.5–4.5 |
| 5 | **Cross-tab → Matrix** | WP2.7 | 3–4 |
| 6 | Minimal repair loop and the benchmark re-run | WP4.6 (light) | 1.5 |
| | **Prototype total** | | **about 21–25** |

**Decision gate after the prototype:** if the benchmark shows a meaningful rise in the "reports passing validation without manual edits" metric, continue with Phases 2–4. If it does not, put the investment into deterministic rules only, such as WP2.3–WP2.6.

### 5.1 Process followed for every work package

Every work package (WP) goes through the same steps. The repo's `.agent/` harness enforces them: a task cannot close without passing gate evidence at the current commit.

| # | Step | Who does it | Output | Typical time |
|---|---|---|---|---|
| 1 | **Requirement → task** | Engineer, with the `requirements-analyst` agent | `task.py add`, plus testable acceptance criteria | 0.5 day |
| 2 | **Spec** | `spec-writer` agent drafts, **engineer approves** | OpenSpec change (`proposal.md`, `design.md`, `tasks.md`) | 0.5–1 day |
| 3 | **Plan** | `task-planner` agent | Subtasks the size of one commit, each naming the test that proves it | 0.5 day |
| 4 | **Build** | `crystal-rdl-engineer` (converter code), `implementer` (new tools: renderer, comparator, dashboard), `test-engineer` (tests, golden RDL) | Code plus tests | Most of the WP estimate |
| 5 | **Inner gates** (automatic) | Harness | Engine build, analyzers, secrets check, characterization tests | Minutes |
| 6 | **Outer gates** (automatic, Windows + Crystal runtime) | Harness | Formula test suite, RDL XSD check, render-and-compare on sample reports (gate added in WP0.4/WP4.x) | Minutes to 1 hour |
| 7 | **Real-report check** | **Engineer** | Converted sample `.rpt` files opened and checked in the Bold designer/viewer | 0.5–1 day |
| 8 | **Review** | `code-reviewer` agent (+ `security-auditor` for the AI gateway and data handling), then **engineer sign-off** | Findings fixed, gates re-run | 0.5–1 day |
| 9 | **Done** | `task.py done` (refused without evidence), then PR / merge | Merged change | — |
| 10 | **Learn** | Engineer and agent | `progress.md` notes; proven AI fixes become deterministic rules plus regression tests | 0.5 day |

The engineer **must** sign off at three points: spec approval (step 2), the real-report check (step 7) and review/merge (step 8). Everything else can be run by agents.

### 5.2 Timeline: prototype (2 engineers with AI agents, about 8 weeks)

| Week | Engineer 1 (converter track) | Engineer 2 (validation track) | Milestone |
|---|---|---|---|
| 1 | WP0.1 engine readiness (CLI, no `Exit`, context object) | **WP4.1 Bold Writer spike**: can RDL be exported headless? | Go/no-go on the renderer |
| 2 | WP0.2 per-report diagnostics JSON; WP0.4 XSD check | WP4.2 Crystal-side export (PDF/CSV/XML + DB logon) | Silent drops visible |
| 3 | WP1.2 benchmark runner on about 50 reports, **baseline score** | WP4.3 RDL-side export (credentials, parameters, sandbox) | Real baseline replaces the "50–60%" |
| 4–5 | WP2.7 **cross-tab → Matrix** | WP4.4 **data comparator** (rows, group totals, grand totals) | Sales-Summary-style comparison works (diagram 2) |
| 6–7 | WP3.1 AI gateway (minimal) + WP3.2 **AI formula fallback + validator** | WP4.6 minimal repair loop (max 3 attempts, then escalate) | End-to-end loop (diagram 1) |
| 8 | Benchmark re-run on the same reports | Results report against the targets (diagram 3) | **Decision gate**: continue to the full programme or not |

### 5.3 Timeline: full programme after the decision gate (about 4.5–6.5 months total, 2 engineers with AI agents)

| Month | Converter track | Validation / AI / product track |
|---|---|---|
| 1–2 | The prototype (§5.2) | The prototype (§5.2) |
| 3 | WP2.1 intermediate model; WP2.2 edit-operation API | WP1.1 full corpus (200–500 reports) + manual-effort time study; WP4.5 layout/pagination comparator |
| 4 | WP2.3 formula parser (replaces the regex chain) | WP3.3 AI for selection, conditional formatting and grouping; WP4.6 full repair loop |
| 5 | WP2.4 selection/grouping; WP2.5 conditional formatting; WP2.6 parameters | WP5.1 batch runner + confidence score; WP3.4 rule promotion |
| 6 | WP5.3 subreports, images, pagination/underlay | WP5.2 dashboard + exception review; final benchmark against the 90/85/80 targets |

Render comparison is placed early on purpose. Without it, no automation percentage, AI or otherwise, can be measured, and it also catches the existing silent drops.

---

## 6. Success metrics (measured per benchmark run)

| Metric | Source | Illustrative target |
|---|---|---|
| Reports that pass validation with no manual edit | Compare stage | 85–90% for supported classes |
| Critical data discrepancies in approved reports | Data comparator | 0 unexplained |
| Formula translation accuracy | Test suite plus corpus | Baseline 67% → ≥ 95% |
| Items dropped silently | Diagnostics | 0 |
| Manual effort per report | Exception queue time | −80% |
| AI calls per report, cost and latency | Audit and cost log | Falls over time through rule promotion |

---

## 7. Risks and open decisions

| # | Risk or decision | Impact | Mitigation or owner |
|---|---|---|---|
| 1 | **AI provider and data policy.** Customer report metadata must not go to unapproved services. | Blocks WP3.x | Product/Legal choose an approved provider or on-premises model. Send formula text and schema only, never data. |
| 2 | **Headless RDL renderer.** No Bold Writer in rpt-to-rdl today; licensing and net48 compatibility are unknown. | Blocks all comparison | WP4.1 spike first. Fallback: an out-of-process net462 renderer based on `ppt-to-rdl/BoldReports.Web`. |
| 3 | **Benchmark corpus and databases.** The repo has only 3 `.rpt` files. | Without them, no metric exists | Product/Support source anonymised customer-like reports. |
| 4 | **Same-data rendering.** The DB password is never emitted, and credentials are needed on both sides. | Comparison accuracy | A test harness injects credentials with a least-privilege, read-only DB login. |
| 5 | Crystal runtime is Windows-only, bitness-specific and single-threaded through statics | Batch throughput | WP0.1 context refactor plus a process-per-report pool |
| 6 | IR refactor touches every builder (about 14k LOC) | Regression risk | Incremental migration, golden RDL snapshots per sample before the refactor |
| 7 | Render and AI cycle cost on large libraries | Operating cost | Caching, bounded retries, rule promotion |
| 8 | Docs disagree with the code (e.g. page header `RepeatOnNewPage`) | Wrong assumptions | Correct `RPT-Sections-to-RDL-Mapping.md` during WP0.2 |

---

## 8. Next steps

1. Confirm decisions 1–3 in §7: AI provider policy, the Bold Writer/licence, and corpus ownership.
2. Open OpenSpec changes for WP0.1/WP0.2 (engine readiness and diagnostics) and for WP4.1 (renderer spike).
3. Finish T-058 so the formula baseline is trustworthy before any AI comparison.
4. Start the §5 prototype, and track it as harness tasks with gate evidence.
