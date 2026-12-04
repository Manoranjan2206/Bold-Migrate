# ADR-006: Crystal Evidence Tiers, Prove-on-Demand, and Why the One-Report-Per-Worker Rule Has *Not* Been Amended

## Status
Accepted for the evidence tiers and the speed work (implemented). **Deferred, deliberately, for the worker-lifetime change** — ADR-004's one-report-per-process rule stands unchanged.

## Date
2026-12-03

## Context

Crystal conversion was too slow for an estate of any size, and the reason was not the conversion. Before any mapping happened, a single report paid for a `net48` worker start (CLR, JIT of a 59k-line engine, Crystal GAC load, `crpe32` init, licence check), one or two `CrystalPreview.exe` launches, **two to roughly forty** `BoldRender.exe` launches (each a cold WPF plus Syncfusion start), a `BoldDesignerHost.exe`, a headless browser, about 4.5 seconds of fixed sleeps, and up to four extraction self-relaunches. Roughly **40–90 seconds per report of pure process overhead**.

Investigating it turned up three things that changed the shape of the fix.

**A correctness bug, live at the shipped default.** `PreviewData.cs` loaded CSV sample data into a *single hard-coded LocalDB database shared by every concurrent report* (`RptToRdlPreview`, hard-coded a second time in `BoldRender/Program.cs`). At `MaxParallel = 2`, report B's `SET SINGLE_USER WITH ROLLBACK IMMEDIATE` evicted report A mid-render — and the resulting error was then excused as "the report's data is not available here", so it never failed loudly. It quietly degraded the evidence instead.

**The likely cause of the complaint.** `HostedDesigner` keyed the browser profile on a random debug port and deleted it in `finally`, so sixteen CDN assets — including the multi-megabyte designer bundle — were re-downloaded for every report. Worse, the designer and viewer loops each retried three times with a full navigate when those scripts failed, against a 90-second designer wait and a hard-coded 180-second viewer wait: on a proxied or firewalled network that is **up to 270 seconds for the designer and 540 for the viewer, per report**, spent discovering the same blocked host over and over.

**The expression bisector's launch storm.** The happy path is two `BoldRender.exe` launches. With `ExpressionLoops = 5` and around a hundred candidates, `ExpressionValidator` cost roughly **57 cold WPF starts on a single report** — three to seven minutes of pure startup, invisible inside "phase 5". And `BoldRender` called `RegisterLicense` per launch, which is a network round-trip per render whenever the licence is validated online.

## Decision

### 1. Evidence tiers: convert fast, prove on demand

`Conversion.Evidence` takes `full` | `essential` | `none`. `essential` keeps the phases that produce the mapping and expression verdicts plus the **in-process, near-free** design comparison, and drops `CrystalPreview.exe`, the designer host, the browser and the preview diff — roughly 40–60% of the wall clock. The operator then proves what they care about afterwards: `ConvertCrystalRunAsync` already took `reportIds`, so pass B is the existing convert endpoint with `{reportIds, evidence: "full"}`.

**A dropped measurement is recorded as absent, never as a zero.** `DesignImageScore = -1` means "not measured"; a tier that does not run a comparison must not be able to report a passing — or failing — number for it.

**The default proving selection is a measurement, not an assertion.** It covers every report with `FidelityUnmapped > 0`, `FidelityNoEquivalent > 0`, `ExpressionRate < 100` or `DesignRate < 100`, **plus a random 5% sample of the clean ones as a control**, seeded from the run id so a reload does not reshuffle it. Without the control sample, "clean in pass A" is something the first pass asserted about itself.

### 2. Fail fast on a blocked CDN instead of burning the retry budget

`Cdp` now enables `Network.enable` and records `Network.loadingFailed` for scripts and documents. When the designer bundle cannot load at all, `HostedDesigner` stops immediately, says that `cdn.boldreports.com` is unreachable, and — crucially — **does not discard the browser profile**, because a blocked network is not a damaged cache. The profile itself is now stable and slot-indexed rather than deleted per report.

*Serving the Bold Reports widget assets locally would remove this failure mode entirely and fix air-gapped installs. That is a licensing question for the Bold Reports owner, not an engineering one, and it is not taken here.*

