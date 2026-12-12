# 项目结构与开发约定

Windows 主线采用 **C# 5（.NET Framework 4.8 + WPF）** 实现，零第三方依赖，直接调用 Windows 自带 `csc.exe` 编译为仓库根目录下的单个独立可执行文件 `CPA-Unified-Manager.exe`。

```text
src/
  app.manifest                  # Windows 10/11 兼容性与 PerMonitorV2 高 DPI 清单
  AppVersion.cs                 # 源码及编译注入版本号
  JsonUtil.cs                   # 零依赖 RFC 8259 JSON 解析/序列化与 CLIProxyAPI YAML 读写
  CoreUtils.cs                  # 路径、文件锁、安全路径校验、DPAPI、单实例、提权、PE/端口/进程/服务探测
  NetworkAndDownload.cs         # 代理校验、GitHub 镜像路由与自动回退、脱敏日志、多线程断点下载引擎
  SettingsAndCatalog.cs         # 配置迁移存储、内置软件库目录、注册表软件关联、备份清理、任务队列
  GitHubAndCache.cs             # GitHub Release 查询/网页抓取回退/推荐打分/校验下载与版本缓存
  ReleaseState.cs               # 版本偏好、会话缓存、切换时的状态失效与保存失败回滚
  SoftwareProfileStore.cs       # 轻量软件配置、旧版目录迁移与磁盘缓存恢复
  ProjectBackends.cs            # CLIProxyAPI、CPA-Manager-Plus 与管理器自更新后端
  SoftwareBackends.cs           # 免安装软件事务安装/回滚与安装向导软件复用/清理后端
  Theme.cs                      # WPF 矢量圆角/阴影主题资源、现代选目录弹窗、提示框
  UiWidgets.cs                  # 日志面板、表格高度调节、双联动冻结操作表格、软件库与关联弹窗
  ProjectPage.cs                # CLIProxyAPI 与 CPA-Manager-Plus 服务管理页面
  PortablePage.cs               # 免安装软件列表页面
  InstallerPage.cs              # 安装向导软件列表页面
  SettingsWindow.cs             # 设置与管理器更新对话框
  MainWindow.cs                 # 主窗口、页签管理、窗口几何状态与生命周期协调
  Program.cs                    # [STAThread] 入口、参数解析与单实例互斥锁
tests/
  CpaManagerTests.cs            # 零依赖 C# 单元测试与本地 HTTP 集成测试
build.ps1 / build.bat           # 调用系统自带 csc.exe 的构建脚本（含优雅关闭与重启生命周期）
test.ps1                        # 编译运行 C# 测试、build.ps1 生命周期测试与 EXE 冒烟测试
assets/                         # 程序图标
docs/                           # 开发文档
mac/                            # macOS 独立实现
.github/workflows/test.yml      # Windows 构建与回归验证
.github/workflows/release.yml   # Windows & macOS Release 发布
```

## 版本查询与设置切换

- `ReleaseState` 管理当前版本查询会话和管理器更新信息。免安装与安装向导页面共用 `ReleaseSession` 的 10 分钟内存缓存，单项强制检查跳过缓存。磁盘缓存用于恢复界面和选择，不代替联网刷新。
- 提交任务时捕获 `Releases.Current`，处理版本结果前比较会话实例。切换预发布偏好后，即使用户又切回原设置，旧任务也不能覆盖当前版本或污染新会话缓存。文件操作仍正常收尾，下载和清理结果只合并历史记录。
- 保存偏好时先移除旧版本和检查记录，保留本地版本、附件偏好、安装关联和下载历史。写入失败恢复原会话和配置；成功后再刷新页面并清理磁盘缓存。管理器自更新继续使用自己的任务代号区分检查与安装。

## Windows 配置与磁盘缓存

- `SoftwareProfileStore` 把软件列表投影成轻量配置。保留 `selected_version`、`selected_asset`、附件偏好、安装关联和历史；完整 `release`、`release_catalog` 不参与常规设置序列化。主窗口比较已保存的配置快照，内容未变时跳过序列化和写入。
- 两个页面都使用 `ReleaseCache`，分别存放在 `.release-cache/` 和 `.release-cache/installers/`。缓存键按仓库和预发布偏好区分。安装向导按保存的版本标签恢复选择，直接安装时若找不到原版本或附件则提示重新检查，不自动换包。
- 升级时先校验并导入内嵌目录；若所选版本不在目录中，将其一并保留。缓存原子写入成功后精简配置。迁移期间未写入的旧目录仍随配置保存，不阻塞其他设置。
- 新目录在后台按脏条目写入。写入时释放内存锁，只在快照仍是当前条目时清除脏标记。清空缓存与写入串行执行，退出时等待待写条目完成。单个文件失败不影响其他条目，后续写入或退出时重试。

## 构建与验证

编译（输出根目录 `CPA-Unified-Manager.exe`）：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

也可指定独立输出目录，避免覆盖正在运行的 EXE：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -OutputDirectory .build\preview
```

运行全量回归测试（包含 C# 单元测试、本地 HTTP 多线程下载测试、DPAPI 迁移测试、PowerShell `build.ps1` 生命周期测试和 `--smoke-report` 冒烟测试）：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\test.ps1
```
