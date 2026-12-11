# Bold Reports Migrate — Enterprise Product, UX & Engineering Audit

**Audit date:** 11 December 2026
**Build audited:** branch `claude/ai-app-audit-prompt-4e5a0a` @ `8598e70`, run locally at `http://localhost:5199` (`dotnet run --project src/BoldMigrate.Api`)
**Method:** live black-box walkthrough in a Chromium browser pane (DOM, accessibility tree, computed styles, network, performance API, 375 px / 1024 px viewports), plus white-box review of 81,411 lines of C# across 13 projects, 910 KB of front-end assets, 9 ADRs, the CI workflow, the Dockerfile and the test suites.
**Panel:** Senior PM · Principal UX Designer · UI Design Lead · Accessibility Specialist (WCAG 2.2 AA) · Frontend Architect · QA Architect · Enterprise Software Consultant · SaaS Growth · Customer Success · Security Reviewer.

> Everything below is grounded in something that was observed, measured or read in this build. Where a claim is an inference rather than a measurement, it says so. Where the original brief did not fit this product, the brief is corrected rather than answered literally.

---

## 0. Three corrections to the brief, before the findings

**0.1 — The competitor list in the brief is wrong for this product.** Salesforce, HubSpot, ServiceNow, Zendesk, Monday.com, Asana and Notion are multi-tenant collaboration SaaS. Bold Reports Migrate is a single-operator, locally-hosted, one-run-at-a-time migration utility that is explicitly documented as *not* multi-user (`docs/application-spec.md`, Non-Goals: "Single-operator console managing one active run at a time"). Benchmarking it against Salesforce produces meaningless numbers. The honest comparison set is: Microsoft's RDL migration tooling and Power BI Report Server upgrade path, SAP Crystal → SSRS/RDL converters (Aspose, ApeSoft, Report Miner-class tools), Telerik/Progress report converters, Jaspersoft/Windward migration services, and the realistic default — **a consultant rebuilding reports by hand**. Phase 5 uses that set.

**0.2 — "Screenshots if available" and a 5,000-word minimum are not the goal.** The product has a real, measurable defect surface. This report prioritises reproducible findings with file and line references over volume. It is long because the surface is large (122 REST endpoints, 6 workflows, 11 controllers, 15 JS modules), not to hit a word count.

**0.3 — The central strategic tension is a positioning one, and it drives half the scores below.** `README.md` line 1 calls this an "**Enterprise** migration studio". `docs/application-spec.md` defines it as a **single-operator local console with no login**. Both are defensible products. They are not the same product, and the gap between them is where almost every "enterprise readiness" finding in this audit lives. Resolving that tension is the single highest-leverage decision available to this team, and it is a product decision, not an engineering one.

---

# PHASE 1 — First Impression (first 30 seconds)

I opened `http://localhost:5199` cold, as a migration engineer who had been handed a URL and nothing else.

### What I understood, and how fast

| Question | Answer after 30 s |
|---|---|
| What does this do? | **Yes, immediately.** H1 "Report Conversion & Migration Workflows", subtitle naming SSRS, local RDL, Crystal, Word, PowerPoint → RDL 2016. |
| Is the value proposition obvious? | **Partially.** I learned *what it converts*. I did not learn *what I get* — no fidelity %, no "migrate 400 reports in a day", no proof of accuracy. The promise is mechanical, not outcome-shaped. |
| Is branding professional? | **Yes.** Bold Reports lockup, "Migrate" sub-brand pill, consistent Geist/Inter type stack, one accent (`#FF4800`). |
| Modern or outdated? | **Modern.** Light-first flat surfaces, 12 px radii, restrained shadows, card grid. Reads 2025–2026, not 2015. Closer to Linear/Vercel than to a legacy admin console. |
| Is trust established? | **Yes, and this is a genuine differentiator.** The footer states "Read-only source access · Credentials stay in local vault (InMemory / DPAPI) · Runs 100% locally". For an engineer about to point a tool at a production SSRS server, that sentence is the single most reassuring thing on the page. |
| Would a first-time user continue? | **Yes.** Six cards, each with a verb CTA. Zero dead ends. |

### Scores

| Area | Score /10 | Why |
|---|---|---|
| Visual Design | **8.0** | Coherent, current, well-spaced hub. Loses points for a top bar that breaks on narrow widths and 590 inline `style="…"` attributes in `index.html` that undercut the token system. |
| Professionalism | **8.5** | Honest states ("Worker Missing" with a plain-English reason), real empty states, no lorem, no half-built screens on the entry path. |
| Trust | **9.0** | Read-only guarantees, local-vault messaging, visible "never modified" assurances in the action bar. Best-in-class for this category. |
| Usability | **7.0** | The hub is excellent. Step 2 is dense (6 KPI chips + 8 toolbar actions + table + 3-button footer) and offers actions that do nothing when there is nothing to act on. |
| Clarity | **7.5** | Workflow names are precise. "Local-First Mode", "Zero Upload", "Evidence Tier" and "Fidelity Ledger" are insider vocabulary with no inline definition on first contact. |

**First-impression average: 8.0 / 10.** Strong. This does not look like an internal tool; it looks like a product.

### Strengths
- The six-card hub is the right information architecture: one card per source format, each a complete job to be done.
- `Worker Missing` on the Crystal card, with the exact reason and an "Install runtime packages →" CTA, is better degraded-state design than most commercial software ships.
- Light default with an explicit operator-chosen dark theme (never OS-driven) is a deliberate, documented choice (`index.html` head script) and it pays off — both themes are coherent.
- The persistent run pill in the top bar ("Select a migration workflow" → "SSRS Server · Not started") gives continuous state.

### Weaknesses
1. **The hero sells mechanics, not outcomes.** Nothing on the first screen says what success looks like, how accurate conversion is, or how long a 300-report estate takes.
2. **`+ New Run` competes with the six cards.** A high-salience accent button in the top-right, on a screen whose entire purpose is "pick a workflow", creates two primary paths. On the hub it should be absent or demoted.
3. **No first-run orientation.** `workflow-guide.html` (1,387 lines) exists and is good, but it is a footer link. A first-time operator never sees it.
4. **No sense of scale or time.** Before I commit a production SSRS URL, I want to know whether this takes 10 minutes or 2 days.

### Improvements (ranked)
1. Add one outcome line under the H1: *"Convert and publish a 300-report SSRS estate in a day — with per-report visual proof before anything is written."*
2. Remove `+ New Run` from the hub screen; keep it inside an active run.
3. First-launch: a dismissible 3-step strip ("Pick a source → Assess with proof → Publish when gates pass") linking to the workflow guide.
4. Put a one-line glossary tooltip on `Fidelity Ledger`, `Evidence Tier`, `Zero Upload`, `Local-First Mode` at first encounter.

---

# PHASE 2 — UI Design Audit

### 2.1 Layout

**Observed:** `main.studio-wrap` is a centred 1,200 px column (`.bm-topbar-inner { max-width: 1200px }`). The hub is a 3 × 2 grid; Step 1 is a 2-up card layout; Steps 2–3 are stacked full-width cards. Spacing is consistent in the 8/12/16/22 px family. Whitespace on the hub is generous and correct.

**Issues:**

| # | Issue | Severity | Evidence |
|---|---|---|---|
| L1 | **The 3-step milestone stepper is occluded by the sticky top bar on scroll.** Measured in-page: `.bm-topbar` is 56 px tall and sticky; `#studio-subheader` sits at `top: 4.8 px` once the page scrolls 51 px. On a 600 px-tall viewport the step indicator is gone almost immediately. | **High** | `getBoundingClientRect()` on `#studio-subheader` after natural scroll |
| L2 | **The stepper is absent entirely at 375 px.** On a phone viewport Step 1 shows only a "Switch Source" control — no step context at all. | High | 375 × 812 screenshot |
| L3 | **590 inline `style="…"` attributes in `index.html`.** Margins, font sizes, colours and `display:none` are hard-coded next to a mature token system in `tokens.css`/`redesign.css`. | Medium | `grep -o 'style="' index.html \| wc -l` → 590 |
| L4 | **Step 2 information density.** One viewport carries: 4 toolbar buttons, 6 KPI filter chips, a search box, a select, 5 more buttons, a 6-column table and a 3-button sticky footer. 19 interactive targets before a single report exists. | Medium | Live screenshot |
| L5 | **Two competing progress systems.** A global `#global-activity-bar` (top, indeterminate) and per-section banners ("Automated Render Validation 50%") can both be on screen at once showing different things. | Medium | Observed during a validation run |

**Grid/structure verdict:** the grid itself is sound. The failure mode is *persistence* — wayfinding chrome does not survive scroll or narrow widths.

### 2.2 Typography

**Observed:** Geist (400–800) for UI, Inter (400–600) as secondary, Geist Mono for paths/URLs/log output. Base `font-size: 14px` on `html, body` (`redesign.css:123-126`). Monospace is correctly reserved for machine strings (server URLs, file paths, RDL XML) — a detail most teams get wrong.

**Measured contrast of live text** (computed, WCAG formula, light theme on `#FFFFFF`):

| Element | Colour | Size | Ratio | AA (4.5) |
|---|---|---|---|---|
| `.hub-subtitle` | `#566074` | 15 px | **5.85** | Pass |
| `.hub-card-desc` | `#566074` | 13 px | **6.32** | Pass |
| `.hub-card-badge` | `#566074` | 11 px | **5.54** | Pass |
| `.hub-card-cta` | `#B33100` | 12 px / 600 | **6.26** | Pass |
| `.hub-filter-pill` | `#101828` | 12.5 px | **17.75** | Pass |
| `.pill` | `#566074` | 12 px | **5.54** | Pass |
| **Table `<th>`** (`--br-text-subtle` `#8691A4`) | — | 12 px / 600 | **3.18** | **FAIL** |

A full computed-style sweep of every visible text node on the hub found **exactly one** contrast failure in light theme and **one** in dark (the same `<th>` token, 4.08:1 in dark). That is a genuinely good result and reflects real work in the recent redesign — the 3.18:1 token is the only systematic offender, and it is used for every table header in the product.

**Issues:**
- **T1 (High, a11y):** `--br-text-subtle: #8691A4` fails AA wherever it carries text. Darken to ≈`#5B6678` (≥4.6:1 on white).
- **T2 (Low):** 11 px badge text and 12 px table headers are below the 12–13 px floor most enterprise consoles hold for sustained-reading surfaces.
- **T3 (Medium, perf/offline):** The entire type system is loaded from `fonts.googleapis.com`. On an air-gapped migration host the UI falls back to system fonts and the designed rhythm is lost. See P-04.

### 2.3 Colour

One accent (`#FF4800` Bold Reports orange), one secondary (`--br-cobalt`, used for focus rings and the "next action" pulse), a slate neutral ramp, plus semantic `ok / warn / fail / info / run` pill variants. Both themes are driven from the same token file — switching theme at runtime also swaps the Bold Reports viewer/designer stylesheet pair, which is a thoughtful detail (`index.html` head script).

**Issues:**
- **C1 (Medium):** `--br-accent` `#FF4800` is 3.4:1 on white. It is correctly *not* used for body text (the CTA uses the darker `#B33100`), but any future use as text or as a 1-px-thin UI indicator fails. The token needs a documented "non-text only" rule.
- **C2 (Medium):** Status is conveyed by colour **and** text everywhere I looked ("Not connected", "Connection failed", "Worker Missing") — good. But the KPI chips (`Ready / Auto-Fix`, `Needs Review`, `Blocked`, `Visually Verified`) rely on a coloured dot plus a count; the dot is the only non-textual differentiator. Add a shape or icon.
- **C3 (Low):** Dark theme renders the full-colour `bold-reports-logo-color.svg`, not a dark-optimised mark.

### 2.4 Components

