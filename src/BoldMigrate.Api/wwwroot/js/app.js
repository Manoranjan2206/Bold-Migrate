// Bold Reports Migrate — Core Shell, Navigation, Activity & Poller

// Bold Reports Migrate — Enterprise Frontend Controller
// Realistic Sequential Migration Journey

let currentTab = "connections";
let currentRun = null;
let pollTimer = null;
let reportsCache = [];
let selectedReportIds = new Set();
// Auto-select-all must happen once per run, not on every visit to Step 2.
let selectedReportsInitialized = false;
let rdlCache = {};
let dataSourcesCache = [];
// Report-level connections, which a Crystal run has instead of shared data sources.
let embeddedDataSourcesCache = [];
let currentLibFilter = "all";
let isPaused = false;
let currentDiffMode = "side-by-side";
let selectedValidationReportId = null;
let latestValidation = null;
let destinationSessionCache = { destinationUrl: "", bearerToken: "" };
let valRenderVersion = Date.now();
let currentSourceEntryMode = "live";
let sourceModeSelected = false;
let latestPollCache = null;
// The run id the Step 1 form was last filled from. A field the new run has no value for is
// cleared on a change of run rather than left showing the previous run's answer.
let hydratedRunId = null;

// A Crystal upload run has no source server, so the backend stores this marker in its place.
// It is an internal token: it must never be shown to the operator, and never typed into a URL box.
const CRYSTAL_UPLOAD_SOURCE_MARKER = "uploaded-crystal-reports";
const PPT_UPLOAD_SOURCE_MARKER = "uploaded-powerpoint-decks";
const WORD_UPLOAD_SOURCE_MARKER = "uploaded-word-documents";
const UPLOAD_SOURCE_MARKERS = [
  CRYSTAL_UPLOAD_SOURCE_MARKER,
  PPT_UPLOAD_SOURCE_MARKER,
  WORD_UPLOAD_SOURCE_MARKER
];

function displaySourceServerUrl(run) {
  const url = (run?.sourceServerUrl || "").trim();
  return UPLOAD_SOURCE_MARKERS.includes(url) ? "" : url;
}

function getRunEntryMode(run) {
  if (!run) return "live";
  if (isCrystalSourceKind(run.sourceKind)) return "crystal";
  if (run.sourceKind === "PowerPointUpload") return "powerpoint";
  if (run.sourceKind === "WordUpload") return "word";
  if (run.sourceKind === "LocalRdlFolder") return "folder";
  return "live";
}

function getModeDisplayLabel(mode) {
  if (mode === "crystal") return "Crystal Reports (.rpt)";
  if (mode === "powerpoint") return "PowerPoint (.pptx)";
  if (mode === "word") return "Word (.docx)";
  if (mode === "folder") return "Local .RDL Folder";
  if (mode === "scan") return "Quick .RDL Scan";
  return "SSRS Server";
}

// The run's state in the words an operator uses. The enum names (Analysed, CutOver, Abandoned)
// stay in the API, the logs and the exports; only what is shown on screen changes.
const RUN_STATUS_TEXT = {
  Draft: "Not started",
  Connected: "Connected",
  Discovered: "Reports loaded",
  Converting: "Converting",
  Analysed: "Assessed",
  Uploading: "Publishing",
  Uploaded: "Published",
  Validating: "Verifying",
  Validated: "Verified",
  CutOver: "Cut over",
  Abandoned: "Archived"
};

function describeRunStatus(status) {
  return RUN_STATUS_TEXT[status] || status || "Not started";
}

// Modes whose report definitions come out of a Bold Migrate converter rather than a report server.
function isConvertedMode(mode) {
  return mode === "crystal" || mode === "powerpoint" || mode === "word";
}

function getRunDisplayName(run) {
  if (!run) return "Migration Run";
  const mode = getRunEntryMode(run);
  const raw = (run.name || "").trim();
  if (mode === "crystal") {
    return (raw && !/ssrs|migration run/i.test(raw)) ? raw : "Crystal Reports (.rpt)";
  }
  if (mode === "powerpoint" || mode === "word") {
    return (raw && !/ssrs|migration run/i.test(raw)) ? raw : getModeDisplayLabel(mode);
  }
  if (mode === "folder") {
    return (raw && !/ssrs|migration run/i.test(raw)) ? raw : "Local .RDL Folder";
  }
  return (raw && !/^migration run$/i.test(raw)) ? raw : "SSRS Server";
}

function formatRunSourceSummary(run) {
  if (!run) return "";
  if (run.sourceFolderPath) return run.sourceFolderPath;
  if (run.sourceServerUrl === CRYSTAL_UPLOAD_SOURCE_MARKER) return "Uploaded .rpt files";
  if (run.sourceServerUrl === PPT_UPLOAD_SOURCE_MARKER) return "Uploaded .pptx decks";
  if (run.sourceServerUrl === WORD_UPLOAD_SOURCE_MARKER) return "Uploaded .docx documents";
  return run.sourceServerUrl || "";
}

function getDefaultRunMetaForMode(mode) {
  if (mode === "crystal") return { name: "Crystal Reports Migration", kind: "CrystalUpload" };
  if (mode === "powerpoint") return { name: "PowerPoint Migration", kind: "PowerPointUpload" };
  if (mode === "word") return { name: "Word Document Migration", kind: "WordUpload" };
  if (mode === "folder") return { name: "Local .RDL Folder", kind: "LocalRdlFolder" };
  return { name: "SSRS Server Migration", kind: "SsrsRest" };
}

function hasActiveRunProgress(run, poll = null) {
  if (!run) return false;
  if ((poll?.itemsTotal || 0) > 0 || (poll?.reportsTotal || 0) > 0 || (reportsCache?.length || 0) > 0) return true;
  if (run.sourceServerUrl || run.sourceFolderPath) return true;
  if (run.status && run.status !== "Draft" && run.status !== "Created") return true;
  return false;
}

async function selectMigrationType(mode, focusTab = true) {
  if (mode !== "scan" && currentRun) {
    const activeMode = getRunEntryMode(currentRun);
    const hasProgress = hasActiveRunProgress(currentRun);
    const meta = getDefaultRunMetaForMode(mode);
    if (hasProgress && activeMode !== mode) {
      const confirmed = await showConfirmDialog({
        title: `Switch to ${getModeDisplayLabel(mode)}?`,
        message: `You have an active ${getModeDisplayLabel(activeMode)} run in progress. Archive it and start a fresh run for ${getModeDisplayLabel(mode)}?`,
        confirmText: `Start ${getModeDisplayLabel(mode)}`
      });
      if (!confirmed) return;
      currentRun = await Api.createOrGetRun(meta.name, "", true, meta.kind);
      resetLocalRunState();
      destinationSessionCache = { destinationUrl: "", bearerToken: "" };
      // The mode moves before the form is filled in, so Step 1 is hydrated as the workflow the
      // operator just picked rather than as the one they left.
      currentSourceEntryMode = mode;
      await refreshConnectionsState();
      await refreshLibraryState();
      await refreshDashboardState();
    } else if (!hasProgress && (activeMode !== mode || /ssrs|migration run/i.test(currentRun.name || ""))) {
      currentRun = await Api.createOrGetRun(meta.name, "", true, meta.kind);
      resetLocalRunState();
      destinationSessionCache = { destinationUrl: "", bearerToken: "" };
      currentSourceEntryMode = mode;
      // Without this the new run's (empty) source fields and empty Step 2 library are only
      // overwritten on the next poll/tab switch, leaving the previous run's data on screen.
      await refreshConnectionsState();
      await refreshLibraryState();
      await refreshDashboardState();
    }
  }

  sourceModeSelected = true;
  const chooser = document.getElementById("s1-mode-chooser");
  const activeShell = document.getElementById("s1-active-shell");
  const subheader = document.getElementById("studio-subheader");
  const viewport = document.getElementById("main-viewport");
  const rail = document.getElementById("milestone-rail");
  const pipeBar = document.getElementById("s1-pipeline-bar");

  if (chooser) chooser.style.display = "none";
  if (activeShell) activeShell.style.display = "block";
  setHubChrome(false);
  if (subheader) subheader.style.display = "block";
  if (viewport) viewport.classList.remove("is-home");
  if (rail) rail.style.display = mode === "scan" ? "none" : "inline-flex";
  if (pipeBar) pipeBar.style.display = mode === "scan" ? "none" : "grid";

  if (typeof setSourceEntryMode === "function") {
    setSourceEntryMode(mode, document.getElementById(`choice-${mode}`));
  }
  syncTrackCopy(mode);
  updateJourneyBadges(latestPollCache || { status: currentRun?.status || "Draft", reportsTotal: reportsCache?.length || 0 });
  if (focusTab && currentTab !== "connections") {
    switchTab("connections");
  }
}

async function resumeConfiguredRun() {
  if (!currentRun) return;
  const mode = getRunEntryMode(currentRun);
  await selectMigrationType(mode, false);
  const status = currentRun.status || "Draft";
  if (["CutOver", "Uploaded", "Uploading"].includes(status)) {
    switchTab("publish");
  } else if (["Discovered", "Analysed", "Validating", "Validated"].includes(status) && (reportsCache?.length || 0) > 0) {
    switchTab("assess");
  } else {
    switchTab("connections");
  }
}

