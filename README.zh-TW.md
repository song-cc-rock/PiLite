# PiLite

[English](README.md) · [简体中文](README.zh-CN.md)

PiLite 是一款極簡的 AI 程式開發用戶端，採用 [pi-agent-core](https://github.com/earendil-works/pi/tree/main/packages/agent) 和 [pi-ai](https://github.com/earendil-works/pi/tree/main/packages/ai) 開發。

[下載 Windows 正式版與 macOS 測試版](https://github.com/song-cc-rock/PiLite/releases/latest)

[![PiLite 官網](assets/website.svg)](https://song-cc-rock.github.io/PiLite/?lang=zh)

## 介面概覽

### 工作區

![PiLite 工作區顯示最近的對話、變更的檔案與版本發布時的工具呼叫紀錄](assets/pilite-overview.png)

> 在同一個視窗中討論程式碼、查看工具呼叫紀錄、編輯檔案及切換 Git 工作樹。點選對話中的工具呼叫紀錄，即可展開查看詳細資訊。

### 設定

![PiLite 的語言、佈景主題、字型與對話寬度設定](assets/pilite-setting.png)

## PiLite 與 Codex Desktop

| 用戶端 | 輸入（含快取） | 其中已快取 | 輸出 | 總計 |
| --- | ---: | ---: | ---: | ---: |
| PiLite | 2,730 | 0 | 187 | **2,917** |
| Codex Desktop | 25,484 | 11,392 | 164 | **25,648** |

這次首輪對話中，PiLite 比 Codex Desktop 少用了 **22,731 個 Token（88.6%）**。PiLite 的輸入少了 22,754 個 Token，輸出多了 23 個。

[查看完整實測紀錄與雙方回答原文](docs/first-turn-benchmark.md)

## 快速開始

1. **安裝 PiLite**：依作業系統與處理器架構[下載 x64 或 ARM64 安裝程式](https://github.com/song-cc-rock/PiLite/releases/latest)。
2. **連接服務**：如果尚未設定模型，開啟「設定 → 模型 → 新增供應商」。選擇 ChatGPT（Codex）等訂閱服務並在瀏覽器中完成授權，或填入 API 金鑰，視需要設定自訂端點。
3. **開始對話**：選擇模型後直接傳送訊息，或開啟信任的專案，試著問「這個分支改了什麼？」輸入 `@` 引用檔案，輸入 `/` 查看指令。

## 從原始碼執行

[Node.js 24 · Rust stable · Tauri 2](tests/README.md)

```sh
npm ci
npm run resources
npm run tauri -- dev
```

[回報問題](https://github.com/song-cc-rock/PiLite/issues) · [MIT 授權條款](LICENSE) · 設計參考 [Pi Web](https://github.com/agegr/pi-web)。
