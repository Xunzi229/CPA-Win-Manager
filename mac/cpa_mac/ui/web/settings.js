let settingsDirty = false;
let settingsRevision = 0;
let settingsPending = null;

function settingsSnapshot() {
  const workers = Math.max(1, Math.min(16, parseInt(document.getElementById("download-workers").value, 10) || 1));
  document.getElementById("download-workers").value = workers;
  return {
    proxy_enabled: document.getElementById("proxy-enabled").checked,
    proxy: document.getElementById("proxy-url").value.trim(),
    github_mirror: document.getElementById("github-mirror").value.trim(),
    mirror_use_proxy: document.getElementById("mirror-use-proxy").checked,
    download_directory: document.getElementById("download-dir").value.trim(),
    download_workers: workers,
    prerelease: document.getElementById("prerelease-enabled").checked,
    visible_tabs: TAB_KEYS.filter(tab => document.getElementById(`tab-visible-${tab}`).checked)
  };
}

function markSettingsDirty() {
  settingsDirty = true;
  settingsRevision++;
  document.getElementById("auto-save-indicator").textContent = "尚未保存";
}

function autoSaveSettings() {
  markSettingsDirty();
  const revision = settingsRevision;
  const draft = settingsSnapshot();
  const save = async () => {
    if (revision !== settingsRevision) return true;
    try {
      const saved = await api("/api/settings", draft);
      if (revision !== settingsRevision) return true;
      if (state?.prerelease !== draft.prerelease) {
        for (const cache of [inlineReleases, inlineAssets, inlineFailedAt]) {
          Object.keys(cache).forEach(key => delete cache[key]);
        }
        releaseGeneration++;
        resetManagerRelease();
      }
      settingsDirty = false;
      document.getElementById("settings-revert").classList.add("hidden");
      const indicator = document.getElementById("auto-save-indicator");
      indicator.textContent = "已自动保存";
      indicator.style.opacity = "1";
      if (saved?.projects) publishState(saved);
      else {
        if (state) publishState({...state, ...draft});
        await refresh();
      }
      return true;
    } catch (error) {
      if (revision === settingsRevision) {
        document.getElementById("auto-save-indicator").textContent = "保存失败，点击完成重试";
        if (state) document.getElementById("settings-revert").classList.remove("hidden");
        reportFailure("保存设置失败", error);
      }
      return false;
    }
  };
  const pending = settingsPending ? settingsPending.then(save) : save();
  settingsPending = pending;
  return pending.finally(() => { if (settingsPending === pending) settingsPending = null; });
}

async function flushSettings() {
  while (settingsPending || settingsDirty) {
    if (!settingsPending) autoSaveSettings();
    const pending = settingsPending;
    const saved = await pending;
    if (!saved && (!settingsPending || settingsPending === pending)) return false;
  }
  return !settingsDirty;
}

function bindSettings() {
  const revert = document.getElementById("settings-revert");
  revert.addEventListener("click", () => {
    if (settingsPending || !state) return;
    settingsRevision++;
    settingsDirty = false;
    revert.classList.add("hidden");
    document.getElementById("auto-save-indicator").textContent = "已恢复已保存的设置";
    render();
  });
  document.getElementById("settings-toggle").addEventListener("click", () => {
    if (closing || updatingManager) return;
    document.getElementById("settings-modal").classList.remove("hidden");
  });
  for (const id of ["settings-close-x", "settings-done-btn"]) {
    onBusyClick(document.getElementById(id), async () => {
      if ((!settingsDirty && !settingsPending) || await flushSettings()) document.getElementById("settings-modal").classList.add("hidden");
    });
  }
  for (const id of ["proxy-url", "github-mirror", "download-dir", "download-workers"]) {
    document.getElementById(id).addEventListener("input", markSettingsDirty);
  }
  document.getElementById("proxy-enabled").addEventListener("change", autoSaveSettings);
  document.getElementById("proxy-url").addEventListener("change", autoSaveSettings);
  document.getElementById("github-source").addEventListener("change", () => {
    const source = document.getElementById("github-source").value;
    const input = document.getElementById("github-mirror");
    input.disabled = source !== "custom";
    if (source === "custom") { input.focus(); return; }
    input.value = source;
    return autoSaveSettings();
  });
  document.getElementById("github-mirror").addEventListener("change", autoSaveSettings);
  document.getElementById("mirror-use-proxy").addEventListener("change", autoSaveSettings);
  document.getElementById("prerelease-enabled").addEventListener("change", autoSaveSettings);
  document.getElementById("download-dir").addEventListener("change", autoSaveSettings);
  TAB_KEYS.forEach(tab => {
    const box = document.getElementById(`tab-visible-${tab}`);
    box.addEventListener("change", () => {
      if (!TAB_KEYS.some(key => document.getElementById(`tab-visible-${key}`).checked)) {
        box.checked = true;
        showMessage("至少保留一个功能页面。", "warning");
        return;
      }
      return autoSaveSettings();
    });
  });

  onBusyClick(document.getElementById("workers-minus"), () => {
    let val = parseInt(document.getElementById("download-workers").value, 10) || DEFAULT_WORKERS;
    if (val > 1) val--;
    document.getElementById("download-workers").value = val;
    return autoSaveSettings();
  });
  onBusyClick(document.getElementById("workers-plus"), () => {
    let val = parseInt(document.getElementById("download-workers").value, 10) || DEFAULT_WORKERS;
    if (val < 16) val++;
    document.getElementById("download-workers").value = val;
    return autoSaveSettings();
  });
  document.getElementById("download-workers").addEventListener("change", autoSaveSettings);

  document.querySelectorAll(".quick-pill").forEach(pill => {
    onBusyClick(pill, () => {
      document.getElementById("download-workers").value = pill.dataset.workers;
      return autoSaveSettings();
    });
  });

  onBusyClick(document.getElementById("browse-download"), async () => {
    try {
      const res = await api("/api/choose-directory");
      if (res.path) {
        document.getElementById("download-dir").value = res.path;
        await autoSaveSettings();
      }
    } catch (error) { reportFailure("选择目录失败", error); }
  });
  onBusyClick(document.getElementById("check-manager-update"), () => checkManagerUpdate(true));
}
