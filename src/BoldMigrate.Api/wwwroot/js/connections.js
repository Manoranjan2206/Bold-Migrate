// Bold Reports Migrate — Step 1: Connections, Crystal Intake & Data Sources

let crystalInputMethod = "upload";
let crystalDbInputMode = "structured";
let crystalEvidenceTier = "full";
let crystalQueuedFiles = [];
let crystalPreflightLoaded = false;
let crystalOptionsDirty = false;

function setTargetAccordionOpen(open) {
  const body = document.getElementById("s1-target-body");
  const btn = document.getElementById("btn-toggle-target-accordion");
  const chev = document.getElementById("target-accordion-chevron");
  if (body) body.style.display = open ? "block" : "none";
  if (btn) btn.setAttribute("aria-expanded", open ? "true" : "false");
  if (chev) chev.style.transform = open ? "rotate(180deg)" : "rotate(0deg)";
}

function setCrystalEvidenceTier(tier) {
  const norm = ["full", "essential", "none"].includes((tier || "").toLowerCase()) ? tier.toLowerCase() : "full";
  crystalEvidenceTier = norm;
  const wrap = document.getElementById("crystal-evidence-pills");
  if (wrap) {
    wrap.querySelectorAll(".seg-btn[data-crystal-evidence]").forEach(btn => {
      btn.classList.toggle("active", btn.dataset.crystalEvidence === norm);
    });
  }
  const keepCb = document.getElementById("crystal-keep-evidence");
  if (keepCb) keepCb.checked = norm !== "none";
}

function bindStep1StudioControls() {
  if (document.body.dataset.step1StudioBound === "1") return;
  document.body.dataset.step1StudioBound = "1";

  document.getElementById("btn-banner-rerun")?.addEventListener("click", () => handleStep1PrimaryAction(true));
  document.getElementById("btn-step1-next")?.addEventListener("click", () => switchTab("assess"));

  document.getElementById("ssrs-auth-pills")?.addEventListener("click", (ev) => {
    const btn = ev.target.closest(".seg-btn[data-auth]");
    if (btn) setSsrsAuthPill(btn.dataset.auth, btn);
  });
  document.getElementById("conn-ssrs-auth")?.addEventListener("change", toggleSsrsAuthFields);
  document.getElementById("btn-test-ssrs")?.addEventListener("click", testSsrsConnection);
  document.getElementById("btn-open-ds-drawer")?.addEventListener("click", openDataSourcesDrawer);
  document.getElementById("btn-open-crystal-drawer")?.addEventListener("click", openCrystalSetupDrawer);

  document.getElementById("crystal-evidence-pills")?.addEventListener("click", (ev) => {
    const btn = ev.target.closest(".seg-btn[data-crystal-evidence]");
    if (btn) {
      crystalOptionsDirty = true;
      setCrystalEvidenceTier(btn.dataset.crystalEvidence);
    }
  });

  document.getElementById("btn-lf-sample-paths")?.addEventListener("click", () => {
    if (typeof prefillLocalFolderDemo === "function") {
      prefillLocalFolderDemo();
    } else if (typeof setLocalFolderInputMode === "function") {
      setLocalFolderInputMode("path");
    }
  });

  document.getElementById("btn-toggle-target-accordion")?.addEventListener("click", () => {
    const btn = document.getElementById("btn-toggle-target-accordion");
    const body = document.getElementById("s1-target-body");
    if (btn) btn.dataset.userToggled = "1";
    const isOpen = body ? body.style.display !== "none" : false;
    setTargetAccordionOpen(!isOpen);
  });

  document.getElementById("dest-auth-pills")?.addEventListener("click", (ev) => {
    const btn = ev.target.closest(".seg-btn[data-mode]");
    if (btn) setDestAuthPill(btn.dataset.mode, btn);
  });
  document.getElementById("conn-dest-auth-mode")?.addEventListener("change", toggleDestAuthFields);
  document.getElementById("btn-test-dest")?.addEventListener("click", testDestConnection);

  document.getElementById("btn-discover-primary")?.addEventListener("click", () => saveAndDiscoverCatalog());
  document.getElementById("btn-start-lf")?.addEventListener("click", () => {
    if (typeof scanAndAssessLocalFolder === "function") scanAndAssessLocalFolder();
  });

  document.getElementById("btn-toggle-crystal-log")?.addEventListener("click", () => {
    const log = document.getElementById("crystal-live-log-box");
    const btn = document.getElementById("btn-toggle-crystal-log");
    if (!log || !btn) return;
    const opening = log.style.display === "none" || !log.style.display;
    log.style.display = opening ? "block" : "none";
    btn.textContent = opening ? "Hide Logs ▴" : "Expand Logs ▾";
    btn.setAttribute("aria-expanded", String(opening));
  });

  // Data Sources Slide-Over Drawer
  document.getElementById("drawer-ds-backdrop")?.addEventListener("click", closeDataSourcesDrawer);
  document.getElementById("btn-close-ds-drawer")?.addEventListener("click", closeDataSourcesDrawer);
  document.getElementById("btn-ds-drawer-done")?.addEventListener("click", closeDataSourcesDrawer);
  document.getElementById("conn-ds-trust-cert")?.addEventListener("change", (ev) => {
    onToggleTrustSqlCert(!!ev.target.checked);
  });
  document.getElementById("btn-emb-preview")?.addEventListener("click", previewEmbeddedRemap);
  document.getElementById("btn-emb-apply")?.addEventListener("click", applyEmbeddedRemap);
  document.getElementById("btn-retry-trust-cert")?.addEventListener("click", trustSqlCertAndRetry);
  document.getElementById("btn-hide-ds-error")?.addEventListener("click", hideDataSourceError);
  document.getElementById("btn-ds-drawer-bulk-remap")?.addEventListener("click", () => {
    closeDataSourcesDrawer();
    if (typeof openSettingsModal === "function") openSettingsModal("remap");
  });

  // Crystal Setup Slide-Over Drawer
  document.getElementById("drawer-crystal-backdrop")?.addEventListener("click", closeCrystalSetupDrawer);
  document.getElementById("btn-close-crystal-drawer")?.addEventListener("click", closeCrystalSetupDrawer);
  document.getElementById("btn-crystal-drawer-done")?.addEventListener("click", closeCrystalSetupDrawer);
  document.getElementById("btn-crystal-open-ai-settings")?.addEventListener("click", () => {
    closeCrystalSetupDrawer();
    if (typeof openSettingsModal === "function") openSettingsModal("ai");
  });
  document.getElementById("btn-crystal-global-defaults")?.addEventListener("click", () => {
    closeCrystalSetupDrawer();
    if (typeof openSettingsModal === "function") openSettingsModal("crystal");
  });
}

document.addEventListener("DOMContentLoaded", bindStep1StudioControls);

async function refreshConnectionsState() {
  bindStep1StudioControls();
  bindCrystalConnectionsEvents();
  bindOfficeConnectionsEvents("powerpoint");
  bindOfficeConnectionsEvents("word");
  if (!currentRun) return;
  try {
    // Show the servers this run is ACTUALLY pointed at.
    hydrateConnectionFields();

    const poll = await Api.pollState(currentRun.id);
    const banner = document.getElementById("discovery-status-banner");
    const nextBtn = document.getElementById("btn-step1-next");
    const readyForStep2 = !!(poll && poll.itemsTotal > 0 && poll.status !== "Converting");
    if (poll && poll.itemsTotal > 0) {
      if (banner) banner.style.display = "flex";
      if (nextBtn) nextBtn.style.display = poll.status !== "Converting" ? "inline-flex" : "none";
      syncStep1ScenarioHighlight(readyForStep2);

      const titleEl = document.getElementById("discovery-banner-title");
      if (titleEl) titleEl.innerText = isConvertedRun()
        ? `Active ${getModeDisplayLabel(getRunEntryMode(currentRun))} Batch (${poll.reportsTotal || poll.itemsTotal} item(s))`
        : `Active Estate Discovered (${poll.itemsTotal} items)`;

      const descEl = document.getElementById("discovery-banner-desc");
      if (descEl) {
        const plural = (n, one, many) => `${n} ${n === 1 ? one : many}`;
        const rawSummary = (poll.conversionPhaseSummary || "").replace(/\.+$/, "");
        descEl.innerText = isConvertedRun()
          ? `Converted ${poll.reportsConverted || 0} of ${plural(poll.reportsTotal || 0, getConvertedSourceNoun(null, false), getConvertedSourceNoun(null, true))}${rawSummary ? ` · ${rawSummary}` : ""}.`
          : `Discovered ${plural(poll.reportsTotal, "report", "reports")}, `
            + `${plural(poll.datasourcesCount, "data source", "data sources")}, `
            + `${plural(poll.datasetsCount, "dataset", "datasets")} across `
            + `${plural(poll.foldersCount, "folder", "folders")}.`;
      }
    } else {
      if (banner) banner.style.display = "none";
      if (nextBtn) nextBtn.style.display = "none";
      syncStep1ScenarioHighlight(false);
    }

    if (isCrystalRun() || currentSourceEntryMode === "crystal") {
      await refreshCrystalCredStatus();
      if (!crystalPreflightLoaded) {
        await runCrystalPreflight(false);
      }
      if (poll && poll.status === "Converting") {
        await refreshCrystalConversionProgress(poll);
      }
      syncCrystalSetupSummaryStrip();
    }

    // Load real data sources into credentials vault
    dataSourcesCache = await Api.getDataSources(currentRun.id);
    const embedded = await Api.getEmbeddedDataSources(currentRun.id);
    embeddedDataSourcesCache = (embedded && embedded.items) || [];
    renderDataSourcesTable();
    renderEmbeddedDataSourcesTable();
  } catch (err) {
    console.warn("Connections refresh error:", err);
  }
}

function hydrateConnectionFields() {
  if (!currentRun) return;

  // Switching workflow starts a new run. Anything the form still holds belongs to the previous
  // one, so a field the new run cannot fill is cleared rather than left behind — otherwise a
  // Crystal run's source marker ends up sitting in the SSRS Report Server URL box.
  const runChanged = hydratedRunId !== currentRun.id;
  hydratedRunId = currentRun.id;

  const urlEl = document.getElementById("conn-ssrs-url");
  if (urlEl) {
    const sourceUrl = displaySourceServerUrl(currentRun);
    if (sourceUrl) urlEl.value = sourceUrl;
    else if (runChanged) urlEl.value = "";
  }

  const destEl = document.getElementById("conn-dest-url");
  if (destEl && currentRun.destinationServerUrl) {
    destEl.value = currentRun.destinationServerUrl;
  }

  const emailEl = document.getElementById("conn-dest-email");
  if (emailEl && currentRun.destinationUserEmail && currentRun.destinationUserEmail !== "BearerTokenAuth") {
    emailEl.value = currentRun.destinationUserEmail;
  }

  const modeEl = document.getElementById("conn-storage-mode");
  if (modeEl && currentRun.credentialMode) {
    modeEl.value = currentRun.credentialMode === "DpapiLocal" ? "DpapiLocal" : "InMemory";
  }

  if (!sourceModeSelected) {
    if (isCrystalRun()) {
      currentSourceEntryMode = "crystal";
    } else if (currentRun.sourceKind === "PowerPointUpload") {
      currentSourceEntryMode = "powerpoint";
    } else if (currentRun.sourceKind === "WordUpload") {
      currentSourceEntryMode = "word";
    } else if (currentRun.sourceKind === "LocalRdlFolder") {
      currentSourceEntryMode = "folder";
    } else {
      currentSourceEntryMode = "live";
    }
  }

  const effectiveMode = currentSourceEntryMode || "live";
  if (effectiveMode === "crystal") {
    setCrystalInputMethod(currentRun.sourceKind === "CrystalFolder" ? "folder" : "upload");
    const folderEl = document.getElementById("crystal-folder-path");
    if (folderEl) {
      if (currentRun.sourceFolderPath) folderEl.value = currentRun.sourceFolderPath;
      else if (runChanged) folderEl.value = "";
    }
  } else if (effectiveMode === "folder") {
    const lfFolder = document.getElementById("lf-report-folder");
    if (lfFolder) {
      if (currentRun.sourceFolderPath) lfFolder.value = currentRun.sourceFolderPath;
      else if (runChanged) lfFolder.value = "";
    }
  }
  setSourceEntryMode(effectiveMode, document.getElementById(`choice-${effectiveMode}`));

  // Reflect real connection state instead of the optimistic markup defaults.
  const folderScanned = effectiveMode === "folder"
    && !!currentRun.sourceFolderPath
    && ["Discovered", "Analysed", "Uploading", "Uploaded", "Validating", "Validated", "CutOver"].includes(currentRun.status);
  const lfStatusPill = document.getElementById("lf-status-pill");
  if (lfStatusPill) {
    lfStatusPill.className = folderScanned ? "pill ok" : "pill";
    lfStatusPill.textContent = folderScanned ? describeRunStatus(currentRun.status) : "Ready";
  }

  const ssrsConnected = !!currentRun.sourceServerUrl &&
    ["Connected", "Fetching", "Analysed", "Uploading", "Uploaded", "Validating", "Validated", "CutOver"]
      .includes(currentRun.status);
  setConnectionIndicator("conn-ssrs-status-pill", "side-ssrs-dot", "side-ssrs-text",
    ssrsConnected, ssrsConnected ? `Connected · ${currentRun.sourceVersion || ""}`.trim() : "Not connected");

  const destConnected = !!currentRun.destinationServerUrl;
  setConnectionIndicator("conn-dest-status-pill", "side-dest-dot", "side-dest-text",
    destConnected, destConnected ? "Connected" : "Not connected");

  syncConnectionBridgeUI(ssrsConnected, destConnected);
  syncAuthPillsFromSelects();

  const discoveryBanner = document.getElementById("discovery-status-banner");
  const discoveryTitle = document.getElementById("discovery-banner-title");
  const discoveryDesc = document.getElementById("discovery-banner-desc");
  const step1NextBtn = document.getElementById("btn-step1-next");
  const hasCatalog = ["Analysed", "Uploading", "Uploaded", "Validating", "Validated", "CutOver"].includes(currentRun.status);
  if (discoveryBanner) discoveryBanner.style.display = hasCatalog ? "flex" : "none";
  if (step1NextBtn) step1NextBtn.style.display = hasCatalog ? "inline-flex" : "none";
  syncStep1ScenarioHighlight(hasCatalog);
  if (hasCatalog && discoveryTitle && discoveryDesc) {
    discoveryTitle.textContent = isConvertedRun()
      ? `${getModeDisplayLabel(getRunEntryMode(currentRun))} Batch Ready (${currentRun.status})`
      : currentRun.sourceKind === "LocalRdlFolder"
        ? `Local .RDL Folder Scanned (${describeRunStatus(currentRun.status)})`
        : `Active Estate Discovered (${currentRun.status})`;
    discoveryDesc.textContent = isConvertedRun()
      ? (currentRun.sourceFolderPath
        ? `Converted from ${currentRun.sourceFolderPath}`
        : `Uploaded ${getConvertedSourceExtLabel()} batch staged and converted.`)
      : currentRun.sourceKind === "LocalRdlFolder"
        ? `Scanned from ${currentRun.sourceFolderPath || "local folder"}`
        : (currentRun.sourceServerUrl ? `Synced from ${currentRun.sourceServerUrl}` : "Catalog staged and ready for assessment.");
  }
}

