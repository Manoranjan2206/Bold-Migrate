// Bold Reports Migrate — Step 2: Assess & Verify Actions & Unified Compare Helpers

let validationSummaryCache = null;
let currentValFilter = "all";
let currentValSearch = "";
let valPollInterval = null;
let currentValViewMode = "details";

function inspectFlaggedReport(reportId) {
  selectedValidationReportId = reportId;
  const r = (reportsCache || []).find(x => x.id === reportId);
  const valRec = validationSummaryCache?.reports?.find(x => x.reportId === reportId);

  if (!r) {
    switchTab("assess");
    return;
  }

  if (typeof isConvertedRun === "function" && isConvertedRun()) {
    const filter = Number(r.fidelity?.noEquivalent || 0) > 0
      ? "noequivalent"
      : (Number(r.fidelity?.unmapped || 0) > 0
        ? "unmapped"
        : (Number(r.fidelity?.approximated || 0) > 0 ? "approximated" : "all"));
    openVisualCompareModal(reportId, false, "fidelity", filter);
    return;
  }

  if (valRec && valRec.screenshotUrl) {
    openVisualCompareModal(reportId, false, "side");
  } else {
    openRdlDiffModal(reportId);
  }
}

function selectReportForValidation(reportId) {
  inspectFlaggedReport(reportId);
}

async function refreshValidationState() {
  await loadValidationSummary(true);
}

function applyValidationSummary(summary) {
  if (!summary) return;
  validationSummaryCache = summary;

  const statusSelect = document.getElementById("val-status-filter");
  if (statusSelect && statusSelect.options.length >= 5) {
    const reports = summary.reports || [];
    const offlineCount = summary.dataSourceOffline || reports.filter(r => r.status === "DataSourceOffline").length || 0;
    statusSelect.options[0].text = `Visual check: all (${summary.total || 0})`;
    statusSelect.options[1].text = `Visual check: passed (${summary.passed || 0})`;
    statusSelect.options[2].text = `Visual check: data source offline (${offlineCount})`;
    statusSelect.options[3].text = `Visual check: needs parameters (${summary.needsManualCheck || 0})`;
    statusSelect.options[4].text = `Visual check: render errors (${summary.failed || 0})`;
  }
}

async function loadValidationSummary(force = false) {
  if (!currentRun) return;
  const runId = currentRun.id;
  try {
    const summary = await Api.getValidationSummary(runId);
    if (!currentRun || currentRun.id !== runId) return;
    applyValidationSummary(summary);

    if (typeof updateSelectedCountUI === "function") updateSelectedCountUI();
    if (typeof renderReportLibrary === "function") renderReportLibrary();
    if (typeof renderAssessmentTiles === "function") renderAssessmentTiles();
  } catch (err) {
    console.error("Failed loading validation summary:", err);
  }
}

function setValidationViewMode(mode) {
  currentValViewMode = mode === "cards" ? "cards" : "details";
  const detBtn = document.getElementById("val-view-details-btn");
  const crdBtn = document.getElementById("val-view-cards-btn");
  if (detBtn) detBtn.classList.toggle("active", currentValViewMode === "details");
  if (crdBtn) crdBtn.classList.toggle("active", currentValViewMode === "cards");
  if (typeof renderReportLibrary === "function") renderReportLibrary();
}

function toggleValActionMenu(btnEl, ev) {
  if (ev) ev.stopPropagation();
  const menu = btnEl?.nextElementSibling;
  const wasOpen = menu?.classList.contains("open");
  document.querySelectorAll(".bm-menu.open").forEach(m => m.classList.remove("open"));
  if (menu && !wasOpen) menu.classList.add("open");
}

if (!window.__bmMenuCloserBound) {
  window.__bmMenuCloserBound = true;
  document.addEventListener("click", (ev) => {
    const toggleBtn = ev.target.closest("[data-val-menu-toggle]");
    if (toggleBtn) {
      toggleValActionMenu(toggleBtn, ev);
      return;
    }
    if (!ev.target.closest(".bm-menu-wrap") || ev.target.closest(".bm-menu-item")) {
      document.querySelectorAll(".bm-menu.open").forEach(m => m.classList.remove("open"));
    }
  });
}

function startSmartRenderValidation() {
  const selectableSelected = (reportsCache || [])
    .filter(r => selectedReportIds.has(r.id) && r.bucket !== "Blocked")
    .map(r => r.id);
  return startAutomatedRenderValidation(selectableSelected.length > 0, selectableSelected);
}

