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
      ["modal-visual-compare", closeVisualCompareModal],
      ["modal-snapshot-zoom", closeSnapshotZoom],
      ["modal-render-logs", closeRenderLogsModal],
      ["modal-rdl-diff", closeRdlDiffModal],
      ["modal-interactive-designer", closeInteractiveDesigner],
      ["modal-interactive-viewer", closeInteractiveViewer],
      ["modal-delete-reports", closeDeleteReportsModal]
    ];
    for (const [id, fn] of orderedClosers) {
      const el = document.getElementById(id);
      if (el && el.style.display && el.style.display !== "none") {
        fn();
        return;
      }
    }
  });

  ["modal-delete-reports", "modal-render-logs", "modal-rdl-diff", "modal-visual-compare"].forEach(id => {
    const el = document.getElementById(id);
    if (!el) return;
    el.addEventListener("click", (ev) => {
      if (ev.target !== el) return;
      if (id === "modal-delete-reports") closeDeleteReportsModal();
      else if (id === "modal-render-logs") closeRenderLogsModal();
      else if (id === "modal-rdl-diff") closeRdlDiffModal();
      else if (id === "modal-visual-compare") closeVisualCompareModal();
    });
  });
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
    statusEl.innerHTML = `<strong>Processing:</strong> Deleting ${scopeMsg} from Bold Reports destination...`;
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

  title.innerText = `Report Viewer — ${reportPath || reportId}`;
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

