// Bold Reports Migrate — Step 2: Assess & Verify (Report Library, Readiness & Proofing)

// True once the report list has been fetched successfully at least once for this run. The empty
// state must not claim "connect your SSRS server" before we actually know the list is empty.
let libraryLoaded = false;
let libraryLoadError = null;
let runFidelityCache = null;

function resetFidelityState() {
  runFidelityCache = null;
  const card = document.getElementById("assess-fidelity-card");
  if (card) card.style.display = "none";
  const tbody = document.getElementById("assess-fidelity-tbody");
  if (tbody) tbody.innerHTML = "";
}

function bindFidelityCardActions() {
  const card = document.getElementById("assess-fidelity-card");
  if (!card || card.dataset.bound === "1") return;
  card.dataset.bound = "1";

  document.getElementById("btn-toggle-fidelity-body")?.addEventListener("click", (ev) => {
    const body = document.getElementById("assess-fidelity-body");
    const btn = ev.currentTarget;
    if (!body) return;
    const open = body.style.display === "none";
    body.style.display = open ? "block" : "none";
    if (btn) {
      btn.setAttribute("aria-expanded", String(open));
      btn.innerText = open ? "Hide Constructs ▴" : "Inspect Constructs ▾";
    }
  });
}

/// Single source of truth for Step 2. The KPI tiles used to come from Api.pollState() while the
/// table came from Api.getReports(), so a failed getReports left the tiles reading "9 reports,
/// 100% ready" above a table saying "No reports found. Connect your SSRS server in Step 1".
/// Both now derive from one fetch, so they cannot disagree.
async function refreshLibraryState() {
  if (!currentRun) return;
  bindFidelityCardActions();
  try {
    const [reports, valSummary] = await Promise.all([
      Api.getReports(currentRun.id),
      Api.getValidationSummary(currentRun.id).catch(() => null)
    ]);
    reportsCache = Array.isArray(reports) ? reports : [];
    if (typeof applyValidationSummary === "function") {
      applyValidationSummary(valSummary);
    } else if (valSummary) {
      validationSummaryCache = valSummary;
    }
    libraryLoaded = true;
    libraryLoadError = null;

    // Auto-select only on first load: Blocked reports cannot migrate.
    if (!selectedReportsInitialized && reportsCache.length > 0) {
      selectedReportsInitialized = true;
      reportsCache.forEach(r => {
        if (r.bucket !== "Blocked" && r.status !== "Excluded") {
          selectedReportIds.add(r.id);
        }
      });
    }

    renderReportLibrary();
    renderAssessmentTiles();
    updateSelectedCountUI();

    if (isConvertedRun()) {
      await loadRunFidelity();
    } else {
      resetFidelityState();
    }
    refreshAiRestructurePanel();
    const assessSub = document.getElementById("assess-subtitle");
    if (assessSub) {
      assessSub.textContent = isConvertedRun()
        ? "Review conversion fidelity, verify visuals or design diffs, edit RDL if needed, and choose reports to publish."
        : "Review compatibility readiness, verify visuals, edit RDL if needed, and choose reports to publish.";
    }
  } catch (err) {
    libraryLoadError = err?.message || "Unknown error";
    console.warn("Library refresh failed:", err);
    renderReportLibrary();
    renderAssessmentTiles();
  }
}

function getMergedValidationMap() {
  const map = new Map();
  const list = validationSummaryCache?.reports || [];
  for (const v of list) {
    if (v?.reportId) map.set(v.reportId, v);
  }
  return map;
}

function renderAssessmentTiles() {
  const total = reportsCache?.length || 0;
  const compatible = (reportsCache || []).filter(r => r.bucket === "Clean" || r.bucket === "AutoFixed").length;
  const review = (reportsCache || []).filter(r => r.bucket === "NeedsReview").length;
  const blocked = (reportsCache || []).filter(r => r.bucket === "Blocked").length;

  const valList = validationSummaryCache?.reports || [];
  const valPassed = valList.filter(v => v.status === "Passed" || v.status === "Approved").length;
  const valFailed = valList.filter(v => v.status === "Failed").length;

  const known = libraryLoaded && !libraryLoadError;
  const mainEl = document.getElementById("assess-summary-main");
  const subEl = document.getElementById("assess-summary-sub");
  const hostEl = document.getElementById("assess-summary");
  if (!mainEl || !subEl || !hostEl) return;

  if (!known) {
    hostEl.className = "assess-summary";
    mainEl.innerText = libraryLoadError ? "Assessment unavailable" : "Loading assessment & verification status…";
    subEl.innerText = libraryLoadError ? "Could not read the report list from this run." : "";
    renderFlaggedReportsList();
    return;
  }

  if (total === 0) {
    hostEl.className = "assess-summary";
    mainEl.innerText = "No reports loaded yet";
    subEl.innerText = isCrystalRun()
      ? "Upload .rpt files or scan a folder in Step 1."
      : isOfficeRun()
        ? `Upload ${getConvertedSourceExtLabel()} files in Step 1.`
        : "Discover or import reports in Step 1.";
    renderFlaggedReportsList();
    return;
  }

  const pct = Math.round((compatible / total) * 100);
  hostEl.className = "assess-summary " + ((blocked > 0 || valFailed > 0) ? "is-fail" : review > 0 ? "is-warn" : "is-ok");
  mainEl.innerText = `${compatible} of ${total} reports ready (${pct}%)`;

  const parts = [];
  if (valPassed > 0) parts.push(`${valPassed} verified`);
  if (valFailed > 0) parts.push(`${valFailed} render error${valFailed === 1 ? "" : "s"}`);
  if (review > 0) parts.push(`${review} need${review === 1 ? "s" : ""} review`);
  if (blocked > 0) parts.push(`${blocked} blocked`);
  subEl.innerText = parts.length > 0 ? `· ${parts.join(" · ")}` : "· Ready to verify visuals or publish.";

  renderFlaggedReportsList();
}

function getFilteredReports() {
  const search = (document.getElementById("library-search")?.value || "").toLowerCase().trim();
  const valMap = getMergedValidationMap();

  return (reportsCache || []).filter(r => {
    const name = (r.name || "").toLowerCase();
    const folder = (r.folder || "").toLowerCase();
    if (search && !name.includes(search) && !folder.includes(search)) return false;

    if (currentLibFilter === "clean" && !(r.bucket === "Clean" || r.bucket === "AutoFixed")) return false;
    if (currentLibFilter === "review" && r.bucket !== "NeedsReview") return false;
    if (currentLibFilter === "blocked" && r.bucket !== "Blocked") return false;

    if (typeof currentValFilter !== "undefined" && currentValFilter !== "all") {
      const v = valMap.get(r.id);
      const vst = v?.status || "NotValidated";
      if (currentValFilter === "passed" && !(vst === "Passed" || vst === "Approved")) return false;
      if (currentValFilter === "offline" && vst !== "DataSourceOffline") return false;
      if (currentValFilter === "manual" && vst !== "NeedsManualCheck") return false;
      if (currentValFilter === "failed" && vst !== "Failed") return false;
    }

    return true;
  });
}

