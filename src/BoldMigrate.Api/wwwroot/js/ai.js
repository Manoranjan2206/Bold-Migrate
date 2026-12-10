// Bold Reports Migrate — AI Review settings tab.
//
// Keys travel one way. Nothing here ever receives a key back from the server; the API reports
// only whether one exists and where it came from, so the password field stays empty after a save
// and an operator who leaves it empty keeps the key already stored.

let AiProvidersCache = [];
// What this machine already offers: a key Claude Code / the Claude desktop app was given here.
let AiLocalClaudeCache = null;

function aiProvider(id) {
  return AiProvidersCache.find(p => p.id === id) || null;
}

function aiSelectedProviderId() {
  return document.getElementById("setting-ai-provider")?.value || "anthropic";
}

function bindAiSettingsControls() {
  if (document.body.dataset.aiControlsBound === "1") return;
  document.body.dataset.aiControlsBound = "1";

  document.getElementById("ai-provider-cards")?.addEventListener("click", (ev) => {
    const card = ev.target.closest(".ai-provider-card[data-ai-provider]");
    if (!card) return;
    const sel = document.getElementById("setting-ai-provider");
    if (sel) sel.value = card.dataset.aiProvider;
    onAiProviderChange();
  });

  document.getElementById("setting-ai-provider")?.addEventListener("change", onAiProviderChange);
  document.getElementById("btn-ai-test-key")?.addEventListener("click", testAiKey);
  document.getElementById("btn-ai-save")?.addEventListener("click", saveAiSettings);

  document.getElementById("setting-ai-status")?.addEventListener("click", (ev) => {
    const btn = ev.target.closest("[data-ai-action='detect-local']");
    if (btn) detectLocalClaudeKey();
  });
}

document.addEventListener("DOMContentLoaded", bindAiSettingsControls);

function syncAiProviderCards() {
  const selectedId = aiSelectedProviderId();
  document.querySelectorAll("#ai-provider-cards .ai-provider-card[data-ai-provider]").forEach(card => {
    const pid = card.dataset.aiProvider;
    card.classList.toggle("active", pid === selectedId);
    const badge = card.querySelector("[data-ai-card-badge]");
    const p = aiProvider(pid);
    if (badge) {
      if (p?.hasKey) {
        badge.className = "pill ok";
        badge.textContent = "Key Ready";
      } else {
        badge.className = "pill";
        badge.textContent = "Not Set";
      }
    }
  });
}

async function loadAiSettings() {
  bindAiSettingsControls();
  try {
    const data = await Api.getAiProviders();
    AiProvidersCache = Array.isArray(data?.providers) ? data.providers : [];
    AiLocalClaudeCache = data?.localClaude || null;

    const providerSel = document.getElementById("setting-ai-provider");
    if (providerSel && data?.activeProvider) providerSel.value = data.activeProvider;

    const setNum = (id, value) => {
      const el = document.getElementById(id);
      if (el && value !== undefined && value !== null) el.value = value;
    };
    setNum("setting-ai-timeout", data?.timeoutSeconds);
    setNum("setting-ai-max-per-run", data?.maxPerRun);
    setNum("setting-ai-max-edge", data?.maxImageEdge);

    const settings = await Api.getSettings().catch(() => null);
    const modelEl = document.getElementById("setting-ai-model");
    if (modelEl) modelEl.value = settings?.["Ai.Visual.Model"] || "";
    const setChk = (id, v, fallback) => {
      const el = document.getElementById(id);
      if (el) el.checked = v === undefined || v === null ? fallback : !!v;
    };
    setChk("setting-ai-strict-masking", settings?.["Ai.Privacy.StrictMasking"], true);
    setChk("setting-ai-mask-screenshots", settings?.["Ai.Privacy.MaskScreenshots"], false);
    setChk("setting-ai-autofix-enabled", settings?.["Ai.AutoFix.Enabled"], false);
    setChk("setting-ai-autofix-autoapply", settings?.["Ai.AutoFix.AutoApplySafeFixes"], true);
    setNum("setting-ai-autofix-attempts", settings?.["Ai.AutoFix.MaxAttempts"] ?? 3);

    onAiProviderChange();
  } catch (err) {
    showToast("Could not load AI settings: " + err.message, true);
  }
}

