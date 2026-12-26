const $ = (selector) => document.querySelector(selector);
const state = { user: null, nodes: [], ingressSites: [], currentView: "overview", refreshTimer: null, toastTimer: null };
const views = ["overview", "nodes", "audit", "users", "ingress", "remote"];

async function api(path, options = {}) {
  const response = await fetch(path, {
    credentials: "same-origin",
    ...options,
    headers: { ...(options.body ? { "Content-Type": "application/json" } : {}), ...(options.headers || {}) }
  });
  if (response.status === 401) {
    showLogin();
    throw new Error("Your session has expired. Please sign in again.");
  }
  if (!response.ok) {
    let message = `Request failed (${response.status})`;
    try { const body = await response.json(); message = body.error || message; } catch {}
    throw new Error(message);
  }
  if (response.status === 204) return null;
  return response.json();
}

async function csrfHeaders() {
  const result = await api("/api/v1/auth/csrf");
  return { "X-CSRF-TOKEN": result.requestToken };
}

function showLogin() {
  clearInterval(state.refreshTimer);
  $("#app-view").hidden = true;
  $("#detail-overlay").hidden = true;
  $("#login-view").hidden = false;
  $("#password").value = "";
}

function showApp(user) {
  state.user = user;
  $("#login-view").hidden = true;
  $("#app-view").hidden = false;
  $("#user-name").textContent = user.username || "Administrator";
  $("#user-role").textContent = user.role || "User";
  $("#user-avatar").textContent = (user.username || "R").slice(0, 1).toUpperCase();
  $("#audit-nav").hidden = !["Owner", "Admin"].includes(user.role);
  $("#users-nav").hidden = user.role !== "Owner";
  $("#ingress-nav").hidden = !["Owner", "Admin"].includes(user.role);
  $("#remote-nav").hidden = user.role !== "Owner";
  navigate("overview");
  refreshDashboard();
  clearInterval(state.refreshTimer);
  state.refreshTimer = setInterval(refreshDashboard, 30000);
}

async function boot() {
  try {
    const user = await api("/api/v1/auth/me");
    showApp(user);
  } catch (error) {
    if (!$("#login-view").hidden) return;
    showLogin();
  }
}

$("#login-form").addEventListener("submit", async (event) => {
  event.preventDefault();
  const error = $("#login-error");
  error.hidden = true;
  const button = event.currentTarget.querySelector("button[type=submit]");
  button.disabled = true;
  button.textContent = "Signing in…";
  try {
    const headers = await csrfHeaders();
    const result = await api("/api/v1/auth/login", {
      method: "POST",
      headers,
      body: JSON.stringify({ username: $("#username").value.trim(), password: $("#password").value })
    });
    showApp(result.user);
    toast("Signed in successfully");
  } catch (exception) {
    error.textContent = exception.message.includes("401") ? "Incorrect username or password." : exception.message;
    error.hidden = false;
  } finally {
    button.disabled = false;
    button.innerHTML = 'Sign in <span aria-hidden="true">→</span>';
  }
});

$("#logout-button").addEventListener("click", async () => {
  try {
    const headers = await csrfHeaders();
    await api("/api/v1/auth/logout", { method: "POST", headers });
  } catch {}
  state.user = null;
  showLogin();
});

function navigate(view) {
  if (!views.includes(view) || (view === "audit" && !["Owner", "Admin"].includes(state.user?.role)) || (view === "users" && state.user?.role !== "Owner") || (view === "ingress" && !["Owner", "Admin"].includes(state.user?.role)) || (view === "remote" && state.user?.role !== "Owner")) return;
  state.currentView = view;
  views.forEach((name) => { $(`#${name}-view`).hidden = name !== view; });
  document.querySelectorAll("[data-view]").forEach((button) => button.classList.toggle("active", button.dataset.view === view));
  const title = view === "overview" ? "Overview" : view === "nodes" ? "Server nodes" : view === "audit" ? "Audit log" : view === "users" ? "Admin users" : view === "remote" ? "Remote access" : "Hosted sites";
  $("#page-title").textContent = title;
  $("#page-breadcrumb").textContent = title;
  if (view === "audit") loadAudit();
  if (view === "users") loadUsers();
  if (view === "nodes") renderNodes();
  if (view === "ingress") loadIngressSites();
  if (view === "remote") loadCloudflareTunnel();
}

