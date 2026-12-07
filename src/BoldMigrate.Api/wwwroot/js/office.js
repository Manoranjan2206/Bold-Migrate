// -----------------------------------------------------------------------------
// Step 1: Word (.docx) & PowerPoint (.pptx) document intake and conversion.
//
// Both modes share this module because the only differences are the accepted file
// extensions, the element id prefix, and the SourceKind sent to the API.
// -----------------------------------------------------------------------------

const OFFICE_MODES = {
  powerpoint: {
    sourceKind: "PowerPointUpload",
    label: "PowerPoint",
    runName: "PowerPoint Migration",
    extensions: [".pptx", ".ppt", ".pptm"],
    noun: "deck",
    nounPlural: "decks"
  },
  word: {
    sourceKind: "WordUpload",
    label: "Word",
    runName: "Word Document Migration",
    extensions: [".docx", ".doc", ".docm", ".rtf"],
    noun: "document",
    nounPlural: "documents"
  }
};

const officeQueuedFiles = { powerpoint: [], word: [] };

function getOfficeModeConfig(mode) {
  return OFFICE_MODES[mode] || null;
}

function isOfficeSourceKind(sourceKind) {
  return sourceKind === "WordUpload" || sourceKind === "PowerPointUpload";
}

function officeModeForSourceKind(sourceKind) {
  if (sourceKind === "WordUpload") return "word";
  if (sourceKind === "PowerPointUpload") return "powerpoint";
  return null;
}

function bindOfficeConnectionsEvents(mode) {
  const cfg = getOfficeModeConfig(mode);
  const pane = document.getElementById(`src-mode-${mode}`);
  if (!cfg || !pane || pane.dataset.officeBound === "1") return;
  pane.dataset.officeBound = "1";

  const fileInput = document.getElementById(`${mode}-file-input`);
  const folderInput = document.getElementById(`${mode}-folder-input`);

  document.getElementById(`btn-${mode}-pick-files`)?.addEventListener("click", (ev) => {
    ev.stopPropagation();
    fileInput?.click();
  });
  document.getElementById(`btn-${mode}-pick-folder`)?.addEventListener("click", (ev) => {
    ev.stopPropagation();
    folderInput?.click();
  });
  fileInput?.addEventListener("change", (ev) => {
    if (ev.target.files?.length) addOfficeFiles(mode, ev.target.files);
    ev.target.value = "";
  });
  folderInput?.addEventListener("change", (ev) => {
    if (ev.target.files?.length) addOfficeFiles(mode, ev.target.files);
    ev.target.value = "";
  });

  const dropzone = document.getElementById(`${mode}-dropzone`);
  if (dropzone) {
    dropzone.addEventListener("click", (ev) => {
      if (ev.target.closest("button")) return;
      fileInput?.click();
    });
    dropzone.addEventListener("dragover", (ev) => {
      ev.preventDefault();
      dropzone.classList.add("dragover");
    });
    dropzone.addEventListener("dragleave", () => dropzone.classList.remove("dragover"));
    dropzone.addEventListener("drop", (ev) => {
      ev.preventDefault();
      dropzone.classList.remove("dragover");
      if (ev.dataTransfer?.files?.length) {
        addOfficeFiles(mode, ev.dataTransfer.files);
      }
    });
  }

  document.getElementById(`btn-${mode}-clear-queue`)?.addEventListener("click", () => clearOfficeQueue(mode));

  const queueList = document.getElementById(`${mode}-queued-list`);
  if (queueList) {
    queueList.addEventListener("click", (ev) => {
      const btn = ev.target.closest("[data-office-remove-idx]");
      if (!btn) return;
      const idx = parseInt(btn.dataset.officeRemoveIdx, 10);
      if (Number.isInteger(idx) && idx >= 0 && idx < officeQueuedFiles[mode].length) {
        officeQueuedFiles[mode].splice(idx, 1);
        renderOfficeQueue(mode);
      }
    });
  }

  document.getElementById(`btn-${mode}-convert`)?.addEventListener("click", () => startOfficeConversion(mode));

  const logToggle = document.getElementById("btn-toggle-office-log");
  if (logToggle && !logToggle.dataset.bound) {
    logToggle.dataset.bound = "1";
    logToggle.addEventListener("click", () => {
      const box = document.getElementById("office-live-log-box");
      if (!box) return;
      const opening = box.style.display === "none" || !box.style.display;
      box.style.display = opening ? "block" : "none";
      logToggle.textContent = opening ? "Hide Logs ▴" : "Expand Logs ▾";
      logToggle.setAttribute("aria-expanded", String(opening));
    });
  }
}

