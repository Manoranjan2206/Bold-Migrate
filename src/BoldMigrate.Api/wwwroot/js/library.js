// Bold Reports Migrate — Step 2: Assess & Verify (Report Library, Readiness & Proofing)

// True once the report list has been fetched successfully at least once for this run. The empty
// state must not claim "connect your SSRS server" before we actually know the list is empty.
let libraryLoaded = false;
let libraryLoadError = null;
let runFidelityCache = null;
let aiAutoFixPollTimer = null;
let aiAutoFixRunId = null;
let aiAutoFixSelectedIds = new Set();
let aiAutoFixSelectedRunId = null;

// Plain-language text for the rule codes a report can be held on. The code stays on screen as a
// muted tag (it is what the rules file, the exports and a support case use); the sentence is
// what the operator reads.
const REVIEW_REASON_TEXT = {
  "CF-ASSEMBLY": "Uses custom assemblies",
  "CF-UNSUPPORTED-TYPE": "Uses an item type that needs review",
  "CR-UNMAPPED": "Some items have no automatic mapping",
  "CR-NO-EQUIV": "Some constructs have no RDL equivalent",
  "CR-SUBREPORT-ONDEMAND": "On-demand subreport renders inline in RDL",
  "OFC-UNMAPPED": "Some items have no automatic mapping",
  "OFC-NO-EQUIV": "Some constructs have no RDL equivalent"
};

function describeReviewReason(r) {
  const code = r?.blockReason || "";
  const noEq = Number(r?.fidelity?.noEquivalent ?? r?.fidelityNoEquivalent ?? 0);
  const unmapped = Number(r?.fidelity?.unmapped ?? r?.fidelityUnmapped ?? 0);
  let text = REVIEW_REASON_TEXT[code] || "";
  if (!code && r?.featureTags && String(r.featureTags).includes("CustomAssembly")) {
    text = REVIEW_REASON_TEXT["CF-ASSEMBLY"];
  }
  if ((code === "CR-NO-EQUIV" || code === "OFC-NO-EQUIV") && noEq > 0) {
    text = `${noEq} construct${noEq === 1 ? "" : "s"} with no RDL equivalent`;
  } else if ((code === "CR-UNMAPPED" || code === "OFC-UNMAPPED") && unmapped > 0) {
    text = `${unmapped} item${unmapped === 1 ? "" : "s"} with no automatic mapping`;
  }
  if (!text) text = code ? "Flagged by a compatibility rule" : "Needs a manual check";
  return { text, code };
}

// The converter's verdict as a sentence-case label. SUBREPORT is not a failure: it marks a
// subreport converted as part of its parent, so it reads as neutral rather than red.
function describeConversionVerdict(verdict, rateLabel) {
  const v = String(verdict || "").trim();
  if (!v) return null;
  const upper = v.toUpperCase();
  const inline = v.match(/\d+(?:\.\d+)?%/);
  const rate = rateLabel || (inline ? inline[0] : "");
  const withRate = (label) => rate ? `${label} · ${rate}` : label;
  if (upper.startsWith("CONVERTED")) return { cls: "pill ok", text: withRate("Converted") };
  if (upper.startsWith("ACCEPTED")) return { cls: "pill ok", text: withRate("Accepted") };
  if (upper.includes("REVIEW")) return { cls: "pill warn", text: withRate("Needs review") };
  if (upper === "SUBREPORT") return { cls: "pill", text: "Subreport", title: "Converted as part of its parent report" };
  if (upper === "FAILED") return { cls: "pill fail", text: "Conversion failed" };
  return { cls: "pill", text: v };
}

// A thumbnail whose file is gone (a cleaned staging folder, an expired snapshot) showed the
// browser's broken-image glyph with its alt text. It now gets the placeholder a report with
// no snapshot gets. Error events do not bubble, so this listens in the capture phase.
document.addEventListener("error", (ev) => {
  const img = ev.target;
  if (!(img instanceof HTMLImageElement) || !img.hasAttribute("data-thumb")) return;
  const placeholder = document.createElement("span");
  placeholder.className = img.dataset.thumb === "card" ? "thumb-empty is-card" : "thumb-empty";
  placeholder.textContent = "No preview";
  img.replaceWith(placeholder);
}, true);

function resetFidelityState() {
  runFidelityCache = null;
  const card = document.getElementById("assess-fidelity-card");
  if (card) card.style.display = "none";
  const tbody = document.getElementById("assess-fidelity-tbody");
  if (tbody) tbody.innerHTML = "";
}

function bindFidelityCardActions() {
  const card = document.getElementById("assess-fidelity-card");
  if (!card || card.dataset.bound === "1") return;
  card.dataset.bound = "1";

  document.getElementById("btn-toggle-fidelity-body")?.addEventListener("click", (ev) => {
    const body = document.getElementById("assess-fidelity-body");
    const btn = ev.currentTarget;
    if (!body) return;
    const open = body.style.display === "none";
    body.style.display = open ? "block" : "none";
    if (btn) {
      btn.setAttribute("aria-expanded", String(open));
      btn.innerText = open ? "Hide constructs ▴" : "Show constructs ▾";
    }
  });
}

/// Single source of truth for Step 2. The KPI tiles used to come from Api.pollState() while the
/// table came from Api.getReports(), so a failed getReports left the tiles reading "9 reports,
/// 100% ready" above a table saying "No reports found. Connect your SSRS server in Step 1".
/// Both now derive from one fetch, so they cannot disagree.
function bindStep2AssessControls() {
  if (document.body.dataset.step2AssessBound === "1") return;
  document.body.dataset.step2AssessBound = "1";

  document.getElementById("btn-assess-ds-drawer")?.addEventListener("click", () => {
    if (typeof openDataSourcesDrawer === "function") openDataSourcesDrawer();
  });
  document.getElementById("btn-verify-links")?.addEventListener("click", runDependencyVerification);
  document.getElementById("btn-recheck-estate")?.addEventListener("click", recheckEstate);
  document.getElementById("btn-prove-selected")?.addEventListener("click", proveSelectedReports);
  document.getElementById("btn-run-render-validation")?.addEventListener("click", () => {
    if (typeof startSmartRenderValidation === "function") startSmartRenderValidation();
  });

  const exportBtn = document.getElementById("btn-assess-export-pack");
  const exportMenu = document.getElementById("assess-export-menu");
  if (exportBtn && exportMenu) {
    exportBtn.addEventListener("click", (ev) => {
      ev.stopPropagation();
      const opening = !exportMenu.classList.contains("open");
      document.querySelectorAll(".bm-menu.open").forEach(m => m.classList.remove("open"));
      exportMenu.classList.toggle("open", opening);
      exportBtn.setAttribute("aria-expanded", String(opening));
    });
    exportMenu.addEventListener("click", (ev) => {
      const item = ev.target.closest("[data-crystal-export]");
      if (!item) return;
      exportMenu.classList.remove("open");
      exportBtn.setAttribute("aria-expanded", "false");
      if (typeof downloadCrystalExport === "function") {
        downloadCrystalExport(item.dataset.crystalExport);
      }
    });
  }

  document.getElementById("library-filter-chips")?.addEventListener("click", (ev) => {
    const kpi = ev.target.closest(".kpi[data-filter]");
    if (kpi && kpi.dataset.filter) setLibraryFilter(kpi.dataset.filter);
  });

  document.getElementById("btn-crystal-ai-configure")?.addEventListener("click", () => {
    if (typeof openSettingsModal === "function") openSettingsModal("ai");
  });
  document.getElementById("btn-toggle-crystal-ai-body")?.addEventListener("click", toggleCrystalAiRecoverBody);
  document.getElementById("btn-crystal-ai-recover-bulk")?.addEventListener("click", () => runCrystalAiRecovery());

  document.getElementById("btn-ai-autofix-configure")?.addEventListener("click", () => {
    if (typeof openSettingsModal === "function") openSettingsModal("ai");
  });
  document.getElementById("btn-toggle-ai-autofix-body")?.addEventListener("click", toggleAiAutoFixBody);
  document.getElementById("btn-ai-autofix-run-bulk")?.addEventListener("click", () => runBulkAiAutoFix());

  document.getElementById("assess-ai-autofix-body")?.addEventListener("change", (ev) => {
    const selAll = ev.target.closest("[data-ai-fix-sel-all]");
    if (selAll) {
      const checked = !!selAll.checked;
      document.querySelectorAll("#assess-ai-autofix-body [data-ai-fix-sel]").forEach(cb => {
        cb.checked = checked;
        const id = cb.getAttribute("data-ai-fix-sel");
        if (id) {
          if (checked) aiAutoFixSelectedIds.add(id);
          else aiAutoFixSelectedIds.delete(id);
        }
      });
      updateAiAutoFixBulkButton();
      return;
    }
    const selOne = ev.target.closest("[data-ai-fix-sel]");
    if (selOne) {
      const id = selOne.getAttribute("data-ai-fix-sel");
      if (id) {
        if (selOne.checked) aiAutoFixSelectedIds.add(id);
        else aiAutoFixSelectedIds.delete(id);
      }
      updateAiAutoFixBulkButton();
    }
  });

  document.getElementById("assess-ai-autofix-body")?.addEventListener("click", (ev) => {
    const fixBtn = ev.target.closest("[data-ai-fix-one]");
    if (fixBtn) {
      ev.preventDefault();
      const rid = fixBtn.getAttribute("data-ai-fix-one");
      if (rid) runBulkAiAutoFix([rid]);
      return;
    }
    const inspectBtn = ev.target.closest("[data-ai-fix-inspect]");
    if (inspectBtn) {
      ev.preventDefault();
      const rid = inspectBtn.getAttribute("data-ai-fix-inspect");
      if (rid && typeof openVisualCompareModal === "function") openVisualCompareModal(rid, false, "ai-fix");
      return;
    }
    const acceptBtn = ev.target.closest("[data-ai-fix-accept]");
    if (acceptBtn) {
      ev.preventDefault();
      const rid = acceptBtn.getAttribute("data-ai-fix-accept");
      if (rid) acceptAiFixFromStep2(rid, acceptBtn);
      return;
    }
    const revertBtn = ev.target.closest("[data-ai-fix-revert]");
    if (revertBtn) {
      ev.preventDefault();
      const rid = revertBtn.getAttribute("data-ai-fix-revert");
      if (rid) revertAiFixFromStep2(rid, revertBtn);
    }
  });

  ["library-table-body", "val-evidence-grid"].forEach(containerId => {
    document.getElementById(containerId)?.addEventListener("click", (ev) => {
      const inspectBtn = ev.target.closest("[data-ai-fix-inspect]");
      if (inspectBtn) {
        ev.preventDefault();
        ev.stopPropagation();
        const rid = inspectBtn.getAttribute("data-ai-fix-inspect");
        if (rid && typeof openVisualCompareModal === "function") openVisualCompareModal(rid, false, "ai-fix");
      }
    });
  });

  document.getElementById("assess-ai-escalation-banner")?.addEventListener("click", (ev) => {
    const inspectBtn = ev.target.closest("[data-ai-fix-inspect]");
    if (inspectBtn) {
      const rid = inspectBtn.getAttribute("data-ai-fix-inspect");
      if (rid && typeof openVisualCompareModal === "function") openVisualCompareModal(rid, false, "ai-fix");
      return;
    }
    const escBtn = ev.target.closest("[data-escalate-action]");
    if (escBtn) {
      const method = escBtn.getAttribute("data-escalate-action");
      const rid = escBtn.getAttribute("data-report-id");
      if (method && rid) handleEscalationAction(rid, method, escBtn);
    }
  });

  document.getElementById("library-search")?.addEventListener("input", filterReportLibrary);
  document.getElementById("val-status-filter")?.addEventListener("change", (ev) => {
    if (typeof filterValidationCards === "function") filterValidationCards(ev.target.value);
  });
  document.getElementById("btn-select-clean")?.addEventListener("click", selectAllCleanAndAutoFix);
  document.getElementById("btn-bulk-approve")?.addEventListener("click", () => {
    if (typeof bulkApproveQueue === "function") bulkApproveQueue();
  });
  document.getElementById("btn-reset-validation")?.addEventListener("click", () => {
    if (typeof resetValidationResults === "function") resetValidationResults();
  });
  document.getElementById("val-view-details-btn")?.addEventListener("click", () => {
    if (typeof setValidationViewMode === "function") setValidationViewMode("details");
  });
  document.getElementById("val-view-cards-btn")?.addEventListener("click", () => {
    if (typeof setValidationViewMode === "function") setValidationViewMode("cards");
  });
  document.getElementById("lib-select-all")?.addEventListener("change", (ev) => {
    toggleSelectAllReports(!!ev.target.checked);
  });
  document.getElementById("btn-assess-back")?.addEventListener("click", () => switchTab("connections"));
  document.getElementById("btn-skip-validation")?.addEventListener("click", () => {
    if (typeof skipRenderValidationAndUpload === "function") skipRenderValidationAndUpload();
  });
  document.getElementById("btn-footer-migrate")?.addEventListener("click", startMigrationWithSelected);
}