function filterValidationCards(filter) {
  currentValFilter = filter || "all";
  if (typeof renderReportLibrary === "function") renderReportLibrary();
}

function getValidationStatusBadge(r, convertedRun = false) {
  if (r.status === "Passed" || r.status === "Approved") {
    const dur = r.durationMs ? `${(r.durationMs / 1000).toFixed(1)}s` : "OK";
    return `<span class="pill ok" style="font-size:11px;font-weight:600;">Passed (${dur})</span>`;
  } else if (r.status === "DataSourceOffline") {
    return `<span class="pill info" style="font-size:11px;font-weight:600;" title="The RDL is valid; its data source cannot be reached from this machine">Data source offline</span>`;
  } else if (r.status === "NeedsManualCheck") {
    return `<span class="pill warn" style="font-size:11px;font-weight:600;" title="Has parameters without default values, so it cannot render unattended">Needs parameters</span>`;
  } else if (r.status === "Failed") {
    return `<span class="pill fail" style="font-size:11px;font-weight:600;cursor:pointer;" data-val-action="logs" data-report-id="${escapeHtml(r.reportId)}" title="Click to view render log">Render error</span>`;
  }
  if (convertedRun && (r.crystalPreviewThumbUrl || r.crystalDesignThumbUrl)) {
    return `<span class="pill run" style="font-size:11px;font-weight:600;" title="The converter captured the source and Bold Reports renders; open Compare to see them. A browser render check is optional.">Proof captured</span>`;
  }
  if (convertedRun && r.conversionVerdict) {
    return `<span class="pill" style="font-size:11px;color:var(--br-text-muted);" title="Optional for converted reports: Validate Selected renders it in the browser">Not run</span>`;
  }
  return `<span class="pill" style="font-size:11px;color:var(--br-text-muted);" title="Validate Selected renders the report and compares it with the source">Not run</span>`;
}

function buildUnifiedReportActionsHtml(r, convertedRun = false) {
  const safeId = escapeHtml(r.reportId);
  const crystalRun = typeof isCrystalRun === "function" && isCrystalRun();
  const hasVisualOrProof = Boolean(r.screenshotUrl || convertedRun || r.crystalDesignThumbUrl || r.boldDesignerThumbUrl);
  const compareTitle = crystalRun
    ? "Compare Crystal vs Bold Design, Previews, Fidelity &amp; Evidence"
    : convertedRun
      ? "Review conversion fidelity and the converted RDL"
      : "Compare source vs migrated render";
  const compareBtn = hasVisualOrProof
    ? `<button type="button" class="btn2 btn-sm" data-val-action="compare" data-report-id="${safeId}" title="${compareTitle}">Compare</button>`
    : "";
  const showLogItem = r.status === "Failed" || r.status === "DataSourceOffline";
  return `
    <div class="val-actions-group">
      <button type="button" class="btn2 btn-sm" data-val-action="viewer" data-report-id="${safeId}" title="View report in Bold Reports Interactive Viewer">View</button>
      <button type="button" class="btn2 btn-sm" data-val-action="designer" data-report-id="${safeId}" title="Edit report layout in Bold Reports Designer">Edit</button>
      ${compareBtn}
      <div class="bm-menu-wrap">
        <button type="button" class="btn-ghost btn-sm" style="padding:0 8px;height:32px;border:1px solid var(--br-border);" data-val-menu-toggle="1" aria-label="More report actions">···</button>
        <div class="bm-menu" role="menu">
          <button type="button" class="bm-menu-item" role="menuitem" data-val-action="validate" data-report-id="${safeId}">Run Visual Check</button>
          <button type="button" class="bm-menu-item" role="menuitem" data-val-action="diff" data-report-id="${safeId}">${convertedRun ? "View Converted RDL" : "View RDL XML Diff"}</button>
          ${showLogItem ? `<button type="button" class="bm-menu-item" role="menuitem" data-val-action="logs" data-report-id="${safeId}">View Render Log</button>` : ""}
        </div>
      </div>
    </div>`;
}

function setValidationProgressBanner(visible, title = "", detail = "", pct = 0) {
  const banner = document.getElementById("val-progress-banner");
  if (!banner) return;
  if (!visible) {
    banner.style.display = "none";
    return;
  }
  const tEl = document.getElementById("val-progress-title");
  const dEl = document.getElementById("val-progress-detail");
  const pEl = document.getElementById("val-progress-pct");
  const bEl = document.getElementById("val-progress-bar");
  const clamped = Math.max(0, Math.min(100, Math.round(pct)));
  if (tEl && title) tEl.innerText = title;
  if (dEl) dEl.innerText = detail;
  if (pEl) pEl.innerText = `${clamped}%`;
  if (bEl) bEl.style.width = `${clamped}%`;
  banner.style.display = "block";
}