function addOfficeFiles(mode, fileList) {
  const cfg = getOfficeModeConfig(mode);
  if (!cfg) return;

  const incoming = Array.from(fileList || []);
  let added = 0;
  let skipped = 0;
  const existingKeys = new Set(officeQueuedFiles[mode].map(f => `${f.webkitRelativePath || f.name}::${f.size}`));

  for (const file of incoming) {
    const lower = (file.name || "").toLowerCase();
    if (!cfg.extensions.some(ext => lower.endsWith(ext))) {
      skipped++;
      continue;
    }
    // Word and PowerPoint write ~$-prefixed lock files next to open documents.
    if (file.name.startsWith("~$")) {
      skipped++;
      continue;
    }
    const key = `${file.webkitRelativePath || file.name}::${file.size}`;
    if (!existingKeys.has(key)) {
      existingKeys.add(key);
      officeQueuedFiles[mode].push(file);
      added++;
    }
  }

  renderOfficeQueue(mode);
  const extLabel = cfg.extensions[0];
  if (added === 0 && skipped > 0) {
    showToast(`No ${extLabel} files found in the selection (other file types were ignored).`, true);
  } else if (skipped > 0) {
    showToast(`Queued ${added} ${cfg.noun}(s); skipped ${skipped} unsupported file(s).`);
  }
}

function clearOfficeQueue(mode) {
  if (!officeQueuedFiles[mode]) return;
  officeQueuedFiles[mode] = [];
  renderOfficeQueue(mode);
}

function renderOfficeQueue(mode) {
  const cfg = getOfficeModeConfig(mode);
  const bar = document.getElementById(`${mode}-queued-bar`);
  const summary = document.getElementById(`${mode}-queued-summary`);
  const list = document.getElementById(`${mode}-queued-list`);
  const pill = document.getElementById(`${mode}-queue-pill`);
  if (!cfg || !bar || !summary || !list) return;

  const queue = officeQueuedFiles[mode];

  if (queue.length === 0) {
    bar.style.display = "none";
    list.style.display = "none";
    list.innerHTML = "";
    if (pill) {
      pill.className = "pill";
      pill.textContent = `No ${cfg.nounPlural} queued`;
    }
    return;
  }

  const totalBytes = queue.reduce((acc, f) => acc + (f.size || 0), 0);
  const sizeLabel = totalBytes > 1048576
    ? `${(totalBytes / 1048576).toFixed(1)} MB`
    : `${Math.max(1, Math.round(totalBytes / 1024))} KB`;

  bar.style.display = "flex";
  summary.innerText = `${queue.length} ${queue.length === 1 ? cfg.noun : cfg.nounPlural} queued (${sizeLabel})`;
  if (pill) {
    pill.className = "pill ok";
    pill.textContent = `${queue.length} ${queue.length === 1 ? cfg.noun : cfg.nounPlural} queued`;
  }

  list.style.display = "block";
  list.innerHTML = queue.map((f, idx) => {
    const rel = f.webkitRelativePath || f.name;
    const kb = Math.max(1, Math.round((f.size || 0) / 1024));
    return `
      <div class="crystal-queue-item">
        <span class="mono" style="overflow:hidden;text-overflow:ellipsis;white-space:nowrap;" title="${escapeHtml(rel)}">${escapeHtml(rel)}</span>
        <span style="display:flex;align-items:center;gap:8px;flex-shrink:0;">
          <small style="color:var(--br-text-muted);">${kb} KB</small>
          <button type="button" class="btn-ghost btn-sm" style="height:24px;padding:0 6px;font-size:11px;" data-office-remove-idx="${idx}" aria-label="Remove ${escapeHtml(rel)}">✕</button>
        </span>
      </div>`;
  }).join("");
}