document.addEventListener("DOMContentLoaded", bindStep2AssessControls);

async function refreshLibraryState() {
  if (!currentRun) return;
  bindStep2AssessControls();
  const runId = currentRun.id;
  bindFidelityCardActions();
  try {
    const [reports, valSummary] = await Promise.all([
      Api.getReports(runId),
      Api.getValidationSummary(runId).catch(() => null)
    ]);
    // Ignore stale in-flight responses if the user switched runs while fetching.
    if (!currentRun || currentRun.id !== runId) return;

    reportsCache = Array.isArray(reports) ? reports : [];
    const emptySummary = { total: 0, passed: 0, failed: 0, needsManualCheck: 0, dataSourceOffline: 0, reports: [] };
    if (typeof applyValidationSummary === "function") {
      applyValidationSummary(valSummary || emptySummary);
    } else {
      validationSummaryCache = valSummary || emptySummary;
    }
    libraryLoaded = true;
    libraryLoadError = null;

    // Auto-select only on first load: Blocked reports cannot migrate.
    if (!selectedReportsInitialized && reportsCache.length > 0) {
      selectedReportsInitialized = true;
      reportsCache.forEach(r => {
        if (r.bucket !== "Blocked" && r.status !== "Excluded") {
          selectedReportIds.add(r.id);
        }
      });
    }

    renderReportLibrary();
    renderAssessmentTiles();
    updateSelectedCountUI();

    if (isConvertedRun()) {
      await loadRunFidelity();
    } else {
      resetFidelityState();
    }
    refreshCrystalAiRecoveryPanel();
    refreshAiAutoFixPanel();
    const assessSub = document.getElementById("assess-subtitle");
    if (assessSub) {
      assessSub.textContent = isConvertedRun()
        ? "Review conversion fidelity, verify visuals or design diffs, edit RDL if needed, and choose reports to publish."
        : "Review compatibility readiness, verify visuals, edit RDL if needed, and choose reports to publish.";
    }
  } catch (err) {
    libraryLoadError = err?.message || "Unknown error";
    console.warn("Library refresh failed:", err);
    renderReportLibrary();
    renderAssessmentTiles();
  }
}

function getMergedValidationMap() {
  const map = new Map();
  const list = validationSummaryCache?.reports || [];
  for (const v of list) {
    if (v?.reportId) map.set(v.reportId, v);
  }
  return map;
}

function renderAssessmentTiles() {
  const total = reportsCache?.length || 0;
  const compatible = (reportsCache || []).filter(r => r.bucket === "Clean" || r.bucket === "AutoFixed").length;
  const review = (reportsCache || []).filter(r => r.bucket === "NeedsReview").length;
  const blocked = (reportsCache || []).filter(r => r.bucket === "Blocked").length;

  const valList = validationSummaryCache?.reports || [];
  const valPassed = valList.filter(v => v.status === "Passed" || v.status === "Approved").length;
  const valFailed = valList.filter(v => v.status === "Failed").length;

  const known = libraryLoaded && !libraryLoadError;
  renderOverviewFigures(known ? (reportsCache || []) : [], known ? valPassed : 0);

  const mainEl = document.getElementById("assess-summary-main");
  const subEl = document.getElementById("assess-summary-sub");
  const hostEl = document.getElementById("assess-summary");
  if (!mainEl || !subEl || !hostEl) return;

  if (!known) {
    hostEl.className = "assess-summary";
    mainEl.innerText = libraryLoadError ? "Assessment unavailable" : "Loading assessment & verification status…";
    subEl.innerText = libraryLoadError ? "Could not read the report list from this run." : "";
    return;
  }

  if (total === 0) {
    hostEl.className = "assess-summary";
    mainEl.innerText = "No reports loaded yet";
    subEl.innerText = isCrystalRun()
      ? "Upload .rpt files or scan a folder in Step 1."
      : isOfficeRun()
        ? `Upload ${getConvertedSourceExtLabel()} files in Step 1.`
        : "Discover or import reports in Step 1.";
    return;
  }

  const pct = Math.round((compatible / total) * 100);
  hostEl.className = "assess-summary " + ((blocked > 0 || valFailed > 0) ? "is-fail" : review > 0 ? "is-warn" : "is-ok");
  mainEl.innerText = `${compatible} of ${total} reports ready to publish (${pct}%).`;

  // The sentence says what to do next, not only what the tiles already count.
  const parts = [];
  if (review > 0) parts.push(`${review} need${review === 1 ? "s" : ""} review: open Compare or Edit on ${review === 1 ? "it" : "each"} before publishing.`);
  if (blocked > 0) parts.push(`${blocked} ${blocked === 1 ? "is" : "are"} blocked and will be left out.`);
  if (valFailed > 0) parts.push(`${valFailed} failed to render in the visual check.`);
  if (parts.length === 0) {
    const repCount = window.__aiRepairedMap?.size || 0;
    if (repCount > 0) {
      parts.push(`AI verified & applied fixes on ${repCount} report${repCount === 1 ? "" : "s"} (click 'AI Fixed' or 'See AI Fixes' to inspect diff).`);
    } else {
      parts.push(valPassed > 0
        ? "Everything is ready. Continue to publish when you are."
        : "Everything is ready. Run a visual check, or continue to publish.");
    }
  } else if ((window.__aiRepairedMap?.size || 0) > 0) {
    const repCount = window.__aiRepairedMap.size;
    parts.push(`AI already applied verified fixes on ${repCount} report${repCount === 1 ? "" : "s"}.`);
  }
  subEl.innerText = parts.join(" ");
  if (typeof syncStep2ScenarioHighlight === "function") syncStep2ScenarioHighlight();
}

// The two figures that are not filters: how many reports passed the visual check, and either
// the average conversion rate (converted runs) or the folder count (RDL sources). A rate the
// converter did not measure is shown as absent, never as 0% (ADR-006).
function renderOverviewFigures(list, verifiedCount) {
  const total = list.length;
  const verifiedEl = document.getElementById("kpi-verified");
  if (verifiedEl) countUp(verifiedEl, verifiedCount);
  const verifiedNote = document.getElementById("kpi-verified-note");
  if (verifiedNote) {
    verifiedNote.textContent = total > 0
      ? `visual check passed · ${Math.round((verifiedCount / total) * 100)}%`
      : "visual check passed";
  }

  const tile = document.getElementById("kpi-sixth-tile");
  const labelEl = document.getElementById("kpi-sixth-label");
  const valueEl = document.getElementById("kpi-sixth-value");
  const noteEl = document.getElementById("kpi-sixth-note");
  if (!tile || !labelEl || !valueEl || !noteEl) return;

  tile.classList.remove("tone-ok", "tone-warn", "tone-bad");
  valueEl.classList.remove("is-absent");
  if (isConvertedRun()) {
    labelEl.textContent = "Avg. conversion";
    const rates = list
      .map(r => r.conversionRate)
      .filter(x => x !== null && x !== undefined && isFinite(Number(x)))
      .map(Number);
    if (rates.length === 0) {
      delete valueEl.dataset.countValue;
      valueEl.textContent = "—";
      valueEl.classList.add("is-absent");
      noteEl.textContent = "not measured yet";
      return;
    }
    const avg = rates.reduce((s, x) => s + x, 0) / rates.length;
    const low = Math.min(...rates);
    const fmt = (x) => `${x.toFixed(1).replace(/\.0$/, "")}%`;
    delete valueEl.dataset.countValue;
    valueEl.textContent = fmt(avg);
    noteEl.textContent = `lowest ${fmt(low)} · ${rates.length} measured`;
    tile.classList.add(avg >= 99.5 ? "tone-ok" : avg >= 90 ? "tone-warn" : "tone-bad");
  } else {
    labelEl.textContent = "Folders";
    countUp(valueEl, new Set(list.map(r => r.folder || "/")).size);
    noteEl.textContent = "in the catalog";
  }
}

function getFilteredReports() {
  const search = (document.getElementById("library-search")?.value || "").toLowerCase().trim();
  const valMap = getMergedValidationMap();

  return (reportsCache || []).filter(r => {
    const name = (r.name || "").toLowerCase();
    const folder = (r.folder || "").toLowerCase();
    if (search && !name.includes(search) && !folder.includes(search)) return false;

    if (currentLibFilter === "clean" && !(r.bucket === "Clean" || r.bucket === "AutoFixed")) return false;
    if (currentLibFilter === "review" && r.bucket !== "NeedsReview") return false;
    if (currentLibFilter === "blocked" && r.bucket !== "Blocked") return false;
    if (currentLibFilter === "verified") {
      const v = valMap.get(r.id);
      const vst = v?.status || "NotValidated";
      if (!(vst === "Passed" || vst === "Approved")) return false;
    }

    if (typeof currentValFilter !== "undefined" && currentValFilter !== "all") {
      const v = valMap.get(r.id);
      const vst = v?.status || "NotValidated";
      if (currentValFilter === "passed" && !(vst === "Passed" || vst === "Approved")) return false;
      if (currentValFilter === "offline" && vst !== "DataSourceOffline") return false;
      if (currentValFilter === "manual" && vst !== "NeedsManualCheck") return false;
      if (currentValFilter === "failed" && vst !== "Failed") return false;
    }

    return true;
  });
}

