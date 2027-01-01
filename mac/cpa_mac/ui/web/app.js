document.addEventListener("DOMContentLoaded", () => {
  bindNavigation();
  bindSettings();
  bindTaskControls();
  const clearLogBtn = document.getElementById("clear-log-btn");
  if (clearLogBtn) {
    clearLogBtn.addEventListener("click", clearLog);
  }
  document.getElementById("library-close-x").addEventListener("click", () => {
    document.getElementById("library-modal").classList.add("hidden");
  });
  document.getElementById("library-close-btn").addEventListener("click", () => {
    document.getElementById("library-modal").classList.add("hidden");
  });
  document.getElementById("library-category-select").addEventListener("change", queryLibrary);
  onBusyClick(document.getElementById("library-search-btn"), queryLibrary);
  document.getElementById("library-search-input").addEventListener("keydown", e => {
    if (e.key === "Enter") queryLibrary();
  });

  document.getElementById("associate-close-x").addEventListener("click", () => {
    document.getElementById("associate-modal").classList.add("hidden");
  });
  document.getElementById("associate-cancel-btn").addEventListener("click", () => {
    document.getElementById("associate-modal").classList.add("hidden");
  });
  document.getElementById("associate-search-input").addEventListener("input", e => {
    renderAssociateList(e.target.value);
  });

  const docModal = document.getElementById("doctor-modal");
  onBusyClick(document.getElementById("mac-doctor-btn"), async () => {
    docModal.classList.remove("hidden");
    const content = document.getElementById("doctor-modal-content");
    content.innerHTML = "<p style='color: var(--text-secondary); text-align: center; margin: 20px 0;'>正在诊断 Mac 环境…</p>";
    try {
      const doc = await api("/api/macos/doctor");
      content.innerHTML = `
        <div style="display: grid; grid-template-columns: 140px 1fr; row-gap: 8px; font-size: 13px;">
          <strong>操作系统：</strong> <span>macOS ${esc(doc.mac_version)}</span>
          <strong>芯片架构：</strong> <span>${doc.is_apple_silicon ? "Apple Silicon (arm64)" : "Intel (x86_64)"}</span>
          <strong>磁盘空闲空间：</strong> <span>${esc(doc.free_disk_gb)} GB</span>
          <strong>端口 8317：</strong> <span>${esc(doc.ports?.["8317"]?.status || ("已被 " + (doc.ports?.["8317"]?.command || "其他程序") + " 占用"))}</span>
          <strong>端口 18317：</strong> <span>${esc(doc.ports?.["18317"]?.status || ("已被 " + (doc.ports?.["18317"]?.command || "其他程序") + " 占用"))}</span>
          <strong>PATH 路径：</strong> <span>${doc.has_local_bin_in_path ? "已包含 ~/.local/bin" : "未包含"}</span>
        </div>
      `;
    } catch (e) { content.innerHTML = "<p style='color: var(--danger);'>诊断失败：" + esc(e.message) + "</p>"; }
  });
  document.getElementById("doctor-modal-close").addEventListener("click", () => docModal.classList.add("hidden"));
  document.getElementById("doctor-done-btn").addEventListener("click", () => docModal.classList.add("hidden"));
});

async function handleClick(event) {
  if (closing || updatingManager) return;
  const target = event.target.closest?.("button, a") || event.target;
  if (target === rowPrereleaseMenu) {
    return await withBusyButton(menuCheckButton, () => runRowAction(menuCheckButton, true));
  }
  return await withBusyButton(target, () => performClick(event));
}

async function runRowAction(button, prereleaseOnce = false) {
  const {rowCheck, rowInstall, id} = button.dataset;
  const mode = rowCheck || rowInstall;
  const action = rowCheck ? "check" : "install";
  const body = {id, force: Boolean(rowCheck)};
  if (rowCheck) {
    clearInlineOptions(id);
    if (prereleaseOnce) body.prerelease_once = true;
  } else {
    const rows = mode === "portable" ? state.portable : state.packages;
    if (rows.find(row => row.id === id)?.prerelease_once) body.prerelease_once = true;
  }
  const data = await api(`/api/software/${mode}/${action}`, body);
  if (data?.job_id) await poll(data.job_id, rowCheck ? () => clearInlineOptions(id) : null, null, action);
  else await refresh();
}

