// Bold Reports Migrate — Standalone Tools, Settings & Landing Scanner

function toggleLfAuth() {
  const mode = document.getElementById("lf-auth-mode").value;
  document.getElementById("lf-creds-box").style.display = mode === "creds" ? "grid" : "none";
  document.getElementById("lf-token-box").style.display = mode === "token" ? "block" : "none";
}

// Fills the folder fields with the conventional SSRS export layout so the shape of the
// expected input is obvious. These are examples, not paths that exist on this machine.
// =============================================================================
// Settings & Power Utilities Modal (4-Tab Consolidation)
// =============================================================================
const STUDIO_VALID_TABS = [
  "scanner",
  "local-folder",
  "remap",
  "cleanup",
  "tuning",
  "crystal",
  "ai",
  "rules",
  "diagnostics"
];

let studioRulesCache = [];
let localFolderInputMode = "upload";
let localFolderQueuedFiles = [];
let localFolderSelectedLabel = "";
let folderBrowserCurrentPath = "";
let folderBrowserParentPath = null;

function openSettingsModal(tab = "tuning") {
  const overlay = document.getElementById("modal-settings-utilities");
  if (!overlay) return;
  overlay.style.display = "flex";
  setSettingsTab(tab);
}

function closeSettingsModal() {
  const overlay = document.getElementById("modal-settings-utilities");
  if (overlay) overlay.style.display = "none";
}

function setSettingsTab(tab = "tuning", btnEl = null) {
  const activeTab = STUDIO_VALID_TABS.includes(tab) ? tab : "tuning";

  STUDIO_VALID_TABS.forEach(t => {
    const pane = document.getElementById(`stab-${t}`);
    if (pane) pane.style.display = t === activeTab ? "block" : "none";
  });

  const tabBar = document.getElementById("settings-modal-tabs");
  if (tabBar) {
    tabBar.querySelectorAll("button[data-stab]").forEach(btn => {
      btn.classList.toggle("active", btn === btnEl || btn.dataset.stab === activeTab);
    });
  }

  if (activeTab === "tuning" || activeTab === "crystal" || activeTab === "rules") {
    if (typeof loadSettingsView === "function") loadSettingsView();
  } else if (activeTab === "ai") {
    if (typeof loadAiSettings === "function") loadAiSettings();
  } else if (activeTab === "cleanup") {
    if (typeof syncBulkDeleteFromActiveRun === "function") syncBulkDeleteFromActiveRun();
  } else if (activeTab === "diagnostics") {
    checkStudioHealthStatus(false);
  }
}

function bindStudioModalControls() {
  if (document.body.dataset.studioModalBound === "1") return;
  document.body.dataset.studioModalBound = "1";

  document.getElementById("btn-studio-all-tools")?.addEventListener("click", () => {
    closeSettingsModal();
    if (typeof showMigrationModeChooser === "function") showMigrationModeChooser(latestPollCache);
    if (typeof switchTab === "function") switchTab("connections");
  });
  document.getElementById("btn-close-settings")?.addEventListener("click", closeSettingsModal);
  document.getElementById("btn-close-settings-footer")?.addEventListener("click", closeSettingsModal);
  document.getElementById("modal-settings-utilities")?.addEventListener("click", (ev) => {
    if (ev.target && ev.target.id === "modal-settings-utilities") closeSettingsModal();
  });

  document.getElementById("settings-modal-tabs")?.addEventListener("click", (ev) => {
    const btn = ev.target.closest("button[data-stab]");
    if (btn) setSettingsTab(btn.dataset.stab, btn);
  });

  // Studio Quick .RDL Scanner
  const scanDrop = document.getElementById("studio-scanner-dropzone");
  const scanInput = document.getElementById("studio-scanner-file-input");
  document.getElementById("btn-studio-scanner-pick")?.addEventListener("click", (ev) => {
    ev.stopPropagation();
    scanInput?.click();
  });
  scanDrop?.addEventListener("click", (ev) => {
    if (ev.target.closest("button")) return;
    scanInput?.click();
  });
  scanDrop?.addEventListener("dragover", (ev) => {
    ev.preventDefault();
    scanDrop.classList.add("dragover");
  });
  scanDrop?.addEventListener("dragleave", () => scanDrop.classList.remove("dragover"));
  scanDrop?.addEventListener("drop", (ev) => {
    ev.preventDefault();
    scanDrop.classList.remove("dragover");
    if (ev.dataTransfer?.files?.length) runStudioScannerFiles(ev.dataTransfer.files);
  });
  scanInput?.addEventListener("change", (ev) => {
    if (ev.target.files?.length) runStudioScannerFiles(ev.target.files);
    ev.target.value = "";
  });
  document.getElementById("btn-studio-scanner-sample")?.addEventListener("click", runStudioScannerSample);

  const landDrop = document.getElementById("landing-dropzone");
  const landInput = document.getElementById("landing-file-input");
  document.getElementById("btn-landing-pick-file")?.addEventListener("click", (ev) => {
    ev.stopPropagation();
    landInput?.click();
  });
  landDrop?.addEventListener("click", (ev) => {
    if (ev.target.closest("button, a")) return;
    landInput?.click();
  });
  landInput?.addEventListener("change", handleLandingFileScan);

  // Step 1 Local .RDL Folder Picker, Drag-Drop Queue & Server Folder Browser
  bindLocalFolderPickerControls();

  // Studio Local Folder & Remap & Settings & Rules & Diagnostics
  document.getElementById("btn-studio-open-folder-flow")?.addEventListener("click", () => {
    closeSettingsModal();
    if (typeof selectMigrationType === "function") selectMigrationType("folder", true);
  });
  document.getElementById("lf-auth-mode")?.addEventListener("change", toggleLfAuth);
  document.getElementById("btn-remap-open-drawer")?.addEventListener("click", () => {
    closeSettingsModal();
    if (typeof openDataSourcesDrawer === "function") openDataSourcesDrawer();
  });
  document.getElementById("btn-preview-remap")?.addEventListener("click", () => {
    if (typeof runBulkRemap === "function") runBulkRemap(true);
  });
  document.getElementById("btn-apply-remap")?.addEventListener("click", () => {
    if (typeof runBulkRemap === "function") runBulkRemap(false);
  });
  document.getElementById("conn-storage-mode")?.addEventListener("change", (ev) => {
    if (typeof onCredentialStorageModeChange === "function") onCredentialStorageModeChange(ev.target.value);
  });
  document.getElementById("btn-save-settings")?.addEventListener("click", saveSettings);
  document.getElementById("btn-save-crystal-settings")?.addEventListener("click", saveSettings);
  document.getElementById("rules-search-input")?.addEventListener("input", renderStudioRulesTable);
  document.getElementById("rules-bucket-filter")?.addEventListener("change", renderStudioRulesTable);

  document.getElementById("btn-diag-check-health")?.addEventListener("click", () => checkStudioHealthStatus(true));
  document.getElementById("btn-diag-delta-sync")?.addEventListener("click", () => {
    if (typeof runDeltaSyncAction === "function") runDeltaSyncAction();
  });
  document.getElementById("btn-diag-html-report")?.addEventListener("click", () => {
    if (typeof downloadReportPdf === "function") downloadReportPdf("html");
  });
  document.getElementById("btn-diag-txt-report")?.addEventListener("click", () => {
    if (typeof downloadReportPdf === "function") downloadReportPdf("txt");
  });
  document.getElementById("btn-diag-support-bundle")?.addEventListener("click", () => {
    if (typeof downloadSupportBundle === "function") downloadSupportBundle();
  });
}

