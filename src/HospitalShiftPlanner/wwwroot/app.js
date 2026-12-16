const WEEKDAYS = ["Pondělí", "Úterý", "Středa", "Čtvrtek", "Pátek", "Sobota", "Neděle"];
const STATE_LABELS = { AVAILABLE: "Dostupný", UNAVAILABLE: "Nedostupný", PREFERRED: "Preferuje" };
const STATE_CYCLE = { AVAILABLE: "UNAVAILABLE", UNAVAILABLE: "PREFERRED", PREFERRED: "AVAILABLE" };
const ENGINE_LABELS = {
  IDLE: "Připraveno (IDLE)",
  RUNNING: "Probíhá výpočet (RUNNING)",
  PAUSED: "Pozastaveno (PAUSED)",
  FINISHED: "Dokončeno (FINISHED)",
  TIMEOUT: "Vypršel čas (TIMEOUT)",
  STOPPED: "Zastaveno (STOPPED)",
  ERROR: "Chyba (ERROR)",
};

let currentConfig = null;
let selectedDoctorIdx = 0;
let pollTimer = null;
let cachedResults = [];
let cachedResultsConfig = null;
let cachedTotalFound = 0;
let currentResultIdx = 0;

function $(id) { return document.getElementById(id); }

async function apiJson(url, options = {}) {
  const res = await fetch(url, options);
  const data = await res.json();
  if (!res.ok) throw new Error(data.error || `HTTP ${res.status}`);
  return data;
}

function switchTab(tabName) {
  document.querySelectorAll(".tab-btn").forEach(b => b.classList.toggle("active", b.dataset.tab === tabName));
  document.querySelectorAll(".tab-panel").forEach(p => p.classList.toggle("active", p.id === `tab-${tabName}`));
  if (tabName === "results") loadResults();
  if (tabName === "logs") refreshLogList();
}

function ensureDoctorGrids() {
  const days = Math.max(1, parseInt(currentConfig.days_count, 10) || 7);
  currentConfig.days_count = days;
  for (const doc of currentConfig.doctors) {
    if (!Array.isArray(doc.schedule_grid)) doc.schedule_grid = [];
    while (doc.schedule_grid.length < days) {
      doc.schedule_grid.push({ DAY: "AVAILABLE", NIGHT: "AVAILABLE" });
    }
    if (doc.schedule_grid.length > days) {
      doc.schedule_grid = doc.schedule_grid.slice(0, days);
    }
  }
}

function renderWarnings(elId, warnings) {
  const box = $(elId);
  box.classList.remove("hidden", "ok", "error");
  if (!warnings || warnings.length === 0) {
    box.classList.add("ok");
    box.innerHTML = "<strong>Předběžná kontrola:</strong> Bez varování a konfliktů.";
  } else {
    box.innerHTML = "<strong>Varování předběžné kontroly:</strong><ul>" +
      warnings.map(w => `<li>${escapeHtml(w)}</li>`).join("") + "</ul>";
  }
}

function escapeHtml(str) {
  return String(str ?? "").replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", "\"": "&quot;", "'": "&#39;" }[c]));
}

function renderConfig() {
  ensureDoctorGrids();
  $("cfg-hospital-name").value = currentConfig.hospital_name || "";
  $("cfg-days-count").value = currentConfig.days_count;
  $("cfg-start-weekday").value = String(currentConfig.start_weekday || 0);
  $("cfg-wd-day").value = currentConfig.weekday_day_doctors;
  $("cfg-wd-night").value = currentConfig.weekday_night_doctors;
  $("cfg-we-day").value = currentConfig.weekend_day_doctors;
  $("cfg-we-night").value = currentConfig.weekend_night_doctors;
  $("cfg-max-one").checked = !!currentConfig.max_one_shift_per_day;
  $("cfg-forbid-dan").checked = !!currentConfig.forbid_day_after_night;

  $("exec-workers").value = currentConfig.worker_count || 4;
  $("exec-mode").value = currentConfig.search_mode || "LIMIT";
  updateExecModeParam();

  renderQuals();
  renderPairs();
  renderDoctorList();
  renderDoctorEditor();
}