document.addEventListener("click", (event) => {
  const nav = event.target.closest("[data-view]");
  if (nav) navigate(nav.dataset.view);
  if (event.target.closest("[data-close-detail]")) closeDetails();
  const node = event.target.closest("[data-node-id]");
  if (node) openDetails(node.dataset.nodeId);
  const disable = event.target.closest("[data-disable-user]");
  if (disable) disableUser(disable.dataset.disableUser, disable.dataset.username);
});
$("#refresh-button").addEventListener("click", refreshDashboard);
$("#node-search").addEventListener("input", renderNodes);

async function refreshDashboard() {
  try {
    const result = await api("/api/v1/nodes");
    state.nodes = result.nodes || [];
    renderStats();
    renderOverview();
    if (state.currentView === "nodes") renderNodes();
    $("#last-updated").textContent = `Updated ${new Date(result.generatedAtUtc).toLocaleTimeString()}`;
    $("#footer-time").textContent = new Date().toLocaleString();
  } catch (error) {
    toast(error.message);
  }
}

function renderStats() {
  const counts = { online: 0, offline: 0, never_connected: 0 };
  state.nodes.forEach((node) => { counts[node.status] = (counts[node.status] || 0) + 1; });
  $("#stat-total").textContent = state.nodes.length;
  $("#stat-online").textContent = counts.online;
  $("#stat-offline").textContent = counts.offline;
  $("#stat-never").textContent = counts.never_connected;
}

function renderOverview() {
  const rows = state.nodes.slice(0, 6).map((node) => `
    <tr data-node-id="${escapeHtml(node.nodeId)}" tabindex="0" role="button" aria-label="Open node details">
      <td>${nodeCell(node)}</td><td>${statusBadge(node.status)}</td>
      <td>${metric(node.telemetry?.cpuUsagePercent)}</td><td>${metric(node.telemetry?.memoryUsagePercent)}</td>
      <td>${formatRelative(node.lastSeenUtc)}</td>
    </tr>`).join("");
  $("#overview-node-rows").innerHTML = rows || '<tr><td colspan="5" class="empty-state">No nodes enrolled yet. Enroll a Windows agent to see it here.</td></tr>';
}

function renderNodes() {
  const query = ($("#node-search").value || "").trim().toLowerCase();
  const filtered = state.nodes.filter((node) => {
    const name = node.telemetry?.machineName || node.nodeId;
    return name.toLowerCase().includes(query) || node.nodeId.toLowerCase().includes(query);
  });
  const rows = filtered.map((node) => {
    const disks = node.telemetry?.disks || [];
    const storage = disks.length ? formatBytes(disks.reduce((sum, disk) => sum + disk.totalBytes, 0)) : "—";
    return `<tr data-node-id="${escapeHtml(node.nodeId)}" tabindex="0" role="button" aria-label="Open node details">
      <td>${nodeCell(node)}</td><td>${statusBadge(node.status)}</td>
      <td>${metric(node.telemetry?.cpuUsagePercent)}</td><td>${metric(node.telemetry?.memoryUsagePercent)}</td>
      <td>${storage}</td><td>${formatRelative(node.lastSeenUtc)}</td><td><span class="row-arrow">→</span></td></tr>`;
  }).join("");
  $("#all-node-rows").innerHTML = rows || '<tr><td colspan="7" class="empty-state">No matching nodes found.</td></tr>';
}

