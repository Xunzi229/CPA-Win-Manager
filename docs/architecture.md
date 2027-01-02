# 项目结构与开发约定

Windows 主线采用 **C# 5（.NET Framework 4.8 + WPF）** 实现，零第三方依赖，直接调用 Windows 自带 `csc.exe` 编译为仓库根目录下的单个独立可执行文件 `CPA-Unified-Manager.exe`。

```text
src/
  app.manifest                  # Windows 10/11 兼容性与 PerMonitorV2 高 DPI 清单
  AppVersion.cs                 # 源码及编译注入版本号
  Program.cs                    # [STAThread] 入口、参数解析与单实例互斥锁
  Core/                         # JSON/YAML 解析、仓库地址、版本比较、内置软件目录
    Models/                     # 软件配置视图、管理器发布信息与旧格式转换
  Infrastructure/
    Network/                    # 网络路由、HTTP、断点下载、GitHub Release 查询与校验
    Storage/                    # 文件安全与锁、解压、配置读写、版本及磁盘缓存
    Windows/                    # DPAPI、提权、单实例、系统架构、进程服务与已安装软件
  Services/                     # 项目和软件安装、管理器自更新、备份清理、任务队列、版本会话
    Configuration/              # ManagerSettings 配置会话、AppConfig 规则、SoftwareProfileStore 迁移与恢复
    Diagnostics/                # 异常分类、日志条目、提示与记录策略
  UI/                           # 主窗口、窗口状态、WPF 主题与通知
    Controls/                   # 日志面板、共享任务面板、冻结操作表格、表格行模型与高度调节
    Dialogs/                    # 窗口交互服务、设置、软件库、已安装软件关联、目录选择与提示框
    Navigation/                 # 页面注册、页签导航、任务控制路由和窗口生命周期
    Pages/                      # IManagerPage、项目、免安装和安装向导页面
    ViewModels/                 # 项目、软件和管理器更新的状态、命令与结果处理
tests/
  CpaManagerTests.cs            # 零依赖 C# 单元测试与本地 HTTP 集成测试
  NavigationTests.cs            # 页面切换、跨页任务控制、模态窗口与关闭恢复测试
  ViewModelTests.cs             # 配置事务、项目操作、管理器更新与设置窗口绑定测试
build.ps1 / build.bat           # 调用系统自带 csc.exe 的构建脚本（含优雅关闭与重启生命周期）
test.ps1                        # 编译运行 C# 测试、build.ps1 生命周期测试与 EXE 冒烟测试
release-version.ps1             # 正式版版本号规则与各端版本同步
assets/                         # 程序图标
docs/                           # 开发文档
mac/                            # macOS 独立实现
.github/workflows/test.yml      # Windows 构建与回归验证
.github/workflows/release.yml   # Windows & macOS Release 发布
```

## 源码分层约定

- 依赖方向为 `UI → Services → Infrastructure → Core`。上层可以直接使用更低层，反向引用不允许。`Program.cs` 负责启动，`AppVersion.cs` 各层可用。各目录沿用 `CpaManager` 命名空间，不引入新的运行时程序集。
- `build.ps1` 和 `test.ps1` 递归收集 `src/` 下的 `.cs` 文件。测试先用 `csc.exe` 依次累加编译 `Core`、`Infrastructure`、`Services` 和 `UI/ViewModels`，检查各层不依赖更高层，确保 ViewModel 无需主窗口、页面和自定义控件即可编译。第五项检查排除 `MainWindow.cs` 后编译其余 UI，防止页面、对话框和导航组件重新依赖具体主窗口。完整测试用测试入口替代 `src/Program.cs`。生成代码和临时文件放在 `.build/`，不要放入 `src/`。
- 独立职责按类型拆分，小型配套类型可与主要类型同文件。`PortablePage` 和 `InstallerPage` 使用 `partial`：主文件保留字段、构造及界面初始化，`.Profiles.cs` 处理条目编辑与保存，`.Tasks.cs` 处理任务和事件，`PortablePage.Backups.cs` 负责备份列表和清理。
- 配置文件读写在 `Infrastructure/Storage/SettingsStore.cs`，版本目录落盘在 `Infrastructure/Storage/ReleaseCache.cs`。跨两者的迁移和恢复由 `Services/Configuration/SoftwareProfileStore.cs` 协调，查询会话由 `Services/ReleaseState.cs` 管理。

## 数据模型与兼容边界

- `SoftwareProfile` 是原始配置字典的强类型视图，提供软件标识、安装目录、版本选择和历史记录等字段。界面操作使用当前记录，后台安装使用 `Snapshot()` 深拷贝。原始配置仍由 `SoftwareProfileStore` 投影保存，不直接序列化模型实例。已有软件记录中未识别的字段随配置保留，旧版跨类型迁移仍只导入已知字段。
- `ManagerReleaseInfo` 用 `Tag`、`PackageUrl` 和 `ChecksumsUrl` 表示管理器发布信息。只有读写设置时才转换为原有的 `manager_release` 三元素数组。缺项或字段类型错误时忽略该条缓存。
- `ReleaseCatalog` 提供版本查找和标签列表，`ReleaseSelection` 记录版本和附件选择，`InstallerRefresh` 将目录与选择一起交给界面。检查结果不再借用软件配置中的 `release_catalog` 字段传递。GitHub 原始响应、缓存记录和部分后端接口仍使用字典，磁盘格式不变。
- `SoftwareJobKind` 描述队列类型，`InstallerAction` 描述安装操作，`SoftwareTaskEvent` 用工厂方法构造带类型的事件。进度、版本结果和已完成的下载使用各自的字段传递。项目操作使用 `ProjectAction` 枚举和只读 `ProjectOperation` 快照，软件页面独有的扫描和备份事件使用局部枚举。

