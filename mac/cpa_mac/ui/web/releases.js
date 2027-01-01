function isInlinePackageSelect(element) {
  return element?.dataset?.rowVersion === "package" || element?.dataset?.rowAsset === "package";
}

function renderPackagePanel() {
  if (savingInlineSelection || isInlinePackageSelect(document.activeElement)) return;
  const markup = packagePanel();
  if (markup === packagePanelMarkup) return;
  const panel = document.getElementById("panel-package");
  const scrollLeft = panel.querySelector(".table-container")?.scrollLeft || 0;
  panel.innerHTML = packagePanelMarkup = markup;
  if (scrollLeft) panel.querySelector(".table-container").scrollLeft = scrollLeft;
}

function renderInlineVersionOptions(row) {
  const cached = inlineReleases[row.id];
  const releases = cached?.releases || [];
  const selectedTag = row.selected_tag || "";
  let html = '<option value="">' + esc(row.latest || "最新") + "</option>";
  if (selectedTag && !releases.some(r => r.tag === selectedTag)) {
    html += '<option value="' + esc(selectedTag) + '" selected>' + esc(selectedTag) + "（固定）</option>";
  }
  releases.forEach(r => {
    if (r.tag === row.latest && !r.prerelease && selectedTag !== r.tag) return;
    const isSel = r.tag === selectedTag ? "selected" : "";
    html += '<option value="' + esc(r.tag) + '" ' + isSel + ">" + esc(r.tag) + (r.prerelease ? "（预发布）" : "") + "</option>";
  });
  if (cached?.has_more) {
    html += '<option value="__more__">加载更多历史版本…</option>';
  }
  return html;
}

function renderInlineAssetOptions(row, activeTag = row.selected_tag || row.latest || "") {
  const cached = inlineAssets[row.id]?.[activeTag];
  const assets = cached?.assets || [];
  const autoName = row.asset || cached?.recommended || "";
  const selectedAsset = row.selected_asset || (row.preferred_asset ? autoName : "");
  const defaultLabel = row.preferred_asset ? "清除附件偏好（自动推荐）" : "自动推荐";
  let html = '<option value="">' + defaultLabel + "</option>";
  if (selectedAsset && !assets.some(a => a.name === selectedAsset)) {
    html += '<option value="' + esc(selectedAsset) + '" selected>' + esc(selectedAsset) + "</option>";
  }
  assets.forEach(a => {
    const isSel = a.name === selectedAsset ? "selected" : "";
    const sizeText = a.size ? " · " + (a.size / 1048576).toFixed(1) + " MB" : "";
    html += '<option value="' + esc(a.name) + '" ' + isSel + ">" + esc(a.name) + sizeText + "</option>";
  });
  return html;
}

function syncInlinePackageSelect(select, row) {
  if (select.dataset.rowVersion === "package") {
    select.innerHTML = renderInlineVersionOptions(row);
    select.value = row.selected_tag || "";
  } else {
    select.innerHTML = renderInlineAssetOptions(row);
    select.dataset.tag = row.selected_tag || row.latest || "";
    select.title = row.selected_asset || row.asset || "选择安装附件";
  }
}

function clearInlineOptions(id) {
  delete inlineReleases[id];
  delete inlineAssets[id];
  delete inlineFailedAt[id];
}

function releaseRequest(row, params) {
  const body = {id: row.id, repository: row.repository, ...params};
  if (row.prerelease_once) body.prerelease_once = true;
  return body;
}

let releaseGeneration = 0;
async function preloadRowOptions(id, repository) {
  const generation = releaseGeneration;
  const source = state.packages.find(row => row.id === id && row.repository === repository);
  if (!source || inlineLoading[id]) return;
  const stale = () => generation !== releaseGeneration || closing
    || !state.packages.some(row => row.id === id && row.repository === repository && row.prerelease_once === source.prerelease_once);
  const failedAt = inlineFailedAt[id];
  if (failedAt && (Date.now() - failedAt) < INLINE_FAIL_BACKOFF_MS) return;
  inlineLoading[id] = true;
  try {
    if (!inlineReleases[id]) {
      const res = await api("/api/software/package/release-options", releaseRequest(source, {page: 1}));
      if (stale()) return;
      inlineReleases[id] = res;
      const vSelect = document.getElementById("pkg-version-" + id);
      const row = (state.packages || []).find(p => p.id === id);
      if (vSelect && row && !savingInlineSelection && document.activeElement !== vSelect) {
        syncInlinePackageSelect(vSelect, row);
      }
    }
    const current = (state.packages || []).find(p => p.id === id);
    const currentTag = current?.selected_tag || current?.latest || "";
    if (currentTag && (!inlineAssets[id] || !inlineAssets[id][currentTag])) {
      const aRes = await api("/api/software/package/release-assets", releaseRequest(current, {tag: currentTag}));
      if (stale()) return;
      if (!inlineAssets[id]) inlineAssets[id] = {};
      inlineAssets[id][currentTag] = aRes;
      const aSelect = document.getElementById("pkg-asset-" + id);
      const row = (state.packages || []).find(p => p.id === id);
      if (aSelect && row && (row.selected_tag || row.latest) === currentTag && !savingInlineSelection && document.activeElement !== aSelect) {
        syncInlinePackageSelect(aSelect, row);
      }
    }
    delete inlineFailedAt[id];
  } catch (_) {
    if (!stale()) inlineFailedAt[id] = Date.now();
  } finally {
    delete inlineLoading[id];
  }
}