function renderReportLibrary() {
  const tbody = document.getElementById("library-table-body");
  const tableWrap = document.getElementById("assess-table-wrap");
  const cardsGrid = document.getElementById("val-evidence-grid");
  if (!tbody) return;

  const isCardsView = typeof currentValViewMode !== "undefined" && currentValViewMode === "cards";
  if (tableWrap) tableWrap.style.display = isCardsView ? "none" : "block";
  if (cardsGrid) cardsGrid.style.display = isCardsView ? "grid" : "none";

  if (!reportsCache || reportsCache.length === 0) {
    let body;
    if (libraryLoadError) {
      body = `
        <div style="color:var(--br-danger-text);font-weight:600;">Couldn't load the report list.</div>
        <div style="margin-top:4px;font-size:12px;">${escapeHtml(libraryLoadError)}</div>
        <button type="button" class="btn2 btn-sm empty-state-cta" data-lib-empty-action="retry">↻ Retry</button>`;
    } else if (!libraryLoaded) {
      // Skeleton rows keep the table's shape while the list is fetched, so the page
      // does not jump when the rows land. The cards view gets the same treatment below.
      tbody.innerHTML = skeletonRows(6, 6);
      if (cardsGrid) {
        cardsGrid.innerHTML = Array.from({ length: 3 }, () =>
          '<div class="card" style="padding:18px;">'
          + '<span class="bm-skeleton bm-skeleton-lg"></span>'
          + '<span class="bm-skeleton bm-skeleton-sm"></span>'
          + '<span class="bm-skeleton"></span></div>').join("");
      }
      return;
    } else {
      body = `
        <div>No reports discovered yet. Complete <strong>Step 1: Source &amp; Target</strong> first.</div>
        <button type="button" class="btn2 btn-sm empty-state-cta" data-lib-empty-action="connect">Go to Step 1: Source &amp; Target →</button>`;
    }

    tbody.innerHTML = `<tr><td colspan="6" style="text-align:center;color:var(--br-text-muted);padding:32px;">${body}</td></tr>`;
    if (cardsGrid) cardsGrid.innerHTML = `<div class="card" style="grid-column:1 / -1;padding:32px;text-align:center;color:var(--br-text-muted);">${body}</div>`;
    return;
  }

  const filtered = getFilteredReports();
  const valMap = getMergedValidationMap();

  const cleanCount = reportsCache.filter(r => r.bucket === "Clean" || r.bucket === "AutoFixed").length;
  const reviewCount = reportsCache.filter(r => r.bucket === "NeedsReview").length;
  const blockedCount = reportsCache.filter(r => r.bucket === "Blocked").length;

  // Counted up rather than swapped: a number that changed after a conversion or a
  // validation pass now says so instead of silently being different.
  countUp(document.getElementById("lib-count-all"), reportsCache.length);
  countUp(document.getElementById("lib-count-clean"), cleanCount);
  countUp(document.getElementById("lib-count-review"), reviewCount);
  countUp(document.getElementById("lib-count-blocked"), blockedCount);

  const btnSelectReady = document.getElementById("btn-select-clean-text");
  if (btnSelectReady) btnSelectReady.innerText = `Select Ready (${cleanCount})`;

  const footerStatus = document.getElementById("lib-footer-status");
  if (footerStatus) {
    const folderCount = new Set(reportsCache.map(r => r.folder || "/")).size;
    const verifiedCount = (validationSummaryCache?.reports || []).filter(v => v.status === "Passed" || v.status === "Approved").length;
    const rLabel = reportsCache.length === 1 ? "report" : "reports";
    const fLabel = folderCount === 1 ? "folder" : "folders";
    footerStatus.innerText = `${reportsCache.length} ${rLabel} across ${folderCount} ${fLabel} · ${verifiedCount} verified.`;
  }

  const convertedRun = isConvertedRun();
  const crystalRun = isCrystalRun();

  const buildRowModel = (r) => {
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
    const bucketLabel = isConverting ? "Converting" : isBlocked ? "Blocked" : isReview ? "Needs Review" : "Ready";

    let tagsHtml = "";
    if (r.featureTags) {
      const tags = (typeof r.featureTags === "string" ? r.featureTags.split(",") : r.featureTags).map(t => t.trim()).filter(Boolean);
      tagsHtml = tags.map(t => `<span style="font-size:10.5px;font-weight:600;padding:1px 5px;border-radius:4px;background:var(--br-info-bg);color:var(--br-primary);border:1px solid var(--br-info-border);margin-right:3px;">${escapeHtml(t)}</span>`).join("");
    }
    const reviewMsg = (r.blockReason === "CF-ASSEMBLY" || (r.featureTags && String(r.featureTags).includes("CustomAssembly")))
      ? "Uses custom assemblies — needs review"
      : (r.blockReason ? escapeHtml(r.blockReason) : "Requires review");
    const compatText = isReview
      ? `<span style="color:var(--br-warning-text);font-weight:600;">${reviewMsg}</span>`
      : (tagsHtml ? `${tagsHtml} <span style="color:var(--br-text-muted);">Native RDL</span>` : "100% Native RDL");

    let proofLine = `<div style="margin-top:3px;">${compatText}</div>`;
    let crystalRateBadge = "";
    if (convertedRun) {
      const verdict = valRecord.conversionVerdict || (isConverting ? "Converting..." : "");
      const hasRate = valRecord.conversionRate !== undefined && valRecord.conversionRate !== null;
      const rateLabel = hasRate ? `${Number(valRecord.conversionRate).toFixed(1).replace(/\.0$/, "")}%` : "";
      if (verdict && !isConverting) {
        const vUpper = String(verdict).toUpperCase();
        const vCls = (vUpper.includes("CONVERTED") || vUpper === "ACCEPTED") ? "pill ok" : vUpper.includes("REVIEW") ? "pill warn" : "pill fail";
        const vText = (rateLabel && !vUpper.includes("%")) ? `${verdict} · ${rateLabel}` : verdict;
        crystalRateBadge = `<span class="${vCls}" style="font-size:11px;margin-left:4px;">${escapeHtml(vText)}</span>`;
      }
      const m = r.fidelity?.mapped ?? r.fidelityMapped ?? 0;
      const a = r.fidelity?.approximated ?? r.fidelityApproximated ?? 0;
      const n = r.fidelity?.noEquivalent ?? r.fidelityNoEquivalent ?? 0;
      const u = r.fidelity?.unmapped ?? r.fidelityUnmapped ?? 0;
      const hasFidelityCounts = (m + a + n + u) > 0;

      // The row shows the verdict and the headline rate; everything behind that
      // number — the four component rates, the construct counts and the full
      // summary sentence — moves into the ⓘ bubble so a library of 400 reports
      // stays scannable. The backend summary string is unchanged: it is still
      // what the support bundle and the exports carry.
      const pct = (value) => (value === null || value === undefined)
        ? ""
        : `${Number(value).toFixed(1).replace(/\.0$/, "")}%`;
      const rateTone = (value) => {
        if (value === null || value === undefined) return "muted";
        const num = Number(value);
        if (num >= 99.5) return "ok";
        if (num >= 90) return "warn";
        return "bad";
      };

      const tooltipRows = [
        { label: "Verdict", value: isConverting ? "Converting…" : verdict, tone: "muted" },
        { label: "Conversion rate", value: pct(valRecord.conversionRate), tone: rateTone(valRecord.conversionRate) },
        { label: "Mapping", value: pct(r.mappingRate), tone: rateTone(r.mappingRate) },
        { label: "Expressions", value: pct(r.expressionRate), tone: rateTone(r.expressionRate) },
        { label: "Design", value: pct(r.designRate), tone: rateTone(r.designRate) },
        { label: "Preview", value: pct(r.previewRate), tone: rateTone(r.previewRate) }
      ];

      if (r.conversionDurationMs > 0) {
        const secs = r.conversionDurationMs / 1000;
        tooltipRows.push({
          label: "Converted in",
          value: secs >= 60 ? `${Math.floor(secs / 60)}m ${Math.round(secs % 60)}s` : `${secs.toFixed(1)}s`,
          tone: "muted"
        });
      }

      if (hasFidelityCounts) {
        tooltipRows.push({ label: "Constructs mapped", value: String(m), tone: "ok" });
        if (a > 0) tooltipRows.push({ label: "Approximated", value: String(a), tone: "warn" });
        if (n > 0) tooltipRows.push({ label: "No equivalent", value: String(n), tone: "bad" });
        if (u > 0) tooltipRows.push({ label: "Unmapped", value: String(u), tone: "bad" });
      }

      const fidelityInfo = typeof buildInfoTooltip === "function"
        ? buildInfoTooltip("Conversion fidelity", tooltipRows, {
          note: r.conversionSummary || "",
          ariaLabel: `Conversion fidelity for ${r.name || "this report"} — show details`
        })
        : "";

      if (fidelityInfo) {
        crystalRateBadge = `${crystalRateBadge}${fidelityInfo}`;
        // The detail now lives in the bubble, so the row keeps only the
        // compatibility note it would have carried without Crystal data.
        proofLine = isReview ? `<div style="margin-top:3px;">${compatText}</div>` : "";
      } else {
        proofLine = `<div style="margin-top:2px;">${compatText}</div>`;
      }
    }

    const valBadge = typeof getValidationStatusBadge === "function"
      ? getValidationStatusBadge(valRecord, convertedRun)
      : "";
    const actionsHtml = typeof buildUnifiedReportActionsHtml === "function"
      ? buildUnifiedReportActionsHtml(valRecord, convertedRun)
      : `<button type="button" class="btn2 btn-sm" data-val-action="viewer" data-report-id="${escapeHtml(r.id)}">Preview</button>`;

    const thumbUrl = valRecord.screenshotUrl || valRecord.crystalPreviewThumbUrl || valRecord.crystalDesignThumbUrl;
    return {
      r,
      valRecord,
      isBlocked,
      isSelected: selectedReportIds.has(r.id),
      sizeFormatted: r.sizeBytes > 1024 ? `${(r.sizeBytes / 1024).toFixed(1)} KB` : `${r.sizeBytes} B`,
      bucketClass,
      bucketLabel,
      crystalRateBadge,
      valBadge,
      proofLine,
      actionsHtml,
      thumbUrl
    };
  };

  if (filtered.length === 0) {
    const emptyMsg = `<tr><td colspan="6" style="text-align:center;color:var(--br-text-muted);padding:28px;">No reports match the active filter or search.</td></tr>`;
    tbody.innerHTML = emptyMsg;
    if (cardsGrid) cardsGrid.innerHTML = `<div class="card" style="grid-column:1 / -1;padding:28px;text-align:center;color:var(--br-text-muted);">No reports match the active filter or search.</div>`;
    updateSelectedCountUI();
    return;
  }

  const rows = filtered.map(buildRowModel);

  tbody.innerHTML = rows.map(m => {
    const safeId = escapeHtml(m.r.id);
    const evidence = m.valRecord.screenshotIsFailureEvidence === true;
    const thumbCell = m.thumbUrl
      ? `<img src="${escapeHtml(m.thumbUrl)}?t=${valRenderVersion}" alt="${evidence ? "Error snapshot for " : ""}${escapeHtml(m.r.name)}" data-val-action="zoom" data-report-id="${safeId}" style="width:64px;height:40px;object-fit:cover;object-position:top;border-radius:6px;border:1px solid ${evidence ? "var(--br-danger-border)" : "var(--br-border)"};cursor:pointer;" title="${evidence ? "Viewer output when render failed — click to expand" : "Click to expand preview"}">`
      : `<span style="font-size:11px;color:var(--br-text-subtle);">—</span>`;

    const subErr = m.valRecord.status === "DataSourceOffline"
      ? `<div style="font-size:11px;color:var(--br-info-text);margin-top:2px;">RDL valid (DB offline locally)</div>`
      : (m.valRecord.errorMessage ? `<div style="font-size:11px;color:var(--br-warning-text);margin-top:2px;max-width:260px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">${escapeHtml(m.valRecord.errorMessage)}</div>` : "");

    return `
      <tr>
        <td class="check-cell">
          <input type="checkbox" class="report-checkbox" data-id="${safeId}" ${m.isSelected ? "checked" : ""} ${m.isBlocked ? "disabled" : ""}
                 aria-label="Include ${escapeHtml(m.r.name)} in this migration"
                 title="${m.isBlocked ? "Blocked reports cannot be migrated" : "Include in migration & validation"}"
                 data-lib-action="toggle" data-report-id="${safeId}">
        </td>
        <td>${thumbCell}</td>
        <td>
          <strong>${escapeHtml(m.r.name)}</strong>
          <div class="mono" style="font-size:11.5px;color:var(--br-text-muted);">${escapeHtml(m.r.folder)} · ${m.sizeFormatted} · ${m.r.parameterCount || 0} params</div>
        </td>
        <td><span class="${m.bucketClass}">${m.bucketLabel}</span></td>
        <td style="font-size:12px;color:var(--br-text-secondary);">
          <div style="display:flex;align-items:center;flex-wrap:wrap;gap:4px;">${m.valBadge}${m.crystalRateBadge}</div>
          ${m.proofLine}${subErr}
        </td>
        <td style="text-align:right;white-space:nowrap;">${m.actionsHtml}</td>
      </tr>
    `;
  }).join("");

  if (cardsGrid && isCardsView) {
    cardsGrid.innerHTML = rows.map(m => {
      const safeId = escapeHtml(m.r.id);
      const evidence = m.valRecord.screenshotIsFailureEvidence === true;
      let borderStyle = "border: 1px solid var(--br-border);";
      if (m.valRecord.status === "Passed" || m.valRecord.status === "Approved") borderStyle = "border: 1px solid var(--br-success-border);";
      else if (m.valRecord.status === "DataSourceOffline") borderStyle = "border: 1px solid var(--br-info-border);";
      else if (m.valRecord.status === "NeedsManualCheck") borderStyle = "border: 1px solid var(--br-warning-border);";
      else if (m.valRecord.status === "Failed") borderStyle = "border: 1px solid var(--br-danger-border);";

      let thumbHtml;
      if (m.thumbUrl) {
        thumbHtml = `
          <div style="height:148px;width:100%;background:var(--br-surface-alt);border-bottom:1px solid ${evidence ? "var(--br-danger-border)" : "var(--br-border)"};position:relative;overflow:hidden;cursor:pointer;" data-val-action="zoom" data-report-id="${safeId}">
            <img src="${escapeHtml(m.thumbUrl)}?t=${valRenderVersion}" alt="${evidence ? "Error output for " : ""}${escapeHtml(m.r.name)}" style="width:100%;height:100%;object-fit:cover;object-position:top;" loading="lazy">
            ${evidence ? `<div style="position:absolute;top:6px;left:6px;background:var(--br-danger);color:#fff;font-size:10.5px;font-weight:700;padding:2px 6px;border-radius:4px;">Viewer Error Output</div>` : ""}
            <div style="position:absolute;bottom:6px;right:6px;background:rgba(15,23,42,0.72);color:#fff;font-size:10.5px;padding:2px 6px;border-radius:4px;">Expand</div>
          </div>`;
      } else {
        thumbHtml = `
          <div style="height:105px;width:100%;background:var(--br-surface-alt);border-bottom:1px solid var(--br-border);display:flex;align-items:center;justify-content:center;color:var(--br-text-subtle);font-size:12px;padding:0 12px;text-align:center;">
            ${crystalRun ? "Crystal proof ready — click Compare" : convertedRun ? "Fidelity ledger ready — click Compare" : "Pending visual verification"}
          </div>`;
      }

      return `
        <div class="card" style="padding:0;overflow:visible;display:flex;flex-direction:column;border-radius:12px;${borderStyle}">
          ${thumbHtml}
          <div style="padding:13px 14px;flex:1;display:flex;flex-direction:column;">
            <div style="display:flex;justify-content:space-between;align-items:flex-start;margin-bottom:6px;gap:8px;flex-wrap:wrap;">
              <label style="display:flex;align-items:center;gap:6px;cursor:pointer;font-weight:700;font-size:13.5px;color:var(--br-text);word-break:break-word;">
                <input type="checkbox" class="report-checkbox" ${m.isSelected ? "checked" : ""} ${m.isBlocked ? "disabled" : ""} data-lib-action="toggle" data-report-id="${safeId}">
                <span>${escapeHtml(m.r.name)}</span>
              </label>
              <span class="${m.bucketClass}">${m.bucketLabel}</span>
            </div>
            <div class="mono" style="font-size:11px;color:var(--br-text-muted);margin-bottom:6px;">${escapeHtml(m.r.folder)} · ${m.sizeFormatted}</div>
            <div style="display:flex;gap:4px;flex-wrap:wrap;align-items:center;margin-bottom:6px;">${m.valBadge}${m.crystalRateBadge}</div>
            <div style="font-size:12px;color:var(--br-text-secondary);margin-bottom:10px;">${m.proofLine}</div>
            <div style="margin-top:auto;display:flex;justify-content:flex-end;align-items:center;padding-top:10px;border-top:1px solid var(--br-border-subtle);">${m.actionsHtml}</div>
          </div>
        </div>
      `;
    }).join("");
  }

  // Rows arrive in reading order rather than all at once.
  staggerRows(isCardsView ? cardsGrid : tbody, isCardsView ? ".card" : "tr");

  updateSelectedCountUI();
}

