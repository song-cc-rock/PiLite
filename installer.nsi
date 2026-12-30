Unicode true
RequestExecutionLevel user
ManifestSupportedOS all
ManifestLongPathAware true
SetCompressor /SOLID lzma
SetCompressorDictSize 2

!include "MUI2.nsh"
!include "x64.nsh"
!include "WinVer.nsh"
!include "FileFunc.nsh"

!define VERSION "0.2.11"
!define UNINSTALL_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\PiLite"
!define MUI_ICON "assets\Pi.ico"
!define MUI_UNICON "assets\Pi.ico"

Name "PiLite"
OutFile "dist\PiLite-${VERSION}-win-x64-setup.exe"
InstallDir "D:\PiLite"
!ifndef PORTABLE_TEST
Var PreviousDir
Var Updating
!endif
AllowSkipFiles off
VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "PiLite"
VIAddVersionKey "FileDescription" "PiLite 安装程序"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "LegalCopyright" "PiLite contributors"

!ifndef PORTABLE_TEST
!define MUI_PAGE_CUSTOMFUNCTION_PRE SkipUpgradeDirectory
!endif
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!ifndef PORTABLE_TEST
!define MUI_FINISHPAGE_RUN "$INSTDIR\app\PiLite.exe"
!define MUI_PAGE_CUSTOMFUNCTION_PRE FinishUpdate
!endif
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"

!ifndef PORTABLE_TEST
Function SkipUpgradeDirectory
    ${If} $PreviousDir != ""
        Abort
    ${EndIf}
FunctionEnd

Function FinishUpdate
    ${If} $Updating == 1
        ReadEnvStr $0 "PILITE_UPDATE_RESTART"
        ${If} $0 != "1"
            Abort
        ${EndIf}
        Exec '"$INSTDIR\app\PiLite.exe"'
        ${IfNot} ${Errors}
            Abort
        ${EndIf}
    ${EndIf}
FunctionEnd
!endif

Function .onInit
    ${IfNot} ${RunningX64}
    ${OrIfNot} ${AtLeastWin10}
        MessageBox MB_ICONSTOP "PiLite 需要 64 位 Windows 10 或更高版本。" /SD IDOK
        Abort
    ${EndIf}
!ifndef PORTABLE_TEST
    ; 新装优先固定 D 盘。无可用 D 盘时回退到用户目录，不覆盖显式指定的其他路径。
    ${If} $INSTDIR == "D:\PiLite"
        System::Call 'kernel32::GetDriveTypeW(w "D:\") i .r0'
        ${If} $0 != 3
        ${OrIfNot} ${FileExists} "D:\*.*"
            StrCpy $INSTDIR "$LOCALAPPDATA\Programs\PiLite"
        ${EndIf}
    ${EndIf}
    ; 仅在已有完整安装时锁定原位置。升级不重建用户移除的快捷方式。
    ReadRegStr $0 HKCU "${UNINSTALL_KEY}" "InstallLocation"
    ${If} $0 != ""
    ${AndIf} ${FileExists} "$0\app\PiLite.exe"
    ${AndIf} ${FileExists} "$0\Uninstall-PiLite.exe"
        StrCpy $PreviousDir "$0"
        StrCpy $INSTDIR "$0"
    ${EndIf}
    ${GetParameters} $0
    ${If} $0 == "/UPDATE"
        ReadEnvStr $0 "PILITE_UPDATE_DIR"
        ${If} $PreviousDir == ""
        ${OrIf} $PreviousDir != $0
            MessageBox MB_ICONSTOP "原安装目录已变更，无法更新 PiLite。" /SD IDOK
            Abort
        ${EndIf}
        StrCpy $Updating 1
        SetAutoClose true
    ${EndIf}
!endif
FunctionEnd

; 同一份清单用于新包排除和覆盖安装清理，避免旧依赖留在原目录。
!define SKIP_FRAMEWORK ""
!macro OmitFrameworkFile NAME
    !define /redef SKIP_FRAMEWORK "${SKIP_FRAMEWORK} /x ${NAME}"
    Delete "$INSTDIR\app\${NAME}"
!macroend