document.addEventListener("DOMContentLoaded", bindStudioModalControls);

function renderStudioScannerResults(results) {
  const host = document.getElementById("studio-scanner-results");
  const tbody = document.getElementById("studio-scan-tbody");
  if (!host || !tbody) return;

  const setNum = (id, n) => {
    const el = document.getElementById(id);
    if (el) el.textContent = String(n);
  };
  setNum("studio-scan-clean", results.filter(r => r.bucket === "Clean").length);
  setNum("studio-scan-autofixed", results.filter(r => r.bucket === "AutoFixed").length);
  setNum("studio-scan-review", results.filter(r => r.bucket === "NeedsReview").length);
  setNum("studio-scan-blocked", results.filter(r => r.bucket === "Blocked").length);

  if (window.BoldScanner?.renderScannerTableRows) {
    tbody.innerHTML = window.BoldScanner.renderScannerTableRows(results, true);
  }
  host.style.display = "block";
}

async function runStudioScannerFiles(fileList) {
  if (!window.BoldScanner?.runScannerPipeline) return;
  const deep = Boolean(document.getElementById("studio-scanner-deep-toggle")?.checked);
  const results = await window.BoldScanner.runScannerPipeline(fileList, { deep });
  renderStudioScannerResults(results);
}

async function runStudioScannerSample() {
  if (!window.BoldScanner?.getSampleRdlXml) return;
  const xml = window.BoldScanner.getSampleRdlXml();
  const deep = Boolean(document.getElementById("studio-scanner-deep-toggle")?.checked);
  if (deep && typeof File !== "undefined") {
    const file = new File([xml], "Monthly_Financial_Summary.rdl", { type: "application/xml" });
    await runStudioScannerFiles([file]);
    return;
  }
  const parsed = window.BoldScanner.parseRdlInBrowser("Monthly_Financial_Summary.rdl", xml, xml.length);
  renderStudioScannerResults([parsed]);
}

function setLocalFolderInputMode(mode) {
  localFolderInputMode = mode === "path" ? "path" : "upload";
  const uploadEl = document.getElementById("lf-input-upload");
  const pathEl = document.getElementById("lf-input-path");
  if (uploadEl) uploadEl.style.display = localFolderInputMode === "upload" ? "block" : "none";
  if (pathEl) pathEl.style.display = localFolderInputMode === "path" ? "block" : "none";

  document.querySelectorAll("#lf-input-pills button[data-lf-input]").forEach(btn => {
    btn.classList.toggle("active", btn.dataset.lfInput === localFolderInputMode);
  });
}

function getLocalFileRelativePath(file) {
  const rel = (file.webkitRelativePath || file.name || "").replace(/\\/g, "/").replace(/^\/+/, "");
  return rel;
}

function queueLocalFolderFiles(fileList) {
  const allowed = [".rdl", ".rsds", ".rds", ".rsd"];
  const picked = [];
  let ignored = 0;

  Array.from(fileList || []).forEach(f => {
    const name = f.name || "";
    const dot = name.lastIndexOf(".");
    const ext = dot >= 0 ? name.slice(dot).toLowerCase() : "";
    if (!allowed.includes(ext)) {
      ignored++;
      return;
    }
    picked.push({ file: f, rel: getLocalFileRelativePath(f) });
  });

  if (picked.length === 0) {
    showToast(
      ignored > 0
        ? "No .rdl, .rsds, .rds, or .rsd files found in the selected folder."
        : "No files were selected.",
      true
    );
    return;
  }

  // Strip a single common top-level directory segment (added by browser webkitdirectory) so
  // nested category folders map identically to root folder scans.
  const firstParts = picked.map(p => p.rel.split("/"));
  const rootName = firstParts.every(parts => parts.length > 1 && parts[0] === firstParts[0][0])
    ? firstParts[0][0]
    : "";

  localFolderSelectedLabel = rootName || "Selected Local Folder";
  const existingKeys = new Set(localFolderQueuedFiles.map(x => x.rel.toLowerCase()));
  picked.forEach(item => {
    const normalizedRel = rootName && item.rel.startsWith(rootName + "/")
      ? item.rel.slice(rootName.length + 1)
      : item.rel;
    if (!existingKeys.has(normalizedRel.toLowerCase())) {
      existingKeys.add(normalizedRel.toLowerCase());
      localFolderQueuedFiles.push({ file: item.file, rel: normalizedRel });
    }
  });

  renderLocalFolderQueue();
  if (ignored > 0) {
    showToast(`Queued ${picked.length} migration file(s); ignored ${ignored} unrelated file(s).`);
  }
}