function handleReportCheckboxChange(reportId, checked) {
  if (checked) {
    selectedReportIds.add(reportId);
  } else {
    selectedReportIds.delete(reportId);
  }
  updateSelectedCountUI();
}

function toggleSelectAllReports(checked) {
  // Select-all used to ignore the active filter and happily include Blocked reports, which then
  // travelled into validation and upload only to be skipped there.
  const visible = getFilteredReports().filter(r => r.bucket !== "Blocked");
  if (checked) {
    visible.forEach(r => selectedReportIds.add(r.id));
  } else {
    visible.forEach(r => selectedReportIds.delete(r.id));
  }
  document.querySelectorAll(".report-checkbox:not([disabled])").forEach(cb => cb.checked = checked);
  const masterCb = document.getElementById("lib-select-all");
  if (masterCb) masterCb.checked = checked;
  updateSelectedCountUI();
}

function selectAllReady() {
  selectedReportIds.clear();
  reportsCache.forEach(r => {
    if ((r.bucket === "Clean" || r.bucket === "AutoFixed") && r.status !== "Excluded") {
      selectedReportIds.add(r.id);
    }
  });
  renderReportLibrary();
  showToast(`Selected ${selectedReportIds.size} compatible reports for migration.`);
}

function selectAllCleanAndAutoFix() {
  selectAllReady();
}

