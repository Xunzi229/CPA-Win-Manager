function frontendScripts(directory) {
  const html = fs.readFileSync(path.join(directory, "index.html"), "utf8");
  return [...html.matchAll(/<script src="\/([\w-]+\.js)"><\/script>/g)]
    .map(match => fs.readFileSync(path.join(directory, match[1]), "utf8"));
}

const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const test = require("node:test");
const vm = require("node:vm");

function element(dataset = {}) {
  const classes = new Set(["hidden"]);
  const listeners = {};
  return {
    dataset, listeners, style: {}, value: "", checked: false, textContent: "", innerHTML: "", focus: () => {},
    querySelector: () => null,
    classList: {
      add: name => classes.add(name),
      remove: name => classes.delete(name),
      contains: name => classes.has(name),
      toggle: (name, hidden) => hidden ? classes.add(name) : classes.delete(name)
    },
    addEventListener: (name, callback) => {
      const previous = listeners[name];
      listeners[name] = previous ? async event => {
        await previous(event);
        await callback(event);
      } : callback;
    }
  };
}

async function loadFrontend(directory, native = true, fixtures = {}) {
  const html = fs.readFileSync(path.join(directory, "index.html"), "utf8");
  const nodes = Object.fromEntries([...html.matchAll(/id="([^"]+)"/g)].map(match => [match[1], element()]));
  Object.entries(nodes).forEach(([id, node]) => { node.id = id; });
  (fixtures.packages || []).forEach(pkg => {
    nodes[`pkg-version-${pkg.id}`] = element({rowVersion: "package", id: pkg.id});
    nodes[`pkg-asset-${pkg.id}`] = element({rowAsset: "package", id: pkg.id});
    nodes[`repo-package-${pkg.id}`] = element({rowRepo: "package", id: pkg.id});
    nodes[`repo-package-${pkg.id}`].value = pkg.repository || "";
  });
  (fixtures.portable || []).forEach(item => {
    nodes[`repo-portable-${item.id}`] = element({rowRepo: "portable", id: item.id});
    nodes[`repo-portable-${item.id}`].value = item.repository || "";
  });
  nodes["add-package-input"] = element();
  const tabs = ["cli", "plus", "portable", "package"].map(tab => element({tab}));
  nodes["main-tabs"].children = [...html.matchAll(/<button [^>]*data-tab="([^"]+)"/g)]
    .map(([, key]) => tabs.find(tab => tab.dataset.tab === key));
  nodes["feature-options"].children = [...html.matchAll(/class="feature-option" data-tab="([^"]+)"/g)]
    .map(([, tab]) => element({tab}));
  for (const list of [nodes["main-tabs"], nodes["feature-options"]]) {
    list.insertBefore = (row, before) => {
      list.children.splice(list.children.indexOf(row), 1);
      list.children.splice(list.children.indexOf(before), 0, row);
    };
  }
  const settingsTabs = [...html.matchAll(/<button id="(settings-tab-[^"]+)"[^>]+aria-controls="([^"]+)"[^>]*>([^<]+)<\/button>/g)]
    .map(([, id, panel, label]) => {
      const attributes = {"aria-controls": panel};
      return Object.assign(nodes[id], {textContent: label,
        getAttribute: key => attributes[key], setAttribute: (key, value) => { attributes[key] = value; }});
    });
  const pills = [1, 2, 4, 8, 16].map(workers => element({workers: String(workers)}));
  const documentListeners = {};
  const windowListeners = {};
  const calls = [];
  const requests = [];
  const intervals = [];
  const snapshot = {
    version: "1.5.14", proxy_enabled: false, proxy: "http://127.0.0.1:7890",
    download_directory: "/tmp/cpa-downloads", download_workers: 4, prerelease: false,
    visible_tabs: fixtures.visibleTabs, tab_order: fixtures.tabOrder,
    projects: Object.fromEntries(["cli", "plus"].map(key => [key, {
      key, title: key, repo: "https://github.com/example/project", directory: "/tmp/" + key,
      installed: false, service: "未安装", endpoint: "", latest: "", asset: "", local: "",
      last_check: fixtures.lastCheck !== undefined ? fixtures.lastCheck : (Date.now() / 1000),
      ...(fixtures.projects || {})[key]
    }])), portable: fixtures.portable || [], packages: fixtures.packages || [], categories: ["全部"], catalog: []
  };
  const invoke = async (command, args) => {
    calls.push({command, args});
    if (fixtures.invoke) {
      const result = await fixtures.invoke(command, args);
      if (result !== undefined) return result;
    }
    if (command === "plugin:dialog|message") return fixtures.confirm === false ? "Cancel" : "Ok";
    if (command === "save_settings") Object.assign(snapshot, {visible_tabs: args.visible_tabs, tab_order: args.tab_order});
    if (command === "get_state" || command === "save_settings") return snapshot;
    if (command === "scan_installed_apps") return {apps: fixtures.apps || []};
    if (command === "get_catalog") return fixtures.catalog ? fixtures.catalog(args) : {items: [], total: 0};
    if (command === "get_job") return fixtures.job || {done: true, progress: 100, lines: ["安装完成"]};
    if (command === "check_manager_update") return {has_update: false};
    return {ok: true, deleted: 2};
  };
  const storage = fixtures.localStorage || {};
  const localStorageMock = {
    getItem: key => storage[key] ?? null,
    setItem: (key, value) => { storage[key] = String(value); },
    removeItem: key => { delete storage[key]; },
    clear: () => { Object.keys(storage).forEach(k => delete storage[k]); }
  };
  const context = vm.createContext({
    console, setTimeout: callback => { callback(); }, setInterval: callback => { intervals.push(callback); },
    localStorage: localStorageMock,
    alert: () => {}, confirm: () => true,
    addEventListener: (name, callback) => { windowListeners[name] = callback; },
    document: {
      body: element(),
      getElementById: identity => nodes[identity] || null,
      querySelectorAll: selector => selector === ".main-tabs button" ? nodes["main-tabs"].children :
        selector === ".settings-tabs button" ? settingsTabs : selector === ".quick-pill" ? pills : [],
      addEventListener: (name, callback) => { documentListeners[name] = callback; }
    },
    fetch: async (url, options) => {
      requests.push({url, options});
      if (native) throw new Error("原生模式不应请求 HTTP 接口");
      return {ok: true, json: async () => url.startsWith("/api/job/") ? {done: true, lines: []} : snapshot};
    }
  });
  vm.runInContext("globalThis.window = globalThis; globalThis.localStorage = localStorage;", context);
  context.window.__mockConfirm = fixtures.confirm !== undefined ? fixtures.confirm : true;
  if (native) {
    context.__TAURI__ = {core: {invoke}};
    vm.runInContext("Object.defineProperty(window, 'isTauri', {value: true})", context);
  }
  for (const script of frontendScripts(directory)) vm.runInContext(script, context);
  documentListeners.DOMContentLoaded();
  await new Promise(resolve => setImmediate(resolve));
  return {context, calls, requests, nodes, tabs, pills, intervals, body: context.document.body, documentListeners, windowListeners};
}

for (const relative of ["cpa_mac/ui/web"]) {
  test(`${relative}: 下载时显示长条，传输结束后立即收起`, async () => {
    const transfer = {mode: "portable", id: "a", received: 3 * 1048576, total: 4 * 1048576};
    const jobs = [
      {progress: 55, transfer},
      {progress: 60, transfer: {...transfer, total: 0}},
      {progress: 80, transfer: null},
      {done: true, progress: 100}
    ];
    const observed = [];
    const hidden = [];
    const app = await loadFrontend(directory, true, {invoke(command) {
      if (command !== "get_job") return;
      observed.push(app.nodes["progress-amount"].textContent);
      hidden.push(app.nodes["progress-container"].classList.contains("hidden"));
      return jobs.shift();
    }});
    app.nodes["progress-bar"].removeAttribute = function(name) { delete this[name]; };
    await app.context.poll("download");
    assert.match(observed[1], /3.00 MB \/ 4.00 MB · 75%/);
    assert.match(observed[2], /已下载 3.00 MB/);
    assert.deepEqual(hidden, [true, false, false, true]);
    assert.equal(app.nodes["progress-container"].classList.contains("hidden"), true);
  });

  test(`${relative}: 打开应用时若距上次检查超过12小时则自动触发检查最新版本并记录时间`, async () => {
    const thirteenHoursAgo = (Date.now() - 13 * 3600 * 1000) / 1000;
    const app = await loadFrontend(directory, true, {
      visibleTabs: ["cli", "plus"], lastCheck: thirteenHoursAgo,
      invoke: async (command, args) => {
        if (command === "project_action") {
          return {job_id: "test-job-" + args.key};
        }
        if (command === "get_job") {
          return {done: true, progress: 100, lines: ["检查完成"]};
        }
      }
    });

    for (let i = 0; i < 20; i++) {
      if (app.calls.filter(c => c.command === "project_action" && c.args?.action === "check").length >= 2) break;
      await new Promise(r => setImmediate(r));
    }

    const checkCalls = app.calls.filter(c => c.command === "project_action" && c.args?.action === "check");
    assert.equal(checkCalls.length, 2, "应依次自动检查 cli 与 plus");
    assert.equal(checkCalls[0].args.key, "cli");
    assert.equal(checkCalls[1].args.key, "plus");

    assert.ok(Number(app.context.localStorage.getItem("cpa_last_check_cli")) > 0);
    assert.ok(Number(app.context.localStorage.getItem("cpa_last_check_plus")) > 0);
  });

  test(`${relative}: 打开应用时若距上次检查不足12小时则不触发自动检查`, async () => {
    const oneHourAgo = (Date.now() - 3600 * 1000) / 1000;
    const app = await loadFrontend(directory, true, {
      visibleTabs: ["cli", "plus"], lastCheck: oneHourAgo
    });
    for (let i = 0; i < 10; i++) {
      await new Promise(r => setImmediate(r));
    }
    const checkCalls = app.calls.filter(c => c.command === "project_action" && c.args?.action === "check");
    assert.equal(checkCalls.length, 0, "12小时内不应触发自动检查");
  });


  test(`${relative}: 自定义确认弹窗展示文案并在点击确定/取消时返回预期结果`, async () => {
    const app = await loadFrontend(directory, true);
    app.context.window.__mockConfirm = undefined;
    const modal = app.nodes["confirm-modal"];
    assert.ok(modal, "应存在 confirm-modal 容器");
    assert.equal(modal.classList.contains("hidden"), true);

    // 1. 触发危险操作确认弹窗
    const promiseOk = app.context.confirmAction("确定清空当前服务的历史安装备份？清空后无法回滚旧版本。");
    assert.equal(modal.classList.contains("hidden"), false);
    assert.match(app.nodes["confirm-modal-message"].textContent, /确定清空当前服务/);
    assert.equal(app.nodes["confirm-modal-ok"].className, "btn-danger");
    app.nodes["confirm-modal-ok"].onclick();
    const resultOk = await promiseOk;
    assert.equal(resultOk, true);
    assert.equal(modal.classList.contains("hidden"), true);

    // 2. 触发普通操作取消
    const promiseCancel = app.context.confirmAction("确定继续执行此步骤吗？");
    assert.equal(modal.classList.contains("hidden"), false);
    assert.equal(app.nodes["confirm-modal-ok"].className, "btn-primary");
    app.nodes["confirm-modal-cancel"].onclick();
    const resultCancel = await promiseCancel;
    assert.equal(resultCancel, false);
    assert.equal(modal.classList.contains("hidden"), true);
  });

  test(`${relative}: 提示信息显示为右上角悬浮提醒(toast)且包含关闭与不同状态`, async () => {
    const app = await loadFrontend(directory, true);
    const container = app.nodes["toast-container"];
    assert.ok(container, "应存在 toast-container");
    const script = frontendScripts(directory).join("\n");
    const css = fs.readFileSync(path.join(directory, "style.css"), "utf8");
    assert.match(script, /function showToast\(/);
    assert.match(css, /\.toast-container\s*\{[^}]*position:\s*fixed;/);
    assert.match(css, /\.toast\s*\{[^}]*border-radius:/);
    assert.match(css, /\.toast-success/);
    assert.match(css, /\.toast-error/);
    assert.match(css, /\.toast-warning/);
  });
  const directory = path.join(__dirname, "..", relative);

  function releaseFixtures(overrides = {}) {
    return {packages: [{id: "release-test", name: "测试软件", repository: "example/test", latest: "v3"}],
      ...overrides,
      invoke: async (command, args) => {
        const result = await overrides.invoke?.(command, args);
        if (result !== undefined) return result;
        if (args?.action === "release_options") return {releases: [{tag: "v3"}, {tag: "v2"}], page: 1, has_more: true};
        if (args?.action === "release_assets") return {tag: args.body.tag || "v3", recommended: "tool-macos-arm64.dmg",
          assets: [{name: "tool-macos-arm64.dmg", size: 1048576}, {name: "tool-macos-arm64.zip"}]};
      }};
  }

  test(`${relative}: 表格列直接提供版本下拉框，切换版本即时持久化并更新附件候选`, async () => {
    const app = await loadFrontend(directory, true, releaseFixtures());
    app.tabs[3].listeners.click();
    await new Promise(resolve => setImmediate(resolve));
    const versionSelect = app.context.document.getElementById("pkg-version-release-test");
    const assetSelect = app.context.document.getElementById("pkg-asset-release-test");
    versionSelect.dataset = {rowVersion: "package", id: "release-test"};
    assetSelect.dataset = {rowAsset: "package", id: "release-test"};
    versionSelect.value = "v2";
    await app.body.listeners.change({target: versionSelect});
    const call = app.calls.find(call => call.args?.action === "select_release");
    assert.equal(call.args.body.tag, "v2");
    assert.equal(call.args.body.id, "release-test");
    assert.equal(Object.hasOwn(call.args.body, "asset"), false);
    assert.match(app.nodes.log.textContent, /已切换目标版本为 v2/);
  });

  test(`${relative}: 表格列直接提供附件下拉框，选择具体附件即时持久化`, async () => {
    const app = await loadFrontend(directory, true, releaseFixtures());
    app.tabs[3].listeners.click();
    await new Promise(resolve => setImmediate(resolve));
    const assetSelect = app.context.document.getElementById("pkg-asset-release-test");
    assert.match(assetSelect.innerHTML, /<option value="">自动推荐<\/option>/);
    assert.equal((assetSelect.innerHTML.match(/>tool-macos-arm64\.dmg/g) || []).length, 1);
    assetSelect.dataset = {rowAsset: "package", id: "release-test"};
    assetSelect.value = "tool-macos-arm64.zip";
    await app.body.listeners.change({target: assetSelect});
    const call = app.calls.find(call => call.args?.action === "select_release");
    assert.equal(call.args.body.asset, "tool-macos-arm64.zip");
    assert.equal(call.args.body.id, "release-test");
    assert.match(app.nodes.log.textContent, /已切换安装附件为 tool-macos-arm64.zip/);
  });

  test(`${relative}: 版本下拉选项包含最新版与预发布支持`, async () => {
    const app = await loadFrontend(directory, true, releaseFixtures());
    app.tabs[3].listeners.click();
    await new Promise(resolve => setImmediate(resolve));
    await app.context.preloadRowOptions("release-test", "example/test", "v3");
    const versionSelect = app.context.document.getElementById("pkg-version-release-test");
    assert.match(versionSelect.innerHTML, /value="".*>v3.*value="v2"/);
    assert.doesNotMatch(versionSelect.innerHTML, /自动跟随/);
    const assetSelect = app.context.document.getElementById("pkg-asset-release-test");
    assert.doesNotMatch(assetSelect.innerHTML, /自动匹配/);
  });

  test(`${relative}: 版本下拉支持加载更多页并去重`, async () => {
    const app = await loadFrontend(directory, true, releaseFixtures({invoke: (command, args) => {
      if (args?.action === "release_options" && args.body.page === 2) return {
        releases: [{tag: "v2"}, {tag: "v1"}], page: 2, has_more: false};
    }}));
    app.tabs[3].listeners.click();
    await new Promise(resolve => setImmediate(resolve));
    await app.context.preloadRowOptions("release-test", "example/test", "v3");
    const versionSelect = app.context.document.getElementById("pkg-version-release-test");
    versionSelect.dataset = {rowVersion: "package", id: "release-test"};
    versionSelect.value = "__more__";
    await app.body.listeners.change({target: versionSelect});
    assert.match(versionSelect.innerHTML, /v1/);
    assert.equal((versionSelect.innerHTML.match(/value="v2"/g) || []).length, 1);
  });

  test(`${relative}: 检查后按后端结果显示新版和匹配的附件`, async () => {
    const row = {id: "release-test", name: "测试软件", repository: "example/test", latest: "v3",
      selected_tag: "v2", selected_asset: "tool-v2.zip"};
    const app = await loadFrontend(directory, true, releaseFixtures({
      packages: [row],
      invoke: (command, args) => {
        if (args?.action === "check") return {job_id: "check-release"};
        if (command === "get_job") {
          Object.assign(row, {latest: "v4", selected_tag: "", selected_asset: "",
            preferred_asset: "tool-v2.zip", asset: "tool-v4.zip"});
          return {done: true, lines: []};
        }
        if (args?.action === "release_assets" && args.body.tag === "v4") {
          return {tag: "v4", recommended: "tool-v4.zip", assets: [{name: "tool-v4.zip"}, {name: "tool-v4.dmg"}]};
        }
      }
    }));
    app.tabs[3].listeners.click();
    await new Promise(resolve => setImmediate(resolve));
    const button = {dataset: {id: "release-test", rowCheck: "package"}, closest: () => null};
    await app.body.listeners.click({target: {closest: () => button}});
    const html = app.nodes["panel-package"].innerHTML;
    assert.match(html, /<option value="">v4<\/option>/);
    assert.match(html, /<option value="tool-v4.zip" selected>/);
    assert.match(html, /清除附件偏好/);
  });

  test(`${relative}: 切换版本网络失败时给出明确提示`, async () => {
    const app = await loadFrontend(directory, true, releaseFixtures({invoke: (command, args) => {
      if (args?.action === "select_release") throw new Error("network-timeout");
    }}));
    app.tabs[3].listeners.click();
    await new Promise(resolve => setImmediate(resolve));
    const versionSelect = app.context.document.getElementById("pkg-version-release-test");
    versionSelect.dataset = {rowVersion: "package", id: "release-test"};
    versionSelect.value = "v2";
    await app.body.listeners.change({target: versionSelect});
    assert.match(app.nodes.log.textContent, /切换版本失败：network-timeout/);
    assert.equal(versionSelect.value, "");
    assert.equal(versionSelect.disabled, false);
  });

  test(`${relative}: 轮询不重建未变化的安装包表格，选择完成后保留横向滚动`, async () => {
    const app = await loadFrontend(directory, true, releaseFixtures());
    const panel = app.nodes["panel-package"];
    const table = {scrollLeft: 146};
    const assetSelect = app.nodes["pkg-asset-release-test"];
    let markup = panel.innerHTML;
    let redraws = 0;
    panel.querySelector = () => table;
    Object.defineProperty(panel, "innerHTML", {
      get: () => markup,
      set: value => { markup = value; redraws++; table.scrollLeft = 0; }
    });

    await app.context.refresh();
    assert.equal(redraws, 0);
    app.context.document.activeElement = assetSelect;
    const snapshot = vm.runInContext('JSON.parse(JSON.stringify(state))', app.context);
    snapshot.packages[0].latest = "v4";
    app.context.__TAURI__.core.invoke = () => snapshot;
    await app.context.refresh();
    assert.equal(redraws, 0);
    assert.doesNotMatch(markup, /<option value="">v4<\/option>/);

    app.context.document.activeElement = app.body;
    await app.body.listeners.focusout({target: assetSelect});
    assert.equal(redraws, 1);
    assert.match(markup, /<option value="">v4<\/option>/);
    assert.equal(table.scrollLeft, 146);
  });

  test(`${relative}: 保存附件使用下拉框显示的版本且不被旧轮询覆盖`, async () => {
    const app = await loadFrontend(directory, true, releaseFixtures());
    const assetSelect = app.nodes["pkg-asset-release-test"];
    assetSelect.dataset.tag = "v3";
    assetSelect.value = "tool-macos-arm64.zip";
    app.context.document.activeElement = assetSelect;
    const snapshot = vm.runInContext('JSON.parse(JSON.stringify(state))', app.context);
    snapshot.packages[0].latest = "v4";
    const saved = {...snapshot, packages: [{...snapshot.packages[0], selected_tag: "v3", selected_asset: assetSelect.value}]};
    let finishOld;
    let reads = 0;
    let selection;
    app.context.__TAURI__.core.invoke = (command, args) => {
      if (command === "software_action") {
        selection = args.body;
        return {ok: true};
      }
      if (++reads === 1) return snapshot;
      if (reads === 2) return new Promise(resolve => { finishOld = resolve; });
      return saved;
    };
    await app.context.refresh();
    const oldRefresh = app.context.refresh();
    await app.body.listeners.change({target: assetSelect});
    assert.equal(selection.tag, "v3");
    assert.match(assetSelect.innerHTML, /value="tool-macos-arm64.zip" selected/);
    finishOld(snapshot);
    await oldRefresh;
    assert.equal(vm.runInContext("state.packages[0].selected_asset", app.context), "tool-macos-arm64.zip");
    assert.equal(assetSelect.disabled, false);
  });

  test(`${relative}: 打开后台使用原生命令且不依赖 window.open`, async () => {
    const app = await loadFrontend(directory);
    await app.body.listeners.click({target: {dataset: {openPage: "plus"}, closest: () => null}});
    const call = app.calls.find(call => call.command === "open_project_page");
    assert.equal(call.args.key, "plus");
    assert.match(app.nodes.log.textContent, /已在系统默认浏览器中打开后台/);
    assert.equal(app.requests.length, 0);
  });

  test(`${relative}: 原生后台打开失败明确提示且不伪报成功`, async () => {
    const app = await loadFrontend(directory, true, {invoke: command => {
      if (command === "open_project_page") throw new Error("服务未运行");
    }});
    await app.body.listeners.click({target: {dataset: {openPage: "cli"}, closest: () => null}});
    assert.match(app.nodes.log.textContent, /打开后台失败：服务未运行/);
    assert.doesNotMatch(app.nodes.log.textContent, /已在系统默认浏览器中打开后台/);
  });

  test(`${relative}: 重新读取 Key 独立调用后端且无密钥时禁用复制`, async () => {
    const app = await loadFrontend(directory, true, {invoke: (command, args) => {
      if (args?.action === "read_key") return {directory: "/tmp/plus", admin_key: "", admin_key_note: "数据库不能恢复原文"};
    }});
    app.nodes["plus-admin-key"] = element();
    app.nodes["plus-copy-key"] = element();
    app.nodes["plus-key-note"] = element();
    app.calls.length = 0;
    await app.body.listeners.click({target: {dataset: {refreshKey: "plus"}, closest: () => null}});
    assert.deepEqual(app.calls.map(call => call.command), ["project_action"]);
    assert.equal(app.nodes["toast-container"].textContent, "数据库不能恢复原文");
    assert.equal(app.calls[0].args.action, "read_key");
    assert.equal(app.nodes["plus-copy-key"].disabled, true);
    assert.equal(app.nodes["plus-key-note"].textContent, "数据库不能恢复原文");
  });

  test(`${relative}: 重置 Key 支持确认后调用原生 reset_key 并更新输入框与复制状态`, async () => {
    const app = await loadFrontend(directory, true, {
      visibleTabs: ["cli", "plus"],
      confirm: true,
      invoke: (command, args) => {
        if (args?.action === "reset_key") {
          return {directory: "/tmp/plus", admin_key: "cpamp_reset12345", admin_key_note: "已重置并保存副本"};
        }
      }
    });
    app.tabs[1].listeners.click();
    await new Promise(resolve => setImmediate(resolve));
    app.nodes["plus-admin-key"] = element();
    app.nodes["plus-copy-key"] = element();
    app.nodes["plus-key-note"] = element();

    await app.body.listeners.click({target: {dataset: {resetKey: "plus"}, closest: () => null}});
    const call = app.calls.find(call => call.args?.action === "reset_key");
    assert.ok(call, "应调用 reset_key action");
    assert.equal(app.nodes["plus-admin-key"].value, "cpamp_reset12345");
    assert.equal(app.nodes["plus-copy-key"].disabled, false);
  });

  test(`${relative}: 解压目录输入框渲染 readonly 且双击后移除 readonly 允许输入`, async () => {
    const app = await loadFrontend(directory, true, {visibleTabs: ["cli", "plus"]});
    app.tabs[1].listeners.click();
    await new Promise(resolve => setImmediate(resolve));
    const html = app.nodes["panel-plus"].innerHTML;
    assert.match(html, /id="dir-plus"[^>]*readonly/, "解压目录输入框默认应带有 readonly");

    let removed = false;
    let focused = false;
    let selected = false;
    const fakeDirInput = {
      id: "dir-plus",
      removeAttribute: attr => { if (attr === "readonly") removed = true; },
      setAttribute: (attr, val) => {},
      focus: () => { focused = true; },
      select: () => { selected = true; }
    };
    await app.body.listeners.dblclick({target: fakeDirInput});
    assert.equal(removed, true, "双击后应移除 readonly");
    assert.equal(focused, true, "双击后应自动获得焦点");
    assert.equal(selected, true, "双击后应选中文本方便修改");
  });

  test(`${relative}: 录入 Key 以密码方式输入并从后端读取保存结果`, async () => {
    const app = await loadFrontend(directory, true, {invoke: (command, args) => {
      if (args?.action === "save_key") return {directory: "/tmp/plus", admin_key: "fixture-key", admin_key_note: "已保存副本"};
    }});
    app.nodes["plus-admin-key"] = element();
    app.nodes["plus-copy-key"] = element();
    app.nodes["plus-key-note"] = element();
    const pending = app.body.listeners.click({target: {dataset: {enterKey: "plus"}, closest: () => null}});
    assert.equal(app.nodes["input-modal-value"].type, "password");
    app.nodes["input-modal-value"].value = " fixture-key ";
    app.nodes["input-modal-ok"].onclick();
    await pending;
    const call = app.calls.find(call => call.args?.action === "save_key");
    assert.equal(call.args.body.key, "fixture-key");
    assert.equal(app.nodes["plus-admin-key"].value, "fixture-key");
    assert.equal(app.nodes["plus-copy-key"].disabled, false);
    assert.doesNotMatch(app.nodes.log.textContent, /fixture-key/);
  });

  test(`${relative}: 在途 Key 读取不会覆盖录入后的新 Key`, async () => {
    let finishRead;
    let finishSave;
    const app = await loadFrontend(directory, true, {invoke: (command, args) => {
      if (args?.action === "read_key") return new Promise(resolve => { finishRead = resolve; });
      if (args?.action === "save_key") return new Promise(resolve => { finishSave = resolve; });
    }});
    app.nodes["plus-admin-key"] = element();
    app.nodes["plus-copy-key"] = element();
    const reading = app.context.refreshAdminKey();
    const saving = app.body.listeners.click({target: {dataset: {enterKey: "plus"}, closest: () => null}});
    app.nodes["input-modal-value"].value = "fixture-new-key";
    app.nodes["input-modal-ok"].onclick();
    await new Promise(resolve => setImmediate(resolve));
    finishRead({directory: "/tmp/plus", admin_key: "fixture-old-key"});
    await reading;
    const readCount = app.calls.filter(call => call.args?.action === "read_key").length;
    await app.context.refreshAdminKey();
    assert.equal(app.calls.filter(call => call.args?.action === "read_key").length, readCount);
    finishSave({directory: "/tmp/plus", admin_key: "fixture-new-key"});
    await saving;
    assert.equal(app.nodes["plus-admin-key"].value, "fixture-new-key");
    assert.equal(app.nodes["plus-copy-key"].dataset.copyKey, "fixture-new-key");
    assert.doesNotMatch(app.nodes.log.textContent, /fixture-new-key|fixture-old-key/);
  });

  test(`${relative}: 原生复制 Key 不依赖 WebKit 剪贴板权限`, async () => {
    const app = await loadFrontend(directory);
    await app.body.listeners.click({target: {dataset: {copyKey: "fixture-key"}, closest: () => null}});
    const call = app.calls.find(call => call.command === "copy_text");
    assert.equal(call.args.text, "fixture-key");
    assert.match(app.nodes.log.textContent, /成功复制/);
    assert.doesNotMatch(app.nodes.log.textContent, /fixture-key/);
  });

  test(`${relative}: Plus 页自动刷新 Key，不刷新其他页或覆盖改动中的目录`, async () => {
    const app = await loadFrontend(directory, true, {visibleTabs: ["cli", "plus"], invoke: (command, args) => {
      if (args?.action === "read_key") return {directory: "/tmp/plus", admin_key: "fixture-key", admin_key_note: "已捕获"};
    }});
    app.calls.length = 0;
    app.intervals[0]();
    assert.equal(app.calls.length, 0);
    app.tabs[1].listeners.click();
    await new Promise(resolve => setImmediate(resolve));
    assert.equal(app.calls[0].args.action, "read_key");
    assert.equal(app.context.applyAdminKey({directory: "/different", admin_key: "wrong-key"}), false);
    app.nodes["dir-plus"] = {...element(), value: "/unsaved"};
    assert.equal(app.context.applyAdminKey({directory: "/tmp/plus", admin_key: "wrong-key"}), false);
  });

  test(`${relative}: 所有弹窗关闭按钮及并发快捷按钮可用`, async () => {
    const app = await loadFrontend(directory);
    for (const [modal, buttons] of [
      ["settings-modal", ["settings-close-x", "settings-done-btn"]],
      ["library-modal", ["library-close-x", "library-close-btn"]],
      ["associate-modal", ["associate-close-x", "associate-cancel-btn"]],
      ["doctor-modal", ["doctor-modal-close", "doctor-done-btn"]]
    ]) {
      for (const button of buttons) {
        app.nodes[modal].classList.remove("hidden");
        await app.nodes[button].listeners.click();
        assert.equal(app.nodes[modal].classList.contains("hidden"), true);
      }
    }
    app.calls.length = 0;
    await app.pills[4].listeners.click();
    await new Promise(resolve => setImmediate(resolve));
    assert.equal(app.calls.find(call => call.command === "save_settings").args.download_workers, 16);
    app.calls.length = 0;
    await app.nodes["workers-plus"].listeners.click();
    await new Promise(resolve => setImmediate(resolve));
    assert.equal(app.calls.find(call => call.command === "save_settings").args.download_workers, 5);
    app.calls.length = 0;
    await app.nodes["workers-minus"].listeners.click();
    await new Promise(resolve => setImmediate(resolve));
    assert.equal(app.calls.find(call => call.command === "save_settings").args.download_workers, 3);
  });

  test(`${relative}: 打开目录及移除记录不再静默失败`, async () => {
    const app = await loadFrontend(directory, true, {packages: [{id: "test", name: "test", repository: "example/tool"}], invoke: async command => {
      if (command === "open_path") throw "目录无权限";
    }});
    await app.body.listeners.click({target: {dataset: {openDownloadDir: ""}, closest: () => null}});
    assert.match(app.nodes.log.textContent, /目录无权限/);
    await app.body.listeners.click({target: {dataset: {remove: "package"}, closest: () => null}});
    const call = app.calls.find(call => call.command === "software_action");
    assert.equal(call.args.action, "remove");
    assert.equal(call.args.body.id, "test");
  });

  test(`${relative}: 发布页链接指向管理器仓库而非被管理的服务`, () => {
    const html = fs.readFileSync(path.join(directory, "index.html"), "utf8");
    assert.match(html, /id="manager-releases-link" href="https:\/\/github.com\/Xunzi229\/OpenShelf\/releases"/);
  });

  test(`${relative}: 复制失败不再伪报成功`, async () => {
    const app = await loadFrontend(directory, true, {invoke: command => {
      if (command === "copy_text") throw "剪贴板不可用";
    }});
    app.nodes["plus-admin-key"] = {select: () => {}};
    app.context.document.execCommand = () => false;
    await app.body.listeners.click({target: {dataset: {copyKey: "fixture-key"}, closest: () => null}});
    assert.match(app.nodes.log.textContent, /复制 Key 失败：剪贴板不可用/);
    assert.doesNotMatch(app.nodes.log.textContent, /Key 已复制/);
  });

  for (const mode of ["portable", "package"]) {
    test(`${relative}: ${mode} 右键移除记录只操作点中的行且可取消`, async () => {
      const records = [{id: "selected", repository: "example/first"}, {id: "clicked", repository: "example/second"}];
      const app = await loadFrontend(directory, true, {[mode === "portable" ? "portable" : "packages"]: records});
      const menu = app.nodes["row-menu"];
      const remove = app.nodes["row-remove-menu"];
      const row = {dataset: {id: "clicked", mode}, querySelector: () => element()};
      let prevented = false;
      const rightClick = {
        target: {closest: selector => selector === "tr[data-mode][data-id]" ? row : null},
        clientX: 99, clientY: 89,
        preventDefault: () => { prevented = true; }
      };
      remove.closest = selector => selector.startsWith("button, a") ? remove : null;
      Object.assign(menu, {offsetWidth: 30, offsetHeight: 20});
      Object.assign(app.context.window, {innerWidth: 100, innerHeight: 90, __mockConfirm: undefined});

      app.body.listeners.contextmenu(rightClick);
      assert.equal(prevented, true);
      assert.equal(menu.classList.contains("hidden"), false);
      assert.deepEqual(menu.style, {left: "70px", top: "70px"});
      const cancelled = app.body.listeners.click({target: remove});
      assert.equal(menu.classList.contains("hidden"), true);
      assert.match(app.nodes["confirm-modal-message"].textContent, /不会卸载软件或删除本地文件/);
      app.nodes["confirm-modal-cancel"].onclick();
      await cancelled;
      assert.equal(app.calls.some(call => call.command === "software_action"), false);

      app.body.listeners.contextmenu(rightClick);
      const confirmed = app.body.listeners.click({target: remove});
      app.nodes["confirm-modal-ok"].onclick();
      await confirmed;
      const call = app.calls.find(call => call.command === "software_action");
      assert.deepEqual([call.args.mode, call.args.action, call.args.body.id], [mode, "remove", "clicked"]);
    });

    test(`${relative}: ${mode} 右键仅对当前行临时获取预发布版，普通检查恢复`, async () => {
      const clicked = {id: "clicked", repository: "example/old", latest: "v1"};
      const records = [{id: "other", repository: "example/first"}, clicked];
      const app = await loadFrontend(directory, true, releaseFixtures({
        [mode === "portable" ? "portable" : "packages"]: records,
        invoke(command, args) {
          if (args?.action === "check") {
            Object.assign(clicked, {repository: "example/moved", prerelease_once: !!args.body.prerelease_once,
              selected_tag: args.body.prerelease_once ? "v2-beta" : "",
              latest: args.body.prerelease_once ? "v2-beta" : "v1"});
            return {job_id: "single-check"};
          }
          if (args?.action === "release_options" && args.body.prerelease_once) {
            return {releases: [{tag: "v2-beta", prerelease: true}, {tag: "v1"}], page: 1, has_more: true};
          }
        }
      }));
      const check = {...element({rowCheck: mode, id: clicked.id}), closest: () => null};
      const install = {...element({rowInstall: mode, id: clicked.id}), closest: () => null};
      const row = {dataset: {mode, id: clicked.id}, querySelector: selector => selector.includes("row-check") ? check : install};
      const menu = app.nodes["row-prerelease-menu"];
      menu.closest = selector => selector.startsWith("button, a") ? menu : null;
      app.body.listeners.contextmenu({target: {closest: () => row}, preventDefault() {}});
      await app.body.listeners.click({target: menu});
      const request = app.calls.find(call => call.args?.action === "check").args;
      assert.deepEqual([request.mode, request.body.id, request.body.force, request.body.prerelease_once], [mode, "clicked", true, true]);
      assert.equal(app.nodes["prerelease-enabled"].checked, false);
      assert.match(app.nodes["panel-" + mode].innerHTML, /example\/moved/);
      if (mode === "package") {
        await app.context.preloadRowOptions(clicked.id, clicked.repository);
        const versions = app.nodes["pkg-version-clicked"];
        assert.match(versions.innerHTML, /value="v2-beta" selected>v2-beta（预发布）/);
        versions.value = "__more__";
        await app.body.listeners.change({target: versions});
        versions.value = "v1";
        await app.body.listeners.change({target: versions});
        for (const action of ["release_options", "release_assets", "select_release"]) {
          const calls = app.calls.filter(call => call.args?.action === action && call.args.body.id === clicked.id);
          assert.ok(calls.length > 0 && calls.every(call => call.args.body.prerelease_once && call.args.body.repository === clicked.repository));
        }
      }
      await app.body.listeners.click({target: install});
      assert.equal(app.calls.find(call => call.args?.action === "install").args.body.prerelease_once, true);
      await app.body.listeners.click({target: check});
      assert.equal(app.calls.filter(call => call.args?.action === "check").at(-1).args.body.prerelease_once, undefined);
      assert.doesNotMatch(app.nodes["panel-" + mode].innerHTML, /v2-beta/);
      assert.equal(app.calls.some(call => call.command === "save_settings"), false);
    });

    for (const action of ["check", "install"]) {
      test(`${relative}: ${mode} 行${action}不会路由到其他类型`, async () => {
        const app = await loadFrontend(directory);
        const button = {dataset: {id: "test-id", [action === "check" ? "rowCheck" : "rowInstall"]: mode}, closest: () => null};
        const child = {closest: selector => selector === "button, a" ? button : null};
        await app.body.listeners.click({target: child});
        const call = app.calls.find(call => call.command === "software_action");
        assert.equal(call.args.mode, mode);
        assert.equal(call.args.action, action);
        assert.equal(call.args.body.id, "test-id");
      });
    }
  }

  test(`${relative}: 顶部批量按钮及清理按钮调用真实后端`, async () => {
    const app = await loadFrontend(directory);
    for (const [dataset, action] of [
      [{checkAll: "package"}, "check"], [{checkAll: "portable"}, "check"],
      [{upgradeAll: "package"}, "upgrade_all"], [{cleanAllDownloads: ""}, "clean_downloads"]
    ]) {
      app.calls.length = 0;
      await app.body.listeners.click({target: {dataset, closest: () => null}});
      assert.equal(app.calls.find(call => call.command === "software_action").args.action, action);
    }
    assert.match(app.nodes.log.textContent, /已清理 2 个管理器下载包/);
  });

  test(`${relative}: 取消清理确认或点击禁用按钮不触发操作`, async () => {
    const app = await loadFrontend(directory, true, {confirm: false});
    app.calls.length = 0;
    await app.body.listeners.click({target: {dataset: {cleanAllDownloads: ""}, closest: () => null}});
    await app.body.listeners.click({target: {disabled: true, dataset: {rowInstall: "package"}, closest: () => null}});
    assert.equal(app.calls.filter(call => call.command === "software_action").length, 0);
  });

  test(`${relative}: 原生字符串错误可见且失败任务不会显示成功`, async () => {
    const app = await loadFrontend(directory, true, {
      job: {done: true, progress: 25, lines: ["下载失败"], error: "网络不可用"},
      invoke: async command => { if (command === "software_action") throw "仓库不存在"; }
    });
    await assert.rejects(app.context.api("/api/software/package/check", {id: "test"}), /仓库不存在/);
    await app.context.poll("failed-job");
    assert.equal(app.nodes["progress-container"].classList.contains("hidden"), true);
    assert.match(app.nodes["status-text"].textContent, /任务失败：网络不可用/);
  });

  test(`${relative}: 获取附件及编辑免安装配置有实际处理器`, async () => {
    const app = await loadFrontend(directory, true, {portable: [{id: "tool", name: "tool", repository: "example/tool", directory: "/tmp/tool"}]});
    await app.body.listeners.click({target: {id: "btn-portable-fetch-asset", dataset: {}, closest: () => null}});
    assert.equal(app.calls.find(call => call.command === "software_action").args.body.id, "tool");
    await app.body.listeners.change({target: {id: "portable-edit-keep", value: "config;data"}});
    const call = app.calls.find(call => call.args?.action === "edit");
    assert.equal(call.args.body.preserve, "config;data");
  });

  test(`${relative}: 原生输入框不依赖 WebKit prompt`, async () => {
    const app = await loadFrontend(directory);
    const pending = app.context.promptText("输入 GitHub 地址");
    app.nodes["input-modal-value"].value = "example/tool";
    app.nodes["input-modal-ok"].onclick();
    assert.equal(await pending, "example/tool");
    assert.equal(app.nodes["input-modal"].classList.contains("hidden"), true);
  });

  for (const key of ["cli", "plus"]) {
    for (const action of ["check", "install", "start", "stop", "restart", "clear_backups"]) {
      test(`${relative}: ${key} 的 ${action} 按钮与后端绑定`, async () => {
        const app = await loadFrontend(directory);
        await app.body.listeners.click({target: {dataset: {project: key, action}, closest: () => null}});
        const call = app.calls.find(call => call.command === "project_action");
        assert.equal(call.args.key, key);
        assert.equal(call.args.action, action);
      });
    }
  }

  test(`${relative}: cli 卡片不展示解压目录选择框且不展示清空安装备份`, async () => {
    const app = await loadFrontend(directory);
    const html = app.nodes["panel-cli"].innerHTML;
    assert.doesNotMatch(html, /id="dir-cli"/);
    assert.doesNotMatch(html, /data-browse="cli"/);
    assert.doesNotMatch(html, /data-action="clear_backups"/);
  });

  test(`${relative}: cli 已安装时展示更新按钮且点击触发 update 动作`, async () => {
    const app = await loadFrontend(directory, true, {
      projects: {
        cli: { installed: true, local: "v8.0.20", latest: "v8.0.22", update: true }
      }
    });
    const html = app.nodes["panel-cli"].innerHTML;
    assert.match(html, /data-action="update"/);
    await app.body.listeners.click({target: {dataset: {project: "cli", action: "update"}, closest: () => null}});
    const call = app.calls.find(call => call.command === "project_action" && call.args.action === "update");
    assert.ok(call);
    assert.equal(call.args.key, "cli");
  });

  test(`${relative}: brew_missing 时 cli 卡片展示提示并在点击操作时弹窗`, async () => {
    const app = await loadFrontend(directory, true, {
      projects: {
        cli: { installed: false, brew_missing: true }
      }
    });
    const html = app.nodes["panel-cli"].innerHTML;
    assert.match(html, /未检测到 Homebrew/);
    app.calls.length = 0;
    await app.body.listeners.click({target: {dataset: {project: "cli", action: "install"}, closest: () => null}});
    assert.equal(app.calls.filter(call => call.command === "project_action").length, 0);
    assert.match(app.nodes["toast-container"].textContent, /Homebrew/);
  });

  test(`${relative}: 表格操作按钮保持单行且窄窗口可横向滚动`, () => {
    const css = fs.readFileSync(path.join(directory, "style.css"), "utf8");
    const script = frontendScripts(directory).join("\n");
    assert.match(css, /\.data-table button\s*\{\s*white-space: nowrap;\s*\}/);
    assert.match(css, /\.table-container\s*\{[^}]*overflow-x: auto;/);
    assert.match(script, /data-row-uninstall="package"[^>]*>移至废纸篓<\/button>/);
    assert.match(script, /data-row-clear-backup="portable"[^>]*>清空安装备份<\/button>/);
  });

  test(`${relative}: 发布页面链接共用按钮样式并保留链接语义`, () => {
    const html = fs.readFileSync(path.join(directory, "index.html"), "utf8");
    const css = fs.readFileSync(path.join(directory, "style.css"), "utf8");
    assert.match(html, /<a id="manager-releases-link"[^>]+class="btn-default link-btn"/);
    assert.match(css, /button, input, select, \.link-btn\s*\{\s*font: inherit;/);
    assert.match(css, /button, \.link-btn\s*\{[^}]*border-radius:[^}]*padding: 5px 12px;[^}]*font-size: 13px;[^}]*color: var\(--text-primary\);/);
    assert.match(css, /button:hover:not\(:disabled\), \.link-btn:hover\s*\{/);
    assert.match(css, /\.link-btn:focus-visible\s*\{[^}]*outline: 2px solid var\(--primary\);/);
  });

  test(`${relative}: Tauri 内置变量存在时可初始化并切换页面、打开设置`, async () => {
    const app = await loadFrontend(directory, true, {visibleTabs: ["cli", "portable"], tabOrder: ["cli", "portable", "package", "plus"]});
    assert.match(app.nodes["panel-cli"].innerHTML, /data-project="cli"/);
    app.tabs[2].listeners.click();
    assert.equal(app.nodes["panel-cli"].classList.contains("hidden"), true);
    assert.equal(app.nodes["panel-portable"].classList.contains("hidden"), false);
    app.nodes["settings-toggle"].listeners.click();
    assert.equal(app.nodes["settings-modal"].classList.contains("hidden"), false);
    app.nodes["settings-done-btn"].listeners.click();
    assert.equal(app.nodes["settings-modal"].classList.contains("hidden"), true);
    assert.equal(app.requests.length, 0);
  });

  test(`${relative}: 设置整页滚动，标签支持点击和键盘定位，不重置输入或切换主页面`, async () => {
    const app = await loadFrontend(directory, true, {visibleTabs: ["cli", "plus"]});
    const tabs = ["network", "download", "pages", "updates"].map(key => app.nodes["settings-tab-" + key]);
    assert.deepEqual(tabs.map(tab => tab.textContent), ["网络设置", "下载设置", "功能页面", "版本更新"]);
    const html = fs.readFileSync(path.join(directory, "index.html"), "utf8");
    assert.equal([...html.matchAll(/<div id="settings-[^"]+" class="settings-content" role="tabpanel"/g)].length, 4, "所有分组应同时显示");
    const scroller = app.nodes["settings-scroll"];
    const sections = tabs.map(tab => app.nodes[tab.getAttribute("aria-controls")]);
    sections.forEach((section, i) => { section.offsetTop = i * 300; });
    scroller.clientHeight = 300;
    let focused;
    tabs.forEach(tab => { tab.focus = () => { focused = tab; }; });
    function assertSelected(index) {
      tabs.forEach((tab, i) => {
        assert.equal(tab.getAttribute("aria-selected"), String(i === index));
        assert.equal(tab.tabIndex, i === index ? 0 : -1);
      });
    }
    function assertGroup(index) {
      assert.equal(focused, tabs[index]);
      assert.equal(scroller.scrollTop, index * 300);
      assertSelected(index);
    }
    function scrollTo(top) {
      scroller.scrollTop = top;
      scroller.listeners.scroll();
    }
    app.tabs[0].listeners.click();
    app.nodes["settings-toggle"].listeners.click();
    assertGroup(0);
    const proxy = app.nodes["proxy-url"];
    proxy.value = "http://localhost:8899";
    proxy.listeners.input();
    tabs[1].listeners.click();
    assertGroup(1);
    for (const [key, index] of [["ArrowRight", 2], ["End", 3], ["ArrowRight", 0], ["ArrowLeft", 3], ["Home", 0]]) {
      focused.listeners.keydown({key, preventDefault() {}});
      assertGroup(index);
    }
    for (const [top, index] of [[0, 0], [199, 0], [200, 1], [620, 2], [900, 3], [100, 0]]) {
      scrollTo(top);
      assertSelected(index);
    }
    assert.equal(focused, tabs[0], "滚动不应抢走焦点");
    tabs[3].listeners.click();
    scrollTo(450);
    assertSelected(3);
    scrollTo(900);
    assertSelected(3);
    tabs[0].listeners.click();
    scroller.listeners.wheel();
    scrollTo(600);
    assertSelected(2);
    assert.equal(proxy.value, "http://localhost:8899");
    assert.equal(app.nodes["panel-cli"].classList.contains("hidden"), false);
    assert.equal(app.calls.some(call => call.command === "save_settings"), false);
    tabs[3].listeners.click();
    await app.nodes["settings-done-btn"].listeners.click();
    assert.equal(app.calls.find(call => call.command === "save_settings").args.proxy, "http://localhost:8899");
    app.nodes["settings-toggle"].listeners.click();
    assertGroup(0);
  });

  test(`${relative}: 在其他分组点击完成会定位到无效的反代地址`, async () => {
    const app = await loadFrontend(directory, true, {invoke(command) {
      if (command === "save_settings") throw new Error("请填写有效的 HTTP/HTTPS 反代地址。");
    }});
    app.nodes["settings-toggle"].listeners.click();
    const mirror = app.nodes["github-mirror"];
    let focused = false;
    mirror.focus = () => { focused = true; };
    mirror.value = "bad mirror";
    mirror.listeners.input();
    app.nodes["settings-tab-updates"].listeners.click();
    await app.nodes["settings-done-btn"].listeners.click();
    assert.equal(app.nodes["settings-modal"].classList.contains("hidden"), false);
    assert.equal(app.nodes["settings-tab-network"].getAttribute("aria-selected"), "true");
    assert.ok(focused);
    assert.equal(mirror.value, "bad mirror");
  });

  test(`${relative}: 保存设置通过原生接口传递字段`, async () => {
    const app = await loadFrontend(directory);
    app.nodes["download-workers"].value = "12";
    app.nodes["prerelease-enabled"].checked = true;
    await app.nodes["download-workers"].listeners.change();
    const call = app.calls.find(call => call.command === "save_settings");
    assert.equal(call.args.download_workers, 12);
    assert.equal(call.args.prerelease, true);
    assert.equal(call.args.download_directory, "/tmp/cpa-downloads");
    assert.equal(app.nodes["auto-save-indicator"].textContent, "已自动保存");
    assert.equal(app.requests.length, 0);
  });

  test(`${relative}: 镜像预设和自定义反代独立保存，官方源清空前缀`, async () => {
    const app = await loadFrontend(directory);
    const source = app.nodes["github-source"];
    const input = app.nodes["github-mirror"];
    source.value = "https://ghfast.top/";
    await source.listeners.change();
    let saved = app.calls.filter(call => call.command === "save_settings").pop().args;
    assert.equal(saved.github_mirror, "https://ghfast.top/");
    assert.equal(saved.proxy_enabled, false);
    assert.equal(saved.mirror_use_proxy, false);
    app.nodes["mirror-use-proxy"].checked = true;
    await app.nodes["mirror-use-proxy"].listeners.change();
    saved = app.calls.filter(call => call.command === "save_settings").pop().args;
    assert.equal(saved.mirror_use_proxy, true);
    source.value = "custom";
    await source.listeners.change();
    assert.equal(input.disabled, false);
    app.context.document.activeElement = input;
    input.value = "https://mirror.example/prefix/";
    await app.context.refresh();
    assert.equal(input.value, "https://mirror.example/prefix/");
    assert.equal(source.value, "custom");
    app.context.document.activeElement = null;
    await input.listeners.change();
    saved = app.calls.filter(call => call.command === "save_settings").pop().args;
    assert.equal(saved.github_mirror, "https://mirror.example/prefix/");
    source.value = "";
    await source.listeners.change();
    saved = app.calls.filter(call => call.command === "save_settings").pop().args;
    assert.equal(saved.github_mirror, "");
    assert.equal(input.disabled, true);
  });

  for (const action of ["start", "stop", "restart"]) {
    test(`${relative}: ${action} 立即显示处理中并在实际状态返回后恢复按钮`, async () => {
      let finishJob;
      const job = new Promise(resolve => { finishJob = resolve; });
      const app = await loadFrontend(directory, true, {
        projects: {cli: {installed: true, is_running: true, service: "运行中（PID 123）"}},
        invoke: async command => {
          if (command === "project_action") return {job_id: "service-job"};
          if (command === "get_job") return job;
        }
      });
      const click = {target: {dataset: {project: "cli", action}, closest: () => null}};
      const pending = app.context.handleClick(click);
      const actionText = {start: "启动", stop: "停止", restart: "重启"}[action];
      assert.match(app.context.projectCard("cli"), new RegExp(`正在${actionText}…`));
      assert.doesNotMatch(app.context.projectCard("cli"), /运行中（PID 123）/);
      await app.context.handleClick(click);
      assert.equal(app.calls.filter(call => call.command === "project_action").length, 1);
      vm.runInContext('state.projects.cli.is_running = false; state.projects.cli.service = "未运行";', app.context);
      finishJob({done: true, progress: 100, lines: []});
      await pending;
      assert.match(app.context.projectCard("cli"), /未运行/);
      assert.doesNotMatch(app.context.projectCard("cli"), /正在.*…/);
    });
  }

  test(`${relative}: 旧的状态请求不能覆盖启停后刷新结果`, async () => {
    const app = await loadFrontend(directory);
    let finishOld;
    let requestCount = 0;
    const snapshot = vm.runInContext('JSON.parse(JSON.stringify(state))', app.context);
    app.context.__TAURI__.core.invoke = async command => {
      assert.equal(command, "get_state");
      requestCount++;
      if (requestCount === 1) return new Promise(resolve => { finishOld = resolve; });
      return {...snapshot, projects: {...snapshot.projects, cli: {...snapshot.projects.cli, service: "未运行", is_running: false}}};
    };
    const oldRequest = app.context.refresh();
    await app.context.refresh();
    finishOld({...snapshot, projects: {...snapshot.projects, cli: {...snapshot.projects.cli, service: "运行中（PID 123）", is_running: true}}});
    await oldRequest;
    assert.equal(vm.runInContext('state.projects.cli.service', app.context), "未运行");
  });

  for (const dataset of [
    {checkAll: "package"}, {checkAll: "portable"}, {upgradeAll: "package"},
    {rowCheck: "package", id: "software"}, {rowInstall: "portable", id: "software"},
    {project: "cli", action: "check"}
  ]) {
    test(`${relative}: ${JSON.stringify(dataset)} 在请求、任务执行及重绘期间持续置灰`, async () => {
      let createJob;
      let completeJob;
      const creation = new Promise(resolve => { createJob = resolve; });
      const completion = new Promise(resolve => { completeJob = resolve; });
      const app = await loadFrontend(directory, true, {invoke: command => {
        if (command === "software_action" || command === "project_action") return creation;
        if (command === "get_job") return completion;
      }});
      const button = {...element(dataset), closest: () => null};
      const pending = app.context.handleClick({target: button});
      assert.equal(button.disabled, true);
      await app.context.handleClick({target: button});
      const replacement = {...element({...dataset}), closest: () => null};
      const originalQuery = app.context.document.querySelectorAll;
      app.context.document.querySelectorAll = selector => selector === "button" ? [replacement] : originalQuery(selector);
      app.context.render();
      assert.equal(replacement.disabled, true);
      await app.context.handleClick({target: replacement});
      assert.equal(app.calls.filter(call => ["software_action", "project_action"].includes(call.command)).length, 1);
      createJob({job_id: "busy-job"});
      await new Promise(resolve => setImmediate(resolve));
      assert.equal(replacement.disabled, true);
      completeJob({done: true, progress: 100, lines: []});
      await pending;
      assert.equal(button.disabled, false);
      assert.equal(replacement.disabled, false);
    });
  }

  for (const mode of ["portable", "package"]) {
    test(`${relative}: ${mode} 全部检查后逐行恢复检查按钮`, async () => {
      const records = [{id: "first", repository: "example/first"}, {id: "second", repository: "example/second"}];
      let finish;
      const completion = new Promise(resolve => { finish = resolve; });
      let polls = 0;
      const app = await loadFrontend(directory, true, {packages: records, portable: records, invoke: command => {
        if (command === "software_action") return {job_id: "batch-job"};
        if (command === "get_job") return ++polls === 1 ? {done: false, checked_ids: ["first"]} : completion;
      }});
      let buttons = records.map(row => ({...element({rowCheck: mode, id: row.id}), closest: () => null}));
      const otherMode = element({rowCheck: mode === "portable" ? "package" : "portable", id: "first"});
      const originalQuery = app.context.document.querySelectorAll;
      app.context.document.querySelectorAll = selector => selector === "button[data-row-check]"
        ? [...buttons, otherMode] : originalQuery(selector);

      const pending = app.context.handleClick({target: {...element({checkAll: mode}), closest: () => null}});
      assert.deepEqual(buttons.map(button => [button.disabled, button.textContent]), [[true, "检查中"], [true, "检查中"]]);
      assert.equal(otherMode.disabled, false);
      await app.context.handleClick({target: buttons[1]});
      assert.equal(app.calls.filter(call => call.command === "software_action").length, 1);

      await new Promise(resolve => setImmediate(resolve));
      assert.deepEqual(buttons.map(button => [button.disabled, button.textContent]), [[false, "检查"], [true, "检查中"]]);
      buttons = buttons.map(button => element(button.dataset));
      app.context.render();
      assert.deepEqual(buttons.map(button => button.disabled), [false, true]);

      finish({done: true, error: "任务已取消。", checked_ids: ["first"]});
      await pending;
      assert.deepEqual(buttons.map(button => [button.disabled, button.textContent]), [[false, "检查"], [false, "检查"]]);
    });
  }

  for (const failure of ["提交失败", "任务失败", "任务已取消", "查询任务失败"]) {
    test(`${relative}: ${failure} 后恢复操作按钮`, async () => {
      const app = await loadFrontend(directory, true, {invoke: command => {
        if (command === "software_action") {
          if (failure === "提交失败") throw new Error(failure);
          return {job_id: "failed-job"};
        }
        if (command === "get_job") {
          if (failure === "查询任务失败") throw new Error(failure);
          return {done: true, error: failure, lines: []};
        }
      }});
      const button = {...element({checkAll: "package"}), closest: () => null};
      await app.context.handleClick({target: button});
      assert.equal(button.disabled, false);
      assert.match(app.nodes.log.textContent, new RegExp(failure));
    });
  }

  test(`${relative}: 保存失败保留输入并阻止退出，重试成功后退出`, async () => {
    let fail = true;
    const app = await loadFrontend(directory, true, {invoke: command => {
      if (command === "save_settings" && fail) throw new Error("写入配置失败：磁盘已满");
    }});
    const input = app.nodes["proxy-url"];
    input.value = "http://example.test:8888";
    input.listeners.input();
    await app.context.prepareManagerClose();
    assert.equal(app.calls.find(call => call.command === "finish_close").args.saved, false);
    assert.match(app.nodes.log.textContent, /文件.*磁盘已满/);
    await app.context.refresh();
    assert.equal(input.value, "http://example.test:8888");
    fail = false;
    await app.context.prepareManagerClose();
    assert.deepEqual(app.calls.filter(call => call.command === "finish_close").map(call => call.args.saved), [false, true]);
  });

  test(`${relative}: 撤销失败的编辑恢复已保存的配置和页签`, async () => {
    const app = await loadFrontend(directory, true, {invoke: command => {
      if (command === "save_settings") throw new Error("写入配置失败");
    }});
    const input = app.nodes["download-workers"];
    input.value = "11";
    await input.listeners.change();
    assert.equal(app.nodes["settings-revert"].classList.contains("hidden"), false);
    app.nodes["settings-revert"].listeners.click();
    assert.equal(input.value, 4);
    assert.equal(app.nodes["settings-revert"].classList.contains("hidden"), true);
    await app.context.prepareManagerClose();
    assert.equal(app.calls.find(call => call.command === "finish_close").args.saved, true);
  });

  test(`${relative}: 退出等待页面编辑写入并在失败时恢复交互`, async () => {
    let reject;
    const pending = new Promise((_, fail) => { reject = fail; });
    const app = await loadFrontend(directory, true, {invoke: command => {
      if (command === "project_action") return pending;
    }});
    const edit = app.context.invokeNative("project_action", {action: "directory"}).catch(() => {});
    const close = app.context.prepareManagerClose();
    await new Promise(resolve => setImmediate(resolve));
    assert.equal(app.calls.some(call => call.command === "finish_close"), false);
    reject(new Error("写入目录失败"));
    await Promise.all([edit, close]);
    assert.equal(app.calls.find(call => call.command === "finish_close").args.saved, false);
    assert.equal(app.body.inert, false);
  });

  test(`${relative}: 快速修改设置时串行保存并合并中间值`, async () => {
    let complete;
    const delayed = new Promise(resolve => { complete = resolve; });
    const app = await loadFrontend(directory, true, {invoke: (command, args) => {
      if (command === "save_settings" && args.download_workers === 5) return delayed;
    }});
    const input = app.nodes["download-workers"];
    const edits = [5, 7, 9].map(value => {
      input.value = value;
      return input.listeners.change();
    });
    assert.equal(app.calls.filter(call => call.command === "save_settings").length, 1);
    complete({ok: true});
    await Promise.all(edits);
    assert.deepEqual(app.calls.filter(call => call.command === "save_settings").map(call => call.args.download_workers), [5, 9]);
  });

  test(`${relative}: 工作页优先取消，隐藏页面下载可暂停且提交阶段隐藏控制`, async () => {
    const app = await loadFrontend(directory, true, {visibleTabs: ["cli", "plus"]});
    vm.runInContext(`jobSnapshots.set("download", {id:"download", page:"package", transfer:{}});
      jobSnapshots.set("check", {id:"check", page:"cli", queued:true});
      syncTaskControls();`, app.context);
    await app.nodes.pause.listeners.click({target: app.nodes.pause});
    const paused = app.calls.find(call => call.command === "pause_job");
    assert.equal(paused.args.jobId, "download");
    assert.equal(paused.args.paused, true);
    assert.equal(app.nodes.pause.textContent, "继续");
    await app.nodes.cancel.listeners.click({target: app.nodes.cancel});
    assert.equal(app.calls.find(call => call.command === "cancel_job").args.jobId, "check");
    vm.runInContext('jobSnapshots.get("download").committing = true; syncTaskControls()', app.context);
    assert.equal(app.nodes.pause.classList.contains("hidden"), true);
    assert.equal(app.nodes.cancel.classList.contains("hidden"), true);
  });

  test(`${relative}: 自更新需确认且只向后端提交已检查的版本`, async () => {
    for (const confirm of [false, true]) {
      const app = await loadFrontend(directory, true, {confirm, invoke: command => {
        if (command === "check_manager_update") return {has_update: true, latest: "2.1.0", can_install: true};
        if (command === "install_manager_update") return {job_id: "update"};
      }});
      await app.nodes["upgrade-manager-btn"].onclick();
      const updates = app.calls.filter(call => call.command === "install_manager_update");
      assert.equal(updates.length, confirm ? 1 : 0);
      if (confirm) assert.equal(JSON.stringify(updates[0].args), '{"version":"2.1.0"}');
    }
  });

  test(`${relative}: 自更新等待页面写入，失败时保留设置窗口并中止替换`, async () => {
    for (const fail of [false, true]) {
      let finish;
      const pending = new Promise((resolve, reject) => {
        finish = () => fail ? reject(new Error("保存目录失败")) : resolve({ok: true});
      });
      const app = await loadFrontend(directory, true, {confirm: true, invoke: command => {
        if (command === "project_action") return pending;
        if (command === "install_manager_update") return {job_id: "update"};
      }});
      const modal = app.nodes["settings-modal"];
      modal.classList.remove("hidden");
      const edit = app.context.invokeNative("project_action", {action: "directory"}).catch(() => {});
      const update = app.context.installManager({latest: "2.1.0", can_install: true});
      await new Promise(resolve => setImmediate(resolve));
      assert.equal(modal.inert, true);
      assert.equal(app.calls.some(call => call.command === "install_manager_update"), false);
      finish();
      await Promise.all([edit, update]);
      assert.equal(app.calls.some(call => call.command === "install_manager_update"), !fail);
      assert.equal(modal.classList.contains("hidden"), !fail);
      assert.equal(modal.inert, false);
      if (fail) assert.match(app.nodes.log.textContent, /更新管理器失败.*保存目录失败/);
    }
  });

  test(`${relative}: 独立检查更新按钮等待完成且不重复请求`, async () => {
    let complete;
    let waiting = false;
    const result = new Promise(resolve => { complete = resolve; });
    const app = await loadFrontend(directory, true, {invoke: command => {
      if (waiting && command === "check_manager_update") return result;
    }});
    waiting = true;
    const button = app.nodes["check-manager-update"];
    const before = app.calls.length;
    const pending = button.listeners.click({target: button});
    assert.equal(button.disabled, true);
    await button.listeners.click({target: button});
    assert.equal(app.calls.slice(before).filter(call => call.command === "check_manager_update").length, 1);
    complete({has_update: false, current: "1.5.14"});
    await pending;
    assert.equal(button.disabled, false);
  });

  test(`${relative}: 发现新版本时启用前往下载更新按钮并调用原生 open_path 打开下载地址`, async () => {
    const app = await loadFrontend(directory, true, {invoke: command => {
      if (command === "check_manager_update") return {has_update: true, current: "1.5.14", latest: "1.5.15", url: "https://github.com/Xunzi229/OpenShelf/releases/tag/v1.5.15"};
    }});
    const checkBtn = app.nodes["check-manager-update"];
    const upBtn = app.nodes["upgrade-manager-btn"];
    await checkBtn.listeners.click({target: checkBtn});
    assert.equal(upBtn.disabled, false);
    assert.match(app.nodes["manager-update-msg"].innerHTML, /发现新版 v1\.5\.15/);
    await upBtn.onclick();
    const openCall = app.calls.find(call => call.command === "open_path" && call.args?.path === "https://github.com/Xunzi229/OpenShelf/releases/tag/v1.5.15");
    assert.ok(openCall, "点击前往下载更新应通过原生 open_path 打开下载链接");
  });

  test(`${relative}: 点击外部链接时拦截并调用 open_path 在默认浏览器中打开`, async () => {
    const app = await loadFrontend(directory, true);
    let prevented = false;
    const fakeLink = {
      getAttribute: name => name === "href" ? "https://github.com/Xunzi229/OpenShelf/releases" : null
    };
    await app.body.listeners.click({
      target: {
        closest: selector => selector === "a[href]" ? fakeLink : null
      },
      preventDefault: () => { prevented = true; }
    });
    assert.equal(prevented, true, "外部链接应阻止默认网页跳转");
    const openCall = app.calls.find(call => call.command === "open_path" && call.args?.path === "https://github.com/Xunzi229/OpenShelf/releases");
    assert.ok(openCall, "外部链接应通过原生 open_path 打开");
  });

  test(`${relative}: 软件库添加成功后仍保持已添加按钮禁用`, async () => {
    const app = await loadFrontend(directory);
    const button = {...element({libAddRepo: "example/tool", libAddName: "Tool"}), closest: () => null};
    await app.context.handleClick({target: button});
    assert.equal(button.textContent, "已添加");
    assert.equal(button.disabled, true);
  });

  test(`${relative}: 任务轮询使用 IPC 并记录任务完成`, async () => {
    const app = await loadFrontend(directory);
    await app.context.poll("test-job");
    const call = app.calls.find(call => call.command === "get_job");
    assert.equal(call.args.jobId, "test-job");
    assert.equal(app.nodes["progress-container"].classList.contains("hidden"), true);
    assert.match(app.nodes["log"].textContent, /管理页面就绪/);
    assert.match(app.nodes["log"].textContent, /安装完成/);
    assert.equal(app.requests.length, 0);
  });

  test(`${relative}: 修改操作返回完整状态且动作名称匹配原生命令`, async () => {
    const app = await loadFrontend(directory);
    const result = await app.context.api("/api/project/cli/clear-backups");
    assert.ok(result.projects.cli);
    assert.equal(result.deleted, 2);
    assert.equal(app.calls.find(call => call.command === "project_action").args.action, "clear_backups");
    const software = await app.context.api("/api/software/portable/add", {name: "test-tool"});
    assert.ok(Array.isArray(software.portable));
    await assert.rejects(app.context.api("/api/unknown"), /不支持此接口/);
    assert.equal(app.requests.length, 0);
  });

  test(`${relative}: Web 模式保持 GET 状态与任务查询、POST 设置`, async () => {
    const app = await loadFrontend(directory, false);
    await app.context.api("/api/job/web-job");
    await app.context.api("/api/settings", {download_workers: 8});
    assert.equal(app.requests.find(request => request.url === "/api/state").options.method, "GET");
    assert.equal(app.requests.find(request => request.url === "/api/job/web-job").options.method, "GET");
    const saved = app.requests.find(request => request.url === "/api/settings");
    assert.equal(saved.options.method, "POST");
    assert.equal(JSON.parse(saved.options.body).download_workers, 8);
  });

  test(`${relative}: 关联列表显示真实版本，缺失版本显示未知`, async () => {
    const fixtures = {
      packages: [{id: "v2rayn", name: "v2rayn", repository: "2dust/v2rayn", installed_version: "7.24.9"}],
      apps: [
        {id: "/Applications/v2rayN.app", name: "v2rayN", version: "7.24.9", directory: "/Applications/v2rayN.app"},
        {id: "/Applications/Unknown.app", name: "Unknown", version: "", directory: "/Applications/Unknown.app"}
      ]
    };
    const app = await loadFrontend(directory, true, fixtures);
    assert.match(app.nodes["panel-package"].innerHTML, />7\.24\.9<\/button>/);
    await app.context.openAssociateModal("v2rayn");
    assert.match(app.nodes["associate-table-body"].innerHTML, /<td>7\.24\.9<\/td>/);
    assert.match(app.nodes["associate-table-body"].innerHTML, /<td>未知<\/td>/);
    assert.ok(app.calls.some(call => call.command === "scan_installed_apps"));
    assert.equal(app.requests.length, 0);
  });

  test(`${relative}: 刷新本地版本重新读取原生状态`, async () => {
    const app = await loadFrontend(directory);
    app.calls.length = 0;
    await app.body.listeners.click({target: {
      id: "refresh-installed-btn", dataset: {}, closest: () => null
    }});
    assert.deepEqual(app.calls.map(call => call.command), ["scan_installed_apps", "get_state"]);
    assert.match(app.nodes.log.textContent, /已加载 0 条记录/);
    assert.equal(app.requests.length, 0);
  });

  test(`${relative}: 远程软件搜索通过 IPC 传递关键词并显示真实结果`, async () => {
    const app = await loadFrontend(directory, true, {
      packages: [{id: "v2rayn", name: "v2rayn", repository: "https://github.com/2dust/v2rayn"}],
      catalog: () => ({items: [{name: "v2rayN", repository: "https://github.com/2dust/v2rayN", description: "<em>macOS</em>"}], total: 1360})
    });
    app.nodes["library-category-select"].value = "终端工具";
    app.nodes["library-search-input"].value = " v2rayN ";
    app.nodes["library-search-github"].checked = true;
    await app.context.queryLibrary();
    const call = app.calls.find(call => call.command === "get_catalog");
    assert.equal(call.args.query, "v2rayN");
    assert.equal(call.args.search_github, true);
    assert.equal(call.args.category, "终端工具");
    assert.match(app.nodes["library-count-text"].textContent, /显示 1 \/ 1360/);
    assert.match(app.nodes["library-table-body"].innerHTML, /https:\/\/github.com\/2dust\/v2rayN/);
    assert.match(app.nodes["library-table-body"].innerHTML, /已添加/);
    assert.match(app.nodes["library-table-body"].innerHTML, /&lt;em&gt;macOS&lt;\/em&gt;/);
    assert.equal(app.requests.length, 0);
  });

  test(`${relative}: 原生搜索失败显示错误而不是空结果`, async () => {
    const app = await loadFrontend(directory, true, {
      catalog: async () => { throw "GitHub 搜索请求受限，请稍后重试。"; }
    });
    app.nodes["library-add-selected"].disabled = false;
    await app.context.queryLibrary();
    assert.match(app.nodes["library-table-body"].innerHTML, /GitHub 搜索请求受限/);
    assert.doesNotMatch(app.nodes["library-table-body"].innerHTML, /未找到匹配的软件|undefined/);
    assert.match(app.nodes["library-count-text"].textContent, /查询失败/);
    assert.equal(app.nodes["library-add-selected"].disabled, true);
  });

  test(`${relative}: 旧搜索结果不会覆盖新搜索且本地搜索不启用 GitHub`, async () => {
    let completeFirst;
    const app = await loadFrontend(directory, true, {
      catalog: args => args.query === "old" ? new Promise(resolve => { completeFirst = resolve; })
        : {items: [{name: "NewTool", repository: "https://github.com/example/new", description: "最新结果"}], total: 1}
    });
    app.nodes["library-search-input"].value = "old";
    app.nodes["library-search-github"].checked = true;
    const first = app.context.queryLibrary();
    app.nodes["library-search-input"].value = "new";
    app.nodes["library-search-github"].checked = false;
    await app.context.queryLibrary();
    completeFirst({items: [{name: "OldTool", repository: "https://github.com/example/old"}], total: 99});
    await first;
    assert.match(app.nodes["library-table-body"].innerHTML, /NewTool/);
    assert.doesNotMatch(app.nodes["library-table-body"].innerHTML, /OldTool/);
    assert.match(app.nodes["library-count-text"].textContent, /显示 1 \/ 1/);
    assert.equal(app.calls.filter(call => call.command === "get_catalog").at(-1).args.search_github, false);
  });

  test(`${relative}: 切换到 package 标签页自动触发状态刷新`, async () => {
    const app = await loadFrontend(directory, true);
    app.calls.length = 0;
    app.tabs[3].listeners.click();
    await new Promise(resolve => setImmediate(resolve));
    assert.ok(app.calls.some(call => call.command === "get_state"), "应调用 get_state 刷新状态");
  });

  test(`${relative}: triggerAutoRefresh 在 package 标签页主动触发状态刷新`, async () => {
    const app = await loadFrontend(directory, true);
    app.tabs[3].listeners.click();
    await new Promise(resolve => setImmediate(resolve));
    app.calls.length = 0;
    await app.context.triggerAutoRefresh(true);
    assert.ok(app.calls.some(call => call.command === "get_state"), "triggerAutoRefresh 应调用 get_state 刷新状态");
  });

  test(`${relative}: 表格软件列优先读取本地关联的软件名，本地未安装时读取远程项目的项目名称`, async () => {
    const app = await loadFrontend(directory, true, {
      packages: [
        {
          id: "auth-installed",
          name: "releases",
          repository: "https://github.com/Xunzi229/open-authenticator",
          installed_name: "Authenticator",
          installed_dir: "/Applications/Authenticator.app",
          installed_version: "1.0.8"
        },
        {
          id: "auth-uninstalled",
          name: "releases",
          repository: "https://github.com/Xunzi229/open-authenticator",
          installed_name: "",
          installed_dir: "",
          installed_version: ""
        },
        {
          id: "v2rayn-row",
          name: "v2rayn",
          repository: "https://github.com/2dust/v2rayn",
          installed_name: "v2rayN",
          installed_dir: "/Applications/v2rayN.app",
          installed_version: "7.25.4"
        }
      ]
    });
    app.tabs[3].listeners.click();
    await new Promise(resolve => setImmediate(resolve));
    const html = app.nodes["panel-package"].innerHTML;
    assert.match(html, /<strong>Authenticator<\/strong>/, "已关联本地软件应显示 Authenticator");
    assert.match(html, /<strong>open-authenticator<\/strong>/, "未安装本地软件应显示远程项目名称 open-authenticator");
    assert.match(html, /<strong>v2rayN<\/strong>/, "已关联本地软件应显示本地名称 v2rayN");
    assert.doesNotMatch(html, /<strong>releases<\/strong>/, "软件名绝不应显示为 releases");
  });

  test(`${relative}: 添加软件时从 GitHub 地址正确解析项目名而非 releases`, async () => {
    let addedArgs = null;
    const app = await loadFrontend(directory, true, {
      invoke: async (command, args) => {
        if (command === "software_action" && args.action === "add") {
          addedArgs = args.body;
          return {ok: true};
        }
      }
    });
    app.tabs[3].listeners.click();
    await new Promise(resolve => setImmediate(resolve));
    app.nodes["add-package-input"].value = "https://github.com/Xunzi229/open-authenticator/releases";
    await app.body.listeners.click({target: {id: "btn-add-package", dataset: {}, closest: () => null}});
    assert.ok(addedArgs, "应调用添加软件接口");
    assert.equal(addedArgs.name, "open-authenticator", "添加的软件名应为项目名称 open-authenticator 而非 releases");
  });

  test(`${relative}: 安装包表格行内直接提供 GitHub 地址输入框，修改后即时保存并更新`, async () => {
    const app = await loadFrontend(directory, true, {
      packages: [{id: "pkg-1", name: "v2rayn", repository: "https://github.com/2dust/v2rayn"}]
    });
    app.tabs[3].listeners.click();
    await new Promise(resolve => setImmediate(resolve));
    const html = app.nodes["panel-package"].innerHTML;
    assert.match(html, /data-row-repo="package"/, "行内应包含 GitHub 地址输入框");
    assert.match(html, /id="repo-package-pkg-1"/, "输入框应包含唯一 id");

    const repoInput = app.context.document.getElementById("repo-package-pkg-1");
    repoInput.dataset = {rowRepo: "package", id: "pkg-1"};
    repoInput.value = "https://github.com/clash-verge-rev/clash-verge-rev";
    await app.body.listeners.change({target: repoInput});

    const editCall = app.calls.find(call => call.args?.action === "edit" && call.args?.mode === "package");
    assert.ok(editCall, "应调用 package edit 接口");
    assert.equal(editCall.args.body.id, "pkg-1");
    assert.equal(editCall.args.body.repository, "https://github.com/clash-verge-rev/clash-verge-rev");
  });

  test(`${relative}: 免安装表格行内直接提供 GitHub 地址输入框，修改后即时保存`, async () => {
    const app = await loadFrontend(directory, true, {
      portable: [{id: "port-1", name: "rg", repository: "https://github.com/BurntSushi/ripgrep", directory: "/tmp/rg"}]
    });
    app.tabs[2].listeners.click();
    await new Promise(resolve => setImmediate(resolve));
    const html = app.nodes["panel-portable"].innerHTML;
    assert.match(html, /data-row-repo="portable"/, "免安装表格行内应包含 GitHub 地址输入框");
    assert.match(html, /id="repo-portable-port-1"/, "输入框应包含唯一 id");

    const repoInput = app.context.document.getElementById("repo-portable-port-1");
    repoInput.dataset = {rowRepo: "portable", id: "port-1"};
    repoInput.value = "https://github.com/sharkdp/fd";
    await app.body.listeners.change({target: repoInput});

    const editCall = app.calls.find(call => call.args?.action === "edit" && call.args?.mode === "portable");
    assert.ok(editCall, "应调用 portable edit 接口");
    assert.equal(editCall.args.body.id, "port-1");
    assert.equal(editCall.args.body.repository, "https://github.com/sharkdp/fd");
  });

  test(`${relative}: 行内 GitHub 地址为空时报错并还原原值`, async () => {
    const app = await loadFrontend(directory, true, {
      packages: [{id: "pkg-1", name: "v2rayn", repository: "https://github.com/2dust/v2rayn"}]
    });
    app.tabs[3].listeners.click();
    await new Promise(resolve => setImmediate(resolve));
    const repoInput = app.context.document.getElementById("repo-package-pkg-1");
    repoInput.dataset = {rowRepo: "package", id: "pkg-1"};
    repoInput.value = "   ";
    await app.body.listeners.change({target: repoInput});

    assert.equal(repoInput.value, "https://github.com/2dust/v2rayn", "输入空地址后应还原为原地址");
    const editCall = app.calls.find(call => call.args?.action === "edit" && call.args?.mode === "package");
    assert.equal(editCall, undefined, "空地址不应发起保存请求");
  });

  test(`${relative}: cli 在端口被其他进程占用时展示占用提示且点击启动阻止并提示`, async () => {
    const app = await loadFrontend(directory, true, {
      projects: {
        cli: {
          installed: true,
          is_running: false,
          service: "未运行（端口 8317 被其他程序占用：PID 58043，/path/to/cli-proxy-api）",
          port_info: {
            port: 8317,
            pid: 58043,
            command: "cli-proxy",
            path: "/path/to/cli-proxy-api"
          }
        }
      }
    });
    const html = app.nodes["panel-cli"].innerHTML;
    assert.match(html, /service-status-alert/, "端口被占用时应展示 alert 样式");
    assert.match(html, /58043/, "应包含占用进程 PID");
    assert.match(html, /service-status-detail/, "长路径应放入 detail 次级说明");
    assert.match(html, /\/path\/to\/cli-proxy-api/, "应包含占用程序路径");

    await app.body.listeners.click({target: {dataset: {project: "cli", action: "start"}, closest: () => null}});
    const startCall = app.calls.find(call => call.command === "project_action" && call.args?.action === "start");
    assert.equal(startCall, undefined, "端口被占用时不应触发后端启动命令");
    assert.match(app.nodes["toast-container"].textContent, /端口 8317 已被其他程序占用/, "应展示端口占用悬浮提示");
  });


  test(`${relative}: cli 端口被占用时定时器与聚焦事件触发自动刷新`, async () => {
    const app = await loadFrontend(directory, true, {
      visibleTabs: ["cli", "plus"],
      projects: {
        cli: {
          installed: true,
          is_running: false,
          service: "未运行（端口 8317 被其他程序占用：PID 58043）",
          port_info: {
            port: 8317,
            pid: 58043,
            command: "cli-proxy",
            path: "/path/to/cli-proxy-api"
          }
        }
      }
    });
    app.calls.length = 0;
    app.intervals[0]();
    await new Promise(resolve => setImmediate(resolve));
    assert.ok(app.calls.some(call => call.command === "get_state"), "端口占用时定时器应触发状态刷新");

    app.calls.length = 0;
    app.windowListeners.focus();
    await new Promise(resolve => setImmediate(resolve));
    assert.ok(app.calls.some(call => call.command === "get_state"), "窗口聚焦时应触发状态刷新");
  });

  test(`${relative}: cli 运行中状态不重复显示 运行中 (运行中 ...)`, async () => {
    const app = await loadFrontend(directory, true, {
      projects: {
        cli: {
          installed: true,
          is_running: true,
          service: "运行中（PID 12345）"
        }
      }
    });
    const html = app.nodes["panel-cli"].innerHTML;
    assert.doesNotMatch(html, /运行中\s*\(运行中/, "不应出现重复嵌套的运行中字样");
    assert.match(html, /运行中（PID 12345）/);
  });

  test(`${relative}: 点击置顶按钮切换置顶状态并持久化，置顶行优先排在最前`, async () => {
    let pinCall = null;
    const app = await loadFrontend(directory, true, {
      packages: [
        { id: "pkg-1", name: "app1", repository: "example/app1", pinned: false },
        { id: "pkg-2", name: "app2", repository: "example/app2", pinned: false }
      ],
      invoke: (cmd, args) => {
        if (cmd === "software_action" && args.action === "toggle_pin") {
          pinCall = args;
          return { ok: true, pinned: true };
        }
      }
    });
    app.tabs[3].listeners.click();
    await new Promise(resolve => setImmediate(resolve));

    // 点击 pkg-2 的置顶按钮
    const pinBtn = {
      dataset: { rowPin: "package", id: "pkg-2" },
      closest: sel => sel === "button, a" ? pinBtn : null
    };
    await app.body.listeners.click({ target: pinBtn });
    await new Promise(resolve => setImmediate(resolve));

    const call = app.calls.find(c => c.command === "software_action" && c.args.action === "toggle_pin");
    assert.ok(call, "应调用 software_action 的 toggle_pin");
    assert.equal(call.args.body.id, "pkg-2");

    const html = app.nodes["panel-package"].innerHTML;
    assert.match(html, /btn-pin is-pinned/, "置顶按钮应高亮展示");
    assert.match(html, /row-pinned/, "置顶行应带有 row-pinned 样式");
    assert.doesNotMatch(html, /pinned-badge/, "不应单独显示置顶文字徽章");

    // 检查顺序：pkg-2 置顶后应排在 pkg-1 前面
    const pos1 = html.indexOf("data-id=\"pkg-1\"");
    const pos2 = html.indexOf("data-id=\"pkg-2\"");
    assert.ok(pos2 !== -1 && pos1 !== -1 && pos2 < pos1, "置顶的 pkg-2 应排在未置顶的 pkg-1 前面");
  });

  test(`${relative}: 置顶和普通分组内均优先显示已安装软件`, async () => {
    const rows = [
      { id: "uninstalled", repository: "example/aa" },
      { id: "pinned-uninstalled", repository: "example/ab", pinned: true },
      { id: "installed-b", repository: "example/b", local: "1.0" },
      { id: "pinned-installed", repository: "example/c", pinned: true, local: "1.0" },
      { id: "installed-a", repository: "example/a", local: "1.0" }
    ];
    const app = await loadFrontend(directory, true, {
      portable: rows,
      packages: rows.map(row => row.id === "pinned-installed"
        ? { ...row, local: "", installed_dir: "/Applications/Tool.app" } : row)
    });
    const defaultOrder = ["pinned-installed", "pinned-uninstalled", "installed-b", "installed-a", "uninstalled"];
    for (const mode of ["portable", "package"]) {
      const order = () => Array.from(app.context.getSortedAndPinnedRows(mode), row => row.id);
      assert.deepEqual(order(), defaultOrder);
      app.context.handleColumnSort(mode, "repository");
      assert.deepEqual(order(), ["pinned-installed", "pinned-uninstalled", "installed-a", "installed-b", "uninstalled"]);
      app.context.handleColumnSort(mode, "repository");
      assert.deepEqual(order(), defaultOrder);
    }
  });

  test(`${relative}: 表格支持按列进行自然排序且置顶行始终排在最前面`, async () => {
    const app = await loadFrontend(directory, true, {
      packages: [
        { id: "pkg-1", name: "alpha", repository: "example/alpha", local: "1.2.0", pinned: false },
        { id: "pkg-2", name: "beta", repository: "example/beta", local: "1.10.0", pinned: false },
        { id: "pkg-pinned", name: "pinned-app", repository: "example/pinned", local: "2.0.0", pinned: true }
      ]
    });
    app.tabs[3].listeners.click();
    await new Promise(resolve => setImmediate(resolve));

    // 点击本地版本表头进行排序 (升序)
    const thLocal = {
      dataset: { sortMode: "package", sortCol: "local" },
      classList: { contains: () => true },
      closest: sel => sel === "th.sortable-th" ? thLocal : null
    };
    await app.body.listeners.click({ target: thLocal });
    await new Promise(resolve => setImmediate(resolve));

    let html = app.nodes["panel-package"].innerHTML;
    let posPinned = html.indexOf("data-id=\"pkg-pinned\"");
    let pos1 = html.indexOf("data-id=\"pkg-1\"");
    let pos2 = html.indexOf("data-id=\"pkg-2\"");
    assert.ok(posPinned < pos1 && posPinned < pos2, "置顶行始终在最前面");
    assert.ok(pos1 < pos2, "自然排序升序时 1.2.0 应排在 1.10.0 前面");

    // 再次点击同一列切换为降序
    await app.body.listeners.click({ target: thLocal });
    await new Promise(resolve => setImmediate(resolve));

    html = app.nodes["panel-package"].innerHTML;
    posPinned = html.indexOf("data-id=\"pkg-pinned\"");
    pos1 = html.indexOf("data-id=\"pkg-1\"");
    pos2 = html.indexOf("data-id=\"pkg-2\"");
    assert.ok(posPinned < pos1 && posPinned < pos2, "降序时置顶行依然在最前面");
    assert.ok(pos2 < pos1, "自然排序降序时 1.10.0 应排在 1.2.0 前面");
  });

  
  test(`${relative}: 软件有更新时不显示红色向上箭头指示符，且保持名称正常展示`, async () => {
    const app = await loadFrontend(directory, true, {
      packages: [
        { id: "pkg-1", name: "v2rayN", repository: "example/v2rayN", local: "7.25.4", update: true }
      ]
    });
    app.tabs[3].listeners.click();
    await new Promise(resolve => setImmediate(resolve));

    const html = app.nodes["panel-package"].innerHTML;
    assert.doesNotMatch(html, /<span class="red-indicator">↑\s*<\/span>/, "软件名列不应展示红色升级箭头");
    assert.match(html, /v2rayN/, "软件名应正常展示");
  });

  test(`${relative}: 表格不提供拖动排序，首行可正常点击置顶`, async () => {
    const app = await loadFrontend(directory, true, {
      packages: [
        { id: "pkg-1", name: "app1", repository: "example/1", pinned: false },
        { id: "pkg-2", name: "app2", repository: "example/2", pinned: false }
      ],
      invoke: (cmd, args) => {
        if (cmd === "software_action" && args.action === "toggle_pin") return { ok: true, pinned: true };
      }
    });
    app.tabs[3].listeners.click();
    await new Promise(resolve => setImmediate(resolve));

    const initial = app.nodes["panel-package"].innerHTML;
    assert.doesNotMatch(initial, /row-drag-handle|draggable/, "不应渲染拖动手柄或可拖动行");
    assert.equal(app.body.listeners.dragstart, undefined, "不应注册拖拽事件");

    const pinBtn = {
      dataset: { rowPin: "package", id: "pkg-1" },
      closest: sel => sel === "button, a" ? pinBtn : null
    };
    await app.body.listeners.click({ target: pinBtn });
    await new Promise(resolve => setImmediate(resolve));
    const call = app.calls.find(c => c.command === "software_action" && c.args.action === "toggle_pin");
    assert.equal(call?.args.body.id, "pkg-1", "首行置顶应调用 toggle_pin");
    assert.match(app.nodes["panel-package"].innerHTML, /row-pinned/);
  });

  test(`${relative}: 新配置默认将免安装软件和安装向导软件排在前面并仅显示这两页`, async () => {
    const app = await loadFrontend(directory, true);
    const tabs = app.nodes["main-tabs"].children;
    assert.deepEqual(tabs.map(tab => tab.dataset.tab), ["portable", "package", "cli", "plus"]);
    assert.deepEqual(tabs.map(tab => tab.classList.contains("hidden")), [false, false, true, true]);
    assert.deepEqual(tabs.map(tab => app.nodes[`tab-visible-${tab.dataset.tab}`].checked), [true, true, false, false]);
    assert.equal(tabs[0].classList.contains("active"), true);
  });

  test(`${relative}: 旧配置保留勾选，移动显示或隐藏页面后按指定顺序加载`, async () => {
    const app = await loadFrontend(directory, true, {visibleTabs: ["cli", "package", "portable"]});
    const {nodes} = app;
    const active = () => nodes["main-tabs"].children.find(tab => tab.classList.contains("active")).dataset.tab;
    assert.equal(active(), "portable");
    assert.equal(nodes["tab-visible-cli"].checked, true);
    assert.equal(nodes["tab-visible-plus"].checked, false);
    assert.equal(nodes["tab-up-portable"].disabled, true);
    assert.equal(nodes["tab-down-plus"].disabled, true);
    await nodes["tab-up-package"].listeners.click();
    assert.equal(active(), "portable");
    assert.equal(nodes["tab-up-package"].disabled, true);
    await nodes["tab-up-plus"].listeners.click();
    const order = ["package", "portable", "plus", "cli"];
    const saved = app.calls.filter(call => call.command === "save_settings").at(-1).args;
    assert.deepEqual(Array.from(saved.tab_order), order);
    assert.deepEqual(Array.from(saved.visible_tabs), ["package", "portable", "cli"]);
    for (const name of ["main-tabs", "feature-options"]) {
      assert.deepEqual(nodes[name].children.map(row => row.dataset.tab), order);
    }
    nodes["tab-visible-portable"].checked = false;
    await nodes["tab-visible-portable"].listeners.change();
    assert.equal(active(), "package");
    const restored = await loadFrontend(directory, true, {tabOrder: order, visibleTabs: ["cli", "plus"]});
    assert.deepEqual(restored.nodes["main-tabs"].children.map(row => row.dataset.tab), order);
    assert.equal(restored.nodes["panel-plus"].classList.contains("hidden"), false);
  });

  test(`${relative}: 顺序保存失败时可撤销或重试，刷新保留草稿`, async () => {
    let fail = true;
    const app = await loadFrontend(directory, true, {invoke(command) {
      if (command === "save_settings" && fail) throw new Error("写入配置失败");
    }});
    const {nodes} = app;
    const first = name => nodes[name].children[0].dataset.tab;
    await nodes["tab-down-portable"].listeners.click();
    await app.context.refresh();
    assert.equal(first("feature-options"), "package");
    assert.equal(first("main-tabs"), "portable");
    nodes["settings-revert"].listeners.click();
    assert.equal(first("feature-options"), "portable");
    await nodes["tab-down-portable"].listeners.click();
    fail = false;
    await nodes["settings-done-btn"].listeners.click();
    assert.equal(first("main-tabs"), "package");
  });

  test(`${relative}: 隐藏的页面不显示，当前页被隐藏时切换到第一个可见页面且不自动检查`, async () => {
    const app = await loadFrontend(directory, true, {visibleTabs: ["portable", "package"], lastCheck: 0});
    assert.deepEqual(app.tabs.map(tab => tab.classList.contains("hidden")), [true, true, false, false]);
    assert.equal(app.nodes["tab-visible-cli"].checked, false);
    assert.equal(app.nodes["panel-cli"].classList.contains("hidden"), true);
    assert.equal(app.nodes["panel-portable"].classList.contains("hidden"), false);
    assert.equal(app.tabs[2].classList.contains("active"), true);
    assert.equal(app.calls.filter(call => call.command === "project_action" && call.args?.action === "check").length, 0);
  });

  test(`${relative}: 取消勾选页面时保存显示列表，不能全部取消`, async () => {
    let currentVisible = ["cli", "plus"];
    let cachedState = null;
    const app = await loadFrontend(directory, true, {
      visibleTabs: currentVisible,
      invoke: async (command, args) => {
        if (command === "save_settings") {
          currentVisible = Array.from(args.visible_tabs);
          return {...cachedState, visible_tabs: currentVisible};
        }
        if (command === "get_state") {
          cachedState = {
            version: "1.5.24", proxy_enabled: false, proxy: "", github_mirror: "", mirror_use_proxy: false,
            download_directory: "/tmp/downloads", download_workers: 4, prerelease: false, visible_tabs: currentVisible,
            manager_update: {current: "1.5.24", latest: "1.5.24", has_update: false, checked: true},
            projects: {
              cli: {key: "cli", title: "CLIProxyAPI", executable: "cli-proxy-api", installed: false, local: "", latest: "1.0.0", update: false, running: false, brew_installed: false, brew_conf: "", can_edit_directory: false, directory: "", admin_key: "", key_error: ""},
              plus: {key: "plus", title: "CPA-Manager-Plus", executable: "cpa-manager-plus", installed: false, local: "", latest: "1.0.0", update: false, running: false, brew_installed: false, brew_conf: "", can_edit_directory: true, directory: "/tmp/plus", admin_key: "", key_error: ""}
            },
            portable: [], packages: [], categories: ["全部"], catalog: []
          };
          return cachedState;
        }
      }
    });
    assert.equal(app.nodes["workspace-shell"].classList.contains("single-tab"), false);
    assert.equal(app.nodes["nav-wrap"].classList.contains("hidden"), false);
    const plus = app.nodes["tab-visible-plus"];
    plus.checked = false;
    await plus.listeners.change({target: plus});
    const save = app.calls.filter(call => call.command === "save_settings").pop();
    assert.deepEqual(Array.from(save.args.visible_tabs), ["cli"]);
    assert.equal(app.nodes["workspace-shell"].classList.contains("single-tab"), true);
    assert.equal(app.nodes["nav-wrap"].classList.contains("hidden"), true);

    const cli = app.nodes["tab-visible-cli"];
    const before = app.calls.length;
    ["plus", "portable", "package"].forEach(key => { app.nodes[`tab-visible-${key}`].checked = false; });
    cli.checked = false;
    await cli.listeners.change({target: cli});
    assert.equal(cli.checked, true, "最后一个页面不能取消勾选");
    assert.equal(app.calls.slice(before).filter(call => call.command === "save_settings").length, 0);
  });

  test(`${relative}: 仅保留单个页面时隐藏顶部 Tab 栏并支持恢复多页`, async () => {
    let currentVisible = ["package"];
    let cachedState = null;
    const app = await loadFrontend(directory, true, {
      visibleTabs: currentVisible,
      invoke: async (command, args) => {
        if (command === "save_settings") {
          currentVisible = Array.from(args.visible_tabs);
          return {...cachedState, visible_tabs: currentVisible};
        }
        if (command === "get_state") {
          cachedState = {
            version: "1.5.24", proxy_enabled: false, proxy: "", github_mirror: "", mirror_use_proxy: false,
            download_directory: "/tmp/downloads", download_workers: 4, prerelease: false, visible_tabs: currentVisible,
            manager_update: {current: "1.5.24", latest: "1.5.24", has_update: false, checked: true},
            projects: {
              cli: {key: "cli", title: "CLIProxyAPI", executable: "cli-proxy-api", installed: false, local: "", latest: "1.0.0", update: false, running: false, brew_installed: false, brew_conf: "", can_edit_directory: false, directory: "", admin_key: "", key_error: ""},
              plus: {key: "plus", title: "CPA-Manager-Plus", executable: "cpa-manager-plus", installed: false, local: "", latest: "1.0.0", update: false, running: false, brew_installed: false, brew_conf: "", can_edit_directory: true, directory: "/tmp/plus", admin_key: "", key_error: ""}
            },
            portable: [], packages: [], categories: ["全部"], catalog: []
          };
          return cachedState;
        }
      }
    });
    assert.equal(app.nodes["workspace-shell"].classList.contains("single-tab"), true);
    assert.equal(app.nodes["nav-wrap"].classList.contains("hidden"), true);
    const cli = app.nodes["tab-visible-cli"];
    cli.checked = true;
    await cli.listeners.change({target: cli});
    assert.equal(app.nodes["workspace-shell"].classList.contains("single-tab"), false);
    assert.equal(app.nodes["nav-wrap"].classList.contains("hidden"), false);
  });

  test(`${relative}: 多个检查依次完成，排队时保留取消按钮并隐藏下载条`, async () => {
    const jobPolls = {"job-1": 0, "job-2": 0, "job-3": 0};
    const cancelVisibility = [];
    const observedHiddenBeforeAllDone = [];
    let created = 0;
    const app = await loadFrontend(directory, true, {
      packages: [
        { id: "pkg-1", name: "Clash Verge", repository: "example/clash" },
        { id: "pkg-2", name: "dbx", repository: "example/dbx" }
      ],
      invoke: async (command, args) => {
        if (command === "software_action" && args.action === "check") {
          created += 1;
          return { job_id: `job-${created}`, queued: created > 1 };
        }
        if (command === "project_action" && args.action === "check") {
          created += 1;
          return { job_id: `job-${created}`, queued: created > 1 };
        }
        if (command === "get_job") {
          const id = args.jobId;
          const step = ++jobPolls[id];
          if (id === "job-1") {
            if (step === 1) return { id, done: false, queued: false, progress: 55, lines: ["正在检查 Clash Verge…"] };
            return { id, done: true, queued: false, progress: 100, lines: ["正在检查 Clash Verge…", "任务完成。"] };
          }
          if (id === "job-2") {
            if (step <= 2) {
              cancelVisibility.push(!app.nodes.cancel.classList.contains("hidden"));
              return { id, done: false, queued: true, progress: 0, lines: ["已加入检查队列，等待当前任务完成…"] };
            }
            observedHiddenBeforeAllDone.push(app.nodes["progress-container"].classList.contains("hidden"));
            if (step === 3) return { id, done: false, queued: false, progress: 75, lines: ["已加入检查队列，等待当前任务完成…", "正在检查 dbx…"] };
            return { id, done: true, queued: false, progress: 100, lines: ["已加入检查队列，等待当前任务完成…", "正在检查 dbx…", "任务完成。"] };
          }
          if (step <= 4) return { id, done: false, queued: true, progress: 0, lines: ["已加入检查队列，等待当前任务完成…"] };
          return { id, done: true, queued: false, progress: 100, lines: ["已加入检查队列，等待当前任务完成…", "任务完成。"] };
        }
      }
    });

    const btn1 = { ...element({ rowCheck: "package", id: "pkg-1" }), closest: () => null };
    const btn2 = { ...element({ rowCheck: "package", id: "pkg-2" }), closest: () => null };
    const btn3 = { ...element({ project: "cli", action: "check" }), closest: () => null };

    const p1 = app.context.handleClick({ target: btn1 });
    const p2 = app.context.handleClick({ target: btn2 });
    const p3 = app.context.handleClick({ target: btn3 });
    assert.equal(btn1.disabled, true);
    assert.equal(btn2.disabled, true);
    assert.equal(btn3.disabled, true);

    await Promise.all([p1, p2, p3]);

    assert.equal(btn1.disabled, false);
    assert.equal(btn2.disabled, false);
    assert.equal(btn3.disabled, false);
    assert.ok(cancelVisibility.length > 0 && cancelVisibility.every(Boolean), "排队时仍可取消任务");
    assert.ok(observedHiddenBeforeAllDone.length > 0 && observedHiddenBeforeAllDone.every(Boolean), "检查时隐藏下载条");
    assert.equal(app.nodes["progress-container"].classList.contains("hidden"), true, "队列完成后隐藏下载条");
    assert.match(app.nodes.log.textContent, /已加入检查队列/);
    assert.doesNotMatch(app.nodes.log.textContent, /已有任务正在执行/);
  });

  test(`${relative}: 点击清空日志按钮清空现有日志且不影响后续新日志输出`, async () => {
    const app = await loadFrontend(directory);
    assert.ok(app.nodes["clear-log-btn"], "应存在 clear-log-btn 按钮");
    assert.match(app.nodes.log.textContent, /管理页面就绪/);

    await app.nodes["clear-log-btn"].listeners.click();
    assert.equal(app.nodes.log.textContent, "");

    app.context.logLine("后续操作日志");
    assert.match(app.nodes.log.textContent, /后续操作日志/);
    assert.doesNotMatch(app.nodes.log.textContent, /管理页面就绪/);
  });

  test(`${relative}: 安装包标签仅在已安装软件可升级时显示红点`, async () => {
    const current = {id: "current", repository: "example/current", installed_version: "1.0.0", latest: "1.0.0", update: false};
    const app = await loadFrontend(directory, true, {packages: [
      {id: "uninstalled", repository: "example/uninstalled", latest: "1.0.0", update: true},
      {id: "unknown", repository: "example/unknown", installed_dir: "/Applications/Unknown.app", update: true},
      current
    ]});
    const badge = app.nodes["dot-package"];
    assert.equal(badge.classList.contains("hidden"), true);

    current.latest = "2.0.0";
    current.update = true;
    await app.context.refresh();
    assert.equal(badge.classList.contains("hidden"), false);

    current.installed_version = "2.0.0";
    current.update = false;
    await app.context.refresh();
    assert.equal(badge.classList.contains("hidden"), true);
  });

  test(`${relative}: 已安装且无更新时显示重装并使用浅灰样式，有更新显示升级，未安装显示安装`, async () => {
    const app = await loadFrontend(directory, true, {
      packages: [
        { id: "pkg-uninstalled", name: "sparkle", repository: "https://github.com/xishang0128/sparkle", latest: "1.26.10", local: "", installed_version: "", installed_dir: "", update: true },
        { id: "pkg-current", name: "clash-party", repository: "https://github.com/mihomo-party-org/clash-party", latest: "v2.0.4", local: "2.0.4", installed_version: "2.0.4", installed_dir: "/Applications/Clash Party.app", update: false },
        { id: "pkg-outdated", name: "verge", repository: "https://github.com/clash-verge-rev/clash-verge-rev", latest: "v2.5.9", local: "2.5.8", installed_version: "2.5.8", installed_dir: "/Applications/Clash Verge.app", update: true }
      ],
      portable: [
        { id: "port-uninstalled", name: "fd", directory: "/tmp/fd", repository: "https://github.com/sharkdp/fd", latest: "v10.0.0", local: "", update: true },
        { id: "port-current", name: "rg", directory: "/tmp/rg", repository: "https://github.com/BurntSushi/ripgrep", latest: "14.1.1", local: "14.1.1", update: false },
        { id: "port-outdated", name: "jq", directory: "/tmp/jq", repository: "https://github.com/jqlang/jq", latest: "jq-1.7.1", local: "jq-1.7", update: true }
      ]
    });

    const pkgHtml = app.nodes["panel-package"].innerHTML;
    assert.match(pkgHtml, /data-row-install="package" data-id="pkg-uninstalled">安装<\/button>/);
    assert.match(pkgHtml, /btn-muted"[^>]*data-row-install="package" data-id="pkg-current">重装<\/button>/);
    assert.match(pkgHtml, /btn-primary"[^>]*data-row-install="package" data-id="pkg-outdated">升级<\/button>/);

    const portHtml = app.nodes["panel-portable"].innerHTML;
    assert.match(portHtml, /data-row-install="portable" data-id="port-uninstalled">安装<\/button>/);
    assert.match(portHtml, /btn-muted"[^>]*data-row-install="portable" data-id="port-current">重装<\/button>/);
    assert.match(portHtml, /btn-primary"[^>]*data-row-install="portable" data-id="port-outdated">升级<\/button>/);
  });

  test(`${relative}: safeHttpUrl 拒绝 javascript URL 且自检弹窗转义命令输出`, async () => {
    const app = await loadFrontend(directory, true, {
      invoke: async command => {
        if (command === "macos_doctor") {
          return {
            mac_version: "15.0<img src=x onerror=alert(1)>",
            is_apple_silicon: true,
            free_disk_gb: 88,
            ports: {
              "8317": { command: "<script>alert(1)</script>" },
              "18317": { status: "空闲可用" }
            },
            has_local_bin_in_path: true
          };
        }
      }
    });
    assert.equal(app.context.safeHttpUrl("javascript:alert(1)"), "#");
    assert.equal(app.context.safeHttpUrl("https://github.com/a/b"), "https://github.com/a/b");
    await app.nodes["mac-doctor-btn"].listeners.click();
    const html = app.nodes["doctor-modal-content"].innerHTML;
    assert.doesNotMatch(html, /<script>|<img src=x/);
    assert.match(html, /&lt;script&gt;alert\(1\)&lt;\/script&gt;/);
  });

}
