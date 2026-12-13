function esc(value) {
  return String(value ?? "")
    .replaceAll("&", "&amp;")
    .replaceAll("<", "&lt;")
    .replaceAll(">", "&gt;")
    .replaceAll('"', "&quot;")
    .replaceAll("'", "&#39;");
}

function repoProjectName(repo) {
  if (!repo || typeof repo !== "string") return "";
  let clean = repo.trim();
  clean = clean.split(/[?#]/)[0];
  clean = clean.replace(/\/+$/, "");
  clean = clean.replace(/\.git$/i, "");
  clean = clean.replace(/\/(releases|archive|tags|tree|blob)(\/.*)?$/i, "");
  clean = clean.replace(/^(https?:\/\/)?github\.com\//i, "");
  clean = clean.replace(/^git@github\.com:/i, "");
  const parts = clean.split("/").filter(Boolean);
  if (parts.length >= 2) return parts[1];
  if (parts.length === 1) return parts[0];
  return "";
}

function softwareDisplayName(row) {
  if (!row) return "";
  const installedName = (row.installed_name || "").trim();
  if (installedName) {
    return installedName;
  }
  if (row.installed_dir) {
    const base = row.installed_dir.replace(/\/+$/, "").split("/").pop() || "";
    const appName = base.replace(/\.app$/i, "").trim();
    if (appName) {
      return appName;
    }
  }
  const remoteProject = repoProjectName(row.repository);
  if (remoteProject) {
    return remoteProject;
  }
  return (row.name || "").trim() || "未命名软件";
}

function projectCard(key) {
  const item = state.projects[key];
  if (!item) return "";
  const hasUp = Boolean(item.update);
  const isRunning = Boolean(item.is_running);

  let statusHtml = "";
  let buttonsHtml = "";
  if (pendingServiceActions[key]) {
    const actionText = {start: "启动", stop: "停止", restart: "重启"}[pendingServiceActions[key]];
    statusHtml = `<span class="service-status-text">正在${actionText}…</span>`;
    buttonsHtml = `<button type="button" disabled>正在${actionText}…</button>`;
  } else if (isRunning) {
    const sText = item.service || "运行中";
    const displayService = sText.startsWith("运行中") ? sText : `运行中 (${sText})`;
    statusHtml = `<span class="service-status-text service-status-running">${esc(displayService)}</span>`;
    buttonsHtml = `
      <button type="button" class="btn-success" data-open-page="${key}">打开后台</button>
      <button type="button" data-project="${key}" data-action="stop">停止</button>
      <button type="button" data-project="${key}" data-action="restart">重启</button>`;
  } else if ((item.port_info || (item.service && item.service.includes("占用"))) && !isRunning) {
    const p = item.port_info || {};
    let shortText = "";
    let fullPath = p.path || p.command || "";

    if (p.port && p.pid) {
      const procDesc = p.command || (p.path ? p.path.split("/").pop() : "");
      const procText = procDesc ? ` ${procDesc}` : "";
      shortText = `未运行（端口 ${p.port} 被其他程序占用：PID ${p.pid}${procText}）`;
    } else if (item.service) {
      const match = item.service.match(/端口\s*(\d+)\s*被其他程序占用[：:]\s*PID\s*(\d+)(?:[，,]\s*(.+?))?\s*）?$/);
      if (match) {
        const port = match[1];
        const pid = match[2];
        const rawLoc = match[3] || "";
        const procName = rawLoc ? rawLoc.split("/").pop() : "";
        shortText = `未运行（端口 ${port} 被其他程序占用：PID ${pid}${procName ? ` ${procName}` : ""}）`;
        if (!fullPath && rawLoc) fullPath = rawLoc;
      } else {
        shortText = item.service;
      }
    } else {
      shortText = "未运行（端口被其他程序占用）";
    }

    const detailHtml = fullPath
      ? `<div class="service-status-detail" title="${esc(fullPath)}">占用程序：${esc(fullPath)}</div>`
      : "";

    statusHtml = `
      <span class="service-status-text service-status-alert">${esc(shortText)}</span>
      ${detailHtml}`;
    buttonsHtml = `
      <button type="button" class="btn-success" data-project="${key}" data-action="start">启动</button>
      <button type="button" disabled>停止</button>
      <button type="button" disabled>重启</button>`;
  } else {
    statusHtml = `<span class="service-status-text service-status-stopped">${esc(item.service || "未运行")}</span>`;
    buttonsHtml = `
      <button type="button" class="btn-success" data-project="${key}" data-action="start">启动</button>
      <button type="button" disabled>停止</button>
      <button type="button" disabled>重启</button>`;
  }

  if (key === "cli") {
    const brewMissing = Boolean(item.brew_missing);
    let brewWarningHtml = "";
    if (brewMissing) {
      brewWarningHtml = `
        <div class="system-status-banner warning">
          <svg viewBox="0 0 16 16" width="15" height="15" fill="currentColor" aria-hidden="true" style="flex-shrink: 0;"><path d="M6.457 1.047c.659-1.234 2.427-1.234 3.086 0l6.082 11.378A1.75 1.75 0 0 1 14.082 15H1.918a1.75 1.75 0 0 1-1.543-2.575ZM8 5.25a.75.75 0 0 0-.75.75v3.25a.75.75 0 0 0 1.5 0V6A.75.75 0 0 0 8 5.25Zm0 6a1 1 0 1 0 0 2 1 1 0 0 0 0-2Z"/></svg>
          <span>未检测到 Homebrew (brew)。macOS 下 CLIProxyAPI 依赖 Homebrew 安装与管理，请先安装 Homebrew：<a href="https://brew.sh" target="_blank" rel="noopener noreferrer" class="link-text">https://brew.sh</a></span>
        </div>
      `;
    }

    const actionButton = item.installed
      ? `<button type="button" class="btn-primary" data-project="cli" data-action="update">更新</button>`
      : `<button type="button" class="btn-primary" data-project="cli" data-action="install">安装</button>`;

    return `
      <div class="info-line">
        <span class="info-label">项目主页：</span>
        <a href="${esc(safeHttpUrl(item.repo))}" target="_blank" rel="noopener noreferrer" class="link-text">${esc(item.repo)}</a>
      </div>

      ${brewWarningHtml}

      <div class="info-line" style="margin: 10px 0;">
        <span>本地版本：${esc(item.local || "尚未安装")}</span>
        <span style="margin-left: 20px;">最新版本（缓存）：${esc(item.latest || "尚未检查")}</span>
        ${hasUp ? '<span class="red-indicator"><span class="update-dot" aria-hidden="true"></span>有新版本</span>' : ''}
      </div>

      <div class="service-card">
        <div class="service-status-info">${statusHtml}</div>
        <div class="service-buttons">${buttonsHtml}</div>
      </div>

      <div class="meta-hint">macOS 下通过 Homebrew 管理服务。主配置文件为 ~/.cli-proxy-api/config.yaml（软链至 $(brew --prefix)/etc/cliproxyapi.conf）。首次使用前请在配置文件中配置上游账号。</div>

      <div class="row-flex" style="margin-top: 14px;">
        <button type="button" class="btn-default" data-project="cli" data-action="check">检查最新版</button>
        ${actionButton}
        ${hasUp ? '<span class="red-indicator"><span class="update-dot" aria-hidden="true"></span>有新版本</span>' : ''}
      </div>

      <div class="meta-hint" style="margin-top: 12px;">通过 Homebrew 安装与管理服务；更新时直接下载 GitHub 最新发布版覆盖本地程序，配置保持不变。</div>
    `;
  }

  let adminKeyHtml = "";
  if (key === "plus") {
    adminKeyHtml = `
      <div class="key-card">
        <h4 class="card-box-title" style="margin-bottom: 4px;">管理员登录 Key</h4>
        <div class="key-row">
          <input type="text" id="plus-admin-key" readonly value="${esc(item.admin_key || '')}" placeholder="未找到明文 Key，请录入已有 Key" class="key-input">
          <button type="button" id="plus-copy-key" class="btn-primary" data-copy-key="${esc(item.admin_key || '')}" ${item.admin_key ? "" : "disabled"}>复制 Key</button>
          <button type="button" data-refresh-key="plus">重新读取 Key</button>
          <button type="button" data-enter-key="plus">录入已有 Key</button>
          <button type="button" class="btn-default" data-reset-key="plus">重置 Key</button>
        </div>
        <div class="meta-hint" id="plus-key-note">${esc(item.admin_key_note || "仅首次初始化时日志会输出新 Key；录入已有 Key 只保存副本，不修改服务登录凭据。")}</div>
      </div>`;
  }

  const backupCount = item.backup_count || 0;
  const backupText = backupCount > 0 ? `清空安装备份 (${backupCount})` : "清空安装备份";
  const upgradeDisabled = !hasUp ? "disabled" : "";

  return `
    <div class="info-line">
      <span class="info-label">项目主页：</span>
      <a href="${esc(safeHttpUrl(item.repo))}" target="_blank" rel="noopener noreferrer" class="link-text">${esc(item.repo)}</a>
    </div>

    <div class="row-flex" style="margin: 10px 0;">
      <span class="info-label" style="white-space: nowrap;">解压目录：</span>
      <input type="text" id="dir-${key}" class="input-flex" value="${esc(item.directory)}" readonly title="双击后可手动输入路径">
      <button type="button" class="btn-default" data-browse="${key}">选择文件夹</button>
    </div>

    <div class="info-line">
      <span>本地版本：${esc(item.local || "尚未安装")}</span>
      <span style="margin-left: 20px;">最新版本（缓存）：${esc(item.latest || "尚未检查")}</span>
      ${hasUp ? '<span class="red-indicator"><span class="update-dot" aria-hidden="true"></span>有新版本</span>' : ''}
    </div>

    <div class="service-card">
      <div class="service-status-info">${statusHtml}</div>
      <div class="service-buttons">${buttonsHtml}</div>
    </div>

    ${adminKeyHtml}

    <div class="meta-hint">首次安装自动创建本机监听配置；使用前请在 ${esc(item.config || "config.yaml")} 配置上游账号。</div>
    <div class="meta-hint">解压目录自动保存</div>

    <div class="row-flex" style="margin-top: 14px;">
      <button type="button" class="btn-default" data-project="${key}" data-action="check">检查最新版</button>
      <button type="button" class="btn-primary" data-project="${key}" data-action="install" ${item.installed ? upgradeDisabled : ""}>${item.installed ? "升级" : "安装"}</button>
      <button type="button" class="btn-default" data-project="${key}" data-action="clear_backups">${backupText}</button>
      ${hasUp ? '<span class="red-indicator"><span class="update-dot" aria-hidden="true"></span>有新版本</span>' : ''}
    </div>

    <div class="meta-hint" style="margin-top: 12px;">可检查版本，或在解压目录安装最新版。</div>
  `;
}

function renderSortableTh(mode, colKey, label, style = "") {
  const current = tableSort[mode];
  const isCurrent = current && current.column === colKey;
  let indicator = "⇅";
  let activeClass = "";
  if (isCurrent) {
    indicator = current.desc ? "▼" : "▲";
    activeClass = " active";
  }
  const styleAttr = style ? ` style="${style}"` : "";
  return `<th class="sortable-th" data-sort-mode="${mode}" data-sort-col="${colKey}"${styleAttr} title="点击按${label}排序">` +
    `<div class="th-content"><span>${label}</span><span class="sort-indicator${activeClass}">${indicator}</span></div>` +
    `</th>`;
}

function getColumnSortValue(row, colKey, mode) {
  if (mode === "portable") {
    if (colKey === "directory") return row.directory || "";
    if (colKey === "repository") return row.repository || "";
    if (colKey === "local") return row.local || "";
    if (colKey === "latest") return row.latest || "";
  } else {
    if (colKey === "name") return softwareDisplayName(row);
    if (colKey === "repository") return row.repository || "";
    if (colKey === "local") return row.installed_version || (row.installed_dir ? "未知" : row.local || "");
    if (colKey === "latest") return row.selected_tag || row.latest || "";
  }
  return "";
}

function parseSortKey(val, colKey) {
  let text = String(val || "").trim();
  if (text.startsWith("↑ ")) text = text.slice(2).trim();
  if (!text || text === "-" || text === "—" || text === "尚未检查" || text === "未关联" || text === "未知") {
    return { isNull: true, tokens: [], raw: "" };
  }
  if (colKey === "local" || colKey === "latest" || colKey === "version") {
    text = text.replace(/^[vV](?=\d)/, "");
  }
  const parts = text.split(/(\d+)/).filter(Boolean);
  const tokens = parts.map(part => {
    if (/^\d+$/.test(part)) {
      return { isNum: true, val: parseInt(part, 10) };
    }
    return { isNum: false, val: part.toLowerCase() };
  });
  return { isNull: false, tokens, raw: text };
}

function compareSortValues(valA, valB, colKey) {
  const a = parseSortKey(valA, colKey);
  const b = parseSortKey(valB, colKey);

  if (a.isNull && b.isNull) return 0;
  if (a.isNull) return 1;
  if (b.isNull) return -1;

  const len = Math.max(a.tokens.length, b.tokens.length);
  for (let i = 0; i < len; i++) {
    const tA = a.tokens[i];
    const tB = b.tokens[i];
    if (tA === undefined) return -1;
    if (tB === undefined) return 1;
    if (tA.isNum && tB.isNum) {
      if (tA.val !== tB.val) return tA.val - tB.val;
    } else {
      const cmp = String(tA.val).localeCompare(String(tB.val), "zh-Hans", { numeric: true, sensitivity: "base" });
      if (cmp !== 0) return cmp;
    }
  }
  return a.raw.localeCompare(b.raw, "zh-Hans");
}

function getSortedAndPinnedRows(mode) {
  const listKey = mode === "portable" ? "portable" : "packages";
  const rows = (state?.[listKey] || []).slice();
  const { column, desc } = tableSort[mode];

  return rows.sort((first, second) => {
    const groupOrder = Number(Boolean(second.pinned)) - Number(Boolean(first.pinned))
      || Number(isSoftwareInstalled(second, mode)) - Number(isSoftwareInstalled(first, mode));
    if (groupOrder || !column) return groupOrder;
    const firstValue = getColumnSortValue(first, column, mode);
    const secondValue = getColumnSortValue(second, column, mode);
    return compareSortValues(firstValue, secondValue, column) * (desc ? -1 : 1);
  });
}

function handleColumnSort(mode, col) {
  const current = tableSort[mode];
  if (!current) return;
  if (current.column === col) {
    if (!current.desc) {
      current.desc = true;
    } else {
      current.column = null;
      current.desc = false;
    }
  } else {
    current.column = col;
    current.desc = false;
  }
  render();
}

async function handleTogglePin(mode, id) {
  const listKey = mode === "portable" ? "portable" : "packages";
  const list = state?.[listKey] || [];
  const item = list.find(r => r.id === id);
  if (!item) return;

  const nextPinned = !item.pinned;
  item.pinned = nextPinned;
  render();

  try {
    const res = await api(`/api/software/${mode}/toggle-pin`, { id });
    if (res && typeof res.pinned === "boolean") {
      item.pinned = res.pinned;
    }
    const name = mode === "portable" ? item.directory : softwareDisplayName(item);
    logLine(`[${mode === "portable" ? "免安装" : "安装包"}] 已${item.pinned ? "置顶" : "取消置顶"}：${name}`);
  } catch (err) {
    item.pinned = !nextPinned;
    render();
    showMessage("置顶操作失败：" + (err.message || String(err)));
  }
}

function isSoftwareInstalled(row, mode) {
  return Boolean(row.local || (mode === "package" && (row.installed_dir || row.installed_version)));
}

function hasSoftwareUpgrade(row, mode) {
  const localVersion = mode === "package" ? (row.installed_version || row.local) : row.local;
  return Boolean(localVersion && row.update);
}

function installButtonMeta(row, mode) {
  if (!isSoftwareInstalled(row, mode)) {
    return { label: "安装", cls: row.update ? "btn-primary" : "btn-subtle" };
  }
  if (hasSoftwareUpgrade(row, mode)) {
    return { label: "升级", cls: "btn-primary" };
  }
  return { label: "重装", cls: "btn-muted" };
}

function portablePanel() {
  const rows = getSortedAndPinnedRows("portable");
  const selectedRow = rows.find(r => r.id === selected.portable) || rows[0] || null;
  if (!selected.portable && selectedRow) selected.portable = selectedRow.id;

  const trs = rows.map(row => {
    const isSel = selected.portable === row.id ? "selected" : "";
    const installMeta = installButtonMeta(row, "portable");
    const isPinned = Boolean(row.pinned);
    const pinSvg = '<svg viewBox="0 0 16 16" width="13" height="13" fill="currentColor" aria-hidden="true"><path d="M9.828 1.172a1 1 0 0 1 1.414 0l3.586 3.586a1 1 0 0 1 0 1.414L12.7 8.3l-.354 2.828a1 1 0 0 1-1.7.58L8.243 9.305l-4.243 4.243a.75.75 0 0 1-1.06-1.06L7.182 8.245 4.78 5.843a1 1 0 0 1 .58-1.7L8.188 3.79l1.64-2.618Z"/></svg>';
    const pinBtn = `<button type="button" class="btn-pin ${isPinned ? 'is-pinned' : ''}" data-row-pin="portable" data-id="${esc(row.id)}" title="${isPinned ? '取消置顶' : '置顶此行'}">${pinSvg}</button>`;
    const dirDisplay = esc(row.directory);

    return `
      <tr data-id="${esc(row.id)}" data-mode="portable" class="${isSel} ${isPinned ? 'row-pinned' : ''}">
        <td style="max-width: 260px;">
          <div class="row-lead-tools">
            ${pinBtn}
            <span class="row-title-text" style="overflow: hidden; text-overflow: ellipsis; white-space: nowrap;" title="${esc(row.directory)}">${dirDisplay}</span>
          </div>
        </td>
        <td>
          <div class="row-repo-cell">
            <input type="text" id="repo-portable-${esc(row.id)}" class="table-input row-repo-input" data-row-repo="portable" data-id="${esc(row.id)}" value="${esc(row.repository)}" title="${esc(row.repository)}" placeholder="输入 GitHub 地址" spellcheck="false" autocomplete="off">
            <a href="${esc(safeHttpUrl(row.repository))}" target="_blank" rel="noopener noreferrer" class="link-btn repo-open-link" title="在浏览器中打开" tabindex="-1">↗</a>
          </div>
        </td>
        <td>${esc(row.local || "-")}</td>
        <td>${esc(row.latest || "尚未检查")}</td>
        <td style="text-align: center;"><button type="button" class="btn-default btn-xs" data-row-check="portable" data-id="${esc(row.id)}">检查</button></td>
        <td style="text-align: center;"><button type="button" class="btn-default btn-xs ${installMeta.cls}" data-row-install="portable" data-id="${esc(row.id)}">${installMeta.label}</button></td>
        <td style="text-align: center;"><button type="button" class="btn-default btn-xs" data-row-open="portable" data-dir="${esc(row.directory)}">打开目录</button></td>
        <td style="text-align: center;"><button type="button" class="btn-danger btn-xs" data-row-clear-backup="portable" data-id="${esc(row.id)}">清空安装备份</button></td>
      </tr>
    `;
  }).join("");

  return `
    <div class="row-space" style="margin-bottom: 10px;">
      <div class="row-flex">
        <button type="button" class="btn-primary" id="btn-portable-add-dir">选择解压目录添加</button>
        <button type="button" class="btn-default" data-check-all="portable">全部检查</button>
        <button type="button" class="btn-default" data-remove="portable">移除记录</button>
      </div>
      <button type="button" class="btn-subtle" data-open-library="portable">软件库</button>
    </div>

    <div class="table-container">
      <table class="data-table">
        <thead>
          <tr>
            ${renderSortableTh("portable", "directory", "软件安装目录", "width: 260px;")}
            ${renderSortableTh("portable", "repository", "GitHub 地址")}
            ${renderSortableTh("portable", "local", "本地版本", "width: 100px;")}
            ${renderSortableTh("portable", "latest", "最新版本", "width: 110px;")}
            <th style="width: 70px; text-align: center;">检查</th>
            <th style="width: 95px; text-align: center;">安装 / 更新</th>
            <th style="width: 85px; text-align: center;">打开目录</th>
            <th style="width: 110px; text-align: center;">清空安装备份</th>
          </tr>
        </thead>
        <tbody>
          ${trs || '<tr><td colspan="8" style="text-align: center; color: var(--text-secondary); padding: 20px;">暂无免安装软件记录，请点击上方“选择解压目录添加”或从“软件库”选择。</td></tr>'}
        </tbody>
      </table>
    </div>

    <div class="row-edit-box">
      <div class="row-flex">
        <span class="info-label" style="width: 120px;">GitHub 地址：</span>
        <input type="text" id="portable-edit-repo" class="input-flex" value="${esc(selectedRow ? selectedRow.repository : '')}">
      </div>
      <div class="row-flex">
        <span class="info-label" style="width: 120px;">额外保留文件 / 目录：</span>
        <input type="text" id="portable-edit-keep" class="input-flex" placeholder="选填，例如 config;data" value="${esc(selectedRow ? selectedRow.preserve : '')}">
      </div>
      <div class="row-flex">
        <span class="info-label" style="width: 120px;">对应包：</span>
        <input type="text" id="portable-edit-asset" class="input-flex" readonly value="${esc(selectedRow ? selectedRow.asset : '')}" placeholder="点击右侧检查后自动匹配">
        <button type="button" class="btn-primary" id="btn-portable-fetch-asset">检查 / 获取附件</button>
      </div>
    </div>
  `;
}

function packagePanel() {
  const rows = getSortedAndPinnedRows("package");
  const selectedRow = rows.find(r => r.id === selected.package) || rows[0] || null;
  if (!selected.package && selectedRow) selected.package = selectedRow.id;

  const trs = rows.map(row => {
    const isSel = selected.package === row.id ? "selected" : "";
    const hasUp = Boolean(row.update);
    const isPinned = Boolean(row.pinned);
    const pinSvg = '<svg viewBox="0 0 16 16" width="13" height="13" fill="currentColor" aria-hidden="true"><path d="M9.828 1.172a1 1 0 0 1 1.414 0l3.586 3.586a1 1 0 0 1 0 1.414L12.7 8.3l-.354 2.828a1 1 0 0 1-1.7.58L8.243 9.305l-4.243 4.243a.75.75 0 0 1-1.06-1.06L7.182 8.245 4.78 5.843a1 1 0 0 1 .58-1.7L8.188 3.79l1.64-2.618Z"/></svg>';
    const pinBtn = `<button type="button" class="btn-pin ${isPinned ? 'is-pinned' : ''}" data-row-pin="package" data-id="${esc(row.id)}" title="${isPinned ? '取消置顶' : '置顶此行'}">${pinSvg}</button>`;
    const displayName = softwareDisplayName(row);
    const nameDisplay = esc(displayName);
    const localVer = row.installed_version || (row.installed_dir ? "未知" : row.local || "未关联");
    const installMeta = installButtonMeta(row, "package");

    return `
      <tr data-id="${esc(row.id)}" data-mode="package" class="${isSel} ${isPinned ? 'row-pinned' : ''}">
        <td style="max-width: 180px;">
          <div class="row-lead-tools">
            ${pinBtn}
            <span class="row-title-text" style="overflow: hidden; text-overflow: ellipsis; white-space: nowrap;" title="${esc(displayName)}"><strong>${nameDisplay}</strong></span>
          </div>
        </td>
        <td>
          <div class="row-repo-cell">
            <input type="text" id="repo-package-${esc(row.id)}" class="table-input row-repo-input" data-row-repo="package" data-id="${esc(row.id)}" value="${esc(row.repository)}" title="${esc(row.repository)}" placeholder="输入 GitHub 地址" spellcheck="false" autocomplete="off">
            <a href="${esc(safeHttpUrl(row.repository))}" target="_blank" rel="noopener noreferrer" class="link-btn repo-open-link" title="在浏览器中打开" tabindex="-1">↗</a>
          </div>
        </td>
        <td><button type="button" class="link-text" data-associate-app="${esc(row.id)}">${esc(localVer)}</button></td>
        <td>
          <select id="pkg-version-${esc(row.id)}" class="table-select row-version-select" data-row-version="package" data-id="${esc(row.id)}" title="直接选择目标版本或跟随最新版">
            ${renderInlineVersionOptions(row)}
          </select>
        </td>
        <td>
          <select id="pkg-asset-${esc(row.id)}" class="table-select row-asset-select" data-row-asset="package" data-id="${esc(row.id)}" data-tag="${esc(row.selected_tag || row.latest || "")}" title="${esc(row.selected_asset || row.asset || "选择安装附件")}">
            ${renderInlineAssetOptions(row)}
          </select>
        </td>
        <td style="text-align: center;"><button type="button" class="btn-default btn-xs" data-row-check="package" data-id="${esc(row.id)}">检查</button></td>
        <td style="text-align: center;"><button type="button" class="btn-default btn-xs ${installMeta.cls}" data-row-install="package" data-id="${esc(row.id)}">${installMeta.label}</button></td>
        <td style="text-align: center;"><button type="button" class="btn-danger btn-xs" data-row-uninstall="package" data-id="${esc(row.id)}" ${row.installed_dir ? "" : "disabled"}>移至废纸篓</button></td>
      </tr>
    `;
  }).join("");

  return `
    <div class="row-flex" style="margin-bottom: 10px; flex-wrap: wrap;">
      <button type="button" class="btn-default" data-check-all="package">全部检查</button>
      <button type="button" class="btn-default" id="refresh-installed-btn">刷新本地版本</button>
      <button type="button" class="btn-primary" data-upgrade-all="package">下载全部待更新</button>
      <button type="button" class="btn-default" data-clean-all-downloads>清空全部下载包</button>
      <button type="button" class="btn-default" data-open-download-dir>打开下载目录</button>
      <button type="button" class="btn-default" data-remove="package">移除记录</button>
    </div>

    <div class="row-flex" style="margin: 8px 0 6px;">
      <span class="info-label">GitHub 地址：</span>
      <input type="text" id="add-package-input" placeholder="输入 GitHub 地址，例如 https://github.com/localsend/localsend" class="input-flex">
      <button type="button" class="btn-primary" id="btn-add-package">添加软件</button>
      <button type="button" class="btn-subtle" data-open-library="package">软件库</button>
    </div>

    <div class="meta-hint">本地版本来自 macOS 已安装软件记录；点击版本可关联软件。安装前会结束该程序已有进程。dmg 会装到本机应用程序目录，pkg 再打开安装向导。</div>

    <div class="table-container">
      <table class="data-table">
        <thead>
          <tr>
            ${renderSortableTh("package", "name", "软件", "width: 180px;")}
            ${renderSortableTh("package", "repository", "GitHub 地址")}
            ${renderSortableTh("package", "local", "本地安装版本", "width: 120px;")}
            ${renderSortableTh("package", "latest", "最新发布版本", "width: 140px;")}
            <th style="width: 230px;">安装附件</th>
            <th style="width: 70px; text-align: center;">检查</th>
            <th style="width: 70px; text-align: center;">安装</th>
            <th style="width: 70px; text-align: center;">卸载</th>
          </tr>
        </thead>
        <tbody>
          ${trs || '<tr><td colspan="8" style="text-align: center; color: var(--text-secondary); padding: 20px;">暂无安装向导软件记录，请输入 GitHub 地址添加或从软件库选用。</td></tr>'}
        </tbody>
      </table>
    </div>

    <div class="meta-hint">可直接切换目标版本与安装附件；新版优先匹配手选附件类型。批量下载遵循已保存的选择，不自动降级；卸载不删除个人配置。</div>
    <div class="meta-hint">填写 GitHub 地址添加软件，或选择一行检查、安装、更新。</div>
  `;
}

function renderCachedPanel(panelId, markup, cacheValue) {
  if (markup === cacheValue) return cacheValue;
  const panel = document.getElementById(panelId);
  if (!panel) return cacheValue;
  const scrollLeft = panel.querySelector?.(".table-container")?.scrollLeft || 0;
  panel.innerHTML = markup;
  const container = panel.querySelector?.(".table-container");
  if (scrollLeft && container) container.scrollLeft = scrollLeft;
  return markup;
}

function render() {
  if (!state) return;

  const pEnabled = Boolean(state.proxy_enabled);
  const proxyBadge = document.getElementById("proxy-badge");
  if (proxyBadge) {
    proxyBadge.textContent = pEnabled ? "代理：已启用" : "代理：直连";
    if (proxyBadge.classList) proxyBadge.classList.toggle("status-pill-accent", pEnabled);
  }
  const mirrorBadge = document.getElementById("mirror-badge");
  if (mirrorBadge && mirrorBadge.classList) {
    mirrorBadge.classList.toggle("hidden", !state.github_mirror);
  }
  document.getElementById("header-version-text").textContent = `管理器版本: v${state.version || '1.5.24'}`;

  const cliHasUp = state.projects && state.projects.cli && state.projects.cli.update;
  const plusHasUp = state.projects && state.projects.plus && state.projects.plus.update;
  const portHasUp = (state.portable || []).some(r => r.update);
  const pkgHasUp = (state.packages || []).some(row => hasSoftwareUpgrade(row, "package"));

  document.getElementById("dot-cli").classList.toggle("hidden", !cliHasUp);
  document.getElementById("dot-plus").classList.toggle("hidden", !plusHasUp);
  document.getElementById("dot-portable").classList.toggle("hidden", !portHasUp);
  document.getElementById("dot-package").classList.toggle("hidden", !pkgHasUp);

  const pkgInput = document.getElementById("add-package-input");
  const pkgInputValue = (pkgInput && document.activeElement === pkgInput) ? pkgInput.value : null;
  const dirCliInput = document.getElementById("dir-cli");
  const dirCliValue = (dirCliInput && document.activeElement === dirCliInput) ? dirCliInput.value : null;
  const dirPlusInput = document.getElementById("dir-plus");
  const dirPlusValue = (dirPlusInput && document.activeElement === dirPlusInput) ? dirPlusInput.value : null;
  const activeRepoEl = (document.activeElement && document.activeElement.dataset && document.activeElement.dataset.rowRepo) ? document.activeElement : null;
  const activeRepoInfo = activeRepoEl ? {
    mode: activeRepoEl.dataset.rowRepo,
    id: activeRepoEl.dataset.id,
    value: activeRepoEl.value,
    selectionStart: activeRepoEl.selectionStart,
    selectionEnd: activeRepoEl.selectionEnd,
  } : null;

  cliPanelMarkup = renderCachedPanel("panel-cli", projectCard("cli"), cliPanelMarkup);
  plusPanelMarkup = renderCachedPanel("panel-plus", projectCard("plus"), plusPanelMarkup);
  portablePanelMarkup = renderCachedPanel("panel-portable", portablePanel(), portablePanelMarkup);
  renderPackagePanel();

  if (pkgInputValue !== null) {
    const el = document.getElementById("add-package-input");
    if (el) el.value = pkgInputValue;
  }
  if (dirCliValue !== null) {
    const el = document.getElementById("dir-cli");
    if (el) el.value = dirCliValue;
  }
  if (dirPlusValue !== null) {
    const el = document.getElementById("dir-plus");
    if (el) el.value = dirPlusValue;
  }
  if (activeRepoInfo) {
    const el = document.getElementById(`repo-${activeRepoInfo.mode}-${activeRepoInfo.id}`)
      || (typeof document.querySelector === "function" ? document.querySelector(`input[data-row-repo="${activeRepoInfo.mode}"][data-id="${activeRepoInfo.id}"]`) : null);
    if (el) {
      el.value = activeRepoInfo.value;
      if (typeof el.focus === "function") el.focus();
      if (typeof activeRepoInfo.selectionStart === "number" && typeof activeRepoInfo.selectionEnd === "number" && typeof el.setSelectionRange === "function") {
        try {
          el.setSelectionRange(activeRepoInfo.selectionStart, activeRepoInfo.selectionEnd);
        } catch (_) {}
      }
    }
  }

  if (!settingsDirty) {
    document.getElementById("proxy-enabled").checked = pEnabled;
    document.getElementById("proxy-url").value = state.proxy || "";
    document.getElementById("mirror-use-proxy").checked = Boolean(state.mirror_use_proxy);
    if (!["github-source", "github-mirror"].includes(document.activeElement?.id)) {
      const mirror = state.github_mirror || "";
      document.getElementById("github-source").value = ["", "https://gh-proxy.com/", "https://ghfast.top/"].includes(mirror) ? mirror : "custom";
      document.getElementById("github-mirror").value = mirror;
      document.getElementById("github-mirror").disabled = document.getElementById("github-source").value !== "custom";
    }
    document.getElementById("download-dir").value = state.download_directory || "";
    document.getElementById("download-workers").value = state.download_workers || DEFAULT_WORKERS;
    document.getElementById("prerelease-enabled").checked = Boolean(state.prerelease);
  }
  applyVisibleTabs();
  if (activeTab === "package") preloadPackageOptions();
  document.getElementById("manager-current-ver").textContent = `管理器版本: v${state.version || '1.5.24'}`;

  const curWorkers = state.download_workers || DEFAULT_WORKERS;
  document.querySelectorAll(".quick-pill").forEach(pill => {
    pill.classList.toggle("active", parseInt(pill.dataset.workers, 10) === curWorkers);
  });
  syncBatchCheckButtons();
  syncBusyButtons();
}