function renderReportLibrary() {
  const tbody = document.getElementById("library-table-body");
  const tableWrap = document.getElementById("assess-table-wrap");
  const cardsGrid = document.getElementById("val-evidence-grid");
  if (!tbody) return;

  const isCardsView = typeof currentValViewMode !== "undefined" && currentValViewMode === "cards";
  if (tableWrap) tableWrap.style.display = isCardsView ? "none" : "block";
  if (cardsGrid) cardsGrid.style.display = isCardsView ? "grid" : "none";

  const list = Array.isArray(reportsCache) ? reportsCache : [];
  const cleanCount = list.filter(r => r.bucket === "Clean" || r.bucket === "AutoFixed").length;
  const reviewCount = list.filter(r => r.bucket === "NeedsReview").length;
  const blockedCount = list.filter(r => r.bucket === "Blocked").length;

  // Always sync tile counts and footer before handling an empty run so switching
  // away from an active SSRS run never leaves stale counts visible in Step 2.
  countUp(document.getElementById("lib-count-all"), list.length);
  countUp(document.getElementById("lib-count-clean"), cleanCount);
  countUp(document.getElementById("lib-count-review"), reviewCount);
  countUp(document.getElementById("lib-count-blocked"), blockedCount);

  const btnSelectReady = document.getElementById("btn-select-clean-text");
  if (btnSelectReady) btnSelectReady.innerText = `Select Ready (${cleanCount})`;

  const footerStatus = document.getElementById("lib-footer-status");
  if (footerStatus) {
    const folderCount = new Set(list.map(r => r.folder || "/")).size;
    const verifiedCount = (validationSummaryCache?.reports || []).filter(v => v.status === "Passed" || v.status === "Approved").length;
    const rLabel = list.length === 1 ? "report" : "reports";
    const folders = list.length > 0 && folderCount > 1 ? ` in ${folderCount} folders` : "";
    footerStatus.innerText = `${list.length} ${rLabel}${folders} · ${verifiedCount} verified`;
  }

  const convertedRun = isConvertedRun();
  const crystalRun = isCrystalRun();

  const exportWrap = document.getElementById("assess-export-wrap");
  if (exportWrap) exportWrap.style.display = convertedRun ? "inline-block" : "none";

  const detailHead = document.getElementById("lib-col-detail");
  if (detailHead) detailHead.textContent = convertedRun ? "Conversion" : "Compatibility";

  if (list.length === 0) {
    let body;
    if (libraryLoadError) {
      body = `
        <div style="color:var(--br-danger-text);font-weight:600;">Couldn't load the report list.</div>
        <div style="margin-top:4px;font-size:12px;">${escapeHtml(libraryLoadError)}</div>
        <button type="button" class="btn2 btn-sm empty-state-cta" data-lib-empty-action="retry">↻ Retry</button>`;
    } else if (!libraryLoaded) {
      // Skeleton rows keep the table's shape while the list is fetched, so the page
      // does not jump when the rows land. The cards view gets the same treatment below.
      tbody.innerHTML = skeletonRows(6, 7);
      if (cardsGrid) {
        cardsGrid.innerHTML = Array.from({ length: 3 }, () =>
          '<div class="card" style="padding:18px;">'
          + '<span class="bm-skeleton bm-skeleton-lg"></span>'
          + '<span class="bm-skeleton bm-skeleton-sm"></span>'
          + '<span class="bm-skeleton"></span></div>').join("");
      }
      return;
    } else {
      body = `
        <div>No reports discovered yet. Complete <strong>Step 1: Source &amp; Target</strong> first.</div>
        <button type="button" class="btn2 btn-sm empty-state-cta" data-lib-empty-action="connect">Go to Step 1: Source &amp; Target →</button>`;
    }

    tbody.innerHTML = `<tr><td colspan="7" style="text-align:center;color:var(--br-text-muted);padding:32px;">${body}</td></tr>`;
    if (cardsGrid) cardsGrid.innerHTML = `<div class="card" style="grid-column:1 / -1;padding:32px;text-align:center;color:var(--br-text-muted);">${body}</div>`;
    return;
  }

  const filtered = getFilteredReports();
  const valMap = getMergedValidationMap();

  const buildRowModel = (r) => {
    const v = valMap.get(r.id) || null;
    const valRecord = {
      reportId: r.id,
      name: r.name,
      path: r.path,
      status: v?.status || "NotValidated",
      durationMs: v?.durationMs ?? null,
      screenshotUrl: v?.screenshotUrl || null,
      screenshotIsFailureEvidence: v?.screenshotIsFailureEvidence === true,
      crystalPreviewThumbUrl: v?.crystalPreviewThumbUrl || null,
      crystalDesignThumbUrl: v?.crystalDesignThumbUrl || null,
      conversionVerdict: r.conversionVerdict || v?.conversionVerdict || null,
      conversionRate: r.conversionRate ?? v?.conversionRate ?? null,
      errorMessage: v?.errorMessage || null
    };

    const isBlocked = r.bucket === "Blocked";
    const isReview = r.bucket === "NeedsReview";
    const isConverting = r.status === "Converting";
    const bucketClass = isConverting ? "pill run" : isBlocked ? "pill fail" : isReview ? "pill warn" : "pill ok";
    const bucketLabel = isConverting ? "Converting" : isBlocked ? "Blocked" : isReview ? "Needs review" : "Ready";

    // Readiness: the bucket, and for a report held back, why, in words, with the rule code
    // beside it for anyone matching it against the rules file, an export or a support case.
    let reasonHtml = "";
    if (isReview || isBlocked) {
      const reason = describeReviewReason(r);
      const codeTag = reason.code ? `<span class="reason-code" title="Rule code">${escapeHtml(reason.code)}</span>` : "";
      reasonHtml = `<span class="reason-text is-warn">${escapeHtml(reason.text)}${codeTag}</span>`;
    }

    const tags = r.featureTags
      ? (typeof r.featureTags === "string" ? r.featureTags.split(",") : r.featureTags).map(t => String(t).trim()).filter(Boolean)
      : [];
    const tagsHtml = tags.map(t => `<span class="feature-tag">${escapeHtml(t)}</span>`).join("");

    // Conversion (converted runs) or compatibility (RDL sources).
    let detailHtml;
    if (convertedRun) {
      const hasRate = valRecord.conversionRate !== undefined && valRecord.conversionRate !== null;
      const rateLabel = hasRate ? `${Number(valRecord.conversionRate).toFixed(1).replace(/\.0$/, "")}%` : "";
      const verdictMeta = isConverting
        ? { cls: "pill run", text: "Converting…" }
        : describeConversionVerdict(valRecord.conversionVerdict, rateLabel);
      const verdictPill = verdictMeta
        ? `<span class="${verdictMeta.cls}" style="font-size:11px;"${verdictMeta.title ? ` title="${escapeHtml(verdictMeta.title)}"` : ""}>${escapeHtml(verdictMeta.text)}</span>`
        : "";

      const m = r.fidelity?.mapped ?? r.fidelityMapped ?? 0;
      const a = r.fidelity?.approximated ?? r.fidelityApproximated ?? 0;
      const n = r.fidelity?.noEquivalent ?? r.fidelityNoEquivalent ?? 0;
      const u = r.fidelity?.unmapped ?? r.fidelityUnmapped ?? 0;
      const hasFidelityCounts = (m + a + n + u) > 0;

      // The row shows the verdict and the headline rate; everything behind that
      // number — the four component rates, the construct counts and the full
      // summary sentence — sits in the ⓘ bubble so a library of 400 reports
      // stays scannable. The backend summary string is unchanged: it is still
      // what the support bundle and the exports carry.
      const pct = (value) => (value === null || value === undefined)
        ? ""
        : `${Number(value).toFixed(1).replace(/\.0$/, "")}%`;
      const rateTone = (value) => {
        if (value === null || value === undefined) return "muted";
        const num = Number(value);
        if (num >= 99.5) return "ok";
        if (num >= 90) return "warn";
        return "bad";
      };

      const tooltipRows = [
        { label: "Verdict", value: isConverting ? "Converting…" : (verdictMeta?.text || ""), tone: "muted" },
        { label: "Conversion rate", value: pct(valRecord.conversionRate), tone: rateTone(valRecord.conversionRate) },
        { label: "Mapping", value: pct(r.mappingRate), tone: rateTone(r.mappingRate) },
        { label: "Expressions", value: pct(r.expressionRate), tone: rateTone(r.expressionRate) },
        { label: "Design", value: pct(r.designRate), tone: rateTone(r.designRate) },
        { label: "Preview", value: pct(r.previewRate), tone: rateTone(r.previewRate) }
      ];

      if (r.conversionDurationMs > 0) {
        const secs = r.conversionDurationMs / 1000;
        tooltipRows.push({
          label: "Converted in",
          value: secs >= 60 ? `${Math.floor(secs / 60)}m ${Math.round(secs % 60)}s` : `${secs.toFixed(1)}s`,
          tone: "muted"
        });
      }

      if (hasFidelityCounts) {
        tooltipRows.push({ label: "Constructs mapped", value: String(m), tone: "ok" });
        if (a > 0) tooltipRows.push({ label: "Approximated", value: String(a), tone: "warn" });
        if (n > 0) tooltipRows.push({ label: "No equivalent", value: String(n), tone: "bad" });
        if (u > 0) tooltipRows.push({ label: "Unmapped", value: String(u), tone: "bad" });
      }

      const fidelityInfo = typeof buildInfoTooltip === "function"
        ? buildInfoTooltip("Conversion fidelity", tooltipRows, {
          note: r.conversionSummary || "",
          ariaLabel: `Conversion fidelity for ${r.name || "this report"} — show details`
        })
        : "";

      const constructLine = hasFidelityCounts
        ? `<span class="reason-text">${m} mapped${a > 0 ? ` · ${a} approximated` : ""}${(n + u) > 0 ? ` · ${n + u} not mapped` : ""}</span>`
        : "";
      const aiRep = window.__aiRepairedMap?.get?.(r.id);
      const aiFixChip = aiRep
        ? `<button type="button" class="pill ok" style="border:none;cursor:pointer;margin-top:4px;font-size:11px;" data-ai-fix-inspect="${escapeHtml(r.id)}" title="Click to view all ${escapeHtml(String(aiRep.appliedCount || (aiRep.edits?.length || 0)))} AI fix(es) and Before/After RDL diff">✓ AI Fixed (${escapeHtml(String(aiRep.appliedCount || (aiRep.edits?.length || 0)))}) — See Fixes →</button>`
        : "";

      detailHtml = (verdictPill || fidelityInfo)
        ? `<div class="cell-badges">${verdictPill}${fidelityInfo}</div>${constructLine}${aiFixChip}`
        : `<span class="cell-empty">Not converted yet</span>${aiFixChip}`;
    } else {
      const aiRep = window.__aiRepairedMap?.get?.(r.id);
      const aiFixChip = aiRep
        ? `<button type="button" class="pill ok" style="border:none;cursor:pointer;margin-top:4px;font-size:11px;" data-ai-fix-inspect="${escapeHtml(r.id)}" title="Click to view all ${escapeHtml(String(aiRep.appliedCount || (aiRep.edits?.length || 0)))} AI fix(es) and Before/After RDL diff">✓ AI Fixed (${escapeHtml(String(aiRep.appliedCount || (aiRep.edits?.length || 0)))}) — See Fixes →</button>`
        : "";

      detailHtml = tagsHtml
        ? `<div class="cell-badges">${tagsHtml}</div>${aiFixChip}`
        : `<span class="reason-text" style="margin-top:0;">Native RDL, no flagged features</span>${aiFixChip}`;
    }

    const valBadge = typeof getValidationStatusBadge === "function"
      ? getValidationStatusBadge(valRecord, convertedRun)
      : "";
    let valDetail = "";
    if (valRecord.status === "DataSourceOffline") {
      valDetail = `<span class="reason-text">RDL is valid; its data source is not reachable from this machine</span>`;
    } else if (valRecord.errorMessage) {
      valDetail = `<span class="reason-text is-warn cell-clip" title="${escapeHtml(valRecord.errorMessage)}">${escapeHtml(valRecord.errorMessage)}</span>`;
    }

    const actionsHtml = typeof buildUnifiedReportActionsHtml === "function"
      ? buildUnifiedReportActionsHtml(valRecord, convertedRun)
      : `<button type="button" class="btn2 btn-sm" data-val-action="viewer" data-report-id="${escapeHtml(r.id)}">Preview</button>`;

    // A folder of "/" says nothing (every uploaded or converted report sits there), so the
    // line only names a folder when there is one to name.
    const folderLabel = (!r.folder || r.folder === "/") ? "" : r.folder;
    const paramCount = r.parameterCount || 0;
    const sizeFormatted = r.sizeBytes > 1024 ? `${(r.sizeBytes / 1024).toFixed(1)} KB` : `${r.sizeBytes || 0} B`;
    const metaLine = [folderLabel, sizeFormatted, `${paramCount} parameter${paramCount === 1 ? "" : "s"}`]
      .filter(Boolean).join(" · ");

    const thumbUrl = valRecord.screenshotUrl || valRecord.crystalPreviewThumbUrl || valRecord.crystalDesignThumbUrl;
    return {
      r,
      valRecord,
      isBlocked,
      isSelected: selectedReportIds.has(r.id),
      metaLine,
      bucketClass,
      bucketLabel,
      reasonHtml,
      detailHtml,
      valBadge,
      valDetail,
      actionsHtml,
      thumbUrl
    };
  };

  if (filtered.length === 0) {
    const emptyMsg = `<tr><td colspan="7" style="text-align:center;color:var(--br-text-muted);padding:28px;">No reports match the active filter or search.</td></tr>`;
    tbody.innerHTML = emptyMsg;
    if (cardsGrid) cardsGrid.innerHTML = `<div class="card" style="grid-column:1 / -1;padding:28px;text-align:center;color:var(--br-text-muted);">No reports match the active filter or search.</div>`;
    updateSelectedCountUI();
    return;
  }

  const rows = filtered.map(buildRowModel);

  tbody.innerHTML = rows.map(m => {
    const safeId = escapeHtml(m.r.id);
    const evidence = m.valRecord.screenshotIsFailureEvidence === true;
    const thumbCell = m.thumbUrl
      ? `<img src="${escapeHtml(m.thumbUrl)}?t=${valRenderVersion}" loading="lazy" data-thumb="row" alt="${evidence ? "Error snapshot for " : "Preview of "}${escapeHtml(m.r.name)}" data-val-action="zoom" data-report-id="${safeId}" style="width:64px;height:40px;object-fit:cover;object-position:top;border-radius:6px;border:1px solid ${evidence ? "var(--br-danger-border)" : "var(--br-border)"};cursor:pointer;display:block;" title="${evidence ? "Viewer output when render failed — click to expand" : "Click to expand preview"}">`
      : `<span class="thumb-empty">No preview</span>`;

    return `
      <tr>
        <td class="check-cell">
          <input type="checkbox" class="report-checkbox" data-id="${safeId}" ${m.isSelected ? "checked" : ""} ${m.isBlocked ? "disabled" : ""}
                 aria-label="Include ${escapeHtml(m.r.name)} in this migration"
                 title="${m.isBlocked ? "Blocked reports cannot be migrated" : "Include in migration & validation"}"
                 data-lib-action="toggle" data-report-id="${safeId}">
        </td>
        <td>${thumbCell}</td>
        <td>
          <button type="button" class="report-name-btn" data-report-details="${safeId}" title="Show details for this report">${escapeHtml(m.r.name)}</button>
          <div class="report-meta">${escapeHtml(m.metaLine)}</div>
        </td>
        <td><span class="${m.bucketClass}">${m.bucketLabel}</span>${m.reasonHtml}</td>
        <td style="font-size:12px;color:var(--br-text-secondary);">${m.detailHtml}</td>
        <td style="font-size:12px;">${m.valBadge}${m.valDetail}</td>
        <td style="text-align:right;white-space:nowrap;">${m.actionsHtml}</td>
      </tr>
    `;
  }).join("");

  if (cardsGrid && isCardsView) {
    cardsGrid.innerHTML = rows.map(m => {
      const safeId = escapeHtml(m.r.id);
      const evidence = m.valRecord.screenshotIsFailureEvidence === true;
      let borderStyle = "border: 1px solid var(--br-border);";
      if (m.valRecord.status === "Passed" || m.valRecord.status === "Approved") borderStyle = "border: 1px solid var(--br-success-border);";
      else if (m.valRecord.status === "DataSourceOffline") borderStyle = "border: 1px solid var(--br-info-border);";
      else if (m.valRecord.status === "NeedsManualCheck") borderStyle = "border: 1px solid var(--br-warning-border);";
      else if (m.valRecord.status === "Failed") borderStyle = "border: 1px solid var(--br-danger-border);";

      let thumbHtml;
      if (m.thumbUrl) {
        thumbHtml = `
          <div style="height:148px;width:100%;background:var(--br-surface-alt);border-bottom:1px solid ${evidence ? "var(--br-danger-border)" : "var(--br-border)"};position:relative;overflow:hidden;cursor:pointer;" data-val-action="zoom" data-report-id="${safeId}">
            <img src="${escapeHtml(m.thumbUrl)}?t=${valRenderVersion}" data-thumb="card" alt="${evidence ? "Error output for " : "Preview of "}${escapeHtml(m.r.name)}" style="width:100%;height:100%;object-fit:cover;object-position:top;" loading="lazy">
            ${evidence ? `<div style="position:absolute;top:6px;left:6px;background:var(--br-danger);color:#fff;font-size:10.5px;font-weight:700;padding:2px 6px;border-radius:4px;">Viewer Error Output</div>` : ""}
            <div style="position:absolute;bottom:6px;right:6px;background:rgba(15,23,42,0.72);color:#fff;font-size:10.5px;padding:2px 6px;border-radius:4px;">Expand</div>
          </div>`;
      } else {
        thumbHtml = `
          <div style="height:105px;width:100%;background:var(--br-surface-alt);border-bottom:1px solid var(--br-border);display:flex;align-items:center;justify-content:center;color:var(--br-text-subtle);font-size:12px;padding:0 12px;text-align:center;">
            ${crystalRun ? "Crystal proof ready — click Compare" : convertedRun ? "Fidelity ledger ready — click Compare" : "Pending visual verification"}
          </div>`;
      }

      return `
        <div class="card" style="padding:0;overflow:visible;display:flex;flex-direction:column;border-radius:12px;${borderStyle}">
          ${thumbHtml}
          <div style="padding:13px 14px;flex:1;display:flex;flex-direction:column;">
            <div style="display:flex;justify-content:space-between;align-items:flex-start;margin-bottom:6px;gap:8px;flex-wrap:wrap;">
              <label style="display:flex;align-items:center;gap:6px;cursor:pointer;font-weight:700;font-size:13.5px;color:var(--br-text);word-break:break-word;">
                <input type="checkbox" class="report-checkbox" ${m.isSelected ? "checked" : ""} ${m.isBlocked ? "disabled" : ""} data-lib-action="toggle" data-report-id="${safeId}">
                <span>${escapeHtml(m.r.name)}</span>
              </label>
              <span class="${m.bucketClass}">${m.bucketLabel}</span>
            </div>
            <div class="report-meta" style="margin-bottom:6px;">${escapeHtml(m.metaLine)}</div>
            <div style="font-size:12px;color:var(--br-text-secondary);margin-bottom:6px;">${m.detailHtml}</div>
            <div style="font-size:12px;margin-bottom:10px;">${m.valBadge}${m.valDetail}${m.reasonHtml}</div>
            <div style="margin-top:auto;display:flex;justify-content:flex-end;align-items:center;padding-top:10px;border-top:1px solid var(--br-border-subtle);">${m.actionsHtml}</div>
          </div>
        </div>
      `;
    }).join("");
  }

  // Rows arrive in reading order rather than all at once.
  staggerRows(isCardsView ? cardsGrid : tbody, isCardsView ? ".card" : "tr");

  updateSelectedCountUI();
}

