// Bold Reports Migrate — Step 3: Batch Upload Pipeline & Cutover

function syncPublishPolicyPills(policy) {
  const val = policy || "Skip";
  const sel = document.getElementById("upload-conflict-policy");
  if (sel) sel.value = val;
  const pills = document.getElementById("publish-policy-pills");
  if (pills) {
    pills.querySelectorAll(".seg-btn[data-policy]").forEach(b => {
      b.classList.toggle("active", b.dataset.policy === val);
    });
  }
}

function bindStep3PublishControls() {
  if (document.body.dataset.step3PublishBound === "1") return;
  document.body.dataset.step3PublishBound = "1";

  document.getElementById("publish-policy-pills")?.addEventListener("click", (ev) => {
    const btn = ev.target.closest(".seg-btn[data-policy]");
    if (btn) syncPublishPolicyPills(btn.dataset.policy);
  });
  document.getElementById("upload-conflict-policy")?.addEventListener("change", (ev) => {
    syncPublishPolicyPills(ev.target.value);
  });

  document.getElementById("btn-publish-verify-deps")?.addEventListener("click", async () => {
    switchTab("assess");
    if (typeof runDependencyVerification === "function") await runDependencyVerification();
  });
  document.getElementById("btn-upload-dryrun")?.addEventListener("click", runUploadDryRun);
  document.getElementById("btn-start-migration-tab")?.addEventListener("click", startBatchUpload);
  document.getElementById("btn-pause-migration")?.addEventListener("click", togglePauseMigration);
  document.getElementById("btn-retry-failed")?.addEventListener("click", retryFailedItems);
  document.getElementById("btn-toggle-exec-details")?.addEventListener("click", (ev) => {
    togglePublishPanel("publish-exec-details", ev.currentTarget);
  });
  document.getElementById("btn-clear-live-log")?.addEventListener("click", clearLiveLogViewer);
  document.getElementById("btn-refresh-server-reports")?.addEventListener("click", () => {
    if (typeof loadServerUploadedReports === "function") loadServerUploadedReports();
  });
  document.getElementById("btn-recheck-upload-outcome")?.addEventListener("click", () => {
    if (typeof loadUploadOutcome === "function") loadUploadOutcome();
  });
  document.getElementById("btn-toggle-gates")?.addEventListener("click", (ev) => {
    togglePublishPanel("publish-gates-drawer", ev.currentTarget);
  });
  document.getElementById("setting-shim-enabled")?.addEventListener("change", (ev) => {
    toggleCutoverShim(!!ev.target.checked);
  });
  document.getElementById("btn-delta-sync")?.addEventListener("click", runDeltaSyncAction);
  document.getElementById("btn-confirm-cutover")?.addEventListener("click", handleConfirmCutover);
  document.getElementById("btn-publish-back")?.addEventListener("click", () => switchTab("assess"));
  document.getElementById("btn-download-html-report")?.addEventListener("click", () => downloadReportPdf("html"));
  document.getElementById("btn-download-txt-report")?.addEventListener("click", () => downloadReportPdf("txt"));
  document.getElementById("btn-download-support-bundle")?.addEventListener("click", downloadSupportBundle);
}

document.addEventListener("DOMContentLoaded", bindStep3PublishControls);