function syncStep1ScenarioHighlight(readyForStep2) {
  if (typeof setButtonTone !== "function") return;
  const actionIds = ["btn-discover-primary", "btn-crystal-convert", "btn-powerpoint-convert", "btn-word-convert", "btn-start-lf"];
  if (readyForStep2) {
    setButtonTone("btn-step1-next", "primary", true);
    actionIds.forEach(id => setButtonTone(id, "secondary", false));
  } else {
    setButtonTone("btn-step1-next", "secondary", false);
    actionIds.forEach(id => {
      const btn = document.getElementById(id);
      if (btn && btn.style.display !== "none") setButtonTone(btn, "primary", false);
    });
  }
}

function syncConnectionBridgeUI(ssrsConnected, destConnected) {
  const crystalMode = currentSourceEntryMode === "crystal" || (!sourceModeSelected && isCrystalRun());
  const officeMode = currentSourceEntryMode === "powerpoint" || currentSourceEntryMode === "word"
    || (!sourceModeSelected && isOfficeRun());
  const officeEntryMode = currentSourceEntryMode === "powerpoint" || currentSourceEntryMode === "word"
    ? currentSourceEntryMode
    : getRunEntryMode(currentRun);
  const folderMode = currentSourceEntryMode === "folder";
  const scanMode = currentSourceEntryMode === "scan";
  const srcTitle = document.getElementById("bridge-source-title");
  const ssrsPill = document.getElementById("bridge-ssrs-pill");
  const ssrsLabel = document.getElementById("bridge-ssrs-label");
  const engLabel = document.getElementById("bridge-engine-label");

  if (srcTitle) {
    srcTitle.textContent = crystalMode
      ? "Source: Crystal Reports"
      : officeMode
        ? `Source: ${getModeDisplayLabel(officeEntryMode)}`
        : folderMode ? "Source: local .rdl folder" : scanMode ? "Source: one .rdl file" : "Source: SSRS server";
  }
  if (engLabel) {
    engLabel.textContent = crystalMode
      ? "Converts to RDL 2016 and scores fidelity"
      : officeMode
        ? "Converts to RDL 2016 and lists the gaps"
        : scanMode ? "Checks compatibility rules" : "Checks compatibility and compares renders";
  }
  if (ssrsPill) {
    if (crystalMode) {
      if (currentRun?.status === "Converting") {
        ssrsPill.textContent = "Converting";
        ssrsPill.className = "pill run";
      } else if (isCrystalRun() && ["Discovered", "Analysed", "Uploading", "Uploaded", "Validating", "Validated", "CutOver"].includes(currentRun?.status)) {
        ssrsPill.textContent = "Converted";
        ssrsPill.className = "pill ok";
      } else {
        ssrsPill.textContent = "No files yet";
        ssrsPill.className = "pill";
      }
    } else if (officeMode) {
      if (currentRun?.status === "Converting") {
        ssrsPill.textContent = "Converting";
        ssrsPill.className = "pill run";
      } else if (isOfficeRun() && ["Discovered", "Analysed", "Uploading", "Uploaded", "Validating", "Validated", "CutOver"].includes(currentRun?.status)) {
        ssrsPill.textContent = "Converted";
        ssrsPill.className = "pill ok";
      } else {
        ssrsPill.textContent = "No files yet";
        ssrsPill.className = "pill";
      }
    } else if (folderMode || scanMode) {
      const folderReady = folderMode
        && currentRun?.sourceKind === "LocalRdlFolder"
        && !!currentRun?.sourceFolderPath
        && ["Discovered", "Analysed", "Uploading", "Uploaded", "Validating", "Validated", "CutOver"].includes(currentRun?.status);
      ssrsPill.textContent = folderReady ? "Scanned" : "Local files";
      ssrsPill.className = folderReady ? "pill ok" : "pill";
    } else {
      ssrsPill.textContent = ssrsConnected ? `Connected · ${currentRun?.sourceVersion || "SSRS"}`.trim() : "Not connected";
      ssrsPill.className = ssrsConnected ? "pill ok" : "pill";
    }
  }
  if (ssrsLabel) {
    if (crystalMode) {
      ssrsLabel.textContent = currentRun?.sourceFolderPath
        || (currentRun?.sourceKind === "CrystalUpload" ? "Uploaded .rpt batch" : "Crystal Reports (.rpt)");
    } else if (officeMode) {
      ssrsLabel.textContent = isOfficeRun()
        ? `Uploaded ${getConvertedSourceExtLabel(officeEntryMode)} batch`
        : getModeDisplayLabel(officeEntryMode);
    } else if (folderMode) {
      ssrsLabel.textContent = (document.getElementById("lf-report-folder")?.value || "").trim() || "Local RDL / DataSource / Dataset export";
    } else if (scanMode) {
      ssrsLabel.textContent = "Single .rdl rule check";
    } else {
      ssrsLabel.textContent = currentRun?.sourceServerUrl || "Read-only over REST or SOAP";
    }
  }

  const destPill = document.getElementById("bridge-dest-pill");
  const destLabel = document.getElementById("bridge-dest-label");
  if (destPill) {
    destPill.textContent = destConnected ? "Connected" : "Not connected";
    destPill.className = destConnected ? "pill ok" : "pill";
  }
  if (destLabel) {
    destLabel.textContent = currentRun?.destinationServerUrl || (document.getElementById("conn-dest-url")?.value || "").trim() || "Site not set yet";
  }

  const engPill = document.getElementById("bridge-engine-pill");
  if (engPill && currentRun?.status) {
    engPill.textContent = describeRunStatus(currentRun.status);
    engPill.className = ["Converting", "Validating", "Uploading"].includes(currentRun.status)
      ? "pill run"
      : currentRun.status === "Draft" ? "pill" : "pill ok";
  }
}

// Hides a card that belongs to one source mode. Showing is left to whatever actually has
// something to report — this only ever takes a stale card away.
function setModeScopedCardVisible(id, visible) {
  if (visible) return;
  const card = document.getElementById(id);
  if (card) card.style.display = "none";
}

function setSourceEntryMode(mode, cardEl) {
  currentSourceEntryMode = mode;

  const wsGrid = document.getElementById("s1-workspace-grid");
  const rail = document.getElementById("milestone-rail");
  const pipeBar = document.getElementById("s1-pipeline-bar");
  const modeBadge = document.getElementById("s1-active-mode-badge");
  const modeTitle = document.getElementById("s1-active-mode-title");

  // Clear the inline value rather than forcing "block": the stylesheet lays the workspace out
  // (a column, or source and target side by side on a wide window).
  if (wsGrid) wsGrid.style.display = "";
  if (rail && sourceModeSelected) rail.style.display = "inline-flex";
  if (pipeBar && sourceModeSelected) pipeBar.style.display = "grid";

  const metaByMode = {
    live:       { badge: "Live server",       cls: "pill", title: "SSRS / PBIRS Server" },
    crystal:    { badge: "Convert + migrate", cls: "pill", title: "Crystal Reports (.rpt)" },
    powerpoint: { badge: "Convert + migrate", cls: "pill", title: "PowerPoint (.pptx)" },
    word:       { badge: "Convert + migrate", cls: "pill", title: "Word (.docx / .rtf)" },
    folder:     { badge: "Local folder",      cls: "pill", title: "Local .RDL Folder" },
    scan:       { badge: "Instant check",     cls: "pill", title: "Quick .RDL Compatibility Scan" }
  };
  const meta = metaByMode[mode] || metaByMode.live;
  if (modeBadge) {
    modeBadge.className = meta.cls;
    modeBadge.textContent = meta.badge;
  }
  if (modeTitle) modeTitle.textContent = meta.title;

  ["live", "folder", "crystal", "powerpoint", "word"].forEach(m => {
    const pane = document.getElementById(`src-mode-${m}`);
    if (pane) pane.style.display = m === mode ? "block" : "none";
  });

  // These result cards sit below the workspace grid rather than inside a mode pane, so
  // hiding the pane does not hide them. A Crystal conversion card left on screen under the SSRS
  // workflow reports a conversion that has nothing to do with the run now in front of the operator.
  // The Office card shares that failure mode, so it is scoped the same way.
  setModeScopedCardVisible("crystal-convert-progress-card", mode === "crystal");
  setModeScopedCardVisible("office-convert-progress-card", mode === "powerpoint" || mode === "word");

  ["live", "folder", "crystal", "powerpoint", "word", "scan"].forEach(m => {
    const card = document.getElementById(`choice-${m}`);
    if (card) card.classList.toggle("selected", sourceModeSelected && m === mode);
  });
  if (cardEl && sourceModeSelected) cardEl.classList.add("selected");

  // Show only the matching primary CTA inside the unified Step 1 footer
  const ctaMap = {
    live: "btn-discover-primary",
    crystal: "btn-crystal-convert",
    powerpoint: "btn-powerpoint-convert",
    word: "btn-word-convert",
    folder: "btn-start-lf"
  };
  Object.entries(ctaMap).forEach(([k, btnId]) => {
    const btn = document.getElementById(btnId);
    if (btn) btn.style.display = k === mode ? "inline-flex" : "none";
  });
  const nextVisible = document.getElementById("btn-step1-next")?.style.display !== "none";
  syncStep1ScenarioHighlight(nextVisible);

  const isOfficeMode = mode === "powerpoint" || mode === "word";

  const accBtn = document.getElementById("btn-toggle-target-accordion");
  if (!accBtn?.dataset?.userToggled) {
    const shouldExpand = mode === "live" || !!currentRun?.destinationServerUrl;
    setTargetAccordionOpen(shouldExpand);
  }

  const targetNote = document.getElementById("s1-target-mode-note");
  if (targetNote) {
    if (mode === "crystal" || isOfficeMode || mode === "folder") {
      targetNote.textContent = mode === "folder"
        ? "Optional during folder scan and assessment; required before publishing in Step 3."
        : "Optional during conversion and assessment; required before publishing in Step 3.";
    } else {
      targetNote.textContent = "Required for publishing & server validation in Step 3; reused across source modes.";
    }
  }

  const footerNote = document.getElementById("s1-footer-note");
  if (footerNote) {
    if (mode === "crystal") {
      footerNote.textContent = "Read-only source intake — original .rpt files are never modified.";
    } else if (isOfficeMode) {
      footerNote.textContent = "Read-only source intake — uploaded documents are never modified.";
    } else if (mode === "folder") {
      footerNote.textContent = "Read-only folder scan — original .rdl, .rsds, and .rsd files are never modified.";
    } else {
      footerNote.textContent = "Read-only source access — source SSRS server is never modified.";
    }
  }

  const ssrsConnected = !!currentRun?.sourceServerUrl &&
    ["Connected", "Fetching", "Analysed", "Uploading", "Uploaded", "Validating", "Validated", "CutOver"]
      .includes(currentRun?.status);
  const destConnected = !!currentRun?.destinationServerUrl;
  syncConnectionBridgeUI(ssrsConnected, destConnected);

  if (mode === "crystal") {
    if (currentRun) refreshCrystalCredStatus();
    if (!crystalPreflightLoaded) runCrystalPreflight(false);
    syncCrystalSetupSummaryStrip();
  }
  if (isOfficeMode) {
    bindOfficeConnectionsEvents(mode);
    renderOfficeQueue(mode);
  }
  if (typeof highlightNextAction === "function") {
    highlightNextAction(currentTab || "connections");
  }
}