async function performClick(event) {
  const sortTh = typeof event.target?.closest === "function" ? event.target.closest("th.sortable-th") : null;
  if (sortTh && sortTh.dataset?.sortMode && sortTh.dataset?.sortCol) {
    handleColumnSort(sortTh.dataset.sortMode, sortTh.dataset.sortCol);
    return;
  }

  const target = event.target.closest?.("button, a") || event.target;
  if (target.dataset.rowPin) {
    const mode = target.dataset.rowPin;
    const id = target.dataset.id;
    await handleTogglePin(mode, id);
    return;
  }
  if (target.dataset.project) {
    const key = target.dataset.project;
    const action = target.dataset.action;
    if (pendingServiceActions[key]) return;
    if (key === "cli" && state.projects?.cli?.brew_missing && action !== "check") {
      showMessage("未检测到 Homebrew (brew)。macOS 下 CLIProxyAPI 依赖 Homebrew 安装与管理，请先安装 Homebrew：https://brew.sh");
      return;
    }
    const cliItem = state.projects?.cli;
    const hasPortConflict = cliItem && (cliItem.port_info || (cliItem.service && cliItem.service.includes("占用")));
    if (key === "cli" && (action === "start" || action === "restart") && hasPortConflict) {
      const p = cliItem.port_info || {};
      const loc = p.path ? `，路径：${p.path}` : (p.command ? `，进程：${p.command}` : "");
      const msg = `端口 ${p.port || 8317} 已被其他程序占用（PID ${p.pid || ""}${loc}），无法启动 Homebrew 服务。请先停止占用该端口的程序。`;
      showMessage(msg, "error");
      return;
    }
    if (action === "clear_backups") {
      if (!await confirmAction("确定清空当前服务的历史安装备份？清空后无法回滚旧版本。")) return;
      try {
        const res = await api(`/api/project/${key}/clear-backups`);
        if (res && res.projects) {
          publishState(res);
        } else {
          await refresh();
        }
        showMessage(`已清理 ${res.deleted || 0} 个历史安装备份。`);
      } catch (err) { reportFailure("操作失败", err); }
      return;
    }
    const isServiceAction = ["start", "stop", "restart"].includes(action);
    if (isServiceAction) {
      pendingServiceActions[key] = action;
      ++refreshGeneration;
      render();
    }
    try {
      const data = await api(`/api/project/${key}/${action}`, {force: action === "check"});
      if (data && data.job_id) {
        if (!await poll(data.job_id)) return;
      } else await refresh();
      if (action === "check") {
        recordProjectCheckTime(key, Date.now());
      }
    } catch (err) {
      reportFailure("操作失败", err);
      if (isServiceAction) await refresh();
    } finally {
      if (isServiceAction) {
        delete pendingServiceActions[key];
        render();
      }
    }
    return;
  }

  if (target.dataset.openPage) {
    const key = target.dataset.openPage;
    if (usesNativeBridge) {
      try {
        await invokeNative("open_project_page", {key});
        logLine("已在系统默认浏览器中打开后台。");
      } catch (error) { reportFailure("打开后台失败", error); }
      return;
    }
    const endpoint = (state.projects[key] || {}).endpoint;
    if (!endpoint) return showMessage("服务尚未启动，请先启动服务。");
    window.open(endpoint, "_blank");
    return;
  }

  if (target.dataset.copyKey !== undefined) {
    const keyVal = target.dataset.copyKey;
    if (!keyVal) return showMessage("未找到明文 Key，请重新读取或录入已有 Key；重启已有服务不会重新生成。");
    try {
      if (usesNativeBridge) await invokeNative("copy_text", {text: keyVal});
      else await navigator.clipboard.writeText(keyVal);
      showMessage("管理员登录 Key 已成功复制到剪贴板！");
    } catch (error) {
      if (usesNativeBridge) return reportFailure("复制 Key 失败", error);
      const input = document.getElementById("plus-admin-key");
      if (input) {
        input.select();
        if (document.execCommand("copy")) showMessage("登录 Key 已复制！");
        else showMessage("自动复制失败，请选中 Key 后按 ⌘C。");
      } else {
        showMessage("未找到可复制的 Key。");
      }
    }
    return;
  }
  if (target.dataset.refreshKey) {
    await refreshAdminKey(true);
    return;
  }
  if (target.dataset.enterKey) {
    if (adminKeySaving) return;
    const val = await promptText("请输入已有管理员登录 Key（仅保存副本，不修改或重置服务凭据）：", true);
    if (val && val.trim()) {
      adminKeySaving = true;
      adminKeyGeneration += 1;
      try {
        const result = await api(`/api/project/plus/save-key`, {key: val.trim()});
        if (usesNativeBridge) applyAdminKey(result);
        else await refresh();
        showMessage("管理员 Key 保存成功！");
      } catch (err) { reportFailure("操作失败", err); }
      finally { adminKeySaving = false; }
    }
    return;
  }

  if (target.dataset.resetKey) {
    if (!await confirmAction("确定要重置 CPA-Manager-Plus 管理员登录 Key 吗？将执行命令重置并生成新的管理员密码。")) return;
    try {
      const result = await api(`/api/project/plus/reset-key`);
      if (usesNativeBridge) applyAdminKey(result);
      else await refresh();
      showMessage("管理员 Key 重置成功！新 Key 已自动保存并填入。");
      logLine("管理员 Key 重置成功。");
    } catch (err) { reportFailure("重置管理员 Key 失败", err); }
    return;
  }

  if (target.dataset.browse) {
    const key = target.dataset.browse;
    const res = await api("/api/choose-directory");
    if (res.path) {
      document.getElementById("dir-" + key).value = res.path;
      publishState(await api(`/api/project/${key}/directory`, {directory: res.path}));
    }
    return;
  }

  if (target.dataset.openLibrary) {
    await openLibrary(target.dataset.openLibrary);
    return;
  }

  if (target.dataset.libAddRepo) {
    const repo = target.dataset.libAddRepo;
    const name = target.dataset.libAddName;
    try {
      const dir = libraryTargetMode === "portable" ? "~/Applications/" + name : "";
      publishState(await api(`/api/software/${libraryTargetMode}/add`, {
        name,
        repository: repo,
        directory: dir,
        preserve: ""
      }));
      target.textContent = "已添加";
      setButtonDisabled(target, true);
    } catch (err) { reportFailure("操作失败", err); }
    return;
  }

  const libTr = target.closest("tr[data-lib-repo]");
  if (libTr) {
    document.querySelectorAll("#library-table-body tr").forEach(tr => tr.classList.remove("selected"));
    libTr.classList.add("selected");
    librarySelectedRepo = {
      repo: libTr.dataset.libRepo,
      name: libTr.dataset.libName
    };
    const records = state[libraryTargetMode === "portable" ? "portable" : "packages"] || [];
    setButtonDisabled(document.getElementById("library-add-selected"), records.some(record =>
      record.repository.toLowerCase().replace(/\/$/, "") === librarySelectedRepo.repo.toLowerCase().replace(/\/$/, "")));
    setButtonDisabled(document.getElementById("library-open-page"), false);
    return;
  }

  if (target.id === "library-add-selected" && librarySelectedRepo) {
    try {
      const dir = libraryTargetMode === "portable" ? "~/Applications/" + librarySelectedRepo.name : "";
      publishState(await api(`/api/software/${libraryTargetMode}/add`, {
        name: librarySelectedRepo.name,
        repository: librarySelectedRepo.repo,
        directory: dir,
        preserve: ""
      }));
      showMessage(`已成功添加 ${librarySelectedRepo.name} 到软件列表！`);
      document.getElementById("library-modal").classList.add("hidden");
    } catch (err) { reportFailure("操作失败", err); }
    return;
  }
  if (target.id === "library-open-page" && librarySelectedRepo) {
    openUrl(librarySelectedRepo.repo);
    return;
  }

  if (target.dataset.associateApp) {
    await openAssociateModal(target.dataset.associateApp);
    return;
  }

  const appTr = target.closest("tr[data-app-id]");
  if (appTr) {
    document.querySelectorAll("#associate-table-body tr").forEach(tr => tr.classList.remove("selected"));
    appTr.classList.add("selected");
    const confirmBtn = document.getElementById("associate-confirm-btn");
    setButtonDisabled(confirmBtn, false);
    confirmBtn.dataset.appId = appTr.dataset.appId;
    confirmBtn.dataset.appName = appTr.dataset.appName;
    confirmBtn.dataset.appVer = appTr.dataset.appVer;
    confirmBtn.dataset.appDir = appTr.dataset.appDir;
    return;
  }

  if (target.id === "associate-confirm-btn") {
    if (!associateTargetId) return;
    try {
      const res = await api("/api/software/package/bind-installed", {
        id: associateTargetId,
        app_id: target.dataset.appId,
        app_name: target.dataset.appName,
        app_version: target.dataset.appVer,
        app_dir: target.dataset.appDir
      });
      if (res && res.projects) {
        publishState(res);
      } else {
        await refresh();
      }
      document.getElementById("associate-modal").classList.add("hidden");
      logLine(`[关联已安装软件] 成功关联：${target.dataset.appName} (版本 ${target.dataset.appVer})`);
    } catch (err) { reportFailure("操作失败", err); }
    return;
  }

  if (target.id === "associate-unbind-btn") {
    if (!associateTargetId) return;
    try {
      const res = await api("/api/software/package/unbind-installed", {id: associateTargetId});
      if (res && res.projects) {
        publishState(res);
      } else {
        await refresh();
      }
      document.getElementById("associate-modal").classList.add("hidden");
      logLine("[关联已安装软件] 已取消关联。");
    } catch (err) { reportFailure("操作失败", err); }
    return;
  }

  if (target.dataset.rowCheck || target.dataset.rowInstall) {
    return await runRowAction(target);
  }
  if (target.dataset.rowUninstall) {
    const id = target.dataset.id;
    if (!await confirmAction("确定将已关联的应用移至废纸篓？个人配置不会删除，请先正常退出该应用。")) return;
    try {
      publishState(await api(`/api/software/package/uninstall`, {id}));
    } catch (err) { reportFailure("操作失败", err); }
    return;
  }
  if (target.dataset.rowOpen) {
    await api("/api/open", {path: target.dataset.dir});
    return;
  }
  if (target.dataset.rowClearBackup) {
    const id = target.dataset.id;
    if (!await confirmAction("确定清空当前软件的历史安装备份？")) return;
    try {
      const res = await api(`/api/software/portable/clear-backups`, {id});
      showMessage(`已清理 ${res.deleted || 0} 个历史安装备份。`);
    } catch (err) { reportFailure("操作失败", err); }
    return;
  }

  if (target.dataset.checkAll) {
    const mode = target.dataset.checkAll;
    const pending = batchCheckRows[mode];
    Object.keys(inlineReleases).forEach(k => delete inlineReleases[k]);
    Object.keys(inlineAssets).forEach(k => delete inlineAssets[k]);
    Object.keys(inlineFailedAt).forEach(k => delete inlineFailedAt[k]);
    (state[mode === "portable" ? "portable" : "packages"] || []).forEach(row => pending.add(row.id));
    syncBatchCheckButtons();
    try {
      const data = await api(`/api/software/${mode}/check`, {all: true, force: true});
      if (data && data.job_id) {
        await poll(data.job_id, () => {
          Object.keys(inlineReleases).forEach(k => delete inlineReleases[k]);
          Object.keys(inlineAssets).forEach(k => delete inlineAssets[k]);
        }, job => {
          const previousSize = pending.size;
          if (job.done) pending.clear();
          else job.checked_ids?.forEach(id => pending.delete(id));
          if (pending.size !== previousSize) syncBatchCheckButtons();
        }, "check");
      }
    } catch (err) { reportFailure("操作失败", err); }
    finally {
      pending.clear();
      syncBatchCheckButtons();
    }
    return;
  }
  if (target.dataset.upgradeAll) {
    const mode = target.dataset.upgradeAll;
    try {
      const data = await api(`/api/software/${mode}/upgrade-all`, {});
      if (data && data.job_id) await poll(data.job_id, null, null, "install");
    } catch (err) { reportFailure("操作失败", err); }
    return;
  }
  if (target.dataset.remove) {
    const mode = target.dataset.remove;
    const id = target.dataset.id || selected[mode];
    if (!id) return showMessage("请先在列表中选中一行。");
    if (!await confirmAction("确定从列表中移出该配置记录？不会卸载软件或删除本地文件。")) return;
    const snapshot = await api(`/api/software/${mode}/remove`, {id});
    if (selected[mode] === id) selected[mode] = "";
    publishState(snapshot);
    return;
  }
  if (target.id === "refresh-installed-btn") {
    logLine("正在扫描 macOS 已安装软件记录…");
    try {
      const res = await api("/api/installed-apps");
      logLine(`macOS 已安装软件扫描完成，已加载 ${res.apps.length} 条记录。`);
      await refresh();
    } catch (err) {
      reportFailure("扫描已安装软件出错", err);
    }
    return;
  }
  if (target.dataset.openDownloadDir !== undefined) {
    await api("/api/open", {path: state.download_directory});
    return;
  }
  if (target.dataset.cleanAllDownloads !== undefined) {
    if (!await confirmAction("确定清理管理器下载且未被修改的安装包？其他下载文件不会删除。")) return;
    const result = await api("/api/software/package/clean-downloads");
    logLine(`已清理 ${result.deleted || 0} 个管理器下载包。`);
    return;
  }

  if (target.id === "btn-portable-fetch-asset") {
    const id = selected.portable;
    if (!id) return showMessage("请先选择免安装软件。");
    try {
      const result = await api("/api/software/portable/check", {id, force: true});
      if (result.job_id) await poll(result.job_id);
      else await refresh();
    } catch (err) { reportFailure("操作失败", err); }
    return;
  }

  if (target.id === "btn-portable-add-dir") {
    const res = await api("/api/choose-directory");
    if (res.path) {
      const dirName = res.path.split("/").pop() || "software";
      const repo = await promptText(`请为解压目录 [${res.path}] 输入对应的 GitHub 仓库地址 (例如 https://github.com/作者/仓库):`);
      if (repo && repo.trim()) {
        try {
          publishState(await api("/api/software/portable/add", {
            name: dirName,
            repository: repo.trim(),
            directory: res.path,
            preserve: ""
          }));
          logLine(`已添加免安装软件：${dirName}，解压目录：${res.path}`);
        } catch (err) { reportFailure("操作失败", err); }
      }
    }
    return;
  }

  if (target.id === "btn-add-package") {
    const input = document.getElementById("add-package-input");
    const repo = input.value.trim();
    if (!repo) return showMessage("请填写 GitHub 仓库地址。");
    const name = repoProjectName(repo) || "package";
    try {
      const snapshot = await api("/api/software/package/add", {
        name,
        repository: repo,
        directory: "",
        preserve: ""
      });
      input.value = "";
      publishState(snapshot);
      logLine(`已添加安装向导软件：${name}`);
    } catch (err) { reportFailure("操作失败", err); }
    return;
  }
}

