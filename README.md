# PiLite

[简体中文](README.zh-CN.md)

A minimalist AI coding client for Windows, built on [pi-agent-core](https://github.com/earendil-works/pi/tree/main/packages/agent) and [pi-ai](https://github.com/earendil-works/pi/tree/main/packages/ai).

Chat about your code, inspect tool calls, edit files, and switch Git worktrees in one window.

[Download for Windows x64](https://github.com/song-cc-rock/PiLite/releases/latest) · [Report an issue](https://github.com/song-cc-rock/PiLite/issues) · [MIT License](LICENSE)

[![PiLite website](assets/website.svg)](https://song-cc-rock.github.io/PiLite/?lang=en)

![PiLite showing the project tree, a workspace review, and a Markdown preview](assets/window.png)

## Get started

1. Run the installer on Windows 10 or 11 (x64). It includes .NET, Node.js, and Pi.
2. Open **Settings → Models**. Choose an existing model, sign in to OpenAI, or select **Add provider**.
3. Open a project you trust and ask “What changed on this branch?” Type `@` to reference a file or `/` to browse commands.

New installs prefer `D:\PiLite` on a fixed D: drive. Otherwise the app installs per user and data defaults to Documents\PiLite. The chat directory contains `sessions` (including embedded images), `workspaces`, and `temp`. On upgrade or after a directory change, restart PiLite to copy and verify indexed Pi sessions. Original files are kept as backups. Settings and the index remain in `%LOCALAPPDATA%\PiLite`.

PiLite saves chats locally and sends requests to your chosen model provider. Approved commands can access files outside the project.

PiLite checks for updates 15 seconds after startup and every 4 hours thereafter, retrying after 30 minutes if a check fails. A circular download button appears next to **Settings** only when a newer version is available. Click it to download in the background. The ring shows progress. Click again to pause. Resuming checks for a newer release first, then either downloads the newer version directly or continues the same download where supported. Quitting while paused never installs a partial download. Once verified, save your work and choose **Update and restart** or **Update and close**. If you dismiss the prompt, PiLite installs the update when you quit and stays closed. Minimizing to the tray does not count as quitting. Updates keep your settings and chats.

## Plugins

**Settings → Plugins** browses community npm packages tagged `pi-package`. Categories use search terms; download and date sorting apply to loaded results. Manual sources include `npm:name[@version]`, `git:https://github.com/owner/repo`, and absolute local package or extension paths. Remote installs require npm on PATH, plus Git for Git sources. npm lifecycle scripts are disabled. Update checks cover unpinned npm packages.

PiLite saves its own allowlist in `%LOCALAPPDATA%\PiLite\plugins`. Project entries override global entries of the same name. Changes apply on reconnect. Details show resources and the last registered tools and commands. Terminal themes and custom TUI views are not displayed. **Only install trusted extensions: they can run local code outside tool approvals.**

## Subagents

Enable **Settings → Subagents** and save globally or for the current project. Try “Use two Explore agents to inspect the frontend and backend separately, then ask Plan for an implementation plan.” The main model decides when to call `Agent`.

**Explore** and **Plan** are read-only. **General Purpose** can make changes. Duplicate a role to customize its instructions, model, reasoning effort and tools. Workers inherit the parent’s tool restrictions and approval rules and cannot delegate recursively. They have separate contexts and token usage but share the working directory, so avoid overlapping writes. Each session runs up to three workers by default (adjustable from 1 to 10); additional tasks queue. Expand a progress row to see tools or stop a worker individually.

## Codex Desktop × PiLite

GPT-6.3 Astra · `medium` · 1 run per client · 0 tool calls · [build.ps1](https://github.com/song-cc-rock/PiLite/blob/fab44da37e8d520e046bd627cd1fc6f8fb366e8e/build.ps1) · [单次实测与估算方法](README.zh-CN.md#同题实测)

| Client | Uncached input | Cached input | Output | Total tokens | Est. USD |
| --- | ---: | ---: | ---: | ---: | ---: |
| Codex Desktop | 10,745 | 11,392 | 115 | 22,252 | $0.09512 |
| PiLite | 1,551 | 0 | 121 | 1,672 | $0.01725 |

Pi 1.12.0 · `USD ≈ (8 × uncached input + 0.40 × cached input + 40 × output) / 1,000,000`

Subscription charge per request · unavailable

![Codex Desktop × PiLite · 同题回答原文](assets/answers.png)

## Build from source

Install the .NET 10 SDK and Node.js 24 x64 with npm on Windows x64. Run these commands from the repository root.

```powershell
.\build.ps1
.\dist\PiLite\PiLite.exe
```

Interface inspired by [Pi Web](https://github.com/agegr/pi-web).