async function refreshOfficeConversionProgress(knownPoll = null) {
  if (!currentRun) return;
  const card = document.getElementById("office-convert-progress-card");
  if (!card) return;

  // Guard just like refreshCrystalConversionProgress so Crystal or SSRS runs never
  // show the Office progress card underneath their own progress card.
  if (!isOfficeRun() && currentSourceEntryMode !== "powerpoint" && currentSourceEntryMode !== "word") {
    card.style.display = "none";
    return;
  }

  const phaseEl = document.getElementById("office-progress-phase");
  const countsEl = document.getElementById("office-progress-counts");
  const barEl = document.getElementById("office-progress-bar");
  const logEl = document.getElementById("office-live-log-box");

  const poll = knownPoll || await Api.pollState(currentRun.id).catch(() => null);
  if (!poll) return;

  const isConverting = poll.status === "Converting" || (poll.reportsConverting || 0) > 0;
  if (!isConverting && card.style.display === "none") return;

  card.style.display = "block";
  const total = poll.reportsTotal || 0;
  const converted = poll.reportsConverted || 0;
  const converting = poll.reportsConverting || 0;
  const pct = total > 0
    ? Math.min(isConverting ? 99 : 100, Math.round((converted / total) * 100))
    : (isConverting ? 15 : 100);

  if (phaseEl) {
    phaseEl.innerText = poll.conversionPhaseSummary
      || (isConverting ? "Converting documents to RDL..." : "Document conversion complete.");
  }
  if (countsEl) {
    countsEl.innerText = `${converted} / ${total} converted${converting > 0 ? ` (${converting} active)` : ""}`;
  }
  if (barEl) barEl.style.width = `${pct}%`;

  const spin = document.getElementById("office-progress-spin");
  if (spin) spin.style.display = isConverting ? "inline-block" : "none";

  if (logEl) {
    try {
      const logs = await Api.getLiveLog(currentRun.id);
      if (Array.isArray(logs) && logs.length > 0) {
        logEl.innerHTML = logs.slice(-40).map(l => {
          if (typeof l === "string") return `<div class="log-line">${escapeHtml(l)}</div>`;
          const timeStr = l.timestamp ? new Date(l.timestamp).toLocaleTimeString() : "";
          const lvl = (l.level || "INFO").toUpperCase();
          let lvlClass = "";
          if (lvl.includes("ERR")) lvlClass = " is-err";
          else if (lvl.includes("WARN")) lvlClass = " is-warn";
          else if (lvl.includes("INFO")) lvlClass = " is-info";
          const code = l.eventCode ? `[${escapeHtml(l.eventCode)}] ` : "";
          return `<div class="log-line"><span class="log-ts">[${escapeHtml(timeStr)}]</span> <span class="log-lvl${lvlClass}">[${escapeHtml(lvl)}]</span> <span class="log-code">${code}</span><span class="log-msg">${escapeHtml(l.message || "")}</span></div>`;
        }).join("");
        logEl.scrollTop = logEl.scrollHeight;
      }
    } catch { }
  }
}

