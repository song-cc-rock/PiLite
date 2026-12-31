# PiLite

[简体中文](README.zh-CN.md) · [繁體中文](README.zh-TW.md)

A minimalist AI coding client, built on [pi-agent-core](https://github.com/earendil-works/pi/tree/main/packages/agent) and [pi-ai](https://github.com/earendil-works/pi/tree/main/packages/ai).

[Download PiLite for Windows (stable) or macOS (test builds)](https://github.com/song-cc-rock/PiLite/releases/latest)

[![PiLite website](assets/website.svg)](https://song-cc-rock.github.io/PiLite/?lang=en)

## Interface overview

### Workspace

![PiLite workspace showing recent chats, changed files, and tool calls for a release](assets/pilite-overview.png)

> Chat about your code, inspect tool calls, edit files, and switch Git worktrees in one window. Click a tool call in the conversation to see its details.

### Settings

![PiLite settings for language, theme, fonts, and chat width](assets/pilite-setting.png)

## PiLite vs. Codex Desktop

| Client | Input (incl. cached) | Cached input | Output | Total |
| --- | ---: | ---: | ---: | ---: |
| PiLite | 2,730 | 0 | 187 | **2,917** |
| Codex Desktop | 25,484 | 11,392 | 164 | **25,648** |

PiLite used **22,731 fewer tokens (88.6%)** than Codex Desktop on this first turn. It used 22,754 fewer input tokens and 23 more output tokens.

[View the full test record and both answers (in Chinese)](docs/first-turn-benchmark.md)

## Get started

1. **Install PiLite.** [Download the x64 or ARM64 installer](https://github.com/song-cc-rock/PiLite/releases/latest) for your operating system and processor.
2. **Connect a provider.** If you don’t have a model configured, open **Settings → Models → Add provider**. Authorize a subscription such as ChatGPT (Codex) in your browser, or enter an API key and a custom endpoint if needed.
3. **Start a chat.** Choose a model and send a message, or open a project you trust and ask “What changed on this branch?” Type `@` to reference a file or `/` to browse commands.

## Run from source

[Node.js 24 · Rust stable · Tauri 2](tests/README.md)

```sh
npm ci
npm run resources
npm run tauri -- dev
```

[Report an issue](https://github.com/song-cc-rock/PiLite/issues) · [MIT License](LICENSE) · Inspired by [Pi Web](https://github.com/agegr/pi-web).
