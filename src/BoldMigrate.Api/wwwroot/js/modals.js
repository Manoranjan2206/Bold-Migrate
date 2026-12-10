// Bold Reports Migrate — Dialogs, Modals, Viewer & Designer

let __activeAppDialogCleanup = null;

function showConfirmDialog({ title = "Confirm Action", message = "", confirmText = "Confirm", cancelText = "Cancel", danger = false } = {}) {
  const modal = document.getElementById("modal-app-dialog");
  const titleEl = document.getElementById("app-dialog-title");
  const msgEl = document.getElementById("app-dialog-message");
  const btnOk = document.getElementById("app-dialog-confirm");
  const btnCancel = document.getElementById("app-dialog-cancel");
  const btnClose = document.getElementById("app-dialog-close");

  if (!modal || !btnOk || !btnCancel) {
    return Promise.resolve(confirm(message));
  }

  if (typeof __activeAppDialogCleanup === "function") __activeAppDialogCleanup(false);

  const prevFocus = document.activeElement;
  titleEl.innerText = title;
  msgEl.innerText = message;
  btnOk.innerText = confirmText;
  btnOk.className = danger ? "btn btn-danger" : "btn";
  btnCancel.style.display = "";
  btnCancel.innerText = cancelText;
  modal.style.display = "flex";
  btnOk.focus();

  return new Promise((resolve) => {
    const finish = (result) => {
      modal.style.display = "none";
      btnOk.removeEventListener("click", onOk);
      btnCancel.removeEventListener("click", onCancel);
      if (btnClose) btnClose.removeEventListener("click", onCancel);
      modal.removeEventListener("click", onBackdrop);
      __activeAppDialogCleanup = null;
      if (prevFocus && typeof prevFocus.focus === "function") prevFocus.focus();
      resolve(result);
    };
    const onOk = () => finish(true);
    const onCancel = () => finish(false);
    const onBackdrop = (ev) => { if (ev.target === modal) finish(false); };

    __activeAppDialogCleanup = finish;
    btnOk.addEventListener("click", onOk);
    btnCancel.addEventListener("click", onCancel);
    if (btnClose) btnClose.addEventListener("click", onCancel);
    modal.addEventListener("click", onBackdrop);
  });
}

function showAlertDialog({ title = "Notice", message = "", okText = "OK", danger = false } = {}) {
  const modal = document.getElementById("modal-app-dialog");
  const titleEl = document.getElementById("app-dialog-title");
  const msgEl = document.getElementById("app-dialog-message");
  const btnOk = document.getElementById("app-dialog-confirm");
  const btnCancel = document.getElementById("app-dialog-cancel");
  const btnClose = document.getElementById("app-dialog-close");

  if (!modal || !btnOk || !btnCancel) {
    alert(message);
    return Promise.resolve();
  }

  if (typeof __activeAppDialogCleanup === "function") __activeAppDialogCleanup(false);

  const prevFocus = document.activeElement;
  titleEl.innerText = title;
  msgEl.innerText = message;
  btnOk.innerText = okText;
  btnOk.className = danger ? "btn btn-danger" : "btn";
  btnCancel.style.display = "none";
  modal.style.display = "flex";
  btnOk.focus();

  return new Promise((resolve) => {
    const finish = () => {
      modal.style.display = "none";
      btnOk.removeEventListener("click", onOk);
      if (btnClose) btnClose.removeEventListener("click", onOk);
      modal.removeEventListener("click", onBackdrop);
      __activeAppDialogCleanup = null;
      if (prevFocus && typeof prevFocus.focus === "function") prevFocus.focus();
      resolve();
    };
    const onOk = () => finish();
    const onBackdrop = (ev) => { if (ev.target === modal) finish(); };

    __activeAppDialogCleanup = finish;
    btnOk.addEventListener("click", onOk);
    if (btnClose) btnClose.addEventListener("click", onOk);
    modal.addEventListener("click", onBackdrop);
  });
}

function bindModalAccessibility() {
  if (document.body.dataset.modalsBound) return;
  document.body.dataset.modalsBound = "1";

  document.addEventListener("keydown", (ev) => {
    if (ev.key !== "Escape") return;
    if (typeof __activeAppDialogCleanup === "function") {
      __activeAppDialogCleanup(false);
      return;
    }
    const orderedClosers = [
      ["modal-folder-browser", typeof closeLocalFolderBrowserModal === "function" ? closeLocalFolderBrowserModal : null],
      ["modal-visual-compare", closeVisualCompareModal],
      ["modal-snapshot-zoom", closeSnapshotZoom],
      ["modal-render-logs", closeRenderLogsModal],
      ["modal-rdl-diff", closeRdlDiffModal],
      ["modal-interactive-designer", closeInteractiveDesigner],
      ["modal-interactive-viewer", closeInteractiveViewer],
      ["modal-delete-reports", closeDeleteReportsModal],
      ["modal-settings-utilities", typeof closeSettingsModal === "function" ? closeSettingsModal : null]
    ];
    for (const [id, fn] of orderedClosers) {
      const el = document.getElementById(id);
      if (fn && el && el.style.display && el.style.display !== "none") {
        fn();
        return;
      }
    }
  });

  ["modal-delete-reports", "modal-render-logs", "modal-rdl-diff", "modal-visual-compare", "modal-snapshot-zoom"].forEach(id => {
    const el = document.getElementById(id);
    if (!el) return;
    el.addEventListener("click", (ev) => {
      if (ev.target !== el) return;
      if (id === "modal-delete-reports") closeDeleteReportsModal();
      else if (id === "modal-render-logs") closeRenderLogsModal();
      else if (id === "modal-rdl-diff") closeRdlDiffModal();
      else if (id === "modal-visual-compare") closeVisualCompareModal();
      else if (id === "modal-snapshot-zoom") closeSnapshotZoom();
    });
  });

  // Delete Reports Modal controls
  document.getElementById("btn-del-modal-close")?.addEventListener("click", closeDeleteReportsModal);
  document.getElementById("btn-del-cancel")?.addEventListener("click", closeDeleteReportsModal);
  ["del-scope-all", "del-scope-section", "del-scope-selected"].forEach(id => {
    document.getElementById(id)?.addEventListener("change", toggleDeleteScopeView);
  });
  document.getElementById("btn-del-sec-all")?.addEventListener("click", () => toggleAllDeleteSections(true));
  document.getElementById("btn-del-sec-none")?.addEventListener("click", () => toggleAllDeleteSections(false));
  document.getElementById("btn-del-confirm")?.addEventListener("click", executeDeleteReports);

  // Interactive Viewer & Designer (15.1.17)
  document.getElementById("btn-viewer-mode-live")?.addEventListener("click", () => setInteractiveViewerDataMode(false));
  document.getElementById("btn-viewer-mode-sample")?.addEventListener("click", () => setInteractiveViewerDataMode(true));
  document.getElementById("btn-viewer-fallback-sample")?.addEventListener("click", () => setInteractiveViewerDataMode(true));
  document.getElementById("btn-viewer-to-designer")?.addEventListener("click", switchViewerToDesigner);
  document.getElementById("btn-close-viewer")?.addEventListener("click", closeInteractiveViewer);
  document.getElementById("viewer-sample-rows")?.addEventListener("input", (ev) => onSampleRowsInput(ev.target.value));
  document.getElementById("btn-viewer-regen-sample")?.addEventListener("click", regenerateSampleData);
  document.getElementById("btn-viewer-dl-json")?.addEventListener("click", () => downloadSampleData("json"));
  document.getElementById("btn-viewer-dl-csv")?.addEventListener("click", () => downloadSampleData("csv"));
  document.getElementById("btn-close-designer")?.addEventListener("click", closeInteractiveDesigner);
  document.getElementById("btn-designer-ai-copilot")?.addEventListener("click", () => toggleDesignerCopilot());
  document.getElementById("btn-close-designer-copilot")?.addEventListener("click", () => toggleDesignerCopilot(false));
  document.getElementById("copilot-quick-chips")?.addEventListener("click", (ev) => {
    const chip = ev.target.closest("[data-copilot-prompt]");
    if (!chip) return;
    const promptEl = document.getElementById("copilot-prompt");
    if (promptEl) {
      promptEl.value = chip.getAttribute("data-copilot-prompt") || "";
      promptEl.focus();
    }
  });
  document.getElementById("btn-copilot-run")?.addEventListener("click", () => runDesignerCopilotFix());
  document.getElementById("copilot-result-body")?.addEventListener("click", (ev) => {
    const btn = ev.target.closest("[data-copilot-action]");
    if (!btn || !__designerActiveReport) return;
    const act = btn.getAttribute("data-copilot-action");
    if (act === "accept") acceptDesignerCopilotFix();
    else if (act === "revert") revertDesignerCopilotFix();
    else if (act === "rerun-params") runDesignerCopilotFix();
    else if (act === "settings") {
      closeInteractiveDesigner();
      if (typeof openSettingsModal === "function") openSettingsModal("ai");
    } else if (act?.startsWith("escalate-")) {
      const method = act.replace("escalate-", "");
      handleAiFixEscalate(__designerActiveReport.reportId, method, btn, "copilot");
    }
  });

  // Render Error Logs, Snapshot Zoom & RDL Diff Modals
  document.getElementById("btn-close-render-logs")?.addEventListener("click", closeRenderLogsModal);
  document.getElementById("btn-close-render-logs-footer")?.addEventListener("click", closeRenderLogsModal);
  document.getElementById("btn-close-snapshot-zoom")?.addEventListener("click", closeSnapshotZoom);
  document.getElementById("btn-close-rdl-diff")?.addEventListener("click", closeRdlDiffModal);
  document.getElementById("btn-rdl-diff-close-footer")?.addEventListener("click", closeRdlDiffModal);
  document.getElementById("btn-rdl-flag")?.addEventListener("click", () => {
    if (typeof flagReportReview === "function") flagReportReview();
  });
  document.getElementById("btn-rdl-approve")?.addEventListener("click", () => {
    if (typeof approveReportValidation === "function") approveReportValidation();
  });

  // Screen 4: Compare Modal static controls
  document.getElementById("btn-cmp-back")?.addEventListener("click", closeVisualCompareModal);
  document.getElementById("btn-cmp-close")?.addEventListener("click", closeVisualCompareModal);
  document.getElementById("btn-cmp-footer-close")?.addEventListener("click", closeVisualCompareModal);
  document.getElementById("btn-cmp-open-viewer")?.addEventListener("click", openActiveCompareInViewer);
  document.getElementById("btn-cmp-footer-viewer")?.addEventListener("click", openActiveCompareInViewer);
  document.getElementById("btn-cmp-open-designer")?.addEventListener("click", openActiveCompareInDesigner);
  document.getElementById("btn-cmp-footer-designer")?.addEventListener("click", openActiveCompareInDesigner);
  document.getElementById("btn-cmp-approve")?.addEventListener("click", () => decideActiveCompareReport(true));
  document.getElementById("btn-cmp-flag")?.addEventListener("click", () => decideActiveCompareReport(false));
  document.getElementById("cmp-ref-file")?.addEventListener("change", loadCompareReferenceFile);
  document.getElementById("btn-cmp-ssrs-snap")?.addEventListener("click", retryCaptureSourceSnapshot);
  document.getElementById("cmp-swipe-range")?.addEventListener("input", (ev) => onCompareSliderInput(ev.target.value));
  document.getElementById("cmp-tolerance")?.addEventListener("change", recomputeVisualPixelDiff);
  document.getElementById("btn-cmp-zoom-fit")?.addEventListener("click", () => setCompareZoom("fit"));
  document.getElementById("btn-cmp-zoom-100")?.addEventListener("click", () => setCompareZoom("100"));
}

function confirmRescanModal(poll) {
  const modal = document.getElementById("modal-confirm-rescan");
  const msgEl = document.getElementById("rescan-modal-msg");
  const btnConfirm = document.getElementById("btn-rescan-confirm");
  const btnCancel = document.getElementById("btn-rescan-cancel");
  const btnClose = document.getElementById("btn-rescan-close");

  if (!modal || !btnConfirm || !btnCancel) {
    return showConfirmDialog({
      title: "Re-fetch SSRS Catalog?",
      message: "We already fetched the SSRS catalog. If you fetch again, you may lose modified reports, approvals, or validation results. Do you want to rerun?",
      confirmText: "Yes, Rerun Fresh"
    });
  }

  if (msgEl && poll) {
    msgEl.innerText = `We already fetched the SSRS catalog (${poll.itemsTotal} items, ${poll.reportsTotal} reports). `
      + "If you fetch again, you may lose modified reports, approvals, validation results, or selections. "
      + "Please confirm — do you want to rerun?";
  }

  modal.style.display = "flex";

  return new Promise(resolve => {
    const cleanup = (result) => {
      modal.style.display = "none";
      btnConfirm.removeEventListener("click", onConfirm);
      btnCancel.removeEventListener("click", onCancel);
      if (btnClose) btnClose.removeEventListener("click", onCancel);
      modal.removeEventListener("click", onOverlay);
      document.removeEventListener("keydown", onKey);
      resolve(result);
    };
    const onConfirm = () => cleanup(true);
    const onCancel = () => cleanup(false);
    const onOverlay = (e) => { if (e.target === modal) cleanup(false); };
    const onKey = (e) => { if (e.key === "Escape") cleanup(false); };

    btnConfirm.addEventListener("click", onConfirm);
    btnCancel.addEventListener("click", onCancel);
    if (btnClose) btnClose.addEventListener("click", onCancel);
    modal.addEventListener("click", onOverlay);
    document.addEventListener("keydown", onKey);
  });
}


let sectionsCache = [];

async function openDeleteReportsModal(initialScope = 'all') {
  if (!currentRun) {
    showToast("No active migration run.");
    return;
  }

  const modal = document.getElementById("modal-delete-reports");
  if (!modal) return;

  // Set total count
  const totalEl = document.getElementById("del-modal-total-count");
  if (totalEl) totalEl.innerText = reportsCache.length;

  const selEl = document.getElementById("del-modal-selected-count");
  if (selEl) selEl.innerText = selectedReportIds.size;

  // Clear previous status messages
  const statusEl = document.getElementById("del-status-message");
  if (statusEl) {
    statusEl.style.display = "none";
    statusEl.innerHTML = "";
  }

  // Set radio
  const radioAll = document.getElementById("del-scope-all");
  const radioSection = document.getElementById("del-scope-section");
  const radioSelected = document.getElementById("del-scope-selected");

  if (initialScope === 'selected' && selectedReportIds.size > 0 && radioSelected) {
    radioSelected.checked = true;
  } else if (initialScope === 'section' && radioSection) {
    radioSection.checked = true;
  } else if (radioAll) {
    radioAll.checked = true;
  }

  toggleDeleteScopeView();
  modal.style.display = "flex";

  // Load sections from backend
  await loadSectionsForDeleteModal();
}

function closeDeleteReportsModal() {
  const modal = document.getElementById("modal-delete-reports");
  if (modal) modal.style.display = "none";
}

function toggleDeleteScopeView() {
  const isSection = document.getElementById("del-scope-section")?.checked;
  const isSelected = document.getElementById("del-scope-selected")?.checked;
  const secBox = document.getElementById("del-sections-box");
  if (secBox) secBox.style.display = isSection ? "block" : "none";

  const confirmText = document.getElementById("btn-del-confirm-text");
  if (confirmText) {
    if (isSelected) {
      confirmText.innerText = `Delete ${selectedReportIds.size} Selected Reports in Bold Reports`;
    } else if (isSection) {
      confirmText.innerText = "Delete Selected Sections in Bold Reports";
    } else {
      confirmText.innerText = `Delete All (${reportsCache.length}) Reports in Bold Reports`;
    }
  }
}

async function loadSectionsForDeleteModal() {
  const listEl = document.getElementById("del-sections-list");
  if (!listEl || !currentRun) return;

  try {
    sectionsCache = await Api.getSections(currentRun.id);
    if (!sectionsCache || sectionsCache.length === 0) {
      const grouped = {};
      reportsCache.forEach(r => {
        const sec = r.folder || "/";
        grouped[sec] = (grouped[sec] || 0) + 1;
      });
      sectionsCache = Object.keys(grouped).sort().map(k => ({
        section: k,
        totalReports: grouped[k],
        uploadedReports: 0
      }));
    }

    listEl.innerHTML = sectionsCache.map((s, idx) => `
      <label class="del-section-item">
        <span style="display:flex;align-items:center;gap:8px;">
          <input type="checkbox" class="del-section-cb" value="${escapeHtml(s.section)}" checked>
          <strong>${escapeHtml(s.section)}</strong>
        </span>
        <span class="pill" style="font-size:11px;background:var(--br-surface-hover);color:var(--br-text-secondary);">
          ${s.totalReports} report${s.totalReports === 1 ? '' : 's'}
        </span>
      </label>
    `).join("");
  } catch (err) {
    listEl.innerHTML = `<div style="color:var(--br-danger);font-size:12px;padding:6px;">Failed to load sections: ${escapeHtml(err.message)}</div>`;
  }
}

function toggleAllDeleteSections(checked) {
  document.querySelectorAll(".del-section-cb").forEach(cb => cb.checked = checked);
}

async function executeDeleteReports() {
  if (!currentRun) return;

  const btnConfirm = document.getElementById("btn-del-confirm");
  const btnCancel = document.getElementById("btn-del-cancel");
  const confirmText = document.getElementById("btn-del-confirm-text");
  const statusEl = document.getElementById("del-status-message");

  const isAll = document.getElementById("del-scope-all")?.checked;
  const isSection = document.getElementById("del-scope-section")?.checked;
  const isSelected = document.getElementById("del-scope-selected")?.checked;
  const deleteCategories = document.getElementById("del-option-categories")?.checked || false;

  let options = {};
  if (isAll) {
    options = { deleteAll: true, deleteCategories };
  } else if (isSection) {
    const checkedSections = Array.from(document.querySelectorAll(".del-section-cb:checked")).map(cb => cb.value);
    if (checkedSections.length === 0) {
      await showAlertDialog({ title: "No Section Selected", message: "Please select at least one section to delete." });
      return;
    }
    options = { sections: checkedSections, deleteCategories };
  } else if (isSelected) {
    if (selectedReportIds.size === 0) {
      await showAlertDialog({ title: "No Reports Selected", message: "No reports are currently selected in the Report Library." });
      return;
    }
    options = { reportIds: Array.from(selectedReportIds) };
  }

  // Confirmation prompt
  const scopeMsg = isAll ? `ALL ${reportsCache.length} reports` :
                   isSection ? `${options.sections.length} section(s)` :
                   `${selectedReportIds.size} selected report(s)`;

  const confirmed = await showConfirmDialog({
    title: "Delete Reports from Bold Reports",
    message: `Are you sure you want to delete ${scopeMsg} from Bold Reports Server?\n\nThis will remove them from the destination server and reset their local migration state to Analysed.`,
    confirmText: "Permanently Delete",
    danger: true
  });
  if (!confirmed) return;

  // Update button state
  if (btnConfirm) btnConfirm.disabled = true;
  if (btnCancel) btnCancel.disabled = true;
  if (confirmText) confirmText.innerText = "Deleting from Bold Reports...";
  if (statusEl) {
    statusEl.style.display = "block";
    statusEl.style.background = "var(--br-info-bg)";
    statusEl.style.color = "var(--br-info-text)";
    statusEl.style.border = "1px solid var(--br-info-border)";
    statusEl.innerHTML = `<strong>Processing:</strong> Deleting ${escapeHtml(scopeMsg)} from Bold Reports destination...`;
  }

  try {
    const res = await Api.deleteDestinationReports(currentRun.id, options);
    if (res.success) {
      if (statusEl) {
        statusEl.style.background = "var(--br-success-bg)";
        statusEl.style.color = "var(--br-success-text)";
        statusEl.style.border = "1px solid var(--br-success-border)";
        statusEl.innerHTML = `<strong>Success:</strong> ${escapeHtml(res.message)}`;
      }
      showToast(res.message);

      // Refresh Report Library and Estate counts
      await refreshLibraryState();
      await refreshConnectionsState();

      // Close modal after 1.5 seconds
      setTimeout(() => {
        closeDeleteReportsModal();
        if (btnConfirm) btnConfirm.disabled = false;
        if (btnCancel) btnCancel.disabled = false;
        if (confirmText) confirmText.innerText = "Permanently Delete from Bold Reports";
      }, 1500);
    } else {
      throw new Error(res.message || "Failed to delete reports.");
    }
  } catch (err) {
    if (statusEl) {
      statusEl.style.background = "var(--br-danger-bg)";
      statusEl.style.color = "var(--br-danger-text)";
      statusEl.style.border = "1px solid var(--br-danger-border)";
      statusEl.innerHTML = `<strong>Error:</strong> ${escapeHtml(err.message)}`;
    }
    showToast("Delete failed: " + err.message);
    if (btnConfirm) btnConfirm.disabled = false;
    if (btnCancel) btnCancel.disabled = false;
    if (confirmText) confirmText.innerText = "Permanently Delete from Bold Reports";
  }
}

