# CPA Mac 管理器

macOS 上管理 [CLIProxyAPI](https://github.com/router-for-me/CLIProxyAPI) 和 [CPA-Manager-Plus](https://github.com/seakee/CPA-Manager-Plus)，也可以安装带 GitHub Release 的免安装软件和 dmg/pkg。

## 架构说明

采用 **Tauri v2 原生桌面架构**（位于 `mac/tauri/`），体积轻巧，基于 Rust + 系统 WKWebView 原生窗口，无需用户本机预装 Python，独立打包为 `.app` 与 `.dmg`：
- **桌面外壳与本地能力**：`mac/tauri/src-tauri/`（窗口管理、配置持久化、已安装应用扫描、GitHub 搜索与任务调度）
- **前端界面**：`mac/cpa_mac/ui/web/`（`index.html`、`style.css`、`app.js`）
- **内部后端侧车**：`mac/cpa_mac/native_worker.py`（打包为内置 `cpa-native-worker` 资源，负责 Homebrew / LaunchAgent 服务控制、GitHub Release 获取与多线程分块下载校验）

---

## 界面截图

![CLIProxyAPI](../img/mac/01-CLIProxyAPI.png)
![CPA-Manager-Plus](../img/mac/02-CPA-Manager-Plus.png)
![免安装软件](../img/mac/03-免安装软件.png)
![安装向导软件](../img/mac/04-安装向导软件.png)
![设置](../img/mac/05-设置.png)

## 功能特性

- **服务生命周期管控**：按本机架构下载 darwin 安装包，校验 SHA256，安装、启动、停止、重启。已有 `config.yaml` / `config.json` 不会被覆盖。服务启动后一键直达 Web 控制台（`/management.html`）。
- **免安装软件管理**：支持 zip、tar.gz、tar.xz、tar.bz2 和单文件，优先选择 darwin 且架构匹配的附件。每行可以单独检查或安装，有新版本时标出红点与可更新标识。
- **安装包向导管理**：下载 dmg/pkg 后用系统打开。下载目录里已有且校验通过的文件直接复用。
- **移除软件记录**：右键免安装软件或安装包列表中的任意一行，选择“移除记录”。此操作不会卸载软件或删除本地文件。
- **内置软件库与搜索**：内置高效开发工具库（ripgrep、fd、jq、wezterm 等），支持根据仓库名称直接搜索与一键添加。
- **网络与并发优化**：支持 HTTP/HTTPS 代理配置，1~16 多线程分块并发下载，支持断点续传；支持预发布版本（Pre-release）勾选开关；集成 10 分钟 Release 目录缓存与 403 速率限制自动回退网页抓取。
- **GitHub 下载反代**：界面中可选择 GitHub 官方源、gh-proxy.com、ghfast.top 或自定义反代前缀。镜像下载默认直连，可单独开启“镜像下载使用代理”；官方源及版本查询沿用全局代理设置。镜像返回 403、429 等拒绝响应时，记录原因并回退官方源，保留文件校验。日志显示实际地址、代理、HTTP 状态及分段信息，并隐藏账号密码和查询参数。Homebrew 安装仍沿用原有访问方式。
- **安全沙箱存储**：数据与设置保存在 `~/Library/Application Support/CPA-Unified-Manager/`，权限仅当前用户可读写。

---

## 打包与测试

代码位于 `mac/tauri/`，采用 Tauri v2 + Rust 构建：

### 1. 一键构建与本地安装（在 macOS 下执行）
```bash
cd mac/tauri
chmod +x build.sh
./build.sh
```
或者在 `mac/` 根目录下运行：
```bash
./build_mac.sh tauri
```

打包完成后，产物位于 `mac/tauri/src-tauri/target/release/bundle/`：
- `dmg/CPA Mac Manager.dmg`：开箱即用的安装盘映像。
- `macos/CPA Mac Manager.app`：原生独立应用程序。

### 2. 运行测试
```bash
# Python 后端单元测试
python3 -m unittest discover -s mac/tests -p 'test_mac_*.py' -v

# 前端与 Rust 单元测试
node --test mac/tests/test_mac_frontend.cjs
cargo test --manifest-path mac/tauri/src-tauri/Cargo.toml --lib
```

---

## 使用与权限说明

1. **双击启动**：
   双击 `CPA Mac Manager.app` 即可直接打开管理界面。
2. **解除 Gatekeeper 隔离（若 macOS 拦截未签名应用）**：
   若首次打开提示“无法验证开发者”或“已损坏”，在终端中执行解除隔离命令：
   ```bash
   sudo xattr -rd com.apple.quarantine "/Applications/CPA Mac Manager.app"
   ```