const rowMenu = document.getElementById("row-menu");
const rowPrereleaseMenu = document.getElementById("row-prerelease-menu");
const rowRemoveMenu = document.getElementById("row-remove-menu");
let menuCheckButton;

document.body.addEventListener("contextmenu", event => {
  rowMenu.classList.add("hidden");
  const row = event.target.closest("tr[data-mode][data-id]");
  if (!row) return;
  event.preventDefault();
  menuCheckButton = row.querySelector("button[data-row-check]");
  rowPrereleaseMenu.disabled = menuCheckButton.disabled || row.querySelector("button[data-row-install]").disabled;
  rowRemoveMenu.dataset.remove = row.dataset.mode;
  rowRemoveMenu.dataset.id = row.dataset.id;
  rowMenu.classList.remove("hidden");
  rowMenu.style.left = `${Math.min(event.clientX, window.innerWidth - rowMenu.offsetWidth)}px`;
  rowMenu.style.top = `${Math.min(event.clientY, window.innerHeight - rowMenu.offsetHeight)}px`;
  (rowPrereleaseMenu.disabled ? rowRemoveMenu : rowPrereleaseMenu).focus();
});

document.body.addEventListener("click", async event => {
  rowMenu.classList.add("hidden");
  const link = typeof event?.target?.closest === "function" ? event.target.closest("a[href]") : null;
  if (link && typeof link.getAttribute === "function") {
    const href = (link.getAttribute("href") || "").trim();
    if (href.startsWith("http://") || href.startsWith("https://")) {
      if (typeof event.preventDefault === "function") event.preventDefault();
      await openUrl(href);
      return;
    }
  }
  try { await handleClick(event); }
  catch (error) { reportFailure("操作失败", error); }
});