/// On the hub, "+ New Run" competed with the six workflow cards for the same decision — and the
/// cards are the answer, since a run is created the moment one is picked. It belongs inside a run,
/// where starting over is a real and separate choice.
function setHubChrome(isHub) {
  const freshRun = document.getElementById("btn-fresh-run");
  if (freshRun) freshRun.style.display = isHub ? "none" : "";
}

function showMigrationModeChooser(poll = null) {
  sourceModeSelected = false;
  const chooser = document.getElementById("s1-mode-chooser");
  const activeShell = document.getElementById("s1-active-shell");
  const subheader = document.getElementById("studio-subheader");
  const viewport = document.getElementById("main-viewport");
  const rail = document.getElementById("milestone-rail");

  if (chooser) {
    chooser.style.display = "block";
    chooser.querySelectorAll(".choice-card.selected, .hub-card.selected").forEach(c => c.classList.remove("selected"));
  }
  if (activeShell) activeShell.style.display = "none";
  if (subheader) subheader.style.display = "none";
  if (viewport) viewport.classList.add("is-home");
  if (rail) rail.style.display = "none";
  setHubChrome(true);

  const resumeBanner = document.getElementById("s1-resume-banner");
  if (resumeBanner) {
    if (hasActiveRunProgress(currentRun, poll)) {
      const mode = getRunEntryMode(currentRun);
      const pillEl = document.getElementById("s1-resume-pill");
      const titleEl = document.getElementById("s1-resume-title");
      const descEl = document.getElementById("s1-resume-desc");
      if (pillEl) {
        pillEl.className = isConvertedMode(mode) ? "pill orange" : "pill";
        pillEl.textContent = getModeDisplayLabel(mode);
      }
      if (titleEl) {
        titleEl.textContent = `Resume Previous Run — ${getRunDisplayName(currentRun)}`;
      }
      const repCount = poll?.reportsTotal ?? reportsCache?.length ?? 0;
      const statusText = currentRun?.status || "In Progress";
      const srcSummary = formatRunSourceSummary(currentRun);
      if (descEl) {
        descEl.textContent = `${repCount} report(s) · Status: ${statusText}${srcSummary ? ` · ${srcSummary}` : ""}`;
      }
      resumeBanner.style.display = "flex";
    } else {
      resumeBanner.style.display = "none";
    }
  }

  syncTrackCopy(hasActiveRunProgress(currentRun, poll) ? getRunEntryMode(currentRun) : null);
  updateJourneyBadges(poll || { status: currentRun?.status || "Draft", reportsTotal: reportsCache?.length || 0 });
  highlightNextAction("connections");
}

function syncTrackCopy(explicitMode = null) {
  const mode = explicitMode || (sourceModeSelected ? currentSourceEntryMode : getRunEntryMode(currentRun));
  const converted = isConvertedMode(mode);
  const crystal = mode === "crystal";
  const folder = mode === "folder";

  const assessSub = document.getElementById("assess-subtitle");
  if (assessSub) {
    assessSub.textContent = crystal
      ? "Review Crystal fidelity & design proofs, inspect or edit converted RDL, and choose reports to publish."
      : (converted
        ? "Review the fidelity ledger, inspect or edit the converted RDL, and choose reports to publish."
        : "Review compatibility readiness, verify visual output, edit RDL if needed, and choose reports to publish.");
  }

  const pubSub = document.getElementById("publish-subtitle");
  if (pubSub) {
    pubSub.textContent = converted
      ? "Publish converted reports to Bold Reports Server, export RDL/HTML/CSV packages, or finalize cutover."
      : "Publish in dependency order (Folders → Data Sources → Shared Datasets → Reports), or finalize cutover.";
  }

  const dsSub = document.getElementById("drawer-ds-subtitle");
  if (dsSub) {
    dsSub.textContent = crystal
      ? "Database logins for the connections embedded in each converted Crystal report."
      : (converted
        ? "Converted documents embed their own data; database logins are only needed if you add data sources later."
        : (folder
          ? "Validate & store SQL/DB credentials required by local .rds/.rsds data sources."
          : "SSRS never exposes saved database passwords. Validate & store credentials for SQL login sources."));
  }

  const dsEmpty = document.getElementById("drawer-ds-empty-row");
  if (dsEmpty) {
    // Crystal connections live inside each converted report, so they appear under "Embedded
    // connections" below rather than here. Saying "none required" used to imply there was nothing
    // to configure at all, which was the opposite of true.
    dsEmpty.textContent = crystal
      ? "No shared data sources. Crystal connections are embedded in each converted report — see Embedded connections below."
      : (converted
        ? "No external shared data sources required; converted documents embed their data inside each report."
        : "No data sources discovered yet. Complete Step 1: Source & Target first.");
  }
}

function isCrystalSourceKind(sourceKind) {
  return sourceKind === "CrystalFolder" || sourceKind === "CrystalUpload";
}

function isCrystalRun() {
  return isCrystalSourceKind(currentRun?.sourceKind);
}

function isOfficeSourceKind(sourceKind) {
  return sourceKind === "PowerPointUpload" || sourceKind === "WordUpload";
}

function isOfficeRun() {
  return isOfficeSourceKind(currentRun?.sourceKind);
}

// True for every run whose RDL came out of a Bold Migrate converter (Crystal, PowerPoint, Word)
// rather than from a live report server. Use this for conversion-ledger behaviour; keep
// isCrystalRun() for anything that depends on Crystal-only artifacts (design/preview proofs).
function isConvertedRun() {
  return isCrystalRun() || isOfficeRun();
}

// Human-readable noun for the artefacts a run converts, used in Step 1/2/3 copy.
function getConvertedSourceNoun(mode, plural) {
  const resolved = mode || getRunEntryMode(currentRun);
  if (resolved === "powerpoint") return plural ? "presentations" : "presentation";
  if (resolved === "word") return plural ? "documents" : "document";
  return plural ? "reports" : "report";
}

// Short label for the uploaded file type a converted run consumes.
function getConvertedSourceExtLabel(mode) {
  const resolved = mode || getRunEntryMode(currentRun);
  if (resolved === "powerpoint") return ".pptx";
  if (resolved === "word") return ".docx";
  return ".rpt";
}

function sanitizeExternalUrl(url) {
  if (!url || typeof url !== "string") return "";
  const trimmed = url.trim();
  return /^https?:\/\//i.test(trimmed) ? trimmed : "";
}

function sanitizeAppUrl(url) {
  if (!url || typeof url !== "string") return "";
  const trimmed = url.trim();
  if (/^\/(?!\/)/.test(trimmed)) return trimmed;
  return /^https?:\/\//i.test(trimmed) ? trimmed : "";
}

document.addEventListener("DOMContentLoaded", async () => {
  // Chrome first: these are pure DOM and must not depend on the API coming up.
  initTheme();
  initSidebarState();
  renderSteppers();
  watchStatTiles();
  bindStudioChrome();
  bindDynamicActionDelegation();
  if (typeof bindModalAccessibility === "function") bindModalAccessibility();
  await initApp();
});

let studioHubCat = "all";
let hostCapabilities = null;

// Which source kinds a workflow launcher needs. A launcher is available when ANY of its kinds is.
const STUDIO_LAUNCH_SOURCE_KINDS = {
  crystal: ["CrystalFolder", "CrystalUpload"],
  word: ["WordUpload"],
  powerpoint: ["PowerPointUpload"],
  live: ["SsrsRest", "SsrsSoap"],
  folder: ["LocalRdlFolder"]
};

// Mark launchers whose converter or system runtime is absent without removing Crystal
// from the grid: keep Crystal visible and clearly explain why it is disabled and what runtime
// package to install.
async function refreshCapabilitiesAndGate() {
  hostCapabilities = await Api.getCapabilities();
  if (!hostCapabilities || !Array.isArray(hostCapabilities.sourceKinds)) return hostCapabilities;

  const installed = new Set(
    hostCapabilities.sourceKinds.filter(s => s.installed).map(s => s.kind)
  );
  const missing = new Map(
    hostCapabilities.sourceKinds.filter(s => !s.installed).map(s => [s.kind, s])
  );

  const crystalInfo = hostCapabilities.crystal || {};

  document.querySelectorAll("[data-studio-launch], [data-switch-source]").forEach(el => {
    const mode = el.dataset.studioLaunch || el.dataset.switchSource;
    const kinds = STUDIO_LAUNCH_SOURCE_KINDS[mode];
    if (!kinds) return;

    const ok = kinds.some(k => installed.has(k));
    if (ok) {
      delete el.dataset.unavailable;
      el.classList.remove("is-disabled");
      el.removeAttribute("aria-disabled");
      if (mode === "crystal") {
        const badge = document.getElementById("choice-crystal-badge");
        const note = document.getElementById("crystal-card-runtime-note");
        const cta = document.getElementById("choice-crystal-cta");
        if (badge) {
          badge.className = "hub-card-badge";
          badge.textContent = "Converter";
        }
        if (note) {
          note.style.display = "none";
          note.textContent = "";
        }
        if (cta) cta.textContent = "Open converter →";
        el.title = "Open Crystal Reports (.rpt) converter";
      }
      return;
    }

    el.dataset.unavailable = "1";
    el.classList.add("is-disabled");
    el.setAttribute("aria-disabled", "true");

    if (mode === "crystal") {
      const missingRuntime = crystalInfo.supportedOnThisOs && crystalInfo.workerInstalled && !crystalInfo.runtimeInstalled;
      const badgeText = !crystalInfo.supportedOnThisOs
        ? "Windows Only"
        : (missingRuntime ? "Runtime Required" : "Worker Missing");
      const msgText = crystalInfo.missingPackagesMessage
        || "SAP Crystal Reports runtime assemblies were not detected on this system. Install the runtime package to enable conversion.";
      el.title = msgText;

      if (el.id === "choice-crystal") {
        const badge = document.getElementById("choice-crystal-badge");
        const note = document.getElementById("crystal-card-runtime-note");
        const cta = document.getElementById("choice-crystal-cta");
        if (badge) {
          badge.className = "hub-card-badge is-warn";
          badge.textContent = badgeText;
        }
        if (note) {
          note.style.display = "block";
          note.textContent = msgText;
        }
        if (cta) cta.textContent = "Install runtime packages →";
      }
    } else {
      const detail = missing.get(kinds[0]);
      el.title = `${detail?.addOn || "Converter"} is not deployed in this installation.`;
    }
  });

  if (typeof syncCrystalRuntimeGateUI === "function") {
    syncCrystalRuntimeGateUI(hostCapabilities);
  }
  if (typeof window.BmDesktop?.refreshCapabilities === "function") {
    window.BmDesktop.refreshCapabilities(hostCapabilities);
  }

  filterToolHub();
  return hostCapabilities;
}

