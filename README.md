# CPA 统一管理器

Windows 软件安装与更新工具。内置管理 [CLIProxyAPI](https://github.com/router-for-me/CLIProxyAPI) 和 [CPA-Manager-Plus](https://github.com/seakee/CPA-Manager-Plus)，也可以添加其他带 GitHub Release 的公开软件。

macOS 实现在 [`mac/`](mac/README.md)，与 Windows 程序分开。

## 主要功能

- 安装、更新、启动和停止 CLIProxyAPI 与 CPA-Manager-Plus。
- 管理免安装软件：支持 ZIP 和单文件 EXE，自动推荐适合当前系统架构的附件。
- 管理安装向导软件：下载并打开 EXE/MSI 安装包，已下载且版本未变化时直接复用。
- 多线程、断点续传和暂停下载，并在可用时校验 SHA256。
- 查看本地版本与最新版本，单独检查或批量下载待更新软件。
- 自动保存软件配置、窗口位置和大小。
- 自动检查并更新管理器自身。

## 界面截图

Windows 截图更新于 **2026-12-02**，展示 **v1.5.22** 的最新界面。截图使用独立演示配置：个人安装路径替换为示例目录，管理员 Key、代理地址及凭据留空，仅展示公开软件信息。macOS 截图沿用现有版本。

点击图片可查看原图。“关联已安装软件”展示搜索后的空列表，避免公开本机已安装软件清单。

<table>
  <tr><th>页面</th><th>Windows</th><th>macOS</th></tr>
  <tr>
    <td>CLIProxyAPI</td>
    <td><a href="img/01-CLIProxyAPI.png"><img src="img/01-CLIProxyAPI.png" width="420" alt="Windows CLIProxyAPI"></a></td>
    <td><a href="img/mac/01-CLIProxyAPI.png"><img src="img/mac/01-CLIProxyAPI.png" width="420" alt="macOS CLIProxyAPI"></a></td>
  </tr>
  <tr>
    <td>CPA-Manager-Plus</td>
    <td><a href="img/02-CPA-Manager-Plus.png"><img src="img/02-CPA-Manager-Plus.png" width="420" alt="Windows CPA-Manager-Plus"></a></td>
    <td><a href="img/mac/02-CPA-Manager-Plus.png"><img src="img/mac/02-CPA-Manager-Plus.png" width="420" alt="macOS CPA-Manager-Plus"></a></td>
  </tr>
  <tr>
    <td>免安装软件</td>
    <td><a href="img/03-免安装软件.png"><img src="img/03-免安装软件.png" width="420" alt="Windows 免安装软件"></a></td>
    <td><a href="img/mac/03-免安装软件.png"><img src="img/mac/03-免安装软件.png" width="420" alt="macOS 免安装软件"></a></td>
  </tr>
  <tr>
    <td>安装向导软件</td>
    <td><a href="img/04-安装向导软件.png"><img src="img/04-安装向导软件.png" width="420" alt="Windows 安装向导软件"></a></td>
    <td><a href="img/mac/04-安装向导软件.png"><img src="img/mac/04-安装向导软件.png" width="420" alt="macOS 安装向导软件"></a></td>
  </tr>
  <tr>
    <td>设置</td>
    <td><a href="img/05-设置.png"><img src="img/05-设置.png" width="420" alt="Windows 设置"></a></td>
    <td><a href="img/mac/05-设置.png"><img src="img/mac/05-设置.png" width="420" alt="macOS 设置"></a></td>
  </tr>
  <tr>
    <td>软件库</td>
    <td><a href="img/06-软件库.png"><img src="img/06-软件库.png" width="420" alt="Windows 软件库"></a></td>
    <td>—</td>
  </tr>
  <tr>
    <td>关联已安装软件</td>
    <td><a href="img/07-关联已安装软件.png"><img src="img/07-关联已安装软件.png" width="420" alt="Windows 关联已安装软件"></a></td>
    <td>—</td>
  </tr>
</table>

## 使用方法

1. 从 [Releases](https://github.com/Xunzi229/CPA-Win-Manager/releases/latest) 下载与 Windows 架构对应的压缩包。
2. 解压并运行 `CPA-Unified-Manager.exe`。
3. 在对应页面选择安装目录，填写 GitHub 仓库或 Releases 地址，然后获取附件并安装。

免安装软件支持 ZIP 和单文件 EXE。ZIP 会解压到所选目录，单文件 EXE 会直接保存到该目录。安装只替换安装包中存在的同名文件，不删除其他文件；如需保护包内的配置或数据，可在“额外保留文件 / 目录”中填写相对路径。

多个免安装软件可以共用安装目录，各软件的版本和新安装备份按 GitHub 仓库分别记录。每行“清空安装备份”只清理该软件的备份。没有该软件的备份但目录里留有旧版共用备份时，行按钮会显示“清理旧版共用备份”和数量，也可以通过右键菜单进入旧版备份清理。顶部“清理所有备份”按安装目录汇总所有备份。更新只关闭本次替换文件对应的程序，并检查与其他软件已登记文件的冲突，冲突时停止安装。旧版 ZIP 安装记录没有文件清单，更新后才会登记包内文件；共用目录时仍应确认安装包没有覆盖其他软件的同名文件。

免安装软件页面可点击“全部检查”刷新所有软件的最新版本，也可点击每行“检查”单独刷新。检查成功后自动选择远程最新版本及对应附件，失败时保留原选择。选中软件行或切换版本、附件只使用已获取的数据，不会自动联网检查。

在 Windows 和 macOS 的软件列表里，右键某一行选择“获取预发布版（仅本次）”，即可为该软件查询并安装预发布版。下次普通检查仍按全局设置获取版本。

检查更新时，管理器会根据 GitHub 返回的发布页地址更新已迁移的仓库。Windows 免安装软件即使已手动改为新地址，也会在确认旧仓库指向新仓库后迁移本地版本和文件清单。其他仓库的同名文件仍受冲突保护。

免安装软件和安装向导软件按行异步检查，两页共用下载队列，按加入顺序逐个下载。切换行或页面不会取消任务。“取消本页全部”会移除该页等待中的任务并停止可中断的任务，文件写入阶段会等待完成。

Windows 版点击运行日志旁的“任务中心”，可查看四个页面的检查、下载和安装进度，单独取消排队或运行中的任务，暂停或继续下载。按 `Esc` 返回原页面。支持单项或批量重试失败的检查和纯下载，不会自动重复安装或启动安装向导。任务中心保留本次运行最近 200 条结束记录，清空记录不会删除文件或中断任务。

安装向导软件统一使用“设置”中的下载目录，默认是 Windows 系统下载目录。新安装包直接保存在下载目录根目录，不再创建按软件分组的子目录；旧目录中的下载包仍可复用和清理。每行提供检查、安装和卸载：安装时优先复用所选版本已下载且校验通过的安装包，没有可用安装包则先下载再打开安装向导；卸载会打开已关联软件的系统卸载程序。

CLIProxyAPI 和 CPA-Manager-Plus 的解压目录已有路径时默认只读，双击后可修改，按回车或移开焦点后恢复只读；空路径可直接输入，修改会自动保存。

点击安装向导页面的“软件库”，可按分类或搜索名称、说明、地址查找软件，点击“添加”直接加入列表并自动保存，已添加的软件不会重复加入。部分项目没有 Windows 安装包，需要查看其发布页面。

免安装软件页面也提供“软件库”，选择项目并指定安装目录后直接加入免安装软件列表，随后点击检查选择 ZIP 或单文件 EXE 便携包。

勾选软件库中的“搜索 GitHub”可在线搜索项目，支持回车或点击“搜索”，结果可直接添加。在线搜索沿用当前代理设置，每次显示前 30 个结果；取消勾选后恢复内置软件库搜索。

在“设置 → 网络设置”中，“GitHub 下载源”默认使用 GitHub 官方源，也可选择 gh-proxy.com、ghfast.top 或自定义 HTTP/HTTPS 反代前缀。反代用于 GitHub 发布附件、校验文件及源码归档下载，留空恢复官方源。第三方镜像默认直连，可独立勾选“镜像下载也使用上方代理”。官方源、版本查询和搜索沿用全局 HTTP/HTTPS 代理设置。镜像返回 403、429 等拒绝响应时，会记录原因并回退官方源，重新进行下载与校验。两端网络日志均隐藏代理账号、密码和链接查询参数，保留请求来源、主机、分段范围、响应状态、耗时和缓存命中信息。

安装向导软件会读取 Windows 已安装软件的本地版本，名称唯一匹配时自动关联；也可右键“关联已安装软件”手动选择。本地版本低于最新版本时显示红点。安装目录可通过右键打开或复制。“刷新本地版本”重新读取系统记录，安装或卸载向导完成后会定期刷新；缺失的版本信息显示为未知。

软件列表支持双击修改名称、GitHub 地址或安装目录，也可以通过右键菜单检查更新、安装、打开目录、清理文件或移除记录。软件源地址必须唯一，多个免安装软件可以使用同一个安装根目录。

软件列表先显示置顶项，置顶与未置顶两组内均先显示已安装软件，再显示未安装软件。同一组且安装状态相同的软件默认保持原顺序，点击列头可切换升序和降序。右键软件行可置顶或取消置顶；置顶状态自动保存，重启后保留。

## 配置与缓存

Windows 和 macOS 的设置均按用途分为四页。“网络设置”管理代理和 GitHub 下载源，“下载设置”调整安装器下载目录和并发分块数，“功能页面”选择主窗口显示的页面，“版本更新”管理预发布版偏好和管理器更新。Windows 设置为一整页，滚动时自动切换到对应标签，点击标签可滑动到对应位置。切换标签会保留输入，修改自动保存。

Windows 和 macOS 首次打开时只显示“免安装软件”和“安装向导软件”，默认按此顺序排列。可在“设置 → 功能页面”中勾选 CLIProxyAPI 和 CPA-Manager-Plus，用上移、下移按钮调整主窗口的标签顺序。隐藏页面会保留位置，已有配置会保留原来的勾选。

- `manager-settings.json`：软件设置，明文 JSON，重装系统或换机器后可直接沿用。旧版加密的 `manager-settings.dat` 会自动迁移；无法解密时备份为 `manager-settings.dat.bak-时间戳` 并使用默认配置启动。
- `.release-cache/`：免安装软件的 GitHub 版本和附件缓存。安装向导软件使用其中的 `installers/` 子目录。
- `.download-cache/`：未完成下载的断点数据。
- `.install-backup-*`、`.update-backups/`：安装或更新备份，可在软件行中清理。

Windows 版首次读取包含完整版本目录的旧配置时，会自动把目录迁移到缓存，写入成功后再精简配置。版本和附件选择、安装关联及下载历史仍保存在配置中。换机器时只复制配置即可保留这些信息；如需离线查看版本列表，请一并复制 `.release-cache/`。缓存缺失或损坏时，可重新检查版本来恢复列表。

管理器会记住窗口位置、大小和最大化状态。如果显示器布局发生变化，窗口会自动调整到可见区域。

目前支持公开 GitHub 仓库中的 ZIP、EXE 和 MSI，不支持私有仓库、RAR/7z/tar、源码包安装和无人值守安装。

## 从源码编译与运行

Windows 版本采用 **C# (.NET Framework 4.8 + WPF)** 实现，零第三方依赖，无需安装 Visual Studio 或 .NET SDK，直接调用 Windows 系统自带的 `csc.exe` 即可把 `src/` 编译为单个独立的 `CPA-Unified-Manager.exe`。

编译生成根目录的 `CPA-Unified-Manager.exe`（也可直接双击 `build.bat`）：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

运行全量自动化回归与冒烟测试：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\test.ps1
```

发布新版本：在 GitHub 的 Actions → Release → Run workflow 中选择 `main`，标签留空运行。工作流会自动计算版本号、更新源码中的版本、创建标签，再构建并发布 Windows 和 macOS Release。

版本号统一为三位 `X.Y.Z`，末位最大为 9，超过后第二位加 1、末位归零，例如 `1.5.9` 的下一版是 `1.6.0`。也可手动推送符合规则的 `vX.Y.Z` 标签发布。构建失败时使用 “Re-run failed jobs” 重试，避免跳过版本号。
