; OneClash offline installer. NSIS uses a native x86 wizard to select the
; already-built x64 or ARM64 desktop payload. No .NET bootstrap is needed.
Unicode true
RequestExecutionLevel user
ManifestDPIAware true
ManifestSupportedOS all
CRCCheck force
SetOverwrite on
!ifdef QA_HOME
    SetCompressor zlib
!else
    ; Cover the common managed runtime as well as the shared engine and
    ; offline databases. Both installed applications remain self-contained.
    SetCompressor /SOLID lzma
    SetCompressorDictSize 72
!endif

!include MUI2.nsh
!include FileFunc.nsh
!include WordFunc.nsh
!include x64.nsh
!include WinVer.nsh
!include "${INDEX}"

Name "OneClash"
OutFile "${OUTPUT}"
Caption "OneClash ${VERSION} 安装向导"
BrandingText "OneClash   ·   ${VERSION}   /   ${ARCH}"
VIProductVersion "${VERSION}.0"
VIAddVersionKey /LANG=2052 "FileVersion" "${VERSION}.0"
VIAddVersionKey /LANG=2052 "ProductVersion" "${VERSION}"
VIAddVersionKey /LANG=2052 "CompanyName" "OneClash"
VIAddVersionKey /LANG=2052 "ProductName" "OneClash"
VIAddVersionKey /LANG=2052 "FileDescription" "OneClash · Windows ${ARCH} 安装程序"
VIAddVersionKey /LANG=2052 "LegalCopyright" "OneClash"

!define MUI_ICON "${ART}\OneClash.ico"
!define MUI_UNICON "${ART}\Idle.ico"
!define MUI_WELCOMEFINISHPAGE_BITMAP "${ART}\panel.bmp"
!define MUI_WELCOMEFINISHPAGE_BITMAP_STRETCH "AspectFitHeight"
!define MUI_UNWELCOMEFINISHPAGE_BITMAP "${ART}\panel.bmp"
!define MUI_HEADERIMAGE
!define MUI_HEADERIMAGE_RIGHT
!define MUI_HEADERIMAGE_BITMAP "${ART}\header.bmp"
!define MUI_HEADERIMAGE_BITMAP_STRETCH "AspectFitHeight"
!define MUI_HEADERIMAGE_UNBITMAP "${ART}\header.bmp"
!define MUI_TEXTCOLOR "153F44"
!define MUI_BGCOLOR "FFFFFF"
!define MUI_INSTFILESPAGE_COLORS "153F44 F1FBF9"
!define MUI_WELCOMEPAGE_TITLE "安装 OneClash"
!define MUI_WELCOMEPAGE_TEXT "Windows ${ARCH}   ·   ${VERSION}$\r$\n$\r$\n安装包已包含运行库和 Mihomo 内核，无需额外下载。$\r$\n$\r$\n只为当前 Windows 账户安装。升级时保留订阅、规则和偏好设置。$\r$\n$\r$\n如果 OneClash 正在运行，请先右键托盘图标并选择「退出」。$\r$\n$\r$\n安装位置$\r$\n$INSTDIR"
!insertmacro MUI_PAGE_WELCOME
!define MUI_PAGE_HEADER_TEXT "正在安装 OneClash"
!define MUI_PAGE_HEADER_SUBTEXT "请稍候，正在准备应用和运行库。"
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_TITLE "安装完成"
!define MUI_FINISHPAGE_TEXT "可以从开始菜单打开 OneClash。$\r$\n$\r$\n安装包可以移动或删除。请保留安装目录内的文件。"
!define MUI_FINISHPAGE_RUN
!define MUI_FINISHPAGE_RUN_FUNCTION Launch
!define MUI_FINISHPAGE_RUN_TEXT "立即打开 OneClash"
!define MUI_FINISHPAGE_SHOWREADME
!define MUI_FINISHPAGE_SHOWREADME_TEXT "创建桌面快捷方式"
!define MUI_FINISHPAGE_SHOWREADME_FUNCTION DesktopShortcut
!define MUI_FINISHPAGE_SHOWREADME_NOTCHECKED
!insertmacro MUI_PAGE_FINISH
!define MUI_UNCONFIRMPAGE_TEXT_TOP "将移除 OneClash 程序和快捷方式，保留当前账户的订阅、规则及设置。请先从托盘退出 OneClash。"
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"