function updateExecModeParam() {
  const mode = $("exec-mode").value;
  const paramInput = $("exec-param");
  const label = $("exec-param-label");
  if (mode === "UNLIMITED") {
    paramInput.disabled = true;
    label.firstChild.textContent = "Parametr (neaktivní): ";
  } else if (mode === "TIMEOUT") {
    paramInput.disabled = false;
    paramInput.value = currentConfig ? currentConfig.timeout_seconds : 10;
    label.firstChild.textContent = "Timeout X (s): ";
  } else {
    paramInput.disabled = false;
    paramInput.value = currentConfig ? currentConfig.solution_limit : 10;
    label.firstChild.textContent = "Limit N: ";
  }
}

function syncFormToConfig() {
  currentConfig.hospital_name = $("cfg-hospital-name").value.trim() || "Nemocniční oddělení";
  currentConfig.days_count = Math.max(1, Math.min(90, parseInt($("cfg-days-count").value, 10) || 7));
  currentConfig.start_weekday = parseInt($("cfg-start-weekday").value, 10) || 0;
  currentConfig.weekday_day_doctors = Math.max(0, parseInt($("cfg-wd-day").value, 10) || 0);
  currentConfig.weekday_night_doctors = Math.max(0, parseInt($("cfg-wd-night").value, 10) || 0);
  currentConfig.weekend_day_doctors = Math.max(0, parseInt($("cfg-we-day").value, 10) || 0);
  currentConfig.weekend_night_doctors = Math.max(0, parseInt($("cfg-we-night").value, 10) || 0);
  currentConfig.max_one_shift_per_day = $("cfg-max-one").checked;
  currentConfig.forbid_day_after_night = $("cfg-forbid-dan").checked;
  currentConfig.worker_count = Math.max(1, Math.min(32, parseInt($("exec-workers").value, 10) || 4));
  currentConfig.search_mode = $("exec-mode").value;
  if (currentConfig.search_mode === "TIMEOUT") {
    currentConfig.timeout_seconds = Math.max(0.1, parseFloat($("exec-param").value) || 10.0);
  } else if (currentConfig.search_mode === "LIMIT") {
    currentConfig.solution_limit = Math.max(1, parseInt($("exec-param").value, 10) || 10);
  }
  syncDoctorEditorToConfig();
  ensureDoctorGrids();
}

function parseNullableInt(val) {
  const s = String(val ?? "").trim();
  if (s === "") return null;
  const n = parseInt(s, 10);
  return Number.isNaN(n) ? null : n;
}

function syncDoctorEditorToConfig() {
  const doc = currentConfig.doctors[selectedDoctorIdx];
  if (!doc) return;
  doc.name = $("doc-name").value.trim() || doc.name;
  doc.qualifications = $("doc-quals").value.split(",").map(s => s.trim()).filter(Boolean);
  doc.min_shifts_total = Math.max(0, parseInt($("doc-min-tot").value, 10) || 0);
  doc.max_shifts_total = parseNullableInt($("doc-max-tot").value);
  doc.min_shifts_per_week = Math.max(0, parseInt($("doc-min-wk").value, 10) || 0);
  doc.max_shifts_per_week = parseNullableInt($("doc-max-wk").value);
  doc.min_day_shifts_per_week = Math.max(0, parseInt($("doc-min-dw").value, 10) || 0);
  doc.min_night_shifts_per_week = Math.max(0, parseInt($("doc-min-nw").value, 10) || 0);
  doc.max_consecutive_days = parseNullableInt($("doc-max-cd").value);
  doc.max_consecutive_nights = parseNullableInt($("doc-max-cn").value);
}

