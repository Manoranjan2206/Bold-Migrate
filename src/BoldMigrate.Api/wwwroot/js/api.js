// Bold Reports Migrate API client

const Api = {
  baseUrl: "/api/migration",

  getCsrfToken() {
    const match = document.cookie.match(/(?:^|;\s*)bm_csrf=([^;]+)/);
    return match ? decodeURIComponent(match[1]) : "";
  },

  csrfHeaders(extra = {}) {
    const csrf = this.getCsrfToken();
    return csrf ? { ...extra, "X-BoldMigrate-Csrf": csrf } : { ...extra };
  },

  async request(url, options = {}) {
    const method = (options.method || "GET").toUpperCase();
    const isMutating = method !== "GET" && method !== "HEAD" && method !== "OPTIONS";
    const headers = isMutating ? this.csrfHeaders(options.headers || {}) : (options.headers || {});
    return await fetch(url, { ...options, method, headers });
  },

  async getActiveRun() {
    try {
      const res = await this.request(`${this.baseUrl}/active-run`);
      if (res.ok) return await res.json();
      return null;
    } catch {
      return null;
    }
  },

  async createOrGetRun(name, sourceUrl, forceNew = false, sourceKind = null) {
    const body = { name, sourceUrl, forceNew };
    if (sourceKind !== null && sourceKind !== undefined) body.sourceKind = sourceKind;
    const res = await this.request(`${this.baseUrl}/runs`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(body)
    });
    const data = await res.json().catch(() => null);
    if (!res.ok) throw new Error(data?.message || `Failed to create run (HTTP ${res.status})`);
    return data;
  },

  async setCredentialMode(runId, credentialMode) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/credential-mode`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ credentialMode })
    });
    return await res.json();
  },

  async testConnection(runId, sourceUrl, username, password, authMode = "Integrated", credentialMode = null) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/connect`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ sourceUrl, username, password, authMode, credentialMode })
    });
    const data = await res.json().catch(() => null);
    if (!res.ok) return data || { success: false, message: `SSRS connection failed (HTTP ${res.status}).` };
    return data;
  },

  async testDestinationConnection(runId, destinationUrl, email, password, bearerToken) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/connect-destination`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ destinationUrl, email, password, bearerToken })
    });
    const data = await res.json().catch(() => null);
    if (!res.ok) return data || { success: false, message: `Destination connection failed (HTTP ${res.status}).` };
    return data;
  },

  async fetchEstate(runId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/fetch`, { method: "POST" });
    return await res.json();
  },

  async checkEstate(runId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/check`, { method: "POST" });
    return await res.json();
  },

  async startUpload(runId, action, conflictPolicy) {
    const params = [];
    if (action) params.push(`action=${encodeURIComponent(action)}`);
    if (conflictPolicy) params.push(`conflictPolicy=${encodeURIComponent(conflictPolicy)}`);
    const qs = params.length > 0 ? `?${params.join("&")}` : "";
    const res = await this.request(`${this.baseUrl}/runs/${runId}/upload${qs}`, { method: "POST" });
    return await res.json();
  },

  async startValidation(runId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/validate`, { method: "POST" });
    return await res.json();
  },

  async validateRender(runId, concurrency = 5, reportIds = null) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/validate-render?concurrency=${concurrency}`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ reportIds: reportIds && reportIds.length > 0 ? reportIds : null })
    });
    return await res.json();
  },

  async skipValidation(runId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/skip-validation`, { method: "POST" });
    return await res.json();
  },

  async clearValidationResults(runId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/validation-results`, { method: "DELETE" });
    return await res.json();
  },

  async getValidationSummary(runId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/validation-summary`);
    if (!res.ok) throw new Error(`Failed to load validation summary (HTTP ${res.status})`);
    return await res.json();
  },

  async getRenderLogs(runId, reportPath) {
    const q = reportPath ? `?reportPath=${encodeURIComponent(reportPath)}` : "";
    const res = await this.request(`/api/preview/runs/${runId}/viewer/render-logs${q}`);
    if (!res.ok) return [];
    return await res.json();
  },

  async retryFailed(runId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/retry`, { method: "POST" });
    return await res.json();
  },

  async abandonRun(runId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/abandon`, { method: "POST" });
    return await res.json();
  },

  async getEstate(runId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/estate`);
    return await res.json();
  },

  async getDataSources(runId) {
    try {
      const res = await this.request(`${this.baseUrl}/runs/${runId}/datasources`);
      if (res.ok) return await res.json();
      return [];
    } catch {
      return [];
    }
  },

  async getReports(runId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/reports`);
    return await res.json();
  },

  async selectReports(runId, selectedReportIds) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/select-reports`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ selectedReportIds })
    });
    return await res.json();
  },

  // Returns the measured source-vs-destination comparison for one report, or
  // { validated: false } when validation has not produced a result yet.
  async getReportValidation(runId, reportId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/reports/${reportId}/validation`);
    if (!res.ok) return { validated: false, message: `Request failed (HTTP ${res.status})` };
    return await res.json();
  },

  async getSettings() {
    const res = await this.request("/api/settings");
    if (!res.ok) throw new Error(`Failed to load settings (HTTP ${res.status})`);
    return await res.json();
  },

  // What this deployment can actually do. The desktop base install ships without the Crystal
  // worker, so the hub hides that card rather than letting it dead-end at preflight. A null
  // result means "could not ask" — callers must then leave every card as authored rather than
  // hiding workflows the server never said were missing.
  async getCapabilities() {
    try {
      const res = await this.request("/api/capabilities");
      if (res.ok) return await res.json();
      return null;
    } catch {
      return null;
    }
  },

  // --- AI visual review -------------------------------------------------
  // Keys travel one way only: these calls send them, nothing returns them.

  async getAiProviders() {
    const res = await this.request(`${this.baseUrl}/ai/providers`);
    if (!res.ok) throw new Error(`Failed to load AI providers (HTTP ${res.status})`);
    return await res.json();
  },

  // Re-scans this machine for a key a local Claude install already has. A POST because it may
  // run the operator's own apiKeyHelper command; the key is used server-side, never returned.
  async detectLocalClaudeKey() {
    const res = await this.request(`${this.baseUrl}/ai/detect-local-key`, { method: "POST" });
    const data = await res.json().catch(() => null);
    if (!res.ok) throw new Error(data?.message || `The local key scan could not run (HTTP ${res.status})`);
    return data;
  },

  async saveAiCredentials(payload) {
    const res = await this.request(`${this.baseUrl}/ai/credentials`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(payload)
    });
    const data = await res.json().catch(() => null);
    if (!res.ok) throw new Error(data?.message || `Failed to save the key (HTTP ${res.status})`);
    return data;
  },

  async testAiKey(payload) {
    const res = await this.request(`${this.baseUrl}/ai/test-key`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(payload)
    });
    const data = await res.json().catch(() => null);
    if (!res.ok) throw new Error(data?.message || `The key test could not run (HTTP ${res.status})`);
    return data;
  },

  async getAiVisualVerdict(runId, reportId, pairId = null) {
    const qs = pairId ? `?pairId=${encodeURIComponent(pairId)}` : "";
    const res = await this.request(`${this.baseUrl}/runs/${runId}/reports/${reportId}/ai-visual-verdict${qs}`);
    const data = await res.json().catch(() => null);
    // A 404 carries its own reason, which is more useful than a status code.
    if (!res.ok && !data) throw new Error(`Could not load the AI verdict (HTTP ${res.status})`);
    return data;
  },

  async runAiVisualVerdict(runId, reportId, refresh = false, pairId = null) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/reports/${reportId}/ai-visual-verdict`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ refresh, pairId: pairId || null })
    });
    const data = await res.json().catch(() => null);
    if (!res.ok && !data) throw new Error(`The review could not run (HTTP ${res.status})`);
    return data;
  },

  // AI Auto-Fix, RDL Restructuring & 3-Attempt Support Escalation (on demand, all source kinds)
  async getAiFixStatus(runId, reportId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/reports/${reportId}/ai-fix`);
    const data = await res.json().catch(() => null);
    if (!res.ok) throw new Error(data?.message || `Failed to load AI Fix status (HTTP ${res.status})`);
    return data;
  },

  async runAiFix(runId, reportId, payload = {}) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/reports/${reportId}/ai-fix`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(payload || {})
    });
    const data = await res.json().catch(() => null);
    if (!res.ok) throw new Error(data?.message || data?.reason || `AI fix could not run (HTTP ${res.status})`);
    return data;
  },

  async getAiCandidateRdl(runId, reportId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/reports/${reportId}/ai-fix/candidate-rdl`);
    const data = await res.json().catch(() => null);
    if (!res.ok) throw new Error(data?.message || `Failed to load candidate RDL (HTTP ${res.status})`);
    return data;
  },

  async acceptAiFix(runId, reportId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/reports/${reportId}/ai-fix/accept`, { method: "POST" });
    const data = await res.json().catch(() => null);
    if (!res.ok) throw new Error(data?.message || `Failed to accept AI fix (HTTP ${res.status})`);
    return data;
  },

  async revertAiFix(runId, reportId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/reports/${reportId}/ai-fix/revert`, { method: "POST" });
    const data = await res.json().catch(() => null);
    if (!res.ok) throw new Error(data?.message || `Failed to revert AI fix (HTTP ${res.status})`);
    return data;
  },

  async getAiAutoFixStatus(runId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/ai-auto-fix`);
    const data = await res.json().catch(() => null);
    if (!res.ok) throw new Error(data?.message || `Failed to load AI Auto-Fix status (HTTP ${res.status})`);
    return data;
  },

  async runAiAutoFix(runId, payload = {}) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/ai-auto-fix`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(payload || {})
    });
    const data = await res.json().catch(() => null);
    if (!res.ok) throw new Error(data?.message || `Could not start AI Auto-Fix (HTTP ${res.status})`);
    return data;
  },

  async runAiLayoutAudit(runId, reportId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/reports/${reportId}/ai-layout-audit`, { method: "POST" });
    const data = await res.json().catch(() => null);
    if (!res.ok) throw new Error(data?.message || data?.reason || `Zero-PII layout audit failed (HTTP ${res.status})`);
    return data;
  },

  async escalateAiFailure(runId, reportId, payload = {}) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/reports/${reportId}/ai-escalate`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(payload || { method: "download" })
    });
    const ct = res.headers.get("content-type") || "";
    if (!res.ok) {
      const errData = await res.json().catch(() => null);
      throw new Error(errData?.message || `Escalation failed (HTTP ${res.status})`);
    }
    if (ct.includes("application/zip") || ct.includes("application/octet-stream")) {
      const blob = await res.blob();
      const disp = res.headers.get("content-disposition") || "";
      const match = /filename\*?=(?:UTF-8'')?["']?([^"';]+)["']?/i.exec(disp);
      const fileName = match ? decodeURIComponent(match[1]) : `migrate-ai-escalation-${reportId}.zip`;
      const url = URL.createObjectURL(blob);
      const a = document.createElement("a");
      a.href = url;
      a.download = fileName;
      document.body.appendChild(a);
      a.click();
      a.remove();
      setTimeout(() => URL.revokeObjectURL(url), 1500);
      return { success: true, method: "download", fileName, attachmentBytes: blob.size };
    }
    return await res.json();
  },

  // Crystal AI recovery for failed or missed Crystal conversions (uses active provider in Settings -> AI).
  async getCrystalAiRecoverStatus(runId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/crystal/ai-recover`);
    const data = await res.json().catch(() => null);
    if (!res.ok) throw new Error(data?.message || `Could not load Crystal AI recovery status (HTTP ${res.status})`);
    return data;
  },

  async recoverCrystalWithAi(runId, reportIds = null) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/crystal/ai-recover`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ reportIds })
    });
    const data = await res.json().catch(() => null);
    if (!res.ok) throw new Error(data?.message || `Could not start Crystal AI recovery (HTTP ${res.status})`);
    return data;
  },

  async getRules() {
    const res = await this.request("/api/settings/rules");
    if (!res.ok) throw new Error(`Failed to load compatibility rules (HTTP ${res.status})`);
    return await res.json();
  },

  async updateSettings(settings) {
    const res = await this.request("/api/settings", {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(settings)
    });
    if (!res.ok) {
      const data = await res.json().catch(() => null);
      throw new Error(data?.message || `Failed to save settings (HTTP ${res.status})`);
    }
    return await res.json();
  },

  async scanFile(formData) {
    const res = await this.request("/api/scanner/analyse", { method: "POST", body: formData });
    const data = await res.json().catch(() => null);
    if (!res.ok) throw new Error(data?.message || `Scan failed (HTTP ${res.status})`);
    return data;
  },

  async getReportRdl(runId, reportId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/reports/${reportId}/rdl`);
    return await res.json();
  },

  async getReviewQueue(runId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/review-queue`);
    return await res.json();
  },

  async approveReport(runId, reportId, comment) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/reports/${reportId}/approve`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ comment })
    });
    return await res.json();
  },

  async flagReport(runId, reportId, comment) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/reports/${reportId}/flag`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ comment })
    });
    return await res.json();
  },

  async bulkApprove(runId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/reports/bulk-approve?minAccuracy=99.0`, { method: "POST" });
    return await res.json();
  },

  async deltaSync(runId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/delta-sync`, { method: "POST" });
    return await res.json();
  },

  async getCutoverGates(runId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/cutover`);
    return await res.json();
  },

  async confirmCutover(runId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/cutover`, { method: "POST" });
    return await res.json();
  },

  async getLiveLog(runId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/log`);
    return await res.json();
  },

  // Step 2: staged reports with their resolved data sources / datasets, for local preview and edit.
  async getPreviewReports(runId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/preview/reports`);
    if (!res.ok) throw new Error(`Failed to load staged reports (HTTP ${res.status})`);
    return await res.json();
  },

  async setDataSourceCredentials(runId, dataSourceId, userName, password, credentialRetrieval, connectString, trustServerCertificate = null) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/datasources/${dataSourceId}/credentials`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ userName, password, credentialRetrieval, connectString, trustServerCertificate })
    });
    if (!res.ok) throw new Error(`Failed to save credentials (HTTP ${res.status})`);
    return await res.json();
  },

  async validateAndSaveDataSourceCredentials(runId, dataSourceId, userName, password, credentialRetrieval, connectString, trustServerCertificate = null) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/datasources/${dataSourceId}/validate-and-save`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ userName, password, credentialRetrieval, connectString, trustServerCertificate })
    });
    const data = await res.json().catch(() => null);
    if (!res.ok) {
      return {
        success: false,
        certUntrusted: !!(data && data.certUntrusted),
        message: data?.message || `Validation failed (HTTP ${res.status})`,
        detail: data?.detail || ""
      };
    }
    return data;
  },

  async getDesignerConfig(runId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/designer-config`);
    return await res.json();
  },

  async pollState(runId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/poll`);
    return await res.json();
  },

  async discoverLocalFolder(runId, request) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/local-folder/discover`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(request)
    });
    const data = await res.json().catch(() => null);
    if (!res.ok) {
      throw new Error(data?.message || `Folder scan failed (HTTP ${res.status})`);
    }
    return data;
  },

  async uploadLocalFolderFiles(runId, formData) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/local-folder/upload`, {
      method: "POST",
      body: formData
    });
    const data = await res.json().catch(() => null);
    if (!res.ok) {
      throw new Error(data?.message || `Local folder upload failed (HTTP ${res.status})`);
    }
    return data;
  },

  async browseLocalFolders(path = "") {
    const query = path ? `?path=${encodeURIComponent(path)}` : "";
    const res = await this.request(`${this.baseUrl}/local-folder/browse${query}`);
    const data = await res.json().catch(() => null);
    if (!res.ok) {
      throw new Error(data?.message || `Could not browse folders (HTTP ${res.status})`);
    }
    return data;
  },

  async runLocalFolderMigration(request) {
    const res = await this.request(`${this.baseUrl}/local-folder`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(request)
    });
    return await res.json();
  },

  async getLocalFolderLogs() {
    try {
      const res = await this.request(`${this.baseUrl}/local-folder/logs`);
      if (res.ok) return await res.json();
      return [];
    } catch {
      return [];
    }
  },

  async getSections(runId) {
    try {
      const res = await this.request(`${this.baseUrl}/runs/${runId}/destination/sections`);
      if (res.ok) return await res.json();
      return [];
    } catch {
      return [];
    }
  },

  async deleteDestinationReports(runId, options = {}) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/destination/delete-reports`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({
        reportIds: options.reportIds || null,
        sections: options.sections || null,
        deleteAll: !!options.deleteAll,
        deleteCategories: !!options.deleteCategories
      })
    });
    return await res.json();
  },

  async getSampleDataOptions(runId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/sample-data-options`);
    if (!res.ok) return { rowsPerDataset: 5, randomSeed: 0 };
    return await res.json();
  },

  async setSampleDataOptions(runId, rowsPerDataset, randomSeed) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/sample-data-options`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ rowsPerDataset, randomSeed })
    });
    if (!res.ok) throw new Error(`Could not save the sample data options (HTTP ${res.status})`);
    return await res.json();
  },

  /// Report-level connections, the ones written inside an RDL rather than into a shared .rsds.
  async getEmbeddedDataSources(runId) {
    try {
      const res = await this.request(`${this.baseUrl}/runs/${runId}/embedded-datasources`);
      if (res.ok) return await res.json();
      return { total: 0, items: [] };
    } catch {
      return { total: 0, items: [] };
    }
  },

  async setEmbeddedDataSourceCredentials(runId, reportId, dataSourceName, userName, password, credentialRetrieval) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/reports/${reportId}/embedded-datasources/credentials`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ dataSourceName, userName, password, credentialRetrieval })
    });
    if (!res.ok) {
      let message = `Failed to save credentials (HTTP ${res.status})`;
      try {
        const body = await res.json();
        if (body && body.message) message = body.message;
      } catch { }
      throw new Error(message);
    }
    return await res.json();
  },

  async remapEmbeddedDataSources(runId, request) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/embedded-datasources/remap`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(request)
    });
    if (!res.ok) throw new Error(`Remap failed (HTTP ${res.status})`);
    return await res.json();
  },

  async bulkRemapDataSources(runId, request) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/datasources/bulk-remap`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(request)
    });
    return await res.json();
  },

  async dryRunUpload(runId, conflictPolicy) {
    const q = conflictPolicy ? `?conflictPolicy=${encodeURIComponent(conflictPolicy)}` : "";
    const res = await this.request(`${this.baseUrl}/runs/${runId}/upload/dry-run${q}`, { method: "POST" });
    return await res.json();
  },

  async verifyDependencies(runId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/dependencies/verify`);
    return await res.json();
  },

  async rebindReference(runId, reportId, request) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/reports/${reportId}/rebind-reference`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(request)
    });
    return await res.json();
  },

  // Per-report upload outcome, including why each report did not reach the destination.
  async getUploadOutcome(runId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/upload/outcome`);
    if (!res.ok) throw new Error(`Upload outcome unavailable (HTTP ${res.status}).`);
    return await res.json();
  },

  // Server-built configuration for the embedded Bold Reports Viewer / Designer against the
  // destination server. POST so the CSRF + same-origin check runs before a token is released.
  async getEmbedConfig(runId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/embed-config`, { method: "POST" });
    const text = await res.text();
    let payload = null;
    try { payload = text ? JSON.parse(text) : null; } catch { /* handled below */ }
    if (!res.ok) {
      throw new Error(payload?.message || `Bold Reports configuration unavailable (HTTP ${res.status}).`);
    }
    return payload;
  },

  // Compares the records behind the SSRS render and the staged render. Unlike most helpers here
  // this one reads the body on a non-OK response too, because the server explains WHY a data
  // comparison is unavailable (no source server, CSV export refused, credentials missing) and
  // that reason is exactly what the operator needs to see.
  async getReportDataDiff(runId, reportId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/reports/${reportId}/data-diff`);
    const text = await res.text();
    let payload;
    try {
      payload = text ? JSON.parse(text) : null;
    } catch {
      throw new Error(`Server returned a non-JSON response (HTTP ${res.status}).`);
    }
    if (!res.ok && !payload) {
      throw new Error(`Data comparison failed (HTTP ${res.status}).`);
    }
    return payload;
  },

  // ---------------------------------------------------------------------------
  // Crystal Reports (.rpt) Preflight, Credentials, Discovery, Conversion & Fidelity
  // ---------------------------------------------------------------------------

  async getCrystalPreflight(folderPath = null) {
    const res = await this.request("/api/sources/preflight", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({
        sourceKind: "CrystalFolder",
        folderPath: folderPath ? String(folderPath).trim() : null
      })
    });
    const data = await res.json().catch(() => null);
    if (!res.ok) throw new Error(data?.message || `Crystal preflight check failed (HTTP ${res.status}).`);
    return data;
  },

  async getCrystalCredentialsStatus(runId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/crystal/credentials/status`);
    const data = await res.json().catch(() => null);
    if (!res.ok) throw new Error(data?.message || `Failed to check Crystal credential status (HTTP ${res.status}).`);
    return data;
  },

  async saveCrystalCredentials(runId, payload = {}) {
    const body = {
      licenseKey: payload.licenseKey ?? null,
      isOfflineKey: !!payload.isOfflineKey,
      databaseLogonsJson: payload.databaseLogonsJson ?? null,
      anthropicApiKey: payload.anthropicApiKey ?? null,
      clearAnthropicKey: !!payload.clearAnthropicKey,
      clearDatabaseLogons: !!payload.clearDatabaseLogons
    };
    const res = await this.request(`${this.baseUrl}/runs/${runId}/crystal/credentials`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(body)
    });
    const data = await res.json().catch(() => null);
    if (!res.ok) throw new Error(data?.message || `Failed to save Crystal credentials (HTTP ${res.status}).`);
    return data;
  },

  _normalizeDataFolders(dataFolders) {
    if (Array.isArray(dataFolders)) {
      const cleaned = dataFolders.map(s => String(s || "").trim()).filter(Boolean);
      return cleaned.length > 0 ? cleaned : null;
    }
    if (typeof dataFolders === "string") {
      const cleaned = dataFolders.split(/[;\r\n,]+/).map(s => s.trim()).filter(Boolean);
      return cleaned.length > 0 ? cleaned : null;
    }
    return null;
  },

  async discoverCrystalFolder(runId, folderPath, recursive = true, dataFolders = null) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/crystal/discover-folder`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({
        folderPath: String(folderPath || "").trim(),
        recursive: recursive !== false,
        dataFolders: this._normalizeDataFolders(dataFolders)
      })
    });
    const data = await res.json().catch(() => null);
    if (!res.ok) throw new Error(data?.message || `Failed to discover Crystal folder (HTTP ${res.status}).`);
    return data;
  },

  async uploadCrystalFiles(runId, formData) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/crystal/upload`, {
      method: "POST",
      body: formData
    });
    const data = await res.json().catch(() => null);
    if (!res.ok) {
      const reason = data?.message || data?.rejectedFiles?.[0]?.reason;
      throw new Error(reason || `Failed to upload .rpt files (HTTP ${res.status}).`);
    }
    return data;
  },

  async convertCrystalReports(runId, options = {}) {
    const body = {
      reportIds: Array.isArray(options.reportIds) && options.reportIds.length > 0 ? options.reportIds : null,
      designerMode: options.designerMode || "auto",
      keepEvidence: options.keepEvidence !== undefined ? !!options.keepEvidence : true,
      aiEnabled: !!options.aiEnabled,
      dataFolders: this._normalizeDataFolders(options.dataFolders),
      markerStyle: options.markerStyle ?? null,
      repairExpressions: options.repairExpressions ?? null,
      // Omitted leaves Conversion.Evidence alone; a proving pass sends "full".
      evidence: options.evidence ?? null
    };
    const res = await this.request(`${this.baseUrl}/runs/${runId}/crystal/convert`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(body)
    });
    const data = await res.json().catch(() => null);
    if (!res.ok) throw new Error(data?.message || `Failed to start Crystal conversion (HTTP ${res.status}).`);
    return data;
  },

  // ---------------------------------------------------------------------------
  // Word (.docx) & PowerPoint (.pptx) Upload and Conversion
  // ---------------------------------------------------------------------------

  async uploadOfficeDocuments(runId, sourceKind, formData) {
    const res = await this.request(
      `${this.baseUrl}/runs/${runId}/office/upload?sourceKind=${encodeURIComponent(sourceKind)}`,
      { method: "POST", body: formData }
    );
    const data = await res.json().catch(() => null);
    if (!res.ok) {
      const reason = data?.message || data?.rejectedFiles?.[0]?.reason;
      throw new Error(reason || `Failed to upload documents (HTTP ${res.status}).`);
    }
    return data;
  },

  async convertOfficeDocuments(runId, options = {}) {
    const body = {
      reportIds: Array.isArray(options.reportIds) && options.reportIds.length > 0 ? options.reportIds : null
    };
    const res = await this.request(`${this.baseUrl}/runs/${runId}/office/convert`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(body)
    });
    const data = await res.json().catch(() => null);
    if (!res.ok) throw new Error(data?.message || `Failed to start document conversion (HTTP ${res.status}).`);
    return data;
  },

  // The default selection for a proving pass: every report whose first pass left a question open,
  // plus a control sample of the clean ones.
  async getCrystalProofSelection(runId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/crystal/proof-selection`);
    const data = await res.json().catch(() => null);
    if (!res.ok) throw new Error(data?.message || `Failed to load the proving selection (HTTP ${res.status}).`);
    return data;
  },

  // Re-converts the named reports with the full evidence set, whatever the configured default is.
  async proveCrystalReports(runId, reportIds, options = {}) {
    return await this.convertCrystalReports(runId, { ...options, reportIds, evidence: "full" });
  },

  async getRunFidelity(runId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/fidelity`);
    const data = await res.json().catch(() => null);
    if (!res.ok) throw new Error(data?.message || `Failed to load run fidelity summary (HTTP ${res.status}).`);
    return data;
  },

  async getReportFidelity(runId, reportId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/reports/${reportId}/fidelity`);
    const data = await res.json().catch(() => null);
    if (!res.ok) throw new Error(data?.message || `Failed to load report fidelity findings (HTTP ${res.status}).`);
    return data;
  },

  async getCrystalArtifacts(runId, reportId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/reports/${reportId}/crystal-artifacts`);
    const data = await res.json().catch(() => null);
    if (!res.ok) throw new Error(data?.message || `Failed to load Crystal artifacts (HTTP ${res.status}).`);
    return data;
  },

  async reclassifyRun(runId) {
    const res = await this.request(`${this.baseUrl}/runs/${runId}/reclassify`, { method: "POST" });
    const data = await res.json().catch(() => null);
    if (!res.ok) throw new Error(data?.message || `Failed to reclassify run (HTTP ${res.status}).`);
    return data;
  },

  getCrystalExportUrl(runId, exportKind) {
    const allowed = ["fidelity.csv", "summary.html", "summary.csv", "converted-rdl.zip"];
    if (!allowed.includes(exportKind)) {
      throw new Error(`Unsupported export kind: ${exportKind}`);
    }
    return `${this.baseUrl}/runs/${runId}/exports/${exportKind}`;
  },

  async getHealthStatus() {
    const res = await this.request("/health");
    const contentType = res.headers.get("content-type") || "";
    const text = await res.text();
    let parsed = null;
    if (contentType.includes("json") || text.trim().startsWith("{")) {
      try { parsed = JSON.parse(text); } catch { }
    }
    return {
      ok: res.ok,
      statusCode: res.status,
      status: parsed?.status || parsed?.Status || text.trim() || (res.ok ? "Healthy" : "Unhealthy"),
      details: parsed
    };
  },

  async getExpressionSamples() {
    const res = await this.request(`${this.baseUrl}/expression/samples`);
    if (!res.ok) throw new Error(`Failed to load expression samples (HTTP ${res.status}).`);
    return await res.json();
  },

  async evaluateExpression(payload) {
    const res = await this.request(`${this.baseUrl}/expression/evaluate`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(payload)
    });
    const data = await res.json().catch(() => null);
    if (!res.ok) throw new Error(data?.message || `Expression evaluation failed (HTTP ${res.status}).`);
    return data;
  },

  getComplianceReportUrl(runId, format = "txt") {
    return format === "html"
      ? `/api/diagnostics/runs/${runId}/report-pdf?format=html`
      : `/api/diagnostics/runs/${runId}/report-pdf`;
  }
};