async function runSingleReportValidation(reportId) {
  if (!currentRun) return;
  const rep = (reportsCache || []).find(x => x.id === reportId)
    || validationSummaryCache?.reports?.find(x => x.reportId === reportId);
  const priorRec = validationSummaryCache?.reports?.find(x => x.reportId === reportId);
  const priorStatus = priorRec?.status || "NotValidated";
  const priorDuration = priorRec?.durationMs ?? null;
  const priorTs = priorRec?.validatedAtUtc || priorRec?.validatedAt || null;

  const btn = document.querySelector(`[data-val-action="validate"][data-report-id="${reportId}"]`);
  setButtonLoading(btn, true, "Validating...");
  beginActivity(`val-single-${reportId}`, `Validating '${rep?.name || "Report"}'`, "Launching Playwright render validation...", 15);
  setValidationProgressBanner(true, `Validating '${rep?.name || "Report"}'...`, "Rendering staged report via headless Chromium...", 20);

  let finishedCleanly = false;
  try {
    valRenderVersion = Date.now();
    await Api.validateRender(currentRun.id, 1, [reportId]);
    let sawValidating = false;
    for (let i = 0; i < 60; i++) {
      await new Promise(r => setTimeout(r, 1500));
      valRenderVersion = Date.now();
      const [poll] = await Promise.all([
        Api.pollState(currentRun.id).catch(() => null),
        loadValidationSummary()
      ]);
      const updated = validationSummaryCache?.reports?.find(x => x.reportId === reportId);
      const pct = Math.min(96, 20 + Math.round((i / 60) * 76));
      const serverValidating = poll?.status === "Validating";
      if (serverValidating) sawValidating = true;

      updateActivity(`val-single-${reportId}`, `Status: ${updated?.status || (serverValidating ? "Validating" : "Rendering...")}`, pct);
      setValidationProgressBanner(true, `Validating '${rep?.name || "Report"}'...`, `Current status: ${updated?.status || (serverValidating ? "Validating" : "Rendering...")}`, pct);

      const newTs = updated?.validatedAtUtc || updated?.validatedAt || null;
      const changedSnapshot = !!updated && (
        updated.status !== priorStatus
        || (newTs && newTs !== priorTs)
        || (updated.durationMs != null && updated.durationMs !== priorDuration)
      );
      const newlyValidated = priorStatus === "NotValidated" && !!updated && updated.status !== "NotValidated";

      if (!serverValidating && (newlyValidated || changedSnapshot || (sawValidating && i >= 1))) {
        finishedCleanly = true;
        break;
      }
    }
    showToast(finishedCleanly
      ? `Validation completed for '${rep?.name || "Report"}'.`
      : `Validation is still finishing on the server for '${rep?.name || "Report"}'.`);
  } catch (err) {
    showToast("Validation failed to start: " + err.message, true);
  } finally {
    endActivity(`val-single-${reportId}`);
    setButtonLoading(btn, false);
    setValidationProgressBanner(false);
  }
}