### 3. Per-report LocalDB, bounded bisection, readiness instead of sleeps

The sample database name is derived from a hash of the CSV folder in both places that name it, so two concurrent reports cannot evict each other. `ExpressionValidator` caches `Reproduces` by keep-set signature and honours a `Conversion.ExpressionBisectBudget` (default 20) — and **drops that cache inside `Save()`**, because a `Reproduces` answer is about the RDL as it was, and a repair rewrites it. `BOLD_LICENSE_OFFLINE` now defaults to offline validation when the flag is absent, which is the common `.env` holding only a key.

Fixed sleeps become a double-`requestAnimationFrame` paint stamp plus a DOM-stability check, **bounded by the sleep they replace**, so the change can only make a run faster and never slower — which is what lets it pass the acceptance gate below.

### 4. Parallelism decided by memory, and the reason logged

The old hard `Clamp(…, 1, 4)` meant a 64 GB machine converted no faster than a laptop and never said why. `ResolveParallelism` now takes the minimum of a CPU cap, available memory divided by `Conversion.PerReportBudgetMb`, and an evidence-tier cap (8 at `full`, which holds a browser; 16 otherwise), with a hard ceiling of 16 — and the log line names whichever limit applied.

### 5. The worker lifetime is **not** changed

ADR-004 spawns one `net48` worker per report and relies on process exit to clean up. Two further changes would have amended that: a host-owned designer and browser pool outliving the worker, and a batch worker converting N reports per process under a protocol 2 `batch` command.

**Neither is built, and that is the decision this ADR records.**

Both are structural, both change process lifetime, and both are gated on timing numbers that **no run has produced yet** — the instrumentation that would produce them (`ElapsedMs`/`PhaseMs` on `CrystalWorkerEvent`, per-executable launch counters, `9-timings.csv`, `ConversionDurationMs` persisted) landed first precisely so the argument could be settled by measurement.

The batch worker in particular needs that evidence before it is worth a week, because the thing it breaks is a real assumption: `ReportExtractor.Close` swallows failures in a bare `catch {}` whose comment reads "the process exits anyway". What accumulates across reports in one process is CRPE print-job handles (Crystal's `PrintJobLimit` defaults to 75), un-released RAS COM wrappers, native heap growth and temp files. A batch worker is a promise to manage all four, and that promise should be made against measured leak curves, not against an estimate.

`RDLConverter` already loops a whole folder of `.rpt` through one process and `Pipeline` already caches the Crystal runtime, so the saving can be measured with **no new code at all**: run the worker once over a folder, then once per report, and halve the difference. That benchmark is written up in the implementation plan and is the gate on revisiting this.

## Alternatives Considered

1. **Raise `MaxParallel` first.** Attractive and wrong: at the time, two concurrent reports corrupted each other's sample database. The defect had to be fixed before the setting could be trusted, which is why it came first.
2. **Ship the batch worker behind `WorkerReportBudget = 1`** (byte-for-byte today's behaviour) and raise it later. Still the right shape when the time comes — but it is protocol surface and leak-ownership added now for a benefit nobody has measured yet.
3. **Drop the design comparison from `essential` too.** It is in-process and nearly free; dropping it would have saved almost nothing and cost the one structural check that survives a thin evidence tier.
4. **Record a dropped measurement as zero.** Simpler schema, dishonest reporting — a report nobody looked at would have appeared to have failed its design check.

## Consequences

- **A large estate converts in a usefully different amount of time**, and the operator chooses where to spend proof rather than paying for it everywhere.
- **A firewalled network now fails in seconds with the host named**, instead of spending up to thirteen minutes per report rediscovering it.
- **ADR-004 stands.** One report, one worker process, process exit as the cleanup mechanism. Anyone revisiting it should run the benchmark above first and amend this ADR with the numbers.
- **Acceptance gate, unchanged and non-negotiable:** every speed change ships only if `ConversionRate`, `MappingRate`, `ExpressionRate`, `DesignRate`, `DesignImageScore` and the fidelity-finding counts are bit-identical to baseline across the sample reports; for the evidence tiers, the retained metrics must be identical and the dropped ones explicitly absent.