function renderLocalFolderQueue() {
  const bar = document.getElementById("lf-queued-bar");
  const list = document.getElementById("lf-queued-list");
  const sum = document.getElementById("lf-queued-summary");
  const pill = document.getElementById("lf-status-pill");
  if (!bar || !list || !sum) return;

  if (localFolderQueuedFiles.length === 0) {
    bar.style.display = "none";
    list.style.display = "none";
    list.innerHTML = "";
    if (pill && pill.textContent.includes("queued")) {
      pill.className = "pill";
      pill.textContent = "Ready";
    }
    return;
  }

  const rdlCount = localFolderQueuedFiles.filter(x => x.rel.toLowerCase().endsWith(".rdl")).length;
  const dsCount = localFolderQueuedFiles.filter(x => /\.(rsds|rds)$/i.test(x.rel)).length;
  const dsetCount = localFolderQueuedFiles.filter(x => /\.rsd$/i.test(x.rel)).length;

  bar.style.display = "flex";
  list.style.display = "block";
  sum.textContent = `${localFolderSelectedLabel}: ${rdlCount} .rdl, ${dsCount} datasource(s), ${dsetCount} dataset(s)`;
  if (pill) {
    pill.className = "pill ok";
    pill.textContent = `${localFolderQueuedFiles.length} queued`;
  }

  const preview = localFolderQueuedFiles.slice(0, 60);
  list.innerHTML = preview.map(item => `
    <div style="display:flex;justify-content:space-between;align-items:center;padding:5px 8px;border-bottom:1px solid var(--br-border-subtle);font-size:12px;">
      <span class="mono" style="color:var(--br-text);overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">${escapeHtml(item.rel)}</span>
      <span style="color:var(--br-text-muted);font-size:11px;flex-shrink:0;margin-left:10px;">${Math.max(1, Math.round(item.file.size / 1024))} KB</span>
    </div>`).join("")
    + (localFolderQueuedFiles.length > 60
      ? `<div style="padding:6px 8px;font-size:11.5px;color:var(--br-text-muted);">…and ${localFolderQueuedFiles.length - 60} more file(s)</div>`
      : "");
}

function readDroppedEntryFiles(entry, pathPrefix = "") {
  return new Promise((resolve) => {
    if (entry.isFile) {
      entry.file(f => {
        const rel = pathPrefix ? `${pathPrefix}/${f.name}` : f.name;
        resolve([new File([f], f.name, { type: f.type })].map(nf => {
          Object.defineProperty(nf, "webkitRelativePath", { value: rel, configurable: true });
          return nf;
        }));
      }, () => resolve([]));
    } else if (entry.isDirectory) {
      const reader = entry.createReader();
      const all = [];
      const readNext = () => {
        reader.readEntries(async entries => {
          if (!entries.length) { resolve(all); return; }
          const nextPrefix = pathPrefix ? `${pathPrefix}/${entry.name}` : entry.name;
          for (const sub of entries) {
            const subFiles = await readDroppedEntryFiles(sub, nextPrefix);
            all.push(...subFiles);
          }
          readNext();
        }, () => resolve(all));
      };
      readNext();
    } else {
      resolve([]);
    }
  });
}

function bindLocalFolderPickerControls() {
  if (document.body.dataset.lfPickerBound === "1") return;
  document.body.dataset.lfPickerBound = "1";

  document.getElementById("lf-input-pills")?.addEventListener("click", (ev) => {
    const btn = ev.target.closest("button[data-lf-input]");
    if (btn) setLocalFolderInputMode(btn.dataset.lfInput);
  });

  const folderInput = document.getElementById("lf-folder-input");
  const fileInput = document.getElementById("lf-file-input");
  const dropzone = document.getElementById("lf-dropzone");

  document.getElementById("btn-lf-pick-folder")?.addEventListener("click", (ev) => {
    ev.stopPropagation();
    folderInput?.click();
  });
  document.getElementById("btn-lf-pick-files")?.addEventListener("click", (ev) => {
    ev.stopPropagation();
    fileInput?.click();
  });
  dropzone?.addEventListener("click", (ev) => {
    if (ev.target.closest("button")) return;
    folderInput?.click();
  });
  dropzone?.addEventListener("dragover", (ev) => {
    ev.preventDefault();
    dropzone.classList.add("dragover");
  });
  dropzone?.addEventListener("dragleave", () => dropzone.classList.remove("dragover"));
  dropzone?.addEventListener("drop", async (ev) => {
    ev.preventDefault();
    dropzone.classList.remove("dragover");
    const items = Array.from(ev.dataTransfer?.items || []);
    const entries = items.map(i => i.webkitGetAsEntry?.()).filter(Boolean);
    if (entries.length > 0 && entries.some(e => e.isDirectory)) {
      const gathered = [];
      for (const e of entries) {
        const chunk = await readDroppedEntryFiles(e);
        gathered.push(...chunk);
      }
      queueLocalFolderFiles(gathered);
      return;
    }
    if (ev.dataTransfer?.files?.length) queueLocalFolderFiles(ev.dataTransfer.files);
  });

  folderInput?.addEventListener("change", (ev) => {
    if (ev.target.files?.length) queueLocalFolderFiles(ev.target.files);
    ev.target.value = "";
  });
  fileInput?.addEventListener("change", (ev) => {
    if (ev.target.files?.length) queueLocalFolderFiles(ev.target.files);
    ev.target.value = "";
  });
  document.getElementById("btn-lf-clear-queue")?.addEventListener("click", () => {
    localFolderQueuedFiles = [];
    localFolderSelectedLabel = "";
    renderLocalFolderQueue();
  });

  document.getElementById("btn-lf-browse-disk")?.addEventListener("click", () => {
    const startPath = (document.getElementById("lf-report-folder")?.value || "").trim();
    openLocalFolderBrowserModal(startPath);
  });
  document.getElementById("btn-folder-browser-close")?.addEventListener("click", closeLocalFolderBrowserModal);
  document.getElementById("btn-folder-browser-cancel")?.addEventListener("click", closeLocalFolderBrowserModal);
  document.getElementById("modal-folder-browser")?.addEventListener("click", (ev) => {
    if (ev.target?.id === "modal-folder-browser") closeLocalFolderBrowserModal();
  });
  document.getElementById("btn-folder-browser-up")?.addEventListener("click", () => {
    if (folderBrowserParentPath) loadLocalFolderBrowserDir(folderBrowserParentPath);
    else loadLocalFolderBrowserDir("");
  });
  document.getElementById("btn-folder-browser-roots")?.addEventListener("click", () => {
    loadLocalFolderBrowserDir("");
  });
  document.getElementById("btn-folder-browser-select")?.addEventListener("click", () => {
    if (!folderBrowserCurrentPath) return;
    const inp = document.getElementById("lf-report-folder");
    if (inp) inp.value = folderBrowserCurrentPath;
    closeLocalFolderBrowserModal();
    showToast(`Selected folder: ${folderBrowserCurrentPath}`);
  });
  document.getElementById("folder-browser-list")?.addEventListener("click", (ev) => {
    const row = ev.target.closest("[data-browse-path]");
    if (row) loadLocalFolderBrowserDir(row.dataset.browsePath);
  });
}