function updateSelectedCountUI() {
  const count = selectedReportIds.size;
  const total = reportsCache.length;

  const countEl = document.getElementById("lib-selected-count");
  if (countEl) countEl.innerText = count;

  const totalEl = document.getElementById("lib-total-count");
  if (totalEl) totalEl.innerText = total;

  // The master checkbox reflects the selectable rows actually on screen, not the whole cache.
  const selectable = getFilteredReports().filter(r => r.bucket !== "Blocked");
  const masterCb = document.getElementById("lib-select-all");
  if (masterCb) {
    const selectedVisible = selectable.filter(r => selectedReportIds.has(r.id)).length;
    masterCb.checked = selectable.length > 0 && selectedVisible === selectable.length;
    masterCb.indeterminate = selectedVisible > 0 && selectedVisible < selectable.length;
  }

  const btnFooter = document.getElementById("btn-footer-migrate-text");
  if (btnFooter) btnFooter.innerText = `Continue to Publish & Cutover (${count}) →`;

  // The primary CTA used to stay enabled at 0 selected.
  const btnFooterEl = btnFooter?.closest("button");
  if (btnFooterEl) {
    btnFooterEl.disabled = count === 0;
    btnFooterEl.title = count === 0 ? "Select at least one report to continue" : "";
  }

  const delModalCount = document.getElementById("del-modal-selected-count");
  if (delModalCount) delModalCount.innerText = count;

  const delModalTotal = document.getElementById("del-modal-total-count");
  if (delModalTotal) delModalTotal.innerText = total;

  const selectCleanBtn = document.getElementById("btn-select-clean-text");
  if (selectCleanBtn) {
    const eligible = reportsCache.filter(r => r.bucket === "Clean" || r.bucket === "AutoFixed").length;
    selectCleanBtn.innerText = `Select Ready (${eligible})`;
  }

  const runTextEl = document.getElementById("btn-run-validation-text");
  if (runTextEl) {
    runTextEl.innerText = count > 0
      ? `Validate Selected (${count})`
      : (total > 0 ? `Validate All (${total})` : "Validate All Reports");
  }

  // Proving re-converts with the full evidence set, which only Crystal produces.
  const proveBtn = document.getElementById("btn-prove-selected");
  if (proveBtn) {
    const crystal = typeof isCrystalRun === "function" && isCrystalRun();
    proveBtn.style.display = crystal ? "" : "none";
    proveBtn.innerText = count > 0 ? `Prove Selected (${count})` : "Prove (recommended set)";
  }
}