async function refreshMigrationState(knownPoll) {
  bindStep3PublishControls();
  if (!currentRun) return;
  syncPublishPolicyPills(document.getElementById("upload-conflict-policy")?.value || "Skip");
  // Crystal, PowerPoint and Word runs all publish from converted RDL: they share the
  // conversion export package and have no SSRS shim or delta sync to offer.
  const convertedRun = isConvertedRun();
  const conversionExports = document.getElementById("crystal-publish-exports");
  if (conversionExports) {
    conversionExports.style.display = convertedRun ? "grid" : "none";
  }
  const shimWrap = document.getElementById("cutover-ssrs-shim-wrap");
  const deltaBtn = document.getElementById("btn-delta-sync");
  const cutoverTitle = document.getElementById("cutover-strip-title");
  if (shimWrap) shimWrap.style.display = convertedRun ? "none" : "flex";
  if (deltaBtn) deltaBtn.style.display = convertedRun ? "none" : "inline-flex";
  if (cutoverTitle) {
    cutoverTitle.textContent = convertedRun
      ? "Production Cutover & Export Packages"
      : "URL Compatibility Shim & Cutover Sign-Off";
  }
  try {
    const poll = knownPoll || await Api.pollState(currentRun.id);
    if (poll) {
      // Discovered counts only — a zero means nothing of that type was found,
      // which must not be masked by a placeholder number.
      const folders = poll.foldersCount || 0;
      const datasources = poll.datasourcesCount || 0;
      const datasets = poll.datasetsCount || 0;
      const repsTotal = poll.reportsTotal || 0;
      const repsUploaded = poll.reportsUploaded || 0;

      const pluralNoun = (n, one, many) => (n === 1 ? one : many);
      const fCountEl = document.getElementById("stage-folders-label");
      const dsCountEl = document.getElementById("stage-ds-label");
      const dsetCountEl = document.getElementById("stage-dset-label");
      if (fCountEl) fCountEl.innerText = pluralNoun(folders, "Category", "Categories");
      if (dsCountEl) dsCountEl.innerText = pluralNoun(datasources, "Data Source", "Data Sources");
      if (dsetCountEl) dsetCountEl.innerText = pluralNoun(datasets, "Shared Dataset", "Shared Datasets");

      document.getElementById("stage-folders-count").innerText = folders;
      document.getElementById("stage-ds-count").innerText = datasources;
      document.getElementById("stage-dset-count").innerText = datasets;
      document.getElementById("stage-rep-count").innerText = `${repsUploaded} / ${repsTotal}`;

      // Progress tracks reports, the only stage whose completion is actually recorded.
      const progressPct = repsTotal > 0 ? Math.min(100, Math.round((repsUploaded / repsTotal) * 100)) : 0;

      const footerInfo = document.getElementById("migration-footer-info");
      if (footerInfo) {
        const itemsTotal = poll.itemsTotal || 0;
        footerInfo.innerText = itemsTotal > 0
          ? `${repsUploaded} of ${repsTotal} reports uploaded (${itemsTotal} catalog items discovered).`
          : "Nothing discovered yet. Complete Step 1: Source & Target first.";
      }

      // Mark the non-report stages honestly: they are only "done" if there was
      // something to upload and it completed.
      setStagePill("stage-folders-pill", folders, poll.status, "folders");
      setStagePill("stage-ds-pill", datasources, poll.status, "datasources");
      setStagePill("stage-dset-pill", datasets, poll.status, "datasets");
      queueMicrotask(() => {
        [
          ["stage-folders-pill", "stage-box-folders", folders],
          ["stage-ds-pill", "stage-box-ds", datasources],
          ["stage-dset-pill", "stage-box-dset", datasets],
          ["stage-rep-pill", "stage-box-rep", repsTotal],
        ].forEach(([pillId, boxId, cnt]) => {
          const pill = document.getElementById(pillId);
          const box = document.getElementById(boxId);
          if (!pill || !box) return;
          box.classList.toggle("done", pill.classList.contains("ok"));
          box.classList.toggle("running", pill.classList.contains("run"));
          box.classList.toggle("is-na", cnt === 0);
        });
      });

      const bar = document.getElementById("migration-progress-bar");
      const pctSpan = document.getElementById("migration-progress-pct");
      if (bar) bar.style.width = `${progressPct}%`;
      if (pctSpan) pctSpan.innerText = `${progressPct}%`;

      const repPill = document.getElementById("stage-rep-pill");
      if (repPill) {
        if (poll.status === "Uploading") {
          repPill.className = "pill run";
          repPill.innerText = "Uploading";
        } else if (repsTotal > 0 && repsUploaded === repsTotal) {
          repPill.className = "pill ok";
          repPill.innerText = "Completed";
        } else if (repsUploaded > 0) {
          repPill.className = "pill warn";
          repPill.innerText = `${repsUploaded} of ${repsTotal}`;
        } else {
          repPill.className = "pill";
          repPill.innerText = repsTotal > 0 ? "Ready" : "Nothing discovered";
        }
      }
      const startBtn = document.getElementById("btn-start-migration-tab");
      const pauseBtn = document.getElementById("btn-pause-migration");
      const retryBtn = document.getElementById("btn-retry-failed");
      if (pauseBtn) pauseBtn.style.display = poll.status === "Uploading" ? "inline-flex" : "none";
      if (retryBtn) retryBtn.style.display = (poll.reportsFailed || 0) > 0 ? "inline-flex" : "none";
      if (poll.status === "Uploading") {
        setButtonLoading(startBtn, true, `Uploading (${repsUploaded}/${repsTotal})...`);
      } else {
        setButtonLoading(startBtn, false);
        if (startBtn) startBtn.innerText = repsTotal > 0 && repsUploaded === repsTotal ? "↻ Re-run Upload" : "Start Upload";
      }
      if (retryBtn && (poll.reportsFailed || 0) > 0) {
        retryBtn.innerText = `↻ Retry ${poll.reportsFailed} Failed`;
      }
      window.__lastUploadPoll = poll;
      syncStep3ScenarioHighlight();
    }

    const logs = await Api.getLiveLog(currentRun.id);
    if (logs && logs.length > 0) {
      const logBox = document.getElementById("migration-live-log-box");
      // Cap at the last 40 lines, as the Crystal and Office log panes already do. This one
      // rebuilt every line of the whole log through innerHTML every 2 seconds, so a long run
      // re-parsed thousands of lines twice a second.
      logBox.innerHTML = logs.slice(-40).map(l => {
        if (typeof l === 'string') return `<div class="log-line">${escapeHtml(l)}</div>`;
        const timeStr = l.timestamp ? new Date(l.timestamp).toLocaleTimeString() : "";
        const lvl = (l.level || "INFO").toUpperCase();
        let lvlClass = "";
        if (lvl.includes("ERR")) lvlClass = " is-err";
        else if (lvl.includes("WARN")) lvlClass = " is-warn";
        else if (lvl.includes("INFO")) lvlClass = " is-info";
        const code = l.eventCode ? `[${escapeHtml(l.eventCode)}] ` : "";
        const msg = l.message || "";
        return `<div class="log-line">
          <span class="log-ts">[${escapeHtml(timeStr)}]</span>
          <span class="log-lvl${lvlClass}">[${escapeHtml(lvl)}]</span> 
          <span class="log-code">${code}</span>
          <span class="log-msg">${escapeHtml(msg)}</span>
        </div>`;
      }).join("");
      logBox.scrollTop = logBox.scrollHeight;
    }
    await loadServerUploadedReports();
    if (poll && window.__lastCutoverPollStatus !== poll.status) {
      window.__lastCutoverPollStatus = poll.status;
      if (["Uploaded", "CutOver", "Failed"].includes(poll.status)) {
        await refreshCutoverState();
      }
    }
  } catch { }
}

