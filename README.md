# Pi-Gui

极简的 Windows 本地 Pi 客户端。用独立窗口打开 [Pi Web](https://github.com/agegr/pi-web)，保留原有的项目、会话、文件树和输入区。

## 构建与运行

在 Windows 10/11 x64 上安装 .NET Framework 4.8 和 [WebView2 运行时](https://developer.microsoft.com/microsoft-edge/webview2/)，在仓库根目录运行 PowerShell。

```powershell
.\build.ps1
.\dist\Pi-Gui\Pi-Gui.exe
```

首次构建会下载并校验 Pi Web 0.26.1 和 WebView2 SDK。分发时请保留整个 `dist\Pi-Gui` 目录，解压到可写路径。运行时自带 Node.js。

## 本机数据

- 优先复用当前 Pi 数据目录下已登记、监听 `127.0.0.1:30141` 的 Pi Web。关闭窗口不会停止它。
- 未发现可复用服务时，启动随包服务，仅监听本机。端口被其他程序占用时自动改用空闲端口。关闭窗口同时结束自启服务。
- 沿用 `%USERPROFILE%\.pi\agent` 或 `PI_CODING_AGENT_DIR` 下的配置和会话。WebView2 的浏览器数据单独保存在 `%LOCALAPPDATA%\Pi-Gui`。

Pi-Gui 是独立项目。界面和本地智能体服务来自 [agegr/pi-web](https://github.com/agegr/pi-web/tree/v0.26.1)，原 MIT 许可位于发行目录的 `app/node_modules/@agegr/pi-web/LICENSE`。