!define UNINSTALL "Software\Microsoft\Windows\CurrentVersion\Uninstall\OneClash"
!define RUN "Software\Microsoft\Windows\CurrentVersion\Run"
!define URI "Software\Classes\oneclash"
!ifdef QA_HOME
    !define HOME "${QA_HOME}"
    !define MENU "${QA_HOME}-links"
    !define DESK "${QA_HOME}-desktop"
!else
    !define HOME "$LOCALAPPDATA\Programs\OneClash"
    !define MENU "$SMPROGRAMS"
    !define DESK "$DESKTOP"
!endif
InstallDir "${HOME}"
Var Gate
Var Stage
Var Previous
Var Params
Var Mode
Var Err
Var Resume
Var Approved

; Never accept /D=, user-entered destinations or a redirected application tree.
!macro NoLink path
    System::Call 'kernel32::GetFileAttributesW(w "${path}")i.r8'
    ${If} $8 != -1
        IntOp $9 $8 & 0x400
        ${If} $9 != 0
            SetErrorLevel 41
            MessageBox MB_ICONSTOP "安装目录中存在重定向文件或文件夹。为保护已有数据，操作已停止。" /SD IDOK
            Abort
        ${EndIf}
    ${EndIf}
!macroend

!macro LockSetup
    System::Call 'kernel32::CreateMutexW(p 0,i 0,w "Local\OneClash.Setup.v1")p.r0 ?e'
    Pop $1
    ${If} $0 = 0
    ${OrIf} $1 = 183
        SetErrorLevel 42
        MessageBox MB_ICONINFORMATION "另一个 OneClash 安装程序正在运行，请稍后重试。" /SD IDOK
        Abort
    ${EndIf}
    StrCpy $Gate $0
    SetShellVarContext current
    SetRegView 64
    StrCpy $INSTDIR "${HOME}"
    !ifndef QA_HOME
        !insertmacro NoLink "$LOCALAPPDATA\Programs"
    !endif
    !insertmacro NoLink "$INSTDIR"
    !insertmacro CheckTree "$INSTDIR\app"
!macroend

Function .onInit
    ${GetParameters} $Params
    StrCpy $Mode "install"
    StrCpy $Resume "show"
    StrCpy $Approved 0
    ${If} $Params == "--verify-setup"
        SetSilent silent
        StrCpy $Mode "verify"
    ${Else}
        StrCpy $0 $Params 15
        ${If} $0 == "--apply-update "
            SetSilent silent
            StrCpy $Mode "update"
        ${EndIf}
    ${EndIf}
    ${IfNot} ${AtLeastWin10}
        MessageBox MB_ICONSTOP "OneClash 需要 Windows 10 或更高版本。" /SD IDOK
        SetErrorLevel 43
        Abort
    ${EndIf}
    !if "${ARCH}" == "ARM64"
        ${IfNot} ${IsNativeARM64}
            MessageBox MB_ICONSTOP "此安装包适用于 Windows ARM64。请为这台电脑下载 x64 安装包。" /SD IDOK
            SetErrorLevel 44
            Abort
        ${EndIf}
    !else
        ${IfNot} ${IsNativeAMD64}
            MessageBox MB_ICONSTOP "此安装包适用于 Windows x64。使用 ARM 处理器的电脑请选择 ARM64 安装包。" /SD IDOK
            SetErrorLevel 44
            Abort
        ${EndIf}
    !endif
    ${If} $Mode == "verify"
        InitPluginsDir
        StrCpy $INSTDIR "$PLUGINSDIR\verify"
        Return
    ${EndIf}
    !insertmacro LockSetup
    ${If} ${FileExists} "$INSTDIR\app\*.*"
        ${IfNot} ${FileExists} "$INSTDIR\app\OneClash.install"
            MessageBox MB_ICONSTOP "安装位置已有其他文件，未覆盖。请检查 $INSTDIR\app。" /SD IDOK
            SetErrorLevel 46
            Abort
        ${EndIf}
        FileOpen $0 "$INSTDIR\app\OneClash.install" r
        FileRead $0 $1
        FileClose $0
        ${VersionCompare} "$1" "${VERSION}" $2
        ${If} $2 = 1
            MessageBox MB_ICONINFORMATION "电脑上已有更新的 OneClash 版本，已取消安装。" /SD IDOK
            SetErrorLevel 47
            Abort
        ${EndIf}
    ${EndIf}