function renderQuals() {
  const box = $("qual-list");
  box.innerHTML = "";
  (currentConfig.qualification_requirements || []).forEach((q, idx) => {
    const el = document.createElement("span");
    el.className = "chip";
    el.innerHTML = `${escapeHtml(q.qualification)} (min ${q.min_count}, ${q.shift_scope}) <button data-idx="${idx}">&times;</button>`;
    el.querySelector("button").onclick = () => {
      currentConfig.qualification_requirements.splice(idx, 1);
      renderQuals();
    };
    box.appendChild(el);
  });
}

function renderPairs() {
  const box = $("pair-list");
  box.innerHTML = "";
  (currentConfig.pair_rules || []).forEach((r, idx) => {
    const label = r.rule_type === "NEVER_TOGETHER" ? "nesmí s" : "musí s jedním z";
    const el = document.createElement("span");
    el.className = "chip";
    el.innerHTML = `${escapeHtml(r.doctor_a)} ${label} [${escapeHtml((r.target_doctors || []).join(", "))}] (${r.day_scope}) <button data-idx="${idx}">&times;</button>`;
    el.querySelector("button").onclick = () => {
      currentConfig.pair_rules.splice(idx, 1);
      renderPairs();
    };
    box.appendChild(el);
  });
}

function renderDoctorList() {
  const ul = $("doctor-list");
  ul.innerHTML = "";
  if (selectedDoctorIdx >= currentConfig.doctors.length) {
    selectedDoctorIdx = Math.max(0, currentConfig.doctors.length - 1);
  }
  currentConfig.doctors.forEach((doc, idx) => {
    const li = document.createElement("li");
    li.textContent = doc.name;
    if (idx === selectedDoctorIdx) li.classList.add("selected");
    li.onclick = () => {
      syncDoctorEditorToConfig();
      selectedDoctorIdx = idx;
      renderDoctorList();
      renderDoctorEditor();
    };
    ul.appendChild(li);
  });
}

function renderDoctorEditor() {
  const doc = currentConfig.doctors[selectedDoctorIdx];
  const ed = $("doctor-editor");
  if (!doc) {
    ed.classList.add("hidden");
    return;
  }
  ed.classList.remove("hidden");
  $("doc-name").value = doc.name || "";
  $("doc-quals").value = (doc.qualifications || []).join(", ");
  $("doc-min-tot").value = doc.min_shifts_total ?? 0;
  $("doc-max-tot").value = doc.max_shifts_total ?? "";
  $("doc-min-wk").value = doc.min_shifts_per_week ?? 0;
  $("doc-max-wk").value = doc.max_shifts_per_week ?? "";
  $("doc-min-dw").value = doc.min_day_shifts_per_week ?? 0;
  $("doc-min-nw").value = doc.min_night_shifts_per_week ?? 0;
  $("doc-max-cd").value = doc.max_consecutive_days ?? "";
  $("doc-max-cn").value = doc.max_consecutive_nights ?? "";
  renderDoctorGrid();
}

function renderDoctorGrid() {
  const doc = currentConfig.doctors[selectedDoctorIdx];
  if (!doc) return;
  const tbl = $("doc-grid-table");
  const startWd = parseInt($("cfg-start-weekday").value, 10) || 0;
  let html = "<thead><tr><th>Den</th><th>Denní</th><th>Noční</th></tr></thead><tbody>";
  for (let i = 0; i < currentConfig.days_count; i++) {
    const wd = (startWd + i) % 7;
    const slot = doc.schedule_grid[i] || { DAY: "AVAILABLE", NIGHT: "AVAILABLE" };
    html += `<tr class="${wd >= 5 ? "weekend" : ""}">
      <td>Den ${i + 1} (${WEEKDAYS[wd]})</td>
      <td><button class="slot-btn ${slot.DAY}" data-day="${i}" data-shift="DAY">${STATE_LABELS[slot.DAY]}</button></td>
      <td><button class="slot-btn ${slot.NIGHT}" data-day="${i}" data-shift="NIGHT">${STATE_LABELS[slot.NIGHT]}</button></td>
    </tr>`;
  }
  html += "</tbody>";
  tbl.innerHTML = html;
  tbl.querySelectorAll(".slot-btn").forEach(btn => {
    btn.onclick = () => {
      const d = parseInt(btn.dataset.day, 10);
      const s = btn.dataset.shift;
      const cur = doc.schedule_grid[d][s];
      doc.schedule_grid[d][s] = STATE_CYCLE[cur] || "AVAILABLE";
      renderDoctorGrid();
    };
  });
}