async function startOfficeConversion(mode) {
  const cfg = getOfficeModeConfig(mode);
  if (!cfg || !currentRun) return;

  const queue = officeQueuedFiles[mode];
  const existingPoll = await Api.pollState(currentRun.id).catch(() => null);
  const alreadyUploaded = !!(existingPoll?.reportsTotal > 0 && currentRun.sourceKind === cfg.sourceKind);
  const reconvertExisting = queue.length === 0 && alreadyUploaded;

  if (queue.length === 0 && !reconvertExisting) {
    showToast(`Select one or more ${cfg.extensions[0]} files or a folder first.`, true);
    return;
  }

  if (reconvertExisting) {
    const confirmed = await showConfirmDialog({
      title: `Re-run ${cfg.label} Conversion`,
      message: `Re-convert the ${existingPoll.reportsTotal} already-uploaded ${cfg.noun}(s) in this run?`,
      confirmText: "Re-run Conversion"
    });
    if (!confirmed) return;
  } else if (existingPoll && existingPoll.itemsTotal > 0) {
    const confirmed = await confirmRescanModal(existingPoll);
    if (!confirmed) return;

    const queuedSnapshot = [...queue];
    await Api.abandonRun(currentRun.id);
    currentRun = await Api.createOrGetRun(cfg.runName, "", true, cfg.sourceKind);
    resetLocalRunState();
    officeQueuedFiles[mode] = queuedSnapshot;
  }

  const btn = document.getElementById(`btn-${mode}-convert`);
  const activityKey = `office-convert-${mode}`;
  setButtonLoading(btn, true, `Converting ${cfg.label}...`);
  beginActivity(activityKey, `${cfg.label} Document Pipeline`, "Preparing conversion run...", 5);

  try {
    if (typeof applyOptionalDestinationConnectionToCurrentRun === "function") {
      await applyOptionalDestinationConnectionToCurrentRun();
    }

    const toUpload = officeQueuedFiles[mode];
    if (toUpload.length > 0) {
      updateActivity(activityKey, `Uploading ${toUpload.length} ${cfg.noun}(s)...`, 18);
      const fd = new FormData();
      for (const file of toUpload) {
        fd.append("files", file, file.webkitRelativePath || file.name);
      }
      const uploadResult = await Api.uploadOfficeDocuments(currentRun.id, cfg.sourceKind, fd);
      currentRun.sourceKind = cfg.sourceKind;
      clearOfficeQueue(mode);

      if (uploadResult?.rejectedFiles?.length > 0) {
        showToast(`${uploadResult.rejectedFiles.length} file(s) were rejected: ${uploadResult.rejectedFiles[0].reason}`, true);
      }
    }

    const refreshedRun = await Api.getActiveRun();
    if (refreshedRun && refreshedRun.id === currentRun.id) {
      currentRun = refreshedRun;
    }
    syncConnectionBridgeUI(false, !!currentRun.destinationServerUrl);

    updateActivity(activityKey, `Starting ${cfg.label}-to-RDL conversion...`, 25);
    await Api.convertOfficeDocuments(currentRun.id, { reportIds: null });

    const card = document.getElementById("office-convert-progress-card");
    if (card) card.style.display = "block";

    let sawConverting = false;
    let pollTicks = 0;
    const result = await pollUntil(
      p => {
        pollTicks++;
        if (p.status === "Converting" || (p.reportsConverting || 0) > 0) sawConverting = true;
        const doneCondition = p.status !== "Converting" && (p.reportsConverting || 0) === 0;
        return doneCondition && (sawConverting || pollTicks >= 2 || (p.reportsConverted || 0) > 0);
      },
      {
        intervalMs: 1500,
        timeoutMs: 1800000,
        onTick: async (p) => {
          const total = p.reportsTotal || 0;
          const converted = p.reportsConverted || 0;
          const pct = total > 0 ? Math.min(95, 25 + Math.round((converted / total) * 70)) : 35;
          updateActivity(activityKey, p.conversionPhaseSummary || `Converted ${converted} of ${total} ${cfg.noun}(s)...`, pct);
          await refreshOfficeConversionProgress(p);
        }
      }
    );

    // Run switched while we were waiting — this result is not about the run now on screen.
    if (result.abandoned) return;

    await refreshOfficeConversionProgress(result.poll);

    if (result.timedOut) {
      showToast(`${cfg.label} conversion is still running in the background. Check Step 2 shortly.`, true);
      return;
    }

    updateActivity(activityKey, "Loading fidelity ledger and report readiness...", 98);
    await refreshConnectionsState();
    await refreshLibraryState();
    if (typeof loadRunFidelity === "function") await loadRunFidelity();

    showToast(`${cfg.label} conversion finished! Review the fidelity ledger and readiness in Step 2.`);
    switchTab("assess");
  } catch (err) {
    showToast(`${cfg.label} conversion failed: ${err.message}`, true);
  } finally {
    endActivity(activityKey);
    setButtonLoading(btn, false);
  }
}
