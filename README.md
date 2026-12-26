# 轻载 · Qingzai

一个中文 Windows 桌面下载器。粘贴 YouTube 视频链接，选择目录，按队列下载。使用 [yt-dlp](https://github.com/yt-dlp/yt-dlp) 官方 Windows x64 引擎。

**当前为首个可运行开发版。** 桌面程序采用 C#、WPF 和 .NET Framework 4.8。仓库提供源码、构建脚本和测试，第三方二进制在本机构建时获取。

## 构建和启动

需要 Windows 10 或 11 x64、.NET Framework 4.8 及 Windows PowerShell 5.1 或 PowerShell 7。将仓库放在可写目录，在仓库根目录运行以下命令。

~~~powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Package
.\dist\Qingzai\Qingzai.exe
~~~

首次构建需要联网，脚本从 GitHub 取得 yt-dlp、Deno 和 FFmpeg 的发布文件，核对 SHA-256，调用系统自带 C# 编译器，生成以下文件。

| 路径 | 用途 |
| --- | --- |
| dist\Qingzai\Qingzai.exe | 桌面程序入口，需保留同目录的依赖文件 |
| dist\Qingzai-win-x64.zip | 便携包，完整解压到可写文件夹后使用 |
| .work\ | 下载缓存、编译临时文件及隔离的测试目录 |

已有完整依赖时，可用下列命令跳过联网检查。首次构建若遇到 GitHub 限流，需等限流解除后重试。

~~~powershell
.\build.ps1 -CodeOnly -Package
~~~

## 使用

1. 粘贴一条或多条视频链接，每行一条。支持 watch、youtu.be 短链和 Shorts。带列表参数时仅取当前视频。
2. 选择保存目录及同时下载的任务数。默认两项，可选一至三项。更改路径仅影响新加入的任务。
3. 点击「添加下载」或按 Ctrl + Enter。有效链接入队，错误行留在输入框。下载时仍可追加任务。
4. 通过列表暂停、继续、定位、重试，或从更多菜单查看详情。退出后未完成任务会恢复为暂停状态。能否从断点继续取决于源站和下载格式。
5. 右上角「检查更新」只检查 yt-dlp 正式版。手动确认后下载、核对摘要、验证版本并切换。已运行任务继续使用原版本。点版本号可离线切回上次使用的版本。

默认采用引擎的自动选流策略，音视频分开时交给 FFmpeg 合并。最终格式由源视频决定。程序默认在自身目录内创建 Downloads 和 data。后者保存本机路径、任务和版本信息。清除完成记录会保留视频文件。便携包不含个人设置和下载内容。

## 测试

先完成一次构建，再从项目根目录运行测试。

~~~powershell
.\tests\run.ps1
.\tests\run.ps1 -Online
~~~

第一条命令在隔离目录内生成测试画面和静音音轨，使用实际的 yt-dlp、FFmpeg 和 FFprobe 检查下载、合并、重名处理及进度事件。还会加载真实 WPF 窗口，验证批量输入、去重、调度与队列恢复。第二条额外联网验证从旧版升级、本地回退、摘要异常和重新启用。

**验证边界**　本地双流样本和引擎升级已跑通。在线联调时 YouTube 对测试请求要求登录验证，尚未验证该网络下完整的 YouTube 下载。当前版本不读取浏览器登录信息，不支持需要登录的视频、整个播放列表和直播录制。

## 依赖与版本

构建时使用 [yt-dlp](https://github.com/yt-dlp/yt-dlp/releases/latest)、[Deno](https://github.com/denoland/deno/releases/latest) 和 [FFmpeg-Builds 的 Windows LGPL 共享构建](https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/latest)。具体资产地址和校验值随包写入 licenses/sources.json。各第三方组件适用各自的许可条款。

## 界面设计

下图为 A 版交互设计，桌面版沿用下载列表布局，初始队列为空。

![下载列表设计预览](界面预览.png)

## 设计与范围

- [需求与验收清单](需求与验收.md)
- [交互原型](prototype.html) 下载后用浏览器打开，支持三种布局，只使用模拟数据。

本项目独立开发，与 YouTube 和 yt-dlp 官方无隶属关系。请仅下载你有权保存的内容。
