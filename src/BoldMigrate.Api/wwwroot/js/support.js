// Support requests (testing UI). A plain form inside Settings > Diagnostics. The main path opens a
// draft in the customer's own mail program (Outlook) with the details attached; sending by SMTP is an
// optional extra. The layout is a placeholder; the endpoints are final.
//
// Every call goes through Api.request() so the CSRF header is attached. Server strings are written
// with textContent, never innerHTML. The SMTP password is sent once and never shown back.

const SupportUi = {
  loaded: false
};

function supportEl(id) {
  return document.getElementById(id);
}

function supportValue(id) {
  return (supportEl(id)?.value || "").trim();
}

function setSupportStatus(id, message, isError) {
  const el = supportEl(id);
  if (!el) return;
  el.textContent = message || "";
  el.style.color = isError ? "var(--br-danger, #bf2d2a)" : "var(--br-text-muted)";
}

async function supportJson(url, options) {
  const res = await Api.request(url, options);
  const data = await res.json().catch(() => null);
  if (!res.ok) throw new Error(data?.message || `Request failed (HTTP ${res.status})`);
  return data;
}

function applySupportConfig(cfg) {
  if (!cfg) return;
  const set = (id, value) => {
    const el = supportEl(id);
    if (el) el.value = value ?? "";
  };
  set("support-smtp-host", cfg.host);
  set("support-smtp-port", cfg.port);
  set("support-smtp-security", cfg.security);
  set("support-smtp-user", cfg.userName);
  set("support-smtp-from", cfg.fromAddress);
  set("support-smtp-recipient-override", cfg.recipientOverride);

  // The password is never returned; the placeholder says whether one is stored.
  const pw = supportEl("support-smtp-password");
  if (pw) {
    pw.value = "";
    pw.placeholder = cfg.hasPassword ? "Stored. Type to replace." : "Password";
  }

  const to = supportEl("support-effective-recipient");
  if (to) to.textContent = cfg.effectiveRecipient || cfg.defaultRecipient || "";

  const limit = supportEl("support-max-mb");
  if (limit) limit.textContent = String(cfg.maxAttachmentMb ?? 14);

  setSupportStatus(
    "support-config-status",
    cfg.configured ? "SMTP account saved." : (cfg.problem || "Not set up."),
    false);
}

async function loadSupportConfig() {
  try {
    applySupportConfig(await supportJson("/api/support/config"));
    SupportUi.loaded = true;
  } catch (err) {
    setSupportStatus("support-config-status", "Could not load: " + err.message, true);
  }
}

async function saveSupportConfig() {
  const payload = {
    host: supportValue("support-smtp-host"),
    port: Number(supportValue("support-smtp-port")) || 587,
    security: supportValue("support-smtp-security") || "starttls",
    userName: supportValue("support-smtp-user"),
    fromAddress: supportValue("support-smtp-from"),
    recipientOverride: supportValue("support-smtp-recipient-override")
  };
  // Blank means "keep the stored password", so only send it when the operator typed one.
  const password = supportEl("support-smtp-password")?.value || "";
  if (password) payload.password = password;

  try {
    const cfg = await supportJson("/api/support/config", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(payload)
    });
    applySupportConfig(cfg);
    showToast("Support e-mail account saved.");
  } catch (err) {
    setSupportStatus("support-config-status", err.message, true);
    showToast("Could not save: " + err.message, true);
  }
}

async function clearSupportConfig() {
  try {
    applySupportConfig(await supportJson("/api/support/config", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ clear: true })
    }));
    showToast("Support e-mail account removed.");
  } catch (err) {
    showToast("Could not remove: " + err.message, true);
  }
}

async function sendSupportTest() {
  const btn = supportEl("btn-support-test");
  if (btn) btn.disabled = true;
  setSupportStatus("support-config-status", "Sending a test message to the From address...", false);
  try {
    const data = await supportJson("/api/support/test", { method: "POST" });
    setSupportStatus("support-config-status", data.message, !data.success);
    showToast(data.success ? "Test message sent." : "Test message failed.", !data.success);
  } catch (err) {
    setSupportStatus("support-config-status", err.message, true);
  } finally {
    if (btn) btn.disabled = false;
  }
}

function supportPayload() {
  return {
    description: supportValue("support-description"),
    replyTo: supportValue("support-reply-to"),
    runId: (typeof currentRun !== "undefined" && currentRun?.id) ? currentRun.id : null,
    includeRunDetails: Boolean(supportEl("support-inc-run")?.checked),
    includeLog: Boolean(supportEl("support-inc-log")?.checked),
    includeSettings: Boolean(supportEl("support-inc-settings")?.checked)
  };
}

function describeSupportAttachment(data) {
  const kb = Math.max(1, Math.round((data.attachmentBytes || 0) / 1024));
  let text = `Details file: ${data.filePath || data.attachment || "(not saved)"} (${kb} KB).`;
  if (data.logDropped) text += " The log was left out because it was too large.";
  return text;
}

// Opens the customer's mail program with the details attached. They review it and press Send there.
async function openSupportMail() {
  const btn = supportEl("btn-support-open-mail");
  if (btn) btn.disabled = true;
  setSupportStatus("support-send-status", "Building the details and opening your mail program...", false);

  try {
    const data = await supportJson("/api/support/open-mail", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(supportPayload())
    });

    const detail = data.filePath ? " " + describeSupportAttachment(data) : "";
    setSupportStatus("support-send-status", (data.message || "") + detail, !data.success);
    showToast(data.success ? "Email opened." : "Could not open the email.", !data.success);
  } catch (err) {
    setSupportStatus("support-send-status", err.message, true);
  } finally {
    if (btn) btn.disabled = false;
  }
}

// Optional: sends from this app through the SMTP account saved above.
async function sendSupportRequest() {
  const btn = supportEl("btn-support-send");
  if (btn) btn.disabled = true;
  setSupportStatus("support-send-status", "Building the details and sending...", false);

  try {
    const data = await supportJson("/api/support/send", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(supportPayload())
    });

    if (data.success) {
      const kb = Math.max(1, Math.round((data.attachmentBytes || 0) / 1024));
      let text = `${data.message} Attached ${data.attachment} (${kb} KB).`;
      if (data.logDropped) text += " The log was left out because it was too large.";
      setSupportStatus("support-send-status", text, false);
      showToast("Support request sent.");
    } else {
      setSupportStatus("support-send-status", data.message, true);
      showToast("Support request not sent.", true);
    }
  } catch (err) {
    setSupportStatus("support-send-status", err.message, true);
  } finally {
    if (btn) btn.disabled = false;
  }
}

function bindSupportControls() {
  if (document.body.dataset.supportBound === "1") return;
  document.body.dataset.supportBound = "1";
  supportEl("btn-support-save")?.addEventListener("click", saveSupportConfig);
  supportEl("btn-support-clear")?.addEventListener("click", clearSupportConfig);
  supportEl("btn-support-test")?.addEventListener("click", sendSupportTest);
  supportEl("btn-support-send")?.addEventListener("click", sendSupportRequest);
  supportEl("btn-support-open-mail")?.addEventListener("click", openSupportMail);
}

document.addEventListener("DOMContentLoaded", bindSupportControls);
