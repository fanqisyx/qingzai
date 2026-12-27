# 轻载 · Qingzai

一个中文 Windows 桌面下载器。先解析 YouTube 链接，再选择视频清晰度、封装格式或仅音频，确认后进入下载队列。使用 [yt-dlp](https://github.com/yt-dlp/yt-dlp) 官方 Windows x64 引擎。

**当前为 0.2 开发版。** 桌面程序采用 C#、WPF 和 .NET Framework 4.8。仓库提供源码、构建脚本和测试，第三方二进制在本机构建时获取。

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
3. 点击「解析链接」或按 Ctrl + Enter。解析只读取元数据。单条解析成功会弹出格式窗口，多条按顺序解析，进入「待选择」。错误行保留在输入框里。
4. 在「视频 + 音频」或「仅音频」中选择一行，点击「开始下载」。也可以点「稍后选择」。列表支持暂停、继续、定位和重试，更多菜单可以查看详情、换格式和重新解析。重启后保留待选项，未完成的传输恢复为暂停。断点续传取决于源站和下载格式。
5. 右上角「检查更新」只检查 yt-dlp 正式版。手动确认后下载、核对摘要、验证版本并切换。已运行任务继续使用原版本。点版本号可离线切回上次使用的版本。

格式来自当前视频实际返回的可用流。高清画面与音轨分离时，会优先配对兼容的音轨并交给 FFmpeg 合并。列表中带「+」的 ID 代表两条流。仅音频保留原音轨，不自动转成 MP3。不同格式 ID 分别命名，不覆盖其他版本。格式失效时通过「… → 重新解析」刷新。

程序默认在自身目录内创建 Downloads 和 data。后者保存本机路径、任务和版本信息。清除完成记录会保留视频文件。便携包不含个人设置和下载内容。

### 遇到 HTTP 429 或身份验证

1. 「解析失败」表示尚未取得可用格式。429 表示请求受到限制，先暂停请求，稍后再试。程序会暂停调度新任务。能看到公开视频标题不代表已经取得媒体地址。
2. 点击该任务的「处理验证 → 在浏览器中打开此视频」，在相同网络下确认可以播放并按 YouTube 提示操作。浏览器登录状态不会自动同步。
3. 如果需要使用自己的登录状态，可在本机选择你已准备好的 Netscape 格式 YouTube cookies.txt，点击「重新解析」。程序只接受有效的 youtube.com 域条目，默认匿名，不读取浏览器配置。每次调用引擎都创建独立临时副本，调用结束后删除。程序意外退出后，下一次启动会清理残留副本。原文件不改写，路径不保存到队列。点击「恢复匿名」或退出程序即可停止对之后任务使用该文件。
4. 登录信息相当于账号凭据。不要把文件上传到聊天或公开仓库。使用账号存在被限制的风险，验证后仍可能因站点限制而无法下载。参见 [yt-dlp 的 429 说明](https://github.com/yt-dlp/yt-dlp/wiki/FAQ#http-error-429-too-many-requests-or-402-payment-required) 和 [YouTube 访问说明](https://github.com/yt-dlp/yt-dlp/wiki/Extractors#exporting-youtube-cookies)。

## 测试

先完成一次构建，再从项目根目录运行测试。

~~~powershell
.\tests\run.ps1
.\tests\run.ps1 -Online
~~~

第一条命令在隔离目录内生成测试画面和静音音轨，使用实际的 yt-dlp、FFmpeg 和 FFprobe 检查下载、合并、重名处理及进度事件。还会加载真实 WPF 窗口，验证批量输入、去重、调度与队列恢复。第二条额外联网验证从旧版升级、本地回退、摘要异常和重新启用。

**验证边界**　已用本地样本测试解析、指定格式、双流合并和独立音轨。在线联调时 YouTube 要求身份验证，尚未验证当前网络下的完整下载或真实账号会话。当前版本不支持整个播放列表和直播录制。

## 依赖与版本

构建时使用 [yt-dlp](https://github.com/yt-dlp/yt-dlp/releases/latest)、[Deno](https://github.com/denoland/deno/releases/latest) 和 [FFmpeg-Builds 的 Windows LGPL 共享构建](https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/latest)。具体资产地址和校验值随包写入 licenses/sources.json。各第三方组件适用各自的许可条款。

## 界面设计

下图为早期 A 版交互设计，桌面版沿用下载列表布局，主按钮现为「解析链接」。HTML 原型只用于回顾最初的方案。

![下载列表设计预览](界面预览.png)

## 设计与范围

- [需求与验收清单](需求与验收.md)
- [交互原型](prototype.html) 下载后用浏览器打开，支持三种布局，只使用模拟数据。

本项目独立开发，与 YouTube 和 yt-dlp 官方无隶属关系。请仅下载你有权保存的内容。