document.body.addEventListener("click", event => {
  const target = event.target;
  if (target.closest("button, a, input, select")) return;
  const row = target.closest("tr[data-id]");
  if (!row) return;
  const mode = row.dataset.mode;
  selected[mode] = row.dataset.id;
  const tbody = row.parentElement;
  if (tbody && typeof tbody.querySelectorAll === "function") {
    tbody.querySelectorAll("tr[data-id]").forEach(tr => tr.classList?.toggle("selected", tr === row));
    if (mode === "portable") {
      const cur = (state?.portable || []).find(r => r.id === row.dataset.id);
      const bottomRepo = document.getElementById("portable-edit-repo");
      const bottomKeep = document.getElementById("portable-edit-keep");
      const bottomAsset = document.getElementById("portable-edit-asset");
      if (bottomRepo && cur) bottomRepo.value = cur.repository || "";
      if (bottomKeep && cur) bottomKeep.value = cur.preserve || "";
      if (bottomAsset && cur) bottomAsset.value = cur.asset || "";
    }
    portablePanelMarkup = "";
    packagePanelMarkup = "";
  } else {
    render();
  }
});

document.body.addEventListener("focusin", event => {
  const target = event.target;
  if (target.dataset?.rowVersion === "package" || target.dataset?.rowAsset === "package") {
    const id = target.dataset.id;
    const row = (state.packages || []).find(p => p.id === id);
    if (row) preloadRowOptions(id, row.repository);
  }
  if (target?.dataset?.rowRepo) {
    const row = target.closest ? target.closest("tr[data-id]") : null;
    if (row && row.dataset && selected[row.dataset.mode] !== row.dataset.id) {
      selected[row.dataset.mode] = row.dataset.id;
      const tbody = row.parentElement;
      if (tbody && typeof tbody.querySelectorAll === "function") {
        tbody.querySelectorAll("tr").forEach(tr => {
          if (tr.classList) tr.classList.toggle("selected", tr === row);
        });
      }
      if (row.dataset.mode === "portable") {
        const bottomRepo = document.getElementById("portable-edit-repo");
        const bottomKeep = document.getElementById("portable-edit-keep");
        const bottomAsset = document.getElementById("portable-edit-asset");
        const cur = (state.portable || []).find(r => r.id === row.dataset.id);
        if (bottomRepo && cur) bottomRepo.value = cur.repository || "";
        if (bottomKeep && cur) bottomKeep.value = cur.preserve || "";
        if (bottomAsset && cur) bottomAsset.value = cur.asset || "";
      }
    }
  }
});