FunctionEnd

Function Unlock
    ${If} $Gate != ""
        System::Call 'kernel32::CloseHandle(p $Gate)'
        StrCpy $Gate ""
    ${EndIf}
FunctionEnd

Function Launch
    Call Unlock
    SetOutPath "$INSTDIR\app"
    !ifndef QA_HOME
        ClearErrors
        ${If} $Mode == "update"
            Exec '"$INSTDIR\app\OneClash.exe" --updated $Resume'
        ${Else}
            Exec '"$INSTDIR\app\OneClash.exe"'
        ${EndIf}
        ${If} ${Errors}
            MessageBox MB_ICONEXCLAMATION "OneClash 已安装，但未能打开。请从开始菜单重试。"
        ${EndIf}
    !else
        FileOpen $0 "$INSTDIR\qa-launch" w
        FileWrite $0 "$Resume"
        FileClose $0
    !endif
FunctionEnd

Function DesktopShortcut
    SetOutPath "$INSTDIR\app"
    ClearErrors
    CreateShortcut "${DESK}\OneClash.lnk" "$INSTDIR\app\OneClash.exe"
    !ifndef QA_HOME
        ${IfNot} ${Errors}
            WriteRegDWORD HKCU "${UNINSTALL}" "DesktopShortcut" 1
        ${EndIf}
    !endif
FunctionEnd