async function deleteSingleBoldReport(reportId, reportName) {
  if (!currentRun) return;
  const confirmed = await showConfirmDialog({
    title: "Delete Report from Bold Reports",
    message: `Delete report '${reportName}' from Bold Reports destination?\n\nThis will remove it from the Bold Reports server and reset its status to Analysed.`,
    confirmText: "Delete Report",
    danger: true
  });
  if (!confirmed) return;

  showToast(`Deleting '${reportName}' from Bold Reports...`);
  try {
    const res = await Api.deleteDestinationReports(currentRun.id, { reportIds: [reportId] });
    if (res.success) {
      showToast(`Deleted '${reportName}' from Bold Reports.`);
      await refreshLibraryState();
      await refreshConnectionsState();
    } else {
      showToast("Delete failed: " + res.message);
    }
  } catch (err) {
    showToast("Delete error: " + err.message);
  }
}


/// Checks the widget scripts actually loaded before using them. On an air-gapped or
/// egress-filtered network the Bold Reports CDN never arrives and `$` / the widget plugins are
/// undefined, which used to throw outside the try and leave a blank modal with no explanation.
function boldWidgetsAvailable(kind) {
  if (typeof window.jQuery === "undefined") return false;
  const fn = kind === "designer" ? "boldReportDesigner" : "boldReportViewer";
  return typeof window.jQuery.fn?.[fn] === "function";
}

function showWidgetUnavailable(host, kind) {
  host.innerHTML = `
    <div class="note note-warn" style="margin:16px;">
      <strong>The Bold Reports ${kind === "designer" ? "Designer" : "Viewer"} could not load.</strong>
      <div style="margin-top:6px;font-size:12.5px;">
        Its scripts are served from <code>cdn.boldreports.com</code>. If this machine has no
        internet access, host those files locally and update the script tags in
        <code>index.html</code>.
      </div>
    </div>`;
}

/**
 * What the viewer/designer title shows for a report. The widgets are opened by the server's report
 * id (a GUID) when the report is on the destination, which is no use to read, so show the report's
 * name and keep the id for the widget only.
 */
function reportDisplayName(reportId, reportPath) {
  const rec = (typeof reportsCache !== "undefined" ? reportsCache : []).find(x => x.id === reportId);
  if (rec?.name) return rec.name;
  const looksLikeGuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(reportPath || "");
  return looksLikeGuid ? "Report" : (reportPath || reportId);
}

async function openInteractiveViewer(reportId, reportPath, mode = "staged", useSampleData = null) {
  const valRec = validationSummaryCache?.reports?.find(x => x.reportId === reportId);
  const libRec = (reportsCache || []).find(x => x.id === reportId);
  const offlineConverted = typeof isConvertedRun === "function" && isConvertedRun() && valRec?.status !== "Passed";
  const hasLegacyFileDb = typeof libRec?.dataSourceRefs === "string" && /\.mdb|\.accdb|dbf/i.test(libRec.dataSourceRefs);
  const autoSample = mode === "staged" && useSampleData === null && (valRec?.status === "DataSourceOffline" || offlineConverted || hasLegacyFileDb);
  const effectiveSample = mode === "staged" && Boolean(useSampleData ?? autoSample);

  window.__activeInspectReport = { reportId, reportPath, mode, useSampleData: effectiveSample };
  const modal = document.getElementById("modal-interactive-viewer");
  const host = document.getElementById("interactive-viewer-host");
  const title = document.getElementById("interactive-viewer-title");
  const pill = document.getElementById("interactive-viewer-mode-pill");
  const toggleWrap = document.getElementById("viewer-data-mode-toggle");
  const btnLive = document.getElementById("btn-viewer-mode-live");
  const btnSample = document.getElementById("btn-viewer-mode-sample");
  const offlineBanner = document.getElementById("interactive-viewer-offline-banner");

  if (!modal || !host) return;

  title.innerText = `Report Viewer — ${reportDisplayName(reportId, reportPath)}`;
  if (mode !== "staged") {
    pill.innerText = "Bold Reports Server";
    pill.className = "pill warn";
  } else if (effectiveSample) {
    pill.innerText = "Sample Data (No DB)";
    pill.className = "pill run";
  } else {
    pill.innerText = "Local Staged Engine";
    pill.className = "pill ok";
  }

  if (toggleWrap) toggleWrap.style.display = mode === "staged" ? "inline-flex" : "none";
  if (btnLive) btnLive.classList.toggle("active", !effectiveSample);
  if (btnSample) btnSample.classList.toggle("active", effectiveSample);
  if (offlineBanner) offlineBanner.style.display = "none";

  const sampleControls = document.getElementById("viewer-sample-controls");
  if (sampleControls) {
    sampleControls.style.display = effectiveSample ? "flex" : "none";
    if (effectiveSample) hydrateSampleDataControls();
  }

  modal.style.display = "flex";

  // Destroy previous viewer if any
  try { $(host).boldReportViewer("destroy"); } catch {}
  host.innerHTML = "";

  if (!boldWidgetsAvailable("viewer")) {
    showWidgetUnavailable(host, "viewer");
    return;
  }

  if (mode === "staged") {
    const serviceUrl = "/api/preview/runs/" + currentRun.id + (effectiveSample ? "/viewer-sample" : "/viewer");
    $(host).boldReportViewer({
      reportServiceUrl: serviceUrl,
      printMode: true,
      reportPath: reportPath || reportId,
      reportError: function () {
        if (!effectiveSample && offlineBanner) {
          offlineBanner.style.display = "flex";
        }
      },
      ajaxError: function () {
        if (!effectiveSample && offlineBanner) {
          offlineBanner.style.display = "flex";
        }
      }
    });
    return;
  }

  // Destination server mode. The URLs are built server-side from the run and the stored token:
  // the old client-side guess stripped "/site/x" and re-appended a path, producing URLs like
  // .../reporting/api/reporting/reportservice/api/Viewer, and passed an empty token whenever the
  // page had been refreshed since connecting. That is why uploaded reports would not open.
  host.innerHTML = `<div style="padding:24px;text-align:center;color:var(--br-text-muted);font-size:13px;">Connecting to Bold Reports Server…</div>`;

  let cfg;
  try {
    cfg = await Api.getEmbedConfig(currentRun.id);
  } catch (err) {
    showToast(err?.message || "Could not load Bold Reports server configuration.", true);
    host.innerHTML = `<div class="note note-warn" style="margin:16px;"><strong>Could not open this report on the server.</strong><div style="margin-top:6px;font-size:12.5px;">${escapeHtml(err?.message || "Unknown error")}</div></div>`;
    return;
  }

  host.innerHTML = "";
  $(host).boldReportViewer({
    reportServiceUrl: cfg.viewerServiceUrl,
    reportServerUrl: cfg.reportServerUrl,
    serviceAuthorizationToken: cfg.serviceAuthorizationToken,
    reportPath: reportPath
  });
}

/**
 * Sample data is a preview device, not a migration step: these choices live in the server's memory
 * for the run, never in the staged report, and the uploaded report keeps the data source it was
 * converted with.
 */
async function hydrateSampleDataControls() {
  if (!currentRun) return;
  const rows = document.getElementById("viewer-sample-rows");
  const value = document.getElementById("viewer-sample-rows-value");
  const seed = document.getElementById("viewer-sample-seed");
  if (!rows || !seed || rows.dataset.loadedFor === currentRun.id) return;

  try {
    const options = await Api.getSampleDataOptions(currentRun.id);
    rows.value = options.rowsPerDataset || 5;
    seed.value = options.randomSeed || 0;
    if (value) value.textContent = rows.value;
    rows.dataset.loadedFor = currentRun.id;
  } catch { }
}

function onSampleRowsInput(value) {
  const label = document.getElementById("viewer-sample-rows-value");
  if (label) label.textContent = value;
}

async function regenerateSampleData() {
  const active = window.__activeInspectReport;
  if (!active || !currentRun) return;

  const rows = Number(document.getElementById("viewer-sample-rows")?.value || 5);
  const seed = Number(document.getElementById("viewer-sample-seed")?.value || 0);

  try {
    await Api.setSampleDataOptions(currentRun.id, rows, seed);
    // Re-opening is what re-runs the generator: the viewer caches the prepared report stream.
    openInteractiveViewer(active.reportId, active.reportPath, "staged", true);
  } catch (err) {
    showToast(err.message || "Could not regenerate the sample data.", true);
  }
}

function downloadSampleData(format) {
  const active = window.__activeInspectReport;
  if (!active || !currentRun) return;

  const rows = Number(document.getElementById("viewer-sample-rows")?.value || 5);
  const seed = Number(document.getElementById("viewer-sample-seed")?.value || 0);
  const url = `/api/migration/runs/${currentRun.id}/reports/${active.reportId}/sample-data.${format}`
    + `?rows=${encodeURIComponent(rows)}&seed=${encodeURIComponent(seed)}`;
  window.open(url, "_blank");
}

function setInteractiveViewerDataMode(useSample) {
  const active = window.__activeInspectReport;
  if (!active || active.mode !== "staged") return;
  openInteractiveViewer(active.reportId, active.reportPath, "staged", Boolean(useSample));
}

function closeInteractiveViewer() {
  const modal = document.getElementById("modal-interactive-viewer");
  const host = document.getElementById("interactive-viewer-host");
  if (modal) modal.style.display = "none";
  if (host) {
    try { $(host).boldReportViewer("destroy"); } catch {}
    host.innerHTML = "";
  }
}

function switchViewerToDesigner() {
  const active = window.__activeInspectReport;
  closeInteractiveViewer();
  if (active) {
    openInteractiveDesigner(active.reportId, active.reportPath, active.mode || "staged");
  }
}

let __designerActiveReport = null;

async function openInteractiveDesigner(reportId, reportPath, mode = "staged") {
  const modal = document.getElementById("modal-interactive-designer");
  const host = document.getElementById("interactive-designer-host");
  const title = document.getElementById("interactive-designer-title");
  const pill = document.getElementById("interactive-designer-mode-pill");

  if (!modal || !host) return;

  const targetPath = reportPath || reportId;
  __designerActiveReport = { reportId, reportPath: targetPath, mode };
  const copilotBtn = document.getElementById("btn-designer-ai-copilot");
  const copilotDrawer = document.getElementById("designer-ai-copilot-drawer");
  if (copilotBtn) copilotBtn.style.display = mode === "staged" ? "inline-flex" : "none";
  if (copilotDrawer && mode !== "staged") copilotDrawer.style.display = "none";
  const copilotBody = document.getElementById("copilot-result-body");
  if (copilotBody) copilotBody.innerHTML = "";

  title.innerText = `Report Designer — ${reportDisplayName(reportId, targetPath)}`;
  const subtitle = document.getElementById("interactive-designer-subtitle");
  if (subtitle) {
    subtitle.innerText = mode === "staged"
      ? "Saves directly to staging and marks report for updated upload."
      : "Saves directly to the Bold Reports Server.";
  }
  pill.innerText = mode === "staged" ? "Local Staged Engine" : "Bold Reports Server";
  pill.className = mode === "staged" ? "pill ok" : "pill warn";

  modal.style.display = "flex";

  try { $(host).boldReportDesigner("destroy"); } catch {}
  host.innerHTML = "";

  if (!boldWidgetsAvailable("designer")) {
    showWidgetUnavailable(host, "designer");
    return;
  }

  if (mode === "staged") {
    $(host).boldReportDesigner({
      serviceUrl: "/api/preview/runs/" + currentRun.id + "/designer",
      create: function () {
        const designer = $(host).data("boldReportDesigner");
        if (designer && targetPath) {
          designer.openReport(targetPath);
        }
      },
      reportSaved: function () {
        showToast("Report changes saved to local staging.");
      }
    });
    return;
  }

  // Destination server mode — same server-built config as the viewer. The previous code also
  // passed `serverUrl`, which the designer ignores; the documented option is `reportServerUrl`.
  host.innerHTML = `<div style="padding:24px;text-align:center;color:var(--br-text-muted);font-size:13px;">Connecting to Bold Reports Server…</div>`;

  let cfg;
  try {
    cfg = await Api.getEmbedConfig(currentRun.id);
  } catch (err) {
    showToast(err?.message || "Could not load Bold Reports server configuration.", true);
    host.innerHTML = `<div class="note note-warn" style="margin:16px;"><strong>Could not open the designer on the server.</strong><div style="margin-top:6px;font-size:12.5px;">${escapeHtml(err?.message || "Unknown error")}</div></div>`;
    return;
  }

  host.innerHTML = "";
  $(host).boldReportDesigner({
    serviceUrl: cfg.designerServiceUrl,
    reportServerUrl: cfg.reportServerUrl,
    serviceAuthorizationToken: cfg.serviceAuthorizationToken,
    create: function () {
      const designer = $(host).data("boldReportDesigner");
      if (designer && targetPath) {
        designer.openReport(targetPath);
      }
    },
    reportSaved: function () {
      showToast("Report saved to Bold Reports Server.");
    }
  });
}

function closeInteractiveDesigner() {
  const modal = document.getElementById("modal-interactive-designer");
  const host = document.getElementById("interactive-designer-host");
  const drawer = document.getElementById("designer-ai-copilot-drawer");
  __designerActiveReport = null;
  if (drawer) drawer.style.display = "none";
  if (modal) modal.style.display = "none";
  if (host) {
    try { $(host).boldReportDesigner("destroy"); } catch {}
    host.innerHTML = "";
  }
  if (typeof refreshLibraryState === "function") refreshLibraryState();
  else loadValidationSummary(true);
}

async function openRenderLogs(reportPath) {
  const modal = document.getElementById("modal-render-logs");
  const body = document.getElementById("render-logs-body");
  const title = document.getElementById("render-logs-title");

  if (!modal || !body) return;
  title.innerText = `Diagnostic Error Logs: ${reportPath || "Report"}`;
  body.innerHTML = "<p style='color:var(--br-text-muted);'>Loading error logs...</p>";
  modal.style.display = "flex";

  try {
    const logs = await Api.getRenderLogs(currentRun.id, reportPath);
    if (!logs || logs.length === 0) {
      body.innerHTML = `
        <div style="padding:20px;text-align:center;color:var(--br-text-muted);">
          <p style="margin:0;font-size:14px;">No internal runtime errors logged for this report.</p>
        </div>`;
      return;
    }

    body.innerHTML = logs.map(e => `
      <div style="background:var(--br-danger-bg);border:1px solid var(--br-danger-border);border-radius:8px;padding:12px;margin-bottom:12px;">
        <div style="display:flex;justify-content:space-between;margin-bottom:6px;">
          <strong style="color:var(--br-danger);font-size:13px;">${escapeHtml(e.errorType || "Error")} — ${escapeHtml(e.methodName || "Render")}</strong>
          <small style="color:var(--br-text-muted);">${new Date(e.timestampUtc).toLocaleTimeString()}</small>
        </div>
        <div style="font-size:13px;color:var(--br-danger-text);margin-bottom:4px;font-weight:500;">${escapeHtml(e.message)}</div>
        ${e.exceptionMessage ? `<div style="font-size:12px;color:var(--br-danger-text);margin-bottom:4px;font-family:monospace;">Exception: ${escapeHtml(e.exceptionMessage)}</div>` : ""}
        ${e.stackTrace ? `<pre style="font-size:11px;background:var(--br-surface);border:1px solid var(--br-danger-border);border-radius:4px;padding:8px;max-height:140px;overflow:auto;margin:6px 0 0 0;color:var(--br-text-secondary);">${escapeHtml(e.stackTrace)}</pre>` : ""}
      </div>
    `).join("");
  } catch (err) {
    body.innerHTML = `<p style="color:var(--br-danger);">Failed loading error logs: ${escapeHtml(err.message)}</p>`;
  }
}

function closeRenderLogsModal() {
  const modal = document.getElementById("modal-render-logs");
  if (modal) modal.style.display = "none";
}

function openSnapshotZoom(imgSrc, title) {
  const modal = document.getElementById("modal-snapshot-zoom");
  const img = document.getElementById("snapshot-zoom-img");
  const t = document.getElementById("snapshot-zoom-title");
  if (modal && img) {
    img.src = imgSrc;
    if (t) t.innerText = `Visual Snapshot — ${title || ""}`;
    modal.style.display = "flex";
  }
}

function closeSnapshotZoom() {
  const modal = document.getElementById("modal-snapshot-zoom");
  if (modal) modal.style.display = "none";
}