async function refreshProfiles() {
  const names = await apiJson("/api/profiles");
  const sel = $("saved-profiles-select");
  sel.innerHTML = names.length
    ? names.map(n => `<option value="${escapeHtml(n)}">${escapeHtml(n)}</option>`).join("")
    : `<option value="">(žádné uložené profily)</option>`;
}

async function refreshStatus() {
  const st = await apiJson("/api/solver/status");
  const label = ENGINE_LABELS[st.state] || st.state;
  $("global-status-pill").textContent = label;
  $("m-state").textContent = label;
  $("m-elapsed").textContent = `${st.elapsed_seconds.toFixed(2)} s`;
  $("m-found").textContent = String(st.found_count);
  $("m-branches").textContent = String(st.explored_branches);
  $("m-tasks").textContent = `${st.completed_tasks} / ${st.total_tasks}`;
  $("m-log").textContent = st.log_file_path ? st.log_file_path.split(/[\\/]/).pop() : "-";

  const tbody = $("workers-tbody");
  tbody.innerHTML = (st.worker_statuses || []).map(w => `
    <tr>
      <td>${w.worker_id}</td>
      <td>${w.thread_id}</td>
      <td>${escapeHtml(w.state)}</td>
      <td>${w.task_id >= 0 ? w.task_id : "-"}</td>
      <td>${w.explored_branches}</td>
      <td>${w.found_count}</td>
    </tr>`).join("");

  const running = st.state === "RUNNING";
  const paused = st.state === "PAUSED";
  $("btn-start").disabled = running || paused;
  $("btn-pause").disabled = !running;
  $("btn-resume").disabled = !paused;
  $("btn-stop").disabled = !(running || paused);

  if (running || paused) {
    if (!pollTimer) pollTimer = setTimeout(pollLoop, 200);
  } else {
    clearTimeout(pollTimer);
    pollTimer = null;
  }
  return st;
}

async function pollLoop() {
  pollTimer = null;
  const st = await refreshStatus();
  if (st.state !== "RUNNING" && st.state !== "PAUSED") {
    loadResults();
  }
}

async function loadResults() {
  const data = await apiJson("/api/solver/results");
  cachedResults = data.results || [];
  cachedResultsConfig = data.config || currentConfig;
  cachedTotalFound = data.total_found_count || cachedResults.length;
  if (currentResultIdx >= cachedResults.length) currentResultIdx = 0;
  renderCurrentResult();
}