document.body.addEventListener("focusout", async event => {
  const target = event.target;
  if (isInlinePackageSelect(target)) {
    setTimeout(() => {
      if (savingInlineSelection || document.activeElement === target) return;
      const row = (state.packages || []).find(item => item.id === target.dataset.id);
      if (row) syncInlinePackageSelect(target, row);
      if (!document.activeElement?.closest?.("#panel-package")) render();
    }, 0);
  }
  if (target && (target.id === "dir-cli" || target.id === "dir-plus")) {
    target.setAttribute("readonly", "readonly");
  }
  if (target?.dataset?.rowRepo) {
    await handleRowRepoChange(event);
  }
});

document.body.addEventListener("keydown", event => {
  if (event.key === "Escape") rowMenu.classList.add("hidden");
  const target = event.target;
  if (target && (target.id === "dir-cli" || target.id === "dir-plus")) {
    if (event.key === "Enter") {
      event.preventDefault();
      target.setAttribute("readonly", "readonly");
      if (typeof target.blur === "function") target.blur();
    }
  }
  if (target?.dataset?.rowRepo) {
    if (event.key === "Enter") {
      event.preventDefault();
      if (typeof target.blur === "function") target.blur();
    } else if (event.key === "Escape") {
      event.preventDefault();
      const mode = target.dataset.rowRepo;
      const id = target.dataset.id;
      const list = mode === "portable" ? (state.portable || []) : (state.packages || []);
      const row = list.find(item => item.id === id);
      if (row) target.value = row.repository;
      if (typeof target.blur === "function") target.blur();
    }
  }
});