// Captures the full evidence set for reports that were converted without it. With nothing selected it
// asks the server for the recommended set: every report whose first pass left a question open, plus a
// 5% control sample of the clean ones — without the control, "clean" is an assertion, not a measurement.
async function proveSelectedReports() {
  if (!currentRun) return;

  let ids = Array.from(selectedReportIds);
  let how = `${ids.length} selected report(s)`;

  if (ids.length === 0) {
    let selection;
    try {
      selection = await Api.getCrystalProofSelection(currentRun.id);
    } catch (err) {
      showToast(err?.message || "Could not work out which reports to prove.", true);
      return;
    }
    ids = (selection?.reports || []).map(r => r.reportId);
    if (ids.length === 0) {
      showToast("Nothing to prove: no report has been converted yet.");
      return;
    }
    how = `${selection.flaggedCount} report(s) that need a closer look and ${selection.controlCount} clean control(s)`;
    if (!confirm(`Prove ${how}?\n\nEach one is converted again with every snapshot and diff image, which takes longer than the first pass.`)) {
      return;
    }
  }

  try {
    await Api.proveCrystalReports(currentRun.id, ids);
    showToast(`Proving ${how}. The conversion runs in the background; the rows update as it goes.`);
  } catch (err) {
    showToast(err?.message || "The proving pass could not be started.", true);
  }
}


async function startMigrationWithSelected() {
  if (!currentRun) return;
  if (selectedReportIds.size === 0) {
    showToast("Please select at least one report to migrate.");
    return;
  }

  await withButtonProgress(
    "btn-footer-migrate",
    "Saving Selection...",
    "Preparing Selected Reports for Publish",
    async () => {
      try {
        await Api.selectReports(currentRun.id, Array.from(selectedReportIds));
        switchTab("publish");
      } catch (err) {
        showToast("Publish navigation error: " + err.message);
      }
    },
    `Updating ${selectedReportIds.size} selected report(s)...`
  );
}

function filterReportLibrary() {
  renderReportLibrary();
}

function setLibraryFilter(filter, el) {
  currentLibFilter = filter;
  document.querySelectorAll("#library-filter-chips .chip").forEach(c => c.classList.remove("active"));
  const target = el || document.querySelector(`#library-filter-chips .chip[data-filter="${filter}"]`);
  if (target) target.classList.add("active");
  renderReportLibrary();
}

async function runAssessmentAndGoToDashboard() {
  if (!currentRun) return;
  await withButtonProgress(
    "btn-run-assessment",
    "Assessing...",
    "Running Compatibility Assessment",
    async (opId) => {
      await Api.checkEstate(currentRun.id);
      for (let i = 0; i < 15; i++) {
        await new Promise(r => setTimeout(r, 400));
        const poll = await Api.pollState(currentRun.id);
        if (poll && poll.status === "Analysed") break;
        updateActivity(opId, "Evaluating RDL schemas & compatibility rules...", Math.min(90, 20 + i * 5));
      }
      await refreshDashboardState();
      switchTab("assess");
    },
    "Analyzing RDL schemas, expressions, datasources, and assemblies..."
  );
}

// -----------------------------------------------------------------------------
// Step 2: Assessment KPI Tiles
// -----------------------------------------------------------------------------
/// Kept as the public entry point used by the poller and by switchTab. It no longer reads its own
/// counters from pollState: if the server reports more reports than the table holds, the table is
/// stale (or its fetch failed), so we re-fetch rather than render two disagreeing numbers.
async function refreshDashboardState(knownPoll) {
  if (!currentRun) return;
  try {
    const poll = knownPoll || await Api.pollState(currentRun.id);
    const serverTotal = poll?.reportsTotal || 0;
    const localTotal = reportsCache?.length || 0;

    if (!libraryLoaded || libraryLoadError || serverTotal !== localTotal) {
      await refreshLibraryState();
      return;
    }

    renderAssessmentTiles();
  } catch (err) {
    console.warn("Dashboard refresh error:", err);
  }
}

function renderFlaggedReportsList() {
  const container = document.getElementById("dash-flagged-list");
  if (!container) return;
  const flaggedCard = document.getElementById("dash-flagged-card");

  const flagged = reportsCache.filter(r => r.bucket === "NeedsReview" || r.bucket === "Blocked");
  if (flagged.length === 0) {
    if (flaggedCard) flaggedCard.style.display = "none";
    container.innerHTML = "";
    return;
  }
  if (flaggedCard) flaggedCard.style.display = "block";

  container.innerHTML = flagged.map(r => {
    const noEqCount = Number(r.fidelity?.noEquivalent || 0);
    const unmappedCount = Number(r.fidelity?.unmapped || 0);
    let desc = r.blockReason || "Tagged for review";
    if (r.blockReason === "CF-ASSEMBLY" || (r.featureTags && String(r.featureTags).includes("CustomAssembly"))) {
      desc = "Uses custom assemblies — inspect RDL or edit before publish";
    } else if (r.blockReason === "CR-NO-EQUIV") {
      desc = noEqCount > 0
        ? `CR-NO-EQUIV · ${noEqCount} Crystal construct(s) have no direct RDL equivalent — inspect fidelity gaps or edit layout`
        : "CR-NO-EQUIV · Contains Crystal constructs without direct RDL equivalent";
    } else if (r.blockReason === "CR-UNMAPPED" || unmappedCount > 0) {
      desc = `${r.blockReason || "CR-UNMAPPED"} · ${unmappedCount} unmapped Crystal item(s) require manual review`;
    }

    return `
      <div class="flagged-item">
        <div>
          <strong>${escapeHtml(r.name)}</strong>
          <span style="color:var(--br-text-muted);font-size:11.5px;margin-left:6px;">${escapeHtml(r.folder)}</span>
          <div style="font-size:12px;color:var(--br-text-secondary);margin-top:2px;">${escapeHtml(desc)}</div>
        </div>
        <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
          <span class="pill ${r.bucket === "Blocked" ? "fail" : "warn"}">${r.bucket === "Blocked" ? "Blocked" : "Needs Review"}</span>
          <button type="button" class="btn2 btn-sm" data-flagged-action="inspect" data-report-id="${escapeHtml(r.id)}" title="${isConvertedRun() ? "Open Fidelity Ledger to inspect flagged constructs and guidance" : "Inspect flagged issues and RDL XML diff"}">Inspect</button>
          <button type="button" class="btn2 btn-sm" data-flagged-action="designer" data-report-id="${escapeHtml(r.id)}" title="Edit converted report in Bold Reports Designer">Edit</button>
        </div>
      </div>
    `;
  }).join("");
}

