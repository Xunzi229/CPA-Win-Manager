const TAB_KEYS = ["portable", "package", "cli", "plus"];
const DEFAULT_VISIBLE_TABS = ["portable", "package"];

function visibleTabs() {
  const order = state?.tab_order || TAB_KEYS;
  const saved = Array.isArray(state?.visible_tabs) ? order.filter(key => state.visible_tabs.includes(key)) : [];
  return saved.length ? saved : order.filter(key => DEFAULT_VISIBLE_TABS.includes(key));
}

function applyTabOrder(id, order) {
  const list = document.getElementById(id);
  const rows = [...list.children];
  order.forEach((key, index) => {
    const row = rows.find(item => item.dataset.tab === key);
    if (row !== list.children[index]) list.insertBefore(row, list.children[index]);
  });
}

function selectTab(key, refreshState = true) {
  document.querySelectorAll(".main-tabs button").forEach(b => {
    const isActive = b.dataset.tab === key;
    b.classList.toggle("active", isActive);
    b.setAttribute?.("aria-selected", isActive ? "true" : "false");
  });
  activeTab = key;
  syncTaskControls();
  TAB_KEYS.forEach(tab => document.getElementById(`panel-${tab}`).classList.toggle("hidden", activeTab !== tab));
  if (activeTab === "plus" && usesNativeBridge) refreshAdminKey();
  if (!refreshState) return;
  if (activeTab === "package") triggerAutoRefresh(true);
  if (activeTab === "cli" && (state?.projects?.cli?.port_info || state?.projects?.cli?.is_running)) {
    triggerAutoRefresh(true);
  }
}

function applyVisibleTabs() {
  const visible = visibleTabs();
  const order = state.tab_order || TAB_KEYS;
  applyTabOrder("main-tabs", order);
  if (!settingsDirty) updateFeatureOrder(order);
  const singleTab = visible.length <= 1;
  document.getElementById("workspace-shell")?.classList.toggle("single-tab", singleTab);
  document.getElementById("nav-wrap")?.classList.toggle("hidden", singleTab);
  document.querySelectorAll(".main-tabs button").forEach(b => b.classList.toggle("hidden", !visible.includes(b.dataset.tab)));
  TAB_KEYS.forEach(tab => {
    const box = document.getElementById(`tab-visible-${tab}`);
    if (box && !settingsDirty) box.checked = visible.includes(tab);
  });
  if (!visible.includes(activeTab)) selectTab(visible[0], false);
}

function bindNavigation() {
  document.querySelectorAll(".main-tabs button").forEach(btn => {
    btn.addEventListener("click", () => selectTab(btn.dataset.tab));
  });
  function resume() {
    if (document.hidden || closing || updatingManager) return;
    if (activeTab !== "portable") triggerAutoRefresh(activeTab !== "package");
    if (activeTab === "plus" && usesNativeBridge) refreshAdminKey();
  }
  window.addEventListener("focus", resume);
  document.addEventListener("visibilitychange", resume);
}

function startPagePolling() {
  if (usesNativeBridge) return setInterval(() => {
    if (closing || updatingManager || document.hidden) return;
    if (activeTab === "plus") {
      refreshAdminKey();
      if (state?.projects?.plus?.port_info || state?.projects?.plus?.is_running) {
        triggerAutoRefresh();
      }
    }
    if (activeTab === "package") triggerAutoRefresh();
    if (activeTab === "cli" && (state?.projects?.cli?.port_info || state?.projects?.cli?.is_running)) {
      triggerAutoRefresh();
    }
  }, 3000);
}
