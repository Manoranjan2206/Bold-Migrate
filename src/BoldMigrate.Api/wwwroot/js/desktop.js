/* ============================================================
   Bold Reports Migrate — desktop shell chrome (ADR-009)

   Runs only inside the desktop shell, which marks the document with
   data-host="desktop". In a browser this file returns immediately.

   The guiding rule here is that nothing in this file knows how a migration
   works. Every control it draws finds the console's own button and clicks it,
   and every piece of state it shows is read back off the console's own
   elements. So the two layouts cannot drift: a change to a workflow, a step or
   the run status lands in one place and the sidebar follows it. The cost of
   that choice is that this file is coupled to a handful of ids, which are
   listed in DELEGATES and checked at startup — a rename shows up as one
   console warning naming the id, instead of a button that silently does
   nothing.
   ============================================================ */

(function () {
  "use strict";

  if (document.documentElement.getAttribute("data-host") !== "desktop") return;

  // ---------------------------------------------------------------- icons

  const ICON = {
    crystal: '<path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z"/><polyline points="14 2 14 8 20 8"/>',
    word: '<path d="M4 19.5A2.5 2.5 0 0 1 6.5 17H20"/><path d="M6.5 2H20v20H6.5A2.5 2.5 0 0 1 4 19.5v-15A2.5 2.5 0 0 1 6.5 2z"/>',
    powerpoint: '<rect x="2" y="3" width="20" height="14" rx="2"/><line x1="8" y1="21" x2="16" y2="21"/><line x1="12" y1="17" x2="12" y2="21"/>',
    live: '<rect x="2" y="2" width="20" height="8" rx="2"/><rect x="2" y="14" width="20" height="8" rx="2"/><line x1="6" y1="6" x2="6.01" y2="6"/><line x1="6" y1="18" x2="6.01" y2="18"/>',
    folder: '<path d="M22 19a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h5l2 3h9a2 2 0 0 1 2 2z"/>',
    scanner: '<path d="M9 11l3 3L22 4"/><path d="M21 12v7a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h11"/>',
    cleanup: '<polyline points="3 6 5 6 21 6"/><path d="M19 6l-1 14a2 2 0 0 1-2 2H8a2 2 0 0 1-2-2L5 6"/><path d="M10 11v6M14 11v6"/>',
    datasources: '<ellipse cx="12" cy="5" rx="9" ry="3"/><path d="M21 12c0 1.66-4 3-9 3s-9-1.34-9-3"/><path d="M3 5v14c0 1.66 4 3 9 3s9-1.34 9-3V5"/>',
    ai: '<path d="M12 3l1.9 4.6L18.5 9.5 13.9 11.4 12 16l-1.9-4.6L5.5 9.5l4.6-1.9z"/><path d="M19 15l.8 2L22 17.8 19.8 18.6 19 21l-.8-2.4L16 17.8 18.2 17z"/>',
    rules: '<path d="M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z"/>',
    guide: '<path d="M4 19.5A2.5 2.5 0 0 1 6.5 17H20"/><path d="M6.5 2H20v20H6.5A2.5 2.5 0 0 1 4 19.5v-15A2.5 2.5 0 0 1 6.5 2z"/><line x1="9" y1="7" x2="16" y2="7"/><line x1="9" y1="11" x2="14" y2="11"/>',
    home: '<path d="M3 9l9-7 9 7v11a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/><polyline points="9 22 9 12 15 12 15 22"/>',
    plus: '<line x1="12" y1="5" x2="12" y2="19"/><line x1="5" y1="12" x2="19" y2="12"/>'
  };

  function svg(path, size) {
    return '<svg class="bmd-item-icon" width="' + (size || 15) + '" height="' + (size || 15) +
      '" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" ' +
      'stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">' + path + "</svg>";
  }

  // ------------------------------------------------- the console's own controls

  // Every id this file drives. Checked once at startup so a rename is loud.
  const DELEGATES = {
    home: "btn-brand-home",
    freshRun: "btn-fresh-run",
    toolsSettings: "btn-open-settings",
    aiKeys: "btn-nav-ai-keys",
    rules: "btn-nav-rules",
    themeToggle: "btn-theme-toggle",
    runStatusText: "topbar-run-status",
    runStatusDot: "topbar-pulse-dot",
    runStatusPill: "topbar-active-run-pill",
    milestoneRail: "milestone-rail",
    subheader: "studio-subheader"
  };

  const el = (id) => document.getElementById(id);

  /** Clicks the console's own control. Never reimplements what it does. */
  function press(id) {
    const target = el(id);
    if (target) {
      target.click();
      return true;
    }
    console.warn("[desktop] no control with id '" + id + "'; the sidebar item did nothing.");
    return false;
  }

  function pressSelector(selector) {
    const target = document.querySelector(selector);
    if (target) {
      target.click();
      return true;
    }
    console.warn("[desktop] nothing matched '" + selector + "'; the sidebar item did nothing.");
    return false;
  }

  // ------------------------------------------------------------ the sidebar

  const WORKFLOWS = [
    { key: "live", label: "SSRS / PBIRS Server", icon: ICON.live },
    { key: "folder", label: "Local .RDL Folder", icon: ICON.folder },
    { key: "crystal", label: "Crystal (.rpt)", icon: ICON.crystal, addOn: true },
    { key: "word", label: "Word (.docx)", icon: ICON.word },
    { key: "powerpoint", label: "PowerPoint (.pptx)", icon: ICON.powerpoint },
    { key: "scanner", label: "Compatibility Scanner", icon: ICON.scanner }
  ];

  const STEPS = [
    { nav: "connections", num: "1", label: "Connect" },
    { nav: "assess", num: "2", label: "Assess & Verify" },
    { nav: "publish", num: "3", label: "Publish" }
  ];

  const TOOLS = [
    { label: "Bulk Delete", icon: ICON.cleanup, run: () => pressSelector('[data-studio-launch="cleanup"]') },
    { label: "Data Sources", icon: ICON.datasources, run: () => pressSelector('[data-studio-launch="datasources"]') },
    { label: "Settings & AI Keys", icon: ICON.ai, run: () => press(DELEGATES.aiKeys) },
    { label: "Rules & Diagnostics", icon: ICON.rules, run: () => press(DELEGATES.rules) },
    { label: "Workflow Guide", icon: ICON.guide, run: openGuide }
  ];

  function item(opts) {
    const b = document.createElement("button");
    b.type = "button";
    b.className = "bmd-item";
    if (opts.cls) b.className += " " + opts.cls;
    b.innerHTML =
      (opts.num ? '<span class="bmd-item-num">' + opts.num + "</span>" : svg(opts.icon)) +
      '<span class="bmd-item-label"></span>' +
      (opts.tag ? '<span class="bmd-item-tag">' + opts.tag + "</span>" : "");
    // textContent, never innerHTML: these labels are ours today, but the rule in
    // this codebase is that nothing reaches innerHTML unescaped.
    b.querySelector(".bmd-item-label").textContent = opts.label;
    if (opts.title) b.title = opts.title;
    b.addEventListener("click", function () {
      if (b.dataset.unavailable === "1") return;
      opts.run();
    });
    return b;
  }

  function group(title) {
    const d = document.createElement("div");
    d.className = "bmd-group-title";
    d.textContent = title;
    return d;
  }

  function buildSidebar() {
    const aside = document.createElement("aside");
    aside.className = "bmd-sidebar";
    aside.setAttribute("aria-label", "Bold Reports Migrate navigation");

    const brand = document.createElement("div");
    brand.className = "bmd-brand";
    brand.innerHTML =
      '<img src="/img/bold-migrate-icon.svg" alt="" class="bmd-brand-logo">' +
      '<span class="bmd-brand-text">' +
      '<span class="bmd-brand-name">Bold Reports Migrate</span>' +
      '<span class="bmd-brand-sub" id="bmd-brand-version"></span>' +
      "</span>";
    aside.appendChild(brand);

    const nav = document.createElement("nav");
    nav.className = "bmd-nav";

    nav.appendChild(group("Workflows"));
    WORKFLOWS.forEach(function (w) {
      const b = item({
        label: w.label,
        icon: w.icon,
        tag: w.addOn ? "Add-on" : null,
        run: () => pressSelector('[data-studio-launch="' + w.key + '"]')
      });
      b.dataset.bmdLaunch = w.key;
      nav.appendChild(b);
    });

    nav.appendChild(group("Current run"));
    STEPS.forEach(function (s) {
      const b = item({
        label: s.label,
        num: s.num,
        run: () => pressSelector('[data-step-nav="' + s.nav + '"]')
      });
      b.dataset.bmdStep = s.nav;
      nav.appendChild(b);
    });

    nav.appendChild(group("Tools"));
    TOOLS.forEach(function (t) {
      nav.appendChild(item({ label: t.label, icon: t.icon, run: t.run }));
    });

    aside.appendChild(nav);

    const footer = document.createElement("div");
    footer.className = "bmd-sidebar-footer";

    const home = document.createElement("button");
    home.type = "button";
    home.className = "bmd-btn";
    home.innerHTML = svg(ICON.home, 14) + "<span>All Workflows</span>";
    home.addEventListener("click", () => press(DELEGATES.home));

    const fresh = document.createElement("button");
    fresh.type = "button";
    fresh.className = "bmd-btn is-primary";
    fresh.innerHTML = svg(ICON.plus, 14) + "<span>New Run</span>";
    fresh.addEventListener("click", () => press(DELEGATES.freshRun));

    footer.appendChild(home);
    footer.appendChild(fresh);
    aside.appendChild(footer);

    return aside;
  }

  // --------------------------------------------------------- the status bar

  function buildStatusBar() {
    const bar = document.createElement("footer");
    bar.className = "bmd-statusbar";
    bar.setAttribute("role", "status");
    bar.setAttribute("aria-live", "polite");

    bar.innerHTML =
      '<span class="bmd-status-cell is-grow">' +
      '<span class="bmd-status-dot is-idle" id="bmd-status-dot"></span>' +
      '<span id="bmd-status-text">Starting…</span>' +
      "</span>" +
      '<span class="bmd-status-cell">' +
      '<span class="bmd-status-label">Converters</span>' +
      '<span id="bmd-status-converters">—</span>' +
      "</span>" +
      '<button type="button" class="bmd-status-btn" id="bmd-status-theme" title="Switch between the light and dark theme">Theme</button>';

    bar.querySelector("#bmd-status-theme").addEventListener("click", () => press(DELEGATES.themeToggle));

    // The run pill is the console's own "resume the active run" control; keeping
    // that behaviour on the status text means the status bar is not just decoration.
    const text = bar.querySelector("#bmd-status-text");
    text.style.cursor = "pointer";
    text.title = "Current migration run — click to resume";
    text.addEventListener("click", () => press(DELEGATES.runStatusPill));

    return bar;
  }

  // ------------------------------------------------------------- mirroring

  /** Copies the console's run status into the status bar. */
  function syncRunStatus() {
    const src = el(DELEGATES.runStatusText);
    const dot = el(DELEGATES.runStatusDot);
    const outText = el("bmd-status-text");
    const outDot = el("bmd-status-dot");
    if (!outText || !outDot) return;

    if (src) outText.textContent = src.textContent;

    outDot.className = "bmd-status-dot";
    if (!dot) {
      outDot.classList.add("is-idle");
    } else if (dot.classList.contains("info")) {
      outDot.classList.add("is-busy");
    } else if (dot.classList.contains("warn")) {
      outDot.classList.add("is-warn");
    } else {
      outDot.classList.add("is-ok");
    }
  }

  /** Mirrors the active step, and whether a run is open at all, into the sidebar. */
  function syncSteps() {
    const rail = el(DELEGATES.milestoneRail);
    const sub = el(DELEGATES.subheader);
    const inRun = !!sub && sub.style.display !== "none";

    document.querySelectorAll("[data-bmd-step]").forEach(function (b) {
      const source = rail && rail.querySelector('[data-step-nav="' + b.dataset.bmdStep + '"]');
      const active = inRun && !!source && source.classList.contains("active");
      b.classList.toggle("is-active", active);
      // Before a workflow is chosen there is no run to step through, so the step
      // items read as unavailable rather than as buttons that quietly do nothing.
      b.dataset.unavailable = inRun ? "0" : "1";
      b.setAttribute("aria-disabled", inRun ? "false" : "true");
    });

    document.querySelectorAll("[data-bmd-launch]").forEach(function (b) {
      const source = document.querySelector('[data-studio-launch="' + b.dataset.bmdLaunch + '"]');
      // app.js marks a launcher unavailable when its converter is not deployed.
      const off = !!source && source.dataset.unavailable === "1";
      b.dataset.unavailable = off ? "1" : "0";
      b.setAttribute("aria-disabled", off ? "true" : "false");
      b.title = off ? b.textContent.trim() + " — converter not installed in this build" : "";
    });
  }

  function observe() {
    const sync = function () {
      syncRunStatus();
      syncSteps();
    };

    const mo = new MutationObserver(sync);
    const watch = [DELEGATES.runStatusText, DELEGATES.runStatusDot, DELEGATES.milestoneRail, DELEGATES.subheader];
    watch.forEach(function (id) {
      const node = el(id);
      if (node) {
        mo.observe(node, { attributes: true, childList: true, characterData: true, subtree: true });
      }
    });

    // app.js gates the launchers asynchronously after its first capabilities
    // call, and the hub is re-rendered on navigation, so watch the viewport too.
    const viewport = el("main-viewport");
    if (viewport) mo.observe(viewport, { attributes: true, attributeFilter: ["class", "data-unavailable"], subtree: true });

    sync();
  }

  // --------------------------------------------------------- the host bridge

  const bridge = (function () {
    const wv = window.chrome && window.chrome.webview;
    if (!wv) return null;

    let seq = 0;
    const pending = new Map();

    wv.addEventListener("message", function (e) {
      const msg = e.data;
      if (!msg || typeof msg !== "object" || !pending.has(msg.id)) return;
      const resolve = pending.get(msg.id);
      pending.delete(msg.id);
      resolve(msg);
    });

    function send(type, payload, timeoutMs) {
      return new Promise(function (resolve) {
        const id = ++seq;
        pending.set(id, resolve);
        // A dialog the operator leaves open must not strand the promise forever.
        setTimeout(function () {
          if (pending.has(id)) {
            pending.delete(id);
            resolve({ id: id, ok: false, reason: "timeout" });
          }
        }, timeoutMs || 300000);
        wv.postMessage(Object.assign({ id: id, type: type }, payload || {}));
      });
    }

    return {
      pickFolder: function (initial, title) {
        return send("pickFolder", { initial: initial || "", title: title || "" });
      }
    };
  })();

  /**
   * Replaces the in-app folder browser with the real Windows folder dialog.
   *
   * The console's own browser walks the disk through the server and is what the
   * web build must use; inside the shell the operator is already on the machine
   * that holds the reports, so the native dialog is both faster and the thing
   * they expect. Capture phase, because the console binds its own handler to
   * these buttons and we are replacing it, not adding to it. If the bridge is
   * missing for any reason the click falls through to the existing modal.
   */
  function wireNativeFolderPickers() {
    if (!bridge) return;

    const PICKERS = [
      { button: "btn-lf-browse-disk", input: "lf-report-folder", title: "Select the folder holding the .rdl exports" },
      { button: "btn-crystal-browse-disk", input: "crystal-folder-path", title: "Select the folder holding the .rpt reports" }
    ];

    PICKERS.forEach(function (p) {
      const button = el(p.button);
      const input = el(p.input);
      if (!button || !input) return;

      button.addEventListener("click", function (e) {
        e.preventDefault();
        e.stopImmediatePropagation();

        bridge.pickFolder(input.value, p.title).then(function (res) {
          if (!res || !res.ok || !res.path) return;
          input.value = res.path;
          // Let the console validate and react exactly as if it were typed.
          input.dispatchEvent(new Event("input", { bubbles: true }));
          input.dispatchEvent(new Event("change", { bubbles: true }));
        });
      }, true);
    });
  }

  function openGuide() {
    // Same-origin, so it needs the session cookie: the shell opens it in a child
    // window of the app rather than handing it to the operator's browser.
    window.open("/workflow-guide.html", "_blank", "noopener");
  }

  // ------------------------------------------------------------------ start

  function start() {
    if (document.querySelector(".bmd-sidebar")) return;

    Object.keys(DELEGATES).forEach(function (k) {
      if (!el(DELEGATES[k])) {
        console.warn("[desktop] expected control '" + DELEGATES[k] + "' (" + k + ") is not in the page.");
      }
    });

    document.body.appendChild(buildSidebar());
    document.body.appendChild(buildStatusBar());

    observe();
    wireNativeFolderPickers();

    // Api is declared `const Api = {...}` in a classic script, so it is a global
    // lexical binding and never a property of window: testing window.Api here
    // would always be false and the version and converter count would stay blank.
    if (typeof Api !== "undefined" && typeof Api.getCapabilities === "function") {
      Api.getCapabilities().then(function (caps) {
        if (!caps) return;
        const version = el("bmd-brand-version");
        if (version && caps.host) version.textContent = "v" + (caps.host.version || "");

        const converters = el("bmd-status-converters");
        if (converters && caps.sourceKinds) {
          const on = caps.sourceKinds.filter((k) => k.installed).length;
          converters.textContent = on + " of " + caps.sourceKinds.length + " installed";
        }
      });
    }
  }

  if (document.readyState === "loading") {
    document.addEventListener("DOMContentLoaded", start);
  } else {
    start();
  }
})();