document.body.addEventListener("dblclick", event => {
  const target = event.target;
  if (target && (target.id === "dir-cli" || target.id === "dir-plus")) {
    target.removeAttribute("readonly");
    target.focus();
    if (typeof target.select === "function") target.select();
  }
});

document.body.addEventListener("change", async event => {
  const target = event.target;
  if (target?.dataset?.rowRepo) {
    await handleRowRepoChange(event);
    return;
  }
  if (target?.dataset?.rowVersion === "package") {
    await handleInlineVersionChange(event);
    return;
  }
  if (target?.dataset?.rowAsset === "package") {
    await handleInlineAssetChange(event);
    return;
  }
  if (target.id === "portable-edit-repo" || target.id === "portable-edit-keep") {
    if (!selected.portable) return;
    try {
      const field = target.id === "portable-edit-repo" ? "repository" : "preserve";
      publishState(await api("/api/software/portable/edit", {id: selected.portable, [field]: target.value}));
      logLine("免安装软件配置已保存。");
    } catch (error) { reportFailure("操作失败", error); }
    return;
  }
  if (target.id === "dir-cli" || target.id === "dir-plus") {
    target.setAttribute("readonly", "readonly");
    const key = target.id.slice(4);
    try {
      publishState(await api(`/api/project/${key}/directory`, {directory: target.value}));
      logLine(`[${key.toUpperCase()}] 解压目录已更新: ${target.value}`);
    } catch (err) { reportFailure("操作失败", err); }
  }
});

(async function init() {
  await refresh();

  if (state && state.projects) {
    if (state.projects.cli) {
      if (state.projects.cli.brew_missing) {
        logLine("[CLIProxyAPI] 管理页面就绪（未检测到 Homebrew，请先安装 brew）");
      } else {
        logLine("[CLIProxyAPI] 管理页面就绪（Homebrew 模式）");
      }
    }
    if (state.projects.plus) logLine(`[CPA-Manager-Plus] 管理页面就绪，解压目录: ${state.projects.plus.directory}`);
  }
  logLine("免安装软件管理页面就绪。");
  logLine("安装向导软件管理页面就绪。");
  startLifecycle();
  await checkManagerUpdate(false);
  await autoCheckProjectsIfNeeded();
})();