function onAiProviderChange() {
  const id = aiSelectedProviderId();
  const p = aiProvider(id);

  const azureBlock = document.getElementById("setting-ai-azure");
  if (azureBlock) azureBlock.style.display = p?.requiresEndpoint ? "block" : "none";

  const modelEl = document.getElementById("setting-ai-model");
  if (modelEl) {
    // Azure has no sensible default: the "model" is whatever the operator named their deployment.
    modelEl.placeholder = p?.defaultModel || "Set the deployment name below";
    modelEl.disabled = !!p?.requiresDeployment;
  }

  const endpointEl = document.getElementById("setting-ai-endpoint");
  if (endpointEl) endpointEl.value = p?.endpoint || "";
  const deploymentEl = document.getElementById("setting-ai-deployment");
  if (deploymentEl) deploymentEl.value = p?.deployment || "";

  const keyEl = document.getElementById("setting-ai-key");
  if (keyEl) {
    keyEl.value = "";
    keyEl.placeholder = p?.hasKey
      ? "A key is stored. Paste a new one to replace it."
      : "Paste the provider API key";
  }

  const hint = document.getElementById("setting-ai-key-hint");
  if (hint) hint.textContent = p?.keyHint ? p.keyHint + "." : "";

  syncAiProviderCards();
  renderAiStatus();
}

function renderAiStatus(extra = null) {
  const box = document.getElementById("setting-ai-status");
  if (!box) return;

  const p = aiProvider(aiSelectedProviderId());
  const sourceLabel = {
    vault: "stored in the credential vault",
    crystal: "reused from the Crystal AI repair key",
    environment: "read from the ANTHROPIC_API_KEY environment variable",
    "claude-settings": "picked up from this machine's Claude settings",
    "claude-apikeyhelper": "supplied by this machine's Claude apiKeyHelper command",
    none: "not configured"
  };

  const source = sourceLabel[p?.keySource] || sourceLabel.none;
  const pillClass = p?.hasKey ? "pill ok" : "pill warn";
  const pillText = p?.hasKey ? "Key configured" : "No key";

  const configured = AiProvidersCache.filter(x => x.hasKey).map(x => x.name);

  let html = '<div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">'
    + '<span class="' + pillClass + '">' + escapeHtml(pillText) + "</span>"
    + '<strong>' + escapeHtml(p?.name || "AI provider") + "</strong>"
    + "</div>"
    + '<p class="note" style="margin:8px 0 0;">Key is ' + escapeHtml(source) + ".</p>";

  html += '<p class="note" style="margin:6px 0 0;">'
    + (configured.length > 0
      ? "Configured providers: " + escapeHtml(configured.join(", ")) + "."
      : "No provider has a key yet. AI review stays unavailable until one does; nothing else is affected.")
    + "</p>";

  html += buildLocalClaudeHtml(p);

  if (extra) {
    html += '<p class="note" style="margin:8px 0 0;color:'
      + (extra.ok ? "var(--br-success)" : "var(--br-danger)")
      + ';">' + escapeHtml(extra.message) + "</p>";
  }

  box.innerHTML = html;
}

// The Anthropic row is the only one a local Claude install can help with, so the panel only
// appears there. It says plainly what was found — including the case where Claude is signed in
// but with a subscription token, which is not an API key and cannot be used as one.
function buildLocalClaudeHtml(p) {
  if (p?.id !== "anthropic") return "";

  const local = AiLocalClaudeCache;
  const detected = !!local?.detected;
  const pillClass = detected ? "pill ok" : "pill";
  const pillText = detected ? "Found on this machine" : "Nothing found yet";

  let html = '<div style="margin-top:12px;padding-top:10px;border-top:1px solid var(--br-border);">'
    + '<div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">'
    + '<span class="' + pillClass + '">' + escapeHtml(pillText) + "</span>"
    + '<strong style="font-size:12.5px;">Key from a local Claude install</strong>'
    + '<button type="button" class="btn2 btn-sm" id="btn-ai-detect-local" data-ai-action="detect-local">Scan this machine</button>'
    + "</div>";

  if (detected && local?.detail) {
    html += '<p class="note" style="margin:8px 0 0;">Using the key at <span class="mono">'
      + escapeHtml(local.detail) + "</span>. A key you save below takes precedence.</p>";
  } else if (local?.note) {
    html += '<p class="note" style="margin:8px 0 0;">' + escapeHtml(local.note) + "</p>";
  }

  if (local && local.enabled === false) {
    html += '<p class="note" style="margin:6px 0 0;">Switched off by Ai.AllowLocalClaudeKey.</p>';
  }

  return html + "</div>";
}

async function detectLocalClaudeKey() {
  const btn = document.getElementById("btn-ai-detect-local");
  setButtonLoading(btn, true, "Scanning...");
  try {
    const data = await Api.detectLocalClaudeKey();
    AiLocalClaudeCache = data?.localClaude || null;

    const anthropic = aiProvider("anthropic");
    if (anthropic) {
      anthropic.hasKey = !!data?.hasKey;
      anthropic.keySource = data?.keySource || "none";
    }

    renderAiStatus({
      ok: !!AiLocalClaudeCache?.detected,
      message: AiLocalClaudeCache?.note || "Scan complete."
    });
  } catch (err) {
    renderAiStatus({ ok: false, message: err.message });
  } finally {
    setButtonLoading(btn, false);
  }
}