// -----------------------------------------------------------------------------
// Destination Uploaded Reports: Server-Integration Actions (Step 3)
// -----------------------------------------------------------------------------
async function loadServerUploadedReports() {
  if (!currentRun) return;
  const runId = currentRun.id;
  const tbody = document.getElementById("server-uploaded-reports-tbody");
  if (!tbody) return;

  try {
    const res = await Api.getReports(runId);
    if (!currentRun || currentRun.id !== runId) return;
    const list = Array.isArray(res) ? res : (res?.reports || []);
    reportsCache = list;
    const uploaded = list.filter(r => r.status === "Uploaded" || r.state === "Uploaded" || r.uploaded);

    if (uploaded.length === 0) {
      tbody.innerHTML = `<tr><td colspan="4" style="text-align:center;color:var(--br-text-muted);padding:16px;">No reports have completed upload to Bold Reports Server yet.</td></tr>`;
      return;
    }

    tbody.innerHTML = uploaded.map(r => {
      const cat = r.folder ? r.folder.replace(/^\//, "") : "General";
      return `
        <tr>
          <td><strong>${escapeHtml(r.name)}</strong></td>
          <td><code>${escapeHtml(cat)}</code></td>
          <td><span class="pill ok">Uploaded</span></td>
          <td style="text-align:right;white-space:nowrap;">
            <button class="btn2 btn-sm" data-srv-action="viewer" data-report-id="${escapeHtml(r.id)}" title="View directly on destination Bold Reports Server">
              View on Server
            </button>
            <button class="btn btn-sm" data-srv-action="designer" data-report-id="${escapeHtml(r.id)}" style="margin-left:6px;" title="Edit directly on destination Bold Reports Server">
              Edit on Server
            </button>
          </td>
        </tr>
      `;
    }).join("");
  } catch (err) {
    console.error("Failed loading uploaded server reports:", err);
  }

  loadUploadOutcome();
}

/// Shows every report that did NOT reach the destination, with the reason and the fix.
/// Without this the count simply dropped and nothing said which reports were held back or why.
async function loadUploadOutcome() {
  if (!currentRun) return;
  const card = document.getElementById("upload-not-uploaded-card");
  const tbody = document.getElementById("upload-not-uploaded-tbody");
  const countEl = document.getElementById("upload-not-uploaded-count");
  if (!card || !tbody) return;

  let data;
  try {
    data = await Api.getUploadOutcome(currentRun.id);
  } catch {
    return; // non-critical panel; the main table already rendered
  }

  const list = data?.notUploaded || [];
  if (list.length === 0) {
    card.style.display = "none";
    return;
  }

  card.style.display = "block";
  if (countEl) countEl.innerText = list.length;

  tbody.innerHTML = list.map(r => `
    <tr>
      <td><strong>${escapeHtml(r.name)}</strong><div class="mono" style="font-size:11px;color:var(--br-text-muted);">${escapeHtml(r.path)}</div></td>
      <td><span class="pill warn">${escapeHtml(r.state)}</span></td>
      <td style="font-size:12px;">${escapeHtml(r.reason)}</td>
      <td style="font-size:12px;color:var(--br-text-secondary);">${escapeHtml(r.fix)}</td>
    </tr>`).join("");
}

async function openRdlDiffModal(reportId) {
  if (!currentRun || !reportId) return;
  selectedValidationReportId = reportId;
  const modal = document.getElementById("modal-rdl-diff");
  const titleEl = document.getElementById("rdl-diff-title");
  const bucketEl = document.getElementById("rdl-diff-bucket");
  const origEl = document.getElementById("rdl-code-original");
  const xfrmEl = document.getElementById("rdl-code-transformed");

  const convertedRun = isConvertedRun();
  const rep = validationSummaryCache?.reports?.find(x => x.reportId === reportId)
    || (reportsCache || []).find(x => x.id === reportId);
  if (titleEl) {
    titleEl.innerText = convertedRun
      ? `Converted RDL Preview — ${rep?.name || reportId}`
      : `RDL Source vs Transformed — ${rep?.name || reportId}`;
  }
  const leftPaneTitle = document.getElementById("rdl-pane-left-title");
  const rightPaneTitle = document.getElementById("rdl-pane-right-title");
  const sourcePaneLabel = isCrystalRun()
    ? "Source Crystal (.rpt)"
    : isOfficeRun() ? `Source Office (${getConvertedSourceExtLabel()})` : "Original Source RDL";
  if (leftPaneTitle) leftPaneTitle.innerText = sourcePaneLabel;
  if (rightPaneTitle) rightPaneTitle.innerText = convertedRun ? "Converted Bold Reports RDL" : "Transformed / Staged RDL";
  if (origEl) origEl.innerText = "Loading RDL...";
  if (xfrmEl) xfrmEl.innerText = "Loading RDL...";
  if (modal) modal.style.display = "flex";

  await loadReportRdlDiff({ id: reportId, bucket: rep?.bucket });
  if (bucketEl && rdlCache[reportId]?.bucket) {
    bucketEl.innerText = rdlCache[reportId].bucket;
    bucketEl.className = rdlCache[reportId].bucket === "NeedsReview" ? "pill warn" : "pill ok";
  }
}

function closeRdlDiffModal() {
  const modal = document.getElementById("modal-rdl-diff");
  if (modal) modal.style.display = "none";
}

// -----------------------------------------------------------------------------
// Visual Comparison Slider & Pixel-Diff Engine (Step 2 & Crystal Proofing)
// -----------------------------------------------------------------------------
let __cmpActiveReportId = null;
let __cmpAfterSrc = "";
let __cmpBeforeSrc = "";
let __cmpArtifactsByReport = {};
let __cmpFidelityByReport = {};
let __cmpFidelityFilter = "all";
let __cmpFidelitySearch = "";
let __cmpPreviewPageIdx = 0;
let __cmpVisualPairs = [];
let __cmpActivePairId = "";

function bindVisualCompareDelegation() {
  const modal = document.getElementById("modal-visual-compare");
  if (!modal || modal.dataset.cmpBound === "1") return;
  modal.dataset.cmpBound = "1";

  modal.addEventListener("click", (ev) => {
    const pairBtn = ev.target.closest("[data-cmp-pair-id]");
    if (pairBtn) {
      selectCompareVisualPair(pairBtn.dataset.cmpPairId);
      return;
    }
    const zoomEl = ev.target.closest("[data-cmp-zoom-url]");
    if (zoomEl) {
      openSnapshotZoom(zoomEl.dataset.cmpZoomUrl, zoomEl.dataset.cmpZoomTitle || "Snapshot");
      return;
    }
    const pageBtn = ev.target.closest("[data-cmp-preview-page]");
    if (pageBtn) {
      __cmpPreviewPageIdx = parseInt(pageBtn.dataset.cmpPreviewPage, 10) || 0;
      renderCrystalPreviewComparison();
      return;
    }
    const fBtn = ev.target.closest("[data-cmp-fidelity-filter]");
    if (fBtn) {
      __cmpFidelityFilter = fBtn.dataset.cmpFidelityFilter || "all";
      renderReportFidelityLedger();
      return;
    }
    const aiAction = ev.target.closest("[data-ai-verdict-action]");
    if (aiAction) {
      const act = aiAction.dataset.aiVerdictAction;
      if (act === "settings") {
        closeVisualCompareModal();
        if (typeof openSettingsModal === "function") openSettingsModal("ai");
      } else if (act === "rerun") {
        loadAiVisualVerdict(true);
      } else if (act === "fix-with-ai") {
        setCompareMode("ai-fix");
      } else if (act === "layout-audit") {
        runCompareZeroPiiLayoutAudit();
      }
      return;
    }
    const aiFixAction = ev.target.closest("[data-cmp-ai-fix-action]");
    if (aiFixAction && __cmpActiveReportId) {
      const act = aiFixAction.dataset.cmpAiFixAction;
      if (act === "settings") {
        closeVisualCompareModal();
        if (typeof openSettingsModal === "function") openSettingsModal("ai");
      } else if (act === "run") {
        runCompareAiFix();
      } else if (act === "layout-audit") {
        runCompareZeroPiiLayoutAudit(true);
      } else if (act === "accept") {
        acceptCompareAiFix();
      } else if (act === "revert") {
        revertCompareAiFix();
      } else if (act === "refresh") {
        loadCompareAiFixPanel(true);
      } else if (act?.startsWith("escalate-")) {
        const method = act.replace("escalate-", "");
        handleAiFixEscalate(__cmpActiveReportId, method, aiFixAction, "cmp");
      }
      return;
    }
    const cryAiAction = ev.target.closest("[data-cmp-crystal-ai-action]");
    if (cryAiAction) {
      const act = cryAiAction.dataset.cmpCrystalAiAction;
      if (act === "settings") {
        closeVisualCompareModal();
        if (typeof openSettingsModal === "function") openSettingsModal("ai");
      } else if (act === "recover" && __cmpActiveReportId && typeof runCrystalAiRecovery === "function") {
        runCrystalAiRecovery([__cmpActiveReportId]).then(() => loadCompareCrystalAiPanel(true));
      } else if (act === "refresh") {
        loadCompareCrystalAiPanel(true);
      }
    }
  });

  modal.addEventListener("input", (ev) => {
    if (ev.target && ev.target.id === "cmp-fidelity-search") {
      __cmpFidelitySearch = (ev.target.value || "").trim().toLowerCase();
      renderReportFidelityLedger();
    }
  });
}

function setComparePairLabels(leftText, rightText) {
  const swL = document.getElementById("cmp-swipe-left-label");
  const swR = document.getElementById("cmp-swipe-right-label");
  const sdL = document.getElementById("cmp-side-left-label");
  const sdR = document.getElementById("cmp-side-right-label");
  if (swL) swL.textContent = `Left: ${leftText}`;
  if (swR) swR.textContent = `Right: ${rightText}`;
  if (sdL) sdL.textContent = leftText;
  if (sdR) sdR.textContent = rightText;
}

function renderCompareLayerBar() {
  const bar = document.getElementById("cmp-crystal-layer-bar");
  const pills = document.getElementById("cmp-layer-pills");
  if (!bar || !pills) return;

  const mode = document.querySelector("#cmp-mode-chips .chip.active")?.id?.replace("cmp-mode-", "") || "swipe";
  const isVisualTab = ["swipe", "side", "diff", "ai"].includes(mode);
  if (!isVisualTab || !isCrystalRun() || __cmpVisualPairs.length === 0) {
    bar.style.display = "none";
    return;
  }

  bar.style.display = "flex";
  pills.innerHTML = __cmpVisualPairs.map(p =>
    `<button type="button" class="seg-btn ${p.id === __cmpActivePairId ? "active" : ""}" data-cmp-pair-id="${escapeHtml(p.id)}" style="padding:4px 10px;font-size:12px;">${escapeHtml(p.label)}</button>`
  ).join("");
}

function syncAiComparePreview() {
  const pair = __cmpVisualPairs.find(p => p.id === __cmpActivePairId) || __cmpVisualPairs[0] || null;
  const crystal = typeof isCrystalRun === "function" && isCrystalRun();
  const titleEl = document.getElementById("cmp-ai-panel-title");
  const badgeEl = document.getElementById("cmp-ai-panel-badge");
  const leftEl = document.getElementById("cmp-ai-left-label");
  const rightEl = document.getElementById("cmp-ai-right-label");
  const bImg = document.getElementById("cmp-ai-before-img");
  const aImg = document.getElementById("cmp-ai-after-img");

  const leftLabel = pair?.leftLabel || (crystal ? "Crystal Render (.RPT)" : "Source (SSRS Viewer)");
  const rightLabel = pair?.rightLabel || "Migrated (Bold Reports)";
  if (titleEl) titleEl.textContent = `${leftLabel} vs ${rightLabel}`;
  if (badgeEl) badgeEl.textContent = pair?.label || (crystal ? "Crystal AI Check" : "SSRS Viewer Check");
  if (leftEl) leftEl.textContent = leftLabel;
  if (rightEl) rightEl.textContent = rightLabel;

  if (bImg) {
    if (__cmpBeforeSrc) bImg.src = __cmpBeforeSrc;
    else bImg.removeAttribute("src");
  }
  if (aImg) {
    if (__cmpAfterSrc) aImg.src = __cmpAfterSrc;
    else aImg.removeAttribute("src");
  }
}

function selectCompareVisualPair(pairId) {
  const pair = __cmpVisualPairs.find(p => p.id === pairId) || __cmpVisualPairs[0];
  if (!pair) return;
  __cmpActivePairId = pair.id;
  __cmpBeforeSrc = pair.beforeSrc || "";
  __cmpAfterSrc = pair.afterSrc || "";
  setComparePairLabels(pair.leftLabel, pair.rightLabel);
  renderCompareLayerBar();
  syncAiComparePreview();
  if (__cmpAfterSrc) {
    loadCompareImages(__cmpBeforeSrc, __cmpAfterSrc, pair.id !== "playwright");
  }
  if (activeCompareMode() === "ai") {
    loadAiVisualVerdict(false);
  }
}

async function openVisualCompareModal(reportId, refreshSource = false, initialMode = null, initialFidelityFilter = null) {
  if (!currentRun || !reportId) return;
  bindVisualCompareDelegation();

  const valRec = validationSummaryCache?.reports?.find(x => x.reportId === reportId);
  const libRec = (reportsCache || []).find(x => x.id === reportId);
  const crystalRun = isCrystalRun();
  const officeRun = typeof isOfficeRun === "function" && isOfficeRun();
  const convertedRun = crystalRun || officeRun;
  const r = valRec || (libRec ? { reportId: libRec.id, name: libRec.name, path: libRec.path, screenshotUrl: null } : null);

  if (!convertedRun && (!r || !r.screenshotUrl) && initialMode !== "ai-fix" && initialMode !== "xml") {
    showToast("Run Step 2 visual verification on this report first to capture its snapshot.");
    return;
  }
  if (!r) {
    showToast("Report metadata not loaded yet.", true);
    return;
  }

  const reportChanged = __cmpActiveReportId !== reportId;
  __cmpActiveReportId = reportId;
  if (reportChanged) {
    __cmpFidelityFilter = initialFidelityFilter || "all";
    __cmpFidelitySearch = "";
    __cmpPreviewPageIdx = 0;
  } else if (initialFidelityFilter) {
    __cmpFidelityFilter = initialFidelityFilter;
  }

  document.querySelectorAll("#modal-visual-compare .cmp-crystal-only").forEach(el => {
    el.style.display = crystalRun ? "inline-flex" : "none";
  });
  document.querySelectorAll("#modal-visual-compare .cmp-ssrs-only").forEach(el => {
    el.style.display = convertedRun ? "none" : "inline-flex";
  });
  // Crystal, Word and PowerPoint runs share the AI restructure tab removed in edfa9e0;
  // all converted runs expose the Fidelity Ledger chip.
  document.querySelectorAll("#modal-visual-compare .cmp-converted-only").forEach(el => {
    el.style.display = convertedRun ? "inline-flex" : "none";
  });
  const fidelityChip = document.getElementById("cmp-mode-fidelity");
  if (fidelityChip) fidelityChip.style.display = convertedRun ? "inline-flex" : "none";

  const convPill = document.getElementById("cmp-conversion-pill");
  if (convPill) {
    if (convertedRun && libRec?.conversionRate != null) {
      convPill.style.display = "inline-flex";
      convPill.textContent = `${Number(libRec.conversionRate).toFixed(1).replace(/\.0$/, "")}% fidelity`;
    } else {
      convPill.style.display = "none";
    }
  }
  const ssrsSnapBtn = document.getElementById("btn-cmp-ssrs-snap");
  if (ssrsSnapBtn) ssrsSnapBtn.style.display = convertedRun ? "none" : "inline-flex";

  const modal = document.getElementById("modal-visual-compare");
  const titleEl = document.getElementById("cmp-modal-title");
  if (titleEl) titleEl.innerText = `Visual Comparison — ${r.name}`;

  __cmpVisualPairs = [];
  let crystalHasPreviewPair = false;
  let crystalHasDesignerPair = false;

  if (crystalRun) {
    try {
      const arts = await ensureCrystalArtifactsLoaded(reportId, false);
      const cPrev = filterCrystalArtifacts(arts, "CrystalPreviewPng")[0];
      const bPrev = filterCrystalArtifacts(arts, "BoldPreviewPng")[0];
      if (cPrev && bPrev) {
        crystalHasPreviewPair = true;
        __cmpVisualPairs.push({
          id: "crystal-preview",
          label: "Preview (Page 1)",
          leftLabel: "Crystal Preview",
          rightLabel: "Bold Reports Preview",
          beforeSrc: resolveCrystalArtifactUrl(currentRun.id, reportId, cPrev),
          afterSrc: resolveCrystalArtifactUrl(currentRun.id, reportId, bPrev)
        });
      }
      const cDes = findCrystalArtifact(arts, "CrystalDesignPng", "1-crystal-design.png");
      const bDes = findCrystalArtifact(arts, "BoldDesignerPng", "7-bold-designer.png");
      if (cDes && bDes) {
        crystalHasDesignerPair = true;
        __cmpVisualPairs.push({
          id: "bold-designer",
          label: "Bold Designer vs Crystal",
          leftLabel: "Crystal Design (.RPT)",
          rightLabel: "Bold Reports Designer",
          beforeSrc: resolveCrystalArtifactUrl(currentRun.id, reportId, cDes),
          afterSrc: resolveCrystalArtifactUrl(currentRun.id, reportId, bDes)
        });
      }
      if (r.screenshotUrl) {
        __cmpVisualPairs.push({
          id: "playwright",
          label: "Rendered Preview",
          leftLabel: cPrev ? "Crystal Preview (.RPT)" : "Crystal Design (No DB Preview)",
          rightLabel: "Bold Reports Preview",
          beforeSrc: `/api/migration/runs/${currentRun.id}/screenshots/${reportId}/source.png${refreshSource ? `?refresh=true&t=${Date.now()}` : `?t=${valRenderVersion}`}`,
          afterSrc: `${r.screenshotUrl}?t=${valRenderVersion}`
        });
      }
      const rDes = findCrystalArtifact(arts, "RdlDesignPng", "7-rdl-design.png");
      if (cDes && rDes) {
        __cmpVisualPairs.push({
          id: "crystal-design",
          label: "Structural Diagram",
          leftLabel: "Crystal Structure Diagram",
          rightLabel: "RDL Structure Diagram",
          beforeSrc: resolveCrystalArtifactUrl(currentRun.id, reportId, cDes),
          afterSrc: resolveCrystalArtifactUrl(currentRun.id, reportId, rDes)
        });
      }
    } catch { }
  } else if (r.screenshotUrl) {
    __cmpVisualPairs.push({
      id: "playwright",
      label: "Rendered Preview",
      leftLabel: officeRun ? "Reference PNG (Optional)" : "Source (SSRS)",
      rightLabel: "Migrated (Bold Reports)",
      beforeSrc: officeRun ? "" : `/api/migration/runs/${currentRun.id}/screenshots/${reportId}/source.png${refreshSource ? `?refresh=true&t=${Date.now()}` : `?t=${valRenderVersion}`}`,
      afterSrc: `${r.screenshotUrl}?t=${valRenderVersion}`
    });
  }

  const hasRenderPairForAi = __cmpVisualPairs.some(p => p.beforeSrc && p.afterSrc);
  const showVisualAi = crystalRun || !officeRun || hasRenderPairForAi;
  document.querySelectorAll("#modal-visual-compare .cmp-ai-visual").forEach(el => {
    el.style.display = showVisualAi ? "inline-flex" : "none";
  });

  const defaultMode = initialMode
    || (__cmpVisualPairs.length > 0
      ? (crystalRun && !crystalHasPreviewPair && crystalHasDesignerPair ? "crystal-design" : (officeRun ? "side" : "swipe"))
      : (officeRun ? "fidelity" : "crystal-design"));

  if (__cmpVisualPairs.length > 0) {
    selectCompareVisualPair(__cmpVisualPairs[0].id);
  } else {
    __cmpAfterSrc = "";
    __cmpBeforeSrc = "";
    __cmpActivePairId = "";
    setComparePairLabels(crystalRun ? "Crystal Render" : "Source", "Migrated (Bold Reports)");
    renderCompareLayerBar();
    syncAiComparePreview();
    const afterImg = document.getElementById("cmp-after-img");
    const beforeImg = document.getElementById("cmp-before-img");
    const sideAfter = document.getElementById("cmp-side-after");
    const sideBefore = document.getElementById("cmp-side-before");
    const noticeEl = document.getElementById("cmp-source-notice");
    const pillEl = document.getElementById("cmp-similarity-pill");
    if (afterImg) afterImg.removeAttribute("src");
    if (beforeImg) beforeImg.removeAttribute("src");
    if (sideAfter) sideAfter.removeAttribute("src");
    if (sideBefore) sideBefore.removeAttribute("src");
    if (noticeEl) {
      noticeEl.style.display = "block";
      noticeEl.innerHTML = crystalRun
        ? "No side-by-side preview images captured for this report yet. Inspect <strong>Crystal AI Recovery</strong>, <strong>Fidelity Ledger</strong>, or <strong>Evidence</strong>, or run Step 2 visual verification."
        : (officeRun
          ? "No Playwright preview captured for this report yet. Run <strong>Validate</strong> on Step 2 to capture a Bold Reports preview, or inspect <strong>Fidelity Ledger</strong> and <strong>RDL XML Diff</strong>."
          : "Run Step 2 visual verification to capture a Bold Reports snapshot for side-by-side comparison.");
    }
    if (pillEl) {
      if (libRec?.conversionVerdict) {
        const vUp = String(libRec.conversionVerdict).toUpperCase();
        pillEl.className = (vUp.includes("CONVERTED") || vUp === "ACCEPTED") ? "pill ok" : vUp.includes("REVIEW") ? "pill warn" : "pill fail";
        pillEl.innerText = libRec.conversionRate != null && !vUp.includes("%")
          ? `${libRec.conversionVerdict} · ${Number(libRec.conversionRate).toFixed(1).replace(/\.0$/, "")}%`
          : libRec.conversionVerdict;
      } else {
        pillEl.className = "pill";
        pillEl.innerText = "Crystal Report";
      }
    }
  }

  setCompareMode(defaultMode);
  setCompareZoom("fit");
  onCompareSliderInput(50);
  const rangeEl = document.getElementById("cmp-swipe-range");
  if (rangeEl) rangeEl.value = "50";
  syncCompareModalScenarioHighlight(null, valRec);

  if (modal) modal.style.display = "flex";
}

function setCompareZoom(zoomMode) {
  const is100 = zoomMode === "100";
  document.getElementById("btn-cmp-zoom-fit")?.classList.toggle("active", !is100);
  document.getElementById("btn-cmp-zoom-100")?.classList.toggle("active", is100);
  document.querySelectorAll("#cmp-pane-swipe .cmp-stage, #cmp-pane-side .cmp-stage, #cmp-pane-diff .cmp-stage").forEach(el => {
    el.classList.toggle("is-zoom-100", is100);
  });
}

async function decideActiveCompareReport(approved) {
  if (!currentRun || !__cmpActiveReportId) return;
  const repId = __cmpActiveReportId;
  try {
    if (approved) {
      await Api.approveReport(currentRun.id, repId, "Approved via Screen 4 Compare Studio");
      showToast("Report approved for migration.");
    } else {
      await Api.flagReport(currentRun.id, repId, "Flagged for Designer review via Compare Studio");
      showToast("Report flagged for Designer review.");
    }
    closeVisualCompareModal();
    if (typeof refreshLibraryState === "function") await refreshLibraryState();
  } catch (err) {
    showToast(`Could not update report decision: ${err.message}`, true);
  }
}

async function loadCompareXmlDiff() {
  if (!currentRun || !__cmpActiveReportId) return;
  const reportId = __cmpActiveReportId;
  const origEl = document.getElementById("cmp-xml-original");
  const xfrmEl = document.getElementById("cmp-xml-transformed");
  const leftTitle = document.getElementById("cmp-xml-left-title");
  const rightTitle = document.getElementById("cmp-xml-right-title");

  if (leftTitle) {
    leftTitle.textContent = isCrystalRun()
      ? "Source Crystal (.rpt)"
      : isOfficeRun() ? `Source Office (${getConvertedSourceExtLabel()})` : "Original Source RDL";
  }
  if (rightTitle) {
    rightTitle.textContent = isConvertedRun() ? "Converted Bold Reports RDL" : "Transformed / Staged RDL";
  }
  if (origEl) origEl.textContent = "Loading RDL...";
  if (xfrmEl) xfrmEl.textContent = "Loading RDL...";

  try {
    const data = rdlCache[reportId] || await Api.getReportRdl(currentRun.id, reportId);
    rdlCache[reportId] = data;
    if (__cmpActiveReportId !== reportId) return;
    if (origEl) {
      origEl.textContent = data.originalRdl
        || (isCrystalRun()
          ? "Source report is a Crystal Reports (.rpt) binary. Inspect Extraction XML & Ledgers in the Evidence tab; converted RDL 2016 is shown on the right."
          : isOfficeRun()
            ? `Source file is an Office ${getConvertedSourceExtLabel()} binary, which has no RDL representation; converted RDL 2016 is shown on the right.`
            : "Original SSRS RDL is not available in staging.");
    }
    if (xfrmEl) {
      xfrmEl.textContent = data.transformedRdl || "No transformed RDL recorded yet.";
    }
  } catch (err) {
    if (origEl) origEl.textContent = `Error loading RDL: ${err.message}`;
    if (xfrmEl) xfrmEl.textContent = "";
  }
}

async function loadCompareCrystalAiPanel(force = false) {
  const host = document.getElementById("cmp-crystal-ai-body");
  if (!host || !currentRun || !__cmpActiveReportId) return;
  if (!isCrystalRun()) {
    host.innerHTML = buildAiNotice("Crystal AI Recovery applies to Crystal (.rpt) runs only.", "", false);
    return;
  }
  if (host.dataset.loadedFor === __cmpActiveReportId && !force) return;

  const reportId = __cmpActiveReportId;
  host.innerHTML = `<div style="padding:24px;text-align:center;color:var(--br-text-muted);font-size:13px;"><span class="bm-spin"></span> Checking Crystal AI recovery status...</div>`;
  try {
    const status = await Api.getCrystalAiRecoverStatus(currentRun.id);
    if (__cmpActiveReportId !== reportId) return;
    host.dataset.loadedFor = reportId;
    const list = Array.isArray(status?.recoverable) ? status.recoverable : [];
    const item = list.find(x => x.reportId === reportId);
    const configured = !!status?.configured;
    const providerLabel = status?.model ? `${status.provider} (${status.model})` : (status?.provider || "AI");

    if (!configured) {
      host.innerHTML = `
        <div class="note note-warn">
          <strong>AI Provider Key Not Configured</strong>
          <div style="margin-top:4px;font-size:12.5px;">${escapeHtml(status?.reason || "Add an Anthropic, OpenAI, Gemini, or Azure OpenAI key in Studio Settings -> AI Providers to run Crystal AI Recovery.")}</div>
          <div style="margin-top:10px;"><button type="button" class="btn2 btn-sm" data-cmp-crystal-ai-action="settings">Configure AI Provider →</button></div>
        </div>`;
      return;
    }

    if (status?.running) {
      host.innerHTML = `
        <div class="note">
          <span class="bm-spin"></span> <strong>Crystal AI Recovery is currently running (${escapeHtml(providerLabel)})...</strong>
          <div style="margin-top:8px;"><button type="button" class="btn2 btn-sm" data-cmp-crystal-ai-action="refresh">↻ Refresh Status</button></div>
        </div>`;
      return;
    }

    if (!item) {
      host.innerHTML = `
        <div class="note">
          <span class="pill ok">No Failed / Missed Recovery Needed</span>
          <div style="margin-top:6px;font-size:12.5px;">This report is not flagged as failed or missing items in Crystal AI Recovery. You can still inspect the Fidelity Ledger or edit it in Designer.</div>
        </div>`;
      return;
    }

    host.innerHTML = `
      <div class="card" style="padding:16px;">
        <div style="display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap;margin-bottom:10px;">
          <div>
            <strong>${escapeHtml(item.name || "Crystal Report")}</strong>
            <div class="mono" style="font-size:11.5px;color:var(--br-text-muted);">${escapeHtml(item.path || "")}</div>
          </div>
          <span class="pill ${item.kind === "failed" ? "fail" : "warn"}">${escapeHtml(item.kind === "failed" ? "Conversion Failed" : "Partial / Missed Constructs")}</span>
        </div>
        <div style="font-size:12.5px;color:var(--br-text-secondary);margin-bottom:12px;">
          Active provider: <strong>${escapeHtml(providerLabel)}</strong> · No Designer PNGs are sent to the model.
          ${item.summary ? `<div style="margin-top:4px;">${escapeHtml(item.summary)}</div>` : ""}
        </div>
        <div style="display:flex;gap:8px;justify-content:flex-end;">
          <button type="button" class="btn2 btn-sm" data-cmp-crystal-ai-action="refresh">↻ Refresh</button>
          <button type="button" class="btn-cobalt btn-sm" data-cmp-crystal-ai-action="recover">Resolve This Report with AI →</button>
        </div>
      </div>`;
  } catch (err) {
    host.innerHTML = buildAiNotice("Could not check Crystal AI Recovery status.", err?.message || "Unknown error", true);
  }
}

function closeVisualCompareModal() {
  const modal = document.getElementById("modal-visual-compare");
  if (modal) modal.style.display = "none";
}

function openActiveCompareInViewer() {
  if (!__cmpActiveReportId) return;
  const r = (reportsCache || []).find(x => x.id === __cmpActiveReportId)
    || validationSummaryCache?.reports?.find(x => x.reportId === __cmpActiveReportId);
  if (!r) return;
  const reportId = __cmpActiveReportId;
  closeVisualCompareModal();
  openInteractiveViewer(reportId, r.path || `/${r.name}`, "staged");
}

function openActiveCompareInDesigner() {
  if (!__cmpActiveReportId) return;
  const r = (reportsCache || []).find(x => x.id === __cmpActiveReportId)
    || validationSummaryCache?.reports?.find(x => x.reportId === __cmpActiveReportId);
  if (!r) return;
  const reportId = __cmpActiveReportId;
  closeVisualCompareModal();
  openInteractiveDesigner(reportId, r.path || `/${r.name}`, "staged");
}

// The tabs that show the source snapshot, where a missing snapshot is worth a notice.
const COMPARE_IMAGE_MODES = ["swipe", "side", "diff"];

function activeCompareMode() {
  return (document.querySelector("#cmp-mode-chips .chip.active")?.id || "").replace("cmp-mode-", "");
}

function setCompareMode(mode) {
  const modes = ["swipe", "side", "diff", "ai", "ai-fix", "crystal-ai", "fidelity", "xml", "data", "crystal-design", "crystal-preview", "evidence"];
  for (const m of modes) {
    const pane = document.getElementById(`cmp-pane-${m}`);
    const btn = document.getElementById(`cmp-mode-${m}`);
    if (pane) pane.style.display = m === mode ? "block" : "none";
    if (btn) btn.classList.toggle("active", m === mode);
  }
  const zoomBar = document.getElementById("cmp-zoom-bar");
  if (zoomBar) zoomBar.style.display = COMPARE_IMAGE_MODES.includes(mode) ? "flex" : "none";

  renderCompareLayerBar();
  const noticeEl = document.getElementById("cmp-source-notice");
  if (noticeEl && ["crystal-design", "crystal-preview", "crystal-ai", "ai-fix", "fidelity", "xml", "evidence"].includes(mode)) {
    noticeEl.style.display = "none";
  } else if (noticeEl && !__cmpAfterSrc && !["data"].includes(mode)) {
    noticeEl.style.display = "block";
  } else if (noticeEl && noticeEl.dataset.snapshotMissing === "1") {
    noticeEl.style.display = COMPARE_IMAGE_MODES.includes(mode) ? "block" : "none";
  }

  if (mode === "ai") {
    syncAiComparePreview();
    loadAiVisualVerdict();
  } else if (mode === "ai-fix") loadCompareAiFixPanel();
  else if (mode === "crystal-ai") loadCompareCrystalAiPanel();
  else if (mode === "xml") loadCompareXmlDiff();
  else if (mode === "data") loadDataDiff();
  else if (mode === "crystal-design") loadCrystalDesignComparison();
  else if (mode === "crystal-preview") loadCrystalPreviewComparison();
  else if (mode === "fidelity") loadReportFidelityLedger();
  else if (mode === "evidence") loadCrystalEvidenceTab();
}

// A vision model's judgement of the two renders. On demand only for SSRS Viewer renders (!isConvertedRun()):
// converted runs (Crystal, Word, PowerPoint) must never call ai-visual-verdict.
async function loadAiVisualVerdict(force = false) {
  const host = document.getElementById("cmp-ai-body");
  if (!host || !currentRun || !__cmpActiveReportId) return;
  const cacheKey = `${__cmpActiveReportId}:${__cmpActivePairId || "default"}`;
  if (host.dataset.loadedFor === cacheKey && !force) return;

  const reportId = __cmpActiveReportId;
  const pairId = __cmpActivePairId || null;

  host.innerHTML = force
    ? '<div style="padding:24px;text-align:center;color:var(--br-text-muted);font-size:13px;">'
      + '<span class="bm-spin"></span> Asking the model to compare both renders…</div>'
    : '<div style="padding:24px;text-align:center;color:var(--br-text-muted);font-size:13px;">Loading…</div>';

  let data;
  try {
    data = force
      ? await Api.runAiVisualVerdict(currentRun.id, reportId, true, pairId)
      : await Api.getAiVisualVerdict(currentRun.id, reportId, pairId);
  } catch (err) {
    host.innerHTML = buildAiNotice("Could not reach the review service.", err?.message || "Unknown error", true);
    return;
  }

  // Guard against a slow response landing after the operator moved to another report.
  if (__cmpActiveReportId !== reportId) return;

  host.dataset.loadedFor = `${reportId}:${__cmpActivePairId || "default"}`;
  host.innerHTML = buildAiVerdictHtml(data);
}

// The settings dialog sits under the compare dialog, so the compare view closes first.
function aiSettingsButton() {
  return '<div style="margin-top:10px;"><button type="button" class="btn2 btn-sm" '
    + 'data-ai-verdict-action="settings">Add an AI provider key</button></div>';
}

function buildAiNotice(title, detail, warn) {
  return '<div class="' + (warn ? "note note-warn" : "note") + '" style="margin:0;">'
    + "<strong>" + escapeHtml(title) + "</strong>"
    + '<div style="margin-top:4px;font-size:12.5px;">' + escapeHtml(detail || "") + "</div></div>";
}

function aiReviewButton(label, showFixShortcut = false) {
  return '<div style="display:flex;gap:8px;justify-content:flex-end;flex-wrap:wrap;margin-top:12px;">'
    + '<button type="button" class="btn2 btn-sm" data-ai-verdict-action="layout-audit" title="Render with Zero-PII synthetic sample data and audit Bold Reports layout only">Zero-PII Sample Layout Audit</button>'
    + (showFixShortcut
      ? '<button type="button" class="btn btn-sm" data-ai-verdict-action="fix-with-ai">Fix Layout &amp; Issues with AI →</button>'
      : '')
    + '<button type="button" class="btn btn-ghost" data-ai-verdict-action="rerun">'
    + escapeHtml(label) + "</button></div>";
}

function buildAiVerdictHtml(d) {
  if (!d || d.available === false) {
    if (d && d.hasImages === false) {
      return buildAiNotice(
        "Both renders are required.",
        d.reason || "Capture or convert both renders before running AI visual comparison.",
        false);
    }
    if (d && d.configured === false) {
      return buildAiNotice(
        "No AI provider is configured.",
        d.reason || "AI review needs a provider key. Everything else about validation works without it.",
        false) + aiSettingsButton();
    }
    return buildAiNotice("Not reviewed yet.", d?.reason || "", false) + aiReviewButton("Review this report");
  }

  if (d.status === "Failed") {
    return buildAiNotice("The review could not be completed.", d.reason || d.summary || "", true)
      + aiReviewButton("Try again");
  }

  const verdictLabel = {
    Match: "Same report",
    MinorDifferences: "Minor differences",
    MajorDifferences: "Major differences",
    Mismatch: "Not the same report",
    Unusable: "The renders could not be judged"
  }[d.verdict] || d.verdict || "Reviewed";

  const bad = d.verdict === "Mismatch" || d.verdict === "MajorDifferences";
  const noteClass = bad ? "note note-warn" : "note";

  // The headline is layoutOnly: it is the question a raw pixel diff cannot answer.
  const headline = d.layoutOnly
    ? "Layout only — nothing about the content differs"
    : "Content differs, not just layout";

  let html = '<div class="' + noteClass + '" style="margin:0 0 12px;">'
    + "<strong>" + escapeHtml(verdictLabel) + " · " + escapeHtml(headline) + "</strong>"
    + '<div style="margin-top:6px;font-size:12.5px;">' + escapeHtml(d.summary || "") + "</div>"
    + '<div style="margin-top:8px;display:flex;gap:6px;flex-wrap:wrap;">'
    + '<span class="pill ' + (d.layoutOnly ? "ok" : "warn") + '">'
    + (d.layoutOnly ? "Layout only" : "Content changed") + "</span>"
    + '<span class="pill">Confidence ' + escapeHtml(String(Math.round((Number(d.confidence) || 0) * 100)) + "%") + "</span>"
    + '<span class="pill">Suggests: ' + escapeHtml(d.recommendedAction || "review") + "</span>"
    + "</div></div>";

  html += buildAiSimilarityHtml(d);
  html += buildAiDataCompletenessHtml(d);

  const diffs = Array.isArray(d.differences) ? d.differences : [];
  if (diffs.length > 0) {
    const rank = { critical: 0, major: 1, minor: 2, info: 3 };
    const sorted = diffs.slice().sort((a, b) => (rank[a.severity] ?? 9) - (rank[b.severity] ?? 9));

    html += '<h4 style="margin:14px 0 6px;font-size:13px;">Differences the model could point at ('
      + sorted.length + ")</h4>"
      + '<div class="table-scroll" style="border:1px solid var(--br-border);border-radius:10px;max-height:260px;">'
      + "<table><thead><tr><th>Severity</th><th>Kind</th><th>Where</th><th>What</th></tr></thead><tbody>";

    for (const diff of sorted) {
      const severity = String(diff.severity || "minor");
      const pill = (severity === "critical" || severity === "major") ? "fail" : (severity === "minor" ? "warn" : "");
      let what = escapeHtml(diff.description || "");
      if (diff.sourceText || diff.migratedText) {
        what += '<div class="mono" style="margin-top:3px;font-size:11.5px;color:var(--br-text-secondary);">'
          + escapeHtml(diff.sourceText || "—") + " → " + escapeHtml(diff.migratedText || "—") + "</div>";
      }
      html += '<tr><td><span class="pill ' + pill + '">' + escapeHtml(severity) + "</span></td>"
        + "<td>" + escapeHtml(diff.category || "") + "</td>"
        + "<td>" + escapeHtml(diff.region || "unknown") + "</td>"
        + "<td>" + what + "</td></tr>";
    }
    html += "</tbody></table></div>";
  } else {
    html += '<p class="note" style="margin:0;font-size:12.5px;">The model listed no differences it could point at.</p>';
  }

  html += buildAiInstructionHtml(d);

  const tokens = (d.inputTokens || d.outputTokens)
    ? " · " + (d.inputTokens || "?") + " in / " + (d.outputTokens || "?") + " out tokens"
    : "";
  const seconds = Math.round((Number(d.durationMs) || 0) / 100) / 10;
  html += '<p class="note" style="margin:10px 0 0;font-size:11.5px;color:var(--br-text-muted);">'
    + escapeHtml((d.providerId || "") + " · " + (d.model || "") + " · " + seconds + " s" + tokens)
    + "</p>";

  const showFix = d.verdict !== "Match" || !d.dataComplete || diffs.length > 0;
  return html + aiReviewButton("Re-run review", showFix);
}

async function runCompareZeroPiiLayoutAudit(renderInsideAiFix = false) {
  if (!currentRun || !__cmpActiveReportId) return;
  const host = document.getElementById(renderInsideAiFix ? "cmp-ai-fix-audit-slot" : "cmp-ai-body");
  if (host) {
    host.innerHTML = '<div style="padding:18px;text-align:center;color:var(--br-text-muted);font-size:13px;"><span class="bm-spin"></span> Rendering with synthetic Zero-PII sample data and auditing Bold Reports layout…</div>';
  }
  try {
    const res = await Api.runAiLayoutAudit(currentRun.id, __cmpActiveReportId);
    if (renderInsideAiFix) {
      if (host) {
        host.innerHTML = res?.available === false
          ? buildAiNotice("Zero-PII Layout Audit unavailable.", res?.reason || "Configure an AI provider key first.", true)
          : `<div class="note" style="margin-top:10px;"><strong>Zero-PII Sample Layout Audit: ${escapeHtml(res.verdict || "Audited")}</strong><div style="margin-top:4px;font-size:12.5px;">${escapeHtml(res.summary || "")}</div></div>`;
      }
      return;
    }
    if (host) host.innerHTML = buildAiVerdictHtml(res);
  } catch (err) {
    if (host) host.innerHTML = buildAiNotice("Zero-PII Layout Audit failed.", err?.message || "Unknown error", true);
  }
}

async function loadCompareAiFixPanel(force = false) {
  const host = document.getElementById("cmp-ai-fix-body");
  if (!host || !currentRun || !__cmpActiveReportId) return;
  if (host.dataset.loadedFor === __cmpActiveReportId && !force) return;

  const reportId = __cmpActiveReportId;
  host.innerHTML = '<div style="padding:24px;text-align:center;color:var(--br-text-muted);font-size:13px;"><span class="bm-spin"></span> Loading AI Fix &amp; Layout state…</div>';
  try {
    const status = await Api.getAiFixStatus(currentRun.id, reportId);
    if (__cmpActiveReportId !== reportId) return;
    host.dataset.loadedFor = reportId;
    host.innerHTML = await buildCompareAiFixHtml(status);
    syncCompareModalScenarioHighlight(status?.plan || null);
  } catch (err) {
    host.innerHTML = buildAiNotice("Could not load AI Fix & Layout options.", err?.message || "Unknown error", true);
  }
}

async function buildCompareAiFixHtml(status) {
  const providerLabel = status.model ? `${status.provider} (${status.model})` : (status.provider || "not configured");
  const plan = status.plan || null;
  const reqParams = (plan?.missingParameters && plan.missingParameters.length > 0)
    ? plan.missingParameters
    : (status.requiredParameters || []);

  let candidatePreviewHtml = "";
  if (plan?.hasCandidate || plan?.hasOriginal) {
    try {
      const rdlDiff = await Api.getAiCandidateRdl(currentRun.id, __cmpActiveReportId);
      const beforeXml = (plan.status === "Accepted" && rdlDiff?.hasOriginal) ? rdlDiff.originalRdl : rdlDiff?.stagedRdl;
      const afterXml = (plan.status === "Accepted") ? rdlDiff?.stagedRdl : rdlDiff?.candidateRdl;

      if (plan.containsQueryChanges || status.queryPending) {
        candidatePreviewHtml += `
          <div class="card" style="padding:12px;margin-bottom:12px;border-color:var(--br-warn, #d97706);">
            <strong style="font-size:12.5px;">SQL Query &amp; Fields Review (Approval Required)</strong>
            ${plan.originalQuerySummary || plan.updatedQuerySummary
              ? `<div class="diff-split" style="margin-top:8px;">
                  <div class="diff-pane"><div class="diff-pane-title">Original Query Summary</div><pre class="diff-code" style="max-height:140px;">${escapeHtml(plan.originalQuerySummary || "(unchanged)")}</pre></div>
                  <div class="diff-pane"><div class="diff-pane-title">Proposed AI Query Summary</div><pre class="diff-code" style="max-height:140px;">${escapeHtml(plan.updatedQuerySummary || "(unchanged)")}</pre></div>
                </div>`
              : ""}
          </div>`;
      }

      if (beforeXml && afterXml) {
        const beforeFormatted = formatRdlXmlForDiff(beforeXml);
        const afterFormatted = formatRdlXmlForDiff(afterXml);
        const diffSummary = summarizeChangedXmlLines(beforeFormatted, afterFormatted);
        candidatePreviewHtml += `
          <div class="card" style="padding:12px;margin-bottom:12px;">
            <strong style="font-size:13px;">Before vs After RDL Changes (${plan.status === "Accepted" ? "Original .original.rdl → Current Staged RDL" : "Current Staged RDL → Verified AI Candidate"})</strong>
            ${diffSummary
              ? `<div style="margin-top:8px;font-size:12px;">${diffSummary}</div>`
              : `<div style="margin-top:6px;font-size:12px;color:var(--br-text-muted);">No XML text difference detected.</div>`}
            <details style="margin-top:8px;">
              <summary style="cursor:pointer;font-size:12px;font-weight:600;color:var(--br-cobalt-text, var(--br-text-secondary));">Show Full Side-by-Side Before &amp; After RDL XML</summary>
              <div class="diff-split" style="margin-top:8px;">
                <div class="diff-pane"><div class="diff-pane-title">Before (Original RDL)</div><pre class="diff-code" style="max-height:280px;">${escapeHtml(beforeFormatted)}</pre></div>
                <div class="diff-pane"><div class="diff-pane-title">After (AI Repaired RDL)</div><pre class="diff-code" style="max-height:280px;">${escapeHtml(afterFormatted)}</pre></div>
              </div>
            </details>
          </div>`;
      }
    } catch { }
  }

  return `
    <div class="card" style="padding:14px 16px;margin-bottom:12px;">
      <div style="display:flex;justify-content:space-between;align-items:flex-start;gap:12px;flex-wrap:wrap;">
        <div>
          <strong style="font-size:14px;">AI Layout Optimization, Query Repair &amp; Verification</strong>
          <div style="font-size:12px;color:var(--br-text-muted);margin-top:3px;">
            Active provider: <strong>${escapeHtml(providerLabel)}</strong> · Masking: <strong>${status.strictMasking ? "Strict Reversible" : "Standard"}</strong> · Connections &amp; DB passwords never leave your machine.
          </div>
        </div>
        ${!status.configured
          ? `<button type="button" class="btn2 btn-sm" data-cmp-ai-fix-action="settings">Configure AI Provider →</button>`
          : `<div style="display:flex;gap:6px;flex-wrap:wrap;">
              <button type="button" class="btn2 btn-sm" data-cmp-ai-fix-action="refresh">↻ Refresh</button>
              <button type="button" class="btn2 btn-sm" data-cmp-ai-fix-action="layout-audit">Zero-PII Sample Layout Audit</button>
            </div>`}
      </div>

      ${(status.instructions && status.instructions.length > 0)
        ? `<div style="font-size:12px;color:var(--br-text-secondary);margin-top:10px;padding:8px 10px;border-radius:8px;background:var(--br-surface-alt);">
            <strong>What AI can repair here:</strong> ${escapeHtml(status.instructions.slice(0, 3).join(" · "))}
          </div>`
        : ""}

      <div style="margin-top:12px;display:flex;flex-direction:column;gap:8px;">
        <label class="f" style="margin:0;">Optional instruction (leave blank to auto-diagnose fidelity gaps, runtime errors &amp; layout issues)
          <textarea id="cmp-ai-fix-prompt" rows="2" placeholder="e.g., Fix page overflow and align totals, or fix SQL compatibility without touching connections..." style="width:100%;font-size:12.5px;padding:8px;border:1px solid var(--br-border);border-radius:6px;background:var(--br-surface-alt);color:var(--br-text);">${escapeHtml(plan?.userPrompt || "")}</textarea>
        </label>
        <div style="display:flex;gap:14px;flex-wrap:wrap;align-items:center;font-size:12px;">
          <label style="display:inline-flex;align-items:center;gap:6px;cursor:pointer;">
            <input type="checkbox" id="cmp-ai-fix-query" ${plan?.containsQueryChanges ? "checked" : ""}> Allow SQL Query &amp; Fields edits (always requires Accept)
          </label>
          <label style="display:inline-flex;align-items:center;gap:6px;cursor:pointer;">
            <input type="checkbox" id="cmp-ai-fix-visuals" ${status.maskScreenshots ? "" : "checked"}> Include visual snapshots
          </label>
          <label style="display:inline-flex;align-items:center;gap:6px;cursor:pointer;">
            <input type="checkbox" id="cmp-ai-fix-zero-pii" ${status.maskScreenshots ? "checked" : ""}> Use Zero-PII synthetic sample screenshot only
          </label>
        </div>

        ${reqParams.length > 0
          ? `<div class="note" style="margin-top:4px;font-size:12px;">
              <strong>Execution Parameters (${reqParams.length}) — provide sample/runtime values to execute &amp; verify query edits:</strong>
              <div style="display:grid;grid-template-columns:repeat(auto-fit,minmax(180px,1fr));gap:8px;margin-top:8px;">
                ${reqParams.map(p => `
                  <label class="f" style="margin:0;font-size:11.5px;">${escapeHtml(p.prompt || p.name)} <code>(${escapeHtml(p.dataType || "String")})</code>
                    <input type="text" data-ai-fix-param="${escapeHtml(p.name)}" value="${escapeHtml(p.defaultValue || "")}" placeholder="${escapeHtml(p.name)}" style="font-size:12px;padding:5px 8px;">
                  </label>`).join("")}
              </div>
            </div>`
          : ""}

        <div style="display:flex;justify-content:flex-end;gap:8px;margin-top:4px;">
          <button type="button" class="btn btn-sm" data-cmp-ai-fix-action="run" ${!status.configured ? "disabled" : ""}>Analyze, Repair &amp; Verify (Max 3 Attempts)</button>
        </div>
      </div>
      <div id="cmp-ai-fix-audit-slot"></div>
    </div>
    ${candidatePreviewHtml}
    ${buildAiFixPlanHtml(plan, { actionAttr: "data-cmp-ai-fix-action", context: "cmp", smtpConfigured: status.smtpConfigured })}`;
}

function formatRdlXmlForDiff(xml) {
  if (!xml) return "";
  const raw = String(xml).trim();
  // Normalize minified single-line XML by breaking tags cleanly for line comparison.
  const expanded = raw.replace(/>\s*</g, ">\n<");
  let indent = 0;
  return expanded.split(/\r?\n/).map(line => {
    const trimmed = line.trim();
    if (!trimmed) return "";
    if (/^<\//.test(trimmed)) indent = Math.max(0, indent - 1);
    const out = "  ".repeat(indent) + trimmed;
    if (/^<[^!?/][^>]*[^/]>$/.test(trimmed) && !trimmed.includes("</")) indent++;
    return out;
  }).filter(Boolean).join("\n");
}

function summarizeChangedXmlLines(beforeText, afterText) {
  const bLines = beforeText.split("\n");
  const aLines = afterText.split("\n");
  const bSet = new Set(bLines.map(l => l.trim()));
  const aSet = new Set(aLines.map(l => l.trim()));
  const removed = bLines.filter(l => l.trim() && !aSet.has(l.trim())).slice(0, 12);
  const added = aLines.filter(l => l.trim() && !bSet.has(l.trim())).slice(0, 12);
  if (removed.length === 0 && added.length === 0) return "";
  return `<div style="display:flex;flex-direction:column;gap:4px;">
    ${removed.map(l => `<div class="mono" style="padding:3px 6px;border-radius:4px;background:color-mix(in srgb, var(--br-danger, #dc2626) 8%, transparent);color:var(--br-danger-text, #b91c1c);font-size:11.5px;">- ${escapeHtml(l.trim())}</div>`).join("")}
    ${added.map(l => `<div class="mono" style="padding:3px 6px;border-radius:4px;background:color-mix(in srgb, var(--br-success, #16a34a) 8%, transparent);color:var(--br-success-text, #15803d);font-size:11.5px;">+ ${escapeHtml(l.trim())}</div>`).join("")}
  </div>`;
}

function buildAiFixPlanHtml(plan, opts = {}) {
  if (!plan) {
    return `<p class="note" style="margin:0;font-size:12.5px;">No AI repair run yet for this report. Click above to diagnose and verify fixes locally.</p>`;
  }
  const attr = opts.actionAttr || "data-cmp-ai-fix-action";
  const ctx = opts.context || "cmp";
  const pillCls = plan.status === "Accepted" || plan.status === "Ready" ? "ok"
    : plan.status === "NeedsParameters" || plan.status === "NoChanges" ? "warn"
      : plan.status === "Failed" ? "fail" : "";

  const paramNotice = plan.status === "NeedsParameters"
    ? `<div class="note note-warn" style="margin-bottom:10px;">
        <strong>Parameter Values Required Before Execution Verification:</strong>
        <div style="font-size:12px;margin-top:3px;">Enter values above for the ${escapeHtml(String((plan.missingParameters || []).length))} required report parameter(s) and re-run verification.</div>
      </div>`
    : "";

  const escalationBanner = plan.escalationReady
    ? `<div class="card" style="padding:12px;margin-bottom:12px;border-color:var(--br-danger, #dc2626);background:color-mix(in srgb, var(--br-danger, #dc2626) 6%, var(--br-surface));">
        <strong style="font-size:13px;color:var(--br-danger-text, #b91c1c);">All ${escapeHtml(String(plan.attemptsUsed || 3))}/3 Verification Attempts Failed — Confirm 1-Click Support Escalation</strong>
        <div style="font-size:12px;color:var(--br-text-secondary);margin-top:4px;">
          ${escapeHtml(plan.escalationReason || plan.errorMessage || "Escalation bundle includes issue details, runtime errors, 3-attempt Q&A transcript, and redacted RDLs (zero DB credentials).")}
        </div>
        <div style="display:grid;grid-template-columns:1fr;gap:6px;margin-top:8px;">
          <input type="email" id="esc-reply-${escapeHtml(ctx)}-${escapeHtml(plan.reportId)}" placeholder="Optional reply-to email" style="font-size:12px;padding:6px 8px;border:1px solid var(--br-border);border-radius:6px;background:var(--br-surface);">
          <input type="text" id="esc-notes-${escapeHtml(ctx)}-${escapeHtml(plan.reportId)}" placeholder="Optional operator notes for support team" style="font-size:12px;padding:6px 8px;border:1px solid var(--br-border);border-radius:6px;background:var(--br-surface);">
        </div>
        <div style="display:flex;gap:6px;flex-wrap:wrap;margin-top:8px;">
          ${opts.smtpConfigured !== false
            ? `<button type="button" class="btn btn-danger btn-sm bm-cta-danger" ${attr}="escalate-smtp">Send to Support Now</button>
               <button type="button" class="btn2 btn-sm" ${attr}="escalate-download">Download Sanitized .zip</button>`
            : `<button type="button" class="btn btn-danger btn-sm bm-cta-danger" ${attr}="escalate-download">Download Sanitized .zip</button>`}
          <button type="button" class="btn2 btn-sm" ${attr}="escalate-mailclient">Open Mail App</button>
        </div>
      </div>`
    : "";

  const actionBar = (plan.status === "Ready" || plan.hasOriginal)
    ? `<div style="display:flex;gap:8px;flex-wrap:wrap;margin-bottom:10px;">
        ${plan.status === "Ready"
          ? `<button type="button" class="btn btn-sm bm-cta-highlight" ${attr}="accept">${plan.containsQueryChanges ? "Accept Query &amp; Report Changes" : "Accept &amp; Apply Fix"}</button>`
          : ""}
        ${plan.hasOriginal && (plan.status === "Accepted" || plan.autoApplied)
          ? `<button type="button" class="btn2 btn-sm" ${attr}="revert">Revert to .original.rdl</button>`
          : ""}
      </div>`
    : "";

  const editsList = Array.isArray(plan.edits) ? plan.edits : [];
  const unresolvedList = Array.isArray(plan.unresolved) ? plan.unresolved : [];

  const editsBreakdownHtml = editsList.length > 0
    ? `<h4 style="margin:10px 0 6px;font-size:12.5px;">Issues Detected &amp; Fixes (${editsList.length})</h4>
       <div style="display:flex;flex-direction:column;gap:6px;margin-bottom:10px;">
         ${editsList.map(e => `
           <div style="border:1px solid var(--br-border);border-radius:8px;padding:8px 10px;background:var(--br-surface-alt);font-size:12px;">
             <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;">
               <span><code>${escapeHtml(e.operation || "")}</code> on <code>${escapeHtml(e.target || e.itemName || "")}</code></span>
               <span class="pill ${e.applied ? "ok" : "warn"}" style="font-size:10.5px;">${e.applied ? "Applied" : escapeHtml(e.message || "Skipped")}</span>
             </div>
             ${e.finding ? `<div style="margin-top:4px;"><strong style="color:var(--br-warn-text, #b45309);">Issue:</strong> ${escapeHtml(e.finding)}</div>` : ""}
             ${e.reason ? `<div style="margin-top:2px;"><strong style="color:var(--br-success-text, #15803d);">Fix:</strong> ${escapeHtml(e.reason)}</div>` : ""}
             ${e.change ? `<div class="mono" style="margin-top:3px;font-size:11px;color:var(--br-text-muted);">${escapeHtml(e.change)}</div>` : ""}
           </div>`).join("")}
       </div>`
    : "";

  const unresolvedHtml = unresolvedList.length > 0
    ? `<div class="note" style="margin-bottom:10px;font-size:12px;">
         <strong>Remaining External / Manual Notes (${unresolvedList.length}):</strong>
         <ul style="margin:4px 0 0 18px;padding:0;">
           ${unresolvedList.map(u => `<li><strong>${escapeHtml(u.finding || "")}:</strong> ${escapeHtml(u.reason || "")}</li>`).join("")}
         </ul>
       </div>`
    : "";

  const attempts = Array.isArray(plan.attempts) ? plan.attempts : [];
  const attemptsHtml = attempts.length > 0
    ? `<h4 style="margin:10px 0 6px;font-size:12.5px;">Verification Loop Trace (${attempts.length}/${escapeHtml(String(plan.maxAttempts || 3))})</h4>
       <div style="display:flex;flex-direction:column;gap:6px;">
         ${attempts.map(a => `
           <div style="border:1px solid var(--br-border);border-radius:8px;padding:8px 10px;background:var(--br-surface-alt);">
             <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;">
               <strong style="font-size:12px;">Attempt ${escapeHtml(String(a.attemptNumber))}</strong>
               <span class="pill ${a.verificationPassed ? "ok" : "fail"}" style="font-size:10.5px;">${a.verificationPassed ? "Verified" : "Verification Failed"}</span>
             </div>
             ${a.aiSummary ? `<div style="font-size:12px;margin-top:4px;">${escapeHtml(a.aiSummary)}</div>` : ""}
             ${(a.verificationErrors && a.verificationErrors.length > 0)
               ? `<div style="font-size:11.5px;color:var(--br-danger-text, #b91c1c);margin-top:4px;">${a.verificationErrors.map(er => escapeHtml(er)).join("<br>")}</div>`
               : ""}
           </div>`).join("")}
       </div>`
    : "";

  return `
    ${paramNotice}
    ${escalationBanner}
    <div class="card" style="padding:12px 14px;">
      <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;margin-bottom:8px;">
        <div>
          <span class="pill ${pillCls}">${escapeHtml(plan.status || "Unknown")}</span>
          ${plan.verifiedDom ? `<span class="pill ok" style="margin-left:4px;">RDL DOM OK</span>` : ""}
          ${plan.verifiedRender ? `<span class="pill ok" style="margin-left:4px;">Render Verified</span>` : ""}
          ${plan.containsQueryChanges ? `<span class="pill warn" style="margin-left:4px;">Query Modified</span>` : ""}
          ${plan.autoApplied ? `<span class="pill ok" style="margin-left:4px;">Auto-Applied</span>` : ""}
        </div>
        <span style="font-size:11.5px;color:var(--br-text-muted);">Masked tokens: ${escapeHtml(String(plan.maskedTokensCount || 0))} · Applied edits: ${escapeHtml(String(plan.applied || 0))}</span>
      </div>
      <div style="font-size:12.5px;margin-bottom:8px;">${escapeHtml(plan.summary || plan.errorMessage || "")}</div>
      ${actionBar}
      ${editsBreakdownHtml}
      ${unresolvedHtml}
      ${attemptsHtml}
    </div>`;
}

function collectAiFixParams(containerSelector) {
  const params = {};
  document.querySelectorAll(`${containerSelector} [data-ai-fix-param]`).forEach(inp => {
    const k = inp.getAttribute("data-ai-fix-param");
    const v = inp.value;
    if (k && v !== undefined && v !== null && String(v).trim() !== "") params[k] = String(v);
  });
  return Object.keys(params).length > 0 ? params : null;
}

async function runCompareAiFix() {
  if (!currentRun || !__cmpActiveReportId) return;
  const host = document.getElementById("cmp-ai-fix-body");
  const userPrompt = document.getElementById("cmp-ai-fix-prompt")?.value?.trim() || null;
  const allowQueryEdits = !!document.getElementById("cmp-ai-fix-query")?.checked;
  const includeVisuals = !!document.getElementById("cmp-ai-fix-visuals")?.checked;
  const singleImageLayoutAuditOnly = !!document.getElementById("cmp-ai-fix-zero-pii")?.checked;
  const parameters = collectAiFixParams("#cmp-ai-fix-body");
  if (host) {
    host.innerHTML = '<div style="padding:24px;text-align:center;color:var(--br-text-muted);font-size:13px;"><span class="bm-spin"></span> Running masked AI repair &amp; local Bold Reports verification (up to 3 attempts)…</div>';
  }
  try {
    await Api.runAiFix(currentRun.id, __cmpActiveReportId, {
      userPrompt,
      allowQueryEdits,
      autoApplySafeFixes: false,
      includeVisuals,
      singleImageLayoutAuditOnly,
      parameters
    });
    await loadCompareAiFixPanel(true);
    if (typeof refreshLibraryState === "function") refreshLibraryState();
  } catch (err) {
    if (host) host.innerHTML = buildAiNotice("AI Fix could not complete.", err?.message || "Unknown error", true);
  }
}

async function acceptCompareAiFix() {
  if (!currentRun || !__cmpActiveReportId) return;
  try {
    const res = await Api.acceptAiFix(currentRun.id, __cmpActiveReportId);
    showToast(res?.message || "Accepted verified AI changes into staging.");
    await loadCompareAiFixPanel(true);
    if (typeof refreshLibraryState === "function") refreshLibraryState();
  } catch (err) {
    showToast(err?.message || "Could not accept AI changes.", true);
  }
}

async function revertCompareAiFix() {
  if (!currentRun || !__cmpActiveReportId) return;
  try {
    const res = await Api.revertAiFix(currentRun.id, __cmpActiveReportId);
    showToast(res?.message || "Reverted staged report to .original.rdl.");
    await loadCompareAiFixPanel(true);
    if (typeof refreshLibraryState === "function") refreshLibraryState();
  } catch (err) {
    showToast(err?.message || "Could not revert report.", true);
  }
}

function syncCompareModalScenarioHighlight(plan = null, valRecOverride = null) {
  const aiChip = document.getElementById("cmp-mode-ai-fix");
  const valRec = valRecOverride || validationSummaryCache?.reports?.find(x => x.reportId === __cmpActiveReportId) || null;
  const approveBtn = document.getElementById("btn-cmp-approve");
  const designerBtn = document.getElementById("btn-cmp-open-designer");

  // Fall back to cached Step 2 status when Compare opens on a tab other than Fix & Layout (AI).
  const aiCache = window.__lastAiAutoFixData || null;
  const cachedEligible = aiCache?.eligible?.find?.(i => i.reportId === __cmpActiveReportId);
  const cachedQuery = aiCache?.queryPending?.some?.(q => q.reportId === __cmpActiveReportId);
  const cachedEscalation = aiCache?.escalated?.some?.(e => e.reportId === __cmpActiveReportId);
  const effectivePending = plan ? plan.status === "Ready" : (cachedEligible?.planStatus === "Ready" || !!cachedQuery);
  const effectiveQuery = plan ? !!plan.containsQueryChanges : !!cachedQuery;
  const effectiveEscalate = plan ? !!plan.escalationReady : !!cachedEscalation;

  if (aiChip) {
    aiChip.classList.remove("is-action-needed");
    if (effectivePending) {
      aiChip.textContent = effectiveQuery ? "Fix & Layout (AI) · Query Approval" : "Fix & Layout (AI) · Pending Accept";
      aiChip.classList.add("is-action-needed");
    } else if (effectiveEscalate) {
      aiChip.textContent = "Fix & Layout (AI) · Escalate";
      aiChip.classList.add("is-action-needed");
    } else {
      aiChip.textContent = "Fix & Layout (AI)";
    }
  }

  if (typeof setButtonTone !== "function") return;
  if (approveBtn) {
    approveBtn.disabled = false;
    approveBtn.innerText = "✓ Approve Report";
  }

  if (effectivePending || effectiveEscalate || valRec?.status === "Failed") {
    setButtonTone(approveBtn, "secondary", false);
    if (valRec?.status === "Failed" && !effectiveEscalate) {
      setButtonTone(designerBtn, "primary", true);
    } else {
      setButtonTone(designerBtn, "secondary", false);
    }
    return;
  }

  setButtonTone(designerBtn, "secondary", false);
  if (valRec?.status === "Approved") {
    if (approveBtn) {
      approveBtn.disabled = true;
      approveBtn.innerText = "✓ Approved";
    }
    setButtonTone(approveBtn, "secondary", false);
  } else if (valRec?.status === "Passed") {
    setButtonTone(approveBtn, "primary", true);
  } else {
    setButtonTone(approveBtn, "primary", false);
  }
}

async function handleAiFixEscalate(reportId, method, btn, ctx) {
  if (!currentRun || !reportId) return;
  const orig = btn ? btn.innerText : "";
  if (btn) { btn.disabled = true; btn.innerText = "Preparing…"; }
  try {
    const replyTo = document.getElementById(`esc-reply-${ctx}-${reportId}`)?.value?.trim() || null;
    const notes = document.getElementById(`esc-notes-${ctx}-${reportId}`)?.value?.trim() || null;
    const res = await Api.escalateAiFailure(currentRun.id, reportId, { method, replyTo, notes });
    if (res?.success) {
      showToast(res.message || (method === "download"
        ? `Downloaded sanitized escalation package (${res.fileName || ".zip"}).`
        : "Support escalation triggered."));
    } else {
      showToast(res?.message || "Escalation did not complete.", true);
    }
  } catch (err) {
    showToast("Escalation failed: " + (err?.message || "unknown error"), true);
  } finally {
    if (btn) { btn.disabled = false; btn.innerText = orig; }
  }
}

function toggleDesignerCopilot(forceOpen = null) {
  const drawer = document.getElementById("designer-ai-copilot-drawer");
  if (!drawer) return;
  const open = forceOpen === null ? drawer.style.display === "none" : !!forceOpen;
  drawer.style.display = open ? "flex" : "none";
  if (open && __designerActiveReport) {
    loadDesignerCopilotStatus();
  }
}

async function loadDesignerCopilotStatus() {
  const host = document.getElementById("copilot-result-body");
  if (!host || !currentRun || !__designerActiveReport) return;
  const reportId = __designerActiveReport.reportId;
  host.innerHTML = '<div style="padding:12px;color:var(--br-text-muted);">Loading Copilot status…</div>';
  try {
    const status = await Api.getAiFixStatus(currentRun.id, reportId);
    if (__designerActiveReport?.reportId !== reportId) return;
    if (!status.configured) {
      host.innerHTML = buildAiNotice("No AI provider configured.", status.reason || "Add a key in Settings -> AI.", true)
        + `<div style="margin-top:8px;"><button type="button" class="btn2 btn-sm" data-copilot-action="settings">Configure AI →</button></div>`;
      return;
    }
    const reqParams = status.plan?.missingParameters?.length ? status.plan.missingParameters : (status.requiredParameters || []);
    const paramsHtml = reqParams.length > 0
      ? `<div class="note" style="margin-bottom:8px;font-size:11.5px;">
          <strong>Report Parameters:</strong>
          ${reqParams.map(p => `<label class="f" style="margin:4px 0 0;font-size:11px;">${escapeHtml(p.prompt || p.name)}
            <input type="text" data-ai-fix-param="${escapeHtml(p.name)}" value="${escapeHtml(p.defaultValue || "")}" style="font-size:11.5px;padding:4px 6px;">
          </label>`).join("")}
        </div>`
      : "";
    host.innerHTML = paramsHtml + buildAiFixPlanHtml(status.plan, {
      actionAttr: "data-copilot-action",
      context: "copilot",
      smtpConfigured: status.smtpConfigured
    });
  } catch (err) {
    host.innerHTML = buildAiNotice("Copilot load failed.", err?.message || "Unknown error", true);
  }
}

async function runDesignerCopilotFix() {
  if (!currentRun || !__designerActiveReport) return;
  const host = document.getElementById("copilot-result-body");
  const btn = document.getElementById("btn-copilot-run");
  const prompt = document.getElementById("copilot-prompt")?.value?.trim() || null;
  const allowQueryEdits = !!document.getElementById("copilot-allow-query")?.checked;
  const parameters = collectAiFixParams("#copilot-result-body");
  if (btn) { btn.disabled = true; btn.innerText = "Verifying…"; }
  if (host) host.innerHTML = '<div style="padding:14px;text-align:center;color:var(--br-text-muted);"><span class="bm-spin"></span> Masking secrets, repairing &amp; verifying…</div>';
  try {
    const res = await Api.runAiFix(currentRun.id, __designerActiveReport.reportId, {
      userPrompt: prompt,
      allowQueryEdits,
      autoApplySafeFixes: false,
      includeVisuals: true,
      allowIterativeOnAccepted: true,
      parameters
    });
    if (res?.plan?.autoApplied) {
      await openInteractiveDesigner(__designerActiveReport.reportId, __designerActiveReport.reportPath, __designerActiveReport.mode);
      toggleDesignerCopilot(true);
    } else {
      await loadDesignerCopilotStatus();
    }
  } catch (err) {
    if (host) host.innerHTML = buildAiNotice("Copilot fix failed.", err?.message || "Unknown error", true);
  } finally {
    if (btn) { btn.disabled = false; btn.innerText = "Analyze & Verify"; }
  }
}

async function acceptDesignerCopilotFix() {
  if (!currentRun || !__designerActiveReport) return;
  const active = { ...__designerActiveReport };
  try {
    const res = await Api.acceptAiFix(currentRun.id, active.reportId);
    showToast(res?.message || "Applied fix & reloaded designer.");
    await openInteractiveDesigner(active.reportId, active.reportPath, active.mode);
    toggleDesignerCopilot(true);
  } catch (err) {
    showToast(err?.message || "Could not accept fix.", true);
  }
}

async function revertDesignerCopilotFix() {
  if (!currentRun || !__designerActiveReport) return;
  const active = { ...__designerActiveReport };
  try {
    const res = await Api.revertAiFix(currentRun.id, active.reportId);
    showToast(res?.message || "Reverted to .original.rdl & reloaded designer.");
    await openInteractiveDesigner(active.reportId, active.reportPath, active.mode);
    toggleDesignerCopilot(true);
  } catch (err) {
    showToast(err?.message || "Could not revert fix.", true);
  }
}

// A number the review did not measure is shown as "—", never as 0: a verdict recorded before the
// breakdown existed has no layout or content score, and a zero would read as "nothing matched".
function aiPercentOrNull(value) {
  if (value === null || value === undefined || value === "") return null;
  const n = Number(value);
  return Number.isFinite(n) ? Math.max(0, Math.min(100, n)) : null;
}

function aiMeterHtml(label, value, caption) {
  const pct = aiPercentOrNull(value);
  const tone = pct === null ? "var(--br-border)"
    : pct >= 90 ? "var(--br-success)"
    : pct >= 70 ? "var(--br-warning)"
    : "var(--br-danger)";
  const shown = pct === null ? "—" : (Math.round(pct * 10) / 10) + "%";
  return '<div style="flex:1 1 140px;min-width:140px;border:1px solid var(--br-border);border-radius:10px;padding:10px 12px;">'
    + '<div style="font-size:11.5px;color:var(--br-text-muted);text-transform:uppercase;letter-spacing:.04em;">' + escapeHtml(label) + "</div>"
    + '<div style="font-size:20px;font-weight:600;margin:2px 0 6px;">' + escapeHtml(shown) + "</div>"
    + '<div style="height:6px;border-radius:3px;background:var(--br-surface-alt);overflow:hidden;">'
    + '<div style="height:100%;width:' + (pct === null ? 0 : pct) + "%;background:" + tone + ';"></div></div>'
    + '<div style="font-size:11px;color:var(--br-text-muted);margin-top:5px;">' + escapeHtml(caption) + "</div>"
    + "</div>";
}

// How similar the two renders are, four ways: the model's overall, layout and content judgements,
// and the deterministic ink match measured here. Shown side by side so a reader sees that a low
// ink score with a high content score is a layout shift, not lost data.
function buildAiSimilarityHtml(d) {
  const ink = aiPercentOrNull(d.deterministicScore);
  const inkCaption = ink === null
    ? "Not measured for this report"
    : "Measured, not judged" + (d.deterministicDrift ? " · " + d.deterministicDrift + " px drift absorbed" : "");

  return '<h4 style="margin:4px 0 8px;font-size:13px;">How similar are the two renders?</h4>'
    + '<div style="display:flex;gap:10px;flex-wrap:wrap;margin-bottom:14px;">'
    + aiMeterHtml("Overall", d.similarityScore, "The model's verdict score")
    + aiMeterHtml("Content", d.contentSimilarity, "Text, numbers & elements that read the same")
    + aiMeterHtml("Layout", d.layoutSimilarity, "Arrangement only, ignoring the text")
    + aiMeterHtml("Ink match", d.deterministicScore, inkCaption)
    + "</div>";
}

// Is any data missing? The inventory answers with a count, then names each missing item exactly as
// the source shows it, so the operator can find it in the report rather than take a score on trust.
function buildAiDataCompletenessHtml(d) {
  const missing = Array.isArray(d.missingData) ? d.missingData : null;
  const total = Number.isFinite(Number(d.sourceDataPoints)) && d.sourceDataPoints !== null ? Number(d.sourceDataPoints) : null;
  const matched = Number.isFinite(Number(d.matchedDataPoints)) && d.matchedDataPoints !== null ? Number(d.matchedDataPoints) : null;

  let html = '<h4 style="margin:4px 0 8px;font-size:13px;">Is any data missing?</h4>';

  if (d.dataComplete === null || d.dataComplete === undefined) {
    return html + '<p class="note" style="margin:0 0 14px;font-size:12.5px;">'
      + "This review was recorded before the data inventory existed. Re-run it to count the source's data items and list anything missing.</p>";
  }

  const counts = (total !== null && matched !== null)
    ? matched + " of " + total + " data items in the source read identically in Bold Reports"
    : "";

  if (d.dataComplete && (!missing || missing.length === 0)) {
    return html + '<div class="note" style="margin:0 0 14px;">'
      + '<span class="pill ok">All visible data present</span>'
      + (counts ? '<span style="margin-left:8px;font-size:12.5px;">' + escapeHtml(counts) + ".</span>" : "")
      + "</div>";
  }

  const missingCount = missing ? missing.length : 0;
  html += '<div class="note note-warn" style="margin:0 0 8px;">'
    + '<span class="pill fail">' + escapeHtml(missingCount > 0 ? missingCount + " item" + (missingCount === 1 ? "" : "s") + " missing" : "Data incomplete") + "</span>"
    + (counts ? '<span style="margin-left:8px;font-size:12.5px;">' + escapeHtml(counts) + ".</span>" : "")
    + (missingCount === 0 ? '<div style="margin-top:4px;font-size:12.5px;">The model counted fewer matches than items but could not name what is absent. Check the side-by-side view.</div>' : "")
    + "</div>";

  if (missingCount > 0) {
    html += '<div class="table-scroll" style="border:1px solid var(--br-border);border-radius:10px;max-height:220px;margin-bottom:14px;">'
      + "<table><thead><tr><th>Kind</th><th>Where</th><th>What is missing</th><th>Source shows</th></tr></thead><tbody>";
    for (const item of missing) {
      html += "<tr><td>" + escapeHtml(item.kind || "other") + "</td>"
        + "<td>" + escapeHtml(item.region || "unknown") + "</td>"
        + "<td>" + escapeHtml(item.description || "") + "</td>"
        + '<td class="mono" style="font-size:11.5px;">' + escapeHtml(item.sourceText || "—") + "</td></tr>";
    }
    html += "</tbody></table></div>";
  }

  return html;
}

// The built-in instruction, so the numbers above can be read knowing how they were produced.
function buildAiInstructionHtml(d) {
  const steps = Array.isArray(d.instructions) ? d.instructions : [];
  if (steps.length === 0) return "";

  const dataDiffHint = (typeof isConvertedRun === "function" && isConvertedRun())
    ? ""
    : '<p style="margin:8px 0 0;font-size:12px;">For an exact row-by-row check of the data, use the <strong>Data Diff</strong> tab: it exports both reports to CSV and compares every record.</p>';

  return '<details style="margin:14px 0 0;border:1px solid var(--br-border);border-radius:10px;padding:8px 12px;">'
    + '<summary style="cursor:pointer;font-size:12.5px;font-weight:600;">How the AI compares the two renders (built-in instruction)</summary>'
    + '<ol style="margin:8px 0 0;padding-left:20px;font-size:12.5px;line-height:1.5;">'
    + steps.map(s => "<li>" + escapeHtml(s) + "</li>").join("")
    + "</ol>"
    + dataDiffHint
    + "</details>";
}

/// Answers the question the pixel diff cannot: is this visual delta layout, or real data?
async function loadDataDiff(force = false) {
  const host = document.getElementById("cmp-data-body");
  if (!host || !currentRun || !__cmpActiveReportId) return;
  if (host.dataset.loadedFor === __cmpActiveReportId && !force) return;

  host.innerHTML = `<div style="padding:24px;text-align:center;color:var(--br-text-muted);font-size:13px;">
      Exporting both renders to CSV and comparing records…
    </div>`;

  let data;
  try {
    data = await Api.getReportDataDiff(currentRun.id, __cmpActiveReportId);
  } catch (err) {
    host.innerHTML = `<div class="note note-warn" style="margin:0;">
        <strong>Could not compare the data.</strong>
        <div style="margin-top:4px;font-size:12.5px;">${escapeHtml(err?.message || "Unknown error")}</div>
      </div>`;
    return;
  }

  if (!data || data.available === false) {
    host.innerHTML = `<div class="note note-warn" style="margin:0;">
        <strong>Data comparison unavailable.</strong>
        <div style="margin-top:4px;font-size:12.5px;">${escapeHtml(data?.reason || "No detail returned.")}</div>
      </div>`;
    return;
  }

  host.dataset.loadedFor = __cmpActiveReportId;
  host.innerHTML = buildDataDiffHtml(data);
}

function buildDataDiffHtml(d) {
  const layoutOnly = d.isLayoutOnlyDifference === true;
  const verdictClass = layoutOnly ? "note" : "note note-warn";
  const verdictIcon = {
    Identical: "✓",
    ReorderedOnly: "⇅",
    ValuesDiffer: "≠",
    RecordsDiffer: "⚠",
    SchemaDiffers: "⚠",
    NoData: "—"
  }[d.verdict] || "•";

  const verdictLabel = {
    Identical: "Data identical — the visual difference is layout only",
    ReorderedOnly: "Same records, different order — no data was lost",
    ValuesDiffer: "Same records, but values changed",
    RecordsDiffer: "Different records returned",
    SchemaDiffers: "Different columns returned",
    NoData: "No data to compare"
  }[d.verdict] || d.verdict;

  let html = `
    <div class="${verdictClass}" style="margin:0 0 12px;">
      <strong>${verdictIcon} ${escapeHtml(verdictLabel)}</strong>
      <div style="margin-top:4px;font-size:12.5px;">${escapeHtml(d.summary || "")}</div>
      <div style="margin-top:6px;font-size:12px;color:var(--br-text-secondary);">
        SSRS: <strong>${d.sourceRowCount}</strong> rows · Staged: <strong>${d.targetRowCount}</strong> rows
        ${d.truncated ? " · <em>sample truncated</em>" : ""}
      </div>
    </div>`;

  if (Array.isArray(d.cellDifferences) && d.cellDifferences.length > 0) {
    html += `
      <h4 style="margin:14px 0 6px;font-size:13px;">Changed values (${d.cellDifferences.length})</h4>
      <div class="table-scroll" style="border:1px solid var(--br-border);border-radius:10px;max-height:240px;">
        <table><thead><tr><th>Row</th><th>Column</th><th>SSRS</th><th>Staged</th></tr></thead><tbody>
        ${d.cellDifferences.map(c => `
          <tr>
            <td class="mono">${escapeHtml(c.rowNumber)}</td>
            <td><strong>${escapeHtml(c.column)}</strong></td>
            <td class="mono" style="color:var(--br-text-secondary);">${escapeHtml(c.sourceValue)}</td>
            <td class="mono" style="color:var(--br-danger-text);">${escapeHtml(c.targetValue)}</td>
          </tr>`).join("")}
        </tbody></table>
      </div>`;
  }

  html += buildDataDiffRowTable("Records only in SSRS (missing from the staged render)", d.onlyInSource, d.sourceColumns, "var(--br-danger-text)");
  html += buildDataDiffRowTable("Records only in the staged render (extra)", d.onlyInTarget, d.targetColumns, "var(--br-warning-text)");

  return html;
}

function buildDataDiffRowTable(title, rows, columns, accent) {
  if (!Array.isArray(rows) || rows.length === 0) return "";
  const cols = Array.isArray(columns) ? columns : [];
  return `
    <h4 style="margin:14px 0 6px;font-size:13px;color:${accent};">${escapeHtml(title)} (${rows.length})</h4>
    <div class="table-scroll" style="border:1px solid var(--br-border);border-radius:10px;max-height:220px;">
      <table>
        <thead><tr><th>Row</th>${cols.map(c => `<th>${escapeHtml(c)}</th>`).join("")}</tr></thead>
        <tbody>
          ${rows.map(r => `<tr><td class="mono">${escapeHtml(r.rowNumber)}</td>${(r.values || []).map(v => `<td class="mono">${escapeHtml(v)}</td>`).join("")}</tr>`).join("")}
        </tbody>
      </table>
    </div>`;
}

function onCompareSliderInput(val) {
  const pct = Math.max(0, Math.min(100, Number(val) || 0));
  const topEl = document.getElementById("cmp-swipe-top");
  const divEl = document.getElementById("cmp-swipe-divider");
  if (topEl) topEl.style.clipPath = `inset(0 ${100 - pct}% 0 0)`;
  if (divEl) divEl.style.left = `${pct}%`;
}

function retryCaptureSourceSnapshot() {
  if (!__cmpActiveReportId) return;
  openVisualCompareModal(__cmpActiveReportId, true);
}

function loadCompareReferenceFile(event) {
  const file = event.target?.files?.[0];
  if (!file) return;
  const reader = new FileReader();
  reader.onload = () => {
    __cmpBeforeSrc = String(reader.result || "");
    loadCompareImages(__cmpBeforeSrc, __cmpAfterSrc, true);
  };
  reader.readAsDataURL(file);
}

function loadCompareImages(beforeSrc, afterSrc, isCustomRef = false) {
  const afterImg = document.getElementById("cmp-after-img");
  const beforeImg = document.getElementById("cmp-before-img");
  const sideAfter = document.getElementById("cmp-side-after");
  const sideBefore = document.getElementById("cmp-side-before");
  const noticeEl = document.getElementById("cmp-source-notice");
  const pillEl = document.getElementById("cmp-similarity-pill");

  if (!afterImg || !beforeImg) return;
  if (pillEl) {
    pillEl.className = "pill";
    pillEl.innerText = "Loading snapshots...";
  }
  if (noticeEl) noticeEl.style.display = "none";

  let beforeOk = false;
  let afterOk = false;

  const tryDiff = () => {
    if (beforeOk && afterOk) {
      recomputeVisualPixelDiff();
    }
  };

  afterImg.onload = () => {
    afterOk = true;
    if (sideAfter) sideAfter.src = afterImg.src;
    tryDiff();
  };
  afterImg.onerror = () => {
    if (pillEl) {
      pillEl.className = "pill fail";
      pillEl.innerText = "Migrated snapshot unavailable";
    }
  };

  beforeImg.onload = () => {
    beforeOk = true;
    beforeImg.style.opacity = "1";
    if (sideBefore) sideBefore.src = beforeImg.src;
    if (noticeEl) {
      noticeEl.style.display = "none";
      delete noticeEl.dataset.snapshotMissing;
    }
    tryDiff();
  };
  beforeImg.onerror = () => {
    beforeOk = false;
    beforeImg.removeAttribute("src");
    beforeImg.style.opacity = "0";
    if (sideBefore) sideBefore.removeAttribute("src");
    if (pillEl) {
      pillEl.className = "pill warn";
      pillEl.innerText = isCustomRef ? "Invalid reference image" : "No SSRS source snapshot";
    }
    if (noticeEl) {
      // The image fails asynchronously, often after the operator has moved to a tab that has
      // nothing to do with it. Remember it, and show it only where the snapshot matters.
      noticeEl.dataset.snapshotMissing = "1";
      noticeEl.innerHTML = "SSRS live PNG snapshot is not available for this report (SSRS offline, parameterized, or local-folder mode). Upload a <strong>Reference PNG</strong> above to run the swipe slider and pixel-diff overlay.";
      noticeEl.style.display = COMPARE_IMAGE_MODES.includes(activeCompareMode()) ? "block" : "none";
    }
  };

  afterImg.src = afterSrc;
  if (!beforeSrc) {
    beforeImg.removeAttribute("src");
    beforeImg.style.opacity = "0";
    if (sideBefore) sideBefore.removeAttribute("src");
    if (pillEl) {
      pillEl.className = "pill ok";
      pillEl.innerText = "Preview ready";
    }
    if (noticeEl) {
      noticeEl.dataset.snapshotMissing = "1";
      noticeEl.innerHTML = "This source type does not produce an automatic server render. Upload a <strong>Reference PNG</strong> above to run the swipe slider and pixel-diff overlay against the Bold Reports preview.";
      noticeEl.style.display = COMPARE_IMAGE_MODES.includes(activeCompareMode()) ? "block" : "none";
    }
    return;
  }
  beforeImg.src = beforeSrc;
}

function recomputeVisualPixelDiff() {
  const beforeImg = document.getElementById("cmp-before-img");
  const afterImg = document.getElementById("cmp-after-img");
  const canvas = document.getElementById("cmp-diff-canvas");
  const pillEl = document.getElementById("cmp-similarity-pill");
  const statsEl = document.getElementById("cmp-diff-stats");
  if (!beforeImg || !afterImg || !canvas || !beforeImg.naturalWidth || !afterImg.naturalWidth) return;

  const w = Math.min(1280, Math.max(beforeImg.naturalWidth, afterImg.naturalWidth));
  const h = Math.round(afterImg.naturalHeight * (w / afterImg.naturalWidth));
  canvas.width = w;
  canvas.height = h;

  const offA = document.createElement("canvas");
  offA.width = w;
  offA.height = h;
  const ctxA = offA.getContext("2d");

  const offB = document.createElement("canvas");
  offB.width = w;
  offB.height = h;
  const ctxB = offB.getContext("2d");

  ctxA.fillStyle = "#ffffff";
  ctxA.fillRect(0, 0, w, h);
  ctxA.drawImage(beforeImg, 0, 0, w, Math.round(beforeImg.naturalHeight * (w / beforeImg.naturalWidth)));

  ctxB.fillStyle = "#ffffff";
  ctxB.fillRect(0, 0, w, h);
  ctxB.drawImage(afterImg, 0, 0, w, h);

  const dataA = ctxA.getImageData(0, 0, w, h).data;
  const dataB = ctxB.getImageData(0, 0, w, h).data;
  const outCtx = canvas.getContext("2d");
  const outImg = outCtx.createImageData(w, h);
  const out = outImg.data;

  const tol = Math.max(0, Math.min(50, parseInt(document.getElementById("cmp-tolerance")?.value || "8", 10) || 8));
  const totalPixels = w * h;
  let diffPixels = 0;

  for (let i = 0; i < dataA.length; i += 4) {
    const dr = Math.abs(dataA[i] - dataB[i]);
    const dg = Math.abs(dataA[i + 1] - dataB[i + 1]);
    const db = Math.abs(dataA[i + 2] - dataB[i + 2]);
    if (dr > tol || dg > tol || db > tol) {
      diffPixels++;
      out[i] = 255;
      out[i + 1] = 40;
      out[i + 2] = 110;
      out[i + 3] = 235;
    } else {
      const gray = Math.round(dataB[i] * 0.299 + dataB[i + 1] * 0.587 + dataB[i + 2] * 0.114);
      const faded = Math.min(255, Math.round(gray * 0.45 + 140));
      out[i] = faded;
      out[i + 1] = faded;
      out[i + 2] = faded;
      out[i + 3] = 255;
    }
  }

  outCtx.putImageData(outImg, 0, 0);
  const similarity = (((totalPixels - diffPixels) / totalPixels) * 100).toFixed(2);
  const simNum = parseFloat(similarity);

  if (pillEl) {
    // Named "raw" deliberately: this number compares the two images where they sit, with no
    // alignment, so a few pixels of offset read as a large difference. The honest, aligned score
    // is the deterministic ink match shown on the AI Review tab.
    pillEl.className = simNum >= 95 ? "pill ok" : simNum >= 85 ? "pill warn" : "pill fail";
    pillEl.innerText = `${similarity}% raw pixel match (${diffPixels.toLocaleString()} diff px)`;
  }
  if (statsEl) {
    statsEl.innerText = `${similarity}% raw pixel match • ${diffPixels.toLocaleString()} of ${totalPixels.toLocaleString()} pixels differ (tolerance: ±${tol}) • not aligned`;
  }
}

// -----------------------------------------------------------------------------
// Crystal Reports Visual Compare, Design Checks, Fidelity Ledger & Evidence
// -----------------------------------------------------------------------------

function resolveCrystalArtifactUrl(runId, reportId, artifact) {
  if (!artifact) return "";
  const direct = sanitizeAppUrl(artifact.url || artifact.downloadUrl || "");
  if (direct) return direct;
  if (artifact.id) {
    return `/api/migration/runs/${runId}/reports/${reportId}/crystal-artifacts/${encodeURIComponent(artifact.id)}`;
  }
  if (artifact.relativePath) {
    return `/api/migration/runs/${runId}/reports/${reportId}/crystal-artifacts/file?path=${encodeURIComponent(artifact.relativePath)}`;
  }
  return "";
}

let __cmpArtifactPayloadsByReport = {};

function resetCrystalCompareCaches() {
  __cmpActiveReportId = null;
  __cmpVisualPairs = [];
  __cmpActivePairId = "";
  __cmpArtifactsByReport = {};
  __cmpArtifactPayloadsByReport = {};
  __cmpFidelityByReport = {};
  __cmpFidelityFilter = "all";
  __cmpFidelitySearch = "";
  __cmpPreviewPageIdx = 0;
  ["cmp-ai-body", "cmp-ai-fix-body", "cmp-crystal-ai-body", "cmp-data-body", "cmp-crystal-design-body", "cmp-crystal-preview-body", "cmp-evidence-body"].forEach(id => {
    const el = document.getElementById(id);
    if (el) delete el.dataset.loadedFor;
  });
}

async function ensureCrystalArtifactsLoaded(reportId, force = false) {
  if (!currentRun || !reportId) return [];
  if (__cmpArtifactsByReport[reportId] && !force) return __cmpArtifactsByReport[reportId];
  const res = await Api.getCrystalArtifacts(currentRun.id, reportId);
  const list = Array.isArray(res) ? res : (res?.artifacts || res?.items || []);
  __cmpArtifactsByReport[reportId] = list;
  __cmpArtifactPayloadsByReport[reportId] = Array.isArray(res) ? { artifacts: list } : (res || { artifacts: list });
  return list;
}

function findCrystalArtifact(artifacts, kind, fallbackName = null) {
  const kLow = kind.toLowerCase();
  let hit = artifacts.find(a => String(a.kind || "").toLowerCase() === kLow);
  if (!hit && fallbackName) {
    const fLow = fallbackName.toLowerCase();
    hit = artifacts.find(a => String(a.relativePath || "").toLowerCase().endsWith(fLow));
  }
  return hit || null;
}

function filterCrystalArtifacts(artifacts, kind) {
  const kLow = kind.toLowerCase();
  return artifacts
    .filter(a => String(a.kind || "").toLowerCase() === kLow)
    .sort((a, b) => String(a.relativePath || "").localeCompare(String(b.relativePath || ""), undefined, { numeric: true }));
}

function parseCsvText(text) {
  const rows = [];
  let row = [];
  let cell = "";
  let inQuotes = false;
  const s = String(text || "");

  for (let i = 0; i < s.length; i++) {
    const ch = s[i];
    const next = s[i + 1];
    if (inQuotes) {
      if (ch === '"' && next === '"') {
        cell += '"';
        i++;
      } else if (ch === '"') {
        inQuotes = false;
      } else {
        cell += ch;
      }
    } else if (ch === '"') {
      inQuotes = true;
    } else if (ch === ",") {
      row.push(cell);
      cell = "";
    } else if (ch === "\r" && next === "\n") {
      row.push(cell);
      rows.push(row);
      row = [];
      cell = "";
      i++;
    } else if (ch === "\n" || ch === "\r") {
      row.push(cell);
      rows.push(row);
      row = [];
      cell = "";
    } else {
      cell += ch;
    }
  }
  if (cell.length > 0 || row.length > 0) {
    row.push(cell);
    rows.push(row);
  }
  return rows.filter(r => r.some(c => c.trim() !== ""));
}

async function fetchArtifactText(artifact) {
  if (!artifact) return null;
  if (typeof artifact.content === "string") return artifact.content;
  const url = resolveCrystalArtifactUrl(currentRun.id, __cmpActiveReportId, artifact);
  if (!url) return null;
  const res = await Api.request(url);
  if (!res.ok) return null;
  return await res.text();
}

function renderArtifactImageStage(label, artifact, emptyText) {
  if (!artifact) {
    return `
      <div class="cmp-stage" style="padding:14px;text-align:center;min-height:180px;display:flex;flex-direction:column;justify-content:center;">
        <span class="cmp-label-badge">${escapeHtml(label)}</span>
        <div style="font-size:12.5px;color:var(--br-text-muted);margin-top:8px;">${escapeHtml(emptyText)}</div>
      </div>`;
  }
  const url = resolveCrystalArtifactUrl(currentRun.id, __cmpActiveReportId, artifact);
  return `
    <div class="cmp-stage" style="padding:8px;">
      <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:6px;gap:6px;">
        <span class="cmp-label-badge" style="margin-bottom:0;">${escapeHtml(label)}</span>
        <button type="button" class="btn-ghost btn-sm" style="height:24px;padding:0 8px;font-size:11px;" data-cmp-zoom-url="${escapeHtml(url)}" data-cmp-zoom-title="${escapeHtml(label)}">Expand</button>
      </div>
      <img src="${escapeHtml(url)}" alt="${escapeHtml(label)}" data-cmp-zoom-url="${escapeHtml(url)}" data-cmp-zoom-title="${escapeHtml(label)}" style="width:100%;height:auto;display:block;border-radius:4px;cursor:pointer;">
    </div>`;
}

function renderStructuredLedgerTable({ headers, rows, downloadUrl, downloadLabel, titleHtml, highlightStatusCol = false, maxRows = 200, tableId = "" }) {
  if (!headers || headers.length === 0 || !rows || rows.length === 0) return "";
  const statusIdx = highlightStatusCol ? headers.findIndex(h => /status|result|match|pass/i.test(h)) : -1;
  const shown = rows.slice(0, maxRows);
  return `
    <div style="margin-top:14px;">
      <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:6px;gap:8px;flex-wrap:wrap;">
        <strong style="font-size:13px;">${titleHtml} (${rows.length} rows)</strong>
        ${downloadUrl ? `<a class="btn-ghost btn-sm" href="${escapeHtml(downloadUrl)}" target="_blank" rel="noopener noreferrer">⬇ ${escapeHtml(downloadLabel || "Download CSV")}</a>` : ""}
      </div>
      <div class="table-scroll" style="max-height:240px;border:1px solid var(--br-border);border-radius:10px;">
        <table ${tableId ? `id="${escapeHtml(tableId)}"` : ""}>
          <thead><tr>${headers.map(h => `<th>${escapeHtml(h)}</th>`).join("")}</tr></thead>
          <tbody>
            ${shown.map(r => `<tr>${headers.map((_, ci) => {
              const val = r[ci] ?? "";
              if (ci === statusIdx) {
                const low = String(val).toLowerCase();
                const cls = (low.includes("pass") || low.includes("ok") || low.includes("match") || low === "true")
                  ? "pill ok"
                  : (low.includes("warn") || low.includes("approx"))
                    ? "pill warn"
                    : (low.includes("fail") || low.includes("miss") || low === "false")
                      ? "pill fail"
                      : "pill";
                return `<td><span class="${cls}" style="font-size:11px;">${escapeHtml(val)}</span></td>`;
              }
              return `<td class="mono" style="font-size:11.5px;">${escapeHtml(val)}</td>`;
            }).join("")}</tr>`).join("")}
          </tbody>
        </table>
      </div>
      ${rows.length > maxRows ? `<div style="font-size:11.5px;color:var(--br-text-muted);margin-top:4px;">Showing first ${maxRows} of ${rows.length} rows — download CSV for complete ledger.</div>` : ""}
    </div>`;
}

async function resolveTableDataFromPayloadOrArtifact(dictRows, artifact) {
  if (Array.isArray(dictRows) && dictRows.length > 0) {
    const headers = Object.keys(dictRows[0]);
    const rows = dictRows.map(obj => headers.map(h => obj[h] ?? ""));
    return { headers, rows };
  }
  if (artifact) {
    const csvText = await fetchArtifactText(artifact).catch(() => null);
    if (csvText) {
      const parsed = parseCsvText(csvText);
      if (parsed.length > 1) {
        return { headers: parsed[0], rows: parsed.slice(1) };
      }
    }
  }
  return null;
}

async function loadCrystalDesignComparison(force = false) {
  const host = document.getElementById("cmp-crystal-design-body");
  if (!host || !currentRun || !__cmpActiveReportId) return;
  if (host.dataset.loadedFor === __cmpActiveReportId && !force) return;

  host.innerHTML = `<div style="padding:24px;text-align:center;color:var(--br-text-muted);font-size:13px;"><span class="bm-spin"></span> Loading Crystal vs Bold design comparison...</div>`;
  try {
    const artifacts = await ensureCrystalArtifactsLoaded(__cmpActiveReportId, force);
    const payload = __cmpArtifactPayloadsByReport[__cmpActiveReportId] || {};
    const crystalDesign = findCrystalArtifact(artifacts, "CrystalDesignPng", "1-crystal-design.png");
    const boldDesigner = findCrystalArtifact(artifacts, "BoldDesignerPng", "7-bold-designer.png");
    const rdlDesign = findCrystalArtifact(artifacts, "RdlDesignPng", "7-rdl-design.png");
    const designDiff = findCrystalArtifact(artifacts, "DesignDiffPng", "8-design-diff.png");
    const designChecks = findCrystalArtifact(artifacts, "DesignChecksCsv", "8-design-checks.csv");

    const tableData = await resolveTableDataFromPayloadOrArtifact(payload.designChecks, designChecks);
    const checksHtml = tableData
      ? renderStructuredLedgerTable({
          headers: tableData.headers,
          rows: tableData.rows,
          downloadUrl: designChecks ? resolveCrystalArtifactUrl(currentRun.id, __cmpActiveReportId, designChecks) : "",
          downloadLabel: "Download CSV",
          titleHtml: "Design Attribute Checks (<code>8-design-checks.csv</code>)",
          highlightStatusCol: true,
          tableId: "cmp-design-checks-table"
        })
      : `<div style="font-size:12.5px;color:var(--br-text-muted);margin-top:10px;">No <code>8-design-checks.csv</code> attribute check ledger was recorded for this report.</div>`;

    host.dataset.loadedFor = __cmpActiveReportId;
    host.innerHTML = `
      <div style="margin-bottom:8px;">
        <strong style="font-size:13px;color:var(--br-text);">Visual Design Surface Comparison (Crystal Layout vs Bold Reports Web Designer)</strong>
      </div>
      <div class="cmp-side-grid">
        ${renderArtifactImageStage("Crystal Design (Source .RPT)", crystalDesign, "Crystal design snapshot not captured.")}
        ${renderArtifactImageStage("Bold Reports Web Designer (Converted RDL)", boldDesigner, "Bold Reports Designer snapshot (7-bold-designer.png) was not captured. Ensure Designer Snapshot Mode is set to Auto or Host in Crystal Setup.")}
      </div>
      <div style="margin-top:18px;padding-top:14px;border-top:1px solid var(--br-border);">
        <div style="margin-bottom:8px;">
          <strong style="font-size:13px;color:var(--br-text);">Structural Coordinate Parity Diagrams (<code>DesignRenderer</code> XML Check)</strong>
          <div style="font-size:12px;color:var(--br-text-muted);margin-top:2px;">Both diagrams are rendered by the same 96-dpi layout checker from extracted <code>.report.xml</code> vs converted <code>.rdl</code> XML — identical drawings confirm ~100% element coordinate, border, and font fidelity.</div>
        </div>
        <div class="cmp-side-grid">
          ${renderArtifactImageStage("Crystal Structure Diagram (1-crystal-design.png)", crystalDesign, "Crystal diagram not captured.")}
          ${renderArtifactImageStage("RDL Structure Diagram (7-rdl-design.png)", rdlDesign, "RDL structure diagram not captured.")}
        </div>
        ${designDiff ? `<div style="margin-top:12px;">${renderArtifactImageStage("Structural Diff Overlay (8-design-diff.png)", designDiff, "")}</div>` : ""}
      </div>
      ${checksHtml}`;
  } catch (err) {
    host.innerHTML = `<div class="note note-warn"><strong>Could not load design comparison.</strong><div style="margin-top:4px;font-size:12.5px;">${escapeHtml(err.message)}</div></div>`;
  }
}

async function loadCrystalPreviewComparison(force = false) {
  const host = document.getElementById("cmp-crystal-preview-body");
  if (!host || !currentRun || !__cmpActiveReportId) return;
  if (host.dataset.loadedFor === __cmpActiveReportId && !force) {
    renderCrystalPreviewComparison();
    return;
  }

  host.innerHTML = `<div style="padding:24px;text-align:center;color:var(--br-text-muted);font-size:13px;"><span class="bm-spin"></span> Loading Crystal vs Bold preview snapshots...</div>`;
  try {
    await ensureCrystalArtifactsLoaded(__cmpActiveReportId, force);
    host.dataset.loadedFor = __cmpActiveReportId;
    renderCrystalPreviewComparison();
  } catch (err) {
    host.innerHTML = `<div class="note note-warn"><strong>Could not load preview comparison.</strong><div style="margin-top:4px;font-size:12.5px;">${escapeHtml(err.message)}</div></div>`;
  }
}

function renderCrystalPreviewComparison() {
  const host = document.getElementById("cmp-crystal-preview-body");
  if (!host || !currentRun || !__cmpActiveReportId) return;
  const artifacts = __cmpArtifactsByReport[__cmpActiveReportId] || [];

  const crystalPages = filterCrystalArtifacts(artifacts, "CrystalPreviewPng");
  const boldPages = filterCrystalArtifacts(artifacts, "BoldPreviewPng");
  const diffPages = filterCrystalArtifacts(artifacts, "PreviewDiffPng");
  const crystalPdf = findCrystalArtifact(artifacts, "CrystalPreviewPdf", "2-crystal-preview.pdf");
  const boldPdf = findCrystalArtifact(artifacts, "BoldPreviewPdf", "7-bold-preview.pdf");

  const pageCount = Math.max(crystalPages.length, boldPages.length, diffPages.length);
  if (pageCount === 0) {
    host.innerHTML = `
      <div class="note" style="margin:0;">
        <strong>No Crystal vs Bold preview page PNGs available.</strong>
        <div style="margin-top:4px;font-size:12.5px;">
          Live preview renders require database logons or a CSV sample data folder during conversion. Check <strong>Crystal Design vs RDL</strong>, <strong>Fidelity Ledger</strong>, or launch the <strong>Interactive Viewer</strong>.
        </div>
      </div>`;
    return;
  }

  if (__cmpPreviewPageIdx >= pageCount) __cmpPreviewPageIdx = 0;

  const pagerHtml = pageCount > 1
    ? `<div style="display:flex;align-items:center;gap:6px;flex-wrap:wrap;margin-bottom:10px;">
        <span style="font-size:12px;font-weight:600;color:var(--br-text-secondary);">Page:</span>
        <div class="chips" style="padding:2px;">
          ${Array.from({ length: pageCount }, (_, i) => `<button type="button" class="chip ${i === __cmpPreviewPageIdx ? "active" : ""}" data-cmp-preview-page="${i}">Page ${i + 1}</button>`).join("")}
        </div>
      </div>`
    : "";

  const pdfLinks = (crystalPdf || boldPdf)
    ? `<div style="display:flex;gap:8px;flex-wrap:wrap;margin-top:10px;">
        ${crystalPdf ? `<a class="btn2 btn-sm" href="${escapeHtml(resolveCrystalArtifactUrl(currentRun.id, __cmpActiveReportId, crystalPdf))}" target="_blank" rel="noopener noreferrer">📄 Crystal Preview PDF</a>` : ""}
        ${boldPdf ? `<a class="btn2 btn-sm" href="${escapeHtml(resolveCrystalArtifactUrl(currentRun.id, __cmpActiveReportId, boldPdf))}" target="_blank" rel="noopener noreferrer">📄 Bold Preview PDF</a>` : ""}
      </div>`
    : "";

  const cArt = crystalPages[__cmpPreviewPageIdx] || null;
  const bArt = boldPages[__cmpPreviewPageIdx] || null;
  const dArt = diffPages[__cmpPreviewPageIdx] || null;

  host.innerHTML = `
    ${pagerHtml}
    <div class="cmp-side-grid">
      ${renderArtifactImageStage(`Crystal Preview (Page ${__cmpPreviewPageIdx + 1})`, cArt, "Crystal preview PNG not available for this page.")}
      ${renderArtifactImageStage(`Bold Reports Preview (Page ${__cmpPreviewPageIdx + 1})`, bArt, "Bold Reports preview PNG not available for this page.")}
    </div>
    ${dArt ? `<div style="margin-top:12px;">${renderArtifactImageStage(`Preview Diff Overlay (Page ${__cmpPreviewPageIdx + 1})`, dArt, "")}</div>` : ""}
    ${pdfLinks}`;
}

async function loadReportFidelityLedger(force = false) {
  const host = document.getElementById("cmp-fidelity-body");
  if (!host || !currentRun || !__cmpActiveReportId) return;
  if (__cmpFidelityByReport[__cmpActiveReportId] && !force) {
    renderReportFidelityLedger();
    return;
  }

  host.innerHTML = `<div style="padding:24px;text-align:center;color:var(--br-text-muted);font-size:13px;"><span class="bm-spin"></span> Loading report fidelity findings...</div>`;
  try {
    const res = await Api.getReportFidelity(currentRun.id, __cmpActiveReportId);
    const findings = Array.isArray(res) ? res : (res?.findings || res?.items || []);
    __cmpFidelityByReport[__cmpActiveReportId] = findings;
    renderReportFidelityLedger();
  } catch (err) {
    host.innerHTML = `<div class="note note-warn"><strong>Failed to load fidelity findings.</strong><div style="margin-top:4px;font-size:12.5px;">${escapeHtml(err.message)}</div></div>`;
  }
}

function renderReportFidelityLedger() {
  const host = document.getElementById("cmp-fidelity-body");
  if (!host || !__cmpActiveReportId) return;
  const findings = __cmpFidelityByReport[__cmpActiveReportId] || [];

  const counts = { Mapped: 0, Approximated: 0, NoEquivalent: 0, Unmapped: 0, NotApplicable: 0 };
  for (const f of findings) {
    const st = String(f.status || "Unmapped");
    if (counts[st] !== undefined) counts[st]++;
    else counts.Unmapped++;
  }

  const filtered = findings.filter(f => {
    const st = String(f.status || "Unmapped").toLowerCase();
    if (__cmpFidelityFilter !== "all" && st !== __cmpFidelityFilter) return false;
    if (__cmpFidelitySearch) {
      const hay = `${f.path || ""} ${f.construct || ""} ${f.detail || ""} ${f.sourceExcerpt || ""}`.toLowerCase();
      if (!hay.includes(__cmpFidelitySearch)) return false;
    }
    return true;
  });

  const filterBtn = (key, label) =>
    `<button type="button" class="chip ${__cmpFidelityFilter === key ? "active" : ""}" data-cmp-fidelity-filter="${key}">${escapeHtml(label)}</button>`;

  host.innerHTML = `
    <div style="display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap;margin-bottom:10px;">
      <div class="chips" role="group" aria-label="Filter fidelity findings">
        ${filterBtn("all", `All (${findings.length})`)}
        ${filterBtn("mapped", `Mapped (${counts.Mapped})`)}
        ${filterBtn("approximated", `Approximated (${counts.Approximated})`)}
        ${filterBtn("noequivalent", `No equivalent (${counts.NoEquivalent})`)}
        ${filterBtn("unmapped", `Unmapped (${counts.Unmapped})`)}
      </div>
      <input type="text" id="cmp-fidelity-search" value="${escapeHtml(__cmpFidelitySearch)}" placeholder="Filter path, construct or excerpt..." style="height:32px;width:230px;padding:0 10px;border:1px solid var(--br-border-strong);border-radius:8px;font-size:12.5px;">
    </div>
    ${filtered.length === 0
      ? `<div style="padding:20px;text-align:center;color:var(--br-text-muted);font-size:13px;">No fidelity findings match the active filter.</div>`
      : `<div class="table-scroll" style="max-height:420px;border:1px solid var(--br-border);border-radius:10px;">
          <table class="ledger-table">
            <colgroup>
              <col style="width:28%;">
              <col style="width:120px;">
              <col>
              <col style="width:26%;">
              <col style="width:72px;">
            </colgroup>
            <thead>
              <tr>
                <th>Construct &amp; path</th>
                <th>Status</th>
                <th>Detail</th>
                <th>Source excerpt</th>
                <th>Guide</th>
              </tr>
            </thead>
            <tbody>
              ${filtered.map(f => {
                const meta = typeof getFidelityStatusMeta === "function"
                  ? getFidelityStatusMeta(f.status)
                  : { cls: "pill", label: f.status || "Unknown" };
                const safeUrl = sanitizeExternalUrl(f.articleUrl);
                return `
                  <tr>
                    <td>
                      <strong class="ledger-construct">${escapeHtml(f.construct || "")}</strong>
                      ${f.path ? `<span class="ledger-path">${escapeHtml(f.path)}</span>` : ""}
                    </td>
                    <td><span class="${meta.cls}" style="font-size:11px;">${escapeHtml(meta.label)}</span></td>
                    <td class="ledger-detail">${escapeHtml(f.detail || "")}</td>
                    <td>${f.sourceExcerpt ? `<code class="ledger-excerpt">${escapeHtml(f.sourceExcerpt)}</code>` : `<span style="color:var(--br-text-subtle);">—</span>`}</td>
                    <td>${safeUrl ? `<a href="${escapeHtml(safeUrl)}" target="_blank" rel="noopener noreferrer" style="color:var(--br-accent-text);font-weight:600;font-size:12px;white-space:nowrap;">Docs ↗</a>` : `<span style="color:var(--br-text-subtle);">—</span>`}</td>
                  </tr>`;
              }).join("")}
            </tbody>
          </table>
        </div>`}`;
}

async function loadCrystalEvidenceTab(force = false) {
  const host = document.getElementById("cmp-evidence-body");
  if (!host || !currentRun || !__cmpActiveReportId) return;
  if (host.dataset.loadedFor === __cmpActiveReportId && !force) return;

  host.innerHTML = `<div style="padding:24px;text-align:center;color:var(--br-text-muted);font-size:13px;"><span class="bm-spin"></span> Loading Crystal conversion evidence...</div>`;
  try {
    const artifacts = await ensureCrystalArtifactsLoaded(__cmpActiveReportId, force);
    if (artifacts.length === 0) {
      host.dataset.loadedFor = __cmpActiveReportId;
      host.innerHTML = `<div class="note"><strong>No Crystal evidence artifacts stored.</strong><div style="margin-top:4px;font-size:12.5px;">Ensure <em>Keep conversion evidence</em> is enabled before running conversion.</div></div>`;
      return;
    }

    const payload = __cmpArtifactPayloadsByReport[__cmpActiveReportId] || {};
    const reportHtmlArt = findCrystalArtifact(artifacts, "ReportHtml", "report.html");
    const exprCsvArt = findCrystalArtifact(artifacts, "ExpressionsCsv", "5-expressions.csv");
    const boldDesignerArt = findCrystalArtifact(artifacts, "BoldDesignerPng", "7-bold-designer.png");
    const boldViewerArt = findCrystalArtifact(artifacts, "BoldViewerPng", "7-bold-viewer.png");

    let exprHtml = "";
    const exprData = await resolveTableDataFromPayloadOrArtifact(payload.expressions, exprCsvArt);
    if (exprData) {
      exprHtml = renderStructuredLedgerTable({
        headers: exprData.headers,
        rows: exprData.rows,
        downloadUrl: exprCsvArt ? resolveCrystalArtifactUrl(currentRun.id, __cmpActiveReportId, exprCsvArt) : "",
        downloadLabel: "Download 5-expressions.csv",
        titleHtml: "Translated Expressions Ledger (<code>5-expressions.csv</code>)",
        highlightStatusCol: false,
        maxRows: 100
      });
    } else if (exprCsvArt) {
      const exprUrl = resolveCrystalArtifactUrl(currentRun.id, __cmpActiveReportId, exprCsvArt);
      exprHtml = `
        <div style="margin-top:14px;">
          <a class="btn2 btn-sm" href="${escapeHtml(exprUrl)}" target="_blank" rel="noopener noreferrer">⬇ Download 5-expressions.csv</a>
        </div>`;
    }

    const snapThumbs = [];
    if (boldDesignerArt) snapThumbs.push(renderArtifactImageStage("Bold Designer Snapshot (7-bold-designer.png)", boldDesignerArt, ""));
    if (boldViewerArt) snapThumbs.push(renderArtifactImageStage("Bold Viewer Snapshot (7-bold-viewer.png)", boldViewerArt, ""));
    const designerViewerHtml = snapThumbs.length > 0
      ? `<div class="cmp-side-grid" style="margin-top:14px;${snapThumbs.length === 1 ? "grid-template-columns:1fr;" : ""}">${snapThumbs.join("")}</div>`
      : "";

    let reportHtmlBlock = "";
    if (reportHtmlArt) {
      const rptUrl = resolveCrystalArtifactUrl(currentRun.id, __cmpActiveReportId, reportHtmlArt);
      reportHtmlBlock = `
        <div style="margin-bottom:14px;">
          <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;margin-bottom:8px;">
            <strong style="font-size:13.5px;">Conversion Evidence Report (<code>report.html</code>)</strong>
            <a class="btn2 btn-sm" href="${escapeHtml(rptUrl)}" target="_blank" rel="noopener noreferrer">Open report.html ↗</a>
          </div>
          <div class="crystal-iframe-wrap">
            <iframe src="${escapeHtml(rptUrl)}" sandbox="allow-same-origin" title="Crystal Conversion Evidence Report"></iframe>
          </div>
        </div>`;
    }

    const fmtSize = (bytes) => bytes > 1048576 ? `${(bytes / 1048576).toFixed(1)} MB` : (bytes > 1024 ? `${(bytes / 1024).toFixed(1)} KB` : `${bytes || 0} B`);
    const allCardsHtml = `
      <div style="margin-top:14px;">
        <strong style="font-size:13px;">All Stored Evidence Artifacts (${artifacts.length})</strong>
        <div class="crystal-evidence-grid">
          ${artifacts.map(a => {
            const url = resolveCrystalArtifactUrl(currentRun.id, __cmpActiveReportId, a);
            return `
              <div class="crystal-artifact-card">
                <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;">
                  <span class="pill" style="font-size:11px;">${escapeHtml(a.kind || "Artifact")}</span>
                  <small class="mono" style="color:var(--br-text-muted);">${fmtSize(a.sizeBytes)}</small>
                </div>
                <div class="mono" style="font-size:11.5px;color:var(--br-text-secondary);word-break:break-all;">${escapeHtml(a.relativePath || "")}</div>
                ${url ? `<a class="btn-ghost btn-sm" style="align-self:flex-start;height:28px;padding:0 8px;font-size:11.5px;" href="${escapeHtml(url)}" target="_blank" rel="noopener noreferrer">Open / Download ↗</a>` : ""}
              </div>`;
          }).join("")}
        </div>
      </div>`;

    host.dataset.loadedFor = __cmpActiveReportId;
    host.innerHTML = `${reportHtmlBlock}${designerViewerHtml}${exprHtml}${allCardsHtml}`;
  } catch (err) {
    host.innerHTML = `<div class="note note-warn"><strong>Could not load Crystal evidence.</strong><div style="margin-top:4px;font-size:12.5px;">${escapeHtml(err.message)}</div></div>`;
  }
}