function handleReportCheckboxChange(reportId, checked) {
  if (checked) {
    selectedReportIds.add(reportId);
  } else {
    selectedReportIds.delete(reportId);
  }
  updateSelectedCountUI();
}

function toggleSelectAllReports(checked) {
  // Select-all used to ignore the active filter and happily include Blocked reports, which then
  // travelled into validation and upload only to be skipped there.
  const visible = getFilteredReports().filter(r => r.bucket !== "Blocked");
  if (checked) {
    visible.forEach(r => selectedReportIds.add(r.id));
  } else {
    visible.forEach(r => selectedReportIds.delete(r.id));
  }
  document.querySelectorAll(".report-checkbox:not([disabled])").forEach(cb => cb.checked = checked);
  const masterCb = document.getElementById("lib-select-all");
  if (masterCb) masterCb.checked = checked;
  updateSelectedCountUI();
}

function selectAllReady() {
  selectedReportIds.clear();
  reportsCache.forEach(r => {
    if ((r.bucket === "Clean" || r.bucket === "AutoFixed") && r.status !== "Excluded") {
      selectedReportIds.add(r.id);
    }
  });
  renderReportLibrary();
  showToast(`Selected ${selectedReportIds.size} compatible reports for migration.`);
}

function selectAllCleanAndAutoFix() {
  selectAllReady();
}

function updateSelectedCountUI() {
  const count = selectedReportIds.size;
  const total = reportsCache.length;

  const countEl = document.getElementById("lib-selected-count");
  if (countEl) countEl.innerText = count;

  const totalEl = document.getElementById("lib-total-count");
  if (totalEl) totalEl.innerText = total;

  // The master checkbox reflects the selectable rows actually on screen, not the whole cache.
  const selectable = getFilteredReports().filter(r => r.bucket !== "Blocked");
  const masterCb = document.getElementById("lib-select-all");
  if (masterCb) {
    const selectedVisible = selectable.filter(r => selectedReportIds.has(r.id)).length;
    masterCb.checked = selectable.length > 0 && selectedVisible === selectable.length;
    masterCb.indeterminate = selectedVisible > 0 && selectedVisible < selectable.length;
  }

  const btnFooter = document.getElementById("btn-footer-migrate-text");
  if (btnFooter) btnFooter.innerText = `Continue to Publish & Cutover (${count}) →`;

  // The primary CTA used to stay enabled at 0 selected.
  const btnFooterEl = btnFooter?.closest("button");
  if (btnFooterEl) {
    btnFooterEl.disabled = count === 0;
    btnFooterEl.title = count === 0 ? "Select at least one report to continue" : "";
  }

  const delModalCount = document.getElementById("del-modal-selected-count");
  if (delModalCount) delModalCount.innerText = count;

  const delModalTotal = document.getElementById("del-modal-total-count");
  if (delModalTotal) delModalTotal.innerText = total;

  const selectCleanBtn = document.getElementById("btn-select-clean-text");
  if (selectCleanBtn) {
    const eligible = reportsCache.filter(r => r.bucket === "Clean" || r.bucket === "AutoFixed").length;
    selectCleanBtn.innerText = `Select Ready (${eligible})`;
  }

  const runTextEl = document.getElementById("btn-run-validation-text");
  if (runTextEl) {
    runTextEl.innerText = count > 0
      ? `Validate Selected (${count})`
      : (total > 0 ? `Validate All (${total})` : "Validate All Reports");
  }

  // Proving re-converts with the full evidence set, which only Crystal produces.
  const proveBtn = document.getElementById("btn-prove-selected");
  if (proveBtn) {
    const crystal = typeof isCrystalRun === "function" && isCrystalRun();
    proveBtn.style.display = crystal ? "" : "none";
    proveBtn.innerText = count > 0 ? `Prove Selected (${count})` : "Prove (recommended set)";
  }
  if (typeof syncStep2ScenarioHighlight === "function") syncStep2ScenarioHighlight();
}

// Captures the full evidence set for reports that were converted without it. With nothing selected it
// asks the server for the recommended set: every report whose first pass left a question open, plus a
// 5% control sample of the clean ones — without the control, "clean" is an assertion, not a measurement.
async function proveSelectedReports() {
  if (!currentRun) return;

  let ids = Array.from(selectedReportIds);
  let how = `${ids.length} selected report(s)`;

  if (ids.length === 0) {
    let selection;
    try {
      selection = await Api.getCrystalProofSelection(currentRun.id);
    } catch (err) {
      showToast(err?.message || "Could not work out which reports to prove.", true);
      return;
    }
    ids = (selection?.reports || []).map(r => r.reportId);
    if (ids.length === 0) {
      showToast("Nothing to prove: no report has been converted yet.");
      return;
    }
    how = `${selection.flaggedCount} report(s) that need a closer look and ${selection.controlCount} clean control(s)`;
    if (!confirm(`Prove ${how}?\n\nEach one is converted again with every snapshot and diff image, which takes longer than the first pass.`)) {
      return;
    }
  }

  try {
    await Api.proveCrystalReports(currentRun.id, ids);
    showToast(`Proving ${how}. The conversion runs in the background; the rows update as it goes.`);
  } catch (err) {
    showToast(err?.message || "The proving pass could not be started.", true);
  }
}


async function startMigrationWithSelected() {
  if (!currentRun) return;
  if (selectedReportIds.size === 0) {
    showToast("Please select at least one report to migrate.");
    return;
  }

  await withButtonProgress(
    "btn-footer-migrate",
    "Saving Selection...",
    "Preparing Selected Reports for Publish",
    async () => {
      try {
        await Api.selectReports(currentRun.id, Array.from(selectedReportIds));
        switchTab("publish");
      } catch (err) {
        showToast("Publish navigation error: " + err.message);
      }
    },
    `Updating ${selectedReportIds.size} selected report(s)...`
  );
}

function filterReportLibrary() {
  renderReportLibrary();
}