async function startBatchUpload() {
  if (!currentRun) return;
  const execDrawer = document.getElementById("publish-exec-details");
  if (execDrawer) execDrawer.style.display = "block";
  const btn = document.getElementById("btn-start-migration-tab");
  const conflictPolicy = document.getElementById("upload-conflict-policy")?.value || "Skip";
  setButtonLoading(btn, true, "Starting Upload...");
  beginActivity("upload-pipeline", "Batch Upload Pipeline Running", `Uploading with '${conflictPolicy}' conflict policy...`, 5);
  showToast(`Starting 4-stage dependency upload (${conflictPolicy} on conflict)...`);
  try {
    await Api.startUpload(currentRun.id, null, conflictPolicy);
    showToast("Upload pipeline actively executing.");
    await refreshMigrationState();
  } catch (err) {
    endActivity("upload-pipeline");
    setButtonLoading(btn, false);
    showToast("Upload error: " + err.message);
  }
}

async function runUploadDryRun() {
  if (!currentRun) return;
  const box = document.getElementById("upload-dryrun-box");
  const conflictPolicy = document.getElementById("upload-conflict-policy")?.value || "Skip";

  await withButtonProgress(
    "btn-upload-dryrun",
    "Scanning Destination...",
    "Running Upload Conflict Dry-Run",
    async () => {
      try {
        const plan = await Api.dryRunUpload(currentRun.id, conflictPolicy);
        window.__dryRunCompletedRunId = currentRun.id;
        syncStep3ScenarioHighlight();
        if (!box) return;
        box.style.display = "block";
        if (plan.message && !plan.items) {
          box.innerHTML = `<span style="color:var(--br-danger-text);font-size:12.5px;">${escapeHtml(plan.message)}</span>`;
          return;
        }
        const items = plan.items || [];
        box.innerHTML = `
          <div style="display:flex;gap:8px;flex-wrap:wrap;margin-bottom:10px;">
            <span class="pill ok">Create: ${plan.createCount || 0}</span>
            <span class="pill">Skip: ${plan.skipCount || 0}</span>
            <span class="pill warn">Overwrite: ${plan.overwriteCount || 0}</span>
            <span class="pill warn">Rename: ${plan.renameCount || 0}</span>
            <span class="pill ${plan.blockedCount > 0 ? "fail" : ""}">Blocked / Not Ready: ${plan.blockedCount || 0}</span>
          </div>
          ${items.length === 0
            ? `<div style="font-size:12.5px;color:var(--br-text-muted);">No staged items in this run.</div>`
            : `<div class="table-scroll" style="max-height:220px;">
                <table>
                  <thead><tr><th>Stage</th><th>Type</th><th>Source Name</th><th>Planned Action</th><th>Destination Name</th><th>Note</th></tr></thead>
                  <tbody>
                    ${items.map(p => {
                      const cls = p.action === "Create" ? "ok" : p.action === "Blocked" ? "fail" : (p.action === "Overwrite" || p.action === "Rename") ? "warn" : "";
                      return `
                        <tr>
                          <td>${p.stage}</td>
                          <td>${escapeHtml(p.itemType)}</td>
                          <td><strong>${escapeHtml(p.sourceName)}</strong></td>
                          <td><span class="pill ${cls}" style="font-size:11px;">${escapeHtml(p.action)}</span></td>
                          <td style="font-family:var(--br-font-mono);font-size:11.5px;">${escapeHtml(p.targetName)}</td>
                          <td style="font-size:11.5px;color:var(--br-text-muted);">${escapeHtml(p.note || "")}</td>
                        </tr>`;
                    }).join("")}
                  </tbody>
                </table>
              </div>`}`;
      } catch (err) {
        if (box) {
          box.style.display = "block";
          box.innerHTML = `<span style="color:var(--br-danger-text);font-size:12.5px;">Dry-run failed: ${escapeHtml(err.message)}</span>`;
        }
        showToast("Dry-run failed: " + err.message);
      }
    },
    `Comparing local items against Bold Reports destination (${conflictPolicy})...`
  );
}