async function applyCapabilityGating() {
  return refreshCapabilitiesAndGate();
}

async function showCrystalPackagesPrompt() {
  const caps = hostCapabilities?.crystal || {};
  const installUrl = caps.installUrl || "https://support.boldreports.com/kb/crystal-reports-runtime";
  const reasonMsg = caps.missingPackagesMessage
    || "SAP Crystal Reports runtime assemblies (CrystalDecisions.CrystalReports.Engine) were not detected on this system.";

  const retry = await showConfirmDialog({
    title: "SAP Crystal Reports Runtime Packages Required",
    message:
      `${reasonMsg}\n\n` +
      `Required package:\n` +
      `• SAP Crystal Reports runtime engine for .NET Framework (CRRuntime 64-bit or 32-bit SP32+)\n\n` +
      `After installing the package, click "Re-check Runtime" or inspect the Crystal Runtime KB (${installUrl}).`,
    confirmText: "Re-check Runtime",
    cancelText: "Open Install Guide"
  });

  if (retry) {
    const updated = await refreshCapabilitiesAndGate();
    if (updated?.crystal?.installed) {
      showToast("SAP Crystal Reports runtime detected! Crystal Reports conversion is now enabled.");
      selectMigrationType("crystal", true);
    } else {
      showToast("SAP Crystal Reports runtime assemblies are still not detected on this system.", true);
    }
  } else {
    window.open(installUrl, "_blank", "noopener");
  }
}

function filterToolHub() {
  const grid = document.getElementById("tools-hub-grid");
  if (!grid) return;
  const searchEl = document.getElementById("tool-hub-search");
  const query = (searchEl?.value || "").trim().toLowerCase();
  const cards = grid.querySelectorAll(".hub-card");
  let visible = 0;
  cards.forEach(card => {
    const cat = (card.dataset.hubCat || "").toLowerCase();
    const tags = (card.dataset.keywords || card.dataset.hubSearch || "").toLowerCase();
    const text = (card.textContent || "").toLowerCase();
    const catOk = studioHubCat === "all" || cat === studioHubCat;
    const textOk = !query || tags.includes(query) || text.includes(query);
    // A converter the server says is not deployed (other than Crystal, which shows an inline
    // install notice when system assemblies are missing) stays hidden under search/filter.
    const keepDisabledCard = card.id === "choice-crystal";
    const show = catOk && textOk && (card.dataset.unavailable !== "1" || keepDisabledCard);
    card.style.display = show ? "flex" : "none";
    if (show) visible++;
  });
  const emptyEl = document.getElementById("tool-hub-empty");
  if (emptyEl) emptyEl.style.display = visible === 0 ? "block" : "none";
}

function openDataSourcesOrRemap() {
  if (hasActiveRunProgress(currentRun, latestPollCache) && typeof openDataSourcesDrawer === "function") {
    openDataSourcesDrawer();
    return;
  }
  if (typeof openSettingsModal === "function") {
    openSettingsModal("remap");
  }
}

function launchStudioTool(tool) {
  if (!tool) return;
  if (["crystal", "word", "powerpoint", "live", "folder"].includes(tool)) {
    selectMigrationType(tool, true);
    return;
  }
  if (tool === "scanner") {
    if (typeof openSettingsModal === "function") openSettingsModal("scanner");
    return;
  }
  if (tool === "datasources") {
    openDataSourcesOrRemap();
    return;
  }
  if (["cleanup", "tuning", "crystal-settings", "ai", "rules", "diagnostics"].includes(tool)) {
    const target = tool === "crystal-settings" ? "crystal" : tool;
    if (typeof openSettingsModal === "function") openSettingsModal(target);
  }
}

function closeTopbarMenus() {
  const megaMenu = document.getElementById("topbar-all-tools-menu");
  const megaBtn = document.getElementById("btn-all-tools");
  if (megaMenu) megaMenu.classList.remove("open");
  if (megaBtn) megaBtn.setAttribute("aria-expanded", "false");

  const swMenu = document.getElementById("switch-source-menu");
  const swBtn = document.getElementById("btn-switch-source");
  if (swMenu) swMenu.classList.remove("open");
  if (swBtn) swBtn.setAttribute("aria-expanded", "false");
}

function bindStudioChrome() {
  if (document.body.dataset.studioChromeBound) return;
  document.body.dataset.studioChromeBound = "1";

  document.getElementById("btn-brand-home")?.addEventListener("click", () => {
    closeTopbarMenus();
    showMigrationModeChooser(latestPollCache);
    switchTab("connections");
  });

  document.getElementById("btn-subheader-home")?.addEventListener("click", () => {
    closeTopbarMenus();
    showMigrationModeChooser(latestPollCache);
    switchTab("connections");
  });

  const megaBtn = document.getElementById("btn-all-tools");
  const megaMenu = document.getElementById("topbar-all-tools-menu");
  megaBtn?.addEventListener("click", (ev) => {
    ev.stopPropagation();
    const opening = !megaMenu?.classList.contains("open");
    closeTopbarMenus();
    if (opening && megaMenu) {
      megaMenu.classList.add("open");
      megaBtn.setAttribute("aria-expanded", "true");
    }
  });

  const swBtn = document.getElementById("btn-switch-source");
  const swMenu = document.getElementById("switch-source-menu");
  swBtn?.addEventListener("click", (ev) => {
    ev.stopPropagation();
    const opening = !swMenu?.classList.contains("open");
    closeTopbarMenus();
    if (opening && swMenu) {
      swMenu.classList.add("open");
      swBtn.setAttribute("aria-expanded", "true");
    }
  });

  document.addEventListener("click", (ev) => {
    const launchEl = ev.target.closest("[data-studio-launch]");
    if (launchEl) {
      closeTopbarMenus();
      if (launchEl.dataset.unavailable === "1") {
        if (launchEl.dataset.studioLaunch === "crystal") showCrystalPackagesPrompt();
        return;
      }
      launchStudioTool(launchEl.dataset.studioLaunch);
      return;
    }
    const switchEl = ev.target.closest("[data-switch-source]");
    if (switchEl) {
      closeTopbarMenus();
      if (switchEl.dataset.unavailable === "1") {
        if (switchEl.dataset.switchSource === "crystal") showCrystalPackagesPrompt();
        return;
      }
      selectMigrationType(switchEl.dataset.switchSource, true);
      return;
    }
    const openSetEl = ev.target.closest("[data-open-settings]");
    if (openSetEl && typeof openSettingsModal === "function") {
      closeTopbarMenus();
      openSettingsModal(openSetEl.dataset.openSettings || undefined);
      return;
    }
    const stepEl = ev.target.closest("[data-step-nav]");
    if (stepEl) {
      closeTopbarMenus();
      switchTab(stepEl.dataset.stepNav);
      return;
    }
    if (!ev.target.closest("#topbar-all-tools") && !ev.target.closest("#switch-source-menu") && !ev.target.closest("#btn-switch-source")) {
      closeTopbarMenus();
    }
  });

  document.addEventListener("keydown", (ev) => {
    if (ev.key === "Escape") closeTopbarMenus();
  });

  document.getElementById("topbar-active-run-pill")?.addEventListener("click", () => {
    if (hasActiveRunProgress(currentRun, latestPollCache)) {
      resumeConfiguredRun();
    } else {
      document.getElementById("tool-hub-search")?.focus();
    }
  });

  document.getElementById("btn-nav-ai-keys")?.addEventListener("click", () => {
    if (typeof openSettingsModal === "function") openSettingsModal("ai");
  });
  document.getElementById("btn-nav-rules")?.addEventListener("click", () => {
    if (typeof openSettingsModal === "function") openSettingsModal("rules");
  });
  document.getElementById("btn-theme-toggle")?.addEventListener("click", toggleTheme);
  document.getElementById("btn-open-settings")?.addEventListener("click", () => {
    if (typeof openSettingsModal === "function") openSettingsModal("tuning");
  });
  document.getElementById("btn-fresh-run")?.addEventListener("click", startFreshRun);

  document.getElementById("btn-resume-fresh")?.addEventListener("click", startFreshRun);
  document.getElementById("btn-resume-continue")?.addEventListener("click", resumeConfiguredRun);

  document.getElementById("tool-hub-search")?.addEventListener("input", filterToolHub);
  document.getElementById("tool-hub-filters")?.addEventListener("click", (ev) => {
    const pill = ev.target.closest(".hub-filter-pill[data-hub-cat]");
    if (!pill) return;
    studioHubCat = pill.dataset.hubCat || "all";
    document.querySelectorAll("#tool-hub-filters .hub-filter-pill").forEach(btn => {
      btn.classList.toggle("active", btn === pill);
    });
    filterToolHub();
  });
}