function openLocalFolderBrowserModal(initialPath = "") {
  const modal = document.getElementById("modal-folder-browser");
  if (!modal) return;
  modal.style.display = "flex";
  loadLocalFolderBrowserDir(initialPath || "");
}

function closeLocalFolderBrowserModal() {
  const modal = document.getElementById("modal-folder-browser");
  if (modal) modal.style.display = "none";
}

async function loadLocalFolderBrowserDir(path) {
  const listEl = document.getElementById("folder-browser-list");
  const pathBar = document.getElementById("folder-browser-path-bar");
  const upBtn = document.getElementById("btn-folder-browser-up");
  const selBtn = document.getElementById("btn-folder-browser-select");
  if (!listEl) return;

  listEl.innerHTML = `<div style="padding:18px;font-size:12.5px;color:var(--br-text-muted);"><span class="bm-spin"></span>Loading folders...</div>`;
  try {
    const res = await Api.browseLocalFolders(path);
    folderBrowserCurrentPath = res.currentPath || "";
    folderBrowserParentPath = res.parentPath || null;
    if (pathBar) pathBar.value = folderBrowserCurrentPath || "Drives & Quick Roots";
    if (upBtn) upBtn.disabled = !folderBrowserCurrentPath;
    if (selBtn) selBtn.disabled = !folderBrowserCurrentPath;

    const dirs = Array.isArray(res.directories) ? res.directories : [];
    if (dirs.length === 0) {
      listEl.innerHTML = `<div style="padding:18px;font-size:12.5px;color:var(--br-text-muted);">No visible subfolders in this folder. Click <strong>Select This Folder</strong> to scan <code>${escapeHtml(folderBrowserCurrentPath)}</code>.</div>`;
      return;
    }

    listEl.innerHTML = dirs.map(d => `
      <button type="button" data-browse-path="${escapeHtml(d.fullPath)}" style="width:100%;display:flex;align-items:center;gap:10px;padding:8px 10px;border:0;border-bottom:1px solid var(--br-border-subtle);background:transparent;text-align:left;cursor:pointer;color:var(--br-text);font-size:13px;">
        <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="var(--br-cobalt-text)" stroke-width="2" style="flex-shrink:0;"><path d="M22 19a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h5l2 3h9a2 2 0 0 1 2 2z"/></svg>
        <span style="flex:1;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">${escapeHtml(d.name)}</span>
        <span style="font-size:11px;color:var(--br-text-muted);">Open →</span>
      </button>`).join("");
  } catch (err) {
    if (path) {
      // Fall back safely to drives/roots if a previously typed folder no longer exists.
      return loadLocalFolderBrowserDir("");
    }
    listEl.innerHTML = `<div class="note note-err" style="margin:10px;">${escapeHtml(err.message)}</div>`;
  }
}

async function checkStudioHealthStatus(showSuccessToast = false) {
  const card = document.getElementById("diag-health-card");
  const statusEl = document.getElementById("diag-health-status");
  const detailEl = document.getElementById("diag-health-detail");
  if (!card || !statusEl) return;

  statusEl.textContent = "Checking /health...";
  try {
    const res = await Api.getHealthStatus();
    const healthy = res.ok && !/unhealthy|degraded/i.test(res.status || "");
    card.className = healthy ? "note" : "note note-warn";
    statusEl.textContent = `Server Health: ${res.status} (HTTP ${res.statusCode})`;
    if (detailEl) {
      if (res.details && typeof res.details === "object") {
        const entries = Object.entries(res.details.entries || res.details.checks || {});
        detailEl.textContent = entries.length
          ? entries.map(([k, v]) => `${k}: ${v?.status || v}`).join(" · ")
          : JSON.stringify(res.details);
      } else {
        detailEl.textContent = healthy
          ? "SQLite store, staging file system, and ruleset checks passed."
          : "One or more health probes reported degraded state.";
      }
    }
    if (showSuccessToast) showToast(`Health check: ${res.status}`);
  } catch (err) {
    card.className = "note note-err";
    statusEl.textContent = "Health Check Unreachable";
    if (detailEl) detailEl.textContent = err.message || "Could not reach /health endpoint.";
  }
}