async function startAutomatedRenderValidation(selectedOnly = true, explicitIds = null) {
  if (!currentRun) return;

  const targetIds = selectedOnly ? (explicitIds || Array.from(selectedReportIds)) : null;
  if (selectedOnly && (!targetIds || targetIds.length === 0)) {
    showToast("Select one or more non-blocked reports first.", true);
    return;
  }

  const btnAll = document.getElementById("btn-run-render-validation");
  setButtonLoading(btnAll, true, selectedOnly ? `Validating (${targetIds.length})...` : "Validating All...");

  const targetCount = selectedOnly ? targetIds.length : (reportsCache?.length || 0);
  beginActivity("val-batch", "Automated Render Validation", `Starting validation for ${targetCount || "all"} report(s)...`, 5);
  setValidationProgressBanner(true, `Validating ${targetCount || "all"} report(s)...`, "Starting headless Playwright tabs...", 5);

  const priorSnapshot = new Map();
  (validationSummaryCache?.reports || []).forEach(r => {
    priorSnapshot.set(r.reportId, {
      status: r.status || "NotValidated",
      ts: r.validatedAtUtc || r.validatedAt || null,
      dur: r.durationMs ?? null
    });
  });

  try {
    valRenderVersion = Date.now();
    await Api.validateRender(currentRun.id, 5, targetIds);

    if (valPollInterval) clearInterval(valPollInterval);
    let attempts = 0;
    let consecutiveErrors = 0;
    let pollInFlight = false;
    let sawValidating = false;
    // Thumbnails are cache-busted with valRenderVersion. Bumping it every tick made the library
    // re-download every full-size PNG twice a second; bump it only when a report actually finishes.
    let lastRenderedDone = -1;
    const batchRunId = currentRun.id;

    valPollInterval = setInterval(async () => {
      if (pollInFlight) return;
      if (!currentRun || currentRun.id !== batchRunId) {
        clearInterval(valPollInterval);
        valPollInterval = null;
        endActivity("val-batch");
        setValidationProgressBanner(false);
        setButtonLoading(btnAll, false);
        return;
      }

      pollInFlight = true;
      attempts++;
      try {
        const [poll] = await Promise.all([
          Api.pollState(batchRunId),
          loadValidationSummary()
        ]);
        consecutiveErrors = 0;

        if (poll?.status === "Validating") sawValidating = true;
        const summary = validationSummaryCache;
        if (summary) {
          const subset = selectedOnly
            ? summary.reports.filter(r => targetIds.includes(r.reportId))
            : summary.reports;
          const done = subset.filter(r => {
            if (r.status === "NotValidated") return false;
            const prev = priorSnapshot.get(r.reportId);
            if (!prev || prev.status === "NotValidated") return true;
            const curTs = r.validatedAtUtc || r.validatedAt || null;
            return (r.status !== prev.status)
              || (curTs && curTs !== prev.ts)
              || (r.durationMs != null && r.durationMs !== prev.dur)
              || (sawValidating && poll?.status !== "Validating");
          }).length;
          if (done !== lastRenderedDone) {
            lastRenderedDone = done;
            valRenderVersion = Date.now();
          }

          const notDone = Math.max(0, subset.length - done);
          const pct = subset.length > 0 ? Math.min(99, Math.max(10, Math.round((done / subset.length) * 100))) : 50;

          updateActivity("val-batch", `Validated ${done} of ${subset.length} reports (Passed: ${summary.passed}, Errors: ${summary.failed})`, pct);
          setValidationProgressBanner(true, "Visual Verification in progress...",
            `Completed ${done} of ${subset.length} reports · Passed: ${summary.passed} · Offline: ${summary.dataSourceOffline || 0} · Render Errors: ${summary.failed}`, pct);

          const serverDone = poll?.status !== "Validating";
          const complete = notDone === 0 && serverDone && attempts >= 2;
          const gaveUp = attempts >= 300;

          if (complete || gaveUp) {
            clearInterval(valPollInterval);
            valPollInterval = null;
            endActivity("val-batch");
            setValidationProgressBanner(false);
            setButtonLoading(btnAll, false);
            if (typeof updateSelectedCountUI === "function") updateSelectedCountUI();

            if (complete) {
              showToast(`Visual verification finished. Passed: ${summary.passed}, Errors: ${summary.failed}, Needs Params: ${summary.needsManualCheck}`);
            } else {
              showToast(`Still validating on the server: ${done} of ${subset.length} done.`, true);
            }
          }
        }
      } catch (pollErr) {
        consecutiveErrors++;
        console.warn("Validation polling error:", pollErr);
        if (consecutiveErrors >= 8) {
          clearInterval(valPollInterval);
          valPollInterval = null;
          endActivity("val-batch");
          setValidationProgressBanner(false);
          setButtonLoading(btnAll, false);
          if (typeof updateSelectedCountUI === "function") updateSelectedCountUI();
          showToast("Stopped polling visual verification due to repeated network errors.", true);
        }
      } finally {
        pollInFlight = false;
      }
    }, 2000);
  } catch (err) {
    endActivity("val-batch");
    setValidationProgressBanner(false);
    setButtonLoading(btnAll, false);
    if (typeof updateSelectedCountUI === "function") updateSelectedCountUI();
    showToast("Validation failed to start: " + err.message, true);
  }
}

