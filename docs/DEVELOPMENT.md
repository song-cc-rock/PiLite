# PiLite Desktop（迁移中）

同一个 PiLite 仓库内的 Rust + Tauri 2 + React 客户端。以 `v0.2.34` 为界面和功能基准，保留标签之后的 Alt 菜单和普通会话折叠修复。仓库根目录即 Tauri 工程根目录。`src/` 为 React 界面，`src-tauri/` 为 Rust 后端，`runtime/` 为 Pi 运行时，`scripts/` 与 `tests/` 分别存放构建脚本和测试。旧版 WPF 工程和安装脚本从 Git 标签 `v0.2.34` 查阅，不参与当前打包。`0.2.34` 是对照版本，`0.3.0` 是迁移候选版本，构建成功不代表已正式发布。

## 开发与检查

需要 Node 24、npm 和 Rust stable。Windows 使用 MSVC Build Tools、Windows SDK 和 WebView2，macOS 需要 Xcode 命令行工具。每个平台应使用目标架构的原生 Node 和 Rust。

```sh
npm ci
npm run resources
npm run tauri -- dev
```

`resources` 在 `src-tauri/runtime/` 内准备独立的 Node 和 Pi 依赖，不会改写仓库根目录的 `runtime/`。修改根目录脚本或锁文件后要重新运行。没有准备资源时，开发构建可使用已安装依赖的 `runtime/` 和 PATH 中的 Node。

```sh
npm run build
npm test
cargo test --locked --manifest-path src-tauri/Cargo.toml
npm run test:runtime  # Windows，先执行 resources
```

`npm run tauri -- build --bundles nsis` 在 Windows 上制作候选安装包；在 Apple Silicon 上用 `npm run tauri -- build --bundles dmg`。打包前会自动重建前端和运行时。Vite 只写入 `dist/web/`，本地安装包目录 `dist/candidate-*/` 不会被清空。

## 自动构建与发布

`.github/workflows/release.yml` 在推送 `main` 或手动选择分支运行时构建并测试两个平台的安装包，不生成 Release。推送正式版本标签时才会校验安装包并根据提交记录生成中文更新说明。正式分发前需要验证签名、公证、升级和 [功能对照清单](PARITY.md)。只有通过完整验收，且将候选提交快进合入 `main` 后，才能为该提交推送与 `Cargo.toml` 及 `package.json` 一致的版本标签。`release.yml` 只发布 `main` 同一 SHA 的成功候选产物（保留 7 天），生成 SHA256 校验清单，不重新构建。

正式发布前在仓库 Actions secrets 配置 `APPLE_CERTIFICATE`、`APPLE_CERTIFICATE_PASSWORD`、`APPLE_SIGNING_IDENTITY`、`APPLE_ID`、`APPLE_PASSWORD` 和 `APPLE_TEAM_ID`，然后重新运行 `main` 的候选流程。未签名候选可供测试，但无法通过正式发布的签名、Gatekeeper 与公证检查。

## 边界与数据

- `scripts/design.mjs` 从原标签提取图标路径、翻译和色板；已提交的 JSON 可以直接构建，不需要本地有标签。重新提取时才需要完整 Git 历史。
- Rust 只允许在本机选择过的项目目录执行项目操作，独立会话使用各自的工作目录。执行工具前必须收到 Pi 审批扩展的就绪信号。
- 新客户端使用 `com.songccrock.pilite.desktop` 的应用数据目录，默认不导入、不清理 WPF 数据。界面索引使用 WebView 本地存储，历史为 Pi JSONL，设置文件由系统凭据存储中的随机密钥保护。Pi 的外部登录和扩展仍可能使用本机 Pi 配置。
- 测试构建不保证卸载、应用标识或数据格式和稳定版兼容。只在隔离环境试装，勿覆盖日常使用的客户端。