function setBarAndPct(idPrefix, pct) {
  const pctEl = document.getElementById(`${idPrefix}-pct`);
  const barEl = document.getElementById(`${idPrefix}-bar`);
  if (pctEl) pctEl.innerText = `${pct}%`;
  if (barEl) barEl.style.width = `${pct}%`;
}

async function recheckEstate() {
  if (!currentRun) return;
  await withButtonProgress(
    "btn-recheck-estate",
    "Re-evaluating...",
    "Re-running Compatibility Assessment",
    async () => {
      if (isConvertedRun()) {
        await Api.reclassifyRun(currentRun.id);
        await refreshLibraryState();
        showToast("Conversion classification and fidelity summary refreshed.");
        return;
      }
      await Api.checkEstate(currentRun.id);
      for (let i = 0; i < 15; i++) {
        await new Promise(r => setTimeout(r, 400));
        const poll = await Api.pollState(currentRun.id);
        if (poll && poll.status === "Analysed") break;
      }
      await refreshDashboardState();
      showToast("Assessment updated.");
    },
    "Re-evaluating compatibility rules across staged reports..."
  );
}

// -----------------------------------------------------------------------------
// Step 2: AI restructure of converted reports below 100%. On demand: the button starts it, the
// server works through the reports one at a time, and each result stays a candidate until the
// operator accepts it in that report's Compare view, AI Restructure tab.
// -----------------------------------------------------------------------------
let aiRestructurePollTimer = null;
let aiRestructureRunId = null;

async function refreshAiRestructurePanel() {
  const card = document.getElementById("assess-ai-restructure-card");
  if (!card) return;

  if (!currentRun || !isConvertedRun()) {
    card.style.display = "none";
    stopAiRestructurePolling();
    return;
  }

  const runId = currentRun.id;
  let data;
  try {
    data = await Api.getAiRestructureStatus(runId);
  } catch (err) {
    card.style.display = "block";
    setAiRestructureStatus("Could not load the AI restructure status: " + (err?.message || "unknown error"));
    return;
  }
  if (!currentRun || currentRun.id !== runId) return;

  if (!data || data.applicable === false) {
    card.style.display = "none";
    return;
  }

  card.style.display = "block";
  renderAiRestructurePanel(data);

  if (data.running) {
    startAiRestructurePolling(runId);
  } else if (aiRestructureRunId === runId && aiRestructurePollTimer) {
    stopAiRestructurePolling();
    showToast("AI restructure finished. Review each candidate in its Compare view, AI Restructure tab.");
  }
}

function setAiRestructureStatus(text) {
  const el = document.getElementById("assess-ai-restructure-status");
  if (el) el.textContent = text;
}

function renderAiRestructurePanel(data) {
  const eligible = Array.isArray(data.eligible) ? data.eligible : [];
  const plans = Array.isArray(data.plans) ? data.plans : [];
  const count = s => plans.filter(p => p.status === s).length;
  const ready = count("Ready"), accepted = count("Accepted"), failed = count("Failed"), none = count("NoChanges");

  const btn = document.getElementById("btn-ai-restructure-bulk");
  if (btn) {
    // A report with a candidate waiting, or whose last attempt found no applicable edit, is not
    // re-sent in bulk: the operator reviews it, or retries it on its own from the Compare view.
    const pending = eligible.filter(id => !plans.some(p => p.reportId === id && (p.status === "Ready" || p.status === "NoChanges")));
    btn.dataset.pending = JSON.stringify(pending);
    btn.disabled = data.running || !data.configured || pending.length === 0;
    btn.innerText = data.running
      ? "Restructuring…"
      : pending.length > 0
        ? `AI-restructure ${pending.length} report(s) below 100%`
        : "AI-restructure reports below 100%";
    btn.title = !data.configured
      ? (data.reason || "Add an AI provider key in Settings, AI Review.")
      : `Sends each report's unmapped constructs and RDL (connection strings withheld) to the AI, one report at a time. Counts against the run's limit of ${data.maxPerRun ?? "?"} AI calls.`;
  }

  let status;
  if (!data.configured) {
    status = `${eligible.length} report(s) converted below 100%. Add an AI provider key in Settings, AI Review, to restructure them.`;
  } else if (data.running) {
    status = `Restructuring one report at a time… ${plans.length} plan(s) so far. Nothing is applied until you accept it.`;
  } else if (eligible.length === 0 && plans.length === 0) {
    status = "Every converted report mapped at 100%: nothing to restructure.";
  } else {
    const parts = [`${eligible.length} report(s) below 100%`];
    if (ready) parts.push(`${ready} candidate(s) waiting for review`);
    if (accepted) parts.push(`${accepted} accepted`);
    if (none) parts.push(`${none} with no applicable edit`);
    if (failed) parts.push(`${failed} failed`);
    status = parts.join(" · ") + ". AI edits stay candidates until you accept them.";
  }
  setAiRestructureStatus(status);

  const body = document.getElementById("assess-ai-restructure-body");
  if (!body) return;
  if (plans.length === 0) {
    body.innerHTML = '<p style="margin:0;font-size:12.5px;color:var(--br-text-muted);">No report has been restructured yet.</p>';
    return;
  }

  const sorted = [...plans].sort((a, b) => String(a.reportName || "").localeCompare(String(b.reportName || "")));
  body.innerHTML = '<div class="table-scroll" style="max-height:240px;border:1px solid var(--br-border);border-radius:10px;background:var(--br-surface);">'
    + "<table><thead><tr><th>Report</th><th>Result</th><th>Edits</th><th>Unresolved</th><th></th></tr></thead><tbody>"
    + sorted.map(p => {
      const pill = typeof aiRestructureStatusPill === "function" ? aiRestructureStatusPill(p.status) : escapeHtml(p.status || "");
      return "<tr>"
        + "<td><strong>" + escapeHtml(p.reportName || "") + "</strong>"
        + (p.status === "Failed" && p.reason ? '<div style="font-size:11.5px;color:var(--br-text-secondary);">' + escapeHtml(p.reason) + "</div>" : "")
        + "</td>"
        + "<td>" + pill + "</td>"
        + "<td>" + escapeHtml(String(p.applied ?? 0)) + " applied" + (p.skipped ? " · " + escapeHtml(String(p.skipped)) + " skipped" : "") + "</td>"
        + "<td>" + escapeHtml(String(p.unresolvedCount ?? 0)) + "</td>"
        + '<td style="text-align:right;"><button type="button" class="btn2 btn-sm" data-ai-restructure-open="' + escapeHtml(p.reportId) + '">Review</button></td>'
        + "</tr>";
    }).join("")
    + "</tbody></table></div>";

  body.querySelectorAll("[data-ai-restructure-open]").forEach(el => {
    el.addEventListener("click", () => openVisualCompareModal(el.getAttribute("data-ai-restructure-open"), false, "restructure"));
  });
}