function bindDynamicActionDelegation() {
  const resolveAssessReport = (id) => {
    const v = validationSummaryCache?.reports?.find(x => x.reportId === id);
    const r = (reportsCache || []).find(x => x.id === id);
    if (!v && !r) return null;
    return {
      reportId: id,
      name: v?.name || r?.name || "Report",
      path: v?.path || r?.path || "",
      screenshotUrl: v?.screenshotUrl || null,
      crystalPreviewThumbUrl: v?.crystalPreviewThumbUrl || null,
      crystalDesignThumbUrl: v?.crystalDesignThumbUrl || null
    };
  };

  const handleAssessAction = (action, id) => {
    const rep = resolveAssessReport(id);
    if (!rep) return;
    if (action === "validate") runSingleReportValidation(rep.reportId);
    else if (action === "viewer") openInteractiveViewer(rep.reportId, rep.path, "staged");
    else if (action === "designer") openInteractiveDesigner(rep.reportId, rep.path, "staged");
    else if (action === "diff") openRdlDiffModal(rep.reportId);
    else if (action === "compare") openVisualCompareModal(rep.reportId);
    else if (action === "crystal-inspect") openVisualCompareModal(rep.reportId, false, "crystal-design");
    else if (action === "logs") openRenderLogs(rep.path);
    else if (action === "zoom") {
      const thumb = rep.screenshotUrl || rep.crystalPreviewThumbUrl || rep.crystalDesignThumbUrl;
      if (thumb) openSnapshotZoom(`${thumb}?t=${valRenderVersion}`, rep.name);
    }
  };

  const assessPane = document.getElementById("tab-assess");
  if (assessPane && !assessPane.dataset.delegated) {
    assessPane.dataset.delegated = "1";
    assessPane.addEventListener("change", (ev) => {
      const box = ev.target.closest("[data-lib-action='toggle'], [data-val-select-id]");
      if (box) {
        const id = box.dataset.reportId || box.dataset.valSelectId;
        handleReportCheckboxChange(id, box.checked);
        return;
      }
      const master = ev.target.closest("[data-val-select-all]");
      if (master) {
        toggleSelectAllReports(master.checked);
      }
    });
    assessPane.addEventListener("click", (ev) => {
      const empty = ev.target.closest("[data-lib-empty-action]");
      if (empty) {
        if (empty.dataset.libEmptyAction === "retry") refreshLibraryState();
        else switchTab("connections");
        return;
      }
      const btn = ev.target.closest("[data-val-action], [data-lib-action]");
      if (!btn) return;
      const action = btn.dataset.valAction || btn.dataset.libAction;
      if (!action || action === "toggle") return;
      const id = btn.dataset.reportId;
      handleAssessAction(action, id);
    });
  }

  const cmpChips = document.getElementById("cmp-mode-chips");
  if (cmpChips && !cmpChips.dataset.delegated) {
    cmpChips.dataset.delegated = "1";
    cmpChips.addEventListener("click", (ev) => {
      const btn = ev.target.closest("[data-cmp-mode]");
      if (!btn || typeof setCompareMode !== "function") return;
      setCompareMode(btn.dataset.cmpMode);
    });
  }

  const crystalExports = document.getElementById("crystal-publish-exports");
  if (crystalExports && !crystalExports.dataset.delegated) {
    crystalExports.dataset.delegated = "1";
    crystalExports.addEventListener("click", (ev) => {
      const btn = ev.target.closest("[data-crystal-export]");
      if (!btn || typeof downloadCrystalExport !== "function") return;
      downloadCrystalExport(btn.dataset.crystalExport);
    });
  }

  // Rebind buttons carry RDL-controlled text (reference names come from the source server).
  // They MUST stay out of inline handlers: the browser HTML-decodes an attribute before the JS
  // parser sees it, so escapeHtml does not protect a JS string literal built inside onclick.
  const depHost = document.getElementById("dep-verify-results");
  if (depHost && !depHost.dataset.delegated) {
    depHost.dataset.delegated = "1";
    depHost.addEventListener("click", (ev) => {
      const hide = ev.target.closest("[data-dep-action='hide']");
      if (hide) {
        depHost.style.display = "none";
        return;
      }
      const btn = ev.target.closest("[data-dep-action='rebind']");
      if (!btn) return;
      rebindBrokenLink(
        btn.dataset.reportId,
        btn.dataset.linkType,
        btn.dataset.reference,
        btn.dataset.selectId
      );
    });
  }

  const srvBody = document.getElementById("server-uploaded-reports-tbody");
  if (srvBody && !srvBody.dataset.delegated) {
    srvBody.dataset.delegated = "1";
    srvBody.addEventListener("click", (ev) => {
      const btn = ev.target.closest("[data-srv-action]");
      if (!btn) return;
      const action = btn.dataset.srvAction;
      const id = btn.dataset.reportId;
      const r = (reportsCache || []).find(x => x.id === id);
      if (!r) return;
      // The viewer opens by the server's own id: a path has to match the category and the final
      // name on the server, which differ for root-level reports and for reports renamed on
      // conflict. The designer takes the path form, which needs its leading slash.
      const cat = r.folder ? r.folder.replace(/^\/+/, "") : "";
      const serverReportPath = cat ? `/${cat}/${r.name}` : `/${r.name}`;
      if (action === "viewer") openInteractiveViewer(r.id, r.destinationItemId || serverReportPath, "server");
      else if (action === "designer") openInteractiveDesigner(r.id, serverReportPath, "server");
    });
  }
}

// -----------------------------------------------------------------------------
// Global & Per-Process Progress / Loading Indicator Coordinator
// -----------------------------------------------------------------------------
const activeOperations = new Map();

function beginActivity(id, title, detail = "", pct = null) {
  activeOperations.set(id, { title, detail, pct });
  renderGlobalActivityBar();
}

function updateActivity(id, detail, pct = null, title = null) {
  const existing = activeOperations.get(id);
  if (!existing) return;
  if (title !== null) existing.title = title;
  if (detail !== undefined && detail !== null) existing.detail = detail;
  if (pct !== undefined) existing.pct = pct;
  renderGlobalActivityBar();
}

function endActivity(id) {
  activeOperations.delete(id);
  renderGlobalActivityBar();
}

function renderGlobalActivityBar() {
  const bar = document.getElementById("global-activity-bar");
  if (!bar) return;

  if (activeOperations.size === 0) {
    bar.style.display = "none";
    return;
  }

  // Show the most recently updated operation first
  const entries = Array.from(activeOperations.values());
  const latest = entries[entries.length - 1];
  const extraCount = entries.length > 1 ? ` (+${entries.length - 1} active)` : "";

  const titleEl = document.getElementById("global-activity-title");
  const detailEl = document.getElementById("global-activity-detail");
  const pctEl = document.getElementById("global-activity-pct");
  const fillEl = document.getElementById("global-activity-progress");

  if (titleEl) titleEl.innerText = `${latest.title}${extraCount}`;
  if (detailEl) detailEl.innerText = latest.detail || "Please wait...";

  if (latest.pct !== null && Number.isFinite(latest.pct)) {
    const clamped = Math.max(0, Math.min(100, Math.round(latest.pct)));
    if (pctEl) pctEl.innerText = `${clamped}%`;
    if (fillEl) {
      fillEl.classList.remove("is-indeterminate");
      fillEl.style.width = `${clamped}%`;
    }
  } else {
    if (pctEl) pctEl.innerText = "Running...";
    if (fillEl) {
      fillEl.style.width = "";
      fillEl.classList.add("is-indeterminate");
    }
  }

  bar.style.display = "block";
}

function setButtonLoading(btnOrId, loading, loadingText = "Processing...") {
  const btn = typeof btnOrId === "string" ? document.getElementById(btnOrId) : btnOrId;
  if (!btn) return;
  if (loading) {
    if (!btn.dataset.origHtml) {
      btn.dataset.origHtml = btn.innerHTML;
      btn.dataset.origDisabled = btn.disabled ? "1" : "0";
    }
    btn.disabled = true;
    btn.setAttribute("data-loading", "true");
    btn.innerHTML = `<span class="bm-spin"></span>${escapeHtml(loadingText)}`;
  } else {
    if (btn.dataset.origHtml !== undefined) {
      btn.innerHTML = btn.dataset.origHtml;
      delete btn.dataset.origHtml;
    }
    btn.removeAttribute("data-loading");
    if (btn.dataset.origDisabled !== undefined) {
      btn.disabled = btn.dataset.origDisabled === "1";
      delete btn.dataset.origDisabled;
    } else {
      btn.disabled = false;
    }
  }
}