function renderCurrentResult() {
  const calTbody = $("res-calendar-tbody");
  const wkTbody = $("res-workload-tbody");
  if (!cachedResults.length) {
    $("res-nav-label").textContent = cachedTotalFound > 0 ? `Nalezeno celkem: ${cachedTotalFound}` : "Rozpis 0 z 0";
    $("res-score-label").textContent = "Skóre preferencí: -";
    calTbody.innerHTML = "";
    wkTbody.innerHTML = "";
    return;
  }

  const res = cachedResults[currentResultIdx];
  $("res-nav-label").textContent = cachedTotalFound > cachedResults.length
    ? `Rozpis ${currentResultIdx + 1} z ${cachedResults.length} uložených (celkem: ${cachedTotalFound})`
    : `Rozpis ${currentResultIdx + 1} z ${cachedResults.length}`;
  $("res-score-label").textContent = `Skóre preferencí: ${res.preference_score}`;

  const startWd = cachedResultsConfig ? (cachedResultsConfig.start_weekday || 0) : 0;
  calTbody.innerHTML = res.assignments.map((a, i) => {
    const wd = (startWd + i) % 7;
    return `<tr class="${wd >= 5 ? "weekend" : ""}">
      <td>Den ${i + 1}</td>
      <td>${WEEKDAYS[wd]}</td>
      <td>${escapeHtml((a.DAY || []).join(", ") || "-")}</td>
      <td>${escapeHtml((a.NIGHT || []).join(", ") || "-")}</td>
    </tr>`;
  }).join("");

  const docs = cachedResultsConfig ? (cachedResultsConfig.doctors || []) : [];
  wkTbody.innerHTML = docs.map(doc => {
    const c = (res.doctor_counts && res.doctor_counts[doc.name]) || { DAY: 0, NIGHT: 0, TOTAL: 0 };
    return `<tr>
      <td>${escapeHtml(doc.name)}</td>
      <td>${escapeHtml((doc.qualifications || []).join(", ") || "-")}</td>
      <td>${c.DAY}</td>
      <td>${c.NIGHT}</td>
      <td><strong>${c.TOTAL}</strong></td>
    </tr>`;
  }).join("");
}

async function refreshLogList() {
  const files = await apiJson("/api/logs");
  const sel = $("log-select");
  sel.innerHTML = files.length
    ? files.map(f => `<option value="${escapeHtml(f)}">${escapeHtml(f)}</option>`).join("")
    : `<option value="">(žádné logy)</option>`;
  if (files.length) analyzeSelectedLog();
}

async function analyzeSelectedLog() {
  const file = $("log-select").value;
  if (!file) return;
  const a = await apiJson(`/api/logs/${encodeURIComponent(file)}`);
  const banner = $("log-banner");
  banner.classList.remove("hidden", "ok", "error");
  if (a.is_crash_suspected) {
    banner.classList.add("error");
    banner.innerHTML = `<strong>Podezření na přerušení / pád!</strong> Stav: ${a.run_status} | Přerušené úlohy: [${a.interrupted_tasks.join(", ")}] | Poškozené řádky: ${a.malformed_lines}`;
  } else {
    banner.classList.add("ok");
    banner.innerHTML = `<strong>Konzistentní běh (${a.run_status})</strong> | Platné události: ${a.valid_events_count} | Zalogované vzorky: ${a.total_solutions_found}`;
  }

  $("log-workers-tbody").innerHTML = (a.workers || []).map(w => `
    <tr>
      <td>${escapeHtml(w.actor)}</td>
      <td>${w.tasks_claimed}</td>
      <td>${w.tasks_finished}</td>
      <td>${w.solutions_found}</td>
      <td>${w.pauses}</td>
      <td>${w.exited ? "Ano" : "Ne"}</td>
    </tr>`).join("");

  const recent = (a.events || []).slice(-200).reverse();
  $("log-events-tbody").innerHTML = recent.map(e => `
    <tr>
      <td>${escapeHtml(e.timestamp)}</td>
      <td>${escapeHtml(e.actor)}</td>
      <td>${escapeHtml(e.event_type)}</td>
      <td><code>${escapeHtml(JSON.stringify(e.details || {}))}</code></td>
    </tr>`).join("");
}