let preloadQueueRunning = false;
function preloadPackageOptions() {
  if (closing || updatingManager || document.hidden || !state?.packages || activeTab !== "package" || preloadQueueRunning) return;
  const now = Date.now();
  const candidates = state.packages.filter(row => {
    if (inlineLoading[row.id]) return false;
    const failedAt = inlineFailedAt[row.id];
    if (failedAt && (now - failedAt) < INLINE_FAIL_BACKOFF_MS) return false;
    const tag = row.selected_tag || row.latest || "";
    return !inlineReleases[row.id] || (tag && (!inlineAssets[row.id] || !inlineAssets[row.id][tag]));
  });
  if (!candidates.length) return;
  preloadQueueRunning = true;
  const queue = candidates.slice();
  const workers = Array.from({ length: Math.min(INLINE_PRELOAD_CONCURRENCY, queue.length) }, async () => {
    while (queue.length && !closing && !updatingManager && !document.hidden && activeTab === "package") {
      const row = queue.shift();
      await preloadRowOptions(row.id, row.repository);
    }
  });
  Promise.all(workers).finally(() => { preloadQueueRunning = false; });
}

async function handleInlineVersionChange(event) {
  const select = event.target;
  const id = select.dataset.id;
  const row = (state.packages || []).find(p => p.id === id);
  if (!row) return;

  if (select.value === "__more__") {
    if (savingInlineSelection) {
      syncInlinePackageSelect(select, row);
      return;
    }
    const prevVal = row.selected_tag || "";
    const hadFocus = document.activeElement === select;
    savingInlineSelection = true;
    select.disabled = true;
    try {
      const currentPage = inlineReleases[id]?.page || 1;
      const res = await api("/api/software/package/release-options", releaseRequest(row, {page: currentPage + 1}));
      if (!inlineReleases[id]) inlineReleases[id] = { releases: [], page: 1, has_more: false };
      const seen = new Set(inlineReleases[id].releases.map(r => r.tag));
      inlineReleases[id].releases.push(...res.releases.filter(r => !seen.has(r.tag)));
      inlineReleases[id].page = res.page;
      inlineReleases[id].has_more = res.has_more;
      select.innerHTML = renderInlineVersionOptions(row);
      select.value = prevVal;
      logLine(softwareDisplayName(row) + "：已加载更多历史版本（第 " + res.page + " 页）。");
    } catch (error) {
      logLine(softwareDisplayName(row) + "：加载历史版本失败：" + error.message);
      select.innerHTML = renderInlineVersionOptions(row);
      select.value = prevVal;
    } finally {
      savingInlineSelection = false;
      select.disabled = false;
      if (hadFocus && document.activeElement === document.body) select.focus({preventScroll: true});
    }
    return;
  }

  await saveInlineSelection(row, select, {tag: select.value});
}

async function handleInlineAssetChange(event) {
  const select = event.target;
  const id = select.dataset.id;
  const row = (state.packages || []).find(p => p.id === id);
  if (!row) return;

  const newAsset = select.value;
  const versionSelect = document.getElementById("pkg-version-" + id);
  const currentTag = newAsset ? select.dataset.tag || row.selected_tag || row.latest || "" :
    versionSelect?.value ?? row.selected_tag ?? "";
  await saveInlineSelection(row, select, {tag: currentTag, asset: newAsset});
}

async function saveInlineSelection(row, select, choice) {
  if (savingInlineSelection) {
    syncInlinePackageSelect(select, row);
    return;
  }
  const {id} = row;
  const versionSelect = document.getElementById("pkg-version-" + id);
  const assetSelect = document.getElementById("pkg-asset-" + id);
  const editingAsset = "asset" in choice;
  const label = editingAsset ? "安装附件" : "目标版本";
  const hadFocus = document.activeElement === select;
  savingInlineSelection = true;
  if (versionSelect) versionSelect.disabled = true;
  if (assetSelect) assetSelect.disabled = true;

  try {
    const result = await api("/api/software/package/select-release", releaseRequest(row, choice));
    if (editingAsset) delete inlineAssets[id];
    publishState(result, false);
    const value = editingAsset ? choice.asset || "推荐附件" : choice.tag || "最新版";
    logLine(`${softwareDisplayName(row)}：已切换${label}为 ${value}。`);
  } catch (error) {
    const action = editingAsset ? "切换附件" : "切换版本";
    reportFailure(`${softwareDisplayName(row)}：${action}失败`, error);
  } finally {
    const current = (state.packages || []).find(item => item.id === id);
    [versionSelect, assetSelect].filter(Boolean).forEach(control => {
      if (current) syncInlinePackageSelect(control, current);
      control.disabled = false;
    });
    savingInlineSelection = false;
    if (hadFocus && document.activeElement === document.body) select.focus({preventScroll: true});
    render();
  }
}

let savingRowRepo = false;
async function handleRowRepoChange(event) {
  const input = event.target;
  const mode = input?.dataset?.rowRepo;
  const id = input?.dataset?.id;
  if (!mode || !id || savingRowRepo) return;
  const list = mode === "portable" ? (state.portable || []) : (state.packages || []);
  const row = list.find(item => item.id === id);
  if (!row) return;

  const newRepo = (input.value || "").trim();
  if (!newRepo) {
    showMessage("GitHub 地址不能为空。");
    input.value = row.repository;
    return;
  }
  if (newRepo === row.repository) {
    return;
  }

  savingRowRepo = true;
  try {
    const res = await api(`/api/software/${mode}/edit`, { id, repository: newRepo });
    if (res && res.error) throw new Error(res.error);
    clearInlineOptions(id);
    delete inlineLoading[id];
    publishState(res);
    logLine(`[${mode === "portable" ? "免安装软件" : "安装向导软件"}] 已更新 GitHub 地址为：${newRepo}`);
  } catch (error) {
    input.value = row.repository;
    reportFailure("更新 GitHub 地址失败", error);
  } finally {
    savingRowRepo = false;
  }
}
