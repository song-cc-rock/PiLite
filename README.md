# PiLite

**English** · [简体中文](README.zh-CN.md)

A minimalist AI coding client for Windows, built on [pi-agent-core](https://github.com/earendil-works/pi/tree/main/packages/agent) and [pi-ai](https://github.com/earendil-works/pi/tree/main/packages/ai).

Chat about your code, inspect tool calls, edit files, and switch Git worktrees in one window.

[Download for Windows x64](https://github.com/song-cc-rock/PiLite/releases/latest) · [Report an issue](https://github.com/song-cc-rock/PiLite/issues)

![PiLite showing Git commands, a summary of workspace changes, and a Markdown preview](assets/window.png)

## Get started

1. Run the installer on Windows 10 or 11 (x64). It includes .NET, Node.js, and Pi.
2. Open **Settings → Models**. Choose an existing model, sign in to OpenAI, or select **Add provider**.
3. Open a project you trust and ask “What changed on this branch?” Type `@` to reference a file or `/` to browse commands.

PiLite saves chats locally and sends requests to your chosen model provider. Approved commands can access files outside the project.

Before updating, right-click the tray icon and choose **Quit PiLite**. Updates keep your settings and chats.

## Build from source

Install the .NET 10 SDK and Node.js 24 x64 with npm on Windows x64. Run these commands from the repository root.

```powershell
.\build.ps1
.\dist\PiLite\PiLite.exe
```

Interface inspired by [Pi Web](https://github.com/agegr/pi-web).
