let activityTimer;
let updateTimer;
let updateGeneration = 0;
let checkingManager = false;

function startLifecycle() {
  activityTimer = startPagePolling();
  if (usesNativeBridge) updateTimer = setInterval(() => checkManagerUpdate(false), 5 * 3600 * 1000);
}

async function flushPendingChanges() {
  const [saved] = await Promise.all([flushSettings(), ...pendingEdits]);
  return saved;
}

async function prepareManagerClose() {
  if (closing) return;
  closing = true;
  document.activeElement?.blur?.();
  document.body.inert = true;
  let saved = false;
  try {
    saved = await flushPendingChanges();
    if (saved) {
      document.getElementById("status-text").textContent = "正在等待任务安全结束…";
      if (typeof clearInterval === "function") {
        [activityTimer, updateTimer, postInstallTimer].forEach(timer => clearInterval(timer));
      }
    }
  } catch (error) {
    reportFailure("退出前保存失败", error);
  } finally {
    if (!saved) {
      closing = false;
      document.body.inert = false;
    }
    await invokeNative("finish_close", {saved});
  }
}

function resetManagerRelease() {
  updateGeneration++;
  const button = document.getElementById("upgrade-manager-btn");
  button.disabled = true;
  button.onclick = null;
  document.getElementById("manager-update-msg").textContent = "";
}

async function installManager(release) {
  if (closing || updatingManager) return;
  if (!release.can_install) return openUrl(release.url);
  if (!await confirmAction("将下载、校验并替换当前应用，完成后自动重启。", "更新管理器至 v" + release.latest)) return;
  if (closing || updatingManager) return;
  updatingManager = true;
  const modal = document.getElementById("settings-modal");
  modal.inert = true;
  try {
    if (!await flushPendingChanges() || closing) return;
    const result = await invokeNative("install_manager_update", {version: release.latest});
    modal.classList.add("hidden");
    await poll(result.job_id);
  } catch (error) {
    reportFailure("更新管理器失败", error);
  } finally {
    modal.inert = false;
    updatingManager = false;
  }
}

async function checkManagerUpdate(force) {
  if (checkingManager || closing || updatingManager) return;
  if (settingsPending || settingsDirty) {
    if (!force || !await flushSettings()) return;
  }
  checkingManager = true;
  const message = document.getElementById("manager-update-msg");
  const button = document.getElementById("upgrade-manager-btn");
  const generation = ++updateGeneration;
  if (force) message.textContent = "正在检查更新…";
  try {
    const release = await api("/api/manager/check-update", {force});
    if (generation !== updateGeneration || closing) return;
    button.disabled = !release.has_update;
    button.onclick = null;
    if (release.has_update) {
      message.innerHTML = `<span style="color: var(--danger); font-weight: 600;">发现新版 v${esc(release.latest)}</span>`;
      button.textContent = release.can_install ? "更新并重启" : "前往下载更新";
      button.onclick = () => installManager(release);
      if (!force) logLine("发现管理器新版本 v" + release.latest + "，可前往设置升级。");
    } else if (release.current) {
      message.textContent = "已是最新版 (v" + release.current + ")";
    }
  } catch (error) {
    if (generation !== updateGeneration) return;
    if (force) message.textContent = "检查出错: " + error.message;
    reportFailure("检查管理器更新失败", error, false);
  } finally {
    checkingManager = false;
  }
}