async function withButtonProgress(btnOrId, buttonLabel, activityTitle, fn, activityDetail = "") {
  const opId = `op-${Date.now()}-${Math.random().toString(36).slice(2, 7)}`;
  setButtonLoading(btnOrId, true, buttonLabel);
  beginActivity(opId, activityTitle, activityDetail || buttonLabel, null);
  try {
    return await fn(opId);
  } finally {
    endActivity(opId);
    setButtonLoading(btnOrId, false);
  }
}

async function initApp() {
  // Before anything else, so the hub never paints a workflow this deployment cannot run.
  await applyCapabilityGating();

  try {
    // Resume existing active migration run across reloads; explicit New Run is available in sidebar.
    const existingRun = await Api.getActiveRun();
    currentRun = existingRun || await Api.createOrGetRun("Migration Run", "");

    // Load global security/preview checkbox & conflict policy state
    try {
      const s = await Api.getSettings();
      const trustCb = document.getElementById("conn-ds-trust-cert");
      if (trustCb && s) trustCb.checked = !!s["Preview.AllowUntrustedSqlCert"];
      const policyEl = document.getElementById("upload-conflict-policy");
      if (policyEl && s && s["Upload.ConflictPolicy"]) policyEl.value = s["Upload.ConflictPolicy"];
      if (s && typeof syncCrystalOptionDefaultsFromSettings === "function") {
        syncCrystalOptionDefaultsFromSettings(s);
      }
    } catch { }

    // Initial polling and refresh
    await refreshConnectionsState();
    await refreshLibraryState();
    await refreshDashboardState();

    // Start background status poller
    startPoller();

    const poll = await Api.pollState(currentRun.id);

    // Always land on the Migration Type Chooser so the operator can inspect and pick
    // the workflow intentionally; any active in-progress run appears in the Resume bar.
    showMigrationModeChooser(poll);

    // Default to Step 1: Connections / Migration Chooser
    switchTab("connections");

    if (poll && poll.reportsTotal > 0) {
      updateJourneyBadges(poll);
    }
  } catch (err) {
    console.error("Initialization error:", err);
  }
}

async function startFreshRun() {
  const confirmed = await showConfirmDialog({
    title: "Start Fresh Migration Run",
    message: "Start a brand-new migration run? This will archive the current active run and clear temporary staged progress.",
    confirmText: "Start Fresh Run"
  });
  if (!confirmed) return;
  beginActivity("new-run", "Starting Fresh Migration Run", "Archiving previous run and initializing workspace...", null);
  try {
    currentRun = await Api.createOrGetRun("Migration Run", "", true);
    resetLocalRunState();
    destinationSessionCache = { destinationUrl: "", bearerToken: "" };
    valRenderVersion = Date.now();
    await refreshConnectionsState();
    await refreshLibraryState();
    await refreshDashboardState();
    showMigrationModeChooser();
    switchTab("connections");
    showToast("Started a fresh migration run. Select a migration type to begin.");
  } catch (err) {
    showToast("Could not start fresh run: " + err.message);
  } finally {
    endActivity("new-run");
  }
}

// -----------------------------------------------------------------------------
// View & Tab Switching (3-Step Guided Studio + Settings Utilities Modal)
// -----------------------------------------------------------------------------
const TAB_ALIASES = {
  library: "assess",
  dashboard: "assess",
  validation: "assess",
  migration: "publish",
  cutover: "publish",
};

function switchTab(tabName) {
  if (tabName === "settings" || tabName === "bold-delete") {
    if (typeof openSettingsModal === "function") {
      openSettingsModal(tabName === "bold-delete" ? "cleanup" : "tuning");
    }
    return;
  }

  let resolvedTab = TAB_ALIASES[tabName] || tabName;
  if (tabName === "local-folder") {
    resolvedTab = "connections";
  }

  currentTab = resolvedTab;
  const subheader = document.getElementById("studio-subheader");
  const viewport = document.getElementById("main-viewport");
  const rail = document.getElementById("milestone-rail");

  if (resolvedTab !== "connections") {
    sourceModeSelected = true;
    if (subheader) subheader.style.display = "block";
    if (viewport) viewport.classList.remove("is-home");
    if (rail) rail.style.display = "inline-flex";
  } else {
    if (subheader) subheader.style.display = sourceModeSelected ? "block" : "none";
    if (viewport) viewport.classList.toggle("is-home", !sourceModeSelected);
    if (rail) rail.style.display = (sourceModeSelected && currentSourceEntryMode !== "scan") ? "inline-flex" : "none";
  }

  updateMilestoneProgression(resolvedTab);

  // Update main 3-step panes with smooth slide animation
  document.querySelectorAll(".tab-pane").forEach(pane => {
    pane.classList.remove("is-active");
    pane.style.display = "none";
  });
  const targetPane = document.getElementById(`tab-${resolvedTab}`);
  if (targetPane) {
    targetPane.style.display = "block";
    void targetPane.offsetWidth;
    targetPane.classList.add("is-active");
  }

  if (tabName === "local-folder") {
    selectMigrationType("folder", false);
  }

  // Keep Step 2 multi-select bar scoped cleanly
  if (typeof updateSelectedCountUI === "function") {
    updateSelectedCountUI();
  }

  // Tab specific refreshes
  if (resolvedTab === "connections") refreshConnectionsState();
  if (resolvedTab === "assess") {
    refreshLibraryState();
  }
  if (resolvedTab === "publish") {
    refreshMigrationState();
    refreshCutoverState();
  }

  highlightNextAction(resolvedTab);
}

const NEXT_ACTION_BY_STEP = {
  connections: "btn-discover-primary",
  assess: "btn-footer-migrate",
  publish: "btn-start-migration-tab"
};

function highlightNextAction(tabName) {
  document.querySelectorAll(".is-next-action").forEach(el => el.classList.remove("is-next-action"));
  if (tabName === "connections" && !sourceModeSelected) return;

  let id = NEXT_ACTION_BY_STEP[tabName];
  if (tabName === "connections") {
    if (currentSourceEntryMode === "crystal") id = "btn-crystal-convert";
    else if (currentSourceEntryMode === "folder") id = "btn-start-lf";
    else if (currentSourceEntryMode === "scan") id = null;
  }
  if (!id) return;
  const el = document.getElementById(id);
  if (el && !el.disabled && el.offsetParent !== null) el.classList.add("is-next-action");
}

function handleStep1PrimaryAction(forceRerun = false) {
  if (currentSourceEntryMode === "crystal" && typeof startCrystalDiscoveryAndConversion === "function") {
    return startCrystalDiscoveryAndConversion();
  }
  if (currentSourceEntryMode === "folder" && typeof scanAndAssessLocalFolder === "function") {
    return scanAndAssessLocalFolder();
  }
  if (typeof saveAndDiscoverCatalog === "function") {
    return saveAndDiscoverCatalog(!!forceRerun);
  }
}

function syncBulkDeleteFromActiveRun() {
  const urlEl = document.getElementById("bd-url");
  const emailEl = document.getElementById("bd-email");
  const statusEl = document.getElementById("bd-status");
  if (!urlEl) return;

  const activeDestUrl = (currentRun?.destinationServerUrl || destinationSessionCache.destinationUrl || document.getElementById("conn-dest-url")?.value || "").trim();
  const activeEmail = (currentRun?.destinationUserEmail && currentRun.destinationUserEmail !== "BearerTokenAuth"
    ? currentRun.destinationUserEmail
    : document.getElementById("conn-dest-email")?.value || "").trim();

  if (!urlEl.value.trim() && activeDestUrl) {
    urlEl.value = activeDestUrl;
    if (emailEl && !emailEl.value.trim() && activeEmail) emailEl.value = activeEmail;
    if (statusEl && !statusEl.textContent.trim()) {
      statusEl.textContent = "Pre-filled Bold Reports URL from Step 1. Enter password to load reports.";
    }
  }
}

// The six step panes each carry an empty .journey-stepper placeholder; this
// fills them from one definition, so the rail is edited in a single place
// instead of six hand-maintained copies.
const JOURNEY_STEPS = [
  { tab: "connections", name: "Source & Target" },
  { tab: "assess",      name: "Assess & Verify" },
  { tab: "publish",     name: "Publish & Cutover" },
];

function updateMilestoneProgression(activeTab) {
  const activeIdx = JOURNEY_STEPS.findIndex(s => s.tab === activeTab);
  JOURNEY_STEPS.forEach((step, idx) => {
    const el = document.getElementById(`mstep-${step.tab}`);
    if (!el) return;
    el.classList.toggle("active", idx === activeIdx);
    if (idx === activeIdx) el.setAttribute("aria-current", "step");
    else el.removeAttribute("aria-current");
  });
}

