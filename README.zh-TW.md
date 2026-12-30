# PiLite

[English](README.md) · [简体中文](README.zh-CN.md)

PiLite 是一款適用於 Windows 和 macOS 的極簡 AI 程式設計助手，採用 [pi-agent-core](https://github.com/earendil-works/pi/tree/main/packages/agent) 和 [pi-ai](https://github.com/earendil-works/pi/tree/main/packages/ai) 開發。

## 下載 · Tauri 版（正式發布後連結生效）

- [下載 Windows x64 安裝程式](https://github.com/song-cc-rock/PiLite/releases/latest/download/PiLite-win-x64-setup.exe)
- [下載 macOS（Apple Silicon）磁碟映像檔](https://github.com/song-cc-rock/PiLite/releases/latest/download/PiLite-macos-arm64.dmg)

[![PiLite 官網](assets/website.svg)](https://song-cc-rock.github.io/PiLite/?lang=zh)

## 在同一個視窗中討論程式碼、查看工具呼叫紀錄、編輯檔案及切換 Git 工作樹。

![PiLite 左側顯示最近的對話與專案檔案樹，右側顯示版本發布對話與工具呼叫紀錄](assets/pilite-overview.png)

## 同題實測：PiLite 與 Codex Desktop

**問題：** 修改 PiLite 後，如何在本機試用並產生安裝程式？

**兩者回答的主要步驟相同。** 兩者提供的建置指令、程式路徑和所需的 NSIS 工具都一樣。PiLite 補充說明不必安裝即可試用，Codex Desktop 則指出可在哪裡查詢安裝程式的輸出路徑。[查看回答原文](assets/answers.png)

| 用戶端 | 輸入 Token（含快取） | 輸出 Token | 總 Token |
| --- | ---: | ---: | ---: |
| PiLite | 1,551 | 121 | **1,672** |
| Codex Desktop | 22,137 | 115 | **22,252** |

這次測試中，PiLite 的 Token 總用量少了 **92.5%**。差異主要來自輸入，輸出只差 6 個 Token。

兩者皆使用 GPT-6.3 Astra（中等推理）和同一份 [build.ps1](https://github.com/song-cc-rock/PiLite/blob/fab44da37e8d520e046bd627cd1fc6f8fb366e8e/build.ps1)，各測試一次，未呼叫工具。

## 快速開始

1. 在 Windows 上執行 `.exe` 安裝程式；在 macOS 上開啟 `.dmg`，將 PiLite 拖入「應用程式」。舊版 Windows 使用者可直接重新安裝，無須移轉資料。新版從空白狀態開始，不會匯入或刪除舊版資料。
2. 首次安裝後，開啟「設定 → 模型 → 新增供應商」。選擇 ChatGPT（Codex）等訂閱服務並在瀏覽器中完成授權，或填入 API 金鑰、設定自訂端點，然後儲存。
3. 直接傳送訊息，或開啟信任的專案，試著問「這個分支改了什麼？」輸入 `@` 引用檔案，輸入 `/` 查看指令。

## 開發與打包

安裝符合目標架構的 Node.js 24、npm 和 Rust 穩定版。Windows 另需 MSVC Build Tools、Windows SDK 和 WebView2；macOS 需要 Xcode 命令列工具。在儲存庫根目錄執行以下指令，以開發模式啟動應用程式：

```sh
cd desktop
npm ci
npm run resources
npm run tauri -- dev
```

製作安裝程式時，請在 `desktop/` 目錄下執行對應平台的指令。詳見 [desktop/README.md](desktop/README.md)。

- Windows x64: `npm run tauri -- build --bundles nsis`
- macOS (Apple Silicon): `npm run tauri -- build --bundles dmg`

[回報問題](https://github.com/song-cc-rock/PiLite/issues) · [MIT 授權條款](LICENSE) · 設計參考 [Pi Web](https://github.com/agegr/pi-web)。