function setSsrsAuthPill(authValue, btnEl) {
  const sel = document.getElementById("conn-ssrs-auth");
  if (sel) sel.value = authValue;
  const wrap = document.getElementById("ssrs-auth-pills");
  if (wrap) {
    wrap.querySelectorAll(".seg-btn").forEach(b => {
      b.classList.toggle("active", b === btnEl || b.dataset.auth === authValue);
    });
  }
  toggleSsrsAuthFields();
}

function setDestAuthPill(modeValue, btnEl) {
  const sel = document.getElementById("conn-dest-auth-mode");
  if (sel) sel.value = modeValue;
  const wrap = document.getElementById("dest-auth-pills");
  if (wrap) {
    wrap.querySelectorAll(".seg-btn").forEach(b => {
      b.classList.toggle("active", b === btnEl || b.dataset.mode === modeValue);
    });
  }
  toggleDestAuthFields();
}

function syncAuthPillsFromSelects() {
  const ssrsSel = document.getElementById("conn-ssrs-auth");
  const ssrsWrap = document.getElementById("ssrs-auth-pills");
  if (ssrsSel && ssrsWrap) {
    ssrsWrap.querySelectorAll(".seg-btn").forEach(b => b.classList.toggle("active", b.dataset.auth === ssrsSel.value));
  }
  const destSel = document.getElementById("conn-dest-auth-mode");
  const destWrap = document.getElementById("dest-auth-pills");
  if (destSel && destWrap) {
    destWrap.querySelectorAll(".seg-btn").forEach(b => b.classList.toggle("active", b.dataset.mode === destSel.value));
  }
}

function openDataSourcesDrawer() {
  document.getElementById("drawer-ds-backdrop")?.classList.add("open");
  document.getElementById("drawer-datasources")?.classList.add("open");
}

function closeDataSourcesDrawer() {
  document.getElementById("drawer-ds-backdrop")?.classList.remove("open");
  document.getElementById("drawer-datasources")?.classList.remove("open");
}

function updateDataSourceBannerSummary() {
  const banner = document.getElementById("s1-ds-summary-banner");
  const title = document.getElementById("s1-ds-summary-title");
  const sub = document.getElementById("s1-ds-summary-sub");
  const btn = document.getElementById("btn-open-ds-drawer");
  const tbody = document.getElementById("conn-datasources-table");
  if (!banner || !title || !sub) return;

  banner.classList.remove("needs-action", "resolved");
  const shared = dataSourcesCache || [];
  const embedded = embeddedDataSourcesCache || [];
  const assessDsCount = document.getElementById("assess-ds-count");
  if (assessDsCount) assessDsCount.textContent = String(shared.length + embedded.length);
  if (shared.length === 0 && embedded.length === 0) {
    banner.style.display = "none";
    return;
  }

  banner.style.display = "flex";
  // A Crystal run has no shared data sources at all, so counting only those used to hide the
  // banner on exactly the estate that most needs it.
  const total = shared.length + embedded.length;
  const unverified = (tbody ? tbody.querySelectorAll(".pill.warn, .pill.fail").length : 0)
    + embedded.filter(e => !e.hasCredentials).length;
  if (unverified > 0) {
    banner.classList.add("needs-action");
    title.textContent = `${unverified} of ${total} Data Source${total === 1 ? "" : "s"} Need Credential Verification`;
    sub.textContent = "Some discovered sources require stored database credentials or TLS validation before Step 2 & Step 3. Report-level connections are listed under Embedded connections.";
    if (btn) btn.textContent = `Enter Credentials (${unverified}) →`;
  } else {
    banner.classList.add("resolved");
    title.textContent = `All ${total} Data Source${total === 1 ? "" : "s"} Ready`;
    sub.textContent = "Credentials configured across every discovered shared and embedded data source.";
    if (btn) btn.textContent = `Review Data Sources (${total}) →`;
  }
}

function setConnectionIndicator(pillId, dotId, textId, ok, label) {
  const pill = document.getElementById(pillId);
  if (pill) {
    pill.className = ok ? "pill ok" : "pill";
    pill.innerText = label;
  }
  const text = document.getElementById(textId);
  if (text) text.innerText = ok ? "Connected" : "Not connected";
  const dot = document.getElementById(dotId);
  if (dot) {
    dot.style.background = ok ? "var(--br-success)" : "var(--br-text-subtle)";
    const item = dot.closest(".side-status-item");
    if (item) {
      const prefix = dotId === "side-ssrs-dot" ? "SSRS" : "Bold Reports";
      item.title = `${prefix}: ${label || (ok ? "Connected" : "Not connected")}`;
    }
  }
}

function renderDataSourcesTable() {
  const tbody = document.getElementById("conn-datasources-table");
  if (!tbody) return;
  if (!tbody.dataset.dsBound) {
    tbody.dataset.dsBound = "1";
    tbody.addEventListener("change", (ev) => {
      const select = ev.target.closest("select[data-ds-mode-id]");
      if (select) onDataSourceModeChange(select.dataset.dsModeId);
    });
    tbody.addEventListener("click", (ev) => {
      const btn = ev.target.closest("button[data-ds-save-id]");
      if (btn) saveDataSourceCredentials(btn.dataset.dsSaveId);
    });
  }
  queueMicrotask(updateDataSourceBannerSummary);

  if (!dataSourcesCache || dataSourcesCache.length === 0) {
    // A Crystal run never has shared data sources; its connections are written inside each RDL.
    // Say how many of those were actually found rather than leaving the operator to assume there
    // is nothing here to configure.
    const embeddedCount = (embeddedDataSourcesCache || []).length;
    const message = isCrystalRun()
      ? (embeddedCount > 0
        ? `No shared data sources. ${embeddedCount} connection${embeddedCount === 1 ? " is" : "s are"} embedded in the converted reports — configure them below.`
        : "No shared data sources, and no embedded connections found in the converted reports yet.")
      : (embeddedCount > 0
        ? `No shared data sources. ${embeddedCount} connection${embeddedCount === 1 ? " is" : "s are"} embedded in report definitions — configure them below.`
        : (isOfficeRun()
          ? "No external shared data sources required; converted Office layouts embed their data definitions in the RDL."
          : "No data sources discovered yet. Complete Step 1: Source & Target first."));

    tbody.innerHTML = `
      <tr>
        <td colspan="7" style="text-align:center;color:var(--br-text-muted);padding:20px;">
          ${escapeHtml(message)}
        </td>
      </tr>
    `;
    return;
  }

  tbody.innerHTML = dataSourcesCache.map(ds => {
    const safeId = escapeHtml(String(ds.id || ""));
    const mode = ds.credentialRetrieval || (ds.hasCredentials ? "Store" : "Prompt");
    const isStore = mode === "Store";
    const isIntegrated = mode === "Integrated";
    const isNone = mode === "None";
    const isPrompt = mode === "Prompt";

    return `
    <tr>
      <td><strong>${escapeHtml(ds.name)}</strong><br><small style="color:var(--br-text-muted);">${escapeHtml(ds.sourcePath || ds.parentPath || "/")}</small></td>
      <td>
        <input id="ds-conn-${safeId}" class="ds-conn-str" value="${escapeHtml(ds.connectString || "")}"
               data-initial="${escapeHtml(ds.connectString || "")}"
               placeholder="${ds.hasConnectString ? "Configured in staged .rsds" : "Server=...;Database=..."}">
      </td>
      <td><span class="pill" style="font-size:11px;">${escapeHtml(ds.serverType || ds.itemType || "SQL")}</span></td>
      <td>
        <select id="ds-mode-${safeId}" data-ds-mode-id="${safeId}"
                style="padding:4px 6px;border:1px solid var(--br-border-strong);border-radius:4px;font-size:12px;">
          <option value="Integrated" ${isIntegrated ? "selected" : ""}>Integrated (Windows Login)</option>
          <option value="Store" ${isStore ? "selected" : ""}>Store (Saved Account)</option>
          <option value="Prompt" ${isPrompt ? "selected" : ""}>Prompt (At Runtime)</option>
          <option value="None" ${isNone ? "selected" : ""}>None (In Connection String)</option>
        </select>
      </td>
      <td>
        <input id="ds-user-${safeId}" data-ds-id="${safeId}" class="ds-cred-user" placeholder="${isStore ? "e.g. sa or DOMAIN\\user" : "N/A"}"
               value="${escapeHtml(ds.userName || "")}" aria-label="User for ${escapeHtml(ds.name)}"
               ${!isStore ? "disabled" : ""}
               style="width:130px;padding:4px 8px;border:1px solid var(--br-border-strong);border-radius:4px;${!isStore ? "background:var(--br-surface-hover);opacity:0.6;" : ""}">
      </td>
      <td>
        <input type="password" id="ds-pass-${safeId}" data-ds-id="${safeId}" class="ds-cred-pass"
               placeholder="${isStore ? (ds.hasCredentials ? "Stored (unchanged)" : "Password") : "N/A"}"
               aria-label="Password for ${escapeHtml(ds.name)}"
               autocomplete="new-password"
               ${!isStore ? "disabled" : ""}
               style="width:120px;padding:4px 8px;border:1px solid var(--br-border-strong);border-radius:4px;${!isStore ? "background:var(--br-surface-hover);opacity:0.6;" : ""}">
      </td>
      <td style="white-space:nowrap;">
        <span class="pill ${isIntegrated || ds.hasCredentials || isNone ? "ok" : ""}" id="ds-status-${safeId}">
          ${isIntegrated ? "Windows Auth" : (ds.hasCredentials ? "Stored" : (isNone ? "None" : "Prompt"))}
        </span>
        <button type="button" class="btn2 btn-sm" id="ds-btn-${safeId}" data-ds-save-id="${safeId}" style="margin-left:6px;">Validate &amp; Save</button>
      </td>
    </tr>
  `}).join("");
}

/**
 * Report-level connections. These are keyed by (report, data source name) rather than by a catalog
 * item id, because an embedded connection is not a catalog item at all - it lives inside the RDL.
 * Rows address themselves by their index in the cache so no composite key ever reaches a DOM id.
 */
