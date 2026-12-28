# <img src="assets/Pi.svg" width="32" height="32" alt="PiLite">

基于 Pi 的独立 Windows 编程助手。打开一个项目，在同一个窗口里对话、切换 Git 工作树、阅读和编辑文件。

[下载 Windows x64 安装包](https://github.com/song-cc-rock/PiLite/releases/latest) · [反馈问题](https://github.com/song-cc-rock/PiLite/issues)

![PiLite 分析工作区改动，展开工具调用并预览 README](assets/window.png)

## 开始使用

1. 在 Windows 10 或 11 x64 上运行安装程序。默认安装在当前用户目录，已包含 .NET、Node.js 和 Pi。安装包暂未签名，发布页附 SHA-256 校验值。升级前请右键单击托盘图标，选择「退出 PiLite」，安装程序会沿用已登记的安装目录，保留个人配置和会话。
2. 在「选择目录」中进入文件夹或粘贴路径后按 Enter。可返回上级、新建目录。首次打开时，请核对项目名和完整路径，只信任你了解的项目。在左下角「设置 → 模型」选择 Pi 已配置的模型，或点「添加 Provider」填写接口协议、服务地址、模型 ID 和密钥。远程地址须使用 HTTPS，本机可用 HTTP。
3. 点击输入框下方的模型名即可搜索和切换模型，打开项目前也可以预选。按 Tab 在「已限定」和「全部」之间切换，点星号设置默认模型。从「全部」临时选择模型会保留原来的启用列表。
4. 按 Enter 发送，Shift + Enter 换行。任务执行中可以补充指令或停止。历史会话按项目归组，压缩使用当前选择的模型。

**对话操作**

- 输入 `/` 选择命令，输入 `@` 查找项目文件。用方向键选中，Tab 或 Enter 补全，Esc 收起。选中目录后可以继续查找子目录和文件。
- 回答生成时会逐步显示 Markdown 标题、加粗、表格和代码块。
- 点击回答上方的摘要查看中间步骤，再点单条工具调用查看命令和输出。回答下方可以复制原文。点击顶部用量或输入 `/session` 查看会话统计。费用是 Pi 的估算值，实际扣费以供应商为准。

**OpenAI 订阅**在「设置 → 模型 → OpenAI」中点击「登录」，在浏览器中使用有订阅的 ChatGPT 账号授权。若 Pi 已登录，PiLite 会沿用该登录。登录由内置 Pi 处理，模型和可用额度由账号决定。无需安装或启动 Codex。

**Pi** 通过官方 [pi-coding-agent](https://github.com/earendil-works/pi) 运行，使用 pi-agent-core 和 pi-ai。支持本机 Pi 配置以及多个自定义供应商。自定义接口可选 OpenAI Chat Completions、OpenAI Responses、Anthropic Messages 或 Google Generative AI。模型和权限由相应服务提供。

## 工作区与文件

- 安装 Git for Windows 后，单击文件区的分支名可切换工作树或基于当前提交创建新分支及工作树。分支名和目录保留原文，`detached HEAD` 旁显示短提交号。普通目录也能浏览。
- 单击文件打开右侧面板，支持源码、Markdown 预览和常见图片。工具栏显示路径、类型、行数、大小和修改状态。点击铅笔编辑，Ctrl + S 保存，点击 @ 引用文件。支持自动换行、另存副本和展开预览。隐藏面板会保留编辑草稿，双击分隔条恢复默认宽度。磁盘内容有变化时会拒绝覆盖。
- UTF-8 文本上限 2 MB。超过 128 KB 的 Markdown 只显示源码。图片预览上限 20 MB 和 3200 万像素。
- Ctrl + N 新建任务，Ctrl + K 搜索会话，Ctrl + B 切换侧栏，Ctrl + 逗号打开设置。

## 数据与权限

PiLite 使用 C#、WPF 和 .NET 10。界面设计参考 [Pi Web](https://github.com/agegr/pi-web)，独立实现。客户端通过标准输入输出与本机引擎通信，不启动网页服务。模型请求仍会发送到所选供应商。

本地索引、设置和技能开关保存在 `%LOCALAPPDATA%\PiLite`。自定义密钥使用 Windows 当前用户的 DPAPI 加密。新对话保存在该目录的 `sessions` 子目录。旧版索引中的 Codex 记录可从原始文件只读查看，不会在 Codex 中打开线程。请保留原始记录。卸载保留配置和会话。PiLite 不会自动重发中断的任务，引擎自身可能重试网络请求。中断后请先核对工作区。

只打开可信项目。输入框下方可切换当前对话的工具权限。权限选择不写入磁盘，重启后恢复「帮我批准」。这些选项控制 Pi 工具审批，不提供系统级沙箱。

- **请求批准** 每次调用工具前询问。
- **帮我批准** 允许直接读取项目内常见源码、文档和浏览普通目录。遇到隐藏路径、链接等情况，以及执行命令、检索或写入时，仍会请求批准。
- **完全访问** 确认开启后，已启用的工具可直接运行。命令有能力访问项目外文件和网络。

## 常规设置

- 可跟随 Windows 或从 13 套主题中选择。点击即时预览，保存后保留，按 Esc 还原。界面支持简体中文、繁體中文和 English。中文采用灰度抗锯齿，优先使用本机的 Noto Sans SC，未安装时使用微软雅黑。字体与排版控件仅供预览。
- 可选择发送快捷键、默认展开公开的思考摘要、选中文字后显示复制与引用操作。文件浏览器可放在会话下方或单独标签页。
- 点击窗口右上角的 × 会收进系统托盘，任务继续运行。左键单击托盘图标可恢复窗口，右键可以打开进行中的对话或选择「退出 PiLite」。
- 在后台完成任务或需要输入时，可发送 Windows 桌面通知并闪烁任务栏图标。提醒默认关闭，不含项目或对话内容。
- 代理地址留空使用系统代理，也可指定 HTTP 或 HTTPS 地址。关闭后保留引擎已有的网络环境。修改代理或工具后，下次连接生效。
- Pi 支持选择内置工具，可用 PowerShell 替代 Bash。任务中可发送引导或排队后续消息，两类消息分别选择逐条或全部送达。按需显示 Pi 提供的缓存未命中、缓存预热、压缩费用和推理丢弃提示。打开提示不会发起预热。
- 模型目录和启用开关、上下文窗口及 Pi 技能管理可用。子代理、插件和 MCP 仅展示设计，不会安装、启用或更改这些配置。

## 从源码构建

使用 Windows x64、.NET 10 SDK、Node.js 24 x64（含 npm 及同目录的 LICENSE）。生成安装包还需要将 NSIS 3 的 makensis.exe 加入 PATH。

```powershell
.\build.ps1
.\dist\PiLite\PiLite.exe

# 生成当前用户安装包
.\build.ps1 -Installer

# 检查外观、对话折叠和文件补全
dotnet run --file tests/appearance.cs
dotnet run --file tests/file-suggestions.cs

# 使用临时目录和本机模拟接口验证 Pi 的流式对话和工具审批
npm.cmd ci --prefix runtime --omit=dev --ignore-scripts
node tests/pi.mjs
```

程序目录须整体保留。打包时请使用干净的构建目录。Noto Sans Mono、Markdig、.NET 和 Pi 的第三方声明随包提供，Node.js 和 npm 依赖的许可文件保留在 runtime 中。