function renderSteppers() {
  const markup = JOURNEY_STEPS.map((s, i) =>
    `<button type="button" class="journey-step" data-step-tab="${escapeHtml(s.tab)}">` +
      `<span class="jstep-num">${i + 1}</span>` +
      `<span class="jstep-name">${escapeHtml(s.name)}</span>` +
    `</button>`
  ).join('<div class="jstep-divider"></div>');

  document.querySelectorAll(".journey-stepper[data-stepper]").forEach(el => {
    el.innerHTML = markup;
    if (!el.dataset.bound) {
      el.dataset.bound = "1";
      el.addEventListener("click", (ev) => {
        const btn = ev.target.closest("[data-step-tab]");
        if (btn) switchTab(btn.dataset.stepTab);
      });
    }
  });
}

// A stat of zero carries no information, so it drops to grey and only a
// non-zero count keeps its status colour. Watching the tiles avoids hooking
// each of the ~7 places that write these numbers.
function greyZeroStats() {
  document.querySelectorAll(".tile .n").forEach(el => {
    const raw = (el.innerText || "").trim();
    const zero = raw === "0" || raw === "—" || raw === "-" || /^0\s*\/\s*\d+$/.test(raw);
    el.classList.toggle("is-zero", zero);
  });
}

function watchStatTiles() {
  greyZeroStats();
  const obs = new MutationObserver(() => greyZeroStats());
  document.querySelectorAll(".tiles").forEach(t =>
    obs.observe(t, { childList: true, characterData: true, subtree: true })
  );
}

function updateStepperProgression(activeTab) {
  updateMilestoneProgression(activeTab);
}

function showLandingView() {
  switchTab("connections");
  if (typeof setSourceEntryMode === "function") setSourceEntryMode("scan");
  window.scrollTo(0, 0);
}

function showAppView(initialTab = "connections") {
  watchStatTiles();
  switchTab(initialTab);
}

function initSidebarState() {}
function toggleSidebar() {}
function applySidebarState() {}


// Guards for the main poller: without them a slow pollState (large estate, slow SSRS) let requests
// stack without bound, a failing server was retried twice a second forever, and a backgrounded tab
// kept polling the migration host all day.
let pollInFlight = false;
let pollFailures = 0;

function startPoller() {
  if (pollTimer) clearInterval(pollTimer);
  pollInFlight = false;
  pollFailures = 0;
  pollTimer = setInterval(async () => {
    if (!currentRun) return;
    if (pollInFlight) return;
    if (document.hidden) return;

    // Back off after consecutive failures: 2s, then 4s, 8s... capped at ~32s, by skipping ticks.
    if (pollFailures > 0) {
      const skipTicks = Math.min(16, Math.pow(2, pollFailures - 1));
      if ((Date.now() / 2000 | 0) % (skipTicks + 1) !== 0) return;
    }

    const runId = currentRun.id;
    pollInFlight = true;
    try {
      const poll = await Api.pollState(runId);
      pollFailures = 0;
      if (!currentRun || currentRun.id !== runId) return;
      if (poll) {
        if (currentRun && poll.status) currentRun.status = poll.status;
        if (currentRun && poll.conversionPhaseSummary !== undefined) currentRun.conversionPhaseSummary = poll.conversionPhaseSummary;
        updateJourneyBadges(poll);
        syncServerStageActivity(poll);
        if (currentTab === "connections" && typeof refreshCrystalConversionProgress === "function") {
          refreshCrystalConversionProgress(poll);
        }
        if (currentTab === "connections" && typeof refreshOfficeConversionProgress === "function") {
          refreshOfficeConversionProgress(poll);
        }
        if (currentTab === "assess") {
          refreshDashboardState(poll);
        }
        if (currentTab === "publish") {
          refreshMigrationState(poll);
        }
      }
    } catch (err) {
      pollFailures = Math.min(pollFailures + 1, 5);
      console.warn("Run poll failed (" + pollFailures + " in a row); backing off.", err);
    } finally {
      pollInFlight = false;
    }
  }, 2000);
}

function syncServerStageActivity(poll) {
  if (!poll || !poll.status) return;
  if (poll.status === "Uploading") {
    const total = poll.reportsTotal || 0;
    const done = poll.reportsUploaded || 0;
    const pct = total > 0 ? Math.min(99, Math.round((done / total) * 100)) : null;
    if (activeOperations.has("upload-pipeline")) {
      updateActivity("upload-pipeline", `Uploaded ${done} of ${total} report(s) to Bold Reports...`, pct);
    } else {
      beginActivity("upload-pipeline", "Batch Upload Pipeline Running", `Uploaded ${done} of ${total} report(s) to Bold Reports...`, pct);
    }
  } else if (activeOperations.has("upload-pipeline")) {
    endActivity("upload-pipeline");
  }

  if (poll.status === "Converting") {
    const total = poll.reportsTotal || 0;
    const done = poll.reportsConverted || 0;
    const converting = poll.reportsConverting || 0;
    const pct = total > 0 ? Math.min(99, Math.round((done / total) * 100)) : null;
    const detail = `Converted ${done} of ${total} (${converting} active)${poll.conversionPhaseSummary ? " · " + poll.conversionPhaseSummary : ""}`;
    if (!activeOperations.has("crystal-convert-cta")) {
      if (activeOperations.has("poll-crystal-convert")) {
        updateActivity("poll-crystal-convert", detail, pct);
      } else {
        beginActivity("poll-crystal-convert", "Converting Crystal Reports (.rpt)", detail, pct);
      }
    }
  } else if (activeOperations.has("poll-crystal-convert")) {
    endActivity("poll-crystal-convert");
  }
}

function updateJourneyBadges(poll) {
  if (!poll) return;
  latestPollCache = poll;
  const ssrsOk = ["Connected", "Fetching", "Converting", "Analysed", "Uploading", "Uploaded", "Validating", "Validated", "CutOver"].includes(poll.status);
  const setMilestone = (id, isDone) => {
    const el = document.getElementById(id);
    if (el) el.classList.toggle("done", !!isDone);
  };
  const reportsTotal = poll.reportsTotal || 0;
  const reportsValidated = poll.reportsValidated || 0;
  const reportsUploaded = poll.reportsUploaded || 0;
  const reportsConverted = poll.reportsConverted || 0;

  setMilestone("mstep-connections", ssrsOk || (poll.itemsTotal || 0) > 0);
  setMilestone("mstep-assess", (reportsTotal > 0 && poll.status !== "Converting") && reportsValidated > 0);
  setMilestone("mstep-publish", poll.status === "CutOver");

  const sub1 = document.getElementById("mstep1-sub");
  const sub2 = document.getElementById("mstep2-sub");
  const sub4 = document.getElementById("mstep4-sub");
  if (sub1) {
    sub1.textContent = poll.status === "Converting"
      ? `Converting ${reportsConverted}/${reportsTotal || 0}`
      : (reportsTotal > 0 ? `${reportsTotal} Reports Loaded` : (ssrsOk ? "Connected" : "Source Intake & Options"));
  }
  if (sub2) {
    sub2.textContent = reportsValidated > 0
      ? `${reportsTotal} Assessed · ${reportsValidated} Verified`
      : (reportsTotal > 0 ? `${reportsTotal} Assessed` : "Readiness, Compare & Edit");
  }
  if (sub4) sub4.textContent = poll.status === "CutOver"
    ? "Cutover Complete"
    : (reportsUploaded > 0
      ? `${reportsUploaded}/${reportsTotal || 0} Uploaded`
      : (isConvertedRun() ? "Upload & Export Package" : "Upload & URL Shim"));

  const topbarStatus = document.getElementById("topbar-run-status");
  const topbarDot = document.getElementById("topbar-pulse-dot");
  if (topbarStatus) {
    const activeChooserOnly = !sourceModeSelected && !hasActiveRunProgress(currentRun, poll);
    if (activeChooserOnly) {
      topbarStatus.textContent = "Select a migration workflow";
    } else {
      const runName = sourceModeSelected
        ? getModeDisplayLabel(currentSourceEntryMode)
        : getRunDisplayName(currentRun);
      if (poll.status === "Converting") {
        const phase = poll.conversionPhaseSummary ? ` · ${poll.conversionPhaseSummary}` : "";
        topbarStatus.textContent = `${runName} · Converting ${reportsConverted}/${reportsTotal}${phase}`;
      } else {
        const countSuffix = reportsTotal > 0 ? ` · ${reportsTotal} reports` : "";
        topbarStatus.textContent = `${runName} · ${describeRunStatus(poll.status)}${countSuffix}`;
      }
    }
  }
  if (topbarDot) {
    topbarDot.classList.remove("warn", "info");
    if (["Fetching", "Validating", "Uploading", "Converting"].includes(poll.status)) {
      topbarDot.classList.add("info");
    } else if (poll.status !== "CutOver" && !ssrsOk) {
      topbarDot.classList.add("warn");
    }
  }
}

function clearFieldError(inputOrId) {
  const el = typeof inputOrId === "string" ? document.getElementById(inputOrId) : inputOrId;
  if (!el) return;
  el.classList.remove("is-invalid");
  el.removeAttribute("aria-invalid");
  el.removeAttribute("aria-describedby");
  const next = el.nextElementSibling;
  if (next && next.classList.contains("field-error-msg")) {
    next.remove();
  }
}

