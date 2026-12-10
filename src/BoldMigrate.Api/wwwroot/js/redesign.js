/* ==========================================================================
   Bold Reports Migrate — redesign behaviour (approved proposal v2)

   Three small pieces that the new layout needs and the markup alone cannot give:
     1. (i) bubbles: long explanatory text moves out of the page into the existing
        info bubble (buildInfoTooltip in app.js), so a screen shows the task, not the manual.
     2. Report details drawer: a row in Step 2 opens one place with everything known about
        that report and its actions, instead of the table carrying all of it.
     3. "Report a problem": one entry point from the top bar, the footer and the desktop
        Help menu, landing on the support form in Diagnostics.

   Loaded after app.js / library.js / validation.js / support.js; it only calls what they
   already expose, so nothing here changes how a run behaves.
   ========================================================================== */

(function () {
  "use strict";

  const byId = (id) => document.getElementById(id);
  const esc = (value) => (typeof escapeHtml === "function")
    ? escapeHtml(value)
    : String(value == null ? "" : value).replace(/[&<>"']/g, (c) =>
      ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));

  /* ----------------------------------------------------------------------
     1. (i) bubbles for static explanatory text
     ---------------------------------------------------------------------- */

  function collapseExplanations(root) {
    if (typeof buildInfoTooltip !== "function") return;
    (root || document).querySelectorAll("[data-info-from-text]").forEach((el) => {
      if (el.dataset.infoDone === "1") return;
      const text = (el.textContent || "").replace(/\s+/g, " ").trim();
      if (!text) return;
      el.dataset.infoDone = "1";
      const bubble = buildInfoTooltip("", [], { note: text, ariaLabel: "More information" });
      if (!bubble) return;
      el.classList.add("is-info-collapsed");
      // Sit the (i) beside the heading the sentence was explaining.
      const host = el.previousElementSibling;
      if (host && /^(H[1-6]|STRONG|SPAN)$/.test(host.tagName)) {
        host.insertAdjacentHTML("beforeend", " " + bubble);
      } else {
        el.insertAdjacentHTML("beforebegin", bubble);
      }
    });
  }

  /* ----------------------------------------------------------------------
     2. Report details drawer
     ---------------------------------------------------------------------- */

  let drawerReportId = null;
  let drawerReturnFocus = null;

  function findReport(id) {
    const list = (typeof reportsCache !== "undefined" && Array.isArray(reportsCache)) ? reportsCache : [];
    return list.find((r) => r.id === id) || null;
  }

  function percent(value) {
    if (value === null || value === undefined || value === "") return "";
    const n = Number(value);
    return Number.isFinite(n) ? n.toFixed(1).replace(/\.0$/, "") + "%" : "";
  }

  function factRow(label, valueHtml) {
    if (!valueHtml) return "";
    return '<div class="drawer-fact"><span class="drawer-fact-k">' + esc(label) + '</span><span class="drawer-fact-v">' + valueHtml + "</span></div>";
  }

  function section(title, innerHtml) {
    if (!innerHtml) return "";
    return '<section class="drawer-sec"><h3>' + esc(title) + "</h3>" + innerHtml + "</section>";
  }

  function buildDrawerBody(r) {
    const converted = typeof isConvertedRun === "function" && isConvertedRun();
    const valMap = typeof getMergedValidationMap === "function" ? getMergedValidationMap() : new Map();
    const v = valMap.get(r.id) || null;
    const valRecord = {
      reportId: r.id,
      name: r.name,
      path: r.path,
      status: v?.status || "NotValidated",
      durationMs: v?.durationMs ?? null,
      screenshotUrl: v?.screenshotUrl || null,
      screenshotIsFailureEvidence: v?.screenshotIsFailureEvidence === true,
      crystalPreviewThumbUrl: v?.crystalPreviewThumbUrl || null,
      crystalDesignThumbUrl: v?.crystalDesignThumbUrl || null,
      conversionVerdict: r.conversionVerdict || v?.conversionVerdict || null,
      conversionRate: r.conversionRate ?? v?.conversionRate ?? null,
      errorMessage: v?.errorMessage || null
    };

    const isBlocked = r.bucket === "Blocked";
    const isReview = r.bucket === "NeedsReview";
    const isConverting = r.status === "Converting";
    const bucketClass = isConverting ? "pill run" : isBlocked ? "pill fail" : isReview ? "pill warn" : "pill ok";
    const bucketLabel = isConverting ? "Converting" : isBlocked ? "Blocked" : isReview ? "Needs review" : "Ready";
    const valBadge = typeof getValidationStatusBadge === "function" ? getValidationStatusBadge(valRecord, converted) : "";

    let html = '<div class="drawer-chips"><span class="' + bucketClass + '">' + esc(bucketLabel) + "</span>" + valBadge + "</div>";

    // Why it is held back, in words, with the rule code beside it.
    if ((isReview || isBlocked) && typeof describeReviewReason === "function") {
      const reason = describeReviewReason(r);
      const code = reason.code ? ' <span class="reason-code">' + esc(reason.code) + "</span>" : "";
      html += section(isBlocked ? "Why it is blocked" : "Why it needs review",
        '<p class="drawer-text">' + esc(reason.text) + code + "</p>");
    }

    // Features that were flagged.
    const tags = r.featureTags
      ? (typeof r.featureTags === "string" ? r.featureTags.split(",") : r.featureTags).map((t) => String(t).trim()).filter(Boolean)
      : [];
    if (tags.length) {
      html += section("Features found", '<div class="cell-badges">' + tags.map((t) => '<span class="feature-tag">' + esc(t) + "</span>").join("") + "</div>");
    }

    // Conversion detail for Crystal / Word / PowerPoint runs.
    if (converted) {
      const verdict = typeof describeConversionVerdict === "function"
        ? describeConversionVerdict(valRecord.conversionVerdict, percent(valRecord.conversionRate))
        : null;
      const mapped = r.fidelity?.mapped ?? r.fidelityMapped ?? 0;
      const approx = r.fidelity?.approximated ?? r.fidelityApproximated ?? 0;
      const noEq = r.fidelity?.noEquivalent ?? r.fidelityNoEquivalent ?? 0;
      const unmapped = r.fidelity?.unmapped ?? r.fidelityUnmapped ?? 0;
      const facts = [
        factRow("Verdict", verdict ? '<span class="' + esc(verdict.cls) + '">' + esc(verdict.text) + "</span>" : ""),
        factRow("Conversion rate", esc(percent(valRecord.conversionRate))),
        factRow("Mapping", esc(percent(r.mappingRate))),
        factRow("Expressions", esc(percent(r.expressionRate))),
        factRow("Design", esc(percent(r.designRate))),
        factRow("Preview", esc(percent(r.previewRate))),
        (mapped + approx + noEq + unmapped) > 0
          ? factRow("Constructs", esc(mapped + " mapped" + (approx ? " · " + approx + " approximated" : "") + ((noEq + unmapped) ? " · " + (noEq + unmapped) + " not mapped" : "")))
          : ""
      ].join("");
      const note = r.conversionSummary ? '<p class="drawer-text drawer-note">' + esc(r.conversionSummary) + "</p>" : "";
      html += section("Conversion", facts + note);
    }

    const aiRep = window.__aiRepairedMap?.get?.(r.id);
    if (aiRep) {
      const edits = Array.isArray(aiRep.edits) ? aiRep.edits : [];
      const itemsHtml = edits.map((e) =>
        '<div style="padding:6px 8px;border:1px solid var(--br-border);border-radius:6px;margin-top:5px;font-size:12px;">'
        + (e.finding ? '<div><strong>Issue:</strong> ' + esc(e.finding) + "</div>" : "")
        + '<div><strong>Fixed:</strong> <code>' + esc(e.operation || "") + "</code> on <code>" + esc(e.target || "") + "</code> — " + esc(e.reason || "") + "</div>"
        + "</div>"
      ).join("");
      html += section("AI Auto-Fix (" + edits.length + " fix" + (edits.length === 1 ? "" : "es") + " applied)",
        (aiRep.summary ? '<p class="drawer-text">' + esc(aiRep.summary) + "</p>" : "")
        + '<details style="margin-top:6px;"><summary style="cursor:pointer;list-style:none;font-size:12px;font-weight:600;"><span class="bm-caret" aria-hidden="true">▸</span>Show / hide all ' + esc(String(edits.length)) + " AI fixes</summary>"
        + itemsHtml + "</details>");
    }

    // Visual check outcome.
    let visual = "";
    if (valRecord.status === "DataSourceOffline") {
      visual = '<p class="drawer-text">The RDL is valid; its data source is not reachable from this machine.</p>';
    } else if (valRecord.errorMessage) {
      visual = '<p class="drawer-text drawer-warn">' + esc(valRecord.errorMessage) + "</p>";
    }
    const thumb = valRecord.screenshotUrl || valRecord.crystalPreviewThumbUrl || valRecord.crystalDesignThumbUrl;
    if (thumb) {
      const version = (typeof valRenderVersion !== "undefined") ? valRenderVersion : "";
      visual += '<button type="button" class="drawer-thumb" data-drawer-action="zoom" data-report-id="' + esc(r.id) + '" title="Click to enlarge">'
        + '<img src="' + esc(thumb) + "?t=" + esc(version) + '" alt="Preview of ' + esc(r.name) + '" loading="lazy"></button>';
    }
    html += section("Visual check", visual);

    // The plain facts.
    const paramCount = r.parameterCount || 0;
    const size = r.sizeBytes > 1024 ? (r.sizeBytes / 1024).toFixed(1) + " KB" : (r.sizeBytes || 0) + " B";
    const folder = (!r.folder || r.folder === "/") ? "" : r.folder;
    html += section("Details",
      factRow("Folder", esc(folder)) +
      factRow("Size", esc(size)) +
      factRow("Parameters", esc(String(paramCount))));

    return { html, valRecord, converted, isBlocked, hasVisual: Boolean(thumb || converted || valRecord.crystalDesignThumbUrl) };
  }

  function buildDrawerFooter(r, model) {
    const id = esc(r.id);
    const selected = (typeof selectedReportIds !== "undefined") && selectedReportIds.has(r.id);
    const include =
      '<label class="drawer-include' + (model.isBlocked ? " is-disabled" : "") + '">'
      + '<input type="checkbox" id="rd-include" data-report-id="' + id + '"' + (selected ? " checked" : "") + (model.isBlocked ? " disabled" : "") + ">"
      + "<span>" + (model.isBlocked ? "Blocked: cannot be migrated" : "Include in this migration") + "</span></label>";
    const aiRep = window.__aiRepairedMap?.get?.(r.id);
    const aiFixCount = aiRep ? (Number(aiRep.appliedCount) || (aiRep.edits?.length || 0)) : 0;
    const buttons = [
      '<button type="button" class="btn btn-sm" data-drawer-action="viewer" data-report-id="' + id + '">View</button>',
      '<button type="button" class="btn2 btn-sm" data-drawer-action="designer" data-report-id="' + id + '">Edit</button>',
      aiRep ? '<button type="button" class="btn2 btn-sm" data-drawer-action="ai-fix" data-report-id="' + id + '">View AI Fixes (' + esc(String(aiFixCount)) + ")</button>" : "",
      model.hasVisual ? '<button type="button" class="btn2 btn-sm" data-drawer-action="compare" data-report-id="' + id + '">Compare</button>' : "",
      '<button type="button" class="btn2 btn-sm" data-drawer-action="validate" data-report-id="' + id + '">Run visual check</button>',
      '<button type="button" class="btn-ghost btn-sm" data-drawer-action="diff" data-report-id="' + id + '">' + (model.converted ? "View converted RDL" : "View RDL diff") + "</button>"
    ].join("");
    return include + '<div class="drawer-actions">' + buttons + "</div>";
  }

  function openDrawer(id, trigger) {
    const r = findReport(id);
    const bg = byId("report-drawer-bg");
    if (!r || !bg) return;
    drawerReportId = id;
    drawerReturnFocus = trigger || document.activeElement;
    const model = buildDrawerBody(r);
    byId("rd-title").textContent = r.name || "Report";
    byId("rd-path").textContent = r.path || "";
    byId("rd-body").innerHTML = model.html;
    byId("rd-foot").innerHTML = buildDrawerFooter(r, model);
    bg.classList.add("open");
    bg.setAttribute("aria-hidden", "false");
    document.documentElement.classList.add("bm-drawer-open");
    byId("report-drawer").focus();
  }

  function closeDrawer() {
    const bg = byId("report-drawer-bg");
    if (!bg || !bg.classList.contains("open")) return;
    bg.classList.remove("open");
    bg.setAttribute("aria-hidden", "true");
    document.documentElement.classList.remove("bm-drawer-open");
    drawerReportId = null;
    if (drawerReturnFocus && typeof drawerReturnFocus.focus === "function" && document.contains(drawerReturnFocus)) {
      drawerReturnFocus.focus();
    }
    drawerReturnFocus = null;
  }

  // Same actions the row buttons run (see handleAssessAction in app.js), reached through the
  // globals those handlers call. The drawer closes first so the dialog it opens is not stacked
  // on top of a panel.
  function runReportAction(action, id) {
    const r = findReport(id);
    const valMap = typeof getMergedValidationMap === "function" ? getMergedValidationMap() : new Map();
    const v = valMap.get(id) || null;
    const path = v?.path || r?.path || "";
    closeDrawer();
    if (action === "validate" && typeof runSingleReportValidation === "function") runSingleReportValidation(id);
    else if (action === "viewer" && typeof openInteractiveViewer === "function") openInteractiveViewer(id, path, "staged");
    else if (action === "designer" && typeof openInteractiveDesigner === "function") openInteractiveDesigner(id, path, "staged");
    else if (action === "diff" && typeof openRdlDiffModal === "function") openRdlDiffModal(id);
    else if (action === "ai-fix" && typeof openVisualCompareModal === "function") openVisualCompareModal(id, false, "ai-fix");
    else if (action === "compare" && typeof openVisualCompareModal === "function") openVisualCompareModal(id);
    else if (action === "zoom" && typeof openSnapshotZoom === "function") {
      const thumb = v?.screenshotUrl || v?.crystalPreviewThumbUrl || v?.crystalDesignThumbUrl;
      if (thumb) openSnapshotZoom(thumb + "?t=" + (typeof valRenderVersion !== "undefined" ? valRenderVersion : ""), r?.name || "Report");
    }
  }

  function bindDrawer() {
    const bg = byId("report-drawer-bg");
    if (!bg || bg.dataset.bound === "1") return;
    bg.dataset.bound = "1";

    byId("rd-close")?.addEventListener("click", closeDrawer);
    bg.addEventListener("click", (ev) => { if (ev.target === bg) closeDrawer(); });
    document.addEventListener("keydown", (ev) => {
      if (ev.key === "Escape" && bg.classList.contains("open")) closeDrawer();
    });

    bg.addEventListener("click", (ev) => {
      const btn = ev.target.closest("[data-drawer-action]");
      if (btn) runReportAction(btn.dataset.drawerAction, btn.dataset.reportId);
    });
    bg.addEventListener("change", (ev) => {
      const box = ev.target.closest("#rd-include");
      if (box && typeof handleReportCheckboxChange === "function") {
        handleReportCheckboxChange(box.dataset.reportId, box.checked);
      }
    });

    // Open from the report name, or from a click on the quiet part of a row.
    document.addEventListener("click", (ev) => {
      const nameBtn = ev.target.closest("[data-report-details]");
      if (nameBtn) {
        openDrawer(nameBtn.dataset.reportDetails, nameBtn);
        return;
      }
      const row = ev.target.closest("#library-table-body tr");
      if (!row || ev.target.closest("a, button, input, select, label, img, .bm-menu-wrap, .bm-info")) return;
      const id = row.querySelector(".report-checkbox")?.dataset.reportId;
      if (id) openDrawer(id, row.querySelector("[data-report-details]"));
    });
  }

  /* ----------------------------------------------------------------------
     3. Report a problem
     ---------------------------------------------------------------------- */

  function reportProblem() {
    if (typeof openSettingsModal !== "function") return;
    closeDrawer();
    openSettingsModal("diagnostics");
    window.setTimeout(() => {
      const box = byId("support-description");
      if (!box) return;
      box.scrollIntoView({ block: "center" });
      box.focus();
    }, 60);
  }
  window.BmReportProblem = reportProblem;

  function init() {
    collapseExplanations(document);
    bindDrawer();
    byId("btn-report-problem")?.addEventListener("click", reportProblem);
    byId("btn-footer-report")?.addEventListener("click", reportProblem);
  }

  if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", init);
  else init();
})();