function renderEmbeddedDataSourcesTable() {
  const section = document.getElementById("conn-embedded-section");
  const tbody = document.getElementById("conn-embedded-table");
  const count = document.getElementById("conn-embedded-count");
  if (!section || !tbody) return;

  const rows = embeddedDataSourcesCache || [];
  if (rows.length === 0) {
    section.style.display = "none";
    tbody.innerHTML = "";
    return;
  }

  section.style.display = "";
  const needing = rows.filter(r => !r.hasCredentials).length;
  if (count) {
    count.className = needing > 0 ? "pill orange" : "pill ok";
    count.textContent = needing > 0
      ? `${needing} of ${rows.length} need an account`
      : `${rows.length} configured`;
  }

  if (!tbody.dataset.embBound) {
    tbody.dataset.embBound = "1";
    tbody.addEventListener("change", (ev) => {
      const select = ev.target.closest("select[data-emb-mode]");
      if (select) onEmbeddedModeChange(select.dataset.embMode);
    });
    tbody.addEventListener("click", (ev) => {
      const btn = ev.target.closest("button[data-emb-save]");
      if (btn) saveEmbeddedCredentials(btn.dataset.embSave);
    });
  }

  tbody.innerHTML = rows.map((ds, index) => {
    const mode = ds.credentialRetrieval || (ds.hasCredentials ? "Store" : "Prompt");
    const isStore = mode === "Store";
    const isIntegrated = mode === "Integrated";
    const where = [ds.server, ds.database].filter(Boolean).join(" / ");
    const disabledStyle = isStore ? "" : "background:var(--br-surface-hover);opacity:0.6;";

    return `
    <tr>
      <td><strong>${escapeHtml(ds.reportName || "")}</strong><br><small style="color:var(--br-text-muted);">${escapeHtml(ds.reportPath || "/")}</small></td>
      <td><code style="font-size:11.5px;">${escapeHtml(ds.dataSourceName || "")}</code><br><small style="color:var(--br-text-muted);">${escapeHtml(ds.provider || "SQL")}</small></td>
      <td>
        <div style="font-size:12px;">${escapeHtml(where || "—")}</div>
        <small style="color:var(--br-text-muted);word-break:break-all;" title="${escapeHtml(ds.connectString || "")}">${escapeHtml((ds.connectString || "").slice(0, 60))}${(ds.connectString || "").length > 60 ? "…" : ""}</small>
      </td>
      <td>
        <select id="emb-mode-${index}" data-emb-mode="${index}"
                style="padding:4px 6px;border:1px solid var(--br-border-strong);border-radius:4px;font-size:12px;">
          <option value="Store" ${isStore ? "selected" : ""}>Store (Saved Account)</option>
          <option value="Integrated" ${isIntegrated ? "selected" : ""}>Integrated (Windows Login)</option>
          <option value="Prompt" ${mode === "Prompt" ? "selected" : ""}>Leave as-is (embedded)</option>
        </select>
      </td>
      <td>
        <input id="emb-user-${index}" placeholder="${isStore ? "e.g. sa or DOMAIN\\user" : "N/A"}"
               value="${escapeHtml(ds.userName || "")}" aria-label="User for ${escapeHtml(ds.dataSourceName || "")}"
               ${isStore ? "" : "disabled"}
               style="width:130px;padding:4px 8px;border:1px solid var(--br-border-strong);border-radius:4px;${disabledStyle}">
      </td>
      <td>
        <input type="password" id="emb-pass-${index}"
               placeholder="${isStore ? (ds.hasCredentials ? "Stored (unchanged)" : "Password") : "N/A"}"
               aria-label="Password for ${escapeHtml(ds.dataSourceName || "")}"
               autocomplete="new-password" ${isStore ? "" : "disabled"}
               style="width:120px;padding:4px 8px;border:1px solid var(--br-border-strong);border-radius:4px;${disabledStyle}">
      </td>
      <td style="white-space:nowrap;">
        <span class="pill ${ds.hasCredentials ? "ok" : ""}" id="emb-status-${index}">
          ${isIntegrated ? "Windows Auth" : (ds.hasCredentials ? "Stored" : "Embedded")}
        </span>
        <button type="button" class="btn2 btn-sm" data-emb-save="${index}" style="margin-left:6px;">Save</button>
      </td>
    </tr>
  `}).join("");
}

function onEmbeddedModeChange(index) {
  const isStore = document.getElementById(`emb-mode-${index}`)?.value === "Store";
  [`emb-user-${index}`, `emb-pass-${index}`].forEach(id => {
    const el = document.getElementById(id);
    if (!el) return;
    el.disabled = !isStore;
    el.style.background = isStore ? "" : "var(--br-surface-hover)";
    el.style.opacity = isStore ? "1" : "0.6";
  });
}

async function saveEmbeddedCredentials(index) {
  const row = (embeddedDataSourcesCache || [])[Number(index)];
  if (!row || !currentRun) return;

  const button = document.querySelector(`button[data-emb-save="${index}"]`);
  const mode = document.getElementById(`emb-mode-${index}`)?.value || "Prompt";
  const userName = document.getElementById(`emb-user-${index}`)?.value || "";
  const password = document.getElementById(`emb-pass-${index}`)?.value || "";

  if (button) { button.disabled = true; button.textContent = "Saving…"; }
  try {
    const result = await Api.setEmbeddedDataSourceCredentials(
      currentRun.id, row.reportId, row.dataSourceName, userName, password, mode);

    row.credentialRetrieval = result.credentialRetrieval || mode;
    row.hasCredentials = !!result.hasCredentials;
    row.userName = mode === "Store" ? userName : null;
    renderEmbeddedDataSourcesTable();
    showToast(`Saved credentials for ${row.dataSourceName}.`);
  } catch (err) {
    showToast(err.message || "Could not save these credentials.", true);
    if (button) { button.disabled = false; button.textContent = "Save"; }
  }
}

function readEmbeddedRemapRequest(dryRun) {
  const value = (id) => (document.getElementById(id)?.value || "").trim();
  return {
    findServer: value("emb-find-server"),
    replaceServer: value("emb-replace-server"),
    findDatabase: value("emb-find-db"),
    replaceDatabase: value("emb-replace-db"),
    dryRun
  };
}

async function previewEmbeddedRemap() {
  if (!currentRun) return;
  const box = document.getElementById("emb-remap-preview");
  const apply = document.getElementById("btn-emb-apply");
  const request = readEmbeddedRemapRequest(true);

  if (!request.findServer && !request.findDatabase) {
    showToast("Enter a server or database to find first.", true);
    return;
  }

  try {
    const result = await Api.remapEmbeddedDataSources(currentRun.id, request);
    const items = result.items || [];
    if (box) {
      box.style.display = "";
      box.innerHTML = items.length === 0
        ? `<span style="color:var(--br-text-muted);">Nothing matched - no staged report would change.</span>`
        : items.map(r => `
            <div style="margin-bottom:8px;">
              <strong>${escapeHtml(r.reportName || "")}</strong>
              ${(r.changes || []).map(c => `
                <div style="color:var(--br-text-muted);word-break:break-all;">
                  <code>${escapeHtml(c.dataSourceName)}</code>: ${escapeHtml(c.before)} → ${escapeHtml(c.after)}
                </div>`).join("")}
            </div>`).join("");
    }
    if (apply) apply.disabled = items.length === 0;
  } catch (err) {
    showToast(err.message || "Could not preview the remap.", true);
  }
}

async function applyEmbeddedRemap() {
  if (!currentRun) return;
  if (!confirm("Rewrite the staged report definitions with these connection changes?")) return;

  const apply = document.getElementById("btn-emb-apply");
  if (apply) apply.disabled = true;
  try {
    const result = await Api.remapEmbeddedDataSources(currentRun.id, readEmbeddedRemapRequest(false));
    showToast(`Remapped ${result.updatedCount} report${result.updatedCount === 1 ? "" : "s"}.`);
    const embedded = await Api.getEmbeddedDataSources(currentRun.id);
    embeddedDataSourcesCache = (embedded && embedded.items) || [];
    renderEmbeddedDataSourcesTable();
    const box = document.getElementById("emb-remap-preview");
    if (box) box.style.display = "none";
  } catch (err) {
    showToast(err.message || "Could not apply the remap.", true);
    if (apply) apply.disabled = false;
  }
}

function onDataSourceModeChange(dsId) {
  const mode = document.getElementById(`ds-mode-${dsId}`)?.value;
  const userEl = document.getElementById(`ds-user-${dsId}`);
  const passEl = document.getElementById(`ds-pass-${dsId}`);
  const isStore = mode === "Store";

  if (userEl) {
    userEl.disabled = !isStore;
    userEl.style.background = isStore ? "" : "var(--br-surface-hover)";
    userEl.style.opacity = isStore ? "1" : "0.6";
    userEl.placeholder = isStore ? "e.g. sa or DOMAIN\\user" : "N/A";
  }
  if (passEl) {
    passEl.disabled = !isStore;
    passEl.style.background = isStore ? "" : "var(--br-surface-hover)";
    passEl.style.opacity = isStore ? "1" : "0.6";
    passEl.placeholder = isStore ? "Password" : "N/A";
  }
}

let lastFailedDsId = null;

function showDataSourceError(dsName, message, detail, dsId = null, certUntrusted = false) {
  const box = document.getElementById("conn-ds-error-box");
  const titleEl = document.getElementById("conn-ds-error-title");
  const msgEl = document.getElementById("conn-ds-error-msg");
  const wrapEl = document.getElementById("conn-ds-error-details-wrap");
  const detailEl = document.getElementById("conn-ds-error-detail");
  const certFixWrap = document.getElementById("conn-ds-cert-fix-wrap");
  if (!box) return;

  lastFailedDsId = dsId;
  if (titleEl) titleEl.innerText = `Connection failed for '${dsName || "Data Source"}'`;
  if (msgEl) msgEl.innerText = message || "Could not connect to the data source server.";
  if (certFixWrap) {
    certFixWrap.style.display = certUntrusted ? "block" : "none";
  }
  if (wrapEl && detailEl) {
    if (detail && detail.trim()) {
      detailEl.innerText = detail;
      wrapEl.style.display = "block";
    } else {
      detailEl.innerText = "";
      wrapEl.style.display = "none";
    }
  }
  box.style.display = "block";
  box.scrollIntoView({ behavior: "smooth", block: "nearest" });
}

function hideDataSourceError() {
  lastFailedDsId = null;
  const box = document.getElementById("conn-ds-error-box");
  const certFixWrap = document.getElementById("conn-ds-cert-fix-wrap");
  if (certFixWrap) certFixWrap.style.display = "none";
  if (box) box.style.display = "none";
}

async function onToggleTrustSqlCert(checked) {
  beginActivity("trust-sql-cert", "Updating SQL Certificate Setting", checked ? "Enabling TrustServerCertificate for local validation & preview..." : "Requiring trusted SQL TLS certificates...", null);
  try {
    const s = await Api.getSettings();
    s["Preview.AllowUntrustedSqlCert"] = !!checked;
    await Api.updateSettings(s);
    const settingsToggle = document.getElementById("setting-allow-untrusted-sql");
    if (settingsToggle) settingsToggle.checked = !!checked;
    showToast(checked
      ? "Enabled trusting self-signed / internal SQL Server TLS certificates."
      : "Disabled trusting untrusted SQL Server TLS certificates.");
  } catch (err) {
    showToast("Could not update TLS certificate preference: " + err.message);
  } finally {
    endActivity("trust-sql-cert");
  }
}

async function trustSqlCertAndRetry() {
  const cb = document.getElementById("conn-ds-trust-cert");
  if (cb) cb.checked = true;
  await onToggleTrustSqlCert(true);
  if (lastFailedDsId) {
    await saveDataSourceCredentials(lastFailedDsId);
  }
}

async function onCredentialStorageModeChange(mode) {
  if (!currentRun) return;
  beginActivity("cred-mode", "Updating Credential Storage Mode", `Switching vault to ${mode}...`, null);
  try {
    const res = await Api.setCredentialMode(currentRun.id, mode);
    if (res && res.success) {
      currentRun.credentialMode = mode;
      showToast(`Credential vault switched to ${mode}.`);
    } else if (res?.message) {
      showToast(res.message);
    }
  } catch (err) {
    showToast("Could not update storage mode: " + err.message);
  } finally {
    endActivity("cred-mode");
  }
}

async function saveDataSourceCredentials(dsId) {
  if (!currentRun) return;
  const mode = document.getElementById(`ds-mode-${dsId}`)?.value || "Prompt";
  const user = document.getElementById(`ds-user-${dsId}`)?.value.trim() || "";
  const pass = document.getElementById(`ds-pass-${dsId}`)?.value || "";
  const connEl = document.getElementById(`ds-conn-${dsId}`);
  const rawConn = connEl?.value.trim() || "";
  // Do not echo redacted connection string masks back over the real staged value unless edited
  const connectString = connEl && rawConn === (connEl.dataset.initial || "").trim() ? "" : rawConn;
  const trustCert = document.getElementById("conn-ds-trust-cert")?.checked === true ? true : null;
  const pill = document.getElementById(`ds-status-${dsId}`);
  const btn = document.getElementById(`ds-btn-${dsId}`);
  const ds = dataSourcesCache.find(d => d.id === dsId);

  hideDataSourceError();
  if (pill) {
    pill.className = "pill run";
    pill.innerText = "Validating...";
  }

  return await withButtonProgress(
    btn,
    "Validating...",
    `Validating Data Source '${ds?.name || "SQL"}'`,
    async () => {
      try {
        const res = await Api.validateAndSaveDataSourceCredentials(
          currentRun.id, dsId, user, pass, mode, connectString, trustCert);
        if (!res || !res.success) {
          if (pill) {
            pill.className = "pill fail";
            pill.innerText = "Failed";
          }
          showDataSourceError(ds?.name || "Data Source", res?.message, res?.detail, dsId, !!res?.certUntrusted);
          showToast(`Validation failed: ${res?.message || "Connection error"}`);
          return;
        }

        if (ds) {
          ds.credentialRetrieval = mode;
          if (connectString) ds.connectString = connectString;
          ds.hasCredentials = res.hasCredentials;
          ds.userName = mode === "Store" && res.hasCredentials ? user : null;
        }
        const passEl = document.getElementById(`ds-pass-${dsId}`);
        if (passEl && mode === "Store") {
          passEl.value = "";
          passEl.placeholder = res.hasCredentials ? "Stored (unchanged)" : "Password";
        }
        if (pill) {
          const isOk = mode === "Integrated" || res.hasCredentials || mode === "None";
          pill.className = isOk ? "pill ok" : "pill";
          pill.innerText = mode === "Integrated" ? "Windows Auth" : (res.hasCredentials ? "Verified" : (mode === "None" ? "None" : "Prompt"));
        }
        showToast(res.message || `Data source verified and saved (${mode}).`);
      } catch (err) {
        if (pill) {
          pill.className = "pill fail";
          pill.innerText = "Failed";
        }
        showDataSourceError(ds?.name || "Data Source", err.message, "", dsId, false);
        showToast(`Failed to validate: ${err.message}`);
      }
    },
    `Testing ${mode} connection to database server...`
  );
}