function renderStudioRulesTable() {
  const rulesTbody = document.getElementById("settings-rules-tbody");
  if (!rulesTbody) return;
  const search = (document.getElementById("rules-search-input")?.value || "").trim().toLowerCase();
  const bucketFilter = document.getElementById("rules-bucket-filter")?.value || "all";

  const filtered = studioRulesCache.filter(r => {
    const code = String(r.code || r.Code || r.id || r.Id || "");
    const bucket = String(r.bucket || r.Bucket || r.severity || r.Severity || "Clean");
    const xpath = String(r.xpath || r.Xpath || r.match || r.Match || r.element || "");
    const msg = String(r.message || r.Message || "");
    if (bucketFilter !== "all" && bucket !== bucketFilter) return false;
    if (search && !code.toLowerCase().includes(search) && !xpath.toLowerCase().includes(search) && !msg.toLowerCase().includes(search)) {
      return false;
    }
    return true;
  });

  if (filtered.length === 0) {
    rulesTbody.innerHTML = `<tr><td colspan="5" style="color:var(--br-text-muted);padding:12px;">No matching compatibility rules found.</td></tr>`;
    return;
  }

  rulesTbody.innerHTML = filtered.map(r => {
    const code = r.code || r.Code || r.id || r.Id || "";
    const bucket = r.bucket || r.Bucket || r.severity || r.Severity || "Clean";
    const xpath = r.xpath || r.Xpath || r.match || r.Match || r.element || "";
    const applies = Array.isArray(r.appliesTo) && r.appliesTo.length ? r.appliesTo.join(", ") : "RDL";
    const msg = r.message || r.Message || "";
    const articleUrl = typeof sanitizeExternalUrl === "function" ? sanitizeExternalUrl(r.article || r.Article || "") : "";
    const pillCls = bucket === "Blocked" ? "fail" : bucket === "NeedsReview" ? "warn" : bucket === "AutoFixed" ? "info" : "ok";

    return `
      <tr>
        <td><code>${escapeHtml(code)}</code></td>
        <td><span class="pill ${pillCls}">${escapeHtml(bucket)}</span></td>
        <td><div style="font-size:11px;color:var(--br-text-muted);margin-bottom:2px;">${escapeHtml(applies)}</div><code style="font-size:11px;">${escapeHtml(xpath || "Engine semantic check")}</code></td>
        <td style="font-size:12.5px;color:var(--br-text-secondary);">${escapeHtml(msg)}</td>
        <td>${articleUrl ? `<a href="${escapeHtml(articleUrl)}" target="_blank" rel="noopener noreferrer" style="font-size:12px;font-weight:600;color:var(--br-cobalt-text);white-space:nowrap;">KB Docs ↗</a>` : `<span style="color:var(--br-text-subtle);">—</span>`}</td>
      </tr>`;
  }).join("");
}

document.addEventListener("keydown", (event) => {
  if (event.key !== "Escape") return;
  const topModalIds = [
    "modal-app-dialog",
    "modal-visual-compare",
    "modal-interactive-viewer",
    "modal-interactive-designer",
    "modal-rdl-diff",
    "modal-render-logs",
    "modal-snapshot-zoom",
    "modal-confirm-rescan",
    "modal-delete-reports",
  ];
  const hasTopOverlay = topModalIds.some(id => {
    const el = document.getElementById(id);
    return el && el.style.display && el.style.display !== "none";
  });
  if (hasTopOverlay) return;

  const settingsModal = document.getElementById("modal-settings-utilities");
  if (settingsModal && settingsModal.style.display && settingsModal.style.display !== "none") {
    closeSettingsModal();
    return;
  }
  if (typeof closeDataSourcesDrawer === "function") {
    closeDataSourcesDrawer();
  }
  if (typeof closeCrystalSetupDrawer === "function") {
    closeCrystalSetupDrawer();
  }
});

function prefillLocalFolderDemo() {
  setLocalFolderInputMode("path");
  const root = (document.getElementById("lf-report-folder").value || "").trim();
  const base = root ? root.replace(/[\\/]+(Reports)?[\\/]*$/i, "") : "C:\\SSRS_Export";

  document.getElementById("lf-report-folder").value = `${base}\\Reports`;
  document.getElementById("lf-ds-folder").value = `${base}\\Datasources`;
  document.getElementById("lf-dset-folder").value = `${base}\\Datasets`;
  document.getElementById("lf-backup-folder").value = `${base}\\Backup`;
  document.getElementById("lf-log-folder").value = `${base}\\logs`;
  showToast(`Filled the standard export layout under ${base}. Edit the paths to match your export.`);
}

