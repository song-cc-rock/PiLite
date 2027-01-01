; 重装和升级沿用原目录，不进入先卸载的向导分支。
!define MUI_CUSTOMFUNCTION_GUIINIT PiLiteInstallMode
!define MUI_CUSTOMFUNCTION_UNGUIINIT ":.PiLiteUninstallMode"
!define MUI_UNCONFIRMPAGE_TEXT_TOP "勾选下方选项会永久删除 PiLite 对话、独立工作区、临时文件和配置。取消勾选即可保留。$\r$\nKeep your data by clearing the checkbox below."

Var PiLitePassive

!macro NSIS_HOOK_PREFINISHPAGE
  Function PiLiteInstallMode
    StrCpy $PiLitePassive $PassiveMode
    Call GetPreviousInstallLocation
    ${If} "$PreviousInstallDir" == "$INSTDIR"
    ${AndIf} "$PreviousInstallDir" != ""
      StrCpy $UpdateMode 1
      StrCpy $PassiveMode 1
    ${EndIf}
  FunctionEnd
!macroend

!macro NSIS_HOOK_PREINSTALL
  ; 仅在选页时跳过维护向导，仍由用户确认是否关闭运行中的程序。
  IfSilent +2
  StrCpy $PassiveMode $PiLitePassive
!macroend

!macro NSIS_HOOK_POSTINSTALL
  ; 静默安装也要登记界面语言，否则卸载时会先弹出语言选择框。
  WriteRegStr HKCU "${MANUPRODUCTKEY}" "Installer Language" "$LANGUAGE"
  ; 原地升级会保留快捷方式，通知 Explorer 重新读取 EXE 中的图标。
  ; SHCNE_UPDATEITEM | SHCNF_PATHW，仅刷新本应用，不重建用户移除的快捷方式。
  System::Call 'shell32::SHChangeNotify(i 0x00002000, i 0x0005, w "$INSTDIR\${MAINBINARYNAME}.exe", p 0)'
  ${If} ${FileExists} "$DESKTOP\${PRODUCTNAME}.lnk"
    System::Call 'shell32::SHChangeNotify(i 0x00002000, i 0x0005, w "$DESKTOP\${PRODUCTNAME}.lnk", p 0)'
  ${EndIf}
  ${If} ${FileExists} "$SMPROGRAMS\${PRODUCTNAME}.lnk"
    System::Call 'shell32::SHChangeNotify(i 0x00002000, i 0x0005, w "$SMPROGRAMS\${PRODUCTNAME}.lnk", p 0)'
  ${EndIf}
!macroend

!macro NSIS_HOOK_PREUNINSTALL
  ; 复选框变量在 Tauri 的确认页中定义，GUI 初始化通过全局标签预选一次。
  Goto PiLiteUninstall
  .PiLiteUninstallMode:
    ${If} $PassiveMode != 1
    ${AndIf} $UpdateMode != 1
      StrCpy $DeleteAppDataCheckboxState 1
    ${EndIf}
    Return

  PiLiteUninstall:
  ${If} $DeleteAppDataCheckboxState = 1
  ${AndIf} $UpdateMode != 1
    !insertmacro CheckIfAppIsRunning "$INSTDIR\${MAINBINARYNAME}.exe" "${PRODUCTNAME}"
    InitPluginsDir
    File "/oname=$PLUGINSDIR\cleanup.cjs" "${TAURIDIR}\cleanup.cjs"
    nsExec::ExecToLog '"$INSTDIR\runtime\node.exe" "$PLUGINSDIR\cleanup.cjs" "$APPDATA\${BUNDLEID}"'
    Pop $0
    ${If} $0 != 0
      MessageBox MB_ICONSTOP "未能清理全部对话数据。请检查目录与权限后重试。" /SD IDOK
      SetErrorLevel 1
      Abort
    ${EndIf}
  ${EndIf}
!macroend

!macro NSIS_HOOK_POSTUNINSTALL
  ${If} $DeleteAppDataCheckboxState = 1
  ${AndIf} $UpdateMode != 1
    ; 旧版和安装程序也可能使用此目录，只移除本版本的两个配置文件。
    Delete "$LOCALAPPDATA\PiLite\settings.json"
    Delete "$LOCALAPPDATA\PiLite\projects.json"
    RMDir "$LOCALAPPDATA\PiLite"
    System::Call 'advapi32::CredDeleteW(w "settings-v1.${BUNDLEID}", i 1, i 0)'
  ${EndIf}
!macroend