function toggleSsrsAuthFields() {
  const mode = document.getElementById("conn-ssrs-auth").value;
  const isExplicit = mode === "WindowsExplicit" || mode === "Basic";
  const credsRow = document.getElementById("conn-ssrs-creds-row");
  const noteElem = document.getElementById("conn-ssrs-integrated-note");
  if (credsRow) credsRow.style.display = isExplicit ? "grid" : "none";
  if (noteElem) noteElem.style.display = isExplicit ? "none" : "block";
}

function toggleDestAuthFields() {
  const mode = document.getElementById("conn-dest-auth-mode").value;
  document.getElementById("conn-dest-creds-row").style.display = mode === "credentials" ? "grid" : "none";
  document.getElementById("conn-dest-token-row").style.display = mode === "token" ? "block" : "none";
}

async function testSsrsConnection() {
  // Same reasoning as testDestConnection below: a silent return leaves the operator clicking a
  // button that never reports anything.
  if (!currentRun) {
    showToast("Start or resume a migration run before testing the source connection.", true);
    return;
  }
  if (!validateRequiredInput("conn-ssrs-url", "Please enter your SSRS Report Server URL.")) return;
  const url = document.getElementById("conn-ssrs-url").value.trim();
  const mode = document.getElementById("conn-ssrs-auth").value;
  const credMode = document.getElementById("conn-storage-mode")?.value || null;
  let user = "";
  let pass = "";
  if (mode !== "Integrated") {
    if (!validateRequiredInput("conn-ssrs-user", "Please enter a Windows/Basic username.")) return;
    user = document.getElementById("conn-ssrs-user").value;
    pass = document.getElementById("conn-ssrs-pass").value;
  }

  const pill = document.getElementById("conn-ssrs-status-pill");
  pill.className = "pill run";
  pill.innerText = "Probing...";

  await withButtonProgress(
    "btn-test-ssrs",
    "Probing SSRS...",
    "Testing SSRS Server Connection",
    async () => {
      const res = await Api.testConnection(currentRun.id, url, user, pass, mode, credMode);
      if (res.success) {
        pill.className = "pill ok";
        pill.innerText = `Connected · ${res.version || "REST v2.0"} (${res.api || "Auto"})`;
        showToast("SSRS Connection verified successfully.");
      } else {
        pill.className = "pill fail";
        pill.innerText = "Connection failed";
        showToast(`SSRS connection failed: ${res.message || "Unreachable"}`);
      }
    },
    `Probing REST v2.0 / SOAP 2010 endpoints at ${url}...`
  );
}

async function testDestConnection(triggerBtnId = "btn-test-dest") {
  // A bare `return` here made the button do nothing at all — no request, no pill, no message, and
  // nothing in the server log, because the request was never sent. "Connect" appearing to be
  // ignored is the worst possible failure for the one control that gates publishing, so say so.
  if (!currentRun) {
    showToast("Start or resume a migration run before connecting the Bold Reports server.", true);
    return;
  }
  if (!validateRequiredInput("conn-dest-url", "Please enter your Bold Reports Server URL.")) return;
  const url = (document.getElementById("conn-dest-url")?.value || "").trim();
  const mode = document.getElementById("conn-dest-auth-mode")?.value || "credentials";
  if (mode === "credentials" && !validateRequiredInput("conn-dest-email", "Please enter your Bold Reports admin email.")) return;
  if (mode === "token" && !validateRequiredInput("conn-dest-token", "Please enter a Bearer JWT token.")) return;
  const email = (document.getElementById("conn-dest-email")?.value || "").trim();
  const pass = document.getElementById("conn-dest-pass")?.value || "";
  const token = (document.getElementById("conn-dest-token")?.value || "").trim();

  const pill = document.getElementById("conn-dest-status-pill");
  if (pill) {
    pill.className = "pill run";
    pill.innerText = "Connecting...";
  }

  await withButtonProgress(
    triggerBtnId,
    "Authenticating...",
    "Connecting to Bold Reports Server",
    async () => {
      const res = await Api.testDestinationConnection(
        currentRun.id,
        url,
        mode === "credentials" ? email : null,
        mode === "credentials" ? pass : null,
        mode === "token" ? token : null
      );

      if (res.success) {
        currentRun.destinationServerUrl = res.destinationUrl || url;
        destinationSessionCache = {
          destinationUrl: res.destinationUrl || url,
          bearerToken: mode === "token" ? token : ""
        };
        if (pill) {
          pill.className = "pill ok";
          pill.innerText = "Connected";
        }
        syncConnectionBridgeUI(!!currentRun.sourceServerUrl, true);
        showToast("Bold Reports connection verified. Ready for upload.");
      } else {
        if (pill) {
          pill.className = "pill fail";
          pill.innerText = "Failed";
        }
        showToast(`Bold Reports authentication failed: ${res.message}`, true);
      }
    },
    `Authenticating with ${url}...`
  );
}


function resetLocalRunState() {
  reportsCache = [];
  selectedReportIds = new Set();
  rdlCache = {};
  dataSourcesCache = [];
  embeddedDataSourcesCache = [];
  selectedValidationReportId = null;
  latestValidation = null;
  latestPollCache = null;
  valRenderVersion = Date.now();
  // These were previously left behind on "New Run", so a fresh run could still show the old
  // run's validation selection, paused flag and loaded-state.
  selectedReportsInitialized = false;
  libraryLoaded = false;
  libraryLoadError = null;
  validationSummaryCache = null;
  // Step 1's own state is per-run too: a queued .rpt batch, a preflight already run, and the two
  // result cards all describe the run that just ended, not the one being started.
  crystalPreflightLoaded = false;
  if (typeof clearCrystalQueue === "function") clearCrystalQueue();
  const convCard = document.getElementById("crystal-convert-progress-card");
  if (convCard) convCard.style.display = "none";
  const convLog = document.getElementById("crystal-live-log-box");
  if (convLog) convLog.textContent = "Waiting for conversion logs...";
  const lfPill = document.getElementById("lf-status-pill");
  if (lfPill) {
    lfPill.className = "pill";
    lfPill.textContent = "Ready";
  }
  const discBanner = document.getElementById("discovery-status-banner");
  if (discBanner) discBanner.style.display = "none";
  const step1Next = document.getElementById("btn-step1-next");
  if (step1Next) step1Next.style.display = "none";
  const uploadedTbody = document.getElementById("server-uploaded-reports-tbody");
  if (uploadedTbody) uploadedTbody.innerHTML = "";
  const migLogBox = document.getElementById("migration-live-log-box");
  if (migLogBox) migLogBox.textContent = "";
  if (typeof resetFidelityState === "function") resetFidelityState();
  if (typeof resetCrystalCompareCaches === "function") resetCrystalCompareCaches();
  isPaused = false;
  if (typeof valPollInterval !== "undefined" && valPollInterval) {
    clearInterval(valPollInterval);
    valPollInterval = null;
  }

  // Clear Step 2 DOM immediately so an already-open or quick-clicked Step 2 view
  // never shows rows or counters from the previous SSRS/Crystal run while refreshing.
  if (typeof applyValidationSummary === "function") {
    applyValidationSummary({ total: 0, passed: 0, failed: 0, needsManualCheck: 0, dataSourceOffline: 0, reports: [] });
  }
  if (typeof renderReportLibrary === "function") renderReportLibrary();
  if (typeof renderAssessmentTiles === "function") renderAssessmentTiles();
  if (typeof updateSelectedCountUI === "function") updateSelectedCountUI();
  if (typeof updateJourneyBadges === "function") {
    updateJourneyBadges({ status: currentRun?.status || "Draft", reportsTotal: 0, reportsValidated: 0, reportsUploaded: 0, itemsTotal: 0 });
  }
}

async function applyFormConnectionsToCurrentRun() {
  if (typeof currentSourceEntryMode === "string" && currentSourceEntryMode !== "live") {
    await applyOptionalDestinationConnectionToCurrentRun();
    return;
  }

  const ssrsUrl = (document.getElementById("conn-ssrs-url")?.value || "").trim();
  const ssrsMode = document.getElementById("conn-ssrs-auth")?.value || "Integrated";
  const credMode = document.getElementById("conn-storage-mode")?.value || null;
  const ssrsUser = ssrsMode !== "Integrated" ? (document.getElementById("conn-ssrs-user")?.value || "") : "";
  const ssrsPass = ssrsMode !== "Integrated" ? (document.getElementById("conn-ssrs-pass")?.value || "") : "";

  const ssrsRes = await Api.testConnection(currentRun.id, ssrsUrl, ssrsUser, ssrsPass, ssrsMode, credMode);
  if (!ssrsRes || !ssrsRes.success) {
    throw new Error(ssrsRes?.message || "Could not connect to SSRS server.");
  }

  // Re-apply destination connection if the user already filled it in
  await applyOptionalDestinationConnectionToCurrentRun();
}

async function saveAndDiscoverCatalog(forceRescan = false) {
  if (!currentRun) return;
  if (!validateRequiredInput("conn-ssrs-url", "Please enter your SSRS Report Server URL before discovering.")) return;
  const btn = document.getElementById("btn-discover-primary");
  const btnFooter = null;

  try {
    const existingPoll = await Api.pollState(currentRun.id);
    if (existingPoll && existingPoll.itemsTotal > 0) {
      const confirmed = await confirmRescanModal(existingPoll);
      if (!confirmed) return;

      beginActivity("discover", "Preparing Fresh Migration Run", "Connecting to SSRS & Bold Reports...", 5);
      // Start a brand-new run so old items, edits, and validation results are discarded cleanly
      const ssrsUrl = (document.getElementById("conn-ssrs-url")?.value || "").trim();
      await Api.abandonRun(currentRun.id);
      currentRun = await Api.createOrGetRun("SSRS Live Migration", ssrsUrl, true);
      resetLocalRunState();
      await applyFormConnectionsToCurrentRun();
    } else {
      const formSsrsUrl = (document.getElementById("conn-ssrs-url")?.value || "").trim();
      if (!currentRun.sourceServerUrl || currentRun.sourceServerUrl !== formSsrsUrl) {
        await applyFormConnectionsToCurrentRun();
      }
    }

    setButtonLoading(btn, true, "Discovering Catalog...");
    setButtonLoading(btnFooter, true, "Discovering Catalog...");
    beginActivity("discover", "Discovering SSRS Catalog", "Fetching folders, data sources, datasets, and reports...", 15);
    showToast("Scanning SSRS catalog: folders, data sources, datasets, and reports...");

    // 1. Trigger Fetch and poll until discovery populates items (up to ~18s)
    await Api.fetchEstate(currentRun.id);

    // Poll to a terminal state rather than for a fixed number of ticks: a large estate takes
    // longer than the old ~18s budget, and falling through used to look like success.
    const discovery = await pollUntil(
      p => (p.itemsTotal || 0) > 0 && p.status !== "Fetching",
      {
        intervalMs: 600,
        timeoutMs: 300000,
        onTick: (p, progress) => updateActivity(
          "discover",
          `Discovered ${p.itemsTotal || 0} catalog items (${p.reportsTotal || 0} reports)...`,
          Math.min(55, 15 + Math.round(progress * 40))
        )
      }
    );

    if (discovery.timedOut) {
      showToast("Discovery is taking longer than expected and is still running on the server. Re-open Step 2 shortly to see the catalog.");
      return;
    }

    // 2. Trigger Assessment check and poll until status reaches Analysed
    updateActivity("discover", "Evaluating RDL schemas, parameters, and compatibility rules...", 65, "Running Compatibility Assessment");
    await Api.checkEstate(currentRun.id);

    const assessment = await pollUntil(p => p.status === "Analysed", {
      intervalMs: 500,
      timeoutMs: 300000,
      onTick: p => updateActivity("discover", `Analysing ${p.reportsTotal || 0} reports...`, 80)
    });

    if (assessment.timedOut) {
      await refreshConnectionsState();
      await refreshLibraryState();
      showToast("Compatibility assessment is still running on the server. The report list will fill in as it finishes.");
      return;
    }

    updateActivity("discover", `Analysed ${assessment.poll?.reportsTotal || 0} reports.`, 90);

    // 3. Refresh caches and stay on Step 1 so the user can enter discovered data source credentials
    await refreshConnectionsState();
    await refreshLibraryState();
    updateActivity("discover", "Catalog and data sources ready.", 100);

    const dsBannerNeedsAction = document.getElementById("s1-ds-summary-banner")?.classList.contains("needs-action");
    const anyDataSources = (dataSourcesCache || []).length + (embeddedDataSourcesCache || []).length;
    if (anyDataSources > 0 && dsBannerNeedsAction) {
      showToast("Catalog discovered! Enter SQL data source credentials in the slide-over drawer.");
      openDataSourcesDrawer();
    } else {
      showToast("Catalog discovered and assessed! Ready for Step 2.");
      switchTab("assess");
    }
  } catch (err) {
    showToast("Discovery error: " + err.message);
  } finally {
    endActivity("discover");
    setButtonLoading(btn, false);
    setButtonLoading(btnFooter, false);
  }
}