async function scanAndAssessLocalFolder() {
  if (!currentRun) return;

  const isUploadMode = localFolderInputMode === "upload";
  if (isUploadMode) {
    if (localFolderQueuedFiles.length === 0) {
      showToast("Select a folder (or switch to Folder Path to browse disk).", true);
      document.getElementById("lf-folder-input")?.click();
      return;
    }
  } else if (!validateRequiredInput("lf-report-folder", "Enter or browse to the root export folder containing .rdl files.")) {
    return;
  }

  const reportFolder = (document.getElementById("lf-report-folder")?.value || "").trim();
  const dataSourceFolder = (document.getElementById("lf-ds-folder")?.value || "").trim() || null;
  const dataSetFolder = (document.getElementById("lf-dset-folder")?.value || "").trim() || null;
  const btn = document.getElementById("btn-start-lf");

  try {
    const existingPoll = await Api.pollState(currentRun.id);
    if (existingPoll && existingPoll.itemsTotal > 0) {
      const confirmed = await confirmRescanModal(existingPoll);
      if (!confirmed) return;

      await Api.abandonRun(currentRun.id);
      currentRun = await Api.createOrGetRun("Local .RDL Folder", "", true, "LocalRdlFolder");
      resetLocalRunState();
    }

    // Preserve optional destination credentials entered on Step 1 for Step 3 publish.
    const destUrl = (document.getElementById("conn-dest-url")?.value || "").trim();
    const destMode = document.getElementById("conn-dest-auth-mode")?.value || "credentials";
    const destEmail = (document.getElementById("conn-dest-email")?.value || "").trim();
    const destPass = document.getElementById("conn-dest-pass")?.value || "";
    const destToken = (document.getElementById("conn-dest-token")?.value || "").trim();
    if (destUrl && !currentRun.destinationServerUrl
      && ((destMode === "credentials" && destEmail && destPass) || (destMode === "token" && destToken))) {
      try {
        await Api.testDestinationConnection(
          currentRun.id,
          destUrl,
          destMode === "credentials" ? destEmail : null,
          destMode === "credentials" ? destPass : null,
          destMode === "token" ? destToken : null
        );
      } catch {
        // Non-blocking during Step 1 scan; operator can verify Target connection again in Step 3.
      }
    }

    const label = isUploadMode ? (localFolderSelectedLabel || "Selected Folder") : reportFolder;
    const res = await withButtonProgress(
      btn,
      "Scanning Folder...",
      "Scanning Local .RDL Folder",
      async () => {
        if (isUploadMode) {
          const formData = new FormData();
          formData.append("sourceLabel", label);
          localFolderQueuedFiles.forEach(item => {
            formData.append("files", item.file, item.file.name);
            formData.append("relativePaths", item.rel);
          });
          return Api.uploadLocalFolderFiles(currentRun.id, formData);
        }
        return Api.discoverLocalFolder(currentRun.id, {
          reportFolder,
          dataSourceFolder,
          dataSetFolder,
          recursive: true
        });
      },
      `Scanning ${label} and evaluating compatibility rules...`
    );

    const active = await Api.getActiveRun();
    if (active) currentRun = active;

    await refreshConnectionsState();
    await refreshLibraryState();
    await refreshDashboardState();

    const invalidNote = res?.invalidFiles?.length
      ? ` (${res.invalidFiles.length} invalid XML file(s) skipped)`
      : "";
    showToast(`Scanned ${res?.discoveredReports || 0} report(s) into Step 2${invalidNote}.`);
    switchTab("assess");
  } catch (err) {
    const lfPill = document.getElementById("lf-status-pill");
    if (lfPill) {
      lfPill.className = "pill fail";
      lfPill.textContent = "Scan failed";
    }
    showToast("Local folder scan error: " + (err?.message || "Unknown error"));
  }
}

