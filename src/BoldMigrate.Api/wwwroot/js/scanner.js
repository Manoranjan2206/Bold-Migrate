// Public & Studio .RDL Compatibility Scanner
// Supports 100% Client-Side In-Browser RDL parsing + optional Deep Server Transform Analysis (/api/scanner/analyse).

(function () {
  const CF_RULES = {
    "CF-ASSEMBLY": {
      code: "CF-ASSEMBLY",
      bucket: "NeedsReview",
      message: "Uses custom assemblies (CodeModule) — review before cutover.",
      article: "https://support.boldreports.com/kb/custom-assemblies"
    },
    "CF-CODE-NET": {
      code: "CF-CODE-NET",
      bucket: "NeedsReview",
      message: "Contains embedded VB code referencing System.* .NET framework types.",
      article: "https://support.boldreports.com/kb/embedded-code-net"
    },
    "CF-CODE-SIMPLE": {
      code: "CF-CODE-SIMPLE",
      bucket: "AutoFixed",
      message: "Contains simple embedded VB code, carried over as is.",
      article: "https://support.boldreports.com/kb/embedded-code-simple"
    },
    "CF-SUBREPORT": {
      code: "CF-SUBREPORT",
      bucket: "NeedsReview",
      message: "Contains subreport controls — verify subreport paths after migration.",
      article: "https://support.boldreports.com/kb/subreports"
    },
    "CF-LOOKUP": {
      code: "CF-LOOKUP",
      bucket: "AutoFixed",
      message: "Uses scoped aggregate expressions (Lookup, LookupSet, RunningValue, Previous, Aggregate).",
      article: "https://support.boldreports.com/kb/scoped-aggregates"
    },
    "CF-MAP": {
      code: "CF-MAP",
      bucket: "NeedsReview",
      message: "Uses a Map visual control.",
      article: "https://support.boldreports.com/kb/maps"
    },
    "CF-GAUGE": {
      code: "CF-GAUGE",
      bucket: "NeedsReview",
      message: "Uses a GaugePanel visual control.",
      article: "https://support.boldreports.com/kb/gauges"
    },
    "CF-INTERACTIVE-SORT": {
      code: "CF-INTERACTIVE-SORT",
      bucket: "Clean",
      message: "Uses interactive column sorting (UserSort).",
      article: "https://support.boldreports.com/kb/interactive-sort"
    },
    "CF-RICHTEXT": {
      code: "CF-RICHTEXT",
      bucket: "Clean",
      message: "Uses HTML rich text markup inside a textbox.",
      article: "https://support.boldreports.com/kb/rich-text"
    },
    "CF-SHARED-DSET": {
      code: "CF-SHARED-DSET",
      bucket: "AutoFixed",
      message: "References a shared dataset — auto-rebound during staging/upload.",
      article: "https://support.boldreports.com/kb/shared-datasets"
    },
    "CF-SHARED-DS": {
      code: "CF-SHARED-DS",
      bucket: "AutoFixed",
      message: "References a shared data source — mapped automatically during upload.",
      article: "https://support.boldreports.com/kb/shared-datasources"
    },
    "CF-DOCMAP": {
      code: "CF-DOCMAP",
      bucket: "Clean",
      message: "Uses DocumentMapLabel navigation bookmarks.",
      article: "https://support.boldreports.com/kb/document-maps"
    }
  };

  let lastScanResults = [];

  function escapeScannerHtml(text) {
    return String(text ?? "")
      .replace(/&/g, "&amp;")
      .replace(/</g, "&lt;")
      .replace(/>/g, "&gt;")
      .replace(/"/g, "&quot;")
      .replace(/'/g, "&#39;");
  }

  function sanitizeScannerUrl(url) {
    if (!url || typeof url !== "string") return "";
    const trimmed = url.trim();
    return /^https?:\/\//i.test(trimmed) ? trimmed : "";
  }

  function formatScannerBytes(bytes) {
    const n = Number(bytes) || 0;
    if (n <= 0) return "";
    if (n < 1024) return `${n} B`;
    if (n < 1024 * 1024) return `${(n / 1024).toFixed(1)} KB`;
    return `${(n / (1024 * 1024)).toFixed(2)} MB`;
  }

  function collectUniqueText(xmlDoc, tagName) {
    const nodes = xmlDoc.getElementsByTagName(tagName);
    const out = [];
    const seen = new Set();
    for (let i = 0; i < nodes.length; i++) {
      const val = (nodes[i].textContent || "").trim();
      if (val && !seen.has(val)) {
        seen.add(val);
        out.push(val);
      }
    }
    return out;
  }

  function collectAttributeValues(xmlDoc, tagName, attr) {
    const nodes = xmlDoc.getElementsByTagName(tagName);
    const out = [];
    const seen = new Set();
    for (let i = 0; i < nodes.length; i++) {
      const val = (nodes[i].getAttribute(attr) || "").trim();
      if (val && !seen.has(val)) {
        seen.add(val);
        out.push(val);
      }
    }
    return out;
  }

  function severityForBucket(bucket) {
    if (bucket === "Blocked") return 4;
    if (bucket === "NeedsReview") return 3;
    if (bucket === "AutoFixed") return 2;
    return 1;
  }

  function parseRdlInBrowser(fileName, xmlText, fileSize = 0) {
    const parser = new DOMParser();
    const xmlDoc = parser.parseFromString(xmlText, "text/xml");
    const sizeBytes = fileSize || xmlText.length;

    const parserError = xmlDoc.getElementsByTagName("parsererror");
    if (parserError.length > 0) {
      return {
        name: fileName,
        sizeBytes,
        schema: "Unknown",
        bucket: "Blocked",
        findings: "Not valid XML. Could not parse report definition.",
        severity: 4,
        parameterCount: 0,
        dataSourceNames: [],
        sharedDataSetReferences: [],
        featureTags: [],
        warnings: [],
        actions: [],
        blockReasonCode: "INVALID_XML",
        deepChecked: false
      };
    }

    const root = xmlDoc.documentElement;
    const ns = root ? (root.namespaceURI || "") : "";
    let schema = "2016";
    if (ns.includes("2005/01")) schema = "2005";
    else if (ns.includes("2008/01")) schema = "2008";
    else if (ns.includes("2010/01")) schema = "2010";
    else if (!ns.includes("2016/01")) schema = ns ? "Custom" : "Unknown";

    const dataSourceNames = collectAttributeValues(xmlDoc, "DataSource", "Name");
    const sharedDataSetReferences = collectUniqueText(xmlDoc, "SharedDataSetReference");
    const parameterCount = xmlDoc.getElementsByTagName("ReportParameter").length;
    const featureTags = [];
    const warnings = [];
    const seenCodes = new Set();

    const addRule = (code) => {
      if (seenCodes.has(code)) return;
      seenCodes.add(code);
      if (CF_RULES[code]) warnings.push(CF_RULES[code]);
    };

    let bucket = "Clean";
    let findings = "All elements compatible with Bold Reports Server.";
    let severity = 1;
    let blockReasonCode = null;

    const raiseBucket = (nextBucket, nextFinding) => {
      const nextSev = severityForBucket(nextBucket);
      if (nextSev > severity) {
        severity = nextSev;
        bucket = nextBucket;
        findings = nextFinding;
      }
    };

    if (xmlDoc.getElementsByTagName("CodeModule").length > 0) {
      featureTags.push("Custom Assembly");
      addRule("CF-ASSEMBLY");
      blockReasonCode = "CF-ASSEMBLY";
      raiseBucket("Blocked", "References custom .NET assembly (CodeModule). Review or port before migration.");
    }

    const codeElems = xmlDoc.getElementsByTagName("Code");
    if (codeElems.length > 0) {
      const codeContent = codeElems[0].textContent || "";
      if (codeContent.includes("System.")) {
        featureTags.push("Embedded Code (.NET)");
        addRule("CF-CODE-NET");
        raiseBucket("NeedsReview", "Contains embedded code calling System.* framework types.");
      } else {
        featureTags.push("Embedded Code");
        addRule("CF-CODE-SIMPLE");
        raiseBucket("AutoFixed", "Contains embedded VB code, carried over cleanly.");
      }
    }

    if (xmlDoc.getElementsByTagName("Subreport").length > 0) {
      featureTags.push("Subreports");
      addRule("CF-SUBREPORT");
      raiseBucket("NeedsReview", "Contains subreports — verify target paths after migration.");
    }

    if (xmlDoc.getElementsByTagName("Map").length > 0) {
      featureTags.push("Map");
      addRule("CF-MAP");
      raiseBucket("NeedsReview", "Uses a Map control.");
    }

    if (xmlDoc.getElementsByTagName("GaugePanel").length > 0) {
      featureTags.push("Gauge");
      addRule("CF-GAUGE");
      raiseBucket("NeedsReview", "Uses a GaugePanel control.");
    }

    if (xmlDoc.getElementsByTagName("DataSourceReference").length > 0) {
      featureTags.push("Shared DS");
      addRule("CF-SHARED-DS");
      raiseBucket("AutoFixed", "References shared data source(s); rebound during upload.");
    }

    if (xmlDoc.getElementsByTagName("SharedDataSet").length > 0 || sharedDataSetReferences.length > 0) {
      featureTags.push("Shared Dataset");
      addRule("CF-SHARED-DSET");
      raiseBucket("AutoFixed", "References shared dataset(s); rebound during upload.");
    }

    const valueNodes = xmlDoc.getElementsByTagName("Value");
    let hasScopedAggregate = false;
    for (let i = 0; i < valueNodes.length; i++) {
      const txt = valueNodes[i].textContent || "";
      if (/(Lookup|LookupSet|RunningValue|Previous|Aggregate)\s*\(/i.test(txt)) {
        hasScopedAggregate = true;
        break;
      }
    }
    if (hasScopedAggregate) {
      featureTags.push("Scoped Aggregates");
      addRule("CF-LOOKUP");
      raiseBucket("AutoFixed", "Uses scoped aggregate expressions (Lookup / RunningValue / Previous).");
    }

    if (xmlDoc.getElementsByTagName("UserSort").length > 0) {
      featureTags.push("Interactive Sort");
      addRule("CF-INTERACTIVE-SORT");
    }

    const markupNodes = xmlDoc.getElementsByTagName("MarkupType");
    for (let i = 0; i < markupNodes.length; i++) {
      if ((markupNodes[i].textContent || "").trim().toUpperCase() === "HTML") {
        featureTags.push("Rich Text");
        addRule("CF-RICHTEXT");
        break;
      }
    }

    if (xmlDoc.getElementsByTagName("DocumentMapLabel").length > 0) {
      featureTags.push("Document Map");
      addRule("CF-DOCMAP");
    }

    if (xmlDoc.getElementsByTagName("Chart").length > 0) featureTags.push("Chart");
    if (xmlDoc.getElementsByTagName("Tablix").length > 0) featureTags.push("Tablix");

    if (schema === "2008" || schema === "2010" || schema === "2005") {
      featureTags.unshift(`RDL ${schema} Upgrade`);
      raiseBucket("AutoFixed", `Schema RDL ${schema} automatically upgraded to RDL 2016.`);
    }

    return {
      name: fileName,
      sizeBytes,
      schema,
      bucket,
      findings,
      severity,
      parameterCount,
      dataSourceNames,
      sharedDataSetReferences,
      featureTags,
      warnings,
      actions: [],
      blockReasonCode,
      deepChecked: false
    };
  }

  function mergeDeepAnalysis(localResult, serverResult) {
    if (!serverResult) return localResult;
    const serverBucket = serverResult.bucket || serverResult.Bucket || localResult.bucket;
    const serverSchema = serverResult.schemaVersion || serverResult.SchemaVersion || localResult.schema;
    const serverMsg = serverResult.message || serverResult.Message;
    const blockCode = serverResult.blockReasonCode || serverResult.BlockReasonCode || localResult.blockReasonCode;
    const serverActions = Array.isArray(serverResult.actions || serverResult.Actions)
      ? (serverResult.actions || serverResult.Actions)
      : [];

    const mergedTags = Array.from(new Set([
      ...(localResult.featureTags || []),
      ...(Array.isArray(serverResult.featureTags) ? serverResult.featureTags : [])
    ]));
    const mergedDs = Array.from(new Set([
      ...(localResult.dataSourceNames || []),
      ...(Array.isArray(serverResult.dataSourceNames) ? serverResult.dataSourceNames : [])
    ]));
    const mergedDsets = Array.from(new Set([
      ...(localResult.sharedDataSetReferences || []),
      ...(Array.isArray(serverResult.sharedDataSetReferences) ? serverResult.sharedDataSetReferences : [])
    ]));

    let warnings = [...(localResult.warnings || [])];
    if (Array.isArray(serverResult.warnings)) {
      for (const sw of serverResult.warnings) {
        const code = sw?.code || sw?.Code;
        if (!code || warnings.some(w => w.code === code)) continue;
        warnings.push({
          code,
          bucket: sw.bucket || sw.Bucket || "NeedsReview",
          message: sw.message || sw.Message || "",
          article: sanitizeScannerUrl(sw.article || sw.Article || "")
        });
      }
    }
    if (blockCode && CF_RULES[blockCode] && !warnings.some(w => w.code === blockCode)) {
      warnings.unshift(CF_RULES[blockCode]);
    }

    return {
      ...localResult,
      schema: serverSchema || localResult.schema,
      bucket: serverBucket,
      severity: severityForBucket(serverBucket),
      findings: serverMsg || localResult.findings,
      blockReasonCode: blockCode,
      actions: serverActions,
      featureTags: mergedTags,
      dataSourceNames: mergedDs,
      sharedDataSetReferences: mergedDsets,
      parameterCount: typeof serverResult.parameterCount === "number"
        ? serverResult.parameterCount
        : localResult.parameterCount,
      warnings,
      deepChecked: true
    };
  }

  async function runScannerPipeline(fileList, options = {}) {
    const deep = Boolean(options.deep) && typeof Api !== "undefined" && typeof Api.scanFile === "function";
    const results = [];
    for (let i = 0; i < fileList.length; i++) {
      const file = fileList[i];
      const text = await file.text();
      let parsed = parseRdlInBrowser(file.name, text, file.size);
      if (deep) {
        try {
          const formData = new FormData();
          formData.append("file", file);
          const serverRes = await Api.scanFile(formData);
          parsed = mergeDeepAnalysis(parsed, serverRes);
        } catch (err) {
          parsed.deepError = err?.message || "Server analysis unavailable; showing in-browser assessment.";
        }
      }
      results.push(parsed);
    }
    results.sort((a, b) => b.severity - a.severity);
    return results;
  }

  function renderMetadataHtml(r) {
    const ds = (r.dataSourceNames || []).length
      ? r.dataSourceNames.map(x => `<span class="tag">${escapeScannerHtml(x)}</span>`).join("")
      : `<span class="tag" style="opacity:0.7;">No DataSources</span>`;
    const params = `<span class="tag">${r.parameterCount || 0} param${(r.parameterCount || 0) === 1 ? "" : "s"}</span>`;
    const dsets = (r.sharedDataSetReferences || []).length
      ? `<span class="tag">${r.sharedDataSetReferences.length} shared dataset${r.sharedDataSetReferences.length === 1 ? "" : "s"}</span>`
      : "";
    const feats = (r.featureTags || []).slice(0, 4).map(f => `<span class="tag">${escapeScannerHtml(f)}</span>`).join("");
    return `<div style="display:flex; flex-wrap:wrap; gap:4px;">${params}${dsets}${ds}${feats}</div>`;
  }

  function renderFindingsCellHtml(r) {
    const ruleBadges = (r.warnings || []).map(w => {
      const safeArticle = sanitizeScannerUrl(w.article);
      return safeArticle
        ? `<a href="${escapeScannerHtml(safeArticle)}" target="_blank" rel="noopener noreferrer" class="tag" style="text-decoration:none; color:var(--br-cobalt-text); background:var(--br-cobalt-soft); border-color:var(--br-cobalt-border);" title="${escapeScannerHtml(w.message)}">${escapeScannerHtml(w.code)} ↗</a>`
        : `<span class="tag" style="color:var(--br-cobalt-text); background:var(--br-cobalt-soft); border-color:var(--br-cobalt-border);" title="${escapeScannerHtml(w.message)}">${escapeScannerHtml(w.code)}</span>`;
    }).join("");

    const actions = (r.actions || []).length
      ? `<div style="margin-top:6px; display:flex; flex-direction:column; gap:3px;">${r.actions.slice(0, 4).map(a => {
          const code = a.actionCode || a.ActionCode || "TRANSFORM";
          const before = a.before || a.Before || "";
          const after = a.after || a.After || "";
          return `<div style="font-size:11.5px; color:var(--br-text-secondary);"><code>${escapeScannerHtml(code)}</code>${before || after ? `: <span class="mono">${escapeScannerHtml(before)}</span> → <span class="mono">${escapeScannerHtml(after)}</span>` : ""}</div>`;
        }).join("")}</div>`
      : "";

    const deepBadge = r.deepChecked
      ? `<span class="tag" style="background:var(--br-success-bg); color:var(--br-success-text); border-color:var(--br-success-border);">Server Verified</span>`
      : (r.deepError ? `<div style="font-size:11.5px; color:var(--br-warning-text); margin-top:4px;">${escapeScannerHtml(r.deepError)}</div>` : "");

    return `
      <div style="font-size:13px; color:var(--br-text); font-weight:500;">${escapeScannerHtml(r.findings)}</div>
      ${(ruleBadges || deepBadge) ? `<div style="display:flex; flex-wrap:wrap; gap:4px; margin-top:6px;">${deepBadge}${ruleBadges}</div>` : ""}
      ${actions}
    `;
  }

  function renderScannerTableRows(results, includeMetadata = true) {
    return results.map(r => {
      let badgeClass = "badge-success";
      if (r.bucket === "Blocked") badgeClass = "badge-danger";
      else if (r.bucket === "NeedsReview") badgeClass = "badge-warning";
      else if (r.bucket === "AutoFixed") badgeClass = "badge-info";

      const sizeText = formatScannerBytes(r.sizeBytes);
      return `
        <tr>
          <td>
            <div style="font-weight:600; color:var(--br-text);">${escapeScannerHtml(r.name)}</div>
            ${sizeText ? `<div style="font-size:11.5px; color:var(--br-text-muted);">${escapeScannerHtml(sizeText)}</div>` : ""}
          </td>
          <td><span class="status-badge badge-neutral">RDL ${escapeScannerHtml(r.schema)}</span></td>
          <td><span class="status-badge ${badgeClass}">${escapeScannerHtml(r.bucket)}</span></td>
          ${includeMetadata ? `<td>${renderMetadataHtml(r)}</td>` : ""}
          <td>${renderFindingsCellHtml(r)}</td>
        </tr>
      `;
    }).join("");
  }

  function getSampleRdlXml() {
    return `<?xml version="1.0" encoding="utf-8"?>
<Report xmlns="http://schemas.microsoft.com/sqlserver/reporting/2010/01/reportdefinition">
  <DataSources>
    <DataSource Name="FinanceDW">
      <DataSourceReference>/Shared Data Sources/FinanceDW</DataSourceReference>
    </DataSource>
  </DataSources>
  <DataSets>
    <DataSet Name="dsMonthlySummary">
      <SharedDataSet>
        <SharedDataSetReference>/Shared Datasets/MonthlyRevenue</SharedDataSetReference>
      </SharedDataSet>
    </DataSet>
  </DataSets>
  <ReportParameters>
    <ReportParameter Name="FiscalYear"><DataType>Integer</DataType></ReportParameter>
    <ReportParameter Name="Region"><DataType>String</DataType></ReportParameter>
  </ReportParameters>
  <Body>
    <ReportItems>
      <Textbox Name="Title">
        <Value>Monthly Financial Summary</Value>
      </Textbox>
      <Textbox Name="LookupCell">
        <Value>=Lookup(Fields!DeptId.Value, Fields!Id.Value, Fields!Name.Value, "dsMonthlySummary")</Value>
      </Textbox>
    </ReportItems>
  </Body>
</Report>`;
  }

  function displayStandaloneResults(results) {
    lastScanResults = results;

    const cleanCount = results.filter(r => r.bucket === "Clean").length;
    const autoFixedCount = results.filter(r => r.bucket === "AutoFixed").length;
    const reviewCount = results.filter(r => r.bucket === "NeedsReview").length;
    const blockedCount = results.filter(r => r.bucket === "Blocked").length;

    const setElText = (id, val) => {
      const el = document.getElementById(id);
      if (el) el.textContent = String(val);
    };

    setElText("scan-clean", cleanCount);
    setElText("scan-autofixed", autoFixedCount);
    setElText("scan-review", reviewCount);
    setElText("scan-blocked", blockedCount);
    setElText("scan-count-pill", `${results.length} file${results.length === 1 ? "" : "s"}`);

    const tbody = document.getElementById("scan-findings-body");
    if (tbody) {
      tbody.innerHTML = renderScannerTableRows(results, true);
    }

    const section = document.getElementById("results-section");
    if (section) {
      section.style.display = "block";
      section.scrollIntoView({ behavior: "smooth" });
    }
  }

  function syncStandaloneThemeUi() {
    if (typeof window.toggleTheme === "function") return;
    const btn = document.getElementById("btn-theme-toggle");
    if (!btn) return;
    const isDark = document.documentElement.getAttribute("data-theme") === "dark" ||
      (!document.documentElement.getAttribute("data-theme") && window.matchMedia && window.matchMedia("(prefers-color-scheme: dark)").matches);
    btn.setAttribute("aria-pressed", isDark ? "true" : "false");
    const glyph = document.getElementById("theme-toggle-glyph");
    const label = document.getElementById("theme-toggle-label");
    if (glyph) glyph.textContent = isDark ? "☀" : "◐";
    if (label) label.textContent = isDark ? "Light theme" : "Dark theme";
  }

  function bindStandalonePage() {
    const dropZone = document.getElementById("drop-zone");
    const fileInput = document.getElementById("file-input");
    if (!dropZone || !fileInput) return; // Running inside main Studio SPA rather than standalone scanner.html

    syncStandaloneThemeUi();
    document.getElementById("btn-theme-toggle")?.addEventListener("click", () => {
      if (typeof window.toggleTheme === "function") return;
      const curDark = document.documentElement.getAttribute("data-theme") === "dark" ||
        (!document.documentElement.getAttribute("data-theme") && window.matchMedia && window.matchMedia("(prefers-color-scheme: dark)").matches);
      const next = curDark ? "light" : "dark";
      document.documentElement.setAttribute("data-theme", next);
      try { localStorage.setItem("bm-theme", next); } catch (e) { }
      syncStandaloneThemeUi();
    });

    const deepToggle = document.getElementById("scanner-deep-toggle");
    const updatePrivacyText = () => {
      const deep = Boolean(deepToggle?.checked);
      const txt = document.getElementById("scanner-privacy-text");
      const pill = document.getElementById("scanner-mode-pill");
      if (txt) {
        txt.textContent = deep
          ? "Deep Server Analysis enabled: files are sent to local /api/scanner/analyse for RDL transform rule verification."
          : "In-browser mode active: files are parsed locally in your browser with zero server transmission.";
      }
      if (pill) pill.textContent = deep ? "Deep Server Transform Check" : "Client-Side XML";
    };
    deepToggle?.addEventListener("change", updatePrivacyText);
    updatePrivacyText();

    const handleFiles = async (fileList) => {
      if (!fileList || fileList.length === 0) return;
      const results = await runScannerPipeline(fileList, { deep: Boolean(deepToggle?.checked) });
      displayStandaloneResults(results);
    };

    dropZone.addEventListener("dragover", (e) => {
      e.preventDefault();
      dropZone.classList.add("dragover");
    });

    dropZone.addEventListener("dragleave", () => {
      dropZone.classList.remove("dragover");
    });

    dropZone.addEventListener("drop", (e) => {
      e.preventDefault();
      dropZone.classList.remove("dragover");
      if (e.dataTransfer?.files?.length) handleFiles(e.dataTransfer.files);
    });

    fileInput.addEventListener("change", (e) => {
      if (e.target.files?.length) handleFiles(e.target.files);
      e.target.value = "";
    });

    document.getElementById("btn-scanner-pick")?.addEventListener("click", () => fileInput.click());
    document.getElementById("btn-scanner-sample")?.addEventListener("click", runSampleReport);
    document.getElementById("btn-scanner-clear")?.addEventListener("click", () => {
      lastScanResults = [];
      const section = document.getElementById("results-section");
      if (section) section.style.display = "none";
      const tbody = document.getElementById("scan-findings-body");
      if (tbody) tbody.innerHTML = "";
    });
    document.getElementById("btn-scanner-export-json")?.addEventListener("click", () => {
      if (!lastScanResults.length) return;
      const blob = new Blob([JSON.stringify(lastScanResults, null, 2)], { type: "application/json" });
      const url = URL.createObjectURL(blob);
      const a = document.createElement("a");
      a.href = url;
      a.download = "rdl-compatibility-scan.json";
      document.body.appendChild(a);
      a.click();
      a.remove();
      URL.revokeObjectURL(url);
    });
  }

  function runSampleReport() {
    const parsed = parseRdlInBrowser("Monthly_Financial_Summary.rdl", getSampleRdlXml(), 4820);
    displayStandaloneResults([parsed]);
  }

  document.addEventListener("DOMContentLoaded", bindStandalonePage);

  window.parseRdlInBrowser = parseRdlInBrowser;
  window.runSampleReport = runSampleReport;
  window.BoldScanner = {
    parseRdlInBrowser,
    runScannerPipeline,
    renderScannerTableRows,
    getSampleRdlXml,
    CF_RULES
  };
})();
