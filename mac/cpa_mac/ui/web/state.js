let closing = false;
let updatingManager = false;
let state = null;
let activeTab = "";
let selected = {portable: "", package: ""};
let libraryTargetMode = "package";
let associateTargetId = null;
let installedAppsCache = [];
let librarySelectedRepo = null;
let libraryQueryId = 0;
let adminKeyRefreshing = false;
let adminKeySaving = false;
let adminKeyGeneration = 0;
let refreshInProgress = false;
let lastAutoRefreshTime = 0;
let postInstallTimer = null;
let postInstallCount = 0;
let refreshGeneration = 0;
const pendingServiceActions = {};
const pendingButtonActions = new Map();
const busyButtonStates = new WeakMap();
const batchCheckRows = { portable: new Set(), package: new Set() };
const inlineReleases = {};
const inlineAssets = {};
const inlineLoading = {};
const inlineFailedAt = {};
const INLINE_PRELOAD_CONCURRENCY = 3;
const INLINE_FAIL_BACKOFF_MS = 30000;
const DEFAULT_WORKERS = 4;
const MAX_LOG_LINES = 500;
let cliPanelMarkup = "";
let plusPanelMarkup = "";
let portablePanelMarkup = "";
let packagePanelMarkup = "";
let savingInlineSelection = false;
const tableSort = {
  portable: { column: null, desc: false },
  package: { column: null, desc: false }
};
const usesNativeBridge = Boolean(window.__TAURI__ && window.__TAURI__.core);

function publishState(snapshot, repaint = true) {
  ++refreshGeneration;
  const previous = new Map(state?.packages?.map(row => [row.id, row]));
  for (const row of snapshot.packages || []) {
    const old = previous.get(row.id);
    if (old && (old.repository !== row.repository || old.prerelease_once !== row.prerelease_once)) {
      clearInlineOptions(row.id);
    }
  }
  state = snapshot;
  if (repaint) render();
}

async function refresh() {
  if (closing || updatingManager) return;
  const generation = ++refreshGeneration;
  try {
    const res = await api("/api/state");
    if (generation !== refreshGeneration || closing || updatingManager) return;
    publishState(res);
  } catch (err) {
    reportFailure("加载状态失败", err, false);
  }
}

async function triggerAutoRefresh(force = false) {
  const now = Date.now();
  if (!force && now - lastAutoRefreshTime < 2500) return;
  if (refreshInProgress || settingsDirty || closing || updatingManager || document.hidden) return;
  if (jobSnapshots.size) return;

  refreshInProgress = true;
  lastAutoRefreshTime = now;
  try {
    await refresh();
  } catch (err) {
    console.error("自动刷新失败:", err);
  } finally {
    refreshInProgress = false;
  }
}

function startPostInstallWatcher() {
  if (postInstallTimer) clearInterval(postInstallTimer);
  postInstallCount = 0;
  postInstallTimer = setInterval(async () => {
    if (document.hidden || activeTab !== "package" || closing) return;
    postInstallCount++;
    if (postInstallCount > 30) {
      clearInterval(postInstallTimer);
      postInstallTimer = null;
      return;
    }
    await triggerAutoRefresh(true);
  }, 3000);
}