async function executeLocalFolderMigration() {
  if (!validateRequiredInput("lf-report-folder", "Enter the root export folder containing .rdl files.")) return;
  if (!validateRequiredInput("conn-dest-url", "Enter your Target Bold Reports Server URL on the right.")) return;

  const sharedUrl = (document.getElementById("conn-dest-url")?.value || "").trim();
  const sharedMode = document.getElementById("conn-dest-auth-mode")?.value || "credentials";
  const sharedUser = (document.getElementById("conn-dest-email")?.value || "").trim();
  const sharedPass = document.getElementById("conn-dest-pass")?.value || "";
  const sharedToken = (document.getElementById("conn-dest-token")?.value || "").trim();

  const lfAuthMode = document.getElementById("lf-auth-mode")?.value || "creds";
  const lfUser = (document.getElementById("lf-user")?.value || "").trim();
  const lfPass = document.getElementById("lf-pass")?.value || "";
  const lfToken = (document.getElementById("lf-token")?.value || "").trim();

  const useOverrideCreds = (lfAuthMode === "creds" && (lfUser || lfPass)) || (lfAuthMode === "token" && lfToken);
  const username = useOverrideCreds
    ? (lfAuthMode === "creds" ? lfUser : null)
    : (sharedMode === "credentials" ? sharedUser : null);
  const password = useOverrideCreds
    ? (lfAuthMode === "creds" ? lfPass : null)
    : (sharedMode === "credentials" ? sharedPass : null);
  const bearerToken = useOverrideCreds
    ? (lfAuthMode === "token" ? lfToken : null)
    : (sharedMode === "token" ? sharedToken : null);

  const request = {
    serverUrl: sharedUrl,
    tenantId: document.getElementById("lf-tenant-id").value,
    username,
    password,
    bearerToken,
    reportFolder: document.getElementById("lf-report-folder").value,
    dataSourceFolder: document.getElementById("lf-ds-folder").value,
    dataSetFolder: document.getElementById("lf-dset-folder").value,
    backupFolder: document.getElementById("lf-backup-folder").value,
    logFolder: document.getElementById("lf-log-folder").value,
    targetDataSourceName: document.getElementById("lf-target-ds").value,
    exportStructuredLayout: document.getElementById("lf-export-layout").checked
  };

  const resultsCard = document.getElementById("lf-results-card");
  resultsCard.style.display = "block";
  document.getElementById("lf-status-summary").innerText = "Executing migration engine: scanning folders, resolving categories, and uploading...";

  const logBox = document.getElementById("lf-log-box");
  logBox.innerText = "Starting engine...\n";

  const logTimer = setInterval(async () => {
    const logs = await Api.getLocalFolderLogs();
    if (logs && logs.length > 0) {
      logBox.innerHTML = logs.map(l => {
        if (typeof l === 'string') return `<div class="log-line">${escapeHtml(l)}</div>`;
        const timeStr = l.timestamp ? new Date(l.timestamp).toLocaleTimeString() : "";
        return `<div class="log-line"><span class="log-ts">[${timeStr}]</span> ${escapeHtml(l.message || JSON.stringify(l))}</div>`;
      }).join("");
      logBox.scrollTop = logBox.scrollHeight;
    }
  }, 1000);

  await withButtonProgress("btn-start-lf", "Migrating Folders...", "Executing Local Folder Migration", async () => {
    try {
      const res = await Api.runLocalFolderMigration(request);
      clearInterval(logTimer);

      document.getElementById("lf-status-summary").innerText = res.message;
      const lfPill = document.getElementById("lf-status-pill");
      if (lfPill) {
        lfPill.className = res.success === false ? "pill warn" : "pill ok";
        lfPill.innerText = `${res.migratedReports || 0} / ${res.totalReports || 0} Uploaded`;
      }
      document.getElementById("lf-rep-stat").innerText = `${res.migratedReports} / ${res.totalReports}`;
      document.getElementById("lf-ds-stat").innerText = `${res.migratedDataSources} / ${res.totalDataSources}`;
      document.getElementById("lf-dset-stat").innerText = `${res.migratedDataSets} / ${res.totalDataSets}`;

      if (res.logs && res.logs.length > 0) {
        logBox.innerHTML = res.logs.map(l => {
          if (typeof l === 'string') return `<div class="log-line">${escapeHtml(l)}</div>`;
          const timeStr = l.timestamp ? new Date(l.timestamp).toLocaleTimeString() : "";
          return `<div class="log-line"><span class="log-ts">[${timeStr}]</span> ${escapeHtml(l.message || JSON.stringify(l))}</div>`;
        }).join("");
        logBox.scrollTop = logBox.scrollHeight;
      }

      const linksDiv = document.getElementById("lf-download-links");
      linksDiv.innerHTML = `
        <span class="pill ok" style="padding:6px 12px;">Migration Completed</span>
        ${res.resultCsvPath ? `<span class="pill" style="background:var(--br-surface-hover);border:1px solid var(--br-border-strong);">CSV Summary: ${escapeHtml(res.resultCsvPath)}</span>` : ""}
        ${res.summaryMarkdownPath ? `<span class="pill" style="background:var(--br-surface-hover);border:1px solid var(--br-border-strong);">Markdown Summary: ${escapeHtml(res.summaryMarkdownPath)}</span>` : ""}
      `;

      showToast("Local folder migration completed successfully.");
    } catch (err) {
      clearInterval(logTimer);
      document.getElementById("lf-status-summary").innerText = `Migration failed: ${err.message}`;
      showToast(`Error: ${err.message}`);
    }
  }, "Scanning local .rdl/.rsds/.rsd folders and uploading to Bold Reports...");
}


async function loadSettingsView() {
  try {
    const s = await Api.getSettings();
    const set = (id, val) => {
      const el = document.getElementById(id);
      if (el && val !== undefined && val !== null) el.value = val;
    };
    // MigrationSettings serializes with dotted names (see JsonPropertyName attributes).
    set("setting-data-threshold", s["Validation.DataAccuracyThreshold"]);
    set("setting-extract-parallel", s["Extraction.MaxParallel"]);
    set("setting-upload-parallel", s["Upload.MaxParallel"]);
    set("setting-conflict-policy", s["Upload.ConflictPolicy"] || "Skip");
    set("setting-row-limit", s["Validation.SampleRowLimit"]);
    set("setting-shim-path", s["UrlShim.ListenPath"] || "/ReportServer");
    set("setting-preferred-api", s["Extraction.PreferredApi"] || "Auto");

    const delStaging = document.getElementById("setting-delete-staging");
    if (delStaging && s["Staging.DeleteOnClose"] !== undefined) delStaging.checked = !!s["Staging.DeleteOnClose"];

    const untrustedSql = document.getElementById("setting-allow-untrusted-sql");
    if (untrustedSql && s["Preview.AllowUntrustedSqlCert"] !== undefined) untrustedSql.checked = !!s["Preview.AllowUntrustedSqlCert"];

    const shim = document.getElementById("setting-shim-enabled");
    if (shim && s["UrlShim.Enabled"] !== undefined) shim.checked = !!s["UrlShim.Enabled"];

    // Crystal Reports (.rpt) Conversion Defaults
    set("setting-conv-parallel", s["Conversion.MaxParallel"]);
    set("setting-conv-timeout", s["Conversion.TimeoutSeconds"]);
    set("setting-conv-designer-mode", s["Conversion.DesignerMode"] || "auto");
    set("setting-conv-marker-style", s["Conversion.MarkerStyle"] || "Visible");
    set("setting-conv-accept-rate", s["Conversion.AcceptRate"]);
    set("setting-conv-design-target", s["Conversion.DesignTarget"]);
    set("setting-conv-design-image-match", s["Conversion.DesignImageMatch"]);
    set("setting-conv-preview-match", s["Conversion.PreviewMatch"]);
    set("setting-conv-evidence", s["Conversion.Evidence"] || "full");
    set("setting-conv-budget-mb", s["Conversion.PerReportBudgetMb"]);
    set("setting-conv-ai-attempts", s["Conversion.AiAttempts"]);
    set("setting-conv-ai-budget", s["Conversion.AiBudgetSeconds"]);

    const convKeep = document.getElementById("setting-conv-keep-evidence");
    if (convKeep && s["Conversion.KeepEvidence"] !== undefined) convKeep.checked = !!s["Conversion.KeepEvidence"];

    const convAi = document.getElementById("setting-conv-ai-enabled");
    if (convAi && s["Conversion.AiEnabled"] !== undefined) convAi.checked = !!s["Conversion.AiEnabled"];

    const rulesTbody = document.getElementById("settings-rules-tbody");
    if (rulesTbody) {
      const rulesRes = await Api.getRules();
      const rules = rulesRes?.rules || rulesRes?.Rules || [];
      studioRulesCache = rules;
      const badgeEl = document.getElementById("rules-count-badge");
      const totalEl = document.getElementById("rules-total-label");
      if (badgeEl) badgeEl.textContent = String(rules.length);
      if (totalEl) totalEl.textContent = String(rules.length);
      renderStudioRulesTable();
    }
  } catch (err) {
    showToast("Could not load settings: " + err.message);
  }
}

