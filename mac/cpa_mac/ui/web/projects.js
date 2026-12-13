function applyAdminKey(result) {
  const item = state && state.projects && state.projects.plus;
  if (!item || result.directory !== item.directory) return false;
  const directoryInput = document.getElementById("dir-plus");
  if (directoryInput && directoryInput.value.trim() !== item.directory.trim()) return false;
  item.admin_key = result.admin_key || "";
  item.admin_key_note = result.admin_key_note || "";
  const input = document.getElementById("plus-admin-key");
  const copy = document.getElementById("plus-copy-key");
  const note = document.getElementById("plus-key-note");
  if (input) input.value = item.admin_key;
  if (copy) { copy.dataset.copyKey = item.admin_key; setButtonDisabled(copy, !item.admin_key); }
  if (note) note.textContent = item.admin_key_note;
  return true;
}

async function refreshAdminKey(manual = false) {
  if (closing || updatingManager || !state || !state.projects.plus || adminKeyRefreshing || adminKeySaving) return;
  const directory = state.projects.plus.directory;
  const generation = adminKeyGeneration;
  adminKeyRefreshing = true;
  try {
    const result = await api("/api/project/plus/read-key");
    if (generation !== adminKeyGeneration) return;
    if (applyAdminKey(result) && manual) {
      logLine(result.admin_key ? "管理员 Key 已重新读取。" : result.admin_key_note);
      if (!result.admin_key) await showMessage(result.admin_key_note || "未找到明文 Key，请录入已有 Key；不会自动重置凭据。");
    }
  } catch (error) {
    if (generation !== adminKeyGeneration) return;
    applyAdminKey({directory, admin_key: "", admin_key_note: "读取 Key 失败：" + error.message});
    if (manual) showMessage("读取 Key 失败：" + error.message);
  } finally {
    adminKeyRefreshing = false;
  }
}

const PROJECT_CHECK_INTERVAL_MS = 12 * 60 * 60 * 1000;

function getProjectLastCheckTime(key) {
  let ts = 0;
  if (state && state.projects && state.projects[key]) {
    const val = Number(state.projects[key].last_check);
    if (!isNaN(val) && val > 0) {
      ts = val > 1e11 ? val : val * 1000;
    }
  }
  if (!ts && typeof localStorage !== "undefined") {
    try {
      const localVal = Number(localStorage.getItem("cpa_last_check_" + key));
      if (!isNaN(localVal) && localVal > 0) {
        ts = localVal > 1e11 ? localVal : localVal * 1000;
      }
    } catch (_) {}
  }
  return ts;
}

function recordProjectCheckTime(key, timestamp = Date.now()) {
  const sec = Math.floor(timestamp / 1000);
  if (state && state.projects && state.projects[key]) {
    state.projects[key].last_check = sec;
  }
  if (typeof localStorage !== "undefined") {
    try {
      localStorage.setItem("cpa_last_check_" + key, String(sec));
    } catch (_) {}
  }
}

let autoCheckRunning = false;
async function autoCheckProjectsIfNeeded() {
  if (autoCheckRunning) return;
  autoCheckRunning = true;
  try {
    for (const key of ["cli", "plus"]) {
      if (closing || updatingManager) return;
      const project = state?.projects?.[key];
      if (!project || !visibleTabs().includes(key)) continue;
      const lastCheck = getProjectLastCheckTime(key);
      const now = Date.now();
      if (!lastCheck || (now - lastCheck >= PROJECT_CHECK_INTERVAL_MS)) {
        try {
          const title = project.title || key;
          logLine(`[自动检查] 距上次检查最新版已超过 12 小时，正在检查 ${title} 最新版本…`);
          const checkBtn = typeof document.querySelector === "function"
            ? document.querySelector(`button[data-project="${key}"][data-action="check"]`)
            : null;
          const runCheck = async () => {
            const data = await api(`/api/project/${key}/check`, {force: true});
            if (data && data.job_id) {
              if (!await poll(data.job_id)) return;
            } else {
              await refresh();
            }
            recordProjectCheckTime(key, Date.now());
          };
          if (checkBtn) {
            await withBusyButton(checkBtn, runCheck);
          } else {
            await runCheck();
          }
        } catch (err) {
          logLine(`[自动检查] 检查 ${project.title || key} 失败：${err.message || String(err)}`);
        }
      }
    }
  } finally {
    autoCheckRunning = false;
  }
}
