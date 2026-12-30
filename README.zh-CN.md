# PiLite

[English](README.md) · [繁體中文](README.zh-TW.md)

适用于 Windows 和 macOS 的极简 AI 编程客户端，基于 [pi-agent-core](https://github.com/earendil-works/pi/tree/main/packages/agent) 和 [pi-ai](https://github.com/earendil-works/pi/tree/main/packages/ai) 构建。

## 下载 · Tauri 版（正式发布后链接生效）

- [下载 Windows x64 安装包](https://github.com/song-cc-rock/PiLite/releases/latest/download/PiLite-win-x64-setup.exe)
- [下载 macOS（Apple Silicon）安装包](https://github.com/song-cc-rock/PiLite/releases/latest/download/PiLite-macos-arm64.dmg)

[![PiLite 官网](assets/website.svg)](https://song-cc-rock.github.io/PiLite/?lang=zh)

## 在同一个窗口里讨论代码、查看工具调用、编辑文件和切换 Git 工作树。

![PiLite 左侧展示最近会话和项目文件树，右侧展示版本发布对话与工具调用记录](assets/pilite-overview.png)

## 同题实测：PiLite 与 Codex Desktop

**问题：** 改完 PiLite，如何在本机试用并生成安装包？

**回答的核心步骤一致。** 两端给出的构建命令、程序路径和 NSIS 依赖相同。PiLite 补充了无需安装即可试用，Codex Desktop 提示了在哪里查找安装包输出路径。[查看回答原文](assets/answers.png)

| 客户端 | 输入 Token（含缓存） | 输出 Token | 总 Token |
| --- | ---: | ---: | ---: |
| PiLite | 1,551 | 121 | **1,672** |
| Codex Desktop | 22,137 | 115 | **22,252** |

本次 PiLite 的总 Token 消耗少了 **92.5%**，差异主要来自输入，输出仅相差 6 个 Token。

两端均使用 GPT-6.3 Astra（中等推理）和同一份 [build.ps1](https://github.com/song-cc-rock/PiLite/blob/fab44da37e8d520e046bd627cd1fc6f8fb366e8e/build.ps1)，各测试一次，未调用工具。

## 快速开始

1. Windows 上运行 `.exe` 安装程序；macOS 上打开 `.dmg`，将 PiLite 拖入「应用程序」。旧版 Windows 用户可直接重新安装，无需迁移数据。新版从空白状态开始，不会导入或删除旧版数据。
2. 全新安装时，打开「设置 → 模型 → 添加 Provider」。选择 ChatGPT（Codex）等订阅并在浏览器授权，或填写 API Key、配置自定义端点，然后保存。
3. 直接发送消息，或打开可信项目，试着问「这个分支改了什么？」输入 `@` 引用文件，输入 `/` 查看命令。

## 开发与打包

安装与目标架构匹配的 Node.js 24、npm 和 Rust 稳定版。Windows 还需要 MSVC Build Tools、Windows SDK 和 WebView2；macOS 需要 Xcode 命令行工具。在仓库根目录运行以下命令，以开发模式启动应用：

```sh
cd desktop
npm ci
npm run resources
npm run tauri -- dev
```

制作安装包时，在 `desktop/` 目录下运行对应平台的命令。详见 [desktop/README.md](desktop/README.md)。

- Windows x64: `npm run tauri -- build --bundles nsis`
- macOS (Apple Silicon): `npm run tauri -- build --bundles dmg`

[反馈问题](https://github.com/song-cc-rock/PiLite/issues) · [MIT 许可证](LICENSE) · 设计参考 [Pi Web](https://github.com/agegr/pi-web)。