// The overview figures are the readiness filter: the one pressed is the one applied.
function setLibraryFilter(filter) {
  currentLibFilter = filter;
  document.querySelectorAll("#library-filter-chips [data-filter]").forEach(c => {
    const on = c.dataset.filter === filter;
    c.classList.toggle("active", on);
    c.setAttribute("aria-pressed", String(on));
  });
  renderReportLibrary();
}

async function runAssessmentAndGoToDashboard() {
  if (!currentRun) return;
  await withButtonProgress(
    "btn-run-assessment",
    "Assessing...",
    "Running Compatibility Assessment",
    async (opId) => {
      await Api.checkEstate(currentRun.id);
      for (let i = 0; i < 15; i++) {
        await new Promise(r => setTimeout(r, 400));
        const poll = await Api.pollState(currentRun.id);
        if (poll && poll.status === "Analysed") break;
        updateActivity(opId, "Evaluating RDL schemas & compatibility rules...", Math.min(90, 20 + i * 5));
      }
      await refreshDashboardState();
      switchTab("assess");
    },
    "Analyzing RDL schemas, expressions, datasources, and assemblies..."
  );
}

// -----------------------------------------------------------------------------
// Step 2: Assessment KPI Tiles
// -----------------------------------------------------------------------------
/// Kept as the public entry point used by the poller and by switchTab. It no longer reads its own
/// counters from pollState: if the server reports more reports than the table holds, the table is
/// stale (or its fetch failed), so we re-fetch rather than render two disagreeing numbers.
async function refreshDashboardState(knownPoll) {
  if (!currentRun) return;
  const runId = currentRun.id;
  try {
    const poll = knownPoll || await Api.pollState(runId);
    if (!currentRun || currentRun.id !== runId) return;
    const serverTotal = poll?.reportsTotal || 0;
    const localTotal = reportsCache?.length || 0;

    if (!libraryLoaded || libraryLoadError || serverTotal !== localTotal) {
      await refreshLibraryState();
      return;
    }

    renderAssessmentTiles();
  } catch (err) {
    console.warn("Dashboard refresh error:", err);
  }
}

function setBarAndPct(idPrefix, pct) {
  const pctEl = document.getElementById(`${idPrefix}-pct`);
  const barEl = document.getElementById(`${idPrefix}-bar`);
  if (pctEl) pctEl.innerText = `${pct}%`;
  if (barEl) barEl.style.width = `${pct}%`;
}

async function recheckEstate() {
  if (!currentRun) return;
  await withButtonProgress(
    "btn-recheck-estate",
    "Re-evaluating...",
    "Re-running Compatibility Assessment",
    async () => {
      if (isConvertedRun()) {
        await Api.reclassifyRun(currentRun.id);
        await refreshLibraryState();
        showToast("Conversion classification and fidelity summary refreshed.");
        return;
      }
      await Api.checkEstate(currentRun.id);
      for (let i = 0; i < 15; i++) {
        await new Promise(r => setTimeout(r, 400));
        const poll = await Api.pollState(currentRun.id);
        if (poll && poll.status === "Analysed") break;
      }
      await refreshDashboardState();
      showToast("Assessment updated.");
    },
    "Re-evaluating compatibility rules across staged reports..."
  );
}

// -----------------------------------------------------------------------------
// Step 2: Crystal AI Recovery (failed or missed Crystal conversions across ALL Settings AI models).
// On demand only: re-runs failed/incomplete Crystal reports with AI enabled and no designer images.
// -----------------------------------------------------------------------------
let crystalAiRecoverPollTimer = null;
let crystalAiRecoverRunId = null;

async function refreshCrystalAiRecoveryPanel() {
  const card = document.getElementById("assess-crystal-ai-card");
  if (!card) return;

  if (!currentRun || !isCrystalRun()) {
    card.style.display = "none";
    stopCrystalAiRecoverPolling();
    return;
  }

  const runId = currentRun.id;
  let data;
  try {
    data = await Api.getCrystalAiRecoverStatus(runId);
  } catch (err) {
    card.style.display = "block";
    setCrystalAiRecoverStatus("Could not load Crystal AI recovery status: " + (err?.message || "unknown error"));
    return;
  }
  if (!currentRun || currentRun.id !== runId) return;

  const list = Array.isArray(data?.recoverable) ? data.recoverable : [];
  if (!data || data.applicable === false || (!data.running && list.length === 0)) {
    card.style.display = "none";
    stopCrystalAiRecoverPolling();
    return;
  }

  card.style.display = "block";
  window.__lastCrystalAiData = data;
  renderCrystalAiRecoveryPanel(data, list);
  if (typeof syncStep2ScenarioHighlight === "function") syncStep2ScenarioHighlight();

  if (data.running) {
    startCrystalAiRecoverPolling(runId);
  } else if (crystalAiRecoverRunId === runId && crystalAiRecoverPollTimer) {
    stopCrystalAiRecoverPolling();
    showToast("Crystal AI recovery finished.");
    await refreshLibraryState();
  }
}

function setCrystalAiRecoverStatus(text) {
  const el = document.getElementById("assess-crystal-ai-status");
  if (el) el.textContent = text;
}

function renderCrystalAiRecoveryPanel(data, list) {
  const cfgBtn = document.getElementById("btn-crystal-ai-configure");
  if (cfgBtn) cfgBtn.style.display = data.configured ? "none" : "inline-flex";

  const providerLabel = data.model ? `${data.provider} (${data.model})` : (data.provider || "configured provider");
  const btn = document.getElementById("btn-crystal-ai-recover-bulk");
  if (btn) {
    btn.disabled = !!data.running || !data.configured || list.length === 0;
    btn.innerText = data.running
      ? "Recovering…"
      : list.length > 0
        ? `Resolve ${list.length} with AI`
        : "Resolve Failed / Missed with AI";
    btn.title = !data.configured
      ? (data.reason || "Configure an API key in Settings -> AI.")
      : `Re-run conversion with AI enabled (${providerLabel}) on failed/missed reports.`;
  }

  const parts = [];
  if (data.failedCount > 0) parts.push(`${data.failedCount} failed`);
  if (data.missedCount > 0) parts.push(`${data.missedCount} with missed/partial items`);
  if (data.running) {
    setCrystalAiRecoverStatus(`Running Crystal AI recovery with ${providerLabel}…`);
  } else if (!data.configured) {
    setCrystalAiRecoverStatus(`${parts.join(" · ")}. Configure an AI key in Settings -> AI (OpenAI, Gemini, Anthropic, or Azure OpenAI) to resolve them.`);
  } else {
    setCrystalAiRecoverStatus(`${parts.join(" · ")}. Active model: ${providerLabel}. Click Resolve to fix with AI and re-convert.`);
  }

  const body = document.getElementById("assess-crystal-ai-body");
  if (!body) return;
  if (list.length === 0) {
    body.innerHTML = '<p style="margin:0;font-size:12.5px;color:var(--br-text-muted);">No failed or missed Crystal reports remaining.</p>';
    return;
  }

  body.innerHTML = '<div class="table-scroll" style="max-height:240px;border:1px solid var(--br-border);border-radius:10px;background:var(--br-surface);">'
    + "<table><thead><tr><th>Report</th><th>Issue</th><th>Details</th><th></th></tr></thead><tbody>"
    + list.map(item => {
      const pillCls = item.kind === "failed" ? "pill fail" : "pill warn";
      const pillText = item.kind === "failed" ? "Failed" : "Missed / Gaps";
      const rateText = item.conversionRate != null ? `${Number(item.conversionRate).toFixed(1).replace(/\.0$/, "")}%` : "—";
      const gapParts = [];
      if (item.noEquivalentCount > 0) gapParts.push(`${item.noEquivalentCount} no equiv`);
      if (item.unmappedCount > 0) gapParts.push(`${item.unmappedCount} unmapped`);
      if (item.approximatedCount > 0) gapParts.push(`${item.approximatedCount} approx`);
      return "<tr>"
        + "<td><strong>" + escapeHtml(item.name || "") + "</strong>"
        + '<div class="mono" style="font-size:11px;color:var(--br-text-muted);">' + escapeHtml(item.path || "") + "</div></td>"
        + `<td><span class="${pillCls}">${escapeHtml(pillText)}</span> <span style="font-size:11.5px;color:var(--br-text-secondary);">${escapeHtml(rateText)}</span></td>`
        + '<td style="font-size:12px;">' + escapeHtml(gapParts.length > 0 ? gapParts.join(" · ") : (item.summary || "")) + "</td>"
        + `<td style="text-align:right;"><button type="button" class="btn2 btn-sm" data-crystal-ai-fix="${escapeHtml(item.reportId)}" ${data.running || !data.configured ? "disabled" : ""}>Fix with AI</button></td>`
        + "</tr>";
    }).join("")
    + "</tbody></table></div>";

  body.querySelectorAll("[data-crystal-ai-fix]").forEach(el => {
    el.addEventListener("click", () => runCrystalAiRecovery([el.getAttribute("data-crystal-ai-fix")]));
  });
}

function toggleCrystalAiRecoverBody() {
  const body = document.getElementById("assess-crystal-ai-body");
  const btn = document.getElementById("btn-toggle-crystal-ai-body");
  if (!body) return;
  const open = body.style.display === "none";
  body.style.display = open ? "block" : "none";
  if (btn) {
    btn.setAttribute("aria-expanded", open ? "true" : "false");
    btn.innerText = open ? "Reports ▴" : "Reports ▾";
  }
}

async function runCrystalAiRecovery(reportIds = null) {
  if (!currentRun || !isCrystalRun()) return;
  const btn = document.getElementById("btn-crystal-ai-recover-bulk");
  if (btn) { btn.disabled = true; btn.innerText = "Starting…"; }
  try {
    const res = await Api.recoverCrystalWithAi(currentRun.id, Array.isArray(reportIds) ? reportIds : null);
    showToast(`Started AI recovery for ${res?.targetedCount || 1} Crystal report(s) using ${res?.provider || "AI"} (${res?.model || ""}).`);
    startCrystalAiRecoverPolling(currentRun.id);
    await refreshCrystalAiRecoveryPanel();
  } catch (err) {
    showToast(err?.message || "Could not start Crystal AI recovery.", true);
    await refreshCrystalAiRecoveryPanel();
  }
}

function startCrystalAiRecoverPolling(runId) {
  if (crystalAiRecoverPollTimer && crystalAiRecoverRunId === runId) return;
  stopCrystalAiRecoverPolling();
  crystalAiRecoverRunId = runId;
  crystalAiRecoverPollTimer = setInterval(() => {
    if (!currentRun || currentRun.id !== runId) { stopCrystalAiRecoverPolling(); return; }
    refreshCrystalAiRecoveryPanel();
    refreshAiAutoFixPanel();
  }, 3000);
}

function stopCrystalAiRecoverPolling() {
  if (crystalAiRecoverPollTimer) clearInterval(crystalAiRecoverPollTimer);
  crystalAiRecoverPollTimer = null;
  crystalAiRecoverRunId = null;
}