function toggleAiRestructureBody() {
  const body = document.getElementById("assess-ai-restructure-body");
  const btn = document.getElementById("btn-toggle-ai-restructure-body");
  if (!body) return;
  const open = body.style.display === "none";
  body.style.display = open ? "block" : "none";
  if (btn) {
    btn.setAttribute("aria-expanded", open ? "true" : "false");
    btn.innerText = open ? "Results ▴" : "Results ▾";
  }
}

async function runAiRestructureBelowFull() {
  if (!currentRun || !isConvertedRun()) return;
  const btn = document.getElementById("btn-ai-restructure-bulk");
  let pending = [];
  try { pending = JSON.parse(btn?.dataset.pending || "[]"); } catch { pending = []; }
  if (pending.length === 0) {
    showToast("No converted report below 100% is waiting for a restructure.");
    return;
  }

  if (!confirm(`Ask the AI to restructure ${pending.length} report(s) converted below 100%?\n\n`
    + "Each report's unmapped constructs and RDL (connection strings withheld) are sent to your AI provider, one report at a time. "
    + "The results are candidates: no staged RDL changes until you accept it.")) {
    return;
  }

  if (btn) { btn.disabled = true; btn.innerText = "Starting…"; }
  try {
    const res = await Api.runAiRestructureBulk(currentRun.id, pending);
    showToast(res?.message || "AI restructure started.");
    startAiRestructurePolling(currentRun.id);
  } catch (err) {
    showToast(err?.message || "The AI restructure could not start.", true);
  }
  await refreshAiRestructurePanel();
}

function startAiRestructurePolling(runId) {
  if (aiRestructurePollTimer && aiRestructureRunId === runId) return;
  stopAiRestructurePolling();
  aiRestructureRunId = runId;
  aiRestructurePollTimer = setInterval(() => {
    if (!currentRun || currentRun.id !== runId) { stopAiRestructurePolling(); return; }
    refreshAiRestructurePanel();
  }, 4000);
}

function stopAiRestructurePolling() {
  if (aiRestructurePollTimer) clearInterval(aiRestructurePollTimer);
  aiRestructurePollTimer = null;
  aiRestructureRunId = null;
}

function getFidelityStatusMeta(status) {
  const s = String(status || "Unmapped");
  const lower = s.toLowerCase();
  if (lower === "mapped") return { cls: "pill ok", label: "Mapped" };
  if (lower === "approximated") return { cls: "pill warn", label: "Approximated" };
  if (lower === "noequivalent") return { cls: "pill fail", label: "NoEquivalent" };
  if (lower === "notapplicable") return { cls: "pill", label: "NotApplicable" };
  return { cls: "pill fail", label: "Unmapped" };
}

async function loadRunFidelity() {
  if (!currentRun || !isConvertedRun()) return;
  const card = document.getElementById("assess-fidelity-card");
  const tbody = document.getElementById("assess-fidelity-tbody");
  if (!card || !tbody) return;

  card.style.display = "block";
  const titleEl = document.getElementById("assess-fidelity-title");
  if (titleEl) {
    const mode = getRunEntryMode(currentRun);
    titleEl.textContent = mode === "crystal"
      ? "Crystal Construct Fidelity"
      : `${getModeDisplayLabel(mode)} Construct Fidelity`;
  }
  const csvLink = document.getElementById("btn-export-fidelity-csv");
  const htmlLink = document.getElementById("btn-export-summary-html");
  if (csvLink) csvLink.href = Api.getCrystalExportUrl(currentRun.id, "fidelity.csv");
  if (htmlLink) htmlLink.href = Api.getCrystalExportUrl(currentRun.id, "summary.html");

  try {
    const data = await Api.getRunFidelity(currentRun.id);
    runFidelityCache = data;
    renderRunFidelitySummary(data);
  } catch (err) {
    tbody.innerHTML = `<tr><td colspan="5" style="color:var(--br-danger-text);padding:12px;">Failed to load fidelity summary: ${escapeHtml(err.message)}</td></tr>`;
  }
}

function renderRunFidelitySummary(data) {
  const tbody = document.getElementById("assess-fidelity-tbody");
  if (!tbody) return;

  const groups = Array.isArray(data)
    ? data
    : (data?.constructs || data?.groups || data?.grouped || data?.items || data?.findings || []);

  // Compute totals from API summary OR sum from reportsCache OR grouped rows
  let mapped = data?.totals?.mapped ?? data?.mapped ?? null;
  let approx = data?.totals?.approximated ?? data?.approximated ?? null;
  let noEq = data?.totals?.noEquivalent ?? data?.noEquivalent ?? null;
  let unmapped = data?.totals?.unmapped ?? data?.unmapped ?? null;

  if (mapped === null && reportsCache && reportsCache.length > 0) {
    mapped = reportsCache.reduce((s, r) => s + (r.fidelity?.mapped ?? r.fidelityMapped ?? 0), 0);
    approx = reportsCache.reduce((s, r) => s + (r.fidelity?.approximated ?? r.fidelityApproximated ?? 0), 0);
    noEq = reportsCache.reduce((s, r) => s + (r.fidelity?.noEquivalent ?? r.fidelityNoEquivalent ?? 0), 0);
    unmapped = reportsCache.reduce((s, r) => s + (r.fidelity?.unmapped ?? r.fidelityUnmapped ?? 0), 0);
  }

  if ((mapped === null || (mapped + (approx || 0) + (noEq || 0) + (unmapped || 0)) === 0) && groups.length > 0) {
    mapped = 0; approx = 0; noEq = 0; unmapped = 0;
    for (const g of groups) {
      const c = Number(g.count ?? g.findingsCount ?? 1) || 0;
      const st = String(g.status || "").toLowerCase();
      if (st === "mapped") mapped += c;
      else if (st === "approximated") approx += c;
      else if (st === "noequivalent") noEq += c;
      else if (st === "unmapped") unmapped += c;
    }
  }

  const setTxt = (id, text) => { const el = document.getElementById(id); if (el) el.innerText = text; };
  setTxt("fidelity-chip-mapped", `Mapped: ${mapped || 0}`);
  setTxt("fidelity-chip-approx", `Approx: ${approx || 0}`);
  setTxt("fidelity-chip-noeq", `NoEquiv: ${noEq || 0}`);
  setTxt("fidelity-chip-unmapped", `Unmapped: ${unmapped || 0}`);

  if (groups.length === 0) {
    tbody.innerHTML = `<tr><td colspan="5" style="text-align:center;color:var(--br-text-muted);padding:14px;">No construct fidelity findings recorded yet.</td></tr>`;
    return;
  }

  tbody.innerHTML = groups.map(g => {
    const meta = getFidelityStatusMeta(g.status);
    const safeUrl = sanitizeExternalUrl(g.articleUrl);
    return `
      <tr>
        <td><strong>${escapeHtml(g.construct || "Unknown")}</strong></td>
        <td><span class="${meta.cls}" style="font-size:11px;">${escapeHtml(meta.label)}</span></td>
        <td class="mono">${escapeHtml(g.count ?? g.findingsCount ?? 0)}</td>
        <td class="mono">${escapeHtml(g.reportCount ?? 1)}</td>
        <td>${safeUrl ? `<a href="${escapeHtml(safeUrl)}" target="_blank" rel="noopener noreferrer" style="color:var(--br-accent);font-weight:600;font-size:12px;">Guide ↗</a>` : `<span style="color:var(--br-text-subtle);font-size:11.5px;">—</span>`}</td>
      </tr>`;
  }).join("");
}