function collectAiKeyPayload() {
  const providerId = aiSelectedProviderId();
  const p = aiProvider(providerId);
  const value = id => (document.getElementById(id)?.value || "").trim();

  const payload = { providerId, apiKey: value("setting-ai-key") };
  if (p?.requiresEndpoint) {
    payload.endpoint = value("setting-ai-endpoint");
    payload.deployment = value("setting-ai-deployment");
  }
  return payload;
}

async function testAiKey() {
  const payload = collectAiKeyPayload();
  payload.model = (document.getElementById("setting-ai-model")?.value || "").trim();

  await withButtonProgress("btn-ai-test-key", "Testing...", "Testing the AI provider key", async () => {
    try {
      const result = await Api.testAiKey(payload);
      renderAiStatus({
        ok: !!result?.success,
        message: result?.success
          ? "Test passed. " + (result.message || "")
          : "Test failed. " + (result?.message || "The provider rejected the request.")
      });
      showToast(result?.success ? "AI provider key accepted." : "AI provider key test failed.", !result?.success);
    } catch (err) {
      renderAiStatus({ ok: false, message: err.message });
      showToast("Key test failed: " + err.message, true);
    }
  });
}

async function saveAiSettings() {
  const providerId = aiSelectedProviderId();
  const p = aiProvider(providerId);
  const value = id => (document.getElementById(id)?.value || "").trim();
  const num = (id, fallback) => {
    const v = parseFloat(document.getElementById(id)?.value);
    return Number.isFinite(v) ? Math.round(v) : fallback;
  };

  await withButtonProgress("btn-ai-save", "Saving...", "Saving AI review settings", async () => {
    try {
      // The key is stored separately from settings, and only when one was actually typed —
      // an empty field means "keep what is already in the vault".
      const keyPayload = collectAiKeyPayload();
      if (keyPayload.apiKey || (p?.requiresEndpoint && p?.hasKey)) {
        await Api.saveAiCredentials(keyPayload);
      }

      const current = (await Api.getSettings().catch(() => null)) || {};
      await Api.updateSettings({
        ...current,
        "Ai.Visual.Provider": providerId,
        "Ai.Visual.Model": value("setting-ai-model") || null,
        "Ai.Visual.Endpoint": p?.requiresEndpoint ? (value("setting-ai-endpoint") || null) : current["Ai.Visual.Endpoint"] || null,
        "Ai.Visual.Deployment": p?.requiresEndpoint ? (value("setting-ai-deployment") || null) : current["Ai.Visual.Deployment"] || null,
        "Ai.Visual.TimeoutSeconds": num("setting-ai-timeout", 90),
        "Ai.Visual.MaxPerRun": num("setting-ai-max-per-run", 25),
        "Ai.MaxImageEdge": num("setting-ai-max-edge", 1568),
        "Ai.Privacy.StrictMasking": !!document.getElementById("setting-ai-strict-masking")?.checked,
        "Ai.Privacy.MaskScreenshots": !!document.getElementById("setting-ai-mask-screenshots")?.checked,
        "Ai.AutoFix.Enabled": !!document.getElementById("setting-ai-autofix-enabled")?.checked,
        "Ai.AutoFix.AutoApplySafeFixes": !!document.getElementById("setting-ai-autofix-autoapply")?.checked,
        "Ai.AutoFix.MaxAttempts": Math.min(3, Math.max(1, num("setting-ai-autofix-attempts", 3)))
      });

      showToast("AI review settings saved.");
      await loadAiSettings();

      // Immediately propagate newly configured keys/providers to open Step 2 and Compare UI.
      const cmpAiBody = document.getElementById("cmp-ai-body");
      if (cmpAiBody) delete cmpAiBody.dataset.loadedFor;
      if (typeof refreshCrystalAiRecoveryPanel === "function") await refreshCrystalAiRecoveryPanel();
      if (typeof refreshCrystalCredStatus === "function") await refreshCrystalCredStatus();
      const cmpModal = document.getElementById("modal-visual-compare");
      if (cmpModal && cmpModal.style.display && cmpModal.style.display !== "none" && typeof activeCompareMode === "function") {
        const m = activeCompareMode();
        if (m === "ai" && typeof loadAiVisualVerdict === "function") await loadAiVisualVerdict();
      }
    } catch (err) {
      showToast("Save failed: " + err.message, true);
    }
  });
}
