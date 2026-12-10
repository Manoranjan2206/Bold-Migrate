/* ============================================================
   Bold Reports Migrate — the console's half of the desktop shell (ADR-009)

   Runs only inside the desktop shell, which marks the document with
   data-host="desktop". In a browser this file returns immediately.

   The shell's chrome is native: a WPF menu bar above the web content and a WPF
   status bar below it. This file is the seam between them, and it does exactly
   three things.

     1. COMMANDS. The menu bar calls BmDesktop.run("<id>"). Each command finds the
        console's own control and clicks it, or calls the console's own function.
        Nothing here reimplements what a command does, so a change to a workflow
        lands in one place and the menu follows it.

     2. STATE. It watches the console's own elements and posts what it sees to the
        host: the run status for the status bar, and whether a run is open so the
        Run menu can enable and disable itself.

     3. NATIVE DIALOGS. It swaps the server-side disk browser for the Windows
        folder dialog on the two folder inputs.

   The coupling is a short list of element ids, checked at startup; a rename shows
   up as one named warning rather than as a menu item that silently does nothing.
   ============================================================ */

(function () {
  "use strict";

  if (document.documentElement.getAttribute("data-host") !== "desktop") return;

  const host = window.chrome && window.chrome.webview;

  // ---------------------------------------------- the console's own controls

  const IDS = {
    home: "btn-brand-home",
    freshRun: "btn-fresh-run",
    settings: "btn-open-settings",
    themeToggle: "btn-theme-toggle",
    switchSource: "btn-switch-source",
    runStatusText: "topbar-run-status",
    runStatusDot: "topbar-pulse-dot",
    runStatusPill: "topbar-active-run-pill",
    milestoneRail: "milestone-rail",
    subheader: "studio-subheader"
  };

  const el = (id) => document.getElementById(id);

  function press(id) {
    const node = el(id);
    if (!node) {
      console.warn("[desktop] no control with id '" + id + "'; the menu command did nothing.");
      return false;
    }
    node.click();
    return true;
  }

  function pressSelector(selector) {
    const node = document.querySelector(selector);
    if (!node) {
      console.warn("[desktop] nothing matched '" + selector + "'; the menu command did nothing.");
      return false;
    }
    node.click();
    return true;
  }

  /**
   * Opens the console's Settings & Utilities modal on a given tab.
   *
   * The modal is one dialog with nine tabs that mix tools, configuration and
   * diagnostics. The menu bar is what separates them for the operator: Tools for
   * the three that *do* something, Settings for the five that *configure*
   * something, Help for diagnostics. Same dialog, honest grouping.
   */
  function openSettingsTab(tab) {
    if (typeof openSettingsModal !== "function") {
      console.warn("[desktop] openSettingsModal is not defined; '" + tab + "' did nothing.");
      return false;
    }
    openSettingsModal(tab);
    return true;
  }

  function step(nav) {
    return pressSelector('[data-step-nav="' + nav + '"]');
  }

  // ------------------------------------------------------------- commands

  const COMMANDS = {
    // File
    "run.new": () => press(IDS.freshRun),
    "run.resume": () => press(IDS.runStatusPill),

    // Run
    "step.connect": () => step("connections"),
    "step.assess": () => step("assess"),
    "step.publish": () => step("publish"),
    "run.switchSource": () => press(IDS.switchSource),
    "run.home": () => press(IDS.home),

    // Tools — the three tabs that perform an action
    "tool.scanner": () => openSettingsTab("scanner"),
    "tool.remap": () => openSettingsTab("remap"),
    "tool.bulkDelete": () => openSettingsTab("cleanup"),

    // Settings — the five tabs that hold configuration
    "settings.engine": () => openSettingsTab("tuning"),
    "settings.conversion": () => openSettingsTab("crystal"),
    "settings.ai": () => openSettingsTab("ai"),
    "settings.rules": () => openSettingsTab("rules"),
    "settings.localFolder": () => openSettingsTab("local-folder"),

    // View
    "view.theme": () => press(IDS.themeToggle),

    // Help
    "help.guide": () => {
      // Same origin, so it needs the session cookie: the shell opens it in a
      // window of the app rather than handing it to the operator's browser.
      window.open("/workflow-guide.html", "_blank", "noopener");
      return true;
    },
    "help.diagnostics": () => openSettingsTab("diagnostics"),
    "help.report": () => {
      if (typeof window.BmReportProblem !== "function") return false;
      window.BmReportProblem();
      return true;
    }
  };

  // ------------------------------------------------------- state -> the host

  let lastSignature = "";

  function readState() {
    const statusText = el(IDS.runStatusText);
    const dot = el(IDS.runStatusDot);
    const subheader = el(IDS.subheader);
    const rail = el(IDS.milestoneRail);

    const inRun = !!subheader && subheader.style.display !== "none";

    let activity = "ok";
    if (dot && dot.classList.contains("info")) activity = "busy";
    else if (dot && dot.classList.contains("warn")) activity = "warn";

    let activeStep = "";
    if (rail) {
      const active = rail.querySelector(".m-step.active");
      if (active) activeStep = active.dataset.stepNav || "";
    }

    const text = statusText ? statusText.textContent.trim() : "";

    // The console shows this exact line only when no workflow has been chosen, so
    // anything else means there is a run to resume — which is true on the hub
    // too, where the run is not open but is offered. File > Resume follows that,
    // not inRun, or it would be greyed out on the very screen offering the resume.
    const hasRun = text !== "" && !/^Select a migration workflow/i.test(text);

    const modeEl = document.getElementById("s1-active-mode-title");
    const modeLabel = modeEl ? modeEl.textContent.trim() : "";
    const stepLabels = { connections: "1. Connect", assess: "2. Assess", publish: "3. Publish" };
    const stepLabel = activeStep ? stepLabels[activeStep] : "";
    const windowTitle = inRun && modeLabel
      ? `Bold Reports Migrate — ${modeLabel}${stepLabel ? ` (${stepLabel})` : ""}`
      : "Bold Reports Migrate";

    return {
      type: "status",
      text: text,
      activity: activity,
      inRun: inRun,
      hasRun: hasRun,
      activeStep: activeStep,
      windowTitle: windowTitle
    };
  }

  function postState() {
    if (!host) return;

    const state = readState();
    const signature = JSON.stringify(state);
    if (signature === lastSignature) return;
    lastSignature = signature;

    host.postMessage(state);
  }

  function formatCapabilitySummary(caps) {
    if (!caps) return null;
    const kinds = caps.sourceKinds || [];
    const crystal = caps.crystal || {};
    const office = caps.office || {};

    let summary;
    let crystalRuntimeMissing = false;
    if (!crystal.installed) {
      crystalRuntimeMissing = !!(crystal.supportedOnThisOs && crystal.workerInstalled && !crystal.runtimeInstalled);
      const crystalWhy = crystalRuntimeMissing
        ? "Crystal disabled (runtime missing)"
        : "Crystal unavailable";
      const readyList = ["SSRS", "RDL"];
      if (office.word) readyList.push("Word");
      if (office.powerPoint) readyList.push("PPT");
      summary = `${crystalWhy} · ${readyList.join(", ")} ready`;
    } else {
      summary = "All workflows ready (SSRS · Crystal · RDL · Word · PPT)";
    }

    return {
      type: "capabilities",
      version: (caps.host && caps.host.version) || "",
      installed: kinds.filter((k) => k.installed).length,
      total: kinds.length,
      crystalInstalled: !!crystal.installed,
      crystalRuntimeMissing: crystalRuntimeMissing,
      summary: summary
    };
  }

  function postCapabilities() {
    if (!host) return;
    if (typeof Api === "undefined" || typeof Api.getCapabilities !== "function") return;

    // Api is declared `const Api = {...}` in a classic script, so it is a global
    // lexical binding and never a property of window — testing window.Api here
    // would always be false.
    Api.getCapabilities().then(function (caps) {
      const payload = formatCapabilitySummary(caps);
      if (payload) host.postMessage(payload);
    });
  }

  function observe() {
    const mo = new MutationObserver(postState);

    [IDS.runStatusText, IDS.runStatusDot, IDS.milestoneRail, IDS.subheader].forEach(function (id) {
      const node = el(id);
      if (node) mo.observe(node, { attributes: true, childList: true, characterData: true, subtree: true });
    });

    postState();
  }

  // --------------------------------------------------------- native dialogs

  const dialogs = (function () {
    if (!host) return null;

    let seq = 0;
    const pending = new Map();

    host.addEventListener("message", function (e) {
      const msg = e.data;
      if (!msg || typeof msg !== "object" || !pending.has(msg.id)) return;
      const resolve = pending.get(msg.id);
      pending.delete(msg.id);
      resolve(msg);
    });

    return {
      pickFolder: function (initial, title) {
        return new Promise(function (resolve) {
          const id = ++seq;
          pending.set(id, resolve);
          // A dialog left open must not strand the promise forever.
          setTimeout(function () {
            if (pending.has(id)) {
              pending.delete(id);
              resolve({ id: id, ok: false, reason: "timeout" });
            }
          }, 300000);
          host.postMessage({ id: id, type: "pickFolder", initial: initial || "", title: title || "" });
        });
      }
    };
  })();

  /**
   * Replaces the in-app folder browser with the real Windows folder dialog.
   *
   * The console walks the disk through the server, which is what the web build
   * has to do; inside the shell the operator is already on the machine holding
   * the reports, so the native dialog is faster and is what they expect. Capture
   * phase, because we are replacing the console's handler, not adding to it. If
   * the bridge is missing the click falls through to the existing modal.
   */
  function wireNativeFolderPickers() {
    if (!dialogs) return;

    const PICKERS = [
      { button: "btn-lf-browse-disk", input: "lf-report-folder", title: "Select the folder holding the .rdl exports" },
      { button: "btn-crystal-browse-disk", input: "crystal-folder-path", title: "Select the folder holding the .rpt reports" },
      { button: "btn-studio-lf-ds-browse", input: "lf-ds-folder", title: "Select the folder holding .rsds / .rds data sources" },
      { button: "btn-studio-lf-dset-browse", input: "lf-dset-folder", title: "Select the folder holding .rsd datasets" }
    ];

    PICKERS.forEach(function (p) {
      const button = el(p.button);
      const input = el(p.input);
      if (!button || !input) return;

      button.addEventListener("click", function (e) {
        e.preventDefault();
        e.stopImmediatePropagation();

        dialogs.pickFolder(input.value, p.title).then(function (res) {
          if (!res || !res.ok || !res.path) return;
          input.value = res.path;
          // Let the console validate and react as if it had been typed.
          input.dispatchEvent(new Event("input", { bubbles: true }));
          input.dispatchEvent(new Event("change", { bubbles: true }));
        });
      }, true);
    });
  }

  // ----------------------------------------------------------- accelerators

  /**
   * The menu bar advertises these, but WebView2 holds keyboard focus whenever the
   * operator is actually working, so a WPF KeyBinding would not see them. They
   * are bound here instead, against the same command table the menu uses.
   *
   * F5 and F12 are left alone: WebView2 handles reload and dev tools itself.
   */
  const ACCELERATORS = [
    { ctrl: true, key: "n", command: "run.new" },
    { ctrl: true, key: "1", command: "step.connect" },
    { ctrl: true, key: "2", command: "step.assess" },
    { ctrl: true, key: "3", command: "step.publish" },
    { ctrl: true, key: "h", command: "run.home" },
    { ctrl: true, key: ",", command: "settings.engine" },
    { key: "F1", command: "help.guide" }
  ];

  function wireAccelerators() {
    document.addEventListener("keydown", function (e) {
      // Never steal a keystroke the operator is typing into a field.
      const t = e.target;
      if (t && (t.tagName === "INPUT" || t.tagName === "TEXTAREA" || t.isContentEditable)) {
        if (e.key !== "F1") return;
      }

      const hit = ACCELERATORS.find(function (a) {
        return !!a.ctrl === (e.ctrlKey || e.metaKey) &&
          !e.altKey &&
          a.key.toLowerCase() === e.key.toLowerCase();
      });

      if (!hit) return;
      e.preventDefault();
      window.BmDesktop.run(hit.command);
    });
  }

  // ------------------------------------------------------------- public API

  window.BmDesktop = {
    /** Called by the native menu bar. Returns false if the command did nothing. */
    run: function (command) {
      const fn = COMMANDS[command];
      if (!fn) {
        console.warn("[desktop] unknown command '" + command + "'.");
        return false;
      }
      try {
        return fn() !== false;
      } catch (err) {
        console.warn("[desktop] command '" + command + "' failed:", err);
        return false;
      }
    },

    /** Pushes refreshed capability summaries to the WPF status bar without double-fetching. */
    refreshCapabilities: function (caps) {
      if (!host) return;
      const payload = formatCapabilitySummary(caps);
      if (payload) host.postMessage(payload);
    },

    /** Opens the Crystal runtime install prompt or refreshes diagnostics when triggered from WPF status bar. */
    openRuntimeStatus: function () {
      if (typeof hostCapabilities !== "undefined" && hostCapabilities?.crystal && !hostCapabilities.crystal.installed) {
        if (typeof showCrystalPackagesPrompt === "function") {
          showCrystalPackagesPrompt();
          return true;
        }
      }
      return openSettingsTab("diagnostics");
    },

    /** Lets the host ask for the current state, e.g. right after the page loads. */
    state: function () {
      return readState();
    }
  };

  // ------------------------------------------------------------------ start

  function start() {
    Object.keys(IDS).forEach(function (k) {
      if (!el(IDS[k])) {
        console.warn("[desktop] expected control '" + IDS[k] + "' (" + k + ") is not in the page.");
      }
    });

    observe();
    wireAccelerators();
    wireNativeFolderPickers();
    postCapabilities();

    // The console settles asynchronously after its first poll; a few nudges cost
    // nothing and stop the status bar reading "Starting…" on a quiet run.
    [400, 1200, 3000].forEach((ms) => setTimeout(postState, ms));
  }

  if (document.readyState === "loading") {
    document.addEventListener("DOMContentLoaded", start);
  } else {
    start();
  }
})();