async function openDetails(nodeId) {
  $("#detail-overlay").hidden = false;
  $("#detail-title").textContent = "Loading node…";
  $("#detail-content").innerHTML = '<div class="empty-state">Loading latest telemetry…</div>';
  try {
    const node = await api(`/api/v1/nodes/${encodeURIComponent(nodeId)}`);
    const t = node.telemetry;
    $("#detail-title").textContent = t?.machineName || node.nodeId;
    const summary = [
      ["Status", statusLabel(node.status)],
      ["CPU usage", percent(t?.cpuUsagePercent)],
      ["Memory usage", percent(t?.memoryUsagePercent)],
      ["Uptime", t ? formatDuration(t.uptimeSeconds) : "—"],
      ["Operating system", t?.operatingSystem || "—"],
      ["OS version", t?.operatingSystemVersion || "—"],
      ["Agent version", t?.agentVersion || "—"],
      ["Last heartbeat", formatDate(node.lastSeenUtc)],
      ["Telemetry captured", formatDate(t?.capturedAtUtc)],
      ["Total memory", t?.totalMemoryBytes == null ? "—" : formatBytes(t.totalMemoryBytes)],
      ["Available memory", t?.availableMemoryBytes == null ? "—" : formatBytes(t.availableMemoryBytes)],
      ["Machine", t?.machineName || node.nodeId]
    ];
    const summaryHtml = summary.map(([label, value]) => `<div class="detail-item"><span>${escapeHtml(label)}</span><strong>${escapeHtml(String(value))}</strong></div>`).join("");
    const disks = (t?.disks || []).map((disk) => `<div class="disk-row"><span>${escapeHtml(disk.name)} · ${escapeHtml(disk.format)}</span><strong>${formatBytes(disk.availableBytes)} free / ${formatBytes(disk.totalBytes)}</strong></div>`).join("") || '<p class="muted">No disk information reported.</p>';
    const networks = (t?.networks || []).map((network) => `<div class="disk-row"><span>${escapeHtml(network.name)} <small class="node-sub">${escapeHtml(network.networkInterfaceType)}</small></span><strong>↓ ${formatBytes(network.bytesReceived)} · ↑ ${formatBytes(network.bytesSent)}</strong></div>`).join("") || '<p class="muted">No network interfaces reported.</p>';
    $("#detail-content").innerHTML = `<section class="detail-section"><h3>System overview</h3><div class="detail-grid">${summaryHtml}</div></section><section class="detail-section"><h3>Storage volumes</h3>${disks}</section><section class="detail-section"><h3>Network interfaces</h3>${networks}</section><section class="detail-section"><h3>Enrollment</h3><p class="muted">Registered ${formatDate(node.enrolledAtUtc)}</p><p class="muted">Node ID: <code>${escapeHtml(node.nodeId)}</code></p></section>`;
  } catch (error) {
    $("#detail-content").innerHTML = `<p class="form-error">${escapeHtml(error.message)}</p>`;
  }
}

function closeDetails() { $("#detail-overlay").hidden = true; }
document.addEventListener("keydown", (event) => {
  if (event.key === "Escape") closeDetails();
  if (event.key === "Enter" && event.target.matches("tr[data-node-id]")) openDetails(event.target.dataset.nodeId);
});

async function loadAudit() {
  $("#audit-rows").innerHTML = '<tr><td colspan="5" class="empty-state">Loading audit events…</td></tr>';
  try {
    const entries = await api("/api/v1/admin/audit?limit=100");
    $("#audit-rows").innerHTML = entries.map((entry) => `<tr><td><strong>${escapeHtml(entry.eventType)}</strong></td><td>${escapeHtml(entry.target || "—")}</td><td>${escapeHtml(entry.actorUserId || "System")}</td><td>${escapeHtml(entry.remoteIp || "—")}</td><td>${formatDate(entry.createdAtUtc)}</td></tr>`).join("") || '<tr><td colspan="5" class="empty-state">No audit events recorded.</td></tr>';
  } catch (error) {
    $("#audit-rows").innerHTML = `<tr><td colspan="5" class="empty-state">${escapeHtml(error.message)}</td></tr>`;
  }
}

$("#create-user-form").addEventListener("submit", async (event) => {
  event.preventDefault();
  const message = $("#user-form-message");
  message.hidden = true;
  const button = event.currentTarget.querySelector("button[type=submit]");
  button.disabled = true;
  button.textContent = "Creating…";
  try {
    const headers = await csrfHeaders();
    await api("/api/v1/admin/users", {
      method: "POST",
      headers,
      body: JSON.stringify({
        username: $("#new-username").value.trim(),
        password: $("#new-password").value,
        role: $("#new-role").value
      })
    });
    event.currentTarget.reset();
    toast("Administrator account created");
    await loadUsers();
  } catch (error) {
    message.textContent = error.message;
    message.hidden = false;
  } finally {
    button.disabled = false;
    button.textContent = "Create account";
  }
});

async function loadUsers() {
  $("#user-rows").innerHTML = '<tr><td colspan="5" class="empty-state">Loading accounts…</td></tr>';
  try {
    const accounts = await api("/api/v1/admin/users");
    $("#user-rows").innerHTML = accounts.map((account) => `<tr>
      <td><div class="node-cell"><span class="avatar">${escapeHtml(account.username.slice(0, 1).toUpperCase())}</span><span><span class="node-name">${escapeHtml(account.username)}</span><span class="node-sub">${escapeHtml(account.userId.slice(0, 8))}</span></span></div></td>
      <td>${escapeHtml(account.role)}</td>
      <td><span class="account-status ${account.isEnabled ? "enabled" : "disabled"}">${account.isEnabled ? "Enabled" : "Disabled"}</span></td>
      <td>${formatDate(account.createdAtUtc)}</td>
      <td>${account.role === "Owner" || !account.isEnabled ? "—" : `<button class="disable-account" data-disable-user="${escapeHtml(account.userId)}" data-username="${escapeHtml(account.username)}">Disable</button>`}</td>
    </tr>`).join("") || '<tr><td colspan="5" class="empty-state">No administrator accounts found.</td></tr>';
  } catch (error) {
    $("#user-rows").innerHTML = `<tr><td colspan="5" class="empty-state">${escapeHtml(error.message)}</td></tr>`;
  }
}

