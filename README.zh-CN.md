# PiLite

[English](README.md) · [繁體中文](README.zh-TW.md)

极简的 AI 编程客户端，基于 [pi-agent-core](https://github.com/earendil-works/pi/tree/main/packages/agent) 和 [pi-ai](https://github.com/earendil-works/pi/tree/main/packages/ai) 构建。

[下载 Windows 正式版和 macOS 测试版](https://github.com/song-cc-rock/PiLite/releases/latest)

[![PiLite 官网](assets/website.svg)](https://song-cc-rock.github.io/PiLite/?lang=zh)

## 页面概览

### 工作区

![PiLite 左侧展示最近会话和项目文件树，右侧展示版本发布对话与工具调用记录](assets/pilite-overview.png)

> 在同一个窗口里讨论代码、查看工具调用、编辑文件和切换 Git 工作树。点击对话中的工具调用记录，即可展开查看详情。

### 设置
![PiLite 设置页面](assets/pilite-setting.png)

## PiLite 与 Codex Desktop

| 客户端 | 输入（含缓存） | 其中已缓存 | 输出 | 总计 |
| --- | ---: | ---: | ---: | ---: |
| PiLite | 2,730 | 0 | 187 | **2,917** |
| Codex Desktop | 25,484 | 11,392 | 164 | **25,648** |

这次首轮对话中，PiLite 比 Codex Desktop 少用了 **22,731 个 Token（88.6%）**。PiLite 的输入少了 22,754 个 Token，输出多了 23 个。

[查看完整实测记录与双方回答原文](docs/first-turn-benchmark.md)

## 快速开始

1. **安装 PiLite**：根据操作系统和处理器架构[下载 x64 或 ARM64 安装包](https://github.com/song-cc-rock/PiLite/releases/latest)。
2. **连接服务**：如果尚未配置模型，打开「设置 → 模型 → 添加 Provider」。选择 ChatGPT（Codex）等订阅并在浏览器中授权，或填写 API Key，按需配置自定义端点。
3. **开始对话**：选择对应模型后直接发送消息，或打开可信项目，试着问「这个分支改了什么？」输入 `@` 引用文件，输入 `/` 查看命令。


## 从源码运行

[Node.js 24 · Rust stable · Tauri 2](tests/README.md)

```sh
npm ci
npm run resources
npm run tauri -- dev
```

[反馈问题](https://github.com/song-cc-rock/PiLite/issues) · [MIT 许可证](LICENSE) · 设计参考 [Pi Web](https://github.com/agegr/pi-web)。