async function retryFailedItems() {
  if (!currentRun) return;
  await withButtonProgress(
    "btn-retry-failed",
    "Retrying...",
    "Retrying Failed Pipeline Items",
    async () => {
      await Api.retryFailed(currentRun.id);
      await refreshMigrationState();
      showToast("Retry triggered for failed items.");
    },
    "Resetting failed upload/validation states and re-queuing..."
  );
}

async function togglePauseMigration() {
  if (!currentRun) return;
  const btn = document.getElementById("btn-pause-migration");
  if (!isPaused) {
    await withButtonProgress(btn, "Pausing...", "Pausing Upload Pipeline", async () => {
      await Api.startUpload(currentRun.id, "pause");
      isPaused = true;
      showToast("Upload execution paused.");
    });
    if (btn) btn.innerText = "Resume";
  } else {
    await withButtonProgress(btn, "Resuming...", "Resuming Upload Pipeline", async () => {
      await Api.startUpload(currentRun.id, "resume");
      isPaused = false;
      showToast("Upload execution resumed.");
    });
    if (btn) btn.innerText = "Pause";
  }
}

// A stage with nothing to upload is "None", not "Ready" or "Completed".
function setStagePill(elId, count, status, stageKind = "") {
  const el = document.getElementById(elId);
  if (!el) return;
  if (count === 0) {
    el.className = "pill";
    el.innerText = isConvertedRun()
      ? (stageKind === "datasets" || stageKind === "datasources" ? "Embedded" : "Auto")
      : "None";
  } else if (status === "Uploading") {
    el.className = "pill run";
    el.innerText = "Uploading";
  } else if (status === "Uploaded" || status === "Validated" || status === "CutOver") {
    el.className = "pill ok";
    el.innerText = "Completed";
  } else {
    el.className = "pill";
    el.innerText = "Ready";
  }
}

function clearLiveLogViewer() {
  const box = document.getElementById("migration-live-log-box");
  if (box) box.innerHTML = "<div class='log-empty'>Log cleared.</div>";
}