async function refreshAiAutoFixPanel() {
  const card = document.getElementById("assess-ai-autofix-card");
  const banner = document.getElementById("assess-ai-escalation-banner");
  if (!card) return;

  if (!currentRun) {
    card.style.display = "none";
    if (banner) banner.style.display = "none";
    window.__aiRepairedMap = new Map();
    window.__lastAiAutoFixData = null;
    window.__lastCrystalAiData = null;
    window.__lastDepVerifyBrokenCount = 0;
    stopAiAutoFixPolling();
    return;
  }

  const runId = currentRun.id;
  if (aiAutoFixSelectedRunId !== runId) {
    aiAutoFixSelectedRunId = runId;
    aiAutoFixSelectedIds = new Set();
    window.__aiRepairedMap = new Map();
    window.__lastAiAutoFixData = null;
    window.__lastDepVerifyBrokenCount = 0;
  }

  let data;
  try {
    data = await Api.getAiAutoFixStatus(runId);
  } catch (err) {
    card.style.display = "block";
    setAiAutoFixStatus("Could not load AI Auto-Fix status: " + (err?.message || "unknown error"));
    return;
  }
  if (!currentRun || currentRun.id !== runId) return;

  const list = Array.isArray(data?.eligible) ? data.eligible : [];
  const repaired = Array.isArray(data?.repaired) ? data.repaired : [];
  const escalated = Array.isArray(data?.escalated) ? data.escalated : [];
  const queryPending = Array.isArray(data?.queryPending) ? data.queryPending : [];

  const prevSize = window.__aiRepairedMap?.size || 0;
  window.__aiRepairedMap = new Map(repaired.map(r => [r.reportId, r]));
  window.__lastAiAutoFixData = data;

  renderEscalationBanner(data, escalated);

  if (!data || (!data.running && list.length === 0 && repaired.length === 0 && queryPending.length === 0 && data.readyCount === 0 && data.acceptedCount === 0)) {
    card.style.display = "none";
    stopAiAutoFixPolling();
    if (typeof syncStep2ScenarioHighlight === "function") syncStep2ScenarioHighlight();
    return;
  }

  card.style.display = "block";
  renderAiAutoFixPanel(data, list, repaired, queryPending);
  if (window.__aiRepairedMap.size > 0 || prevSize !== window.__aiRepairedMap.size) {
    renderReportLibrary();
  }
  if (typeof syncStep2ScenarioHighlight === "function") syncStep2ScenarioHighlight();

  if (data.running) {
    startAiAutoFixPolling(runId);
  } else if (aiAutoFixRunId === runId && aiAutoFixPollTimer) {
    stopAiAutoFixPolling();
    showToast("AI Auto-Fix & Verify completed.");
    await refreshLibraryState();
  }
}

function setAiAutoFixStatus(text) {
  const el = document.getElementById("assess-ai-autofix-status");
  if (el) el.textContent = text;
}

function updateAiAutoFixBulkButton() {
  const btn = document.getElementById("btn-ai-autofix-run-bulk");
  if (!btn) return;
  const checkboxes = document.querySelectorAll("#assess-ai-autofix-body [data-ai-fix-sel]");
  if (checkboxes.length === 0) return;
  const selected = aiAutoFixSelectedIds.size;
  const total = checkboxes.length;
  btn.innerText = selected > 0 && selected < total
    ? `Auto-Fix ${selected} Selected`
    : `Run AI Auto-Fix (${selected > 0 ? selected : total})`;
}

function renderAiAutoFixPanel(data, list, repaired, queryPending) {
  const cfgBtn = document.getElementById("btn-ai-autofix-configure");
  if (cfgBtn) cfgBtn.style.display = data.configured ? "none" : "inline-flex";

  if (aiAutoFixSelectedIds.size === 0 && data.autoFixEnabled && list.length > 0) {
    list.forEach(item => { if (item?.reportId) aiAutoFixSelectedIds.add(item.reportId); });
  }

  const providerLabel = data.model ? `${data.provider} (${data.model})` : (data.provider || "configured provider");
  const btn = document.getElementById("btn-ai-autofix-run-bulk");
  if (btn) {
    btn.disabled = !!data.running || !data.configured || list.length === 0;
    btn.innerText = data.running
      ? "Verifying with AI…"
      : list.length > 0
        ? `Run AI Auto-Fix (${aiAutoFixSelectedIds.size > 0 ? aiAutoFixSelectedIds.size : list.length})`
        : "Run AI Auto-Fix & Verify";
    btn.title = !data.configured
      ? (data.reason || "Configure an API key in Settings -> AI.")
      : `Run verified 3-attempt AI repair (${providerLabel}). Credentials stay masked; Query changes pause for approval.`;
  }

  const totalFixes = repaired.reduce((sum, r) => sum + (Number(r.appliedCount) || (Array.isArray(r.edits) ? r.edits.length : 0)), 0);
  aiAutoFixToggleClosedLabel = repaired.length > 0 && totalFixes > 0
    ? `See ${totalFixes} AI Fix${totalFixes === 1 ? "" : "es"} ▾`
    : "Reports ▾";

  const summaryBits = [];
  if (list.length > 0) summaryBits.push(`${list.length} report${list.length === 1 ? "" : "s"} below Full / with errors`);
  if (repaired.length > 0) summaryBits.push(`${repaired.length} repaired by AI (${totalFixes} fix${totalFixes === 1 ? "" : "es"} applied)`);
  if (queryPending.length > 0) summaryBits.push(`${queryPending.length} waiting for Query Accept`);

  if (data.running) {
    setAiAutoFixStatus(`Running verified AI Auto-Fix (up to 3 attempts per report) with ${providerLabel}…`);
  } else if (!data.configured) {
    setAiAutoFixStatus(`${summaryBits.join(" · ") || "AI provider not configured"}. Configure a key in Settings -> AI to enable Auto-Fix.`);
  } else {
    const modeNote = data.autoApplySafeFixes
      ? "Safe layout/expression fixes auto-apply on verification; Query edits require Accept."
      : "Manual Accept required for all changes.";
    setAiAutoFixStatus(`${summaryBits.join(" · ") || "Ready"}. ${modeNote}`);
  }

  const body = document.getElementById("assess-ai-autofix-body");
  if (!body) return;

  if (queryPending.length > 0 && body.style.display === "none") {
    body.style.display = "block";
  }
  const toggleBtn = document.getElementById("btn-toggle-ai-autofix-body");
  if (toggleBtn) {
    const isOpen = body.style.display !== "none";
    toggleBtn.setAttribute("aria-expanded", isOpen ? "true" : "false");
    toggleBtn.innerText = isOpen ? "Hide AI Fixes ▴" : aiAutoFixToggleClosedLabel;
  }

  const queryNoticeHtml = queryPending.length > 0
    ? `<div class="note" style="margin-bottom:10px;border-color:var(--br-warn, #d97706);">
        <strong>Query / Fields Changes Awaiting Your Approval (${queryPending.length}):</strong>
        ${queryPending.map(q => `<div style="display:flex;justify-content:space-between;align-items:center;gap:8px;margin-top:6px;">
          <span>${escapeHtml(q.reportName || "Report")} — review SQL diff &amp; parameters before accepting.</span>
          <button type="button" class="btn2 btn-sm" data-ai-fix-inspect="${escapeHtml(q.reportId)}">Review Query Diff →</button>
        </div>`).join("")}
      </div>`
    : "";

  const repairedHtml = repaired.length > 0
    ? `<div style="margin-bottom:${list.length > 0 ? "12px" : "0"};display:flex;flex-direction:column;gap:6px;">
        <div style="font-size:12px;font-weight:700;color:var(--br-text-secondary);">AI Repaired &amp; Verified Reports (${repaired.length})</div>
        ${repaired.map(rep => {
          const edits = Array.isArray(rep.edits) ? rep.edits : [];
          const unresolved = Array.isArray(rep.unresolved) ? rep.unresolved : [];
          const badgeCls = rep.status === "Accepted" ? "pill ok" : "pill warn";
          const badgeText = rep.autoApplied
            ? "Auto-Fixed & Applied"
            : rep.status === "Accepted"
              ? "Accepted & Applied"
              : rep.containsQueryChanges
                ? "Ready — Query Approval Needed"
                : "Ready to Apply";
          return `<details class="card bm-repaired-item" ${repaired.length === 1 ? "open" : ""} style="padding:8px 12px;background:var(--br-surface);border-color:var(--br-border);">
            <summary style="cursor:pointer;list-style:none;display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap;">
              <div style="min-width:0;">
                <strong><span class="bm-caret" aria-hidden="true">▸</span>${escapeHtml(rep.reportName || "Report")}</strong>
                <span class="${badgeCls}" style="margin-left:6px;font-size:10.5px;">${escapeHtml(badgeText)}</span>
                <span style="font-size:11.5px;color:var(--br-text-muted);margin-left:6px;">${escapeHtml(String(rep.appliedCount || edits.length))} fix(es) · ${escapeHtml(String(rep.attemptsUsed || 1))} attempt(s) — click to show/hide details</span>
              </div>
              <div style="display:flex;gap:6px;flex-wrap:wrap;">
                <button type="button" class="btn2 btn-sm" data-ai-fix-inspect="${escapeHtml(rep.reportId)}">View Diff →</button>
                ${rep.status === "Ready"
                  ? `<button type="button" class="btn btn-sm" data-ai-fix-accept="${escapeHtml(rep.reportId)}">Accept Fix</button>`
                  : ""}
                ${rep.hasOriginal && rep.status === "Accepted"
                  ? `<button type="button" class="btn2 btn-sm" data-ai-fix-revert="${escapeHtml(rep.reportId)}">Revert</button>`
                  : ""}
              </div>
            </summary>
            <div style="margin-top:10px;padding-top:8px;border-top:1px solid var(--br-border);">
              <div class="mono" style="font-size:11px;color:var(--br-text-muted);">${escapeHtml(rep.path || "")}</div>
              ${rep.summary ? `<div style="font-size:12.5px;margin-top:6px;color:var(--br-text);">${escapeHtml(rep.summary)}</div>` : ""}
              ${edits.length > 0
                ? `<div style="margin-top:8px;display:flex;flex-direction:column;gap:5px;">
                    ${edits.map(e => `<div style="font-size:12px;padding:6px 8px;border-radius:6px;background:var(--br-surface-alt);border:1px solid var(--br-border);">
                      ${e.finding ? `<div><strong style="color:var(--br-warn-text, #b45309);">Issue:</strong> ${escapeHtml(e.finding)}</div>` : ""}
                      <div><strong style="color:var(--br-success-text, #15803d);">Fixed:</strong> <code>${escapeHtml(e.operation || "")}</code> on <code>${escapeHtml(e.target || "")}</code> — ${escapeHtml(e.reason || "")}${e.change ? ` <span class="mono" style="color:var(--br-text-muted);">(${escapeHtml(e.change)})</span>` : ""}</div>
                    </div>`).join("")}
                  </div>`
                : ""}
              ${unresolved.length > 0
                ? `<div style="margin-top:8px;font-size:12px;color:var(--br-text-secondary);">
                    <strong>Remaining Manual / External Notes (${unresolved.length}):</strong>
                    <ul style="margin:4px 0 0 18px;padding:0;">
                      ${unresolved.map(u => `<li><strong>${escapeHtml(u.finding || "")}:</strong> ${escapeHtml(u.reason || "")}</li>`).join("")}
                    </ul>
                  </div>`
                : ""}
            </div>
          </details>`;
        }).join("")}
      </div>`
    : "";

  if (list.length === 0) {
    body.innerHTML = queryNoticeHtml + repairedHtml
      + (repaired.length === 0 ? '<p style="margin:0;font-size:12.5px;color:var(--br-text-muted);">No unfixed reports below Full remaining.</p>' : "");
    return;
  }

  const allChecked = list.length > 0 && list.every(item => aiAutoFixSelectedIds.has(item.reportId));
  body.innerHTML = queryNoticeHtml + repairedHtml
    + '<div class="table-scroll" style="max-height:260px;border:1px solid var(--br-border);border-radius:10px;background:var(--br-surface);">'
    + `<table><thead><tr><th style="width:28px;"><input type="checkbox" data-ai-fix-sel-all ${allChecked ? "checked" : ""} aria-label="Select all eligible reports"></th><th>Report</th><th>Readiness / Rate</th><th>AI Status</th><th style="text-align:right;">Action</th></tr></thead><tbody>`
    + list.map(item => {
      const checked = aiAutoFixSelectedIds.has(item.reportId) ? "checked" : "";
      const pillCls = item.escalationReady ? "pill fail"
        : item.containsQueryChanges ? "pill warn"
          : item.planStatus === "Accepted" ? "pill ok"
            : item.bucket === "Blocked" ? "pill fail" : "pill warn";
      const statusText = item.escalationReady ? "3 Attempts Failed — Escalate"
        : item.containsQueryChanges ? "Query Approval Needed"
          : item.autoApplied ? "Auto-Fixed & Staged"
            : item.planStatus || item.bucket || "Eligible";
      const rateText = item.conversionRate != null ? `${Number(item.conversionRate).toFixed(1).replace(/\.0$/, "")}%` : "—";
      return "<tr>"
        + `<td><input type="checkbox" data-ai-fix-sel="${escapeHtml(item.reportId)}" ${checked} aria-label="Opt in ${escapeHtml(item.name || "report")}"></td>`
        + `<td><strong>${escapeHtml(item.name || "")}</strong><div class="mono" style="font-size:11px;color:var(--br-text-muted);">${escapeHtml(item.path || "")}</div></td>`
        + `<td><span style="font-size:12px;">${escapeHtml(item.blockReasonCode || item.bucket || "")} (${escapeHtml(rateText)})</span></td>`
        + `<td><span class="${pillCls}">${escapeHtml(statusText)}</span></td>`
        + `<td style="text-align:right;white-space:nowrap;">
            <button type="button" class="btn2 btn-sm" data-ai-fix-inspect="${escapeHtml(item.reportId)}">Inspect</button>
            <button type="button" class="btn2 btn-sm" data-ai-fix-one="${escapeHtml(item.reportId)}" ${data.running || !data.configured ? "disabled" : ""}>Fix Now →</button>
           </td>`
        + "</tr>";
    }).join("")
    + "</tbody></table></div>";
  updateAiAutoFixBulkButton();
}

