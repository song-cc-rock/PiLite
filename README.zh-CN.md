# PiLite

[English](README.md) · **简体中文**

极简的 Windows AI 编程客户端，基于 [pi-agent-core](https://github.com/earendil-works/pi/tree/main/packages/agent) 和 [pi-ai](https://github.com/earendil-works/pi/tree/main/packages/ai) 构建。

在同一个窗口里讨论代码、查看工具调用、编辑文件和切换 Git 工作树。

[下载 Windows x64 安装包](https://github.com/song-cc-rock/PiLite/releases/latest) · [反馈问题](https://github.com/song-cc-rock/PiLite/issues)

![PiLite 三栏界面，左侧是会话和文件，中间是工作区改动分析，右侧是 Markdown 预览](assets/window.png)

## 快速开始

1. 在 Windows 10 或 11（x64）上安装 PiLite。安装包已包含 .NET、Node.js 和 Pi。
2. 全新安装时，打开「设置 → 模型 → 添加 Provider」。选择 ChatGPT（Codex）等订阅并在浏览器授权，或填写 API Key、配置自定义端点，然后保存。
3. 打开可信项目，试着问「这个分支改了什么？」输入 `@` 引用文件，输入 `/` 查看命令。

会话保存在本机，模型请求会发送给你选择的服务商。获准执行的命令可以访问项目目录以外的文件。

在「设置 → 模型」中，保存密钥或完成订阅登录后会刷新 Pi 模型目录。目录同步失败时使用本地数据。DeepSeek、OpenRouter、MiniMax 中国区和 Kimi 支持点击「用量」旁的刷新按钮查询账户余额或额度。「设置 → 用量」单独统计本机的会话消耗。

在侧栏底部点「… → 检查更新」。有新版时，PiLite 会自动下载并校验安装包。等任务结束、保存工作后，点「安装并重启」即可在原目录升级，保留设置和会话。从旧版手动升级时，先在托盘菜单中选择「退出 PiLite」。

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
