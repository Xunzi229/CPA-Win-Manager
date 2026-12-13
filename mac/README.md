# CPA Mac 管理器

macOS 上管理 [CLIProxyAPI](https://github.com/router-for-me/CLIProxyAPI) 和 [CPA-Manager-Plus](https://github.com/seakee/CPA-Manager-Plus)，也可以安装带 GitHub Release 的免安装软件和 dmg/pkg。

## 架构说明

采用 **Tauri v2 原生桌面架构**（位于 `mac/tauri/`），体积轻巧，基于 Rust + 系统 WKWebView 原生窗口，无需用户本机预装 Python，独立打包为 `.app` 与 `.dmg`：
- **桌面外壳与本地能力**：`mac/tauri/src-tauri/`（窗口管理、配置持久化、已安装应用扫描、GitHub 搜索与任务调度）
- **前端界面**：`mac/cpa_mac/ui/web/`。`app.js` 负责初始化和页面事件，`index.html` 按依赖顺序加载状态、通信、导航、交互、面板、项目、版本、设置、任务、日志和生命周期模块。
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
- **GitHub 下载反代**：界面中可选择 GitHub 官方源、gh-proxy.com、ghfast.top 或自定义反代前缀。镜像下载默认直连，可单独开启“镜像下载使用代理”；官方源及版本查询沿用全局代理设置。镜像返回 403、429 等拒绝响应时，记录原因并回退官方源，保留文件校验。日志显示实际地址、代理、HTTP 状态及分段信息，保留完整的链接查询参数和代理凭据。**分享日志前请检查敏感信息。** Homebrew 安装仍沿用原有访问方式。
- **安全沙箱存储**：数据与设置保存在 `~/Library/Application Support/CPA-Unified-Manager/`，权限仅当前用户可读写。

---

## 关闭窗口、保存与任务控制

- 关闭主窗口或退出应用时，先等待设置和正在写入的页面编辑。保存成功后停止接收任务，取消排队和可中断的操作，等待文件写入和后台组件结束后退出。
- 连续编辑设置时，保存请求串行执行，合并尚未写入的中间值。配置写入同目录临时文件并同步到磁盘，原子替换成功后再更新内存。保存失败会保留输入并阻止退出，可点“完成”重试，或点“撤销未保存的修改”恢复上次保存的值。
- 下载支持暂停、继续和按任务取消。切换页面不会丢失后台任务。暂停和取消在下一个检查点生效，网络请求可能需要等待读取超时。文件提交期间会等待当前操作结束，多文件替换失败时尝试回滚。
- 项目、免安装软件和 Homebrew 管理的 CLIProxyAPI 更新共用文件替换与回滚逻辑。项目更新在 `.update-backups` 下保留旧文件。若回滚失败，错误提示会指出备份位置。
- 界面保留最近 500 行日志，按网络、超时、权限、文件、校验等类别显示错误。主动取消只记日志。

## 管理器更新

启动时检查管理器版本，运行期间每 5 小时检查一次，也可在设置中手动检查。选择“更新并重启”并确认后，应用重新查询发布版本，校验当前架构的 ZIP、官方 SHA256、应用标识、版本、可执行文件架构和签名完整性。默认发布包使用临时签名，签名检查无法认证开发者身份。

更新需要从已安装的 `.app` 启动，且应用所在目录可写。验证通过后在同一文件系统内原子交换应用，等待旧进程退出后重新打开。旧进程退出超时或系统启动命令失败时会尝试换回原版本。系统接受启动请求后发生的崩溃无法自动回滚。缺少匹配的 ZIP 时可前往发布页手动下载，缺少可信校验值时停止替换。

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

# 前端与 Rust 单元测试，未打包时跳过嵌入业务组件
node --test mac/tests/test_mac_frontend.cjs
TAURI_CONFIG='{"bundle":{"resources":[]}}' cargo test --locked --manifest-path mac/tauri/src-tauri/Cargo.toml --lib
```

测试工作流覆盖 Apple Silicon 和 Intel 两种 macOS 环境。发布脚本 `mac/tauri/release.sh` 会运行打包后的组件读取版本，再用自更新代码检查实际生成的 ZIP，解压后核对应用信息、架构和签名。

---

## 使用与权限说明

1. **双击启动**：
   双击 `CPA Mac Manager.app` 即可直接打开管理界面。
2. **解除 Gatekeeper 隔离（若 macOS 拦截未签名应用）**：
   若首次打开提示“无法验证开发者”或“已损坏”，在终端中执行解除隔离命令：
   ```bash
   sudo xattr -rd com.apple.quarantine "/Applications/CPA Mac Manager.app"
   ```
