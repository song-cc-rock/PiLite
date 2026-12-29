# PiLite

[English](README.md) · **简体中文**

极简的 Windows AI 编程客户端，基于 [pi-agent-core](https://github.com/earendil-works/pi/tree/main/packages/agent) 和 [pi-ai](https://github.com/earendil-works/pi/tree/main/packages/ai) 构建。

在同一个窗口里讨论代码、查看工具调用、编辑文件和切换 Git 工作树。

[下载 Windows x64 安装包](https://github.com/song-cc-rock/PiLite/releases/latest) · [反馈问题](https://github.com/song-cc-rock/PiLite/issues)

![PiLite 展示 Git 命令、工作区改动摘要和 Markdown 预览](assets/window.png)

## 快速开始

1. 在 Windows 10 或 11（x64）上安装 PiLite。安装包已包含 .NET、Node.js 和 Pi。
2. 打开「设置 → 模型」，选择已有模型、登录 OpenAI，或点击「添加 Provider」。
3. 打开可信项目，试着问「这个分支改了什么？」输入 `@` 引用文件，输入 `/` 查看命令。

会话保存在本机，模型请求会发送给你选择的服务商。获准执行的命令可以访问项目目录以外的文件。

升级前，右键点击托盘图标，选择「退出 PiLite」。升级会保留设置和会话。

## 从源码构建

在 Windows x64 上安装 .NET 10 SDK 和 Node.js 24 x64（含 npm），然后在仓库根目录运行以下命令。

```powershell
.\build.ps1
.\dist\PiLite\PiLite.exe
```

界面设计参考 [Pi Web](https://github.com/agegr/pi-web)。