function validateRequiredInput(inputOrId, message) {
  const el = typeof inputOrId === "string" ? document.getElementById(inputOrId) : inputOrId;
  if (!el) return true;
  if ((el.value || "").trim()) {
    clearFieldError(el);
    return true;
  }

  el.classList.add("is-invalid");
  let errEl = el.nextElementSibling;
  if (!errEl || !errEl.classList.contains("field-error-msg")) {
    errEl = document.createElement("span");
    errEl.className = "field-error-msg";
    el.insertAdjacentElement("afterend", errEl);
  }

  // role="alert" announces the message when it appears; aria-invalid + aria-describedby tie it to
  // the field, so moving focus there reads the error rather than just the label.
  if (!errEl.id) {
    errEl.id = (el.id || `field-${Math.random().toString(36).slice(2, 8)}`) + "-error";
  }
  errEl.setAttribute("role", "alert");
  el.setAttribute("aria-invalid", "true");
  el.setAttribute("aria-describedby", errEl.id);
  errEl.innerText = message || "This field is required.";

  if (!el.dataset.valBound) {
    el.dataset.valBound = "1";
    el.addEventListener("input", () => {
      if ((el.value || "").trim()) clearFieldError(el);
    });
  }
  el.focus();
  return false;
}

/// Toasts.
///
/// The previous implementation created ONE fixed div at z-index 9999 and only faded its opacity
/// to 0 when done. It kept `pointer-events: auto` and stayed in the layout, so after the first
/// toast ever fired there was a permanently invisible ~260x44 click-blocking rectangle pinned to
/// the bottom-right of every screen — on top of modals (z 200), the drawer (z 181) and the Bold
/// Reports designer. That is why buttons near the bottom of the window stopped responding.
///
/// The container is pointer-events: none so a toast can never eat a click, each toast is removed
/// from the DOM when it expires, and messages stack instead of overwriting one another.
function getToastContainer() {
  let host = document.getElementById("app-toast-host");
  if (!host) {
    host = document.createElement("div");
    host.id = "app-toast-host";
    host.className = "bm-toast-host";
    // Announced politely so async results reach screen readers, which the old toast never did.
    host.setAttribute("role", "status");
    host.setAttribute("aria-live", "polite");
    document.body.appendChild(host);
  }
  return host;
}

/* ===========================================================================
   Theme
   Light is the default. The head script has already applied a remembered choice;
   this labels the button and keeps the embedded Bold Reports widgets in step.
   =========================================================================== */

function currentTheme() {
  // Light is the default; the head script in index.html has already applied any remembered choice.
  return document.documentElement.getAttribute("data-theme") === "dark" ? "dark" : "light";
}

// The embedded Bold Reports viewer and designer ship one stylesheet per theme, so a theme change has to
// swap those two links as well, or the widgets stay light inside a dark console (and the reverse).
function applyBoldReportsTheme(theme) {
  const from = theme === "dark" ? "tailwind-light" : "tailwind-dark";
  const to = theme === "dark" ? "tailwind-dark" : "tailwind-light";
  ["br-viewer-css", "br-designer-css"].forEach(id => {
    const link = document.getElementById(id);
    if (link && link.href.indexOf(from) !== -1) link.href = link.href.replace(from, to);
  });
}

function initTheme() {
  applyBoldReportsTheme(currentTheme());
  paintThemeToggle();
}

function toggleTheme() {
  const next = currentTheme() === "dark" ? "light" : "dark";
  // Repaint in one step rather than letting every element crossfade on its own.
  document.documentElement.classList.add("bm-theme-switching");
  document.documentElement.setAttribute("data-theme", next);
  applyBoldReportsTheme(next);
  requestAnimationFrame(() => requestAnimationFrame(
    () => document.documentElement.classList.remove("bm-theme-switching")));
  try {
    localStorage.setItem("bm-theme", next);
  } catch (e) {
    // Storage is off: the theme still applies, it just will not be remembered.
  }
  paintThemeToggle();
}

function paintThemeToggle() {
  const dark = currentTheme() === "dark";
  const btn = document.getElementById("btn-theme-toggle");
  if (btn) {
    btn.setAttribute("aria-pressed", dark ? "true" : "false");
    btn.title = dark ? "Switch to the light theme" : "Switch to the dark theme";
  }
  const glyph = document.getElementById("theme-toggle-glyph");
  if (glyph) glyph.innerText = dark ? "☾" : "☀";
  const label = document.getElementById("theme-toggle-label");
  if (label) label.innerText = dark ? "Dark theme" : "Light theme";
}

/* ===========================================================================
   Motion with a job
   =========================================================================== */

// Skeleton rows that hold the table's shape while its contents are fetched.
// Previously the body said "Loading..." in one cell and the page jumped when
// the rows landed.
function skeletonRows(rowCount, columnCount) {
  let html = "";
  for (let r = 0; r < rowCount; r++) {
    html += "<tr>";
    for (let c = 0; c < columnCount; c++) {
      html += '<td><span class="bm-skeleton' + (c === 0 ? " bm-skeleton-lg" : " bm-skeleton-sm") + '"></span></td>';
    }
    html += "</tr>";
  }
  return html;
}

// Rows arrive in reading order rather than all at once. The delay is capped so a
// large estate does not spend ten seconds animating.
function staggerRows(container, selector = "tr", step = 18, cap = 320) {
  if (!container) return;
  if (window.matchMedia && window.matchMedia("(prefers-reduced-motion: reduce)").matches) return;
  const rows = container.querySelectorAll(selector);
  rows.forEach((row, index) => {
    row.classList.add("bm-row-in");
    row.style.animationDelay = Math.min(index * step, cap) + "ms";
  });
}

// Counts the tile up to its new value, so a number that changed says so.
function countUp(el, to, { decimals = 0, suffix = "", duration = 650 } = {}) {
  if (!el) return;
  const target = Number(to);
  if (!isFinite(target)) { el.innerText = String(to ?? ""); return; }

  const from = Number(String(el.dataset.countValue ?? "").trim()) || 0;
  el.dataset.countValue = String(target);
  el.classList.add("bm-count");

  const write = (value) => { el.innerText = value.toFixed(decimals) + suffix; };
  const reduced = window.matchMedia && window.matchMedia("(prefers-reduced-motion: reduce)").matches;
  if (reduced || from === target || duration <= 0) { write(target); return; }

  const start = performance.now();
  const tick = (now) => {
    const t = Math.min(1, (now - start) / duration);
    // Ease out: the number slows into place instead of stopping dead.
    write(from + (target - from) * (1 - Math.pow(1 - t, 3)));
    if (t < 1) requestAnimationFrame(tick);
    else el.classList.add("bm-count-done");
  };
  requestAnimationFrame(tick);
}

// A ring that says how much is left. `percent` of null draws the indeterminate
// ring, which claims no number it does not have.
function progressRing(percent, label) {
  const radius = 22;
  const circumference = 2 * Math.PI * radius;
  const known = typeof percent === "number" && isFinite(percent);
  const clamped = known ? Math.max(0, Math.min(100, percent)) : 0;
  const offset = known ? circumference * (1 - clamped / 100) : 0;

  return '<div class="bm-ring' + (known ? "" : " bm-ring-indeterminate") + '" role="img" aria-label="'
    + escapeHtml(label || (known ? Math.round(clamped) + "% complete" : "Working")) + '">'
    + '<svg viewBox="0 0 54 54" aria-hidden="true">'
    + '<circle class="bm-ring-track" cx="27" cy="27" r="' + radius + '"></circle>'
    + '<circle class="bm-ring-value" cx="27" cy="27" r="' + radius + '" '
    + 'stroke-dasharray="' + circumference.toFixed(1) + '" stroke-dashoffset="' + offset.toFixed(1) + '"></circle>'
    + "</svg>"
    + (known ? '<span class="bm-ring-label">' + Math.round(clamped) + "%</span>" : "")
    + "</div>";
}

function showToast(msg, isError = false) {
  if (!msg) return;
  const host = getToastContainer();

  const toast = document.createElement("div");
  toast.className = "bm-toast" + (isError ? " is-error" : "");

  const text = document.createElement("span");
  text.className = "bm-toast-text";
  text.innerText = String(msg);
  toast.appendChild(text);

  const closeBtn = document.createElement("button");
  closeBtn.type = "button";
  closeBtn.className = "bm-toast-close";
  closeBtn.setAttribute("aria-label", "Dismiss message");
  closeBtn.innerText = "\u00D7";
  toast.appendChild(closeBtn);

  host.appendChild(toast);

  // Let the element land before transitioning, so the entry animation actually runs.
  requestAnimationFrame(() => toast.classList.add("is-visible"));

  const remove = () => {
    toast.classList.remove("is-visible");
    setTimeout(() => toast.remove(), 260);
  };
  closeBtn.addEventListener("click", remove);

  // An error used to delete itself after 7 seconds whether or not it had been read, which is the
  // only record an operator gets of a failed connection or a failed upload — and WCAG 2.2.1 asks
  // for a way to turn that time limit off. Errors now wait to be dismissed; successes still pass.
  // Each toast owns its own timer, so a second message no longer inherits the first one's
  // countdown and vanishes early.
  if (!isError) {
    setTimeout(remove, 3800);
  }

  while (host.childElementCount > 4) host.firstElementChild?.remove();
}