async function runBulkRemap(dryRun) {
  if (!currentRun) return;
  const payload = {
    findServer: (document.getElementById("remap-find-server")?.value || "").trim() || null,
    replaceServer: (document.getElementById("remap-replace-server")?.value || "").trim() || null,
    findDatabase: (document.getElementById("remap-find-db")?.value || "").trim() || null,
    replaceDatabase: (document.getElementById("remap-replace-db")?.value || "").trim() || null,
    credentialRetrieval: (document.getElementById("remap-auth-mode")?.value || "").trim() || null,
    userName: (document.getElementById("remap-username")?.value || "").trim() || null,
    password: document.getElementById("remap-password")?.value || null,
    trustServerCertificate: !!document.getElementById("conn-ds-trust-cert")?.checked,
    dryRun: !!dryRun
  };

  const btnId = dryRun ? "btn-preview-remap" : "btn-apply-remap";
  const box = document.getElementById("remap-preview-box");

  await withButtonProgress(
    btnId,
    dryRun ? "Previewing..." : "Applying...",
    dryRun ? "Previewing Bulk Data Source Remap" : "Applying Bulk Data Source Remap",
    async () => {
      try {
        const res = await Api.bulkRemapDataSources(currentRun.id, payload);
        if (!res.success) {
          showToast(res.message || "Bulk remap failed.");
          return;
        }
        const items = res.items || [];
        if (box) {
          box.style.display = "block";
          box.innerHTML = items.length === 0
            ? `<span style="font-size:12px;color:var(--br-text-muted);">No staged data sources to remap yet. Discover catalog first.</span>`
            : `
              <div style="font-size:12px;font-weight:600;margin-bottom:6px;color:var(--br-text);">
                ${dryRun ? `Preview: ${res.updatedCount} of ${res.total} data source(s) will be updated` : `Applied changes to ${res.updatedCount} of ${res.total} data source(s)`}
              </div>
              <div class="table-scroll" style="max-height:190px;">
                <table>
                  <thead><tr><th>Data Source</th><th>Before</th><th>After</th><th>Changed</th></tr></thead>
                  <tbody>
                    ${items.map(i => `
                      <tr>
                        <td><strong>${escapeHtml(i.name)}</strong></td>
                        <td style="font-family:var(--br-font-mono);font-size:11.5px;">${escapeHtml(i.before || "(empty)")}</td>
                        <td style="font-family:var(--br-font-mono);font-size:11.5px;">${escapeHtml(i.after || "(empty)")}</td>
                        <td><span class="pill ${i.changed ? "ok" : ""}" style="font-size:11px;">${i.changed ? "Yes" : "No"}</span></td>
                      </tr>`).join("")}
                  </tbody>
                </table>
              </div>`;
        }
        showToast(dryRun
          ? `Remap preview ready (${res.updatedCount} change(s)).`
          : `Updated ${res.updatedCount} data source(s) in staging.`);
        if (!dryRun) {
          await refreshConnectionsState();
        }
      } catch (err) {
        showToast("Bulk remap error: " + err.message);
      }
    }
  );
}

// -----------------------------------------------------------------------------
// Crystal Reports (.rpt) Step 1 Intake, Preflight, Credentials & Conversion
// -----------------------------------------------------------------------------

let crystalLastPreflightReport = null;
let crystalLastCredStatus = null;

function openCrystalSetupDrawer() {
  document.getElementById("drawer-crystal-backdrop")?.classList.add("open");
  document.getElementById("drawer-crystal-setup")?.classList.add("open");
  if (currentRun) refreshCrystalCredStatus();
  if (!crystalPreflightLoaded) runCrystalPreflight(false);
}

function closeCrystalSetupDrawer() {
  document.getElementById("drawer-crystal-backdrop")?.classList.remove("open");
  document.getElementById("drawer-crystal-setup")?.classList.remove("open");
  syncCrystalSetupSummaryStrip();
}

function bindCrystalConnectionsEvents() {
  const pane = document.getElementById("src-mode-crystal");
  if (!pane || pane.dataset.crystalBound === "1") return;
  pane.dataset.crystalBound = "1";

  const inputPills = document.getElementById("crystal-input-pills");
  if (inputPills) {
    inputPills.addEventListener("click", (ev) => {
      const btn = ev.target.closest("[data-crystal-input]");
      if (!btn) return;
      setCrystalInputMethod(btn.dataset.crystalInput);
    });
  }

  const dbModePills = document.getElementById("crystal-db-mode-pills");
  if (dbModePills) {
    dbModePills.addEventListener("click", (ev) => {
      const btn = ev.target.closest("[data-crystal-db-mode]");
      if (!btn) return;
      setCrystalDbMode(btn.dataset.crystalDbMode);
    });
  }

  const fileInput = document.getElementById("crystal-file-input");
  const folderInput = document.getElementById("crystal-folder-input");
  document.getElementById("btn-crystal-pick-files")?.addEventListener("click", (ev) => {
    ev.stopPropagation();
    fileInput?.click();
  });
  document.getElementById("btn-crystal-pick-folder")?.addEventListener("click", (ev) => {
    ev.stopPropagation();
    folderInput?.click();
  });
  fileInput?.addEventListener("change", (ev) => {
    if (ev.target.files?.length) addCrystalFiles(ev.target.files);
    ev.target.value = "";
  });
  folderInput?.addEventListener("change", (ev) => {
    if (ev.target.files?.length) addCrystalFiles(ev.target.files);
    ev.target.value = "";
  });

  const dropzone = document.getElementById("crystal-dropzone");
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
        addCrystalFiles(ev.dataTransfer.files);
      }
    });
  }

  document.getElementById("btn-crystal-clear-queue")?.addEventListener("click", clearCrystalQueue);

  const queueList = document.getElementById("crystal-queued-list");
  if (queueList) {
    queueList.addEventListener("click", (ev) => {
      const btn = ev.target.closest("[data-crystal-remove-idx]");
      if (!btn) return;
      const idx = parseInt(btn.dataset.crystalRemoveIdx, 10);
      if (Number.isInteger(idx) && idx >= 0 && idx < crystalQueuedFiles.length) {
        crystalQueuedFiles.splice(idx, 1);
        renderCrystalQueue();
      }
    });
  }

  document.getElementById("btn-crystal-preflight")?.addEventListener("click", () => runCrystalPreflight(true, "btn-crystal-preflight"));
  document.getElementById("btn-crystal-drawer-preflight")?.addEventListener("click", () => runCrystalPreflight(true, "btn-crystal-drawer-preflight"));
  document.getElementById("btn-crystal-runtime-recheck")?.addEventListener("click", async () => {
    const btn = document.getElementById("btn-crystal-runtime-recheck");
    await withButtonProgress(btn, "Checking...", "Re-checking Crystal Runtime", async () => {
      if (typeof refreshCapabilitiesAndGate === "function") await refreshCapabilitiesAndGate();
      await runCrystalPreflight(false);
    });
  });
  document.getElementById("btn-crystal-save-creds")?.addEventListener("click", () => saveCrystalCredsAction(false));
  document.getElementById("btn-crystal-convert")?.addEventListener("click", startCrystalDiscoveryAndConversion);

  [
    "crystal-designer-mode",
    "crystal-marker-style",
    "crystal-repair-expressions",
    "crystal-keep-evidence",
    "crystal-ai-enabled",
    "crystal-data-folders"
  ].forEach(id => {
    document.getElementById(id)?.addEventListener("change", () => {
      crystalOptionsDirty = true;
      syncCrystalSetupSummaryStrip();
    });
  });
}

function syncCrystalSetupSummaryStrip() {
  const banner = document.getElementById("crystal-setup-banner");
  const titleEl = document.getElementById("crystal-setup-banner-title");
  const subEl = document.getElementById("crystal-setup-banner-sub");
  const btnEl = document.getElementById("btn-open-crystal-drawer");
  if (!banner || !titleEl || !subEl) return;

  banner.classList.remove("needs-action", "resolved");

  const probes = crystalLastPreflightReport?.probes || [];
  const hasFail = probes.some(p => (p.status || "").toLowerCase() === "fail");
  const licOk = !!(crystalLastCredStatus?.licenseConfigured ?? crystalLastCredStatus?.hasLicenseKey ?? crystalLastCredStatus?.boldLicenseConfigured);
  const dbOk = !!(crystalLastCredStatus?.databaseLogonsConfigured ?? crystalLastCredStatus?.hasDatabaseLogons);
  const aiOn = !!document.getElementById("crystal-ai-enabled")?.checked;
  const designerMode = document.getElementById("crystal-designer-mode")?.value || "auto";

  const runtimeState = !crystalPreflightLoaded
    ? "Checking runtime..."
    : (crystalLastPreflightReport?.ready ? "Runtime Ready" : "Action Required");
  // A Bold Reports license is recommended, not required: conversion runs without one, so a
  // missing key is never "Action Required" — it only means rendered previews may carry an
  // evaluation watermark or a page limit.
  const licState = crystalLastCredStatus === null
    ? "License Checking"
    : (licOk ? "License Configured" : "License Optional");
  const dbState = dbOk ? "DB Logons Stored" : "DB Optional";
  const aiState = aiOn ? "AI On" : "AI Off";

  subEl.textContent = `${runtimeState} · ${licState} · ${dbState} · Designer: ${designerMode} · ${aiState}`;

  if (crystalPreflightLoaded && hasFail) {
    banner.classList.add("needs-action");
    titleEl.textContent = "Runtime / Setup Attention Needed";
    if (btnEl) btnEl.textContent = "Fix Setup →";
  } else if (crystalPreflightLoaded && crystalLastPreflightReport?.ready && licOk) {
    banner.classList.add("resolved");
    titleEl.textContent = "Crystal Runtime, License & Options Ready";
    if (btnEl) btnEl.textContent = "Setup & Options →";
  } else if (crystalPreflightLoaded && crystalLastPreflightReport?.ready) {
    banner.classList.add("resolved");
    titleEl.textContent = "Crystal Runtime Ready — License Optional";
    if (btnEl) btnEl.textContent = "Add License & Options →";
  } else {
    titleEl.textContent = "Runtime, License & Conversion Options";
    if (btnEl) btnEl.textContent = "Setup & Options →";
  }
}

function setCrystalInputMethod(method) {
  crystalInputMethod = method === "folder" ? "folder" : "upload";
  const uploadBox = document.getElementById("crystal-input-upload");
  const folderBox = document.getElementById("crystal-input-folder");
  if (uploadBox) uploadBox.style.display = crystalInputMethod === "upload" ? "block" : "none";
  if (folderBox) folderBox.style.display = crystalInputMethod === "folder" ? "block" : "none";
  document.querySelectorAll("#crystal-input-pills .seg-btn").forEach(btn => {
    btn.classList.toggle("active", btn.dataset.crystalInput === crystalInputMethod);
  });
}