## 后台任务与 UI 调度

- `WorkScheduler.Operations` 最多并行执行 8 个顶层操作，包含项目操作、软件任务、管理器更新、软件库搜索和缓存写入。`WorkScheduler.Scans` 独立限制为 2 个并发扫描，用于项目状态、备份和已安装软件。重复的备份刷新只在扫描结束后补做最新一次。两者使用系统线程池，不为每次页面操作新建线程。
- `SoftwareTasks` 仍在 UI 线程维护行状态和等待队列。两个软件页面合计最多并发检查 4 项、同时下载 1 项。文件分段数由下载设置控制，分段显式使用默认调度器，避免父任务占满调度名额后等待子任务。进程输出管道仍使用专用读取线程。
- `TaskEventQueue<TEvent>` 按入队顺序交付事件，首次入队经 `ManagerLifecycle.PostTaskEvents` 投递到 WPF `Dispatcher` 的后台优先级，同一队列不重复投递。每批最多 32 条，每处理一条后检查 8 毫秒预算，剩余事件在下一批继续。页面释放后丢弃迟到事件。单次返回值可用 `await` 回到 UI 线程；定时器只用于定期刷新、自动检查、防抖等需要计时的场景。
- `DownloadControl` 在暂停时等待信号，继续或取消时唤醒。版本检查与搜索通过 `NetworkRoute.WithControl` 绑定本次操作，派生路由继承控制器。取消可中断连接、响应正文读取和重试等待；`BeginCommit` 后拒绝暂停与取消。关闭窗口时请求停止可中断操作，等待业务任务收尾及正在进行的缓存写入，再由完成通知触发关闭。

## 异常处理与运行日志

- `OperationFailure.FromException` 根据异常类型和内部原因区分取消、校验、权限、超时、网络、文件、系统、操作和未知异常。聚合异常优先报告实际失败，只有全部取消时才按取消处理。业务层继续负责回滚与清理，不在各层重复提示。
- `WorkScheduler` 的回调任务在后台将异常转换为 `OperationFailure`，各页面在核对任务、行和会话后由 UI 线程记录。使用 `await` 或同步调用时，在界面处理边界将异常直接交给 `OperationLog.Report`。操作取消不弹错，排队取消和运行中取消仍会触发 `Done`。
- `OperationLog.ForSource` 为页面和对话框绑定来源。`Info`、`Warn` 记录普通消息；`Report` 写一条带分类的记录并返回状态文案，调用者可以选择同时显示通知。静默保存和批量操作不逐条弹窗。状态保留外层说明，日志补充未包含的底层原因。多行消息的各行共用时间戳、级别和来源。
- 管理器运行日志沿用当前窗口的有界日志面板，不新增日志文件，也不改变子进程的 `manager-service.log`。程序入口无法继续运行时向标准错误输出记录并返回非零退出码；正常交互模式下另显示错误对话框，冒烟测试模式不弹窗。

## 窗口交互、页面导航与生命周期

- `MainWindow` 负责布局、窗口位置和大小、组装页面与依赖。四个页面通过 `IWindowInteractions` 请求确认、输入、选目录、复制、打开文件或链接等操作。`WindowInteractions` 统一管理设置、软件库和安装关联窗口，重复请求激活现有模态窗口，嵌套提示和目录选择挂到当前对话框。
- `PageNavigator` 在启动前注册页面和任务模型。项目页的页签键与任务键相同，免安装和安装向导的页签键分别为 `portable`、`package`，任务键分别为 `custom`、`installers`。可见页签改变时优先保留当前选择，否则激活首个可见页。只剩一页时使用 `SingleTab` 样式。
- 导航通过 `IManagerPage.SetActive` 控制轮询。启动时保留项目初始扫描和已安装软件预扫描。项目状态每 3 秒刷新，安装向导每 30 秒刷新，仅活动页轮询。切换、隐藏页签或最小化窗口不取消已提交的任务。日志面板优先控制活动页可操作的任务，其次按注册顺序查找其他页面，包括已隐藏的页面。
- `ManagerLifecycle` 通过 `IPageRuntime` 提供关闭状态、操作限制和 UI 事件投递，同时协调自动检查、版本缓存写入与自更新重启。普通关闭时暂停轮询，仅发出一次停止请求，等待任务和缓存写入收尾后再保存。保存失败时取消关闭，恢复页面和更新调度。关闭完成后解除事件订阅、释放页面资源并忽略迟到回调。

## 项目页面与管理器更新