function renderEscalationBanner(data, escalated) {
  const banner = document.getElementById("assess-ai-escalation-banner");
  if (!banner) return;
  if (!Array.isArray(escalated) || escalated.length === 0) {
    banner.style.display = "none";
    banner.innerHTML = "";
    return;
  }

  banner.style.display = "block";
  banner.innerHTML = `
    <div style="display:flex;flex-direction:column;gap:10px;">
      <div style="display:flex;justify-content:space-between;align-items:flex-start;gap:10px;flex-wrap:wrap;">
        <div>
          <strong style="font-size:13.5px;color:var(--br-danger-text, #b91c1c);">Escalation Ready: ${escalated.length} Report(s) Could Not Verify After 3 AI Attempts</strong>
          <div style="font-size:12.5px;color:var(--br-text-secondary);margin-top:2px;">
            Confirm 1-click escalation to Bold Reports Support (<code>support@boldreports.com</code>). Includes issue summary, runtime errors, all 3 Q&amp;A attempts, and credential-masked RDLs (zero DB passwords/tokens).
          </div>
        </div>
      </div>
      ${escalated.map(esc => `
        <div class="card" style="padding:10px 12px;background:var(--br-surface);border-color:var(--br-border);">
          <div style="display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap;">
            <div style="min-width:0;">
              <strong>${escapeHtml(esc.reportName || "Report")}</strong>
              <span class="pill fail" style="margin-left:6px;font-size:10.5px;">${escapeHtml(String(esc.attemptsUsed || 3))}/3 Attempts Failed</span>
              <div style="font-size:12px;color:var(--br-text-muted);margin-top:3px;">${escapeHtml(esc.summary || "")}</div>
            </div>
            <div style="display:flex;gap:6px;flex-wrap:wrap;align-items:center;">
              <button type="button" class="btn2 btn-sm" data-ai-fix-inspect="${escapeHtml(esc.reportId)}">Inspect Q&amp;A</button>
              ${data.smtpConfigured
                ? `<button type="button" class="btn btn-sm" data-escalate-action="smtp" data-report-id="${escapeHtml(esc.reportId)}">Send to Support Now</button>`
                : ""}
              <button type="button" class="btn2 btn-sm" data-escalate-action="mailclient" data-report-id="${escapeHtml(esc.reportId)}">Open Mail App</button>
              <button type="button" class="btn2 btn-sm" data-escalate-action="download" data-report-id="${escapeHtml(esc.reportId)}">Download Package (.zip)</button>
            </div>
          </div>
        </div>`).join("")}
    </div>`;
}

let aiAutoFixToggleClosedLabel = "Reports ▾";

function toggleAiAutoFixBody() {
  const body = document.getElementById("assess-ai-autofix-body");
  const btn = document.getElementById("btn-toggle-ai-autofix-body");
  if (!body) return;
  const open = body.style.display === "none";
  body.style.display = open ? "block" : "none";
  if (btn) {
    btn.setAttribute("aria-expanded", open ? "true" : "false");
    btn.innerText = open ? "Hide AI Fixes ▴" : aiAutoFixToggleClosedLabel;
  }
}

async function acceptAiFixFromStep2(reportId, triggerBtn) {
  if (!currentRun || !reportId) return;
  const orig = triggerBtn ? triggerBtn.innerText : "";
  if (triggerBtn) { triggerBtn.disabled = true; triggerBtn.innerText = "Applying…"; }
  try {
    const res = await Api.acceptAiFix(currentRun.id, reportId);
    showToast(res?.message || "Accepted verified AI changes into staging.");
    await refreshLibraryState();
  } catch (err) {
    showToast(err?.message || "Could not accept AI fix.", true);
  } finally {
    if (triggerBtn) { triggerBtn.disabled = false; triggerBtn.innerText = orig; }
  }
}

async function revertAiFixFromStep2(reportId, triggerBtn) {
  if (!currentRun || !reportId) return;
  const orig = triggerBtn ? triggerBtn.innerText : "";
  if (triggerBtn) { triggerBtn.disabled = true; triggerBtn.innerText = "Reverting…"; }
  try {
    const res = await Api.revertAiFix(currentRun.id, reportId);
    showToast(res?.message || "Reverted staged report to .original.rdl.");
    await refreshLibraryState();
  } catch (err) {
    showToast(err?.message || "Could not revert report.", true);
  } finally {
    if (triggerBtn) { triggerBtn.disabled = false; triggerBtn.innerText = orig; }
  }
}

async function runBulkAiAutoFix(reportIds = null) {
  if (!currentRun) return;
  const targetIds = Array.isArray(reportIds)
    ? reportIds
    : aiAutoFixSelectedIds.size > 0 ? Array.from(aiAutoFixSelectedIds) : null;
  const allowQueryEdits = !!document.getElementById("chk-ai-autofix-query")?.checked;
  const btn = document.getElementById("btn-ai-autofix-run-bulk");
  if (btn) { btn.disabled = true; btn.innerText = "Starting…"; }
  try {
    const res = await Api.runAiAutoFix(currentRun.id, {
      reportIds: targetIds,
      allowQueryEdits,
      includeVisuals: true
    });
    if (res?.started) {
      showToast(`Started verified AI Auto-Fix on ${res.targetedCount || 1} report(s).`);
      startAiAutoFixPolling(currentRun.id);
    } else {
      showToast(res?.message || "No reports needed AI Auto-Fix.");
    }
    await refreshAiAutoFixPanel();
  } catch (err) {
    showToast(err?.message || "Could not start AI Auto-Fix.", true);
    await refreshAiAutoFixPanel();
  }
}

async function handleEscalationAction(reportId, method, triggerBtn) {
  if (!currentRun || !reportId) return;
  const origText = triggerBtn ? triggerBtn.innerText : "";
  if (triggerBtn) { triggerBtn.disabled = true; triggerBtn.innerText = "Preparing…"; }
  try {
    const replyInput = document.getElementById(`esc-reply-${reportId}`)?.value?.trim() || "";
    const notesInput = document.getElementById(`esc-notes-${reportId}`)?.value?.trim() || "";
    const res = await Api.escalateAiFailure(currentRun.id, reportId, {
      method,
      replyTo: replyInput || null,
      notes: notesInput || null
    });
    if (res?.success) {
      showToast(res.message || (method === "download"
        ? `Downloaded sanitized escalation package (${res.fileName || ".zip"}).`
        : "Support escalation triggered."));
    } else {
      showToast(res?.message || "Could not complete escalation.", true);
    }
  } catch (err) {
    showToast("Support escalation failed: " + (err?.message || "unknown error"), true);
  } finally {
    if (triggerBtn) { triggerBtn.disabled = false; triggerBtn.innerText = origText; }
  }
}

function startAiAutoFixPolling(runId) {
  if (aiAutoFixPollTimer && aiAutoFixRunId === runId) return;
  stopAiAutoFixPolling();
  aiAutoFixRunId = runId;
  aiAutoFixPollTimer = setInterval(() => {
    if (!currentRun || currentRun.id !== runId) { stopAiAutoFixPolling(); return; }
    refreshAiAutoFixPanel();
  }, 3000);
}

function stopAiAutoFixPolling() {
  if (aiAutoFixPollTimer) clearInterval(aiAutoFixPollTimer);
  aiAutoFixPollTimer = null;
  aiAutoFixRunId = null;
}

function syncStep2ScenarioHighlight() {
  if (typeof setButtonTone !== "function") return;

  const valList = validationSummaryCache?.reports || [];
  const valValidatedCount = valList.filter(v => v.status && v.status !== "NotValidated").length;
  const valFailedCount = valList.filter(v => v.status === "Failed").length;
  const offlineCount = valList.filter(v => v.status === "DataSourceOffline").length;
  const awaitingApprovalCount = (reportsCache || []).filter(r => r.status === "AwaitingReview").length;
  const selectedCount = typeof selectedReportIds !== "undefined" ? selectedReportIds.size : 0;
  const cleanCount = (reportsCache || []).filter(r => r.bucket === "Clean" || r.bucket === "AutoFixed").length;
  const dsCount = Number(document.getElementById("assess-ds-count")?.textContent || "0") || 0;

  const aiData = window.__lastAiAutoFixData || null;
  const aiEligible = aiData?.eligibleCount || 0;
  const aiConfigured = !!aiData?.configured;
  const aiEnabled = !!aiData?.autoFixEnabled;
  const aiQueryPending = (aiData?.queryPending?.length || 0) > 0;
  const aiEscalated = (aiData?.escalated?.length || 0) > 0;

  const crystalData = window.__lastCrystalAiData || null;
  const crystalRecoverable = (typeof isCrystalRun === "function" && isCrystalRun())
    ? (crystalData?.recoverable?.length || 0)
    : 0;
  const crystalConfigured = !!crystalData?.configured;
  const brokenDeps = window.__lastDepVerifyBrokenCount || 0;

  // Reset all competing Step 2 buttons first so only ONE primary CTA lights up per scenario.
  [
    "btn-run-render-validation",
    "btn-footer-migrate",
    "btn-ai-autofix-run-bulk",
    "btn-ai-autofix-configure",
    "btn-crystal-ai-recover-bulk",
    "btn-crystal-ai-configure",
    "btn-verify-links"
  ].forEach(id => setButtonTone(id, "secondary", false));
  ["btn-bulk-approve", "btn-select-clean"].forEach(id => setButtonTone(id, "ghost", false));
  setButtonTone("btn-assess-ds-drawer", offlineCount > 0 && dsCount > 0 ? "warn-outline" : "secondary", false);

  const runTextEl = document.getElementById("btn-run-validation-text");
  if (runTextEl) {
    if (valValidatedCount > 0 && valFailedCount === 0) {
      runTextEl.innerText = "↻ Re-validate Visuals";
    } else {
      runTextEl.innerText = selectedCount > 0
        ? `Validate Selected (${selectedCount})`
        : ((reportsCache?.length || 0) > 0 ? `Validate All (${reportsCache.length})` : "Validate All Reports");
    }
  }

  // Scenario Priority Ladder:
  if (aiQueryPending) {
    document.querySelectorAll("#assess-ai-autofix-body [data-ai-fix-inspect]").forEach(b => setButtonTone(b, "primary", true));
    return;
  }
  if (brokenDeps > 0) {
    setButtonTone("btn-verify-links", "danger", true);
    return;
  }
  if (aiEscalated) {
    document.querySelectorAll('#assess-ai-escalation-banner [data-escalate-action="smtp"], #assess-ai-escalation-banner [data-escalate-action="download"]')
      .forEach((b, idx) => setButtonTone(b, idx === 0 ? "danger" : "secondary", idx === 0));
    return;
  }
  if (crystalRecoverable > 0) {
    setButtonTone(crystalConfigured ? "btn-crystal-ai-recover-bulk" : "btn-crystal-ai-configure", "primary", true);
    return;
  }
  if (aiEnabled && aiEligible > 0) {
    setButtonTone(aiConfigured ? "btn-ai-autofix-run-bulk" : "btn-ai-autofix-configure", "primary", true);
    return;
  }
  if (selectedCount === 0 && cleanCount > 0) {
    setButtonTone("btn-select-clean", "primary", true);
    return;
  }
  if (valFailedCount > 0 && aiEligible > 0 && aiConfigured) {
    setButtonTone("btn-ai-autofix-run-bulk", "primary", true);
    return;
  }
  if (selectedCount > 0 && valValidatedCount === 0) {
    setButtonTone("btn-run-render-validation", "primary", true);
    return;
  }
  if (awaitingApprovalCount > 0) {
    setButtonTone("btn-bulk-approve", "primary", true);
    return;
  }
  if (selectedCount > 0) {
    setButtonTone("btn-footer-migrate", "primary", valValidatedCount > 0 && valFailedCount === 0);
  }
}