function syncStep3ScenarioHighlight() {
  if (typeof setButtonTone !== "function") return;
  const poll = window.__lastUploadPoll || null;
  const failedCount = poll?.reportsFailed || 0;
  const cutoverReady = !!window.__lastCutoverReady;
  const isCutOver = currentRun?.status === "CutOver";
  const dryRunDone = !!currentRun && window.__dryRunCompletedRunId === currentRun.id;
  const cutoverBtn = document.getElementById("btn-confirm-cutover");

  if (failedCount > 0) {
    setButtonTone("btn-retry-failed", "danger", true);
    setButtonTone("btn-start-migration-tab", "secondary", false);
    setButtonTone("btn-upload-dryrun", "secondary", false);
    if (cutoverBtn) setButtonTone(cutoverBtn, "dark", false);
    return;
  }

  setButtonTone("btn-retry-failed", "secondary", false);
  if (isCutOver) {
    setButtonTone("btn-start-migration-tab", "secondary", false);
    setButtonTone("btn-upload-dryrun", "secondary", false);
    if (cutoverBtn) {
      cutoverBtn.innerText = "✓ Cutover Finalized";
      setButtonTone(cutoverBtn, "secondary", false);
    }
    return;
  }

  if (cutoverReady) {
    setButtonTone("btn-start-migration-tab", "secondary", false);
    setButtonTone("btn-upload-dryrun", "secondary", false);
    if (cutoverBtn) {
      cutoverBtn.innerText = "Finalize Production Cutover →";
      setButtonTone(cutoverBtn, "primary", true);
    }
    return;
  }

  if (cutoverBtn) {
    cutoverBtn.innerText = "Finalize Cutover →";
    setButtonTone(cutoverBtn, "dark", false);
  }
  setButtonTone("btn-upload-dryrun", dryRunDone ? "secondary" : "warn-outline", false);
  setButtonTone("btn-start-migration-tab", "primary", dryRunDone);
}

// -----------------------------------------------------------------------------
// Step 3: Cutover Gates, URL Shims & Publish Confirmation
// -----------------------------------------------------------------------------

function togglePublishPanel(panelId, btnEl) {
  const el = document.getElementById(panelId);
  if (!el) return;
  const open = el.style.display === "none" || !el.style.display;
  el.style.display = open ? "block" : "none";
  if (btnEl) btnEl.setAttribute("aria-expanded", String(open));
}

async function refreshCutoverState() {
  if (!currentRun) return;
  try {
    const gatesRes = await Api.getCutoverGates(currentRun.id);
    const container = document.getElementById("cutover-gates-list");
    const advisory = new Set(gatesRes?.advisoryGates || []);
    const allGates = gatesRes?.gates || [];
    const gatesPassedCount = allGates.filter(g => g.passed).length;

    const toggleGatesBtn = document.getElementById("btn-toggle-gates");
    if (toggleGatesBtn && allGates.length > 0) {
      toggleGatesBtn.innerText = `Pre-Flight Checks (${gatesPassedCount}/${allGates.length}) ▾`;
    }

    if (gatesRes && gatesRes.gates && container) {
      container.innerHTML = gatesRes.gates.map(g => {
        const isAdvisory = advisory.has(g.name);
        const label = g.passed ? "Passed" : (isAdvisory ? "Optional" : "Action Required");
        const cls = g.passed ? "ok" : (isAdvisory ? "" : "warn");
        return `
        <div style="display:flex;align-items:center;justify-content:space-between;padding:9px 12px;background:var(--br-surface);border:1px solid var(--br-border);border-radius:8px;">
          <div>
            <strong style="color:var(--br-text);font-size:13px;">${escapeHtml(g.name)}</strong>
            <div style="color:var(--br-text-muted);font-size:11.5px;margin-top:2px;">${escapeHtml(g.detail)}</div>
          </div>
          <span class="pill ${cls}">${label}</span>
        </div>
      `;
      }).join("");
    }

    // Footer must agree with the gates above it.
    const footer = document.getElementById("cutover-footer-status");
    if (footer) {
      const blocking = allGates.filter(g => !g.passed && !advisory.has(g.name));
      if (gatesRes?.ready) {
        footer.innerHTML = '<span style="color:var(--br-success);font-weight:600;">✓ All blocking checks passed — ready for production cutover.</span>';
      } else {
        footer.innerHTML = `<span style="color:var(--br-text-secondary);">${blocking.length} check(s) remaining before cutover sign-off.</span>`;
      }
    }

    const banner = document.getElementById("cutover-blocked-banner");
    const hasUploadRun = ["Uploading", "Uploaded", "CutOver"].includes(currentRun.status);
    if (banner) {
      banner.style.display = (hasUploadRun && gatesRes && !gatesRes.ready) ? "block" : "none";
    }

    const ready = !!(gatesRes && gatesRes.ready);
    window.__lastCutoverReady = ready;
    document.querySelectorAll(".confirm-cutover-btn").forEach(btn => {
      btn.disabled = !ready;
      btn.style.opacity = ready ? "1" : "0.55";
      btn.title = ready ? "Confirm production cutover" : "Upload and validate all selected reports before cutover";
    });
    syncStep3ScenarioHighlight();

    const shimGate = (gatesRes?.gates || []).find(g => g.name === "URL compatibility shim configured");
    const shimToggle = document.getElementById("setting-shim-enabled");
    if (shimToggle && shimGate) {
      shimToggle.checked = !!shimGate.passed;
    }
  } catch { }
}