- CLI 和 Plus 各有一个 `ProjectViewModel`。页面绑定服务、版本、Key 和按钮命令；选择目录、复制、确认、打开链接仍由视图处理。`ProjectOperations` 在后台采集状态、控制服务、清理备份和检查或安装版本。切换目录后丢弃旧快照，正在扫描时只补扫最后一次选择。版本回调还须匹配当前发布会话。
- 四个页面共享 `TaskProgressViewModel` 和 `TaskProgressPanel`，统一进度、暂停、继续和取消。项目页在进入提交阶段或进度达到 72% 时禁用暂停，重复下载日志按 2 秒间隔输出；两个软件页面保留各自的传输开始条件和 75% 阈值。
- 主窗口和设置窗口绑定同一个 `ManagerUpdateViewModel`。自动检查沿用 5 小时间隔。手动检查和安装前先保存设置，安装还需确认。`IManagerUpdater` 封装查询、准备和启动替换程序；`IManagerUpdateHost` 负责确认、调度和关闭。重启前再次确认没有页面任务或缓存写入，并复用正常退出时的设置和页面保存检查。测试使用替代后端，不启动真实替换程序。

## 软件页面的轻量级 MVVM

- `MainWindow` 为两个软件页面组装同一个 `SoftwareTaskSession`，分别注入 `PortableTasksViewModel`、`InstallerTasksViewModel`，由 `PageNavigator` 订阅任务控制和下载计量事件，版本目录变动交给 `ManagerLifecycle.SaveCatalogs`。页面保留表格编辑、输入校验和业务操作入口，通过 `ManagerSettings` 保存配置并订阅行高与偏好变化。
- `SoftwareTasksViewModel` 不持有窗口或控件。`TaskProgressPanel` 通过 `INotifyPropertyChanged` 单向绑定状态、进度和可见性，暂停、继续和取消使用 `ICommand`。日志面板通过 `IManagerPage` 读取同一份状态，不再从按钮可见性反推任务能否暂停。安装向导收到 `Transfer` 后才支持暂停；进入提交阶段或进度达到 75% 时禁用暂停。进度照常刷新，仅重复下载日志按 1.5 秒间隔输出。
- `PortableTasksViewModel` 汇总批量检查结果，并单独管理备份清理的取消与提交保护。`InstallerTasksViewModel` 管理已安装软件索引、批量跳过策略和下载历史合并。安装包即使在提交时收到取消请求，仍保存历史，但不请求启动安装器。
- `SoftwareTaskSession` 在每次操作时捕获版本会话、网络路由和下载并发数，并按当前偏好读写版本目录。`SoftwareTaskBatch` 负责提交检查、免安装更新和安装包任务；`SoftwareTasks` 仍是唯一的共享队列，按页面和行 ID 去重，限制并发并处理取消。
- `TaskCenterViewModel` 在 UI 线程按 `DownloadControl` 实例汇总项目和软件页的检查、下载与安装任务，不另建调度队列。单项取消核对任务实例，排队取消仍交付 `Cancelled` 和 `Done`。历史仅保留最近 200 条结束记录。重试使用当前网络设置重新提交，核对版本会话、软件源、选择和目录，不重放安装操作。
- 工作线程只使用提交时的参数和快照。回调在界面线程上用 `SoftwareProfiles` 核对行 ID 和原仓库地址，旧会话的版本结果转为 `StaleRelease`，但仍处理 `Done`。`InstallerDownloadResult` 只携带历史、文件路径和启动意图，不回写旧版本或附件选择。
- `SoftwareProfiles.FindByRepository` 对新增和编辑的软件源做规范化查重。`ProfileAutoSave` 合并 600 毫秒内的保存请求，页面或管理器忙时延后；显式保存和页面销毁时停止计时。页面各自保留输入校验、失败提示和安装确认。

## 版本查询与设置切换

- `ReleaseState` 管理当前版本查询会话和管理器更新信息。免安装与安装向导页面共用 `ReleaseSession` 的 10 分钟内存缓存，单项强制检查跳过缓存。磁盘缓存用于恢复界面和选择，不代替联网刷新。
- 提交任务时捕获 `Releases.Current`，处理版本结果前比较会话实例。切换预发布偏好后，即使用户又切回原设置，旧任务也不能覆盖当前版本或污染新会话缓存。文件操作仍正常收尾，下载和清理结果只合并历史记录。
- 保存偏好时先移除旧版本和检查记录，保留本地版本、附件偏好、安装关联和下载历史。写入失败恢复原会话和配置；成功后再刷新页面并清理磁盘缓存。管理器自更新按当前控制器实例过滤迟到回调。偏好切换只取消版本检查，不打断正在准备的安装。

## Windows 配置与磁盘缓存

- `SoftwareProfileStore` 把软件列表投影成轻量配置。保留 `selected_version`、`selected_asset`、附件偏好、安装关联和历史；完整 `release`、`release_catalog` 不参与常规设置序列化。`ManagerSettings` 统一加载、迁移和保存配置，内容与已保存快照一致时跳过序列化和写入。可见页签或偏好写入失败时恢复旧值，仅在成功后通知订阅者。冒烟测试使用只读模式。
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
