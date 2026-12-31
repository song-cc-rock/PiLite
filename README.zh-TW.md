# PiLite

[English](README.md) · [简体中文](README.zh-CN.md)

PiLite 是一款極簡的 AI 程式開發用戶端，採用 [pi-agent-core](https://github.com/earendil-works/pi/tree/main/packages/agent) 和 [pi-ai](https://github.com/earendil-works/pi/tree/main/packages/ai) 開發。

[下載 Windows 正式版與 macOS 測試版](https://github.com/song-cc-rock/PiLite/releases/latest)

[![PiLite 官網](assets/website.svg)](https://song-cc-rock.github.io/PiLite/?lang=zh)

## 工作區概覽

在同一個視窗中討論程式碼、查看工具呼叫紀錄、編輯檔案及切換 Git 工作樹。點選對話中的工具呼叫紀錄，即可展開查看詳細資訊。

![PiLite 左側顯示最近的對話與專案檔案樹，右側顯示版本發布對話與工具呼叫紀錄](assets/pilite-overview.png)

## Token 用量比較：PiLite 與 Codex Desktop

| 用戶端 | 輸入（含快取） | 其中已快取 | 輸出 | 總計 |
| --- | ---: | ---: | ---: | ---: |
| PiLite | 2,730 | 0 | 187 | **2,917** |
| Codex Desktop | 25,484 | 11,392 | 164 | **25,648** |

這次首輪對話中，PiLite 比 Codex Desktop 少用了 **22,731 個 Token（88.6%）**。PiLite 的輸入少了 22,754 個 Token，輸出多了 23 個。

[查看完整實測紀錄與雙方回答原文](docs/first-turn-benchmark.md)

## 快速開始

1. **安裝 PiLite**：依作業系統與處理器架構[下載 x64 或 ARM64 安裝程式](https://github.com/song-cc-rock/PiLite/releases/latest)。macOS 版本僅供測試，未使用 Apple 開發者憑證簽署，未經公證。
2. **連接服務**：如果尚未設定模型，開啟「設定 → 模型 → 新增供應商」。選擇 ChatGPT（Codex）等訂閱服務並在瀏覽器中完成授權，或填入 API 金鑰，視需要設定自訂端點。
3. **選擇模型**：啟用需要的模型並儲存。每個供應商的清單會優先顯示已啟用的模型，同系列依版本由新到舊排列。
4. **開始對話**：直接傳送訊息，或開啟信任的專案，試著問「這個分支改了什麼？」輸入 `@` 引用檔案，輸入 `/` 查看指令。

> **升級提醒**：新版不會自動移轉舊版對話。

## 從原始碼執行

[Node.js 24 · Rust stable · Tauri 2](tests/README.md)

```sh
npm ci
npm run resources
npm run tauri -- dev
```

[回報問題](https://github.com/song-cc-rock/PiLite/issues) · [MIT 授權條款](LICENSE) · 設計參考 [Pi Web](https://github.com/agegr/pi-web)。