async function disableUser(userId, username) {
  if (!window.confirm(`Disable the account "${username}"? It will no longer be able to sign in.`)) return;
  try {
    const headers = await csrfHeaders();
    await api(`/api/v1/admin/users/${encodeURIComponent(userId)}/disable`, { method: "POST", headers });
    toast("Account disabled");
    await loadUsers();
  } catch (error) {
    toast(error.message);
  }
}


$("#create-ingress-form").addEventListener("submit", async (event) => {
  event.preventDefault();
  const message = $("#ingress-form-message");
  message.hidden = true;
  const slug = $("#ingress-slug").value.trim();
  const upstreamBaseUrl = $("#ingress-upstream").value.trim();
  const accessMode = $("#ingress-access-mode").value;
  const accessTokenEnvironmentVariable = $("#ingress-token-env").value.trim();
  if (state.ingressSites.some((site) => site.slug === slug)) {
    message.textContent = "A site with this slug already exists.";
    message.hidden = false;
    return;
  }
  state.ingressSites.push({ slug, upstreamBaseUrl, accessMode, accessTokenEnvironmentVariable, enabled: true });
  renderIngressSites();
  event.currentTarget.reset();
  toast("Site added. Save changes to apply it.");
});

$("#save-ingress-button").addEventListener("click", saveIngressSites);


$("#cloudflare-token-form").addEventListener("submit", async (event) => {
  event.preventDefault();
  const button = $("#save-cloudflare-token");
  const message = $("#cloudflare-form-message");
  const tokenInput = $("#cloudflare-token");
  message.hidden = true;
  button.disabled = true;
  button.textContent = "Saving securely…";
  try {
    const headers = await csrfHeaders();
    await api("/api/v1/admin/cloudflare-tunnel", {
      method: "PUT",
      headers,
      body: JSON.stringify({ token: tokenInput.value })
    });
    tokenInput.value = "";
    toast("Tunnel token saved securely");
    await loadCloudflareTunnel();
  } catch (error) {
    message.textContent = error.message;
    message.hidden = false;
  } finally {
    button.disabled = false;
    button.textContent = "Save Tunnel token";
  }
});

$("#remove-cloudflare-token").addEventListener("click", async () => {
  if (!window.confirm("Remove the saved Cloudflare Tunnel token from this REDRO server?")) return;
  const button = $("#remove-cloudflare-token");
  button.disabled = true;
  try {
    const headers = await csrfHeaders();
    await api("/api/v1/admin/cloudflare-tunnel", { method: "DELETE", headers });
    toast("Saved Tunnel token removed");
    await loadCloudflareTunnel();
  } catch (error) {
    toast(error.message);
  } finally {
    button.disabled = false;
  }
});

async function loadCloudflareTunnel() {
  const status = $("#cloudflare-status");
  status.textContent = "Checking…";
  status.className = "account-status disabled";
  try {
    const result = await api("/api/v1/admin/cloudflare-tunnel");
    const removeButton = $("#remove-cloudflare-token");
    removeButton.hidden = !result.configured;
    if (result.configured) {
      status.textContent = "Token saved · connector pending";
      status.className = "account-status enabled";
    } else {
      status.textContent = "Not configured";
      status.className = "account-status disabled";
    }
  } catch (error) {
    status.textContent = "Unavailable";
    status.className = "account-status disabled";
    $("#cloudflare-form-message").textContent = error.message;
    $("#cloudflare-form-message").hidden = false;
  }
}



document.addEventListener("click", (event) => {
  const toggle = event.target.closest("[data-toggle-ingress]");
  if (toggle) {
    const site = state.ingressSites[Number(toggle.dataset.toggleIngress)];
    if (site) { site.enabled = !site.enabled; renderIngressSites(); }
  }
  const remove = event.target.closest("[data-remove-ingress]");
  if (remove) {
    state.ingressSites.splice(Number(remove.dataset.removeIngress), 1);
    renderIngressSites();
  }
});

async function loadIngressSites() {
  $("#ingress-site-rows").innerHTML = '<tr><td colspan="5" class="empty-state">Loading hosted sites…</td></tr>';
  try {
    const sites = await api("/api/v1/admin/ingress/sites");
    state.ingressSites = Array.isArray(sites) ? sites : [];
    renderIngressSites();
  } catch (error) {
    $("#ingress-site-rows").innerHTML = '<tr><td colspan="5" class="empty-state">' + escapeHtml(error.message) + '</td></tr>';
  }
}