async function reclassifyCrystalRun() {
  if (!currentRun) return;
  await withButtonProgress(
    "btn-reclassify-run",
    "Reclassifying...",
    "Reclassifying Crystal Reports",
    async () => {
      try {
        await Api.reclassifyRun(currentRun.id);
        await refreshLibraryState();
        showToast("Reclassified Crystal reports with current rules.");
      } catch (err) {
        showToast("Reclassify failed: " + err.message, true);
      }
    },
    "Re-evaluating RDL compatibility rules and updating buckets..."
  );
}

async function runDependencyVerification() {
  if (!currentRun) return;
  const host = document.getElementById("dep-verify-results");
  await withButtonProgress(
    "btn-verify-links",
    "Verifying Links...",
    "Verifying Subreport & Dataset Links",
    async () => {
      try {
        const res = await Api.verifyDependencies(currentRun.id);
        renderDependencyVerificationResults(res);
        showToast(res.reportsWithIssues > 0
          ? `Link verification found ${res.reportsWithIssues} report(s) with broken links or cycles.`
          : `All ${res.totalReports} report link(s) verified cleanly!`);
      } catch (err) {
        if (host) {
          host.style.display = "block";
          host.innerHTML = `<span style="color:var(--br-danger-text);font-size:12.5px;">Verification error: ${escapeHtml(err.message)}</span>`;
        }
        showToast("Dependency verification failed: " + err.message);
      }
    },
    "Checking DataSourceReference, SharedDataSetReference, and Subreport targets..."
  );
}

function renderDependencyVerificationResults(summary) {
  const host = document.getElementById("dep-verify-results");
  if (!host || !summary) return;
  host.style.display = "block";

  const reports = summary.reports || [];
  const brokenRows = [];
  for (const rep of reports) {
    for (const link of (rep.links || [])) {
      if (!link.resolved || link.isCycle) {
        const candidates = link.linkType === "DataSource"
          ? (summary.availableDataSources || [])
          : link.linkType === "DataSet"
            ? (summary.availableDataSets || [])
            : (summary.availableReports || []).filter(p => p.toLowerCase() !== (rep.path || "").toLowerCase());
        brokenRows.push({ rep, link, candidates });
      }
    }
  }

  host.innerHTML = `
    <div style="display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap;margin-bottom:8px;">
      <div style="display:flex;gap:8px;flex-wrap:wrap;">
        <span class="pill ok">Healthy Reports: ${summary.healthyReports}/${summary.totalReports}</span>
        <span class="pill ${summary.brokenDataSources > 0 ? "fail" : ""}">Broken DataSources: ${summary.brokenDataSources}</span>
        <span class="pill ${summary.brokenDataSets > 0 ? "fail" : ""}">Broken Datasets: ${summary.brokenDataSets}</span>
        <span class="pill ${summary.brokenSubreports > 0 ? "fail" : ""}">Broken Subreports: ${summary.brokenSubreports}</span>
        ${summary.cyclesDetected > 0 ? `<span class="pill fail">Subreport Cycles: ${summary.cyclesDetected}</span>` : ""}
      </div>
      <button type="button" class="btn-ghost btn-sm" data-dep-action="hide">✕ Hide</button>
    </div>
    ${brokenRows.length === 0
      ? `<div style="font-size:12.5px;color:var(--br-success-text);">All shared data sources, shared datasets, and subreport references resolve cleanly across staged items.</div>`
      : `<div class="table-scroll">
          <table>
            <thead><tr><th>Report</th><th>Link Type</th><th>Missing / Broken Reference</th><th>Issue</th><th>Rebind Target</th></tr></thead>
            <tbody>
              ${brokenRows.map((row, idx) => {
        const selectId = `rebind-sel-${idx}`;
        const optionsHtml = row.candidates.length > 0
          ? row.candidates.map(c => `<option value="${escapeHtml(c)}">${escapeHtml(c)}</option>`).join("")
          : `<option value="">No candidates in catalog</option>`;
        return `
                  <tr>
                    <td><strong>${escapeHtml(row.rep.name)}</strong><br><small style="color:var(--br-text-muted);">${escapeHtml(row.rep.path)}</small></td>
                    <td><span class="pill warn" style="font-size:11px;">${escapeHtml(row.link.linkType)}</span></td>
                    <td style="font-family:var(--br-font-mono);font-size:11.5px;">${escapeHtml(row.link.reference)}</td>
                    <td style="font-size:12px;color:var(--br-danger-text);">${escapeHtml(row.link.issue || "Unresolved reference")}</td>
                    <td style="white-space:nowrap;">
                      ${row.candidates.length > 0
            ? `<select id="${escapeHtml(selectId)}" style="height:28px;border:1px solid var(--br-border-strong);border-radius:4px;font-size:11.5px;max-width:210px;">${optionsHtml}</select>
                           <button type="button" class="btn2 btn-sm" style="margin-left:4px;" data-dep-action="rebind" data-report-id="${escapeHtml(row.rep.reportId)}" data-link-type="${escapeHtml(row.link.linkType)}" data-reference="${escapeHtml(row.link.reference)}" data-select-id="${escapeHtml(selectId)}">Rebind</button>`
            : `<span style="font-size:11.5px;color:var(--br-text-muted);">No staged target</span>`}
                    </td>
                  </tr>`;
      }).join("")}
            </tbody>
          </table>
        </div>`}`;
}

async function rebindBrokenLink(reportId, referenceType, oldReference, selectId) {
  if (!currentRun) return;
  const newReference = document.getElementById(selectId)?.value;
  if (!newReference) return;

  try {
    const res = await Api.rebindReference(currentRun.id, reportId, {
      referenceType,
      oldReference,
      newReference
    });
    if (res.success) {
      showToast(res.message || "Reference updated.");
      await runDependencyVerification();
    } else {
      showToast(res.message || "Rebind failed.");
    }
  } catch (err) {
    showToast("Rebind failed: " + err.message);
  }
}

// -----------------------------------------------------------------------------
// Step 3: Publish & Cutover Helpers
// -----------------------------------------------------------------------------
