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
  const validTabs = ["tuning", "crystal", "ai", "remap", "rules", "cleanup"];
  const activeTab = validTabs.includes(tab) ? tab : "tuning";

  validTabs.forEach(t => {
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
  }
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
  if (!validateRequiredInput("lf-report-folder", "Enter the root export folder containing .rdl files.")) return;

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

    // Preserve optional destination credentials entered on the right-hand card for Step 3 publish.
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

    const res = await withButtonProgress(
      btn,
      "Scanning Folder...",
      "Scanning Local .RDL Folder",
      async () => Api.discoverLocalFolder(currentRun.id, {
        reportFolder,
        dataSourceFolder,
        dataSetFolder,
        recursive: true
      }),
      `Scanning ${reportFolder} and evaluating compatibility rules...`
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
      rulesTbody.innerHTML = rules.length > 0
        ? rules.map(r => `
            <tr>
              <td><code>${escapeHtml(r.id || r.Id)}</code></td>
              <td><span class="pill ${(r.severity || r.Severity) === "Blocked" ? "fail" : "warn"}">${escapeHtml(r.severity || r.Severity || "Info")}</span></td>
              <td><code>${escapeHtml(r.match || r.Match || r.element || "")}</code></td>
              <td style="font-size:12.5px;color:var(--br-text-secondary);">${escapeHtml(r.message || r.Message || "")}</td>
            </tr>`).join("")
        : `<tr><td colspan="4" style="color:var(--br-text-muted);padding:12px;">No compatibility rules found.</td></tr>`;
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
