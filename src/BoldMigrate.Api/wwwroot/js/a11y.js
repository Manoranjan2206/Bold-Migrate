// Bold Reports Migrate — accessible state for controls whose state was visual only.
//
// The console has eleven segmented controls (SSRS auth mode, Crystal input method, evidence tier,
// local-folder input method, destination auth mode, table/cards view, conflict policy, Crystal DB
// mode, viewer data mode). Every one of them is a row of plain <button>s where the selected one
// carries a CSS class and nothing else: a screen reader announced three identical buttons and no
// way to tell which auth mode was about to be used. WCAG 2.2 4.1.2 asks for the state, not just
// the styling.
//
// This runs once for the whole document rather than at each of the eleven call sites that toggle
// the class, and a MutationObserver keeps it true for groups rendered later.

(function () {
  "use strict";

  const GROUP_SELECTOR = ".segmented";
  const BUTTON_SELECTOR = ".seg-btn";

  function syncGroup(group) {
    if (!group.hasAttribute("role")) group.setAttribute("role", "group");

    group.querySelectorAll(BUTTON_SELECTOR).forEach(btn => {
      btn.setAttribute("aria-pressed", btn.classList.contains("active") ? "true" : "false");
    });
  }

  function syncAll(root) {
    (root || document).querySelectorAll(GROUP_SELECTOR).forEach(syncGroup);
  }

  // Arrow keys inside a segmented control, which is what a keyboard user expects of a row of
  // mutually exclusive choices. Tab still enters and leaves the group as before.
  function onKeyDown(ev) {
    if (ev.key !== "ArrowLeft" && ev.key !== "ArrowRight") return;

    const btn = ev.target.closest(BUTTON_SELECTOR);
    if (!btn) return;

    const group = btn.closest(GROUP_SELECTOR);
    if (!group) return;

    const buttons = Array.from(group.querySelectorAll(BUTTON_SELECTOR)).filter(b => !b.disabled);
    const index = buttons.indexOf(btn);
    if (index < 0) return;

    const next = ev.key === "ArrowRight"
      ? buttons[(index + 1) % buttons.length]
      : buttons[(index - 1 + buttons.length) % buttons.length];

    ev.preventDefault();
    next.focus();
    next.click();
  }

  function start() {
    syncAll(document);

    // The "+ New Run" button is hidden on the hub by setHubChrome(), which only runs when the
    // screen changes. The first paint is the hub, so set it here too.
    if (typeof setHubChrome === "function") {
      const chooser = document.getElementById("s1-mode-chooser");
      setHubChrome(!chooser || getComputedStyle(chooser).display !== "none");
    }

    document.addEventListener("keydown", onKeyDown);

    const observer = new MutationObserver(records => {
      const groups = new Set();

      for (const record of records) {
        if (record.type === "attributes") {
          const group = record.target.closest?.(GROUP_SELECTOR);
          if (group) groups.add(group);
          continue;
        }

        for (const node of record.addedNodes) {
          if (node.nodeType !== 1) continue;
          if (node.matches?.(GROUP_SELECTOR)) groups.add(node);
          node.querySelectorAll?.(GROUP_SELECTOR).forEach(g => groups.add(g));
        }
      }

      groups.forEach(syncGroup);
    });

    observer.observe(document.body, {
      subtree: true,
      childList: true,
      attributes: true,
      attributeFilter: ["class"]
    });
  }

  if (document.readyState === "loading") {
    document.addEventListener("DOMContentLoaded", start);
  } else {
    start();
  }
})();
