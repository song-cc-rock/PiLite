# PiLite

[简体中文](README.zh-CN.md) · [繁體中文](README.zh-TW.md)

A minimalist AI coding client, built on [pi-agent-core](https://github.com/earendil-works/pi/tree/main/packages/agent) and [pi-ai](https://github.com/earendil-works/pi/tree/main/packages/ai).

[Download for Windows and macOS (test)](https://github.com/song-cc-rock/PiLite/releases/latest)

[![PiLite website](assets/website.svg)](https://song-cc-rock.github.io/PiLite/?lang=en)

## Chat about your code, inspect tool calls, edit files, and switch Git worktrees in one window.

![PiLite showing recent chats, the project file tree, and a conversation about publishing a release](assets/pilite-overview.png)

## Token usage: PiLite vs. Codex Desktop

| Client | Input (incl. cached) | Cached input | Output | Total |
| --- | ---: | ---: | ---: | ---: |
| PiLite | 2,730 | 0 | 187 | **2,917** |
| Codex Desktop | 25,484 | 11,392 | 164 | **25,648** |

PiLite used **22,731 fewer tokens (88.6%)** than Codex Desktop on this first turn. It used 22,754 fewer input tokens and 23 more output tokens.

[View the full test record and both answers (in Chinese)](docs/first-turn-benchmark.md)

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