Section
    ; 自选位置下只管理专用的 app 子目录，避免接管已有的其他程序。
    ${If} ${FileExists} "$INSTDIR\app\*.*"
    ${AndIfNot} ${FileExists} "$INSTDIR\Uninstall-PiLite.exe"
        MessageBox MB_ICONSTOP "此位置已有其他应用目录，请选择一个空目录。" /SD IDOK
        Abort
    ${EndIf}
    ${If} ${FileExists} "$INSTDIR\app\PiLite.exe"
        StrCpy $1 0
        waitForExit:
        ClearErrors
        FileOpen $0 "$INSTDIR\app\PiLite.exe" a
        ${If} ${Errors}
!ifndef PORTABLE_TEST
            ; 主窗口已通过退出确认，给原进程留出释放文件的时间。
            ${If} $Updating == 1
            ${AndIf} $1 < 40
                IntOp $1 $1 + 1
                Sleep 250
                Goto waitForExit
            ${EndIf}
!endif
            MessageBox MB_ICONSTOP "请先退出 PiLite，再覆盖安装。若已收进系统托盘，请右键点击图标并选择「退出 PiLite」。" /SD IDOK
            Abort
        ${EndIf}
        FileClose $0
    ${EndIf}
    SetOutPath "$INSTDIR\app"
    !if ! /FileExists "dist\PiLite\PiLite.exe"
        !error "请先构建 dist\PiLite\PiLite.exe"
    !endif
    ; 保留 WPF 动态资源和 AvalonEdit 使用的 WinForms，排除设计器、调试器及未使用的框架组件。
    !insertmacro OmitFrameworkFile System.Windows.Forms.Design*.dll
    !insertmacro OmitFrameworkFile System.Drawing.Design.dll
    !insertmacro OmitFrameworkFile System.Design.dll
    !insertmacro OmitFrameworkFile mscord*.dll
    !insertmacro OmitFrameworkFile Microsoft.DiaSymReader.Native.*.dll
    !insertmacro OmitFrameworkFile createdump.exe
    !insertmacro OmitFrameworkFile System.Linq.AsyncEnumerable.dll
    !insertmacro OmitFrameworkFile System.Linq.Parallel.dll
    !insertmacro OmitFrameworkFile System.Threading.Tasks.Dataflow.dll
    !insertmacro OmitFrameworkFile System.Formats.Tar.dll
    !insertmacro OmitFrameworkFile System.Net.Mail.dll
    !insertmacro OmitFrameworkFile System.Net.HttpListener.dll
    !insertmacro OmitFrameworkFile System.Net.ServerSentEvents.dll
    !insertmacro OmitFrameworkFile System.Net.WebSockets*.dll
    !insertmacro OmitFrameworkFile System.Net.Http.Json.dll
    !insertmacro OmitFrameworkFile System.IO.Compression.ZipFile.dll
    Delete "$INSTDIR\app\zh-Hans\System.Windows.Forms.Design.resources.dll"
    Delete "$INSTDIR\app\zh-Hant\System.Windows.Forms.Design.resources.dll"
    Delete "$INSTDIR\app\runtime\package-lock.json"
    File /r /x node_modules /x package-lock.json /x *.pdb ${SKIP_FRAMEWORK} "dist\PiLite\*.*"
    !define MODULES "dist\PiLite\runtime\node_modules"
    !define SKIP_DEV "/x *.map /x *.ts /x *.mts /x *.cts /x *.tsbuildinfo"
    ; 使用压缩后的 Node 入口，不带构建工具、类型包、浏览器兼容层或 Google 分词器依赖。
    ; 先在同一卷解出完整依赖，再替换安装器管理的目录，避免新旧模块混用。
    StrCpy $R1 "$INSTDIR\app\runtime\node_modules"
    ClearErrors
    GetTempFileName $R0 "$INSTDIR\app\runtime"
    ${If} ${Errors}
        Abort "无法创建依赖临时目录。"
    ${EndIf}
    Delete "$R0"
    SetOutPath "$R0\new"
    File /r ${SKIP_DEV} /x .bin /x .packed /x @esbuild /x @earendil-works /x typebox /x openai /x @google /x @anthropic-ai \
        /x @types /x undici-types /x json-schema-to-ts /x ts-algebra /x @babel /x dist-types \
        /x web-streams-polyfill /x @protobufjs /x protobufjs /x long /x dist-es /x scss /x styles \
        /x README.md /x CHANGELOG.md /x HISTORY.md "${MODULES}\*.*"
    File /r "${MODULES}\.packed\*.*"
    ; Pi 的系统提示会引用本地文档与示例，保留正文，跳过独立 CLI 和文档截图。
    SetOutPath "$R0\new\@earendil-works"
    File /r ${SKIP_DEV} /x bundle /x exy.png /x interactive-mode.png /x doom-extension.png /x tree-view.png "${MODULES}\@earendil-works\*.*"
    SetOutPath "$INSTDIR\app"
    ${If} ${FileExists} "$R1\@earendil-works\pi-coding-agent\package.json"
    ${AndIf} ${FileExists} "$INSTDIR\Uninstall-PiLite.exe"
        ClearErrors
        Rename "$R1" "$R0\old"
        ${If} ${Errors}
            RMDir /r "$R0\new"
            RMDir "$R0"
            Abort "无法替换运行依赖，请退出 PiLite 后重试。"
        ${EndIf}
    ${EndIf}
    ClearErrors
    Rename "$R0\new" "$R1"
    ${If} ${Errors}
        Rename "$R0\old" "$R1"
        RMDir /r "$R0\new"
        RMDir "$R0"
        Abort "无法安装运行依赖，请检查安装目录。"
    ${EndIf}
    RMDir /r "$R0\old"
    RMDir "$R0"
    ; 旧版升级时移除曾随终端组件安装的调试符号。
    Delete "$INSTDIR\app\Microsoft.Terminal.Control.pdb"
    File "assets\PiDesktop.ico"
    WriteUninstaller "$INSTDIR\Uninstall-PiLite.exe"