function setCrystalDbMode(mode) {
  crystalDbInputMode = mode === "raw" ? "raw" : "structured";
  const sBox = document.getElementById("crystal-db-structured");
  const rBox = document.getElementById("crystal-db-raw");
  if (sBox) sBox.style.display = crystalDbInputMode === "structured" ? "grid" : "none";
  if (rBox) rBox.style.display = crystalDbInputMode === "raw" ? "block" : "none";
  document.querySelectorAll("#crystal-db-mode-pills .seg-btn").forEach(btn => {
    btn.classList.toggle("active", btn.dataset.crystalDbMode === crystalDbInputMode);
  });
}

function addCrystalFiles(fileList) {
  const incoming = Array.from(fileList || []);
  let added = 0;
  let skipped = 0;
  const existingKeys = new Set(crystalQueuedFiles.map(f => `${f.webkitRelativePath || f.name}::${f.size}`));

  for (const file of incoming) {
    if (!file.name.toLowerCase().endsWith(".rpt")) {
      skipped++;
      continue;
    }
    const key = `${file.webkitRelativePath || file.name}::${file.size}`;
    if (!existingKeys.has(key)) {
      existingKeys.add(key);
      crystalQueuedFiles.push(file);
      added++;
    }
  }

  renderCrystalQueue();
  if (added === 0 && skipped > 0) {
    showToast("No .rpt files found in the selection (non-.rpt files were ignored).", true);
  } else if (skipped > 0) {
    showToast(`Queued ${added} .rpt file(s); skipped ${skipped} non-.rpt file(s).`);
  }
}

function clearCrystalQueue() {
  crystalQueuedFiles = [];
  renderCrystalQueue();
}

function renderCrystalQueue() {
  const bar = document.getElementById("crystal-queued-bar");
  const summary = document.getElementById("crystal-queued-summary");
  const list = document.getElementById("crystal-queued-list");
  if (!bar || !summary || !list) return;

  if (crystalQueuedFiles.length === 0) {
    bar.style.display = "none";
    list.style.display = "none";
    list.innerHTML = "";
    return;
  }

  const totalBytes = crystalQueuedFiles.reduce((acc, f) => acc + (f.size || 0), 0);
  const sizeLabel = totalBytes > 1048576 ? `${(totalBytes / 1048576).toFixed(1)} MB` : `${Math.max(1, Math.round(totalBytes / 1024))} KB`;
  bar.style.display = "flex";
  summary.innerText = `${crystalQueuedFiles.length} .rpt file${crystalQueuedFiles.length === 1 ? "" : "s"} queued (${sizeLabel})`;
  list.style.display = "block";
  list.innerHTML = crystalQueuedFiles.map((f, idx) => {
    const rel = f.webkitRelativePath || f.name;
    const kb = Math.max(1, Math.round((f.size || 0) / 1024));
    return `
      <div class="crystal-queue-item">
        <span class="mono" style="overflow:hidden;text-overflow:ellipsis;white-space:nowrap;" title="${escapeHtml(rel)}">${escapeHtml(rel)}</span>
        <span style="display:flex;align-items:center;gap:8px;flex-shrink:0;">
          <small style="color:var(--br-text-muted);">${kb} KB</small>
          <button type="button" class="btn-ghost btn-sm" style="height:24px;padding:0 6px;font-size:11px;" data-crystal-remove-idx="${idx}" aria-label="Remove ${escapeHtml(rel)}">✕</button>
        </span>
      </div>`;
  }).join("");
}

function syncCrystalOptionDefaultsFromSettings(s) {
  if (!s || crystalOptionsDirty) return;
  const designerEl = document.getElementById("crystal-designer-mode");
  const markerEl = document.getElementById("crystal-marker-style");
  const repairEl = document.getElementById("crystal-repair-expressions");
  const keepEl = document.getElementById("crystal-keep-evidence");
  const aiEl = document.getElementById("crystal-ai-enabled");
  const dfEl = document.getElementById("crystal-data-folders");

  if (designerEl && s["Conversion.DesignerMode"]) designerEl.value = s["Conversion.DesignerMode"];
  if (markerEl && s["Conversion.MarkerStyle"]) markerEl.value = s["Conversion.MarkerStyle"];
  if (repairEl && s["Conversion.RepairExpressions"] !== undefined) repairEl.checked = !!s["Conversion.RepairExpressions"];
  if (keepEl && s["Conversion.KeepEvidence"] !== undefined) keepEl.checked = !!s["Conversion.KeepEvidence"];
  if (aiEl && s["Conversion.AiEnabled"] !== undefined) aiEl.checked = !!s["Conversion.AiEnabled"];
  if (dfEl && s["Conversion.DataFolders"] && !dfEl.value) dfEl.value = s["Conversion.DataFolders"];
  if (s["Conversion.Evidence"]) setCrystalEvidenceTier(s["Conversion.Evidence"]);
  else if (s["Conversion.KeepEvidence"] === false) setCrystalEvidenceTier("none");
  syncCrystalSetupSummaryStrip();
}

function syncCrystalRuntimeGateUI(caps = null) {
  const c = (caps && caps.crystal) || (typeof hostCapabilities !== "undefined" ? hostCapabilities?.crystal : null);
  const preflightFailsRuntime = crystalPreflightLoaded &&
    (crystalLastPreflightReport?.probes || []).some(p =>
      (p.id === "os" || p.id === "crystal-runtime" || p.id === "crpe32" || p.id === "worker-tools") &&
      (p.status || "").toLowerCase() === "fail");

  const disabled = (c && c.installed === false) || preflightFailsRuntime;
  const banner = document.getElementById("crystal-runtime-disabled-banner");
  const msgEl = document.getElementById("crystal-runtime-disabled-msg");
  const convertBtn = document.getElementById("btn-crystal-convert");
  const dropzone = document.getElementById("crystal-dropzone");
  const pickFiles = document.getElementById("btn-crystal-pick-files");
  const pickFolder = document.getElementById("btn-crystal-pick-folder");
  const folderPath = document.getElementById("crystal-folder-path");
  const browseDisk = document.getElementById("btn-crystal-browse-disk");

  if (banner) {
    banner.style.display = disabled ? "block" : "none";
  }
  if (msgEl && c?.missingPackagesMessage) {
    msgEl.textContent = c.missingPackagesMessage;
  }
  [convertBtn, pickFiles, pickFolder, browseDisk].forEach(el => {
    if (el) el.disabled = !!disabled;
  });
  if (folderPath) folderPath.disabled = !!disabled;
  if (dropzone) dropzone.classList.toggle("is-disabled", !!disabled);
}

async function runCrystalPreflight(showProgress = true, btnId = "btn-crystal-preflight") {
  const listEl = document.getElementById("crystal-preflight-list");
  const pillEl = document.getElementById("crystal-preflight-pill");
  const drawerPillEl = document.getElementById("crystal-preflight-drawer-pill");
  const folderPath = crystalInputMethod === "folder"
    ? (document.getElementById("crystal-folder-path")?.value || "").trim() || null
    : null;

  const setPreflightPills = (cls, text) => {
    [pillEl, drawerPillEl].forEach(el => {
      if (el) {
        el.className = cls;
        el.innerText = text;
      }
    });
  };

  const exec = async () => {
    try {
      setPreflightPills("pill run", "Checking...");
      const report = await Api.getCrystalPreflight(folderPath);
      crystalLastPreflightReport = report;
      crystalPreflightLoaded = true;
      renderCrystalPreflightReport(report);
      syncCrystalSetupSummaryStrip();
      syncCrystalRuntimeGateUI();
    } catch (err) {
      setPreflightPills("pill fail", "Check Failed");
      if (listEl) {
        listEl.innerHTML = `<div class="crystal-probe-row is-fail"><div><strong>Preflight Error</strong><div style="margin-top:2px;">${escapeHtml(err.message)}</div></div></div>`;
      }
      syncCrystalSetupSummaryStrip();
      syncCrystalRuntimeGateUI();
    }
  };

  if (showProgress) {
    await withButtonProgress(btnId, "Checking...", "Running Crystal Preflight", exec, "Probing Crystal runtime, crpe32.dll, license, and snapshot tools...");
  } else {
    await exec();
  }
}

function renderCrystalPreflightReport(report) {
  const listEl = document.getElementById("crystal-preflight-list");
  const pillEl = document.getElementById("crystal-preflight-pill");
  const drawerPillEl = document.getElementById("crystal-preflight-drawer-pill");
  if (!listEl) return;

  const probes = report?.probes || [];
  const hasFail = probes.some(p => (p.status || "").toLowerCase() === "fail");
  const hasWarn = probes.some(p => (p.status || "").toLowerCase() === "warn");

  let pillCls = "pill warn";
  let pillTxt = "Check Probes";
  if (report?.ready && !hasWarn) {
    pillCls = "pill ok";
    pillTxt = "Ready";
  } else if (hasFail) {
    pillCls = "pill fail";
    pillTxt = "Action Required";
  } else if (hasWarn) {
    pillCls = "pill ok";
    pillTxt = "Runtime Ready (Optional)";
  } else if (report?.ready) {
    pillCls = "pill ok";
    pillTxt = "Ready";
  }

  [pillEl, drawerPillEl].forEach(el => {
    if (el) {
      el.className = pillCls;
      el.innerText = pillTxt;
    }
  });

  if (probes.length === 0) {
    listEl.innerHTML = `<div style="font-size:12.5px;color:var(--br-text-muted);">No preflight probes returned by server.</div>`;
    return;
  }

  listEl.innerHTML = probes.map(p => {
    const st = (p.status || "Pass").toLowerCase();
    const rowCls = st === "fail" ? " is-fail" : (st === "warn" ? " is-warn" : "");
    const badgeCls = st === "fail" ? "pill fail" : (st === "warn" ? "pill warn" : "pill ok");
    const badgeText = st === "fail" ? "✕ Fail" : (st === "warn" ? "⚠ Warn" : "✓ Pass");
    const safeUrl = sanitizeExternalUrl(p.articleUrl);

    return `
      <div class="crystal-probe-row${rowCls}">
        <span class="${badgeCls}" style="font-size:11px;flex-shrink:0;">${badgeText}</span>
        <div style="min-width:0;flex:1;">
          <strong style="color:var(--br-text);">${escapeHtml(p.name || p.id)}</strong>
          ${p.detail ? `<div style="color:var(--br-text-secondary);margin-top:2px;">${escapeHtml(p.detail)}</div>` : ""}
          ${p.remedy ? `<div style="color:var(--br-text-muted);font-size:11.5px;margin-top:3px;"><strong>Remedy:</strong> ${escapeHtml(p.remedy)}</div>` : ""}
          ${safeUrl ? `<a href="${escapeHtml(safeUrl)}" target="_blank" rel="noopener noreferrer" style="font-size:11.5px;color:var(--br-accent);font-weight:600;display:inline-block;margin-top:3px;">View Knowledge Base ↗</a>` : ""}
        </div>
      </div>`;
  }).join("");
}

async function refreshCrystalCredStatus() {
  if (!currentRun) return;
  try {
    const s = await Api.getCrystalCredentialsStatus(currentRun.id);
    if (!s) return;
    crystalLastCredStatus = s;

    const licPill = document.getElementById("crystal-license-status-pill");
    const licOffline = document.getElementById("crystal-license-offline");
    const dbPill = document.getElementById("crystal-db-status-pill");
    const aiPill = document.getElementById("crystal-ai-status-pill");

    const licOk = !!(s.licenseConfigured ?? s.hasLicenseKey ?? s.boldLicenseConfigured);
    const licSrc = s.licenseSource || s.boldLicenseSource || "";
    if (licPill) {
      licPill.className = licOk ? "pill ok" : "pill warn";
      licPill.innerText = licOk ? `Configured${licSrc ? ` from ${licSrc}` : ""}` : "Required";
    }
    if (licOffline && s.isOfflineKey !== undefined) {
      licOffline.checked = !!s.isOfflineKey;
    }

    const dbOk = !!(s.databaseLogonsConfigured ?? s.hasDatabaseLogons);
    if (dbPill) {
      dbPill.className = dbOk ? "pill ok" : "pill";
      dbPill.innerText = dbOk ? "Configured" : "None stored";
    }

    const aiOk = !!(s.aiKeyConfigured ?? s.hasAiKey ?? s.anthropicKeyConfigured ?? s.hasAnthropicKey);
    const providerLabel = s.aiProviderName ? `${s.aiProviderName}${s.aiModel ? ` (${s.aiModel})` : ""}` : "Settings -> AI";
    if (aiPill) {
      aiPill.className = aiOk ? "pill ok" : "pill warn";
      aiPill.innerText = aiOk ? `${providerLabel} · Key Ready` : "No Key in Settings -> AI";
    }
    syncCrystalSetupSummaryStrip();
  } catch { }
}