Section "OneClash" SEC_APP
    StrCpy $Previous ""
    StrCpy $Err "无法写入安装目录，请检查可用空间及目录权限。"
    SetOutPath "$INSTDIR"
    ClearErrors
    GetTempFileName $Stage "$INSTDIR"
    IfErrors fail
    Delete "$Stage"
    CreateDirectory "$Stage"
    IfErrors fail
    !insertmacro NoLink "$Stage"
    SetOutPath "$Stage"
    DetailPrint "正在展开程序和运行库…"
    SetDetailsPrint none
    ClearErrors
    !insertmacro WritePayload
    File /oname=LICENSE-NSIS.txt "..\..\vendor\LICENSE-NSIS.txt"
    IfErrors failedStage
    WriteUninstaller "$Stage\Uninstall.exe"
    IfErrors failedStage
    SetDetailsPrint both
    DetailPrint "正在检查运行库和虚拟网卡组件…"
    StrCpy $Err "程序自检失败。请检查系统组件和可用空间，或重新下载安装包。"
    ClearErrors
    ExecWait '"$Stage\OneClash.exe" --setup-verify' $0
    IfErrors failedStage
    ${If} $0 != 0
        StrCpy $Err "内核或更新组件自检失败（$0），未替换当前程序。"
        Goto failedStage
    ${EndIf}
    DetailPrint "正在检查主窗口…"
    ClearErrors
    ExecWait '"$Stage\OneClash.exe" --check-startup' $0
    IfErrors failedStage
    ${If} $0 != 0
        StrCpy $Err "Windows 桌面组件自检失败（$0）。请检查系统版本及图形组件。"
        Goto failedStage
    ${EndIf}
    ${If} $Mode == "verify"
        ${If} ${FileExists} "$EXEDIR\OneClash-update.json"
            ClearErrors
            ExecWait '"$Stage\OneClash.exe" --check-feed "$EXEDIR\OneClash-update.json"' $0
            IfErrors failedStage
            ${If} $0 != 0
                Goto failedStage
            ${EndIf}
        ${EndIf}
        SetOutPath "$INSTDIR"
        !insertmacro RemovePayload "$Stage"
        SetErrorLevel 0
        Goto done
    ${EndIf}
    ${If} $Mode == "update"
        StrCpy $Err "无法验证更新程序或原版仍在运行，已取消安装。"
        ClearErrors
        ExecWait '"$Stage\OneClash.exe" --setup-update "$EXEPATH" $Params' $0
        IfErrors failedStage
        ${If} $0 = 10
            StrCpy $Resume "resume"
        ${ElseIf} $0 != 0
            Goto failedStage
        ${EndIf}
        StrCpy $Approved 1
    ${EndIf}
    StrCpy $Err "OneClash 仍在运行。请先右键托盘图标，选择「退出」，再安装。"
    checkIdle:
        !ifndef QA_HOME
            ClearErrors
            ExecWait '"$Stage\OneClash.exe" --setup-idle' $0
            IfErrors failedStage
        !else
            StrCpy $0 0
            IfFileExists "$INSTDIR\qa-busy" 0 +2
                StrCpy $0 30
        !endif
        ${If} $0 != 0
            MessageBox MB_ICONINFORMATION|MB_RETRYCANCEL "$Err" /SD IDCANCEL IDRETRY checkIdle
            StrCpy $Err ""
            Goto failedStage
        ${EndIf}
    DetailPrint "正在切换到 ${VERSION}…"
    StrCpy $Err "文件被占用，无法切换版本。请退出 OneClash 后重试。"
    SetOutPath "$INSTDIR"
    ${If} ${FileExists} "$INSTDIR\app\OneClash.install"
        ClearErrors
        Rename "$INSTDIR\app" "$Stage.previous"
        IfErrors failedStage
        StrCpy $Previous "$Stage.previous"
    ${EndIf}
    ClearErrors
    Rename "$Stage" "$INSTDIR\app"
    IfErrors restore
    ; Repeat the window probe after moving the entire folder. A failed
    ; launch restores the previous directory, never a partial set of DLLs.
    StrCpy $Err "新版本未通过启动检查，已取消安装。"
    ClearErrors
    ExecWait '"$INSTDIR\app\OneClash.exe" --check-startup' $0
    IfErrors rollback
    !ifdef QA_HOME
        IfFileExists "$INSTDIR\qa-fail" rollback
    !endif
    ${If} $0 != 0
        Goto rollback
    ${EndIf}
    DetailPrint "正在添加开始菜单和卸载选项…"
    SetOutPath "$INSTDIR\app"
    !ifndef QA_HOME
        ClearErrors
        WriteRegStr HKCU "${UNINSTALL}" "DisplayName" "OneClash"
        WriteRegStr HKCU "${UNINSTALL}" "DisplayVersion" "${VERSION}"
        WriteRegStr HKCU "${UNINSTALL}" "Publisher" "OneClash"
        WriteRegStr HKCU "${UNINSTALL}" "DisplayIcon" "$INSTDIR\app\OneClash.exe,0"
        WriteRegStr HKCU "${UNINSTALL}" "InstallLocation" "$INSTDIR\app"
        WriteRegStr HKCU "${UNINSTALL}" "URLInfoAbout" "https://github.com/GuyueHermit/OneClash"
        WriteRegStr HKCU "${UNINSTALL}" "UninstallString" '"$INSTDIR\app\Uninstall.exe"'
        WriteRegStr HKCU "${UNINSTALL}" "QuietUninstallString" '"$INSTDIR\app\Uninstall.exe" /S'
        WriteRegDWORD HKCU "${UNINSTALL}" "NoModify" 1
        WriteRegDWORD HKCU "${UNINSTALL}" "NoRepair" 1
        WriteRegDWORD HKCU "${UNINSTALL}" "EstimatedSize" ${INSTALLED_KB}
        ExecWait '"$INSTDIR\app\OneClash.exe" --setup-register' $0
        ${If} $0 != 0
            DetailPrint "请在设置中检查开机启动和网页一键导入。"
        ${EndIf}
    !else
        CreateDirectory "${MENU}"
        CreateDirectory "${DESK}"
        Call DesktopShortcut
    !endif
    CreateShortcut "${MENU}\OneClash.lnk" "$INSTDIR\app\OneClash.exe"
    ${If} $Previous != ""
        !insertmacro RemovePayload "$Previous"
    ${EndIf}
    SetErrorLevel 0
    ${If} $Mode == "update"
        Call Launch
    ${EndIf}
    Goto done

    rollback:
        ClearErrors
        Rename "$INSTDIR\app" "$Stage"
        IfErrors retained
    restore:
        ${If} $Previous != ""
            ClearErrors
            Rename "$Previous" "$INSTDIR\app"
            IfErrors retained
        ${EndIf}
    failedStage:
        SetOutPath "$INSTDIR"
        !insertmacro RemovePayload "$Stage"
        Goto fail
    retained:
        StrCpy $Err "程序文件仍被占用，请关闭程序后重试。原文件备份位于 $Previous。"
    fail:
        SetErrorLevel 51
        ${If} $Approved = 1
            ; The old UI has exited and can no longer report a rollback.
            MessageBox MB_ICONSTOP "更新未能完成。请重新运行安装包。$\r$\n$Err"
        ${ElseIf} $Err != ""
            MessageBox MB_ICONSTOP "$Err" /SD IDOK
        ${EndIf}
        Abort
    done:
SectionEnd

Function un.onInit
    !insertmacro LockSetup
    ${IfNot} ${FileExists} "$INSTDIR\app\OneClash.install"
        SetErrorLevel 52
        Abort
    ${EndIf}
FunctionEnd

Section "Uninstall"
    SetOutPath "$INSTDIR"
    !ifndef QA_HOME
    unIdle:
        ClearErrors
        ExecWait '"$INSTDIR\app\OneClash.exe" --setup-idle' $0
        ; Uninstallation is also allowed when the app itself is missing/broken.
        ${IfNot} ${Errors}
        ${AndIf} $0 = 30
            MessageBox MB_ICONINFORMATION|MB_RETRYCANCEL "请先从托盘退出 OneClash。" /SD IDCANCEL IDRETRY unIdle
            SetErrorLevel 53
            Abort
        ${EndIf}
        IfSilent skipService
        ClearErrors
        ExecWait '"$INSTDIR\app\OneClash.exe" --setup-has-tun' $0
        IfErrors skipService
        ${If} $0 = 0
            MessageBox MB_ICONQUESTION|MB_YESNOCANCEL "一起移除当前账户的虚拟网卡服务吗？此操作需要管理员授权。选择「否」可为下次安装保留服务。" IDNO skipService IDCANCEL cancelRemoval
            ClearErrors
            ExecWait '"$INSTDIR\app\OneClash.exe" --setup-remove-tun' $0
            IfErrors cancelRemoval
            ${If} $0 != 0
                MessageBox MB_ICONEXCLAMATION "服务未能移除，已保留 OneClash。"
                Goto cancelRemoval
            ${EndIf}
        ${EndIf}
    skipService:
        ; Silent, retained service and broken UI paths leave SCM, its worker
        ; and protected DNS recovery journal together under Program Files.
        ; Only the elevated worker can verify ownership and delete that data.
        ReadRegStr $0 HKCU "${RUN}" "OneClash"
        ${If} $0 == '"$INSTDIR\app\OneClash.exe" --startup'
        ${OrIf} $0 == '"$INSTDIR\app\OneClash.exe" --startup --silent'
            DeleteRegValue HKCU "${RUN}" "OneClash"
        ${EndIf}
        ReadRegStr $0 HKCU "${URI}\shell\open\command" ""
        ReadRegStr $1 HKCU "${URI}" ""
        ${If} $0 == '"$INSTDIR\app\OneClash.exe" --uri "%1"'
        ${AndIf} $1 == "OneClash Subscription"
            DeleteRegKey HKCU "${URI}"
        ${EndIf}
        ReadRegDWORD $0 HKCU "${UNINSTALL}" "DesktopShortcut"
        ${If} $0 = 1
            Delete "${DESK}\OneClash.lnk"
        ${EndIf}
        DeleteRegKey HKCU "${UNINSTALL}"
        Goto removeFiles
    cancelRemoval:
        SetErrorLevel 54
        Abort
    removeFiles:
    !endif
    Delete "${MENU}\OneClash.lnk"
    !ifdef QA_HOME
        Delete "${DESK}\OneClash.lnk"
    !endif
    !insertmacro RemovePayload "$INSTDIR\app"
    SetOutPath "$TEMP"
    RMDir "$INSTDIR"
SectionEnd