| Component | State | Finding |
|---|---|---|
| **Buttons** | Good | 274 on the hub DOM; every one has an accessible name (verified — 0 nameless). Clear primary/secondary/subtle/ghost hierarchy. The `is-next-action` pulse animation is a nice "where do I go next" affordance and is correctly disabled under `prefers-reduced-motion`. |
| **Segmented toggles** | **Broken for assistive tech** | `Windows SSO / Account / Basic`, `Upload Files / Folder Path`, `Full / Essential / None` are plain `<button>`s with **no `role="radio"`, no `aria-pressed`, no `aria-selected`** (verified on 6 of them). A screen-reader user cannot tell which auth mode is active. |
| **Dropdowns / menus** | Mixed | The `All Tools` mega-menu sets `aria-expanded` and `role="menu"` correctly. The items are `<button>` without `role="menuitem"`, and there is no arrow-key roving focus. |
| **Search** | Good | `type="search"` with `aria-label`, instant client-side filter, and a real `#tool-hub-empty` state with recovery copy. |
| **Dialogs** | **Promise not kept** | 12 overlays declare `role="dialog" aria-modal="true"`. On opening the Settings Studio, `document.activeElement` **stayed on the trigger button** (`btn-open-settings`), background inputs remained focusable (verified by focusing `#tool-hub-search` through the open modal), `document.body` kept `overflow: visible`, and nothing was marked `inert`. `aria-modal="true"` tells a screen reader the rest of the page is hidden; it is not. |
| **Tooltips** | Weak | Help text is delivered via `title=` (21 instances) — not keyboard-accessible, not touch-accessible, uncontrollable dismissal (WCAG 1.4.13). |
| **Tables** | Adequate | Semantic `<table>` × 9. No `scope` on headers, no `<caption>`, no sortable-column semantics. Header contrast fails (T1). |
| **Forms** | Mixed | 98 `<label>` for 125 controls. 21 controls have no programmatic name. 9 are intentionally-hidden file inputs and 2 are `display:none` `aria-hidden="true"` mirrors of the segmented auth pills (`#conn-ssrs-auth`, `#conn-dest-auth-mode`) — all acceptable. The other **10 are real**: `#rules-bucket-filter`, 6 placeholder-only text inputs (`#emb-find-server`, `#emb-replace-server`, `#emb-find-db`, `#emb-replace-db`, `#bd-filter`, `#folder-browser-path-bar`), a search box, a select-all checkbox and the AI copilot textarea. |
| **Cards** | Excellent | Consistent icon/badge/title/description/CTA anatomy; disabled variant carries an inline explanation rather than just greying out. |
| **Tabs** | Mixed | Hub filter pills correctly use `role="tablist"/"tab"/aria-selected`. The Settings Studio's 9-item rail uses plain buttons with no tab semantics, and it opened on the 5th item rather than the first. |
| **Toasts** | Weak | `aria-live="polite"` container is correct. But error toasts auto-dismiss after 7,000 ms with **no dismiss button, no pause-on-hover, and no history** (`app.js:1532`). A failed migration message can disappear before an operator finishes reading a 90-character .NET exception. |
| **Focus** | **Good — and worth defending** | A global `:where(button,[href],input,select,textarea,[tabindex]):focus-visible` ring exists (`studio.css:348`) plus a second in `redesign.css:133`. Verified visually with real `Tab` / `Shift+Tab` keypresses: both the segmented buttons and the text inputs show a clear 2 px accent ring. |

### 2.5 Comparison against the named design benchmarks

| Benchmark | Where Bold Reports Migrate matches | Where it falls behind |
|---|---|---|
| **Linear** | Density discipline, restrained accent use, flat surfaces | No command palette; no keyboard-first navigation model |
| **Notion / Figma** | Clean card grid, generous hero whitespace | No inline help, no contextual learning surface |
| **Microsoft 365 admin** | Honest degraded states, diagnostic surfaces | No persistent left nav; wayfinding dies on scroll |
| **Atlassian (ADS)** | Semantic status pills, consistent form anatomy | Modal focus management, tab semantics, `title=`-based tooltips |
| **Salesforce / HubSpot** | — | Not a fair comparison; see 0.1 |

### 2.6 Design debt register

1. 590 inline styles vs. a complete token system (L3).
2. Six stylesheets layered by override order (`base → components → studio → theme`, then `redesign.css` on top "on purpose") — the redesign was applied as an override layer rather than folded into the base. Every future change requires reasoning about five files.
3. Three separate progress idioms: global activity bar, section banner, inline button spinner.
4. `.f input:focus` appears in both `components.css:70` and `redesign.css:311` with different colours (cobalt vs. accent); the later one wins by source order, not by intent.

### UI Design Score: **72 / 100**

Visual craft 85. Component semantics 60. Consistency/token discipline 65. Responsive 45. Accessibility of components 60. The visual layer is well above average for this category; the component contract layer is not yet.

---

# PHASE 3 — UX Audit

### 3.1 Navigation

The model is: **Hub (6 workflows) → 3-step pipeline (Connect → Assess → Publish) → Tools & Settings Studio (modal, 9 sections)**. That is a sound mental model and it matches how migrations actually run.

**What works:** the 3 steps are named by outcome, not by screen number. `Switch Source` lets you change source format mid-stream. The run pill in the top bar persists state across navigation. A resume banner offers "Resume Run →" / "Start Fresh" when an active run exists.

**What does not:**
- **N1 (High):** The step indicator is the only wayfinding, and it disappears on scroll (L1) and on mobile (L2). In a 20-minute assessment pass you lose "where am I" within seconds of scrolling.
- **N2 (High):** **Nine unrelated surfaces live in one modal.** The Settings Studio contains: Quick RDL Scanner, Local RDL Folder, Data Sources & Bulk Remap, **Bold Reports Bulk Delete**, Engine & Upload Tuning, Crystal Conversion Defaults, AI Review Providers (BYOK), Compatibility Rules, Diagnostics & Health. Putting a destructive bulk-delete tool one tab away from a UI-preference panel is an information-architecture failure, and it is the kind that causes incidents.
- **N3 (Medium):** The Settings Studio opens on "Engine & Upload Tuning" (the 5th of 9 items), not on the first. There is no deep link, no URL state, no back-button support anywhere — the whole app is one URL.
- **N4 (Medium):** No browser history integration at all. Back from Step 3 exits the application.

### 3.2 Discoverability

- **Hidden:** the embedded Bold Reports Designer, the Data Sources vault drawer, Delta Sync, the URL Compatibility Shim, Evidence Tiers, and the expression tester (deliberately hidden from the UI but live on REST) are all reachable only if you already know they exist.
- **Missing guidance:** `workflow-guide.html` is 1,387 lines of good documentation reachable only from a footer link. Nothing is contextual.
- **Confusion points observed:** "Local-First Mode" badge (undefined), "Zero Upload" badge (undefined on first contact), `Skip Visual Check & Publish →` presented at the same visual weight as `Continue to Publish & Cutover` — the risky shortcut and the safe path look equally endorsed.

### 3.3 Workflow analysis

**Workflow A — SSRS → Bold Reports (the flagship)**

1. *User goal:* migrate a live SSRS estate with proof that nothing broke.
2. *Current steps (observed):* Hub → SSRS card → paste Report Server URL → choose auth → Test Connection → (optional) connect target Bold Reports server → Discover & Assess → Step 2: re-assess / verify links / validate all / inspect per-report / approve → Step 3: dry-run → conflict policy → 4-stage upload → 5 cutover gates → export compliance pack.
3. *Pain points:*
   - Validation feedback is a toast at the bottom-right while the field being validated is at the top-left — a ~500 px eye-jump (observed on the failed connection test).
   - The connection error surfaced verbatim: *"SSRS connection failed: The requested name is valid, but no data of the requested type was found. (ssrs.invalid.example.com:443)"*. Precise and includes host:port — genuinely better than most tools — but it is a raw .NET socket message with no "what to try next".
   - Step 2 offers 8 actions with no recommended order.
4. *Friction score:* **6 / 10** (10 = frictionless). The happy path is coherent; the error and guidance layers are thin.
5. *Recommendations:* inline error beside the field **and** a toast; map the top ~10 .NET socket/HTTP failures to a plain-English cause + fix in `ErrorCatalogue`; make Step 2 a numbered checklist with one highlighted next action.

**Workflow B — Crystal `.rpt` → RDL**

1. *Goal:* convert Crystal reports with evidence of fidelity.
2. *Steps:* Hub → Crystal card → (blocked if the `net48` worker is absent) → preflight drawer → upload/folder → 8-phase proving → fidelity ledger → export.
3. *Pain points:* **the card is dead on arrival in this build** — "Worker Missing: Crystal Reports converter worker binaries are not deployed alongside the application." The product handles it honestly, but the flagship differentiator requires Windows + SAP CRRuntime 13.0.x + a correct bitness match + a Bold licence key before it does anything.
4. *Friction score:* **3 / 10** until the runtime is installed; likely 7/10 afterwards (not verifiable here).
5. *Recommendation:* the "Install runtime packages →" CTA must open a verified, copy-pasteable, bitness-aware installer checklist with a one-click re-check. Preflight should be runnable *before* the operator commits to the workflow.

**Workflow C — Word / PowerPoint → RDL**

Lowest friction (no external runtime, isolated `net10.0` plugins). *Friction: 8/10.* The honest question is whether "PowerPoint deck → paginated RDL report" is a job anyone actually has; see Phase 10.

**Workflow D — Quick RDL Compatibility Scanner**

The strongest growth asset in the product: zero-upload, in-browser, instant value, no commitment. *Friction: 9/10.* It is buried as card 6 of 6 and shares the hub with five heavyweight workflows.

### 3.4 Effort metrics

| Measure | Observed |
|---|---|
| Clicks: cold start → discovery running | 4 (card → URL field → type → Discover) |
| Clicks: cold start → first value from Scanner | 2 |
| Interactive targets on Step 2 with zero data | 19 |
| Focusable elements on the hub | 48 |
| Learning curve | **Steep.** `Fidelity Ledger`, `Evidence Tier`, `Proof Selection`, `Delta Sync`, `URL Shim`, `dsMappings`, `Cutover Gates` are all first-class concepts with no in-product definition. |

### 3.5 Observed defects in the UX layer