function buildCrystalCredentialPayload() {
  const licenseKey = (document.getElementById("crystal-license-key")?.value || "").trim() || null;
  const isOfflineKey = !!document.getElementById("crystal-license-offline")?.checked;
  const clearDatabaseLogons = !!document.getElementById("crystal-clear-db-logons")?.checked;

  let databaseLogonsJson = null;
  if (!clearDatabaseLogons) {
    if (crystalDbInputMode === "raw") {
      const raw = (document.getElementById("crystal-db-logons")?.value || "").trim();
      if (raw) {
        let parsed;
        try {
          parsed = JSON.parse(raw);
        } catch {
          throw new Error("Database Logons JSON is not valid JSON.");
        }
        if (!Array.isArray(parsed)) {
          throw new Error('Database Logons JSON must be a JSON array, e.g. [{"server":"...","database":"...","user":"...","password":"..."}].');
        }
        databaseLogonsJson = JSON.stringify(parsed);
      }
    } else {
      const server = (document.getElementById("crystal-db-server")?.value || "").trim();
      const database = (document.getElementById("crystal-db-name")?.value || "").trim();
      const user = (document.getElementById("crystal-db-user")?.value || "").trim();
      const password = document.getElementById("crystal-db-pass")?.value || "";
      if (server || database || user || password) {
        databaseLogonsJson = JSON.stringify([{ server, database, user, password }]);
      }
    }
  }

  return {
    licenseKey,
    isOfflineKey,
    databaseLogonsJson,
    anthropicApiKey: null,
    clearAnthropicKey: false,
    clearDatabaseLogons
  };
}

function clearCrystalSensitiveInputs() {
  ["crystal-license-key", "crystal-db-logons", "crystal-db-pass"].forEach(id => {
    const el = document.getElementById(id);
    if (el) el.value = "";
  });
  ["crystal-clear-db-logons"].forEach(id => {
    const el = document.getElementById(id);
    if (el) el.checked = false;
  });
}

async function saveCrystalCredsAction(silent = false) {
  if (!currentRun) return;
  let payload;
  try {
    payload = buildCrystalCredentialPayload();
  } catch (err) {
    showToast(err.message, true);
    return false;
  }

  const exec = async () => {
    try {
      await Api.saveCrystalCredentials(currentRun.id, payload);
      clearCrystalSensitiveInputs();
      await refreshCrystalCredStatus();
      await runCrystalPreflight(false);
      if (!silent) showToast("Crystal keys and options saved (stored securely; never echoed).");
      return true;
    } catch (err) {
      showToast("Failed to save Crystal credentials: " + err.message, true);
      return false;
    }
  };

  if (silent) return await exec();
  return await withButtonProgress("btn-crystal-save-creds", "Saving Keys...", "Saving Crystal Credentials", exec, "Storing write-only keys in run credential vault...");
}

async function applyOptionalDestinationConnectionToCurrentRun() {
  if (!currentRun) return;
  const destUrl = (document.getElementById("conn-dest-url")?.value || "").trim();
  const destMode = document.getElementById("conn-dest-auth-mode")?.value || "credentials";
  const destEmail = (document.getElementById("conn-dest-email")?.value || "").trim();
  const destPass = document.getElementById("conn-dest-pass")?.value || "";
  const destToken = (document.getElementById("conn-dest-token")?.value || "").trim();

  if (destUrl && !currentRun.destinationServerUrl
    && ((destMode === "credentials" && destEmail && destPass) || (destMode === "token" && destToken))) {
    try {
      const res = await Api.testDestinationConnection(
        currentRun.id,
        destUrl,
        destMode === "credentials" ? destEmail : null,
        destMode === "credentials" ? destPass : null,
        destMode === "token" ? destToken : null
      );
      if (res?.success) {
        currentRun.destinationServerUrl = res.destinationUrl || destUrl;
        const pill = document.getElementById("conn-dest-status-pill");
        if (pill) {
          pill.className = "pill ok";
          pill.innerText = "Connected";
        }
      }
    } catch {
      // Optional during intake/conversion; operator can verify Target connection again in Step 3.
    }
  }
}

async function applyCrystalDestIfEntered() {
  return applyOptionalDestinationConnectionToCurrentRun();
}

async function refreshCrystalConversionProgress(knownPoll = null) {
  if (!currentRun) return;
  const card = document.getElementById("crystal-convert-progress-card");
  const phaseEl = document.getElementById("crystal-progress-phase");
  const countsEl = document.getElementById("crystal-progress-counts");
  const barEl = document.getElementById("crystal-progress-bar");
  const logEl = document.getElementById("crystal-live-log-box");
  if (!card) return;

  // The poller reaches here on any Step 1 tab, so the card has to refuse to appear outside the
  // Crystal workflow rather than rely on its caller.
  if (!isCrystalRun() && currentSourceEntryMode !== "crystal") {
    card.style.display = "none";
    return;
  }

  const poll = knownPoll || await Api.pollState(currentRun.id).catch(() => null);
  if (!poll) return;

  const isConverting = poll.status === "Converting" || (poll.reportsConverting || 0) > 0;
  if (!isConverting && card.style.display === "none") return;

  card.style.display = "block";
  const total = poll.reportsTotal || 0;
  const converted = poll.reportsConverted || 0;
  const converting = poll.reportsConverting || 0;
  const pct = total > 0 ? Math.min(isConverting ? 99 : 100, Math.round((converted / total) * 100)) : (isConverting ? 15 : 100);

  if (phaseEl) {
    phaseEl.innerText = poll.conversionPhaseSummary || (isConverting ? "Converting .rpt reports to RDL..." : "Crystal conversion complete.");
  }
  if (countsEl) {
    countsEl.innerText = `${converted} / ${total} converted${converting > 0 ? ` (${converting} active)` : ""}`;
  }
  if (barEl) barEl.style.width = `${pct}%`;

  // The ring carries the same number as the bar, where a heading can see it. With no
  // total to divide by there is no percentage to claim, so it turns instead.
  const ringEl = document.getElementById("crystal-progress-ring");
  if (ringEl) {
    ringEl.innerHTML = total > 0
      ? progressRing(pct, `${converted} of ${total} reports converted`)
      : progressRing(null, "Starting the Crystal conversion");
  }

  const spin = document.getElementById("crystal-progress-spin");
  if (spin) spin.style.display = isConverting ? "inline-block" : "none";

  if (logEl) {
    try {
      const logs = await Api.getLiveLog(currentRun.id);
      if (Array.isArray(logs) && logs.length > 0) {
        const tail = logs.slice(-40);
        logEl.innerHTML = tail.map(l => {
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

async function startCrystalDiscoveryAndConversion() {
  if (!currentRun) return;
  const targetKind = crystalInputMethod === "folder" ? "CrystalFolder" : "CrystalUpload";
  const folderPath = (document.getElementById("crystal-folder-path")?.value || "").trim();
  const recursive = !!document.getElementById("crystal-folder-recursive")?.checked;
  const dataFolders = (document.getElementById("crystal-data-folders")?.value || "").trim() || null;
  const designerMode = document.getElementById("crystal-designer-mode")?.value || "auto";
  const markerStyle = document.getElementById("crystal-marker-style")?.value || "Visible";
  const repairExpressions = document.getElementById("crystal-repair-expressions")?.checked ?? true;
  const keepEvidence = !!document.getElementById("crystal-keep-evidence")?.checked;
  const aiEnabled = !!document.getElementById("crystal-ai-enabled")?.checked;

  if (crystalInputMethod === "folder") {
    if (!validateRequiredInput("crystal-folder-path", "Enter the local folder path containing .rpt files.")) return;
  }

  let pendingCreds;
  try {
    pendingCreds = buildCrystalCredentialPayload();
  } catch (err) {
    showToast(err.message, true);
    return;
  }

  const hasPendingCreds = !!(pendingCreds.licenseKey || pendingCreds.databaseLogonsJson || pendingCreds.anthropicApiKey || pendingCreds.clearAnthropicKey || pendingCreds.clearDatabaseLogons);

  const existingPoll = await Api.pollState(currentRun.id).catch(() => null);
  const reconvertExistingUpload = crystalInputMethod === "upload"
    && crystalQueuedFiles.length === 0
    && !!(existingPoll?.reportsTotal > 0 && isCrystalRun());

  if (crystalInputMethod === "upload" && crystalQueuedFiles.length === 0 && !reconvertExistingUpload) {
    showToast("Select one or more .rpt files or a folder first.", true);
    return;
  }

  if (reconvertExistingUpload) {
    const confirmed = await showConfirmDialog({
      title: "Re-run Crystal Conversion",
      message: `Re-convert the ${existingPoll.reportsTotal} already-uploaded .rpt report(s) in this run using the current settings?`,
      confirmText: "Re-run Conversion"
    });
    if (!confirmed) return;
  } else if (existingPoll && existingPoll.itemsTotal > 0) {
    const confirmed = await confirmRescanModal(existingPoll);
    if (!confirmed) return;

    const queuedSnapshot = [...crystalQueuedFiles];
    await Api.abandonRun(currentRun.id);
    currentRun = await Api.createOrGetRun("Crystal Reports Migration", folderPath || "", true, targetKind);
    resetLocalRunState();
    crystalQueuedFiles = queuedSnapshot;
    renderCrystalQueue();
  }

  const btn = document.getElementById("btn-crystal-convert");
  setButtonLoading(btn, true, "Converting .RPT...");
  beginActivity("crystal-convert-cta", "Crystal Reports (.rpt) Pipeline", "Preparing conversion run...", 5);

  try {
    if (hasPendingCreds) {
      updateActivity("crystal-convert-cta", "Saving Crystal keys & database logons...", 10);
      const saved = await saveCrystalCredsAction(true);
      if (!saved) return;
    }

    await applyCrystalDestIfEntered();

    if (crystalInputMethod === "upload" && crystalQueuedFiles.length > 0) {
      updateActivity("crystal-convert-cta", `Uploading ${crystalQueuedFiles.length} .rpt file(s)...`, 18);
      const fd = new FormData();
      for (const file of crystalQueuedFiles) {
        fd.append("files", file, file.webkitRelativePath || file.name);
      }
      await Api.uploadCrystalFiles(currentRun.id, fd);
      currentRun.sourceKind = "CrystalUpload";
      clearCrystalQueue();
    } else if (crystalInputMethod === "folder") {
      updateActivity("crystal-convert-cta", `Discovering .rpt files in ${folderPath}...`, 18);
      await Api.discoverCrystalFolder(currentRun.id, folderPath, recursive, dataFolders);
      currentRun.sourceKind = "CrystalFolder";
      currentRun.sourceFolderPath = folderPath;
    }

    // Refresh run metadata from server if available
    const refreshedRun = await Api.getActiveRun();
    if (refreshedRun && refreshedRun.id === currentRun.id) {
      currentRun = refreshedRun;
    }
    syncConnectionBridgeUI(false, !!currentRun.destinationServerUrl);

    updateActivity("crystal-convert-cta", "Starting Crystal-to-RDL conversion workers (minutes per report)...", 25);
    await Api.convertCrystalReports(currentRun.id, {
      reportIds: null,
      designerMode,
      keepEvidence,
      evidence: crystalEvidenceTier,
      aiEnabled,
      dataFolders,
      markerStyle,
      repairExpressions
    });

    const card = document.getElementById("crystal-convert-progress-card");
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
          const summary = p.conversionPhaseSummary || `Converted ${converted} of ${total} report(s)...`;
          updateActivity("crystal-convert-cta", summary, pct);
          await refreshCrystalConversionProgress(p);
        }
      }
    );

    // The operator switched run while this was waiting: the conversion we were watching is not
    // this run's, so say nothing about it rather than claiming it finished.
    if (result.abandoned) return;

    await refreshCrystalConversionProgress(result.poll);

    if (result.timedOut) {
      showToast("Crystal conversion is still running in the background. Check Step 2 shortly.", true);
      return;
    }

    updateActivity("crystal-convert-cta", "Loading fidelity ledger and report readiness...", 98);
    await refreshConnectionsState();
    await refreshLibraryState();
    if (typeof loadRunFidelity === "function") await loadRunFidelity();

    showToast("Crystal conversion finished! Review fidelity ledger and readiness in Step 2.");
    switchTab("assess");
  } catch (err) {
    showToast("Crystal conversion failed: " + err.message, true);
  } finally {
    endActivity("crystal-convert-cta");
    setButtonLoading(btn, false);
  }
}

// -----------------------------------------------------------------------------
// Step 2: Report Library (with Multi-Select & Direct Migration Trigger)
// -----------------------------------------------------------------------------
