# PiLite

[简体中文](README.zh-CN.md) · [繁體中文](README.zh-TW.md)

A minimalist AI coding client for Windows and macOS, built on [pi-agent-core](https://github.com/earendil-works/pi/tree/main/packages/agent) and [pi-ai](https://github.com/earendil-works/pi/tree/main/packages/ai).

## Downloads · Tauri edition (links available after release)

- [Download for Windows x64](https://github.com/song-cc-rock/PiLite/releases/latest/download/PiLite-win-x64-setup.exe)
- [Download for macOS (Apple Silicon)](https://github.com/song-cc-rock/PiLite/releases/latest/download/PiLite-macos-arm64.dmg)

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

1. On Windows, run the `.exe` installer. On macOS, open the `.dmg` and drag PiLite to Applications. If you used the previous Windows version, you can reinstall PiLite without migrating data. The new app starts fresh and does not import or delete your old data.
2. Open **Settings → Models**. Choose an existing model, sign in to OpenAI, or select **Add provider**.
3. Open a project you trust and ask “What changed on this branch?” Type `@` to reference a file or `/` to browse commands.

## Development and packaging

Install Node.js 24, npm, and stable Rust for your target architecture. Windows also requires MSVC Build Tools, the Windows SDK, and WebView2. On macOS, install the Xcode Command Line Tools. To start the app in development mode, run these commands from the repository root:

```sh
cd desktop
npm ci
npm run resources
npm run tauri -- dev
```

To build an installer, run the command for your platform from `desktop/`. See [desktop/README.md](desktop/README.md) for details.

- Windows x64: `npm run tauri -- build --bundles nsis`
- macOS (Apple Silicon): `npm run tauri -- build --bundles dmg`

[Report an issue](https://github.com/song-cc-rock/PiLite/issues) · [MIT License](LICENSE) · Inspired by [Pi Web](https://github.com/agegr/pi-web).