async function openInteractiveDesigner(reportId, reportPath, mode = "staged") {
  const modal = document.getElementById("modal-interactive-designer");
  const host = document.getElementById("interactive-designer-host");
  const title = document.getElementById("interactive-designer-title");
  const pill = document.getElementById("interactive-designer-mode-pill");

  if (!modal || !host) return;

  const targetPath = reportPath || reportId;
  title.innerText = `Report Designer — ${targetPath}`;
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
  const tbody = document.getElementById("server-uploaded-reports-tbody");
  if (!tbody) return;

  try {
    const res = await Api.getReports(currentRun.id);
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
            <button class="btn2 btn-sm" data-srv-action="viewer" data-report-id="${r.id}" title="View directly on destination Bold Reports Server">
              View on Server
            </button>
            <button class="btn btn-sm" data-srv-action="designer" data-report-id="${r.id}" style="margin-left:6px;" title="Edit directly on destination Bold Reports Server">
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

  const isVisualTab = ["swipe", "side", "diff"].includes(document.querySelector("#cmp-mode-chips .chip.active")?.id?.replace("cmp-mode-", "") || "swipe");
  if (!isVisualTab || !isCrystalRun() || __cmpVisualPairs.length === 0) {
    bar.style.display = "none";
    return;
  }

  bar.style.display = "flex";
  pills.innerHTML = __cmpVisualPairs.map(p =>
    `<button type="button" class="seg-btn ${p.id === __cmpActivePairId ? "active" : ""}" data-cmp-pair-id="${escapeHtml(p.id)}" style="padding:4px 10px;font-size:12px;">${escapeHtml(p.label)}</button>`
  ).join("");
}

function selectCompareVisualPair(pairId) {
  const pair = __cmpVisualPairs.find(p => p.id === pairId) || __cmpVisualPairs[0];
  if (!pair) return;
  __cmpActivePairId = pair.id;
  __cmpBeforeSrc = pair.beforeSrc || "";
  __cmpAfterSrc = pair.afterSrc || "";
  setComparePairLabels(pair.leftLabel, pair.rightLabel);
  renderCompareLayerBar();
  if (__cmpBeforeSrc && __cmpAfterSrc) {
    loadCompareImages(__cmpBeforeSrc, __cmpAfterSrc, pair.id !== "playwright");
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

  if (!convertedRun && (!r || !r.screenshotUrl)) {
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
  // Crystal, Word and PowerPoint runs share the AI restructure tab: it edits the converter's RDL.
  document.querySelectorAll("#modal-visual-compare .cmp-converted-only").forEach(el => {
    el.style.display = convertedRun ? "inline-flex" : "none";
  });
  // Office runs keep a fidelity ledger but produce none of the Crystal design/preview/evidence
  // artifacts, so only the Fidelity chip is revealed for them (the Conversion group heading is
  // converted-only, so it is already showing).
  if (officeRun) {
    const fidelityChip = document.getElementById("cmp-mode-fidelity");
    if (fidelityChip) fidelityChip.style.display = "inline-flex";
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
  } else if (r.screenshotUrl && !officeRun) {
    __cmpVisualPairs.push({
      id: "playwright",
      label: "Browser Render",
      leftLabel: "Source (SSRS)",
      rightLabel: "Migrated (Bold Reports)",
      beforeSrc: `/api/migration/runs/${currentRun.id}/screenshots/${reportId}/source.png${refreshSource ? `?refresh=true&t=${Date.now()}` : `?t=${valRenderVersion}`}`,
      afterSrc: `${r.screenshotUrl}?t=${valRenderVersion}`
    });
  }

  const defaultMode = initialMode
    || (__cmpVisualPairs.length > 0
      ? (crystalRun && !crystalHasPreviewPair && crystalHasDesignerPair ? "crystal-design" : "swipe")
      : (officeRun ? "fidelity" : "crystal-design"));

  if (__cmpVisualPairs.length > 0) {
    selectCompareVisualPair(__cmpVisualPairs[0].id);
  } else {
    __cmpAfterSrc = "";
    __cmpBeforeSrc = "";
    __cmpActivePairId = "";
    setComparePairLabels("Source", "Migrated (Bold Reports)");
    renderCompareLayerBar();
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
      noticeEl.innerHTML = "No side-by-side preview images captured for this report yet. See the <strong>Design</strong>, <strong>Preview pages</strong>, <strong>Fidelity ledger</strong> and <strong>Evidence</strong> tabs under Conversion.";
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
  onCompareSliderInput(50);
  const rangeEl = document.getElementById("cmp-swipe-range");
  if (rangeEl) rangeEl.value = "50";

  if (modal) modal.style.display = "flex";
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
  const modes = ["swipe", "side", "diff", "ai", "restructure", "data", "crystal-design", "crystal-preview", "fidelity", "evidence"];
  for (const m of modes) {
    const pane = document.getElementById(`cmp-pane-${m}`);
    const btn = document.getElementById(`cmp-mode-${m}`);
    if (pane) pane.style.display = m === mode ? "block" : "none";
    if (btn) btn.classList.toggle("active", m === mode);
  }
  renderCompareLayerBar();
  const noticeEl = document.getElementById("cmp-source-notice");
  if (noticeEl && ["crystal-design", "crystal-preview", "fidelity", "evidence", "restructure"].includes(mode)) {
    noticeEl.style.display = "none";
  } else if (noticeEl && !__cmpAfterSrc && !["data"].includes(mode)) {
    noticeEl.style.display = "block";
  } else if (noticeEl && noticeEl.dataset.snapshotMissing === "1") {
    noticeEl.style.display = COMPARE_IMAGE_MODES.includes(mode) ? "block" : "none";
  }

  if (mode === "ai") loadAiVisualVerdict();
  else if (mode === "restructure") loadAiRestructure();
  else if (mode === "data") loadDataDiff();
  else if (mode === "crystal-design") loadCrystalDesignComparison();
  else if (mode === "crystal-preview") loadCrystalPreviewComparison();
  else if (mode === "fidelity") loadReportFidelityLedger();
  else if (mode === "evidence") loadCrystalEvidenceTab();
}

// A vision model's judgement of the two renders. On demand only: opening the tab reads whatever
// verdict is cached, and nothing contacts a provider until the operator presses the button.
async function loadAiVisualVerdict(force = false) {
  const host = document.getElementById("cmp-ai-body");
  if (!host || !currentRun || !__cmpActiveReportId) return;
  if (host.dataset.loadedFor === __cmpActiveReportId && !force) return;

  const reportId = __cmpActiveReportId;

  host.innerHTML = force
    ? '<div style="padding:24px;text-align:center;color:var(--br-text-muted);font-size:13px;">'
      + '<span class="bm-spin"></span> Asking the model to compare both renders…</div>'
    : '<div style="padding:24px;text-align:center;color:var(--br-text-muted);font-size:13px;">Loading…</div>';

  let data;
  try {
    data = force
      ? await Api.runAiVisualVerdict(currentRun.id, reportId, true)
      : await Api.getAiVisualVerdict(currentRun.id, reportId);
  } catch (err) {
    host.innerHTML = buildAiNotice("Could not reach the review service.", err?.message || "Unknown error", true);
    return;
  }

  // Guard against a slow response landing after the operator moved to another report.
  if (__cmpActiveReportId !== reportId) return;

  host.dataset.loadedFor = reportId;
  host.innerHTML = buildAiVerdictHtml(data);
}

// The settings dialog sits under the compare dialog, so the compare view closes first.
function aiSettingsButton() {
  return '<div style="margin-top:10px;"><button type="button" class="btn2 btn-sm" '
    + 'onclick="closeVisualCompareModal(); openSettingsModal(&quot;ai&quot;)">Add an AI provider key</button></div>';
}

function buildAiNotice(title, detail, warn) {
  return '<div class="' + (warn ? "note note-warn" : "note") + '" style="margin:0;">'
    + "<strong>" + escapeHtml(title) + "</strong>"
    + '<div style="margin-top:4px;font-size:12.5px;">' + escapeHtml(detail || "") + "</div></div>";
}

function aiReviewButton(label) {
  // A Crystal report converted below "full" evidence has no preview renders, so there is nothing for
  // the model to look at. Proving it captures them; the button sits here because this is where the
  // operator finds out they are missing.
  const prove = (typeof isCrystalRun === "function" && isCrystalRun())
    ? '<button type="button" class="btn btn-ghost" onclick="proveActiveReport(this)" '
      + 'title="Re-convert this report with the full evidence set: both previews and the diff images.">'
      + "Prove this report</button>"
    : "";
  return '<div style="display:flex;gap:8px;justify-content:flex-end;margin-top:12px;">'
    + prove
    + '<button type="button" class="btn btn-ghost" onclick="loadAiVisualVerdict(true)">'
    + escapeHtml(label) + "</button></div>";
}

// Re-converts just this report with the full evidence set. The conversion runs in the background, so
// the button reports that it started rather than pretending to wait for it.
async function proveActiveReport(button) {
  if (!currentRun || !__cmpActiveReportId) return;
  const reportId = __cmpActiveReportId;
  if (button) { button.disabled = true; button.innerText = "Proving…"; }
  try {
    await Api.proveCrystalReports(currentRun.id, [reportId]);
    showToast("Proving this report: the full evidence set is being captured. Reopen the compare view when it finishes.");
  } catch (err) {
    showToast(err?.message || "The proving pass could not be started.", true);
  } finally {
    if (button) { button.disabled = false; button.innerText = "Prove this report"; }
  }
}

function buildAiVerdictHtml(d) {
  if (!d || d.available === false) {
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

  return html + aiReviewButton("Re-run review");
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

// -----------------------------------------------------------------------------
// AI Restructure (converted runs). On demand only: opening the tab reads the last plan, and only
// the Restructure button contacts a provider. The model's edits become a candidate RDL; the staged
// RDL changes only on Accept, and Revert restores the converter's output.
// -----------------------------------------------------------------------------
async function loadAiRestructure(force = false) {
  const host = document.getElementById("cmp-restructure-body");
  if (!host || !currentRun || !__cmpActiveReportId) return;
  if (host.dataset.loadedFor === __cmpActiveReportId && !force) return;

  const reportId = __cmpActiveReportId;
  host.innerHTML = '<div style="padding:24px;text-align:center;color:var(--br-text-muted);font-size:13px;">Loading…</div>';

  let data;
  try {
    data = await Api.getAiRestructure(currentRun.id, reportId);
  } catch (err) {
    host.innerHTML = buildAiNotice("Could not load the AI restructure.", err?.message || "Unknown error", true);
    return;
  }
  if (__cmpActiveReportId !== reportId) return;

  host.dataset.loadedFor = reportId;
  host.innerHTML = buildAiRestructureHtml(data);
}

async function runActiveAiRestructure(button) {
  const host = document.getElementById("cmp-restructure-body");
  if (!host || !currentRun || !__cmpActiveReportId) return;
  const reportId = __cmpActiveReportId;

  if (button) button.disabled = true;
  host.innerHTML = '<div style="padding:24px;text-align:center;color:var(--br-text-muted);font-size:13px;">'
    + '<span class="bm-spin"></span> Asking the model for targeted RDL edits, then applying and checking each one…</div>';

  let data;
  try {
    data = await Api.runAiRestructure(currentRun.id, reportId);
  } catch (err) {
    if (__cmpActiveReportId !== reportId) return;
    host.innerHTML = buildAiNotice("The AI restructure could not run.", err?.message || "Unknown error", true)
      + aiRestructureActions({ status: "none" });
    return;
  }
  if (__cmpActiveReportId !== reportId) return;

  host.dataset.loadedFor = reportId;
  host.innerHTML = buildAiRestructureHtml(data);
  if (typeof refreshAiRestructurePanel === "function") refreshAiRestructurePanel();
}

async function acceptActiveAiRestructure(button) {
  if (!currentRun || !__cmpActiveReportId) return;
  const reportId = __cmpActiveReportId;
  if (!confirm("Replace this report's staged RDL with the AI candidate?\n\nThe converter's RDL is kept, and Revert restores it. Check the report in the viewer afterwards.")) return;

  if (button) button.disabled = true;
  try {
    const res = await Api.acceptAiRestructure(currentRun.id, reportId);
    showToast(res?.message || "Accepted.");
    const host = document.getElementById("cmp-restructure-body");
    if (host && __cmpActiveReportId === reportId && res?.plan) host.innerHTML = buildAiRestructureHtml(res.plan);
    if (typeof refreshAiRestructurePanel === "function") refreshAiRestructurePanel();
  } catch (err) {
    showToast(err?.message || "Could not accept the restructure.", true);
    if (button) button.disabled = false;
  }
}

async function revertActiveAiRestructure(button) {
  if (!currentRun || !__cmpActiveReportId) return;
  const reportId = __cmpActiveReportId;
  if (!confirm("Restore the converter's original RDL for this report?")) return;

  if (button) button.disabled = true;
  try {
    const res = await Api.revertAiRestructure(currentRun.id, reportId);
    showToast(res?.message || "Reverted.");
    const host = document.getElementById("cmp-restructure-body");
    if (host && __cmpActiveReportId === reportId && res?.plan) host.innerHTML = buildAiRestructureHtml(res.plan);
    if (typeof refreshAiRestructurePanel === "function") refreshAiRestructurePanel();
  } catch (err) {
    showToast(err?.message || "Could not revert the restructure.", true);
    if (button) button.disabled = false;
  }
}

function aiRestructureStatusPill(status) {
  switch (status) {
    case "Ready": return '<span class="pill warn">Candidate ready — not applied</span>';
    case "Accepted": return '<span class="pill ok">Accepted — staged RDL updated</span>';
    case "Reverted": return '<span class="pill">Reverted to the converter\'s RDL</span>';
    case "NoChanges": return '<span class="pill">No applicable edits</span>';
    case "Failed": return '<span class="pill fail">Did not complete</span>';
    case "Running": return '<span class="pill">Running…</span>';
    default: return '<span class="pill">Not restructured</span>';
  }
}

function aiRestructureActions(d) {
  const status = d?.status || "none";
  const buttons = [];

  if (status === "Ready") {
    if (d.hasCandidate) {
      buttons.push('<a class="btn-ghost btn-sm" href="' + escapeHtml(Api.aiRestructureCandidateUrl(currentRun.id, __cmpActiveReportId))
        + '" target="_blank" rel="noopener noreferrer">Download candidate RDL</a>');
    }
    buttons.push('<button type="button" class="btn btn-sm" onclick="acceptActiveAiRestructure(this)">Accept edits</button>');
  }
  if (status === "Accepted" || d?.hasOriginal) {
    buttons.push('<button type="button" class="btn-ghost btn-sm" onclick="revertActiveAiRestructure(this)">Revert to converter RDL</button>');
  }
  if (status !== "Accepted") {
    const label = status === "none" ? "Restructure with AI" : "Restructure again";
    buttons.push('<button type="button" class="btn2 btn-sm" onclick="runActiveAiRestructure(this)">' + escapeHtml(label) + "</button>");
  }

  return '<div style="display:flex;gap:8px;justify-content:flex-end;flex-wrap:wrap;margin-top:12px;">' + buttons.join("") + "</div>";
}

function buildAiRestructureHtml(d) {
  if (d && d.applicable === false) {
    return buildAiNotice("AI restructure does not apply here.", d.reason || "It edits RDL produced by the Crystal, Word or PowerPoint converters.", false);
  }

  if (!d || d.available === false) {
    if (d && d.configured === false) {
      return buildAiNotice(
        "No AI provider is configured.",
        "AI restructure needs a provider key. The converted RDL is unaffected until you add one and accept a result.",
        false) + aiSettingsButton() + buildAiRestructureInstructionHtml(d);
    }
    return buildAiNotice(
        "Not restructured yet.",
        "When this report converted below 100%, AI can propose targeted edits for the constructs the converter could not map. Nothing changes until you accept them.",
        false)
      + aiRestructureActions({ status: "none" })
      + buildAiRestructureInstructionHtml(d);
  }

  const rate = d.conversionRate !== null && d.conversionRate !== undefined && Number.isFinite(Number(d.conversionRate))
    ? Number(d.conversionRate).toFixed(1).replace(/\.0$/, "") + "%"
    : null;

  let html = '<div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;margin-bottom:10px;">'
    + aiRestructureStatusPill(d.status)
    + (rate ? '<span class="pill">Conversion ' + escapeHtml(rate) + "</span>" : "")
    + (d.findingsConsidered ? '<span class="pill">' + escapeHtml(String(d.findingsConsidered)) + " finding(s) sent</span>" : "")
    + (Number(d.applied) > 0 ? '<span class="pill ok">' + escapeHtml(String(d.applied)) + " edit(s) applied</span>" : "")
    + (Number(d.skipped) > 0 ? '<span class="pill warn">' + escapeHtml(String(d.skipped)) + " skipped</span>" : "")
    + (Number(d.unresolvedCount) > 0 ? '<span class="pill fail">' + escapeHtml(String(d.unresolvedCount)) + " unresolved</span>" : "")
    + "</div>";

  if (d.summary) {
    html += '<p style="margin:0 0 10px;font-size:13px;line-height:1.5;">' + escapeHtml(d.summary) + "</p>";
  }
  if (d.status === "Failed" && d.reason && d.reason !== d.summary) {
    html += buildAiNotice("Why it stopped", (d.errorCode ? d.errorCode + ": " : "") + d.reason, true);
  } else if (d.status === "NoChanges" && d.reason) {
    html += '<p class="note" style="margin:0 0 10px;font-size:12.5px;">' + escapeHtml(d.reason) + "</p>";
  }

  const edits = Array.isArray(d.edits) ? d.edits : [];
  if (edits.length > 0) {
    html += '<h4 style="margin:12px 0 8px;font-size:13px;">Proposed edits</h4>'
      + '<div class="table-scroll" style="border:1px solid var(--br-border);border-radius:10px;max-height:260px;">'
      + "<table><thead><tr><th>Result</th><th>Edit</th><th>Change</th><th>Finding &amp; reason</th></tr></thead><tbody>";
    for (const e of edits) {
      const result = e.applied
        ? '<span class="pill ok">Applied</span>'
        : '<span class="pill warn" title="' + escapeHtml(e.message || "") + '">Skipped</span>'
          + (e.message ? '<div style="font-size:11.5px;margin-top:4px;color:var(--br-text-secondary);">' + escapeHtml(e.message) + "</div>" : "");
      html += "<tr>"
        + '<td style="white-space:nowrap;vertical-align:top;">' + result + "</td>"
        + '<td style="vertical-align:top;"><strong>' + escapeHtml(e.operation || "") + "</strong>"
        + '<div class="mono" style="font-size:11.5px;">' + escapeHtml(e.target || e.itemName || "") + "</div></td>"
        + '<td class="mono" style="font-size:11.5px;vertical-align:top;max-width:280px;word-break:break-word;">' + escapeHtml(e.change || "") + "</td>"
        + '<td style="font-size:12px;vertical-align:top;">'
        + (e.finding ? "<strong>" + escapeHtml(e.finding) + "</strong><br>" : "")
        + escapeHtml(e.reason || "") + "</td>"
        + "</tr>";
    }
    html += "</tbody></table></div>";
  }

  const unresolved = Array.isArray(d.unresolved) ? d.unresolved : [];
  if (unresolved.length > 0) {
    html += '<h4 style="margin:14px 0 8px;font-size:13px;">Left for you to decide</h4>'
      + '<ul style="margin:0;padding-left:20px;font-size:12.5px;line-height:1.5;">'
      + unresolved.map(u => "<li><strong>" + escapeHtml(u.finding || "") + "</strong> — " + escapeHtml(u.reason || "") + "</li>").join("")
      + "</ul>";
  }

  const meta = [];
  if (d.providerId) meta.push(d.providerId + (d.model ? " / " + d.model : ""));
  if (d.inputTokens || d.outputTokens) meta.push((d.inputTokens ?? "?") + " in / " + (d.outputTokens ?? "?") + " out tokens");
  if (d.durationMs) meta.push((Number(d.durationMs) / 1000).toFixed(1) + " s");
  if (meta.length) {
    html += '<p style="margin:10px 0 0;font-size:11.5px;color:var(--br-text-muted);">' + escapeHtml(meta.join(" · ")) + "</p>";
  }

  if (d.status === "Ready") {
    html += '<p class="note" style="margin:10px 0 0;font-size:12.5px;">The fidelity ledger and conversion rate still describe the converter\'s output: an AI edit is checked for safety, not proven correct. After accepting, open the report in the viewer to confirm it.</p>';
  }

  return html + aiRestructureActions(d) + buildAiRestructureInstructionHtml(d);
}

function buildAiRestructureInstructionHtml(d) {
  const steps = Array.isArray(d?.instructions) ? d.instructions : [];
  if (steps.length === 0) return "";
  return '<details style="margin:14px 0 0;border:1px solid var(--br-border);border-radius:10px;padding:8px 12px;">'
    + '<summary style="cursor:pointer;font-size:12.5px;font-weight:600;">How AI restructure works (built-in instruction)</summary>'
    + '<ol style="margin:8px 0 0;padding-left:20px;font-size:12.5px;line-height:1.5;">'
    + steps.map(s => "<li>" + escapeHtml(s) + "</li>").join("")
    + "</ol></details>";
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
            <td class="mono">${c.rowNumber}</td>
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
          ${rows.map(r => `<tr><td class="mono">${r.rowNumber}</td>${(r.values || []).map(v => `<td class="mono">${escapeHtml(v)}</td>`).join("")}</tr>`).join("")}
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
  ["cmp-data-body", "cmp-crystal-design-body", "cmp-crystal-preview-body", "cmp-evidence-body"].forEach(id => {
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

