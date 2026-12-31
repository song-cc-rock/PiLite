# PiLite

[简体中文](README.zh-CN.md) · [繁體中文](README.zh-TW.md)

A minimalist AI coding client, built on [pi-agent-core](https://github.com/earendil-works/pi/tree/main/packages/agent) and [pi-ai](https://github.com/earendil-works/pi/tree/main/packages/ai).

[Download for Windows and macOS (test)](https://github.com/song-cc-rock/PiLite/releases/latest)

[![PiLite website](assets/website.svg)](https://song-cc-rock.github.io/PiLite/?lang=en)

## Chat about your code, inspect tool calls, edit files, and switch Git worktrees in one window.

![PiLite showing recent chats, the project file tree, and a conversation about publishing a release](assets/pilite-overview.png)

## Same question: PiLite vs. Codex Desktop

**Question:** After editing PiLite, how do I try it locally and build an installer?

**Both gave the same core instructions:** identical build commands, executable path, and NSIS requirement. PiLite noted that you can try the app without installing it. Codex Desktop explained where to look up the installer output path. [Compare the original answers](assets/answers.png)

| Client | Input tokens (including cached) | Output tokens | Total tokens |
| --- | ---: | ---: | ---: |
| PiLite | 1,551 | 121 | **1,672** |
| Codex Desktop | 22,137 | 115 | **22,252** |

PiLite used **92.5% fewer total tokens** in this test. Most of the difference came from input. The outputs differed by just 6 tokens.

Each client ran once with GPT-6.3 Astra (medium reasoning), the same [build.ps1](https://github.com/song-cc-rock/PiLite/blob/fab44da37e8d520e046bd627cd1fc6f8fb366e8e/build.ps1), and no tool calls.

## Get started

1. Windows x64 / ARM64 · [macOS x64 / ARM64](https://github.com/song-cc-rock/PiLite/releases/latest) (test builds, unsigned and unnotarized)
2. Open **Settings → Models**. Choose an existing model, sign in to OpenAI, or select **Add provider**.
3. Open a project you trust and ask “What changed on this branch?” Type `@` to reference a file or `/` to browse commands.

## Build from source

[Node.js 24 · Rust stable · Tauri 2](tests/README.md)

```sh
npm ci
npm run resources
npm run tauri -- dev
```

[Report an issue](https://github.com/song-cc-rock/PiLite/issues) · [MIT License](LICENSE) · Inspired by [Pi Web](https://github.com/agegr/pi-web).
