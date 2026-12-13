function safeHttpUrl(value) {
  const text = String(value ?? "").trim();
  if (!/^https?:\/\/[^\s"'<>]+$/i.test(text)) return "#";
  return text;
}

async function openUrl(url) {
  const safe = safeHttpUrl(url);
  if (safe === "#") return;
  try {
    await api("/api/open", {path: safe});
  } catch (_) {
    window.open(safe, "_blank", "noopener,noreferrer");
  }
}

function buttonActionKey(button) {
  if (button.tagName && button.tagName !== "BUTTON") return "";
  if (button.id) return `id:${button.id}`;
  const entries = Object.entries(button.dataset || {}).sort(([left], [right]) => left.localeCompare(right));
  return entries.length ? JSON.stringify(entries) : "";
}

function setButtonDisabled(button, disabled) {
  const busy = busyButtonStates.get(button);
  if (busy) busy.disabled = disabled;
  button.disabled = busy ? true : disabled;
}

function markButtonBusy(button, buttons) {
  if (!busyButtonStates.has(button)) {
    busyButtonStates.set(button, {disabled: Boolean(button.disabled)});
    buttons.add(button);
  }
  button.disabled = true;
  button.setAttribute?.("aria-busy", "true");
}

function syncBusyButtons() {
  document.querySelectorAll("button").forEach(button => {
    const buttons = pendingButtonActions.get(buttonActionKey(button));
    if (buttons) markButtonBusy(button, buttons);
  });
}

function syncBatchCheckButtons() {
  document.querySelectorAll("button[data-row-check]").forEach(button => {
    const checking = batchCheckRows[button.dataset.rowCheck].has(button.dataset.id);
    button.textContent = checking ? "检查中" : "检查";
    setButtonDisabled(button, checking);
  });
}

async function withBusyButton(button, action) {
  const key = buttonActionKey(button);
  if (button.disabled || (key && pendingButtonActions.has(key))) return;
  if (!key) return await action();
  const buttons = new Set();
  pendingButtonActions.set(key, buttons);
  markButtonBusy(button, buttons);
  try {
    return await action();
  } finally {
    pendingButtonActions.delete(key);
    buttons.forEach(current => {
      current.disabled = busyButtonStates.get(current).disabled;
      current.removeAttribute?.("aria-busy");
      busyButtonStates.delete(current);
    });
  }
}

function onBusyClick(button, action) {
  button.addEventListener("click", event => withBusyButton(button, () => action(event)));
}

function getToastContainer() {
  let container = document.getElementById("toast-container");
  if (!container && document.body) {
    if (typeof document.createElement === "function") {
      container = document.createElement("div");
      container.id = "toast-container";
      container.className = "toast-container";
      document.body.appendChild(container);
    }
  }
  return container;
}

function showToast(message, type = null, duration = null, record = true) {
  const text = String(message ?? "").trim();
  if (!text) return;

  const container = getToastContainer();
  if (!container) return;

  if (!type) {
    if (/成功|已保存|已清理|已复制|已重置|已添加/.test(text)) {
      type = "success";
    } else if (/失败|错误|异常/.test(text)) {
      type = "error";
    } else if (/已被其他程序占用|已有任务正在执行|请先|不能为空|未找到|未检测到|不能/.test(text)) {
      type = "warning";
    } else {
      type = "info";
    }
  }

  if (record) logLine(text, type === "error" ? "错误" : type === "warning" ? "警告" : "信息");
  const stayMs = duration !== null ? duration : ((type === "error" || type === "warning") ? 5000 : 3500);

  if (container.dataset) container.dataset.lastToast = text;
  container.lastToast = { message: text, type };

  if (typeof document.createElement !== "function") {
    container.textContent = text;
    return;
  }

  if (container.children && typeof container.removeChild === "function") {
    while (container.children.length >= 4) {
      container.removeChild(container.children[0]);
    }
  }

  const toast = document.createElement("div");
  toast.className = "toast toast-" + type;

  const iconMap = {
    success: '<svg viewBox="0 0 16 16" width="13" height="13" fill="currentColor" aria-hidden="true"><path d="M13.78 4.22a.75.75 0 0 1 0 1.06l-7.25 7.25a.75.75 0 0 1-1.06 0L2.22 9.28a.751.751 0 0 1 .018-1.042.751.751 0 0 1 1.042-.018L6 10.94l6.72-6.72a.75.75 0 0 1 1.06 0Z"/></svg>',
    error: '<svg viewBox="0 0 16 16" width="13" height="13" fill="currentColor" aria-hidden="true"><path d="M3.72 3.72a.75.75 0 0 1 1.06 0L8 6.94l3.22-3.22a.75.75 0 1 1 1.06 1.06L9.06 8l3.22 3.22a.75.75 0 1 1-1.06 1.06L8 9.06l-3.22 3.22a.75.75 0 0 1-1.06-1.06L6.94 8 3.72 4.78a.75.75 0 0 1 0-1.06Z"/></svg>',
    warning: '<svg viewBox="0 0 16 16" width="13" height="13" fill="currentColor" aria-hidden="true"><path d="M8 2.25a.75.75 0 0 1 .75.75v5.5a.75.75 0 0 1-1.5 0V3a.75.75 0 0 1 .75-.75Zm0 9.75a1 1 0 1 0 0 2 1 1 0 0 0 0-2Z"/></svg>',
    info: '<svg viewBox="0 0 16 16" width="13" height="13" fill="currentColor" aria-hidden="true"><path d="M8 2.5a1 1 0 1 0 0 2 1 1 0 0 0 0-2Zm-.75 4a.75.75 0 0 1 1.5 0v6a.75.75 0 0 1-1.5 0v-6Z"/></svg>'
  };

  toast.innerHTML = '<span class="toast-icon">' + (iconMap[type] || "") + '</span>' +
    '<span class="toast-message">' + esc(text) + '</span>' +
    '<button type="button" class="toast-close" aria-label="关闭">&times;</button>';

  let timer = null;
  const closeToast = () => {
    if (timer) { clearTimeout(timer); timer = null; }
    if (toast.classList.contains("toast-hide")) return;
    toast.classList.remove("toast-show");
    toast.classList.add("toast-hide");
    setTimeout(() => {
      if (toast.parentNode && typeof toast.parentNode.removeChild === "function") {
        toast.parentNode.removeChild(toast);
      }
    }, 260);
  };

  const closeBtn = toast.querySelector ? toast.querySelector(".toast-close") : null;
  if (closeBtn) closeBtn.onclick = closeToast;

  timer = setTimeout(closeToast, stayMs);
  toast.onmouseenter = () => { if (timer) { clearTimeout(timer); timer = null; } };
  toast.onmouseleave = () => { if (!timer) { timer = setTimeout(closeToast, 1200); } };

  if (typeof container.appendChild === "function") {
    container.appendChild(toast);
  }

  if (typeof requestAnimationFrame === "function") {
    requestAnimationFrame(() => toast.classList.add("toast-show"));
  } else {
    setTimeout(() => toast.classList.add("toast-show"), 10);
  }
}

function showMessage(message, type = null) {
  showToast(message, type);
  return Promise.resolve();
}

let activeConfirmFinish = null;

function confirmAction(message, title = "操作确认") {
  if (typeof window !== "undefined" && window.__mockConfirm !== undefined) {
    return Promise.resolve(window.__mockConfirm);
  }
  const modal = document.getElementById("confirm-modal");
  if (!modal) {
    return Promise.resolve(typeof confirm === "function" ? confirm(message) : true);
  }
  if (activeConfirmFinish) activeConfirmFinish(false);

  const msgEl = document.getElementById("confirm-modal-message");
  const titleEl = document.getElementById("confirm-modal-title");
  const okBtn = document.getElementById("confirm-modal-ok");
  const cancelBtn = document.getElementById("confirm-modal-cancel");
  const closeBtn = document.getElementById("confirm-modal-close");

  if (titleEl) titleEl.textContent = title;
  if (msgEl) msgEl.textContent = message;

  const badgeEl = document.getElementById("confirm-modal-badge");
  const isDestructive = /清空|移至废纸篓|移出|重置/.test(message);
  if (okBtn) {
    okBtn.className = isDestructive ? "btn-danger" : "btn-primary";
  }
  if (badgeEl) {
    badgeEl.textContent = isDestructive ? "!" : "?";
    if (badgeEl.classList) badgeEl.classList.toggle("is-danger", isDestructive);
  }

  modal.classList.remove("hidden");
  if (okBtn) okBtn.focus();

  return new Promise(resolve => {
    let resolved = false;
    const cleanup = () => {
      if (typeof document.removeEventListener === "function") {
        document.removeEventListener("keydown", onKeyDown);
      }
      modal.classList.add("hidden");
      if (activeConfirmFinish === finish) activeConfirmFinish = null;
    };
    const finish = result => {
      if (resolved) return;
      resolved = true;
      cleanup();
      resolve(result);
    };
    activeConfirmFinish = finish;

    const onKeyDown = event => {
      if (event.key === "Escape") {
        event.preventDefault();
        finish(false);
      } else if (event.key === "Enter") {
        event.preventDefault();
        finish(true);
      }
    };

    if (okBtn) okBtn.onclick = () => finish(true);
    if (cancelBtn) cancelBtn.onclick = () => finish(false);
    if (closeBtn) closeBtn.onclick = () => finish(false);
    modal.onclick = event => {
      if (event.target === modal) finish(false);
    };
    if (typeof document.addEventListener === "function") {
      document.addEventListener("keydown", onKeyDown);
    }
  });
}

let activePromptFinish = null;

async function promptText(message, secret = false) {
  if (!usesNativeBridge) return prompt(message);
  const modal = document.getElementById("input-modal");
  const input = document.getElementById("input-modal-value");
  if (activePromptFinish) activePromptFinish(null);
  document.getElementById("input-modal-message").textContent = message;
  input.value = "";
  input.type = secret ? "password" : "text";
  modal.classList.remove("hidden");
  input.focus();
  return new Promise(resolve => {
    let settled = false;
    const done = value => {
      if (settled) return;
      settled = true;
      modal.classList.add("hidden");
      if (activePromptFinish === done) activePromptFinish = null;
      resolve(value);
    };
    activePromptFinish = done;
    document.getElementById("input-modal-ok").onclick = () => done(input.value);
    document.getElementById("input-modal-cancel").onclick = () => done(null);
    modal.onclick = event => {
      if (event.target === modal) done(null);
    };
    input.onkeydown = event => {
      if (event.key === "Enter") done(input.value);
      if (event.key === "Escape") done(null);
    };
  });
}

async function openLibrary(mode) {
  libraryTargetMode = mode;
  librarySelectedRepo = null;
  const modal = document.getElementById("library-modal");
  modal.classList.remove("hidden");
  setButtonDisabled(document.getElementById("library-add-selected"), true);
  setButtonDisabled(document.getElementById("library-open-page"), true);

  const select = document.getElementById("library-category-select");
  const options = ['<option value="全部">全部</option>'];
  if (state.categories) {
    state.categories.forEach(cat => {
      if (cat !== "全部") {
        options.push(`<option value="${esc(cat)}">${esc(cat)}</option>`);
      }
    });
  }
  select.innerHTML = options.join("");

  await queryLibrary();
}

async function queryLibrary() {
  const queryId = ++libraryQueryId;
  const cat = document.getElementById("library-category-select").value;
  const q = document.getElementById("library-search-input").value.trim();
  const searchGh = document.getElementById("library-search-github").checked;
  const tbody = document.getElementById("library-table-body");
  librarySelectedRepo = null;
  setButtonDisabled(document.getElementById("library-add-selected"), true);
  setButtonDisabled(document.getElementById("library-open-page"), true);
  document.getElementById("library-count-text").textContent = "正在查询…";
  tbody.innerHTML = '<tr><td colspan="4" style="text-align: center; color: var(--text-secondary); padding: 20px;">正在加载软件库…</td></tr>';

  try {
    const res = await api("/api/catalog", {category: cat, query: q, search_github: searchGh});
    if (queryId !== libraryQueryId) return;
    const items = res.items || [];
    document.getElementById("library-count-text").textContent = `显示 ${items.length} / ${res.total ?? items.length} 款软件；已添加的软件不会重复添加。`;

    if (!items.length) {
      tbody.innerHTML = '<tr><td colspan="4" style="text-align: center; color: var(--text-secondary); padding: 20px;">未找到匹配的软件。</td></tr>';
      return;
    }

    const currentRows = state[libraryTargetMode === "portable" ? "portable" : "packages"] || [];
    const isListed = repo => currentRows.some(r => String(r.repository).toLowerCase() === String(repo).toLowerCase());

    tbody.innerHTML = items.map(item => {
      const added = isListed(item.repository);
      const btn = added
        ? '<button type="button" class="btn-default btn-xs" disabled>已添加</button>'
        : `<button type="button" class="btn-primary btn-xs" data-lib-add-repo="${esc(item.repository)}" data-lib-add-name="${esc(item.name)}">添加</button>`;

      return `
        <tr data-lib-repo="${esc(item.repository)}" data-lib-name="${esc(item.name)}">
          <td><strong>${esc(item.name)}</strong></td>
          <td>${esc(item.description)}</td>
          <td><a href="${esc(safeHttpUrl(item.repository))}" target="_blank" rel="noopener noreferrer" class="link-text">${esc(item.repository)}</a></td>
          <td style="text-align: center;">${btn}</td>
        </tr>
      `;
    }).join("");
    syncBusyButtons();
  } catch (err) {
    if (queryId !== libraryQueryId) return;
    reportFailure("软件库查询失败", err, false);
    document.getElementById("library-count-text").textContent = "查询失败，请检查提示后重试。";
    tbody.innerHTML = `<tr><td colspan="4" style="text-align: center; color: var(--danger); padding: 20px;">加载出错: ${esc(err.message || String(err))}</td></tr>`;
  }
}

async function openAssociateModal(recordId) {
  associateTargetId = recordId;
  const row = (state.packages || []).find(r => r.id === recordId);
  if (!row) return;

  document.getElementById("associate-modal-title").textContent = `关联已安装软件 — ${softwareDisplayName(row)}`;
  document.getElementById("associate-search-input").value = "";
  setButtonDisabled(document.getElementById("associate-confirm-btn"), true);
  document.getElementById("associate-modal").classList.remove("hidden");

  const tbody = document.getElementById("associate-table-body");
  tbody.innerHTML = '<tr><td colspan="3" style="text-align: center; color: var(--text-secondary); padding: 20px;">正在扫描本机已安装软件…</td></tr>';

  try {
    const res = await api("/api/installed-apps");
    installedAppsCache = res.apps || [];
    renderAssociateList("");
  } catch (err) {
    reportFailure("扫描已安装软件失败", err, false);
    tbody.innerHTML = `<tr><td colspan="3" style="text-align: center; color: var(--danger); padding: 20px;">扫描出错: ${esc(err.message)}</td></tr>`;
  }
}

function renderAssociateList(query) {
  const tbody = document.getElementById("associate-table-body");
  const q = (query || "").toLowerCase();
  const filtered = installedAppsCache.filter(app => {
    if (!q) return true;
    return app.name.toLowerCase().includes(q) || app.directory.toLowerCase().includes(q);
  });

  if (!filtered.length) {
    tbody.innerHTML = '<tr><td colspan="3" style="text-align: center; color: var(--text-secondary); padding: 20px;">未找到匹配的本机已安装软件。</td></tr>';
    return;
  }

  tbody.innerHTML = filtered.map(app => `
    <tr data-app-id="${esc(app.id)}" data-app-name="${esc(app.name)}" data-app-ver="${esc(app.version)}" data-app-dir="${esc(app.directory)}">
      <td><strong>${esc(app.name)}</strong></td>
      <td>${esc(app.version || "未知")}</td>
      <td style="color: var(--text-secondary);">${esc(app.directory)}</td>
    </tr>
  `).join("");
}
