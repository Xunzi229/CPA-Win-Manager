# OpenShelf

开源软件管理器，用于在 Windows 上安装和更新软件。内置管理 [CLIProxyAPI](https://github.com/router-for-me/CLIProxyAPI) 和 [CPA-Manager-Plus](https://github.com/seakee/CPA-Manager-Plus)，也可以添加其他带 GitHub Release 的公开软件。

macOS 版见 [`mac/`](mac/README.md)。

## 主要功能

- 安装、更新、启动和停止 CLIProxyAPI 与 CPA-Manager-Plus。
- 管理免安装软件（ZIP、单文件 EXE）和安装向导软件（EXE、MSI），自动推荐适合当前架构的附件。
- 多线程下载，支持断点续传、暂停和 SHA256 校验。
- 批量检查更新，在任务中心统一查看和控制任务。
- 内置软件库，也可在线搜索 GitHub 项目。
- 支持 HTTP/HTTPS 代理和 GitHub 下载镜像。
- 自动检查并更新管理器自身。

仅支持公开 GitHub 仓库，不支持 RAR/7z/tar、源码包和无人值守安装。

## 使用方法

1. 从 [Releases](https://github.com/Xunzi229/OpenShelf/releases/latest) 下载与 Windows 架构对应的压缩包，需要 .NET Framework 4.8。
2. 解压并运行 `OpenShelf.exe`。
3. 从“软件库”添加软件，或填写 GitHub 仓库地址，然后检查版本并安装。

本软件原名 CPA 统一管理器。v1.5.25 及以后的旧版可直接在设置中更新，更新后程序文件名不变；更早的版本需手动升级，将 `OpenShelf.exe` 放到旧程序所在目录即可沿用原有设置。

首次打开只显示“免安装软件”和“安装向导软件”，CLIProxyAPI 和 CPA-Manager-Plus 可在“设置 → 功能页面”中启用。

使用提示：

- **免安装软件**：更新只替换安装包内的同名文件，不删除其他文件。需要保护的配置或数据，请填入“额外保留文件 / 目录”。多个软件共用目录时，请确认安装包之间没有同名文件。
- **安装向导软件**：安装包保存在设置的下载目录中，并自动关联 Windows 已安装软件；未关联时可右键手动选择。
- **右键菜单**：可获取单次预发布版、置顶、打开目录、清理备份或移除记录。
- **下载镜像**：默认直连，失败时自动回退 GitHub 官方源。

## 配置与缓存

以下内容保存在管理器或软件的安装目录中，换机器时复制 `manager-settings.json` 即可保留设置。

| 文件 | 用途 |
| --- | --- |
| `manager-settings.json` | 软件与管理器设置，明文保存，请勿公开分享 |
| `.release-cache/` | 版本和附件缓存，可重新检查恢复 |
| `.download-cache/` | 未完成下载的断点数据 |
| `.install-backup-*`、`.update-backups/` | 安装或更新备份，可在软件行中清理 |

## 界面截图

<details>
<summary>展开查看 Windows 与 macOS 截图（部分界面可能与最新版不同）</summary>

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

</details>

## 从源码编译

使用 C#（.NET Framework 4.8 + WPF），无第三方依赖，无需安装 Visual Studio 或 .NET SDK。

```powershell
# 编译，生成根目录的 OpenShelf.exe
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1

# 运行测试
powershell -NoProfile -ExecutionPolicy Bypass -File .\test.ps1
```

项目结构见 [`docs/architecture.md`](docs/architecture.md)