async function init() {
  document.querySelectorAll(".tab-btn").forEach(btn => btn.onclick = () => switchTab(btn.dataset.tab));

  const scenarios = await apiJson("/api/scenarios");
  $("scenario-select").innerHTML = scenarios.map(s => `<option value="${escapeHtml(s.id)}">${escapeHtml(s.label)}</option>`).join("");

  const initial = await apiJson("/api/config");
  currentConfig = initial.config;
  renderConfig();
  renderWarnings("setup-warnings", initial.warnings);
  await refreshProfiles();
  await refreshStatus();

  $("btn-load-scenario").onclick = async () => {
    const id = $("scenario-select").value;
    const data = await apiJson(`/api/scenarios/${encodeURIComponent(id)}`);
    currentConfig = data.config;
    selectedDoctorIdx = 0;
    renderConfig();
    renderWarnings("setup-warnings", data.warnings);
  };

  $("cfg-days-count").onchange = () => { syncFormToConfig(); renderDoctorGrid(); };
  $("cfg-start-weekday").onchange = () => { syncFormToConfig(); renderDoctorGrid(); };
  $("exec-mode").onchange = updateExecModeParam;

  $("btn-validate").onclick = async () => {
    syncFormToConfig();
    const data = await apiJson("/api/validate", { method: "POST", body: JSON.stringify(currentConfig) });
    renderWarnings("setup-warnings", data.warnings);
  };

  $("btn-goto-run").onclick = () => {
    syncFormToConfig();
    switchTab("execution");
  };

  $("btn-download-config").onclick = () => {
    syncFormToConfig();
    const blob = new Blob([JSON.stringify(currentConfig, null, 2)], { type: "application/json" });
    const a = document.createElement("a");
    a.href = URL.createObjectURL(blob);
    a.download = "hospital_config.json";
    a.click();
  };

  $("json-file-input").onchange = async (ev) => {
    const file = ev.target.files[0];
    if (!file) return;
    const text = await file.text();
    const data = await apiJson("/api/validate", { method: "POST", body: text });
    currentConfig = data.config;
    selectedDoctorIdx = 0;
    renderConfig();
    renderWarnings("setup-warnings", data.warnings);
  };

  $("btn-add-qual").onclick = () => {
    const name = $("new-qual-name").value.trim();
    if (!name) return;
    currentConfig.qualification_requirements.push({
      qualification: name,
      min_count: Math.max(1, parseInt($("new-qual-min").value, 10) || 1),
      shift_scope: $("new-qual-scope").value,
    });
    $("new-qual-name").value = "";
    renderQuals();
  };

  $("btn-add-pair").onclick = () => {
    const a = $("new-pair-a").value.trim();
    const targets = $("new-pair-targets").value.split(",").map(s => s.trim()).filter(Boolean);
    if (!a || !targets.length) return;
    currentConfig.pair_rules.push({
      rule_type: $("new-pair-type").value,
      doctor_a: a,
      target_doctors: targets,
      day_scope: $("new-pair-scope").value,
    });
    $("new-pair-a").value = "";
    $("new-pair-targets").value = "";
    renderPairs();
  };

  $("btn-add-doctor").onclick = () => {
    syncDoctorEditorToConfig();
    const grid = Array.from({ length: currentConfig.days_count }, () => ({ DAY: "AVAILABLE", NIGHT: "AVAILABLE" }));
    currentConfig.doctors.push({
      name: `Lékař ${currentConfig.doctors.length + 1}`,
      qualifications: [],
      min_shifts_total: 0,
      max_shifts_total: null,
      min_shifts_per_week: 0,
      max_shifts_per_week: null,
      min_day_shifts_per_week: 0,
      min_night_shifts_per_week: 0,
      max_consecutive_days: null,
      max_consecutive_nights: null,
      schedule_grid: grid,
    });
    selectedDoctorIdx = currentConfig.doctors.length - 1;
    renderDoctorList();
    renderDoctorEditor();
  };

  $("btn-remove-doctor").onclick = () => {
    if (!currentConfig.doctors.length) return;
    currentConfig.doctors.splice(selectedDoctorIdx, 1);
    selectedDoctorIdx = Math.max(0, selectedDoctorIdx - 1);
    renderDoctorList();
    renderDoctorEditor();
  };

  $("btn-preset-all").onclick = () => {
    const doc = currentConfig.doctors[selectedDoctorIdx];
    if (!doc) return;
    doc.schedule_grid.forEach(s => { s.DAY = "AVAILABLE"; s.NIGHT = "AVAILABLE"; });
    renderDoctorGrid();
  };
  $("btn-preset-day").onclick = () => {
    const doc = currentConfig.doctors[selectedDoctorIdx];
    if (!doc) return;
    doc.schedule_grid.forEach(s => { s.DAY = "AVAILABLE"; s.NIGHT = "UNAVAILABLE"; });
    renderDoctorGrid();
  };
  $("btn-preset-night").onclick = () => {
    const doc = currentConfig.doctors[selectedDoctorIdx];
    if (!doc) return;
    doc.schedule_grid.forEach(s => { s.DAY = "UNAVAILABLE"; s.NIGHT = "AVAILABLE"; });
    renderDoctorGrid();
  };
  $("btn-preset-noweekend").onclick = () => {
    const doc = currentConfig.doctors[selectedDoctorIdx];
    if (!doc) return;
    const startWd = parseInt($("cfg-start-weekday").value, 10) || 0;
    doc.schedule_grid.forEach((s, i) => {
      if ((startWd + i) % 7 >= 5) { s.DAY = "UNAVAILABLE"; s.NIGHT = "UNAVAILABLE"; }
    });
    renderDoctorGrid();
  };

  $("btn-save-profiles").onclick = async () => {
    syncFormToConfig();
    await apiJson("/api/profiles/save-all", { method: "POST", body: JSON.stringify(currentConfig) });
    await refreshProfiles();
  };

  $("btn-load-profile").onclick = async () => {
    const name = $("saved-profiles-select").value;
    if (!name) return;
    syncFormToConfig();
    const doc = await apiJson(`/api/profiles/load?name=${encodeURIComponent(name)}&days_count=${currentConfig.days_count}&start_weekday=${currentConfig.start_weekday}`);
    const existing = currentConfig.doctors.findIndex(d => d.name === doc.name);
    if (existing >= 0) {
      currentConfig.doctors[existing] = doc;
      selectedDoctorIdx = existing;
    } else {
      currentConfig.doctors.push(doc);
      selectedDoctorIdx = currentConfig.doctors.length - 1;
    }
    renderDoctorList();
    renderDoctorEditor();
  };

  $("btn-start").onclick = async () => {
    syncFormToConfig();
    const autoRem = $("chk-auto-remember").checked ? "true" : "false";
    const data = await apiJson(`/api/solver/start?auto_remember=${autoRem}`, { method: "POST", body: JSON.stringify(currentConfig) });
    renderWarnings("exec-warnings", data.warnings);
    await refreshProfiles();
    await refreshStatus();
  };
  $("btn-restart").onclick = async () => {
    syncFormToConfig();
    const autoRem = $("chk-auto-remember").checked ? "true" : "false";
    const data = await apiJson(`/api/solver/restart?auto_remember=${autoRem}`, { method: "POST", body: JSON.stringify(currentConfig) });
    renderWarnings("exec-warnings", data.warnings);
    await refreshStatus();
  };
  $("btn-pause").onclick = async () => { await apiJson("/api/solver/pause", { method: "POST" }); await refreshStatus(); };
  $("btn-resume").onclick = async () => { await apiJson("/api/solver/resume", { method: "POST" }); await refreshStatus(); };
  $("btn-stop").onclick = async () => { await apiJson("/api/solver/stop", { method: "POST" }); await refreshStatus(); };

  $("btn-res-first").onclick = () => { currentResultIdx = 0; renderCurrentResult(); };
  $("btn-res-prev").onclick = () => { if (currentResultIdx > 0) { currentResultIdx--; renderCurrentResult(); } };
  $("btn-res-next").onclick = () => { if (currentResultIdx < cachedResults.length - 1) { currentResultIdx++; renderCurrentResult(); } };
  $("btn-res-last").onclick = () => { if (cachedResults.length) { currentResultIdx = cachedResults.length - 1; renderCurrentResult(); } };
  $("btn-res-refresh").onclick = loadResults;

  $("btn-refresh-logs").onclick = refreshLogList;
  $("btn-analyze-log").onclick = analyzeSelectedLog;
}

init().catch(err => console.error("Init error:", err));