function renderIngressSites() {
  const rows = state.ingressSites.map((site, index) => '<tr>' +
    '<td><strong>' + escapeHtml(site.slug) + '</strong></td>' +
    '<td><code>' + escapeHtml(site.upstreamBaseUrl) + '</code></td>' +
    '<td>' + (site.accessMode === "ProtectedApi" ? "Protected API" : "Public read-only") + '</td>' +
    '<td><span class="account-status ' + (site.enabled ? "enabled" : "disabled") + '">' + (site.enabled ? "Enabled" : "Disabled") + '</span></td>' +
    '<td><button class="text-button" type="button" data-toggle-ingress="' + index + '">' + (site.enabled ? "Disable" : "Enable") + '</button> <button class="disable-account" type="button" data-remove-ingress="' + index + '">Remove</button></td>' +
    '</tr>').join("");
  $("#ingress-site-rows").innerHTML = rows || '<tr><td colspan="5" class="empty-state">No hosted sites configured yet.</td></tr>';
}

async function saveIngressSites() {
  const button = $("#save-ingress-button");
  button.disabled = true;
  try {
    const headers = await csrfHeaders();
    await api("/api/v1/admin/ingress/sites", {
      method: "PUT",
      headers,
      body: JSON.stringify({ sites: state.ingressSites })
    });
    toast("Hosted sites saved. Ingress will reload the configuration.");
    await loadIngressSites();
  } catch (error) {
    toast(error.message);
  } finally {
    button.disabled = false;
  }
}

function nodeCell(node) {
  const name = node.telemetry?.machineName || "Unidentified node";
  const os = node.telemetry?.operatingSystem || "Windows agent";
  return `<div class="node-cell"><span class="node-icon">▣</span><span><span class="node-name">${escapeHtml(name)}</span><span class="node-sub">${escapeHtml(os)} · ${escapeHtml(node.nodeId.slice(0, 8))}</span></span></div>`;
}
function statusBadge(status) { return `<span class="status-badge ${escapeHtml(status)}">${escapeHtml(statusLabel(status))}</span>`; }
function statusLabel(status) { return ({ online: "Online", offline: "Offline", never_connected: "Never connected" })[status] || status || "Unknown"; }
function metric(value) {
  if (value == null || !Number.isFinite(Number(value))) return '<span class="metric-value">—</span>';
  const number = Math.max(0, Math.min(100, Number(value)));
  return `<div class="metric"><span class="metric-track"><span class="metric-fill ${number >= 85 ? "high" : ""}" style="width:${number}%"></span></span><span class="metric-value">${number.toFixed(0)}%</span></div>`;
}
function percent(value) { return value == null ? "—" : `${Number(value).toFixed(1)}%`; }
function formatBytes(value) {
  if (value == null || !Number.isFinite(Number(value))) return "—";
  const bytes = Number(value); if (bytes === 0) return "0 B";
  const units = ["B", "KB", "MB", "GB", "TB"]; const index = Math.min(Math.floor(Math.log(bytes) / Math.log(1024)), units.length - 1);
  return `${(bytes / (1024 ** index)).toFixed(index > 1 ? 1 : 0)} ${units[index]}`;
}
function formatDuration(seconds) {
  if (seconds == null) return "—";
  const days = Math.floor(seconds / 86400), hours = Math.floor((seconds % 86400) / 3600), minutes = Math.floor((seconds % 3600) / 60);
  return [days ? `${days}d` : "", hours ? `${hours}h` : "", `${minutes}m`].filter(Boolean).join(" ");
}
function formatRelative(value) {
  if (!value) return "Never";
  const date = new Date(value); const seconds = Math.max(0, Math.floor((Date.now() - date.getTime()) / 1000));
  if (seconds < 60) return "Just now";
  if (seconds < 3600) return `${Math.floor(seconds / 60)}m ago`;
  if (seconds < 86400) return `${Math.floor(seconds / 3600)}h ago`;
  return date.toLocaleDateString();
}
function formatDate(value) { return value ? new Date(value).toLocaleString() : "—"; }
function escapeHtml(value) { return String(value ?? "").replace(/[&<>"']/g, (char) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[char]); }
function toast(message) {
  const element = $("#toast"); element.textContent = message; element.classList.add("visible");
  clearTimeout(state.toastTimer); state.toastTimer = setTimeout(() => element.classList.remove("visible"), 2800);
}
boot();