/// Polls run state until `isDone(poll)` is true, or the deadline passes.
///
/// The loops this replaces ran a fixed number of iterations and then fell through to a success
/// toast, so on a large estate the UI announced "Catalog discovered and assessed!" while the
/// server was still fetching. The caller now gets an explicit `timedOut` and can say so.
async function pollUntil(isDone, { intervalMs = 600, timeoutMs = 120000, onTick = null } = {}) {
  if (!currentRun) return { ok: false, timedOut: false, poll: null };

  // Bind the run once. Re-reading currentRun each tick meant that switching workflow during a
  // conversion retargeted this loop at the NEW run, saw it idle, and reported the OLD conversion
  // as finished — with a success toast and a jump to the next step.
  const runId = currentRun.id;
  const deadline = Date.now() + timeoutMs;
  let last = null;

  while (Date.now() < deadline) {
    await new Promise(r => setTimeout(r, intervalMs));

    if (!currentRun || currentRun.id !== runId) {
      return { ok: false, timedOut: false, abandoned: true, poll: last };
    }

    try {
      last = await Api.pollState(runId);
    } catch {
      continue; // transient; keep trying until the deadline
    }

    if (!last) continue;
    if (!currentRun || currentRun.id !== runId) {
      return { ok: false, timedOut: false, abandoned: true, poll: last };
    }
    updateJourneyBadges(last);
    if (onTick) {
      try { onTick(last, Math.min(1, 1 - (deadline - Date.now()) / timeoutMs)); } catch { }
    }
    if (isDone(last)) return { ok: true, timedOut: false, poll: last };
  }

  return { ok: false, timedOut: true, poll: last };
}

function escapeHtml(str) {
  // Note: a plain `if (!str)` used to blank out the number 0 and the string "0".
  if (str === null || str === undefined) return "";
  return String(str)
    .replace(/&/g, "&amp;")
    .replace(/</g, "&lt;")
    .replace(/>/g, "&gt;")
    .replace(/"/g, "&quot;")
    .replace(/'/g, "&#039;");
}

/* ---------------------------------------------------------------------------
 * Info tooltip
 *
 * "Density on demand": a row carries the verdict, the detail behind it lives
 * one hover, click or Tab-and-Enter away. One bubble is shared by every
 * trigger and lives directly on <body>, because the triggers sit inside
 * scrolling tables and cards that would clip an absolutely positioned child.
 *
 * Content travels as data, never as markup: buildInfoTooltip serialises it
 * into a data- attribute and the renderer escapes every field again on the way
 * into the DOM, so a report name or a server message cannot become HTML
 * (AGENTS.md invariant 6).
 * ------------------------------------------------------------------------ */

/**
 * Build the trigger button for an info tooltip.
 *
 * @param {string} title     Heading shown at the top of the bubble.
 * @param {Array}  rows      Items of { label, value, tone? } where tone is
 *                           "ok" | "warn" | "bad" | "muted", or plain strings,
 *                           which render as a full-width line. Entries that are
 *                           falsy or have an empty value are dropped.
 * @param {object} [options] { note, ariaLabel, className }
 * @returns {string} HTML for one button, or "" when there is nothing to show.
 */
function buildInfoTooltip(title, rows, options) {
  const opts = options || {};
  const normalized = (rows || [])
    .map(row => {
      if (row === null || row === undefined || row === false) return null;
      if (typeof row === "string") return row.trim() ? { text: row } : null;
      const value = (row.value === null || row.value === undefined) ? "" : String(row.value);
      if (!value.trim()) return null;
      return { label: String(row.label || ""), value: value, tone: row.tone || "" };
    })
    .filter(Boolean);

  const note = opts.note ? String(opts.note) : "";
  if (normalized.length === 0 && !note) return "";

  const payload = JSON.stringify({ title: title || "", rows: normalized, note: note });
  const label = opts.ariaLabel || (title ? title + " — show details" : "Show details");
  const extraClass = opts.className ? " " + opts.className : "";

  return '<button type="button" class="bm-info' + escapeHtml(extraClass) +
    '" aria-label="' + escapeHtml(label) +
    '" aria-expanded="false" data-info=\'' + escapeHtml(payload) +
    '\'><span aria-hidden="true">i</span></button>';
}

(function initInfoTooltips() {
  const BUBBLE_ID = "bm-tooltip-bubble";
  const BUBBLE_SELECTOR = "#" + BUBBLE_ID;
  const GAP = 8;
  let bubble = null;
  let activeTrigger = null;

  function ensureBubble() {
    if (bubble && document.body.contains(bubble)) return bubble;
    bubble = document.createElement("div");
    bubble.id = BUBBLE_ID;
    bubble.className = "bm-tooltip";
    bubble.setAttribute("role", "tooltip");
    bubble.hidden = true;
    document.body.appendChild(bubble);
    return bubble;
  }

  function renderContent(payload) {
    const titleHtml = payload.title
      ? '<div class="bm-tooltip-title">' + escapeHtml(payload.title) + "</div>"
      : "";

    const rowsHtml = (payload.rows || []).map(row => {
      if (row.text !== undefined) {
        return '<div class="bm-tooltip-line">' + escapeHtml(row.text) + "</div>";
      }
      const toneClass = row.tone ? " tone-" + escapeHtml(row.tone) : "";
      return '<div class="bm-tooltip-row"><span class="bm-tooltip-label">' + escapeHtml(row.label) +
        '</span><span class="bm-tooltip-value' + toneClass + '">' + escapeHtml(row.value) + "</span></div>";
    }).join("");

    const noteHtml = payload.note
      ? '<div class="bm-tooltip-note">' + escapeHtml(payload.note) + "</div>"
      : "";

    return titleHtml + (rowsHtml ? '<div class="bm-tooltip-rows">' + rowsHtml + "</div>" : "") + noteHtml;
  }

  function position(trigger) {
    const rect = trigger.getBoundingClientRect();
    const box = bubble.getBoundingClientRect();
    const viewportW = document.documentElement.clientWidth;
    const viewportH = document.documentElement.clientHeight;

    let left = rect.left + rect.width / 2 - box.width / 2;
    left = Math.max(GAP, Math.min(left, viewportW - box.width - GAP));

    let top = rect.bottom + GAP;
    let above = false;
    if (top + box.height > viewportH - GAP && rect.top - box.height - GAP >= GAP) {
      top = rect.top - box.height - GAP;
      above = true;
    }

    bubble.style.left = Math.round(left) + "px";
    bubble.style.top = Math.round(top) + "px";
    bubble.classList.toggle("is-above", above);
  }

  function show(trigger) {
    let payload;
    try {
      payload = JSON.parse(trigger.getAttribute("data-info") || "{}");
    } catch {
      return;
    }

    ensureBubble();
    bubble.innerHTML = renderContent(payload);
    bubble.hidden = false;
    bubble.classList.remove("is-visible");

    if (activeTrigger && activeTrigger !== trigger) {
      activeTrigger.setAttribute("aria-expanded", "false");
      activeTrigger.removeAttribute("aria-describedby");
    }
    activeTrigger = trigger;
    trigger.setAttribute("aria-expanded", "true");
    trigger.setAttribute("aria-describedby", BUBBLE_ID);

    // Place it once it has been laid out, then again on the next frame in case
    // a long note rewrapped once the max-width applied.
    position(trigger);
    requestAnimationFrame(() => {
      if (activeTrigger !== trigger) return;
      position(trigger);
      bubble.classList.add("is-visible");
    });
  }

  function hide() {
    if (activeTrigger) {
      activeTrigger.setAttribute("aria-expanded", "false");
      activeTrigger.removeAttribute("aria-describedby");
      activeTrigger = null;
    }
    if (bubble) {
      bubble.hidden = true;
      bubble.classList.remove("is-visible");
    }
  }

  function triggerFrom(target) {
    return (target && target.closest) ? target.closest(".bm-info") : null;
  }

  function insideBubble(node) {
    return !!(node && node.closest && node.closest(BUBBLE_SELECTOR));
  }

  document.addEventListener("click", (e) => {
    const trigger = triggerFrom(e.target);
    if (!trigger) {
      if (!insideBubble(e.target)) hide();
      return;
    }
    // The row around the trigger has its own click handlers; the icon must not
    // also open the report or toggle its checkbox.
    e.preventDefault();
    e.stopPropagation();
    if (activeTrigger === trigger) hide();
    else show(trigger);
  });

  document.addEventListener("mouseover", (e) => {
    const trigger = triggerFrom(e.target);
    if (trigger && activeTrigger !== trigger) show(trigger);
  });

  document.addEventListener("mouseout", (e) => {
    const trigger = triggerFrom(e.target);
    if (!trigger || trigger !== activeTrigger) return;
    // A keyboard user keeps it open; only a pointer-driven open closes on leave.
    if (document.activeElement === trigger) return;
    if (insideBubble(e.relatedTarget)) return;
    hide();
  });

  document.addEventListener("focusin", (e) => {
    const trigger = triggerFrom(e.target);
    if (trigger) show(trigger);
    else if (activeTrigger && !insideBubble(e.target)) hide();
  });

  document.addEventListener("keydown", (e) => {
    if (e.key !== "Escape" || !activeTrigger) return;
    const trigger = activeTrigger;
    hide();
    if (typeof trigger.focus === "function") trigger.focus();
  });

  window.addEventListener("scroll", hide, true);
  window.addEventListener("resize", hide);
})();

