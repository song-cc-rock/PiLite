# PiLite

[English](README.md)

极简的 Windows AI 编程客户端，基于 [pi-agent-core](https://github.com/earendil-works/pi/tree/main/packages/agent) 和 [pi-ai](https://github.com/earendil-works/pi/tree/main/packages/ai) 构建。

在同一个窗口里讨论代码、查看工具调用、编辑文件和切换 Git 工作树。

[下载 Windows x64 安装包](https://github.com/song-cc-rock/PiLite/releases/latest) · [反馈问题](https://github.com/song-cc-rock/PiLite/issues) · [MIT 许可证](LICENSE)

[![PiLite 官网](assets/website.svg)](https://song-cc-rock.github.io/PiLite/?lang=zh)

![PiLite 三栏界面，左侧是会话和文件，中间是工作区改动分析，右侧是 Markdown 预览](assets/window.png)

## 快速开始

1. 在 Windows 10 或 11（x64）上安装 PiLite。安装包已包含 .NET、Node.js 和 Pi。
2. 全新安装时，打开「设置 → 模型 → 添加 Provider」。选择 ChatGPT（Codex）等订阅并在浏览器授权，或填写 API Key、配置自定义端点，然后保存。
3. 直接发送消息，或打开可信项目，试着问「这个分支改了什么？」输入 `@` 引用文件，输入 `/` 查看命令。

**新对话默认使用「完全访问」**，命令和文件写入直接执行，可访问项目外文件和网络。处理不受信任的内容时，请先在输入框下方切换到「请求批准」或「帮我批准」。后者自动允许项目内常规读取和常用 Git 查询。每个对话单独保存审批模式，重启后继续使用上次的选择。旧版未记录审批模式的对话默认使用「帮我批准」。

全新安装优先使用固定磁盘 `D:\PiLite`。没有可用的固定 D 盘时，安装位置回退到当前用户的程序目录，数据目录默认使用「文档\PiLite」。可在「设置 → 常规 → 对话工作目录」更改数据目录。`sessions` 保存 Pi 会话（含内嵌图片），`workspaces` 保存不选项目时新建的独立工作区，已有项目和工作区不会被移动。模型请求会发送给你选择的服务商。

首次升级或更改目录并重启时，PiLite 复制并逐字节校验已登记的 Pi 会话，再切换索引。原文件作为备份保留，不随新目录自动清理。确认历史和图片可打开后，可自行清理旧副本。旧版会话位置为 `%LOCALAPPDATA%\PiLite\sessions`。配置与会话索引仍保存在 `%LOCALAPPDATA%\PiLite\state.json`，请勿删除。

在输入框按 Ctrl+V 粘贴截图或文件，也可以点回形针多选。点击输入框或对话中的图片可预览，再次点击可切换缩放，按 Esc 关闭。图片随消息发给支持视觉的模型，每条消息合计最多 20 MB。截图暂存于工作目录下按对话隔离的 temp 子目录，移除、发送成功或放弃草稿退出时清理。小型 UTF-8 文本随消息发送，其他文件标为「本地路径引用」，由工具按权限读取。

在「设置 → 模型」中，保存密钥或完成订阅登录后会刷新 Pi 模型目录。目录同步失败时使用本地数据。DeepSeek、OpenRouter、MiniMax 中国区和 Kimi 支持点击「用量」旁的刷新按钮查询账户余额或额度。「设置 → 用量」单独统计本机的会话消耗。

「设置 → 常规 → 对话自动清理」默认关闭。选择 7、30 或 90 天后，PiLite 会在保存选项、启动及每日零点检查最后活动时间。过期会话（含已归档）和其中的图片会一起移入回收站。置顶、当前打开、正在运行或有草稿的会话会保留。工作区和原始附件不受影响。

在侧栏底部点「… → 检查更新」。有新版时，PiLite 会自动下载并校验安装包。等任务结束、保存工作后，点「安装并重启」即可在原目录升级，保留设置和会话。从旧版手动升级时，先在托盘菜单中选择「退出 PiLite」。

## 子代理

在「设置 → 子代理」中启用并保存，默认关闭。可全局配置，或为当前项目单独保存一份配置。试试：「请用两个 Explore 分别检查前端和后端，再让 Plan 根据结果制定修改计划。」是否调用 `Agent` 工具由主模型决定。

- **Explore** 和 **Plan** 只读；**General Purpose** 可执行开发任务。复制角色可自定义指令、模型、思考强度和工具。子代理只能使用主会话也开放的工具，沿用主会话审批规则，不能再派生子代理。
- 每个会话默认最多同时运行 3 个子代理（可调为 1–10），超出后排队。点击进度行展开工具记录或单独停止。各子代理有独立上下文并额外消耗 Token，但共享工作目录，请避免并行修改同一文件。

## 同题实测

**改完 PiLite，如何在本机试用并生成安装包？** 在 Codex 桌面端和 PiLite 0.1.4 会话运行时分别新建对话，使用 GPT-6.3 Astra（中等推理），附上同一份 [build.ps1](https://github.com/song-cc-rock/PiLite/blob/fab44da37e8d520e046bd627cd1fc6f8fb366e8e/build.ps1)，各问一次，均未调用工具。

| 客户端 | 非缓存输入 | 缓存读取 | 输出 | 总 Token | 单次估算（美元） |
| --- | ---: | ---: | ---: | ---: | ---: |
| Codex 桌面端 | 10,745 | 11,392 | 115 | 22,252 | $0.09512 |
| PiLite | 1,551 | 0 | 121 | 1,672 | $0.01725 |

本次 PiLite 总 Token 少 92.5%，估算费用低 81.9%。两端的输出只差 6 个 Token，差异主要来自输入。输入包含各自的系统提示、工具定义和上下文，换个任务或缓存状态，结果也会变化。

按 Pi 1.12.0 模型目录折算，每百万 Token 的非缓存输入、缓存读取和输出分别为 8、0.40 和 40 美元。缓存命中部分只计一次。订阅未返回单次实际扣费。

两端给出的构建命令、程序路径和 NSIS 依赖一致。Codex 提醒去 `installer.nsi` 查安装包输出路径，PiLite 明确说明无需安装即可试用。下图将回答原文并排展示。

![左侧为 Codex 桌面端，右侧为 PiLite。两端均建议运行 .\build.ps1 后打开 dist\PiLite\PiLite.exe，生成安装包时加 -Installer](assets/answers.png)

## 从源码构建

在 Windows x64 上安装 .NET 10 SDK 和 Node.js 24 x64（含 npm），然后在仓库根目录运行以下命令。

```powershell
.\build.ps1
.\dist\PiLite\PiLite.exe
```

界面设计参考 [Pi Web](https://github.com/agegr/pi-web)。