async function skipRenderValidationAndUpload() {
  if (!currentRun) return;
  if (selectedReportIds.size === 0) {
    showToast("Select at least one non-blocked report to publish.", true);
    return;
  }
  const confirmed = await showConfirmDialog({
    title: "Skip Visual Check & Publish?",
    message: "Skip optional Playwright visual rendering for unverified reports and proceed directly to Step 3: Publish & Cutover?",
    confirmText: "Proceed to Publish"
  });
  if (!confirmed) return;

  await withButtonProgress("btn-skip-validation", "Preparing...", "Approving Selected Reports for Publish", async () => {
    try {
      await Api.selectReports(currentRun.id, Array.from(selectedReportIds));
      await Api.skipValidation(currentRun.id);
      showToast("Proceeding to Step 3: Publish & Cutover...");
      switchTab("publish");
    } catch (err) {
      showToast("Error preparing publish: " + err.message, true);
    }
  });
}

async function resetValidationResults() {
  if (!currentRun) return;
  const confirmed = await showConfirmDialog({
    title: "Clear Validation Snapshots?",
    message: "Clear cached Playwright snapshots and validation results? Their visual check will show Not run until they are validated again.",
    confirmText: "Clear Checks",
    danger: true
  });
  if (!confirmed) return;
  beginActivity("val-reset", "Clearing Validation Cache", "Removing cached results and screenshot PNGs...", null);
  try {
    await Api.clearValidationResults(currentRun.id);
    valRenderVersion = Date.now();
    await loadValidationSummary(true);
    showToast("Validation results and cached screenshots cleared.");
  } catch (err) {
    showToast("Failed clearing validation results: " + err.message, true);
  } finally {
    endActivity("val-reset");
  }
}

// -----------------------------------------------------------------------------
// Interactive Local & Server Viewer/Designer Modals
// -----------------------------------------------------------------------------

async function bulkApproveQueue() {
  if (!currentRun) return;
  beginActivity("bulk-approve", "Bulk Approving Review Queue", "Approving reports meeting accuracy threshold...", null);
  try {
    const res = await Api.bulkApprove(currentRun.id);
    showToast(`Bulk-approved ${res?.approved ?? 0} report(s) meeting accuracy threshold.`);
    await refreshLibraryState();
  } catch (err) {
    showToast("Bulk approve failed: " + err.message);
  } finally {
    endActivity("bulk-approve");
  }
}

async function loadReportRdlDiff(report) {
  if (!currentRun || !report) return;

  const origEl = document.getElementById("rdl-code-original");
  const xfrmEl = document.getElementById("rdl-code-transformed");

  try {
    const data = await Api.getReportRdl(currentRun.id, report.id);
    rdlCache[report.id] = data;

    if (origEl) {
      origEl.innerText = data.originalRdl
        || (isCrystalRun()
          ? "Source report is a Crystal Reports (.rpt) binary. Open 'Crystal Evidence' in Compare to inspect Extraction XML & Fidelity Ledger; the converted Bold Reports RDL is shown on the right."
          : isOfficeRun()
            ? `Source file is an Office ${getConvertedSourceExtLabel()} binary, which has no RDL form. Open 'Fidelity' in Compare to review how each construct was mapped; the converted Bold Reports RDL is shown on the right.`
            : "The source RDL for this report is not available in staging. Re-run Step 1: Source & Target to stage it.");
    }
    if (xfrmEl) {
      xfrmEl.innerText = data.transformedRdl
        || "No transformed RDL was produced. This report was uploaded unchanged, or the assessment in Step 2 has not run yet.";
    }
  } catch (err) {
    if (origEl) origEl.innerText = `Error loading RDL: ${err.message}`;
    if (xfrmEl) xfrmEl.innerText = "";
  }
}

async function approveReportValidation() {
  if (!currentRun || !selectedValidationReportId) return;
  beginActivity("approve-report", "Approving Report", "Recording sign-off decision...", null);
  try {
    await Api.approveReport(currentRun.id, selectedValidationReportId, "Approved via Validation viewer");
    showToast("Report validation approved.");
    closeRdlDiffModal();
    await refreshLibraryState();
  } catch (err) {
    // Without this the sign-off could fail with nothing on screen: the modal stayed open and the
    // operator had no way to tell the approval had not been recorded.
    showToast("Could not record the approval: " + (err?.message || err), true);
  } finally {
    endActivity("approve-report");
  }
}

async function flagReportReview() {
  if (!currentRun || !selectedValidationReportId) return;
  beginActivity("flag-report", "Flagging Report for Review", "Updating report status...", null);
  try {
    await Api.flagReport(currentRun.id, selectedValidationReportId, "Flagged for Report Designer inspection");
    showToast("Report flagged for Report Designer review.");
    closeRdlDiffModal();
    await refreshLibraryState();
  } catch (err) {
    showToast("Could not flag the report: " + (err?.message || err), true);
  } finally {
    endActivity("flag-report");
  }
}