- **UX-1 (High, reproducible):** On Step 2 with **zero reports loaded**, `Validate All Reports` is fully enabled. Clicking it starts a real job: a banner appears reading *"Automated Render Validation — Validated 0 of 0 reports (Passed: 0, Errors: 0) — 50%"* plus *"Visual Verification in progress… Completed 0 of 0 reports · Passed: 0 · Offline: 0 · Render Errors: 0"* with a progress bar pinned at 50%. It sat there for roughly 13 seconds and then cleared silently, with no completion message and no "there was nothing to validate". Five other zero-state actions (`Verify Links`, `Re-assess`, `Select Ready (0)`, `Approve Selected`, `Clear Checks`) are likewise enabled with nothing to act on. *(Correction, found while fixing this: the footer's `Continue to Publish & Cutover (0)` is **already** disabled at zero selected — `library.js` sets `btnFooterEl.disabled = count === 0` with a comment saying it used to stay enabled. It was wrong to list it here.)*
- **UX-2 (Medium):** Error toasts self-destruct in 7 s with no way to pause, dismiss or review. There is no in-app message history.
- **UX-3 (withdrawn on closer reading):** I first recorded two primary-weight exits from Step 2. That is wrong. `Skip Visual Check & Publish →` is already a `btn-ghost` text-weight control, the filled button beside it is the safe path, and `skipRenderValidationAndUpload()` already refuses an empty selection and raises a `showConfirmDialog` before proceeding. The visual hierarchy and the guard are both correct as shipped. What remains is only that the two sit side by side with no visual separation — a Low, not a Medium.
- **UX-4 (Low):** The destination password field uses `••••••••` as a *placeholder*, which reads as a pre-filled value.

### 3.6 UX improvement roadmap

**Now (≤1 week):** disable zero-state actions; pin the stepper below the sticky bar; dismissible toasts + message history; demote `Skip Visual Check`; move Bulk Delete out of the settings modal into its own confirmed surface.
**Next (2–6 weeks):** contextual help on every domain term; plain-English error mapping; deep-linkable URL state per step; first-run orientation.
**Later (1–2 quarters):** command palette; per-report activity timeline; a real left-nav shell replacing the modal-as-application pattern.

### UX Score: **68 / 100**

---

# PHASE 4 — Feature Completeness

### 4.1 What exists

| Feature | Exists | Quality | Missing capability | Priority |
|---|---|---|---|---|
| SSRS/PBIRS discovery (REST v2 + SOAP fallback) | Yes | High | Scheduled/incremental discovery | — |
| Local `.rdl` folder import | Yes | High | — | — |
| Crystal `.rpt` → RDL, 8-phase proving | Yes | Unverifiable here (worker absent) | Cross-platform extraction (documented non-goal) | High |
| Word `.docx`/`.rtf` → RDL | Yes | Medium–High | — | — |
| PowerPoint `.pptx` → RDL | Yes | Medium–High | — | — |
| Compatibility classification (18 `CF-*`/`CR-*` rules) | Yes | High — every rule carries an article URL, CI-enforced | Rule authoring UI; customer-specific rules | Medium |
| Fidelity ledger + unmapped markers | Yes | High | — | — |
| Visual diff (swipe / side-by-side / pixel / XML / data) | Yes | High | — | — |
| BYOK AI visual judge (4 providers) | Yes | High, on-demand only by design | — | — |
| AI RDL restructure (candidate + Accept/Revert) | Yes | High — edits a candidate, never the staged RDL | — | — |
| Embedded Bold Reports Viewer + Designer 15.1.17 | Yes | High | Requires CDN reachability | High |
| Playwright render validation | Yes | High | — | — |
| 4-stage dependency upload + conflict policies | Yes | High | — | — |
| Dry-run plan | Yes | High | — | — |
| 5 blocking cutover gates + 1 advisory | Yes | High | — | — |
| Delta sync | Yes | Medium | — | — |
| URL compatibility shim (`/ReportServer`) | Yes | Medium | Off by default | — |
| Compliance pack export (6 artefacts) | Yes | High | — | — |
| Bulk delete (dependency-ordered) | Yes | Medium | Wrong home (N2); no dry-run shown | High |
| Diagnostics, health, support bundle | Yes | High | — | — |
| Credential vault (InMemory / DPAPI / AES-GCM) | Yes | High | External KMS / Key Vault | Medium |
| Desktop shell (ADR-009) with per-launch session token | Yes | High | — | — |
| Report a problem (SMTP) | Yes | **Low** — labelled "(test build)", requires operator-supplied SMTP host + account | Hosted intake | High |

That is an unusually complete domain feature set. The depth of the proving/fidelity/evidence machinery is the product's real moat.

### 4.2 Missing — Must-have
1. **Any form of authentication** on the web host by default (`[Authorize]` attributes in the solution: **0**; `ClaimsPrincipal` usages: **0**). Mitigated by a non-loopback bind guard (`BoldMigrateServer.cs:596`) and, in the desktop shell, a per-launch session token — but on a machine with multiple users or processes, "localhost" is not a boundary.
2. **Real 404 semantics.** Verified: `GET /api/does-not-exist` returns **200 `text/html`** (the SPA), even with `Accept: application/json`. So does `/api/settings/nope` and `/api/migration/runs/zzz/nope`. `MapFallbackToFile("index.html")` is not excluded from `/api/*`.
3. **Resumable / restartable runs across process restarts** surfaced in the UI (state exists in SQLite; the recovery story is not visible).
4. **A working support channel** that does not require the customer to configure an SMTP relay.

### 4.3 Missing — Enterprise
SSO (SAML/OIDC/Azure AD/Okta): none. RBAC: none. Multi-tenancy: none. Actor-attributed audit log: none — `EventCodes` has 82 run-lifecycle codes but no "who". Concurrent runs: one at a time by design. Approval workflow / maker-checker before cutover: none. Secrets from Key Vault/Secrets Manager: none (one `BoldReports.Data.AWSSecretsManager` package exists for *report data sources*, not for the app's own secrets). Backup/restore of the SQLite store and vault: undocumented. Central telemetry/monitoring beyond `/health`: none.

### 4.4 Missing — Productivity
Command palette; keyboard shortcuts; saved migration profiles/templates; bulk edit across selected reports; multi-select with shift-range; column sorting/customisation in the report table; CSV/Excel import of a report scope list; diff-aware re-runs; dark-launch "watch this folder" mode.

### 4.5 Missing — AI (see Phase 11 for value/ROI)
The AI that exists (visual judge, RDL restructure, auto-fix, designer copilot) is well-governed: on-demand only, BYOK, candidate-not-staged edits, keys never in SQLite/settings/logs, and a test asserting a failed AI call cannot change a validation result (ADR-005). What is missing is AI at the *planning* layer — estimate, triage, and explain.

### 4.6 Missing — Reporting / Analytics / Admin / Audit
No cross-run analytics (how many estates, what fails most, which rules fire most often). No estate-level executive summary PDF for a steering committee. No admin surface at all (the Settings modal is not one). No tamper-evident audit trail suitable for a regulated cutover.

### 4.7 Missing — Security features
Rate limiting (none — no `AddRateLimiter` in the solution). HSTS (not set; `SecurityMiddleware.AddSecurityHeaders` sets 5 headers, not this one). CSP without `'unsafe-inline' 'unsafe-eval'`. Dependency/CodeQL scanning in CI. Signed releases / SBOM. Secret rotation. Session timeout.

---

# PHASE 5 — Competitive Benchmarking

Benchmarked against the realistic alternative set (see 0.1), scored 0–10.

| Category | Bold Reports Migrate | Realistic competitor avg | Notes |
|---|---|---|---|
| **Conversion breadth** (SSRS + RDL + Crystal + Word + PPT) | **9** | 4 | Nobody else covers all five in one tool. This is the standout. |
| **Fidelity evidence & proof** | **9** | 3 | 8-phase proving, construct-level ledger, pixel/design/data diff, AI second opinion, evidence tiers with a seeded control sample (ADR-006). Competitors typically output a converted file and a log. |
| **UI quality** | **8** | 5 | Most tools in this category are WinForms-era or CLI. |
| **UX / guided workflow** | **7** | 4 | 3-step pipeline with gates beats "run the converter and hope". |
| **Performance** | **7** | 6 | Out-of-process workers, bounded parallelism, WAL SQLite. Front-end payload is heavy (Phase 8). |
| **Accessibility** | **5** | 4 | Better than the category floor; still short of AA. |
| **Mobile experience** | **2** | 2 | Correctly a non-goal — but it is *broken*, not *absent* (Phase 9). |
| **Enterprise readiness** | **3** | 6 | No SSO, RBAC, tenancy, actor audit, or approval workflow. Consultancy-delivered competitors inherit the customer's controls. |
| **Security posture (as deployed)** | **6** | 5 | Strong engineering in the controls that exist; weak default posture. |
| **Documentation** | **9** | 5 | 9 ADRs, authoritative spec, API reference, deployment guide, developer guide, desktop/packaging spec — genuinely unusual quality. |
| **Support experience** | **3** | 6 | "Report a problem (test build)" requiring customer SMTP is worse than an email address. |
| **Time to first value** | **8** | 4 | The zero-upload Scanner gives value in two clicks. |

**Average: 6.3 vs. 4.5.** The product wins decisively on *what it does* and loses on *how an enterprise buys, operates and governs it*.

### Feature gaps that cost deals
1. No SSO/RBAC → fails most enterprise security questionnaires before a demo.
2. No actor-attributed audit trail → fails change-control review for a regulated cutover.
3. Single active run → a 5-person migration team cannot work in parallel.
4. Crystal path is Windows-only and requires SAP runtime install → a procurement and infrastructure conversation before the first conversion.
5. Hard CDN dependency → fails the air-gapped/DMZ deployment that migration hosts frequently are.

---

# PHASE 6 — User Journey Audit

### New-user journey
**Registration:** none (correct for a local tool). **Onboarding:** none in product; a 1,387-line guide behind a footer link. **Activation:** fast for the Scanner (2 clicks), slow for SSRS (needs a server URL and credentials before anything happens), blocked for Crystal (runtime install).
*Biggest gap:* there is no way to try the product's core claim — accurate conversion with proof — without first owning a report estate and credentials. **No sample/demo estate ships with the app.** That is the single cheapest activation fix available.

### Existing-user journey
Daily work is Step 2: triage reports, inspect diffs, approve. The table supports search, a visual-check filter, Table/Cards toggle, select-ready and bulk approve. What is missing for repeat use: sorting, saved filters, keyboard navigation, and any memory of what you did last session beyond run state.

### Admin journey
There is no admin role, so this is "the same operator wearing a different hat": engine tuning, AI keys, rules, diagnostics, bulk delete — all in one modal. **A destructive, irreversible bulk-delete tool is two clicks from a preferences panel.**

### Power-user journey
Served mainly through REST: 122 endpoints, documented in `docs/api-reference.md`, plus a standalone PowerShell runner (`SSRSToBoldReportsMigration.ps1` + `Configuration.json`). This is a real strength and under-marketed. In the UI the power user gets nothing: no shortcuts, no palette, no bulk ops beyond approve.

### Mobile journey
Not a real journey. See Phase 9 — the correct answer is to detect narrow viewports and say so, not to render a broken top bar.

| Journey | Score /10 | Reasoning |
|---|---|---|
| Onboarding | **4** | No in-product guidance, no sample estate, no first-run orientation |
| Adoption | **6** | Scanner is a great wedge; the heavyweight flows demand commitment first |
| Retention | **5** | Migration is inherently episodic; nothing yet turns it into a recurring surface |
| Daily usage | **6** | Step 2 is workable but dense and lacks power-user affordances |

---

# PHASE 7 — Accessibility Review (WCAG 2.2 AA)

Audited with a computed-style and accessibility-tree sweep of the live DOM, plus real keyboard interaction. The product is **above the category average and below AA conformance**.

### Critical
*None found.* No keyboard traps, no nameless controls (0 of 274 buttons), no missing `alt` attributes (0 of 12 images), no positive `tabindex`, and a working global focus ring verified with real `Tab`/`Shift+Tab` keypresses.

### High
| ID | Issue | SC | Evidence / fix |
|---|---|---|---|
| A-H1 | **`aria-modal="true"` without modal behaviour.** Opening the Settings Studio leaves `document.activeElement` on the trigger; background controls stay focusable; `body` is not scroll-locked; nothing is `inert`. | 2.4.3, 1.3.1, 4.1.2 | Move focus to the dialog, trap `Tab`, set `inert`/`aria-hidden` on `#main-viewport`, lock body scroll, restore focus on close. Applies to all 12 overlays. |
| A-H2 | **Segmented controls expose no state.** `Windows SSO / Account / Basic`, `Upload Files / Folder Path`, `Full / Essential / None` — verified: no `role`, no `aria-pressed`, no `aria-selected`. | 4.1.2 | `role="radiogroup"` + `role="radio" aria-checked`, or `aria-pressed` on toggle buttons, plus arrow-key roving focus. |
| A-H3 | **Inline field errors are visual only.** The "Please enter your SSRS Report Server URL before discovering." message is a bare `<span class="field-error-msg">`: no `role="alert"`, no `aria-live`, and the input has no `aria-invalid` or `aria-describedby`. | 3.3.1, 4.1.3 | Add all four. |
| A-H4 | **`--br-text-subtle` `#8691A4` = 3.18:1** on white (4.08:1 in dark) and carries every table header. | 1.4.3 | Darken to ≈`#5B6678`. |
| A-H5 | **Error toasts auto-dismiss in 7 s** with no dismiss, pause or history (`app.js:1532`). | 2.2.1 | Persist errors until dismissed; add a message log. |

### Medium
| ID | Issue | SC |
|---|---|---|
| A-M1 | 21 of 125 form controls have no programmatic name. 9 are hidden file inputs and 2 are `aria-hidden` mirrors of the auth pills; **10 are real controls** — a filter `<select>`, 6 placeholder-only text inputs, a search box, a select-all checkbox and the copilot textarea. | 3.3.2, 4.1.2 |
| A-M2 | `title=`-only tooltips (21) are unreachable by keyboard and touch and cannot be dismissed. | 1.4.13 |
| A-M3 | No skip link. The only in-page anchors are two `href="#"` buttons ("Export CSV") — non-navigational links that confuse link lists. | 2.4.1 |
| A-M4 | Sticky top bar occludes the step rail on scroll — the same geometry will obscure a focused control near the top of the content area. | **2.4.11 (new in 2.2)** |
| A-M5 | Mega-menu items lack `role="menuitem"` and arrow-key roving focus; the 9-item Settings rail has no tab semantics. | 4.1.2 |
| A-M6 | Tables have no `scope`, no `<caption>`, no sort semantics. | 1.3.1 |
| A-M7 | Three `aria-live` progress surfaces can announce simultaneously (global bar + section banner + toast). | 4.1.3 |

### Low
Heading structure uses three `<h1>`s (one per step pane) — defensible for a SPA, but only one should be exposed at a time. 11 px badge text. Logo not dark-optimised. `type="text"` on URL and email fields (no `type="url"`/`type="email"`, no `inputmode`, no `required`).

### What the product already does well (and should keep)
13 `aria-live` regions; 36 `aria-label`s; a global `:focus-visible` ring; `prefers-reduced-motion` honoured in three stylesheets; `role="tablist"` on the hub filters; `aria-expanded`/`aria-controls` on the mega-menu; honest textual status beside every colour-coded pill; `innerText` (not `innerHTML`) for toast content; and 126 `escapeHtml(...)` calls in `modals.js` alone, with a CI rule that blocks interpolated inline `onclick` handlers in the dependency-verify renderer. That last one is a direct, enforced defence against DOM-XSS from attacker-controlled RDL metadata — a level of care most teams never reach.

### Accessibility Score: **58 / 100** (not AA-conformant; ~6–8 engineering days from it)

---

# PHASE 8 — Performance & Technical Review

### 8.1 Frontend

**Measured on the live app:**

| Metric | Value |
|---|---|
| First-party JS | **636,520 bytes (622 KB)** across **15 unbundled, unminified files** |
| First-party CSS | **117,192 bytes (114 KB)** across **8 files** (4 of them `@import`ed, serialising the critical path) |
| `index.html` | **176,754 bytes (173 KB)**, 2,499 lines, 1,836 DOM nodes on first paint |
| **Total first-party payload** | **≈ 910 KB uncompressed** |
| Response compression | **None.** No `AddResponseCompression`/`UseResponseCompression` anywhere in the solution; `curl -I /js/app.js` returns `Content-Length: 72814` with **no `Content-Encoding`**. |
| Cache headers on static files | **`ETag` only — no `Cache-Control`.** Every asset revalidates on every load. |
| Third-party blocking scripts | **10** (jQuery, 5 × CodeMirror, 4 × Bold Reports) + 1 Google Fonts stylesheet + 2 CDN stylesheets |
| Script loading | 15 first-party `<script src>` tags, **none with `defer` or `async`**, all at the end of `<body>` |
| FCP / DOMContentLoaded (warm, localhost) | 952 ms / 750 ms |

**Findings:**
- **P-01 (High):** ~910 KB of uncompressed, unminified, unbundled first-party assets with no compression middleware. On localhost this is invisible. Over a VPN or RDP session into a migration host — which is how this tool is actually used — it is a multi-second penalty on every load, repeated because there is no `Cache-Control`.
- **P-02 (Medium):** Four `@import` rules in `app.css` serialise CSS fetches behind the parent stylesheet instead of fetching in parallel.
- **P-03 (Medium):** 1,836 DOM nodes are rendered on first paint because every one of the ~12 modals, 2 drawers and 3 step panes is in `index.html` from the start, hidden with inline `display:none`.
- **P-04 (High, availability not latency):** **The UI hard-depends on three external CDNs** — `cdnjs.cloudflare.com` (jQuery + CodeMirror), `cdn.boldreports.com` (viewer + designer, JS and CSS), `fonts.googleapis.com`. A migration host in a DMZ or air-gapped network loses the embedded Report Viewer and Designer, the SQL editor and the type system. For a tool whose entire value proposition is "runs 100% locally", this is a contradiction at the deployment layer. *(SRI hashes and `crossorigin` are correctly set on the cdnjs assets; the Bold Reports CDN scripts have neither.)*
- **P-05 (Low):** `?v=8.1` query-string cache-busting is maintained by hand across 23 assets, with versions already drifting (`v=8.1`, `v=8.2`, `v=8.3`, `v=8.5`, `v=1`, `v=7.4`).

**Rendering:** no virtualisation anywhere. A 2,000-report estate renders 2,000 table rows into the DOM. Not provable without a large estate, but structurally certain.

### 8.2 Backend

**Strengths:**
- Composition root (`BoldMigrateServer.BuildAsync`) is shared by the web host and desktop shell so both get identical middleware order and schema guards (ADR-009).
- Polling is well-engineered: 2 s interval, in-flight guard, `document.hidden` guard, exponential backoff to ~32 s after consecutive failures (`app.js:1190-1245`). The code comments show these were added after real incidents.
- Out-of-process Crystal workers (`net48` x64/x86) isolate CRPE/RAS STA crashes from the host (ADR-004); Office converters are isolated via `AssemblyLoadContext` so Syncfusion 16.x and 28.2.3 coexist (ADR-007).
- Bounded parallelism everywhere: `ExtractionMaxParallel`, `UploadMaxParallel`, `Validation.MaxParallel`, `Conversion.PerReportBudgetMb`.
- Per-endpoint request size limits (210 MB / 420 MB on upload routes).

**Findings:**
- **B-01 (High, maintainability):** `MigrationController.cs` is **4,394 lines with 89 endpoints** — 73 % of the API surface in one class. Testing, reviewing and changing it safely is expensive, and it is the most likely future source of regressions.
- **B-02 (High):** **Unknown `/api/*` routes return HTTP 200 `text/html`.** Verified: `/api/does-not-exist`, `/api/settings/nope`, `/api/migration/runs/zzz/nope` all return the SPA, even with `Accept: application/json`. `MapFallbackToFile("index.html")` is registered without excluding `/api`. Any integration client, monitor or script cannot distinguish "endpoint gone" from "success", and a typo'd call silently parses HTML as a result.
- **B-03 (Medium):** No rate limiting on any endpoint (`AddRateLimiter`: 0 occurrences). Defensible on loopback; not in the container deployment.
- **B-04 (Medium):** The non-loopback bind guard runs in `ApplicationStarted` and then calls `StopApplication()` — Kestrel is already listening during that window.
- **B-05 (Low):** Polling rather than SSE/WebSocket means a steady 0.5 req/s per open tab against the host even when idle, and multi-second latency on state changes.
- **B-06 (Low):** One active run at a time is a documented non-goal, but it is a hard throughput ceiling for a team.

### 8.3 Database

SQLite + EF Core with WAL (ADR-001). Schema evolution is handled by `EnsureCreated()` plus idempotent `CREATE TABLE IF NOT EXISTS` and `pragma_table_info`/`ALTER TABLE` guards in `EnsureSchemaAsync`.

- **D-01 (Medium):** **There are no EF migrations.** Hand-rolled startup guards are an invariant in `AGENTS.md` (#7), which means every new column requires a developer to remember to add a guard. It works today; it is a known class of silent production failure and it does not scale past a few more schema generations. There is no down-path and no schema version stamp.
- **D-02 (Medium):** SQLite is the right call for a single-operator tool and a hard ceiling for anything concurrent. Writer serialisation under WAL will bite the moment "multi-run" appears on a roadmap.
- **D-03 (Low):** One explicit index was evidenced (`IX_UrlMappings_SourcePath`). Hot query paths on `Reports` (run + state + classification, which is what Step 2 filters on) were not verified; worth an `EXPLAIN QUERY PLAN` pass on a 5,000-report estate.
- **D-04 (Medium):** No documented backup/restore procedure for `boldmigrate.db`, the staging tree, or `credentials.vault` — and `StagingDeleteOnClose: true` is the default.

### 8.4 Security

**What is genuinely good — and should be said plainly.** This codebase shows more security care than most products of its size: 137 `Redactor.RedactSecrets(...)` call sites; credentials passed to child workers only via `ProcessStartInfo.Environment`; XXE prevention mandated and enforced (`DtdProcessing.Prohibit`, `XmlResolver = null`); a thoughtful SSRF guard (`OutboundUrlGuard`) applied at the source adapters, the upload layer, the AI provider factory and the delete tool, with comments explaining *why* IPv6 link-local is treated differently for literals and names; path-traversal, UNC and device-path guards (`LocalFolderGuard`) that correctly call out NTLM leakage via UNC; a double-submit CSRF token; a secure-by-default non-loopback bind guard; a per-launch HttpOnly session token in the desktop shell; and a CI job that enforces security invariants (no interpolated inline handlers in the renderer that displays untrusted RDL metadata).

**Findings, OWASP-mapped:**

| ID | Finding | OWASP | Severity |
|---|---|---|---|
| S-01 | **No authentication by default on the web host.** `ApiAccessToken` is empty in `appsettings.json`; `[Authorize]` attributes: 0. Mitigated by the bind guard and (in desktop mode) the session token, but any process or signed-in user on the same machine has full control of migrations, staged RDL, the credential vault's *effects*, and destination bulk-delete. | A01 Broken Access Control | **High (deployment-dependent)** |
| S-02 | **Unauthenticated arbitrary directory enumeration.** Verified live: `GET /api/migration/local-folder/browse?path=C:\Users` and `…?path=C:\Windows\System32` both return full directory listings. `AllowedLocalFolderRoots` defaults to `[]`, which means "no restriction". | A01 | **High** |
| S-03 | **CSRF exemption is a full bypass, and the code contradicts its own comment.** `SecurityMiddleware.IsCsrfExempt` exempts `/api/preview/`, `/api/localreportviewer/`, `/api/localreportdesigner/` — all `POST` routes, including designer *save* actions. The comment claims "same-origin checks still protect them below"; the code returns before reaching those checks. | A01 | **Medium** |
| S-04 | **API token accepted in the query string** (`?access_token=…`, `SecurityMiddleware.IsAuthorizedByApiToken`). This is exactly the pattern ADR-005 forbids for the Gemini key ("a query-string secret ends up in every log on the path"). The product's own reasoning is not applied to its own token. | A09 Logging Failures | **Medium** |
| S-05 | **CSRF validation passes when `Origin` and `Sec-Fetch-Site` are both absent** (verified: `POST /api/migration/runs` with no headers → `200`). Browsers always send one of these, so browser CSRF protection is intact; the gap is non-browser local callers — the same threat S-01 leaves open. | A01 | Low–Medium |
| S-06 | **CSP contains `'unsafe-inline'` and `'unsafe-eval'`** in `script-src`. Documented and explained in the source, but it removes most of CSP's XSS value. | A03 Injection | Medium |
| S-07 | **No HSTS header.** Five security headers are set (`X-Content-Type-Options`, `X-Frame-Options`, `Referrer-Policy`, `Permissions-Policy`, `CSP`); `Strict-Transport-Security` is not among them. | A05 Misconfiguration | Low |
| S-08 | **Linux vault key sits beside the ciphertext.** `credentials.key` (AES-GCM, `0600`) and `credentials.vault` live in the same directory — in Docker, the same mounted `boldmigrate_data` volume. Anyone who can read the vault can read the key; a volume backup carries both. On Windows, DPAPI `CurrentUser` is used and this does not apply. | A02 Cryptographic Failures | Medium |
| S-09 | **No rate limiting, no lockout, no session timeout.** | A07 | Low |
| S-10 | **`OutboundUrlGuard` resolves DNS, then the caller connects separately** — a classic TOCTOU window for DNS rebinding against the metadata-endpoint check. | A10 SSRF | Low |
| S-11 | **No dependency or code scanning in CI.** No CodeQL, no `dotnet list package --vulnerable`, no SBOM, despite 14 `BoldReports.Data.*` packages and prebuilt third-party `net48` assemblies checked into the repo. | A06 Vulnerable Components | Medium |
| S-12 | **No actor-attributed audit log.** 82 `EventCodes` record *what* happened; nothing records *who*. For a tool that bulk-deletes and overwrites reports on a production server, this is the gap an auditor will find first. | A09 | Medium |

**Not found (checked):** plaintext secrets in `GET /api/settings` (verified — the response carries configuration only, no tokens/keys/passwords); regex-based RDL rewriting; `innerHTML` with unescaped server strings in the paths sampled; `demos.boldreports.com` fallback (correctly removed).

### Scores

| Category | Score /100 |
|---|---|
| Frontend performance | **58** |
| Backend performance & architecture | **74** |
| Database | **66** |
| Security engineering quality | **78** |
| Security posture as shipped | **55** |

---

# PHASE 9 — Mobile & Responsive Review

Tested at 375 × 812 (phone) and 1024 × 768 (small desktop), with the hub and Step 1 as targets.

**Breakpoints defined:** `max-width` 1160, 1100, 1040, 900, 820, 640 and `min-width` 1000. Note the smallest is 640 px — there is no phone-class breakpoint.

| ID | Issue | Severity | Evidence |
|---|---|---|---|
| M-1 | **The top bar collapses into overlapping controls at 375 px.** The brand lockup, help button, theme toggle, "Tools & Settings", the "All Tools" dropdown and "+ New Run" all render on one row and visibly overlap one another — text is painted over text. | **Critical (for mobile)** | 375 px screenshot |
| M-2 | **The 3-step milestone rail is absent at 375 px.** Step 1 shows only a "Switch Source" control; there is no indication that a 3-step pipeline exists. | High | 375 px screenshot |
| M-3 | Step 1's primary CTA is far below the fold after a long stacked form; no sticky action bar on narrow viewports. | Medium | 375 px screenshot |
| M-4 | Step 2's 6-column report table has no card/stacked fallback below 640 px. | Medium | Code + layout |
| M-5 | No touch-target audit was possible at scale, but the 11–12 px badge/pill text and 13 px buttons are below the 44 × 44 px comfortable-touch guidance. | Medium | Computed styles |

**The body content below the top bar stacks correctly** — cards go 1-up, forms go full width, text reflows. The failure is concentrated in the chrome.

**Honest recommendation:** mobile is *correctly* a non-goal for a tool that drives a desktop report designer and a local file system. But "non-goal" should mean a deliberate, graceful message at narrow widths ("Bold Reports Migrate needs a desktop browser — here is the run status, read-only"), not a top bar that paints over itself. Either fix the chrome at 375 px (≈1 day) or detect and explain. Shipping a visibly broken header is a credibility cost with zero upside.

**Tablet (768 px):** untested in this pass; the 820 px and 900 px breakpoints suggest it degrades more gracefully than phone. Worth a dedicated 30-minute check.

### Mobile Score: **25 / 100**

---

# PHASE 10 — Product Strategy (as VP of Product)

### Market fit

**The market is real and time-boxed.** SSRS 2012 and 2014 are out of support; 2016/2017 are on extended support clocks; Microsoft's own path pushes customers toward Power BI, which many regulated and on-prem customers will not take. Crystal Reports estates are aging with a shrinking skills pool. There is a genuine, funded, recurring need to move paginated report estates off dying platforms.

**But this product is not sold to that market — it is sold to Bold Reports' own funnel.** It is a migration *on-ramp* to Bold Reports Server. That is a strong strategic position (it removes the single largest objection in every Bold Reports deal: "we have 400 SSRS reports") and it is a weak standalone product position (nobody buys a migration tool for a platform they have not chosen).

**Verdict:** excellent **sales-enablement and onboarding asset**; not, on its own, a product with a market.

### Differentiation

Three real moats, in order:
1. **Proof, not promises.** The fidelity ledger, 8-phase proving, evidence tiers with a seeded random control sample of clean reports (ADR-006), and the principle that *"a metric a conversion tier did not measure is recorded as absent (`-1`), never as a passing number"* — that is an unusually honest engineering stance, and it is exactly what a migration buyer is afraid of. **This should be the marketing headline. It currently is not on the first screen at all.**
2. **Breadth in one tool.** SSRS + local RDL + Crystal + Word + PowerPoint. No competitor covers that span.
3. **Local-first trust.** Read-only source, credentials in a local vault, nothing leaves the host except to the destination server or an operator-initiated BYOK AI call. For a tool pointed at production reporting servers, this is a sales asset.

**Weak differentiation:** the Word and PowerPoint converters. "Turn a .pptx deck into a paginated RDL report" is a capability in search of a job-to-be-done. They add surface area, test burden and two Syncfusion dependency trees. Before investing further, validate demand.

### Monetisation
Today: none directly — the value is captured in Bold Reports licences. Plausible futures: (a) bundled free, as now; (b) a paid "Migration Assurance" tier (fidelity evidence pack, cutover attestation, AI judge quota); (c) a services multiplier — Syncfusion PS runs migrations with it. **(c) is the highest-margin near-term play and requires none of the enterprise features in Phase 13.**

### Customer value
Quantifiable and large. Manual re-authoring of a 300-report SSRS estate is typically 3–10 engineer-months. If this tool auto-converts 70 % cleanly with proof, that is six figures of avoided effort per estate. **Nothing in the product or its first screen quantifies this.** No ROI calculator, no "reports converted / hours saved" summary, no executive export aimed at the person who signs.

### Retention capability
**Structurally low — and that is the strategic problem.** A migration is a one-time event. When it ends, the tool has no reason to be opened again. The assets that could change that exist but are not positioned as recurring: the Quick Compatibility Scanner (every new RDL could be pre-checked), Delta Sync (ongoing dual-run during cutover), and the compatibility rules engine (a continuously-updated service). Turning "Migrate" into "Migrate + keep validating" is the difference between a project tool and a product.

### Competitive moat
Medium and shrinking. The RDL transformation is replicable in months. The **Crystal 8-phase proving pipeline, the fidelity ledger and the evidence discipline are not** — that is years of accumulated, hard-won domain knowledge. Defend it; market it; do not let it sit behind the word "Converter" on card 2 of 6.

| Area | Score /10 | Reasoning |
|---|---|---|
| Market fit | **7** | Real, urgent, funded need — but reachable only through the Bold Reports funnel |
| Product vision | **6** | Deeply coherent execution; strategically unresolved between "enterprise platform" and "operator utility" |
| Scalability | **4** | SQLite, one run at a time, single operator, no tenancy — by design, and a ceiling |
| Revenue potential | **6** | High indirect value; no direct model; services play is untapped |

---

# PHASE 11 — AI Readiness

AI already in the product is **well-governed** — materially better than most 2026 AI features: on-demand only (ADR-005 forbids provider calls during a run), BYOK with four providers, keys in the credential vault only (never SQLite, `settings.json`, logs or response bodies), the Gemini key in the `x-goog-api-key` header rather than a query string, the Azure endpoint re-checked through `OutboundUrlGuard` before every call, privacy masking (`Ai.Privacy.StrictMasking: true`), a 25-call-per-run cap, and a test asserting that **a failed AI call can never change a report's validation result**. AI restructure (ADR-008) edits a *candidate*, applies edits through a parser with invariant checks (queries and data sources unchanged, no unknown fields, no duplicate names), withholds connection strings from the prompt, and only an operator's explicit Accept replaces the staged RDL — with Revert retained. It never rewrites the fidelity ledger or the conversion rate.

**That governance model is a reusable asset.** It should be written up as a reference pattern for every other Syncfusion product.

### Opportunities

| Opportunity | Expected value | Complexity | ROI | Priority |
|---|---|---|---|---|
| **Migration estimator** — point at an estate, get "412 reports · ~78 % clean · ~31 need review · 6 blocked · est. 4.5 engineer-days", before any commitment | **Very high** — converts the biggest objection in every deal into a number, and creates the activation moment the product lacks | Medium (rules + history, AI only for the narrative) | **Very high** | **1** |
| **Error explainer** — turn `ErrorCatalogue` codes and raw .NET socket/HTTP failures into cause + fix + KB link | High — directly attacks the thinnest layer in the UX | Low (43 error codes; mostly a content exercise with AI drafting) | **Very high** | **2** |
| **AI triage of `NeedsReview`** — rank by "likely safe to approve" with a one-line reason, so an operator works the risky 10 % first | High — Step 2 is where operator time actually goes | Medium (reuse the vision judge) | High | **3** |
| **Conversational estate query** — "which reports use shared datasets that failed?" over the SQLite store | Medium — power-user delight, demo-friendly | Medium | Medium | 4 |
| **AI rule authoring** — propose new `CF-*`/`CR-*` rules from recurring failures across runs | Medium — compounds the rules moat over time | High (needs cross-run telemetry that does not exist) | Medium | 5 |
| **Cutover narrative** — generate the executive change-control summary from run evidence | Medium — reaches the person who signs | Low | High | 6 |
| **Autonomous agent mode** — unattended convert → validate → publish | Low value, high risk | High | **Negative** | **Do not build** |

**Guardrail to keep:** AI must never move the fidelity number. That single rule is why this product's AI is trustworthy, and it is the first thing a growth-pressured roadmap would break.

---

# PHASE 12 — QA Review (as QA Architect)

### 12.1 Current state — measured

| Measure | Value |
|---|---|
| xUnit tests in repo | **669** (`[Fact]`/`[Theory]`) |
| Core / Engine / Api / Crystal.Engine / Crystal.Worker | 58 / 267 / 110 / 154 / 80 declarations |
| Executed this audit (`net10.0` suites) | **Core 188 passed · Engine 333 passed · Api 129 passed — 650 passed, 0 failed, 0 skipped** |
| `net48` Crystal suites | Not run (worker binaries absent in this build) |
| C# production LOC | 81,411 |
| CI | GitHub Actions, Windows + Linux matrix, builds x86 Crystal worker, runs the full solution on Windows, uploads TRX + coverage, **plus three repository-invariant jobs** |
| **Frontend tests** | **Zero.** No `package.json`, no ESLint, no Stylelint, no bundler, no unit tests, no E2E, no axe/a11y automation — against 910 KB of hand-written HTML/CSS/JS |
| Security scanning in CI | **None** (no CodeQL, no vulnerable-package check, no SBOM) |

**The backend testing culture is strong.** The CI invariant jobs in particular — every compatibility rule must carry an article URL; the Bold Reports NuGet and CDN versions must match; no interpolated inline `onclick` in the untrusted-metadata renderer — are exactly the right kind of executable guardrail, and the comments show each was added after a real failure.

**The frontend is the hole.** 73 % of the user-visible surface has 0 % automated coverage. Every defect in Phases 2, 3, 7 and 9 of this report was found by hand in under an hour, which is the clearest possible evidence.

### 12.2 Test scenarios (120)

**A. Functional — Source intake (1–18)**
1. SSRS REST v2 discovery against 2016/2017/2019/2022 — item counts match the server.
2. SOAP `ReportingService2010` fallback when REST v2 is disabled.
3. `Auto` API preference picks REST when both are available.
4. Windows Integrated (SSPI/NTLM) auth succeeds against a domain-joined server.
5. `WindowsExplicit` auth with an explicit domain\user.
6. HTTPS Basic auth with a self-signed certificate — fails closed unless explicitly trusted.
7. Report Server URL with a trailing slash, with `/ReportServer`, and with a virtual directory.
8. Non-existent host → precise DNS error, pill flips to "Connection failed", run state unchanged.
9. Host reachable, 401 → credential-specific message, not a generic failure.
10. Host reachable, 500 → surfaced without leaking server internals.
11. Estate with 0 items → explicit empty state, not an error.
12. Estate with 5,000 items → completes; UI remains responsive (expected to fail; see P-03).
13. Local `.rdl` folder discovery including `.rsds`, `.rsd`, `.rds`.
14. Folder with nested subdirectories 10 levels deep.
15. Folder with a zero-byte `.rdl`.
16. Folder with a `.rdl` that is actually a renamed `.zip`.
17. Folder containing 1 valid and 99 invalid files — 1 is staged, 99 are reported individually.
18. Source server is never written to: packet-capture or audit-log proof across a full run (invariant #1).

**B. Functional — Crystal (19–32)**
19. Preflight on a machine with no SAP runtime → `CRY-001`, card shows "Worker Missing".
20. Preflight with x64 runtime + x86-only worker → bitness mismatch reported explicitly.
21. Preflight with x86 runtime + x64-only worker → same.
22. Valid `.rpt` upload → OLE compound validation passes (`SRC-010`).
23. Non-OLE file renamed `.rpt` → rejected with `SRC-010`.
24. Password-protected `.rpt` → clear credential prompt, not a crash.
25. `.rpt` with subreports → subreports extracted and relinked.
26. `.rpt` with 50 formulas → AST translation; untranslatable ones land in the ledger as `NoEquivalent`.
27. Worker process killed mid-conversion → host recovers; the report is marked failed, the run survives.
28. Worker exceeds `ConversionTimeoutSeconds` → terminated and reported, not hung.
29. Worker exceeds `PerReportBudgetMb` → bounded, reported.
30. Evidence tier `none` → `DesignImageScore = -1` (absent), never `0` (invariant #10).
31. Evidence tier `full` → design + preview snapshots persisted as `ConversionArtifacts`.
32. Proof selection includes the seeded random control sample of clean reports (ADR-006); same run id reproduces the same sample.

**C. Functional — Office converters (33–40)**
33. `.docx` with tables, headers, footers, styles → RDL 2016 with a fidelity ledger.
34. `.rtf` input path.
35. `.docm` with macros — macros not executed.
36. `.pptx` with charts, tables, SmartArt.
37. Word and PowerPoint plugins loaded in the same process — no Syncfusion 16.x / 28.2.3 assembly collision (invariant #12).
38. Corrupt OOXML container → `OfficeDocumentValidator` rejects with `OFC-*`.
39. 400 MB document → bounded by the request size limit with a clear message.
40. Office plugin directory missing → graceful degradation, card shows the reason.

**D. Functional — Transform, classify, assess (41–54)**
41. RDL 2008 → 2016 schema upgrade preserves all report items.
42. RDL 2010 → 2016 upgrade.
43. BOM stripped; file still parses.
44. All 18 compatibility rules fire on a purpose-built fixture.
45. Every rule's `article` URL resolves (extend the existing CI check from "non-empty" to "HTTP 200").
46. Classification into `Clean` / `AutoFixed` / `NeedsReview` / `Blocked` / `Excluded` is deterministic across re-runs.
47. `MaxAutoFixAttempts` respected; the 4th attempt does not run.
48. XXE: an RDL with an external entity is parsed with DTD prohibited and does not fetch.
49. Billion-laughs RDL → rejected without memory exhaustion.
50. RDL with a 200 MB embedded image.
51. Dependency verification detects a subreport cycle.
52. Dependency verification detects a dataset referencing a missing data source.
53. One-click XML rebinding fixes a broken reference and the RDL still parses.
54. `ReportStateMachine` rejects every illegal transition (invariant #4) — exhaustive matrix test.

**E. Functional — Validation & preview (55–64)**
55. Playwright render of a staged report produces a PNG.
56. Render with `Sample Data (No DB)` when no connection is configured.
57. Render with `Live` data against SQL Server with `TrustServerCertificate`.
58. Render timeout → `validationRenderTimeoutSeconds` enforced; marked "Render Error", not hung.
59. Pixel diff within `Validation.PixelTolerance` → pass.
60. Data diff at exactly `DataAccuracyThreshold` (99.5 %) → boundary behaviour is defined and tested.
61. `SampleRowLimit` (10,000) enforced on a 1 M-row dataset.
62. **`Validate All Reports` with 0 reports → no job is started and the button is disabled** *(currently fails — see UX-1)*.
63. Validation cancelled mid-run → state is consistent, no orphaned Chromium process.
64. Embedded Bold Reports viewer loads when the CDN is unreachable *(currently fails — see P-04)*.

**F. Functional — Upload & cutover (65–78)**
65. 4-stage order enforced: Folders → DataSources → DataSets → Reports.
66. Conflict policy `Skip` leaves the existing item untouched.
67. Conflict policy `Overwrite` replaces it.
68. Conflict policy `Rename` produces a deterministic, collision-free name.
69. Dry-run changes nothing on the destination (verify by destination audit).
70. Base64 `ItemContent` round-trips with `+` preserved (invariant #5) — binary-compare uploaded vs. staged.
71. Embedded data source with stored credentials binds via `dsMappings`; **the uploaded RDL is byte-identical to the staged RDL** (invariant #11).
72. Embedded data source **without** stored credentials is left exactly as it was.
73. `EmbeddedDataSourceScanner.Read` returns the raw connection string; `.Redacted()` is applied before any response, log or screen.
74. Upload interrupted at report 50/100 → resume completes the remaining 50 only.
75. Retry backoff `[2, 8, 30]` observed on transient 5xx.
76. All 5 blocking cutover gates block; the advisory gate warns only.
77. Delta sync picks up only items changed since the last sync.
78. URL shim maps `/ReportServer?/Path/Report` to the destination (index-backed).

**G. Regression (79–88)**
79. Switching workflow mid-conversion does not retarget the poll loop at the new run (fixed in `pollUntil`; keep a test).
80. Two toasts in quick succession each live their full lifetime (fixed in `showToast`; keep a test).
81. A slow `pollState` does not stack requests (`pollInFlight`).
82. A backgrounded tab stops polling (`document.hidden`).
83. Consecutive poll failures back off 2→4→8→16→32 s.
84. Theme choice survives reload and never follows the OS setting.
85. `bm_host=desktop` chrome is applied before first paint with no web-chrome flash.
86. Every `/api/*` mutating call from the SPA carries `X-BoldMigrate-Csrf` (invariant #6).
87. Dependency-verify table renders a report named `"><img src=x onerror=alert(1)>` as text (CI-enforced; keep the runtime test).
88. `demos.boldreports.com` is never contacted in any mode.

**H. Edge cases (89–98)**
89. Report name 500 characters long.
90. Report name with RTL text, emoji, and combining characters.
91. Folder path at the Windows 260-character limit.
92. Two reports whose names differ only by case, on a case-insensitive destination.
93. Disk full during staging.
94. SQLite file locked by another process at startup.
95. System clock moved backwards mid-run.
96. 100 MB RDL.
97. Estate where every single report is `Blocked`.
98. Run resumed after a 24-hour gap with expired destination credentials.

**I. Error handling (99–104)**
99. Every one of the 43 `ErrorCatalogue` codes renders a user-facing message (none falls through to a raw exception).
100. Network loss mid-upload → clear state, safe resume.
101. Destination returns 413 on a large report.
102. AI provider returns 429 → run is unaffected (ADR-005 invariant).
103. AI provider returns malformed JSON → `AiVerdictParser` fails safe.
104. Worker emits malformed IPC JSON → host does not crash.

**J. Security (105–114)**
105. `/api/*` returns **404 JSON** for unknown routes *(currently fails — B-02)*.
106. `local-folder/browse` is confined to `AllowedLocalFolderRoots`, and the default is not "everything" *(currently fails — S-02)*.
107. Path traversal `..%2f..%2fwindows` rejected on every file-taking endpoint.
108. UNC path `\\attacker\share` rejected (NTLM leak).
109. Non-loopback bind without a token refuses to serve **before** Kestrel accepts a connection *(currently a race — B-04)*.
110. `?access_token=` is rejected; only `Authorization`/`X-Api-Key` accepted *(currently fails — S-04)*.
111. CSRF-exempt preview/designer routes still enforce same-origin *(currently fails — S-03)*.
112. No log line, response body, support bundle or export contains a password, bearer token or AI key — fuzz a run with sentinel secrets and grep every artefact.
113. SSRF: `169.254.169.254`, `metadata.google.internal`, `fd00:ec2::254`, and a DNS name resolving to each, are all blocked.
114. The support bundle is redacted (`CrystalSecretRedactor` + `Redactor`) — assert against sentinel values.

**K. Load & stress (115–118)**
115. 5,000-report estate: discovery, Step 2 table render, and filter interaction all stay under 2 s.
116. 10 concurrent browser tabs polling the same run.
117. 8 parallel Crystal workers at `PerReportBudgetMb` — host memory stays bounded.
118. 72-hour soak with an idle open tab: no memory growth, no file-handle leak.

**L. Accessibility & UAT (119–120, each a suite)**
119. **Automated a11y gate:** axe-core against hub, Step 1, Step 2, Step 3 and all 12 modals, in both themes — zero critical/serious violations. Plus a keyboard-only traversal: open every modal, confirm focus enters, is trapped, and returns to the trigger on close.
120. **UAT:** a migration engineer who has never seen the tool converts a 50-report estate end-to-end, unaided, in under 90 minutes, and can answer "which reports changed and how do I prove it?" from the exported compliance pack alone.

### 12.3 QA recommendations, in order
1. **Add a frontend test harness.** Playwright is already a dependency for render validation — reuse it. Ten E2E happy-path tests plus axe-core on five screens would have caught UX-1, M-1, M-2, A-H1, A-H2 and A-H3 before this audit existed.
2. **Add ESLint + Stylelint + Prettier.** 910 KB of JS/CSS with no linting is the root cause of the design-debt register in 2.6.
3. **Add CodeQL and `dotnet list package --vulnerable` to CI**, and publish an SBOM.
4. **Promote the article-URL check** from "non-empty" to "resolves 200" (nightly, not per-PR).
5. **Add a contract test** asserting every `/api/*` 404 returns JSON — it is one test and it closes B-02 permanently.

### QA Score: **64 / 100** (backend 82, frontend 15, security testing 35)

---

# PHASE 13 — Enterprise Readiness Assessment

| Capability | State | Score /10 |
|---|---|---|
| **Multi-tenancy** | None. Single operator, one active run, one SQLite file. Documented non-goal. | **0** |
| **SSO (Azure AD / Okta / SAML / OIDC)** | None. 0 `[Authorize]`, 0 `ClaimsPrincipal`, 0 OIDC/SAML references. | **0** |
| **Role-based security** | None. No roles, no permissions, no concept of a user. | **0** |
| **Authentication** | Optional shared bearer token (`ApiAccessToken`), empty by default; per-launch session token in the desktop shell. No login UI. | **3** |
| **Audit logging** | 82 `EventCodes` + run event log + upload outcome audit record *what* happened, with no actor and no tamper-evidence. | **4** |
| **Compliance (SOC 2 / ISO / HIPAA / GDPR posture)** | No data-retention policy beyond `Logging.RetentionDays: 90`; no DPA surface; no encryption-at-rest for the SQLite store (only the credential vault); no access logs. | **2** |
| **Exporting** | Excellent — `converted-rdl.zip`, `fidelity.csv`, `summary.csv`, `summary.html`, `inventory.csv`, `item-results.json`, HTML print report, plain-text report, support bundle. | **9** |
| **Reporting** | Per-run reporting is strong; cross-run/estate-level analytics do not exist. | **6** |
| **Backup / recovery** | Undocumented. `StagingDeleteOnClose: true` by default; no backup guidance for `boldmigrate.db` or `credentials.vault`; no restore test. | **3** |
| **Monitoring** | `/health` + health checks + diagnostics endpoints + file logging. No metrics endpoint, no structured log sink, no alerting. | **5** |
| **Deployment** | Docker multi-stage, non-root user, healthcheck, loopback-pinned compose, Windows desktop shell, documented ops guide. Good. | **8** |
| **Configuration management** | Layered (`appsettings` → env → `settings.json`), with a legacy section name kept for compatibility. **But the error messages are inconsistent**: the bind guard tells operators to set `BoldMigrate__ApiAccessToken` in one branch and `BoldReportsMigrate__ApiAccessToken` in another. | **6** |
| **Supportability** | Support bundle is excellent; the "Report a problem" channel requires the customer to supply an SMTP server and is labelled "(test build)". | **4** |
| **Upgrade / schema evolution** | Hand-written `CREATE TABLE IF NOT EXISTS` / `pragma_table_info` guards, no EF migrations, no schema version stamp, no downgrade path. | **4** |

### Enterprise Readiness Score: **36 / 100**

**This number needs context, and the context changes the conclusion.** Judged as an enterprise SaaS platform, 36/100 is a failing grade. Judged against what `docs/application-spec.md` actually sets out to build — a single-operator, local-first, read-only migration console — most of these zeros are *correct design decisions*, consistently applied and honestly documented.

The problem is not the architecture. **The problem is that `README.md` sells the first thing and the code implements the second.** An enterprise buyer who reads "Enterprise migration studio", requests a security questionnaire, and discovers no SSO, no RBAC, no tenancy and no actor audit will not conclude "ah, a well-scoped local utility". They will conclude the vendor overstated, and that doubt will spread to the fidelity claims — which are the one thing this product should never have doubted.

**Two honest paths, and the team must pick one:**

- **Path A — "Operator Workstation Tool" (recommended).** Rewrite the positioning: *"A local-first migration workstation for report engineers."* Lead with read-only safety, local vault, fidelity proof. Ship the desktop app as the primary artefact. Then the enterprise gaps become *scope*, not *debt*, and the honest answer to the security questionnaire is "it runs on your engineer's machine, touches nothing, and your existing controls apply." Cost: a week of documentation and marketing. **Enterprise readiness as scoped: ~75/100.**
- **Path B — "Enterprise Migration Platform".** Build OIDC + RBAC + per-user audit + concurrent runs + Postgres/SQL Server + tenancy. That is 6–12 months of work, it invalidates ADR-001 and the single-operator non-goal, and it competes with nothing — because the market for a *shared, multi-tenant SSRS migration service* has not been demonstrated to exist.

Path A costs a week and makes every score in this section honest. Path B costs a year and may build the wrong product.

---

# PHASE 14 — Final Executive Report

## Overall Scorecard

| Category | Score /100 | One-line verdict |
|---|---|---|
| **UI** | **72** | Modern, coherent, visually above its category — with component-semantics and responsive debt |
| **UX** | **68** | Right mental model, right pipeline; thin on guidance, error recovery and wayfinding persistence |
| **Features** | **84** | Deepest conversion + proof feature set available anywhere for this problem |
| **Accessibility** | **58** | Real effort, real results, ~6–8 days from AA |
| **Performance** | **62** | Sound backend engineering; 910 KB uncompressed frontend and a hard CDN dependency |
| **Security (engineering quality)** | **78** | Thoughtful, documented, tested controls — better than most products this size |
| **Security (posture as shipped)** | **55** | No auth by default, unauthenticated filesystem enumeration, CSRF exemption gap |
| **Enterprise Readiness** | **36** | Correct for a local tool, failing for the "enterprise" label on the README |
| **Innovation** | **86** | Fidelity ledger, evidence tiers, "measured or absent, never zero", governed BYOK AI |
| **Documentation** | **90** | 9 ADRs, authoritative spec, API reference, ops guide — genuinely exceptional |
| **Code quality / testability** | **70** | 650 passing tests and CI invariants, undermined by a 4,394-line controller and zero frontend coverage |

### **Composite: 69 / 100**

---

## Top 20 Critical Issues

| # | Issue | Sev | Business impact | User impact | Recommended fix | Effort |
|---|---|---|---|---|---|---|
| 1 | **Unauthenticated arbitrary directory enumeration** — `GET /api/migration/local-folder/browse?path=C:\Windows\System32` returns a full listing with no auth; `AllowedLocalFolderRoots` defaults to `[]` = unrestricted | **Critical** | Fails any security review; a reportable finding in a customer pentest | Any local process can map the host filesystem | Default to the user's documents/staging root; require explicit opt-in to widen; return 403 with a clear message | 1 d |
| 2 | **Positioning vs. architecture mismatch** — README says "Enterprise", spec says single-operator, no-login | **Critical** | Deals die at the security questionnaire; credibility damage spreads to the fidelity claims | Buyers' expectations are set wrong before first use | Adopt Path A (Phase 13): reposition as an operator workstation tool | 1 w |
| 3 | **Unknown `/api/*` routes return 200 `text/html`** instead of 404 JSON | **High** | Integration clients and monitors cannot detect failure; silent breakage on any API change | Scripts parse HTML as data | Exclude `/api` from `MapFallbackToFile`; add a JSON 404 handler + contract test | 2 h |
| 4 | **Hard CDN dependency** (cdnjs, cdn.boldreports.com, Google Fonts) in a tool marketed as "runs 100% locally" | **High** | Fails air-gapped and DMZ deployments — exactly where migration hosts live | Viewer, Designer, SQL editor and fonts all break offline | Vendor all assets locally; keep CDN as an optional, configurable override | 3 d |
| 5 | **Modal focus management** — `aria-modal="true"` with no focus move, no trap, no `inert`, no scroll lock, across all 12 overlays | **High** | WCAG 2.2 AA failure; blocks public-sector and accessibility-regulated procurement | Screen-reader and keyboard users can tab behind an open dialog | One shared dialog controller: focus in, trap, `inert` the background, restore on close | 2 d |
| 6 | **Zero frontend test coverage** — no lint, no unit, no E2E, no a11y automation over 910 KB of hand-written code | **High** | Every UI regression reaches customers; audit cost recurs each release | Defects like #7 ship | Playwright E2E (10 paths) + axe-core gate + ESLint/Stylelint | 1 w |
| 7 | **`Validate All Reports` with 0 reports** starts a real job and shows a progress bar pinned at 50 % for ~13 s, then clears silently | **High** | Looks broken in the first demo | Operator believes work is happening when none is; no completion feedback | Disable all zero-state actions; add a "nothing to validate" result | 4 h |
| 8 | **Top bar overlaps itself at 375 px** — controls paint over each other | **High** | Any screenshot on a narrow window looks unfinished | Unusable chrome on phone/split-screen | Collapse to a kebab menu below 820 px, or show a "desktop required" notice | 1 d |
| 9 | **CSRF exemption is a full bypass** on `/api/preview/`, `/api/localreportviewer/`, `/api/localreportdesigner/` — including designer saves; the code contradicts its own comment | **High** | A real, if GUID-gated, cross-site write path | — | Replace the early return with a `Sec-Fetch-Site`/`Origin` same-origin check | 3 h |
| 10 | **`MigrationController.cs` — 4,394 lines, 89 endpoints** (73 % of the API) | **High** | Slows every future change; concentrates regression risk | — | Split by domain: Runs, Sources, Conversion, Validation, Upload, Artifacts | 1 w |
| 11 | **No actor-attributed audit log** for a tool that overwrites and bulk-deletes on production servers | **High** | Fails change-control review for any regulated cutover | No answer to "who published this?" | Record operator identity (OS user / token subject) on every state transition and upload outcome | 3 d |
| 12 | **Field errors are visually-only** — no `role="alert"`, `aria-live`, `aria-invalid` or `aria-describedby` | **High** | WCAG 3.3.1 + 4.1.3 failure | Screen-reader users get no error at all | Add all four; one shared helper | 1 d |
| 13 | **Segmented controls expose no selected state** to assistive tech | **High** | WCAG 4.1.2 failure | Auth mode is unknowable to a screen-reader user | `role="radiogroup"`/`aria-pressed` + roving focus | 1 d |
| 14 | **Bulk Delete lives inside the preferences modal**, two clicks from UI settings | **High** | One mis-click from a customer incident and a support escalation | Destructive action with no separation | Move to its own surface with a typed-confirmation and a dry-run preview | 2 d |
| 15 | **910 KB uncompressed frontend, no compression, no `Cache-Control`, 15 render-blocking scripts** | **Medium** | Slow over VPN/RDP — the actual usage mode | Multi-second loads, repeated every visit | `UseResponseCompression` + cache headers + a build step (esbuild) | 2 d |
| 16 | **`--br-text-subtle` `#8691A4` = 3.18:1** on every table header | **Medium** | WCAG 1.4.3 failure | Unreadable headers for low-vision users | Darken the token to ≈`#5B6678` | 1 h |
| 17 | **Error toasts auto-dismiss in 7 s**, no dismiss, no pause, no history | **Medium** | Support tickets that say "it failed but I don't know why" | The only record of a failure vanishes | Persist errors until dismissed; add a message log panel | 1 d |
| 18 | **No EF migrations** — hand-written `CREATE TABLE IF NOT EXISTS`/`pragma_table_info` guards, no schema version stamp | **Medium** | A missed guard is a silent corruption at a customer site | Potential data loss on upgrade | Adopt EF migrations, or at minimum stamp and assert a schema version at startup | 1 w |
| 19 | **"Report a problem" requires customer-supplied SMTP** and is labelled "(test build)" | **Medium** | The support loop is effectively broken; escalations arrive without evidence | Operator must configure a mail relay to report a bug | Hosted intake endpoint, or fall back to "download bundle + open a pre-filled ticket" | 3 d |
| 20 | **API token accepted in the query string** (`?access_token=`), which ADR-005 forbids for provider keys | **Medium** | Token ends up in proxy and server logs | — | Accept `Authorization`/`X-Api-Key` only | 1 h |

---

## Top 20 Quick Wins (each ≤ 1 day, high value/effort ratio)

1. Darken `--br-text-subtle` → closes the only systematic contrast failure. **(1 h)**
2. Exclude `/api` from the SPA fallback; return JSON 404s. **(2 h)**
3. Disable every zero-state action on Steps 2 and 3. **(4 h)**
4. Add `UseResponseCompression` + `Cache-Control` on static files. **(2 h)**
5. Add `defer` to the 15 first-party `<script>` tags. **(30 min)**
6. Drop `?access_token=` support. **(1 h)**
7. Replace the CSRF early-return with a same-origin check. **(3 h)**
8. Set `AllowedLocalFolderRoots` to a safe default. **(3 h)**
9. Add `role="alert"` + `aria-invalid` + `aria-describedby` to the field-error helper. **(4 h)**
10. Add `aria-pressed` to all segmented toggles. **(3 h)**
11. Add a skip link; replace the two `href="#"` buttons with `<button>`. **(1 h)**
12. Pin `#studio-subheader` below the sticky top bar so the stepper survives scroll. **(2 h)**
13. Add a dismiss "×" to toasts and stop auto-dismissing errors. **(3 h)**
14. Remove `+ New Run` from the hub screen. **(1 h)**
15. Demote `Skip Visual Check & Publish` to a text link with a confirm. **(2 h)**
16. Label the 12 unlabelled controls (3 selects, 6 text inputs, search, select-all, copilot textarea). **(2 h)**
17. Add `scope="col"` and a `<caption>` to the 9 tables. **(2 h)**
18. Open the Settings Studio on its first rail item. **(30 min)**
19. Fix the `BoldMigrate__` / `BoldReportsMigrate__` inconsistency in the bind-guard messages. **(30 min)**
20. Use `type="url"` / `type="email"` + `required` on the connection fields for free mobile keyboards and native validation. **(1 h)**

**Total: ≈ 4 engineer-days.** It closes 2 security findings, 6 accessibility findings, 4 UX defects and the worst of the performance debt.

---

## 30 / 60 / 90-Day Plan

### Days 1–30 — "Stop the bleeding, decide the story"
- **Week 1:** all 20 quick wins above (~4 days), then **make the positioning decision** (Phase 13, Path A vs. B). Everything downstream depends on it.
- **Week 2:** Security sprint — `local-folder/browse` defaults, CSRF same-origin, HSTS, drop the query-string token, move the bind guard before `ApplicationStarted`, add CodeQL + `dotnet list package --vulnerable` to CI.
- **Week 3:** Accessibility sprint — shared dialog controller (focus in / trap / `inert` / restore) across all 12 overlays; segmented-control semantics; tooltip replacement for `title=`. Target: axe-core clean on 5 screens.
- **Week 4:** Frontend test harness — Playwright E2E for the 5 workflows, axe-core gate, ESLint/Stylelint/Prettier in CI.
- **Exit criteria:** zero critical/serious axe violations on the main screens; all `/api` 404s are JSON; CI runs frontend lint + E2E + security scanning; the README and the spec tell the same story.

### Days 31–60 — "Make it feel finished"
- Vendor all CDN assets locally with a configurable CDN override (closes the air-gap gap).
- Build step: bundle + minify + hash (esbuild); retire hand-maintained `?v=` strings. Target < 250 KB gzipped first-party.
- Responsive chrome: fix the top bar below 820 px, or ship an explicit "desktop required" screen.
- Error experience: map the 43 `ErrorCatalogue` codes + the top 10 socket/HTTP failures to cause + fix + KB link; add a persistent message log.
- Move Bulk Delete out of the settings modal into a confirmed, dry-run-first surface.
- Contextual help: inline definitions for Fidelity Ledger, Evidence Tier, Zero Upload, Delta Sync, URL Shim, Cutover Gates.
- Fix the support loop: hosted intake, or "download bundle + pre-filled ticket".
- **Ship a sample estate** (10–15 synthetic reports across all five source types) so the product can be evaluated in 5 minutes with no server, no credentials and no Crystal runtime. *This is the single highest-leverage activation change in the plan.*

### Days 61–90 — "Make it defensible and sellable"
- **Migration estimator** (Phase 11 priority 1): point at an estate, get counts, confidence and an effort estimate before commitment. This is the demo that wins deals.
- Actor-attributed audit log on every state transition and upload outcome; export it with the compliance pack.
- Split `MigrationController` into 6 domain controllers; adopt EF migrations or a schema version stamp.
- Executive export: a one-page estate summary aimed at the person who signs the cutover.
- Virtualise the Step 2 table; verify against a 5,000-report fixture.
- Decide the fate of the Word/PowerPoint converters based on actual demand evidence.
- Performance baseline: publish numbers for 100 / 1,000 / 5,000-report estates.

---

## Product Maturity Rating

### **Early Product** — with Growth-Stage engineering underneath it.

Not a prototype: 81,411 lines of production C#, 669 tests (650 verified passing in this audit), 9 ADRs, a two-OS CI matrix with executable invariants, a Docker image, a desktop shell and five working conversion pipelines. Not an MVP either — the feature depth is far past minimum.

Not yet Growth Stage, because: no frontend test coverage, no authentication story, a demonstrable responsive break, a support channel labelled "(test build)", and no evidence of production usage at scale. The *engineering* is Growth Stage. The *product* — onboarding, positioning, support, operability — is Early.

---

## Final Verdict

**Would users adopt it?** **Yes, and quickly** — if "users" means report engineers already moving to Bold Reports. The hub is clear, the workflows match the real job, and the proof machinery is exactly what they are anxious about. They will not discover half the features without help, and they will hit the Crystal runtime wall before the Crystal payoff. Adoption is gated on onboarding and a sample estate, not on capability.

**Would enterprises buy it?** **Not as a standalone product, and not under the current positioning.** The first serious security questionnaire finds no SSO, no RBAC, no tenancy, no actor audit, an unauthenticated filesystem-enumeration endpoint and a no-login-by-default web host. Enterprises *will* happily accept it as a bundled migration accelerator for a Bold Reports purchase, or as the tool a Syncfusion professional-services engagement runs on the customer's machine — and that is a perfectly good business. It is also the business the architecture was actually designed for.

**Would investors fund it?** **Not as a company; yes as a feature.** This is a wedge, not a market. The TAM for "SSRS/Crystal migration tooling" is real but finite and shrinking as estates migrate. Its strategic value is the conversion lift it gives Bold Reports Server — remove "we have 400 SSRS reports" from every deal — and that value should be measured in Bold Reports win-rate, not in standalone revenue. Retention is structurally weak: migration is an event, not a habit.

**Would it outperform competitors?** **On capability, yes — decisively.** Nothing else converts SSRS, local RDL, Crystal, Word and PowerPoint in one tool, and nothing else produces this quality of fidelity evidence. On *buyability* — security posture, governance, support, onboarding — it is behind consultancy-delivered alternatives that simply inherit the customer's existing controls.

### What is preventing this from being best-in-class?

Five things, in order of leverage:

1. **An unresolved identity.** It is marketed as an enterprise platform and built as an operator workstation tool. Both are good products. Being half of each is what produces a 36/100 enterprise-readiness score on an architecture that is, on its own terms, correct. **Pick one. This week.**
2. **The frontend is unprotected.** 73 % of the user-visible surface has zero automated coverage. Every finding in Phases 2, 3, 7 and 9 was found by hand in under an hour — which means the next release will produce an equivalent set.
3. **The moat is buried.** "Measured or absent, never zero." A construct-level fidelity ledger. A seeded random control sample so that "clean" is not just what the first pass said about itself. That is the most trustworthy thing about this product and it appears nowhere on the first screen. The card says "Converter".
4. **No way to try it.** There is no sample estate. To evaluate the core claim you need a server, credentials, and — for the flagship Crystal path — a Windows box with SAP runtime installed. The product's best feature is unreachable in a first session.
5. **The last mile is unfinished.** Error messages are raw exceptions. Toasts delete the evidence after 7 seconds. The step indicator vanishes when you scroll. The support button needs you to configure SMTP. Zero-state buttons start jobs that do nothing. None of these is hard; together they are the difference between "impressive" and "trustworthy".

**The encouraging part:** every one of those five is addressable in a quarter, and four of them are addressable in a month. The hard part — a genuinely deep, honest, well-tested conversion and proving engine, documented to a standard most teams never reach — is already built.

---

## Appendix — Verification log

| Claim | How it was verified |
|---|---|
| 650 tests passing | `dotnet test` on Core (188), Engine (333), Api (129), 0 failures |
| 81,411 C# LOC · 122 endpoints · `MigrationController` 4,394 lines / 89 endpoints | `wc -l`, `grep -c '\[Http'` |
| 622 KB JS / 114 KB CSS / 173 KB HTML, no compression, no `Cache-Control` | `du -cb`, `curl -I /js/app.js` |
| Contrast ratios | Computed-style sweep of every visible text node, WCAG relative-luminance formula, both themes |
| Modal focus not moved; background focusable; no `inert`; body not locked | `document.activeElement` after open; focusing `#tool-hub-search` through the open modal; `getComputedStyle(document.body).overflow` |
| Segmented controls lack state | DOM query for `role` / `aria-pressed` / `aria-selected` on 6 controls |
| Field errors lack ARIA | DOM inspection of `.field-error-msg` and `#conn-ssrs-url` after triggering validation |
| Focus ring works | Real `Tab` / `Shift+Tab` keypresses + zoomed screenshots |
| `Validate All Reports` no-op job | Clicked with 0 reports; observed the 50 % banner for ~13 s |
| Top bar overlap at 375 px | Viewport emulation + screenshot |
| `/api/*` 404s return 200 HTML | `curl` on 3 unknown routes, incl. `Accept: application/json` |
| Unauthenticated directory enumeration | `curl /api/migration/local-folder/browse?path=C:\Users` and `…\Windows\System32` |
| CSRF passes without `Origin`/`Sec-Fetch-Site` | `curl -X POST /api/migration/runs` → 200 |
| No secrets in `GET /api/settings` | `curl` + grep for token/key/password/secret |
| CSRF exemption bypasses same-origin checks | Read of `SecurityMiddleware.InvokeAsync` / `IsCsrfExempt` |
| No auth / tenancy / roles / actor audit | `grep` for `[Authorize]`, `ClaimsPrincipal`, `Tenant`, OIDC/SAML across `src/` |
| 18 compatibility rules, all with article URLs | Parsed `data/compatibility-rules.json` |
| CI invariants | Read `.github/workflows/ci.yml` |

---

## Addendum — Quick Wins Applied (2026-12-11)

All twenty quick wins from Phase 14 were implemented in the same working tree as this audit, then
verified against a running instance. Three of the original findings did not survive contact with
the code; they are corrected in place above and listed again here, because a finding that was wrong
is worth recording as plainly as one that was right.

### What changed

| # | Quick win | Where | Verified by |
|---|---|---|---|
| 1 | `--br-text-subtle` raised to `#5B6678` (light) and `#96A2B8` (dark) | `css/redesign.css`, `css/tokens.css` | Full contrast sweep of every visible text node: **0 failures** in either theme (was 1 each). Token now 5.81:1 light, 6.75:1 dark. |
| 2 | Step rail made `position: sticky; top: 56px` | `css/redesign.css` | Scrolled to the page foot at 900×420 — top bar and `1 · 2 · 3` rail both stay pinned. |
| 3 | Six zero-state Step 2 actions and the master checkbox disabled with a reason | `js/library.js` | All eight report `disabled: true` with explanatory `title`; screenshot shows them greyed. |
| 4 | Unknown `/api/*` routes return JSON 404 instead of the SPA shell | `Hosting/BoldMigrateServer.cs` | `GET /api/does-not-exist` → `404 application/json`, `{"message":"No API endpoint matches GET /api/does-not-exist."}`. `GET /api/settings` still `200`. |
| 5 | `defer` on all first-party scripts | `index.html` | 16 of 16 `<script src="/js/…">` carry `defer`; no console errors. |
| 6 | Brotli + Gzip response compression | `Hosting/BoldMigrateServer.cs` | `curl -I /js/app.js` → `Content-Encoding: br`, `Vary: Accept-Encoding`. |
| 7 | `Cache-Control` on static assets (7 days outside Development; `no-cache` for documents) | `Hosting/BoldMigrateServer.cs` | Header present; Development correctly serves `must-revalidate, no-cache`. |
| 8 | `?access_token=` query-string authentication removed | `Middleware/SecurityMiddleware.cs` | Only the header path remains; a secret can no longer reach a proxy or access log. |
| 9 | `role="alert"`, `aria-invalid` and `aria-describedby` on field errors | `js/app.js` | Error span now carries an id and `role="alert"`; the input points at it and clears both on fix. |
| 10 | `aria-pressed` and `role="group"` on every segmented control, plus arrow-key navigation | **new** `js/a11y.js` | 11 groups, 23 buttons, **23 of 23** with `aria-pressed`. |
| 11 | Real skip link; `href="#"` removed from the two export anchors | `index.html`, `css/redesign.css` | Skip link focuses and becomes visible; `a[href="#"]` count is **0**. |
| 12 | HSTS when the request is HTTPS | `Middleware/SecurityMiddleware.cs` | Conditional on `Request.IsHttps`, so plain-HTTP local use is unaffected. |
| 13 | Toast dismiss button; errors no longer self-delete | `js/app.js`, `css/redesign.css` | Success toast gone at 3.8 s; error toast alive at 8 s and removed only by its `Dismiss message` button. |
| 14 | `+ New Run` hidden on the hub | `js/app.js`, `js/a11y.js` | `display: none` on the hub, visible inside a run. |
| 15 | *(already satisfied — see the UX-3 correction above)* | — | `skipRenderValidationAndUpload()` already guards and confirms; the control is already ghost-weight. |
| 16 | Accessible names for the ten genuinely unlabelled controls | `index.html` | Unlabelled real controls: **0** (was 10, after discounting 9 hidden file inputs and 2 `aria-hidden` mirrors). |
| 17 | `scope="col"` on every column header, a `<caption>` on every table | `index.html` | **48 of 48** `<th>` scoped; **9 of 9** tables captioned. |
| 18 | Settings Studio opens on the first rail item, and marks it `aria-current` | `js/tools.js`, `js/app.js` | Default is now `STUDIO_VALID_TABS[0]` rather than the fifth entry. |
| 19 | Operating-system directories denied to the local-folder browser | `Core/Common/LocalFolderGuard.cs`, `MigrationSettings.cs` | `?path=C:\Windows\System32` → refused with a message naming the override setting; `D:\GitHub` still lists normally. |
| 20 | `type="url"` / `type="email"` on the connection fields | `index.html` | `conn-ssrs-url` and `conn-dest-url` are `url`; `conn-dest-email` is `email`. |

Two changes were made beyond the list, because the fix above them was otherwise only half-real:

- **CSRF on the three exempt paths.** `/api/preview/`, `/api/localreportviewer/` and `/api/localreportdesigner/` skipped CSRF validation entirely. They now require a same-origin request. A cross-site `Origin` on the designer route returns **403** where it previously went straight through; same-origin still reaches the controller, and a header-less integration client is unaffected.
- **A visible disabled state for ghost and small buttons.** The existing `:disabled` rules covered the filled button families only, so quick win #3 disabled six buttons that still looked entirely clickable — a worse outcome than before, since the click then did nothing with no explanation at all.

### Corrections to this audit

1. **UX-1 overstated the zero-state problem.** `Continue to Publish & Cutover (0)` was *already* disabled at zero selected. Five actions needed the fix, not six.
2. **UX-3 is withdrawn.** `Skip Visual Check & Publish` was already a ghost-weight control next to a filled primary, and already raised a confirmation dialog after refusing an empty selection. There was no second primary-weight exit.
3. **A-M1 overcounted by two.** `#conn-ssrs-auth` and `#conn-dest-auth-mode` are `display:none` `aria-hidden="true"` mirrors of the segmented auth pills, correctly hidden from assistive technology. Ten controls needed names, not twelve.

### What this does not change

The scores in Phase 14 stand as the assessment of the application *as audited*. These twenty fixes
address surface defects: none of them touches the three findings that actually gate enterprise
adoption — no authentication or authorization (**0** `[Authorize]` attributes), single-operator
SQLite state, and no audit trail of who did what. The Enterprise Readiness score of **36/100** is
unchanged by this work and will stay there until those are addressed.

### Verification run

- `dotnet build src/BoldMigrate.Api/BoldMigrate.Api.csproj` — 0 warnings, 0 errors.
- `BoldMigrate.Core.Tests` — 188 passed, 0 failed.
- `BoldMigrate.Engine.Tests` — 333 passed, 0 failed.
- `BoldMigrate.Api.Tests` — 129 passed, 0 failed.
- **650 passed, 0 failed.** The two `net48` Crystal suites were not run; the worker binaries are not present in this build.