async function toggleCutoverShim(enabled) {
  beginActivity("toggle-shim", "Updating URL Compatibility Shim", enabled ? "Enabling SSRS URL redirection..." : "Disabling SSRS URL redirection...", null);
  try {
    const current = await Api.getSettings();
    current["UrlShim.Enabled"] = !!enabled;
    await Api.updateSettings(current);
    showToast(`URL Compatibility Shim ${enabled ? "enabled" : "disabled"}.`);
    await refreshCutoverState();
  } catch (err) {
    showToast("Failed updating shim setting: " + err.message);
  } finally {
    endActivity("toggle-shim");
  }
}

async function runDeltaSyncAction() {
  if (!currentRun) return;
  await withButtonProgress(
    "btn-delta-sync",
    "Syncing Delta...",
    "Running Incremental Delta Sync",
    async () => {
      try {
        const res = await Api.deltaSync(currentRun.id);
        showToast(`Delta sync finished. Modified: ${res?.modifiedCount ?? 0}, Added: ${res?.addedCount ?? 0}.`);
        await refreshLibraryState();
        await refreshCutoverState();
      } catch (err) {
        showToast("Delta sync failed: " + err.message);
      }
    },
    "Checking SSRS for modified items since last upload..."
  );
}

async function handleConfirmCutover() {
  if (!currentRun) return;
  beginActivity("cutover-check", "Verifying Cutover Gates", "Checking pre-flight migration readiness...", null);
  try {
    const gatesRes = await Api.getCutoverGates(currentRun.id);
    endActivity("cutover-check");

    if (!gatesRes || !gatesRes.ready) {
      const drawer = document.getElementById("publish-gates-drawer");
      if (drawer) drawer.style.display = "block";
      await showAlertDialog({
        title: "Cutover Checks Incomplete",
        message: "Some pre-flight checks are still pending.\n\nReview the expanded Pre-Flight Checks list and ensure Step 3: Start Upload has completed for selected reports.",
        danger: true
      });
      return;
    }

    const confirmed = await showConfirmDialog({
      title: "Finalize Production Cutover",
      message: "Are you ready to finalize production cutover? This will configure URL shims and activate Bold Reports as primary.",
      confirmText: "Confirm Cutover"
    });
    if (!confirmed) return;

    beginActivity("cutover-confirm", "Finalizing Production Cutover", "Activating Bold Reports and archiving credentials...", null);
    const res = await Api.confirmCutover(currentRun.id);
    if (res.success) {
      showToast("Production cutover completed! Bold Reports is now the primary reporting server.");
      await refreshCutoverState();
    } else {
      await showAlertDialog({ title: "Cutover Failed", message: res.message || "Cutover failed.", danger: true });
    }
  } catch (err) {
    await showAlertDialog({ title: "Cutover Failed", message: err.message || "Cutover failed.", danger: true });
  } finally {
    endActivity("cutover-check");
    endActivity("cutover-confirm");
  }
}

async function downloadReportPdf(format = "txt") {
  if (!currentRun) return;
  const url = typeof Api?.getComplianceReportUrl === "function"
    ? Api.getComplianceReportUrl(currentRun.id, format)
    : `/api/diagnostics/runs/${currentRun.id}/report-pdf${format === "html" ? "?format=html" : ""}`;
  window.open(url, "_blank", "noopener");
}

async function downloadSupportBundle() {
  if (!currentRun) return;
  window.open(`/api/diagnostics/runs/${currentRun.id}/support-bundle`, "_blank");
}

function downloadCrystalExport(exportKind) {
  if (!currentRun) return;
  try {
    const url = Api.getCrystalExportUrl(currentRun.id, exportKind);
    window.open(url, "_blank", "noopener");
  } catch (err) {
    showToast(err.message, true);
  }
}

// -----------------------------------------------------------------------------
// Standalone Tools: Local Folder Import
// -----------------------------------------------------------------------------