!ifndef PORTABLE_TEST
    ${If} $PreviousDir == ""
        CreateShortcut "$SMPROGRAMS\PiLite.lnk" "$INSTDIR\app\PiLite.exe"
        CreateShortcut "$DESKTOP\PiLite.lnk" "$INSTDIR\app\PiLite.exe" "" "$INSTDIR\app\PiDesktop.ico" 0
    ${Else}
        ; 升级只通知 Shell 刷新图标，保留用户自定义的快捷方式。
        System::Call 'shell32::SHChangeNotify(i 0x2000, i 0x1005, w "$INSTDIR\app\PiLite.exe", p 0)'
        System::Call 'shell32::SHChangeNotify(i 0x2000, i 0x1005, w "$INSTDIR\app\PiDesktop.ico", p 0)'
        ${If} ${FileExists} "$DESKTOP\PiLite.lnk"
            System::Call 'shell32::SHChangeNotify(i 0x2000, i 0x1005, w "$DESKTOP\PiLite.lnk", p 0)'
        ${EndIf}
    ${EndIf}
    WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayName" "PiLite"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayVersion" "${VERSION}"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayIcon" "$INSTDIR\app\PiLite.exe"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "InstallLocation" "$INSTDIR"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "UninstallString" '"$INSTDIR\Uninstall-PiLite.exe"'
    WriteRegStr HKCU "${UNINSTALL_KEY}" "QuietUninstallString" '"$INSTDIR\Uninstall-PiLite.exe" /S'
    WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoModify" 1
    WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoRepair" 1
!endif
SectionEnd

Section "Uninstall"
    ; 不清理用户的项目、Pi 和 Codex 会话或 PiLite 设置。
    ${If} ${FileExists} "$INSTDIR\app\PiLite.exe"
        ClearErrors
        Delete "$INSTDIR\app\PiLite.exe"
        ${If} ${Errors}
            MessageBox MB_ICONSTOP "请先退出 PiLite，再重新卸载。若已收进系统托盘，请右键点击图标并选择「退出 PiLite」。" /SD IDOK
            Abort
        ${EndIf}
        RMDir /r "$INSTDIR\app"
    ${EndIf}
!ifndef PORTABLE_TEST
    ReadRegStr $0 HKCU "${UNINSTALL_KEY}" "InstallLocation"
    ${If} $0 == $INSTDIR
        Delete "$SMPROGRAMS\PiLite.lnk"
        Delete "$DESKTOP\PiLite.lnk"
        DeleteRegKey HKCU "${UNINSTALL_KEY}"
    ${EndIf}
!endif
    Delete "$INSTDIR\Uninstall-PiLite.exe"
    RMDir "$INSTDIR"
SectionEnd
