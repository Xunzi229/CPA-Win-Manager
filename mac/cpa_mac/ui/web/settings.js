let settingsDirty = false;
let settingsRevision = 0;
let settingsPending = null;
let featureOrder = TAB_KEYS;

function updateFeatureOrder(order) {
  featureOrder = order;
  applyTabOrder("feature-options", order);
  order.forEach((key, index) => {
    document.getElementById(`tab-up-${key}`).disabled = index === 0;
    document.getElementById(`tab-down-${key}`).disabled = index === order.length - 1;
  });
}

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
    tab_order: featureOrder,
    visible_tabs: featureOrder.filter(tab => document.getElementById(`tab-visible-${tab}`).checked)
  };
}

function markSettingsDirty() {
  settingsDirty = true;
  settingsRevision++;
  document.getElementById("github-mirror").ariaInvalid = "false";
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
        if (error.message.includes("反代地址")) document.getElementById("github-mirror").ariaInvalid = "true";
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
  const tabs = [...document.querySelectorAll(".settings-tabs button")];
  const scroller = document.getElementById("settings-scroll");
  const sections = tabs.map(tab => document.getElementById(tab.getAttribute("aria-controls")));
  let scrollTarget = null;
  function markGroup(index) {
    tabs.forEach((tab, i) => {
      tab.setAttribute("aria-selected", String(i === index));
      tab.tabIndex = i === index ? 0 : -1;
    });
  }
  function selectGroup(index, smooth = true) {
    markGroup(index);
    tabs[index].focus();
    const top = sections[index].offsetTop;
    scrollTarget = smooth && Math.abs(scroller.scrollTop - top) > 1 ? top : null;
    scroller.style.scrollBehavior = smooth ? "" : "auto";
    scroller.scrollTop = top;
  }
  scroller.addEventListener("scroll", () => {
    // Keeps the clicked tab selected while the animation passes other sections.
    if (scrollTarget !== null && Math.abs(scroller.scrollTop - scrollTarget) > 1) return;
    scrollTarget = null;
    const line = scroller.scrollTop + scroller.clientHeight / 3;
    let current = 0;
    while (current + 1 < sections.length && sections[current + 1].offsetTop <= line) current++;
    markGroup(current);
  });
  for (const name of ["wheel", "pointerdown", "keydown"]) {
    scroller.addEventListener(name, () => { scrollTarget = null; }, {passive: true});
  }
  tabs.forEach((tab, index) => {
    tab.addEventListener("click", () => selectGroup(index));
    tab.addEventListener("keydown", event => {
      let next;
      switch (event.key) {
        case "ArrowLeft": next = (index + tabs.length - 1) % tabs.length; break;
        case "ArrowRight": next = (index + 1) % tabs.length; break;
        case "Home": next = 0; break;
        case "End": next = tabs.length - 1; break;
        default: return;
      }
      event.preventDefault();
      selectGroup(next);
    });
  });

  const revert = document.getElementById("settings-revert");
  revert.addEventListener("click", () => {
    if (settingsPending || !state) return;
    settingsRevision++;
    settingsDirty = false;
    document.getElementById("github-mirror").ariaInvalid = "false";
    revert.classList.add("hidden");
    document.getElementById("auto-save-indicator").textContent = "已恢复已保存的设置";
    render();
  });
  document.getElementById("settings-toggle").addEventListener("click", () => {
    if (closing || updatingManager) return;
    document.getElementById("settings-modal").classList.remove("hidden");
    selectGroup(0, false);
  });
  for (const id of ["settings-close-x", "settings-done-btn"]) {
    onBusyClick(document.getElementById(id), async () => {
      if ((!settingsDirty && !settingsPending) || await flushSettings()) {
        document.getElementById("settings-modal").classList.add("hidden");
        document.getElementById("settings-toggle").focus();
      } else if (document.getElementById("github-mirror").ariaInvalid === "true") {
        selectGroup(0, false);
        document.getElementById("github-mirror").focus();
      }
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
    for (const [direction, step] of [["up", -1], ["down", 1]]) {
      const button = document.getElementById(`tab-${direction}-${tab}`);
      button.addEventListener("click", () => {
        if (button.disabled) return;
        const order = featureOrder.slice();
        const index = order.indexOf(tab);
        const next = index + step;
        [order[index], order[next]] = [order[next], order[index]];
        updateFeatureOrder(order);
        if (!button.disabled) button.focus();
        return autoSaveSettings();
      });
    }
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