function getFidelityStatusMeta(status) {
  const s = String(status || "Unmapped");
  const lower = s.toLowerCase();
  if (lower === "mapped") return { cls: "pill ok", label: "Mapped" };
  if (lower === "approximated") return { cls: "pill warn", label: "Approximated" };
  if (lower === "noequivalent") return { cls: "pill fail", label: "No equivalent" };
  if (lower === "notapplicable") return { cls: "pill", label: "Not applicable" };
  return { cls: "pill fail", label: "Unmapped" };
}

async function loadRunFidelity() {
  if (!currentRun || !isConvertedRun()) return;
  const card = document.getElementById("assess-fidelity-card");
  const tbody = document.getElementById("assess-fidelity-tbody");
  if (!card || !tbody) return;

  card.style.display = "block";
  const titleEl = document.getElementById("assess-fidelity-title");
  if (titleEl) {
    const mode = getRunEntryMode(currentRun);
    titleEl.textContent = `Construct fidelity · ${getModeDisplayLabel(mode)}`;
  }
  const csvLink = document.getElementById("btn-export-fidelity-csv");
  const htmlLink = document.getElementById("btn-export-summary-html");
  if (csvLink) csvLink.href = Api.getCrystalExportUrl(currentRun.id, "fidelity.csv");
  if (htmlLink) htmlLink.href = Api.getCrystalExportUrl(currentRun.id, "summary.html");

  try {
    const data = await Api.getRunFidelity(currentRun.id);
    runFidelityCache = data;
    renderRunFidelitySummary(data);
  } catch (err) {
    tbody.innerHTML = `<tr><td colspan="5" style="color:var(--br-danger-text);padding:12px;">Failed to load fidelity summary: ${escapeHtml(err.message)}</td></tr>`;
  }
}

function renderRunFidelitySummary(data) {
  const tbody = document.getElementById("assess-fidelity-tbody");
  if (!tbody) return;

  const groups = Array.isArray(data)
    ? data
    : (data?.constructs || data?.groups || data?.grouped || data?.items || data?.findings || []);

  // Compute totals from API summary OR sum from reportsCache OR grouped rows
  let mapped = data?.totals?.mapped ?? data?.mapped ?? null;
  let approx = data?.totals?.approximated ?? data?.approximated ?? null;
  let noEq = data?.totals?.noEquivalent ?? data?.noEquivalent ?? null;
  let unmapped = data?.totals?.unmapped ?? data?.unmapped ?? null;

  if (mapped === null && reportsCache && reportsCache.length > 0) {
    mapped = reportsCache.reduce((s, r) => s + (r.fidelity?.mapped ?? r.fidelityMapped ?? 0), 0);
    approx = reportsCache.reduce((s, r) => s + (r.fidelity?.approximated ?? r.fidelityApproximated ?? 0), 0);
    noEq = reportsCache.reduce((s, r) => s + (r.fidelity?.noEquivalent ?? r.fidelityNoEquivalent ?? 0), 0);
    unmapped = reportsCache.reduce((s, r) => s + (r.fidelity?.unmapped ?? r.fidelityUnmapped ?? 0), 0);
  }

  if ((mapped === null || (mapped + (approx || 0) + (noEq || 0) + (unmapped || 0)) === 0) && groups.length > 0) {
    mapped = 0; approx = 0; noEq = 0; unmapped = 0;
    for (const g of groups) {
      const c = Number(g.count ?? g.findingsCount ?? 1) || 0;
      const st = String(g.status || "").toLowerCase();
      if (st === "mapped") mapped += c;
      else if (st === "approximated") approx += c;
      else if (st === "noequivalent") noEq += c;
      else if (st === "unmapped") unmapped += c;
    }
  }

  const setTxt = (id, text) => { const el = document.getElementById(id); if (el) el.innerText = text; };
  setTxt("fidelity-chip-mapped", `Mapped ${mapped || 0}`);
  setTxt("fidelity-chip-approx", `Approximated ${approx || 0}`);
  setTxt("fidelity-chip-noeq", `No equivalent ${noEq || 0}`);
  setTxt("fidelity-chip-unmapped", `Unmapped ${unmapped || 0}`);

  if (groups.length === 0) {
    tbody.innerHTML = `<tr><td colspan="5" style="text-align:center;color:var(--br-text-muted);padding:14px;">No construct fidelity findings recorded yet.</td></tr>`;
    return;
  }

  tbody.innerHTML = groups.map(g => {
    const meta = getFidelityStatusMeta(g.status);
    const safeUrl = sanitizeExternalUrl(g.articleUrl);
    return `
      <tr>
        <td><strong>${escapeHtml(g.construct || "Unknown")}</strong></td>
        <td><span class="${meta.cls}" style="font-size:11px;">${escapeHtml(meta.label)}</span></td>
        <td class="mono">${escapeHtml(g.count ?? g.findingsCount ?? 0)}</td>
        <td class="mono">${escapeHtml(g.reportCount ?? 1)}</td>
        <td>${safeUrl ? `<a href="${escapeHtml(safeUrl)}" target="_blank" rel="noopener noreferrer" style="color:var(--br-accent);font-weight:600;font-size:12px;">Guide ↗</a>` : `<span style="color:var(--br-text-subtle);font-size:11.5px;">—</span>`}</td>
      </tr>`;
  }).join("");
}

async function reclassifyCrystalRun() {
  if (!currentRun) return;
  await withButtonProgress(
    "btn-reclassify-run",
    "Reclassifying...",
    "Reclassifying Crystal Reports",
    async () => {
      try {
        await Api.reclassifyRun(currentRun.id);
        await refreshLibraryState();
        showToast("Reclassified Crystal reports with current rules.");
      } catch (err) {
        showToast("Reclassify failed: " + err.message, true);
      }
    },
    "Re-evaluating RDL compatibility rules and updating buckets..."
  );
}

async function runDependencyVerification() {
  if (!currentRun) return;
  const host = document.getElementById("dep-verify-results");
  await withButtonProgress(
    "btn-verify-links",
    "Verifying Links...",
    "Verifying Subreport & Dataset Links",
    async () => {
      try {
        const res = await Api.verifyDependencies(currentRun.id);
        window.__lastDepVerifyBrokenCount = Number(res?.reportsWithIssues || 0);
        renderDependencyVerificationResults(res);
        syncStep2ScenarioHighlight();
        showToast(res.reportsWithIssues > 0
          ? `Link verification found ${res.reportsWithIssues} report(s) with broken links or cycles.`
          : `All ${res.totalReports} report link(s) verified cleanly!`);
      } catch (err) {
        if (host) {
          host.style.display = "block";
          host.innerHTML = `<span style="color:var(--br-danger-text);font-size:12.5px;">Verification error: ${escapeHtml(err.message)}</span>`;
        }
        showToast("Dependency verification failed: " + err.message);
      }
    },
    "Checking DataSourceReference, SharedDataSetReference, and Subreport targets..."
  );
}

function renderDependencyVerificationResults(summary) {
  const host = document.getElementById("dep-verify-results");
  if (!host || !summary) return;
  host.style.display = "block";

  const reports = summary.reports || [];
  const brokenRows = [];
  for (const rep of reports) {
    for (const link of (rep.links || [])) {
      if (!link.resolved || link.isCycle) {
        const candidates = link.linkType === "DataSource"
          ? (summary.availableDataSources || [])
          : link.linkType === "DataSet"
            ? (summary.availableDataSets || [])
            : (summary.availableReports || []).filter(p => p.toLowerCase() !== (rep.path || "").toLowerCase());
        brokenRows.push({ rep, link, candidates });
      }
    }
  }

  host.innerHTML = `
    <div style="display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap;margin-bottom:8px;">
      <div style="display:flex;gap:8px;flex-wrap:wrap;">
        <span class="pill ok">Healthy Reports: ${summary.healthyReports}/${summary.totalReports}</span>
        <span class="pill ${summary.brokenDataSources > 0 ? "fail" : ""}">Broken DataSources: ${summary.brokenDataSources}</span>
        <span class="pill ${summary.brokenDataSets > 0 ? "fail" : ""}">Broken Datasets: ${summary.brokenDataSets}</span>
        <span class="pill ${summary.brokenSubreports > 0 ? "fail" : ""}">Broken Subreports: ${summary.brokenSubreports}</span>
        ${summary.cyclesDetected > 0 ? `<span class="pill fail">Subreport Cycles: ${summary.cyclesDetected}</span>` : ""}
      </div>
      <button type="button" class="btn-ghost btn-sm" data-dep-action="hide">✕ Hide</button>
    </div>
    ${brokenRows.length === 0
      ? `<div style="font-size:12.5px;color:var(--br-success-text);">All shared data sources, shared datasets, and subreport references resolve cleanly across staged items.</div>`
      : `<div class="table-scroll">
          <table>
            <thead><tr><th>Report</th><th>Link Type</th><th>Missing / Broken Reference</th><th>Issue</th><th>Rebind Target</th></tr></thead>
            <tbody>
              ${brokenRows.map((row, idx) => {
        const selectId = `rebind-sel-${idx}`;
        const optionsHtml = row.candidates.length > 0
          ? row.candidates.map(c => `<option value="${escapeHtml(c)}">${escapeHtml(c)}</option>`).join("")
          : `<option value="">No candidates in catalog</option>`;
        return `
                  <tr>
                    <td><strong>${escapeHtml(row.rep.name)}</strong><br><small style="color:var(--br-text-muted);">${escapeHtml(row.rep.path)}</small></td>
                    <td><span class="pill warn" style="font-size:11px;">${escapeHtml(row.link.linkType)}</span></td>
                    <td style="font-family:var(--br-font-mono);font-size:11.5px;">${escapeHtml(row.link.reference)}</td>
                    <td style="font-size:12px;color:var(--br-danger-text);">${escapeHtml(row.link.issue || "Unresolved reference")}</td>
                    <td style="white-space:nowrap;">
                      ${row.candidates.length > 0
            ? `<select id="${escapeHtml(selectId)}" style="height:28px;border:1px solid var(--br-border-strong);border-radius:4px;font-size:11.5px;max-width:210px;">${optionsHtml}</select>
                           <button type="button" class="btn2 btn-sm" style="margin-left:4px;" data-dep-action="rebind" data-report-id="${escapeHtml(row.rep.reportId)}" data-link-type="${escapeHtml(row.link.linkType)}" data-reference="${escapeHtml(row.link.reference)}" data-select-id="${escapeHtml(selectId)}">Rebind</button>`
            : `<span style="font-size:11.5px;color:var(--br-text-muted);">No staged target</span>`}
                    </td>
                  </tr>`;
      }).join("")}
            </tbody>
          </table>
        </div>`}`;
}

async function rebindBrokenLink(reportId, referenceType, oldReference, selectId) {
  if (!currentRun) return;
  const newReference = document.getElementById(selectId)?.value;
  if (!newReference) return;

  try {
    const res = await Api.rebindReference(currentRun.id, reportId, {
      referenceType,
      oldReference,
      newReference
    });
    if (res.success) {
      showToast(res.message || "Reference updated.");
      await runDependencyVerification();
    } else {
      showToast(res.message || "Rebind failed.");
    }
  } catch (err) {
    showToast("Rebind failed: " + err.message);
  }
}

// -----------------------------------------------------------------------------
// Step 3: Publish & Cutover Helpers
// -----------------------------------------------------------------------------