async function saveSettings() {
  const num = (id, fallback) => {
    const el = document.getElementById(id);
    const v = el ? parseFloat(el.value) : NaN;
    return Number.isFinite(v) ? v : fallback;
  };

  await withButtonProgress("btn-save-settings", "Saving...", "Saving Migration Settings", async () => {
    try {
      const current = (await Api.getSettings().catch(() => null)) || {};
      const payload = {
        ...current,
        "Validation.DataAccuracyThreshold": num("setting-data-threshold", 99.5),
        "Validation.SampleRowLimit": Math.round(num("setting-row-limit", 10000)),
        "Extraction.MaxParallel": Math.round(num("setting-extract-parallel", 4)),
        "Extraction.PreferredApi": document.getElementById("setting-preferred-api")?.value || "Auto",
        "Upload.MaxParallel": Math.round(num("setting-upload-parallel", 4)),
        "Upload.ConflictPolicy": document.getElementById("setting-conflict-policy")?.value || "Skip",
        "Staging.DeleteOnClose": document.getElementById("setting-delete-staging")?.checked ?? true,
        "Preview.AllowUntrustedSqlCert": document.getElementById("setting-allow-untrusted-sql")?.checked ?? false,
        "UrlShim.Enabled": document.getElementById("setting-shim-enabled")?.checked ?? false,
        "UrlShim.ListenPath": (document.getElementById("setting-shim-path")?.value || "/ReportServer").trim() || "/ReportServer",
        "Conversion.MaxParallel": Math.round(num("setting-conv-parallel", 0)),
        "Conversion.PerReportBudgetMb": Math.round(num("setting-conv-budget-mb", 1600)),
        "Conversion.TimeoutSeconds": Math.round(num("setting-conv-timeout", 600)),
        "Conversion.DesignerMode": document.getElementById("setting-conv-designer-mode")?.value || "auto",
        "Conversion.KeepEvidence": document.getElementById("setting-conv-keep-evidence")?.checked ?? true,
        "Conversion.MarkerStyle": document.getElementById("setting-conv-marker-style")?.value || "Visible",
        "Conversion.AcceptRate": Math.round(num("setting-conv-accept-rate", 95)),
        "Conversion.DesignTarget": Math.round(num("setting-conv-design-target", 98)),
        "Conversion.DesignImageMatch": num("setting-conv-design-image-match", 0.96),
        "Conversion.PreviewMatch": num("setting-conv-preview-match", 0.75),
        "Conversion.AiEnabled": document.getElementById("setting-conv-ai-enabled")?.checked ?? false,
        "Conversion.Evidence": document.getElementById("setting-conv-evidence")?.value || "full",
        "Conversion.AiAttempts": Math.round(num("setting-conv-ai-attempts", 3)),
        "Conversion.AiBudgetSeconds": Math.round(num("setting-conv-ai-budget", 900))
      };

      await Api.updateSettings(payload);
      const trustCb = document.getElementById("conn-ds-trust-cert");
      if (trustCb) trustCb.checked = !!payload["Preview.AllowUntrustedSqlCert"];
      if (typeof syncCrystalOptionDefaultsFromSettings === "function") {
        syncCrystalOptionDefaultsFromSettings(payload);
      }
      showToast("Settings saved. New thresholds apply to the next validation or conversion pass.");
      await loadSettingsView();
    } catch (err) {
      showToast("Save failed: " + err.message, true);
    }
  });
}

async function handleLandingFileScan(event) {
  const file = event.target.files[0];
  if (!file) return;

  const resultsDiv = document.getElementById("landing-scan-results");
  resultsDiv.style.display = "block";
  resultsDiv.innerHTML = `<div class="card" style="padding:16px;"><span class="bm-spin"></span><strong>Analyzing ${escapeHtml(file.name)}...</strong></div>`;
  beginActivity("landing-scan", "Scanning RDL File", `Analyzing ${file.name}...`, null);

  try {
    const formData = new FormData();
    formData.append("file", file);
    const data = await Api.scanFile(formData);

    let badgeClass = "pill ok";
    if (data.bucket === "NeedsReview") badgeClass = "pill warn";
    if (data.bucket === "Blocked") badgeClass = "pill fail";

    resultsDiv.innerHTML = `
      <div class="card" style="padding:16px;">
        <div style="display:flex;justify-content:space-between;align-items:center;">
          <div>
            <strong>${escapeHtml(data.fileName)}</strong>
            <span style="color:var(--br-text-muted);font-size:12px;margin-left:8px;">Schema: ${escapeHtml(data.schemaVersion)}</span>
          </div>
          <span class="${badgeClass}">${escapeHtml(data.bucket)}</span>
        </div>
        <p style="margin:8px 0 0;font-size:13px;color:var(--br-text-secondary);">${escapeHtml(data.message)}</p>
      </div>
    `;
  } catch (err) {
    resultsDiv.innerHTML = `<div class="card" style="padding:16px;color:var(--br-danger);">Scan failed: ${escapeHtml(err.message)}</div>`;
  } finally {
    endActivity("landing-scan");
  }
}

// -----------------------------------------------------------------------------
// Poller & Helpers
// -----------------------------------------------------------------------------
