; Screen Recorder NSIS installer.
; Modern Unicode installer (EN + KO + zh-CN), self-contained .NET 10 + bundled FFmpeg.
; Replaces the legacy Visual Studio Deployment (.vdproj) MSI.
;
; The AUTO_INSTALL / AUTO_UNINSTALL blocks are regenerated from publish\x64 by
; update-setup-nsi.ps1; do not hand-edit between the markers.
;
; Command line:
;   /S        silent (winget): installs without a window and does NOT start the app.
;   /UPDATE   the app updating itself: waits for the app to exit, shows nothing but the
;             progress page, and starts the app again when done. (With /S: no window at all.)

Unicode true

!ifndef PRODUCT_VERSION
  !define PRODUCT_VERSION "2.0.0.0"
!endif

!define PRODUCT_NAME "ScreenRecorder"            ; ARP DisplayName — matches the old MSI for winget correlation
!define PRODUCT_DISPLAY "Screen Recorder"
!define PRODUCT_PUBLISHER "kimhwan"              ; ARP Publisher — matches the old MSI / winget Publisher
!define PRODUCT_WEB_SITE "https://github.com/akon47/ScreenRecorder"
!define PRODUCT_EXE "ScreenRecorder.exe"
!define PRODUCT_DIR_REGKEY "Software\Microsoft\Windows\CurrentVersion\App Paths\${PRODUCT_EXE}"
!define PRODUCT_UNINST_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\${PRODUCT_NAME}"
!define PRODUCT_UNINST_ROOT_KEY "HKLM"

; Old MSI (winget 1.1.x and earlier) — removed on install so winget's ARP correlation moves cleanly to NSIS.
!define LEGACY_MSI_PRODUCTCODE "{EF13AAC9-A649-43B9-9215-11278B23B107}"

; The running app, as App.xaml.cs names it: the mutex exists while an instance runs, and
; setting the event asks that instance to quit (it finalizes a recording first).
!define APP_MUTEX "${PRODUCT_NAME}"
!define APP_QUIT_EVENT "${PRODUCT_NAME}.Quit"

!include "MUI2.nsh"
!include "x64.nsh"
!include "WordFunc.nsh"
!insertmacro VersionCompare
!include "FileFunc.nsh"
!include "LogicLib.nsh"

!define MUI_ABORTWARNING
!define MUI_ICON "..\ScreenRecorder\icon.ico"
!define MUI_UNICON "..\ScreenRecorder\icon.ico"

; In update mode only the progress page is shown.
!define MUI_PAGE_CUSTOMFUNCTION_PRE SkipPageInUpdateMode
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES
!define MUI_PAGE_CUSTOMFUNCTION_PRE SkipPageInUpdateMode
!define MUI_FINISHPAGE_RUN
!define MUI_FINISHPAGE_RUN_FUNCTION LaunchApp
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_INSTFILES

; English first = default language for winget/silent installs.
!insertmacro MUI_LANGUAGE "English"
!insertmacro MUI_LANGUAGE "Korean"
!insertmacro MUI_LANGUAGE "SimpChinese"

LangString Requires64Bit ${LANG_ENGLISH} "This application requires a 64-bit version of Windows."
LangString Requires64Bit ${LANG_KOREAN} "이 프로그램을 실행하려면 64비트 Windows가 필요합니다."
LangString Requires64Bit ${LANG_SIMPCHINESE} "此应用程序需要 64 位 Windows 系统。"

LangString RemovingLegacyMSI ${LANG_ENGLISH} "Removing previous (MSI) installation..."
LangString RemovingLegacyMSI ${LANG_KOREAN} "이전에 설치한 MSI 버전을 제거하는 중..."
LangString RemovingLegacyMSI ${LANG_SIMPCHINESE} "正在卸载旧版本（MSI）…"

LangString RemovingPrevious ${LANG_ENGLISH} "Removing previous version..."
LangString RemovingPrevious ${LANG_KOREAN} "이전 버전을 제거하는 중..."
LangString RemovingPrevious ${LANG_SIMPCHINESE} "正在卸载旧版本…"

LangString un.ConfirmRemoval ${LANG_ENGLISH} "Uninstall ${PRODUCT_DISPLAY}?"
LangString un.ConfirmRemoval ${LANG_KOREAN} "${PRODUCT_DISPLAY}를 제거하시겠습니까?"
LangString un.ConfirmRemoval ${LANG_SIMPCHINESE} "确定要卸载 ${PRODUCT_DISPLAY} 吗？"

!define UNINSTALL_LINK_EN "Uninstall"
!define UNINSTALL_LINK_KO "제거"
!define UNINSTALL_LINK_ZH "卸载"
LangString UninstallLink ${LANG_ENGLISH} "${UNINSTALL_LINK_EN}"
LangString UninstallLink ${LANG_KOREAN} "${UNINSTALL_LINK_KO}"
LangString UninstallLink ${LANG_SIMPCHINESE} "${UNINSTALL_LINK_ZH}"

!ifndef OUT_FILE_NAME
  !define OUT_FILE_NAME "ScreenRecorder_Setup"
!endif

RequestExecutionLevel admin

!ifdef OUT_DIR
  OutFile "${OUT_DIR}\${OUT_FILE_NAME}.exe"
!else
  OutFile "${OUT_FILE_NAME}.exe"
!endif

Name "${PRODUCT_DISPLAY}"
InstallDir "$PROGRAMFILES64\${PRODUCT_PUBLISHER}\${PRODUCT_NAME}"
InstallDirRegKey HKLM "${PRODUCT_DIR_REGKEY}" ""
ShowInstDetails show
ShowUnInstDetails show
BrandingText "${PRODUCT_DISPLAY}"

VIProductVersion "${PRODUCT_VERSION}"
VIAddVersionKey "ProductName" "${PRODUCT_DISPLAY}"
VIAddVersionKey "ProductVersion" "${PRODUCT_VERSION}"
VIAddVersionKey "FileVersion" "${PRODUCT_VERSION}"
VIAddVersionKey "FileDescription" "${PRODUCT_DISPLAY} Setup"
VIAddVersionKey "LegalCopyright" "${PRODUCT_PUBLISHER}"

Var NeedUninstall
Var UpdateMode

; Closes a running instance: asks it to quit, gives it time to (a recording in progress is
; finalized, not cut off), then kills whatever is still there — a version that does not know
; the request, or one that hangs. Not "taskkill /T": that would also end programs the app
; merely started, like an Explorer window.
!macro DefineCloseRunningApp un
Function ${un}CloseRunningApp
  StrCpy $R1 0                                   ; 1 = someone is on the way out: wait
  ${If} $UpdateMode == 1
    StrCpy $R1 1                                 ; the app started this installer and is exiting
  ${EndIf}

  System::Call 'kernel32::OpenEventW(i 0x0002, i 0, w "${APP_QUIT_EVENT}") p .r0'
  IntPtrCmp $0 0 ${un}no_event
    System::Call 'kernel32::SetEvent(p r0)'
    System::Call 'kernel32::CloseHandle(p r0)'
    StrCpy $R1 1
  ${un}no_event:

  ${If} $R1 == 1
    StrCpy $R0 0
    ${un}wait_loop:
      ; Gone = the mutex cannot be found. (Access denied = it is there, under another account.)
      System::Call 'kernel32::OpenMutexW(i 0x00100000, i 0, w "${APP_MUTEX}") p .r0 ?e'
      Pop $1
      IntPtrCmp $0 0 0 ${un}still_running ${un}still_running
        IntCmp $1 5 ${un}keep_waiting ${un}wait_done ${un}wait_done
      ${un}still_running:
        System::Call 'kernel32::CloseHandle(p r0)'
      ${un}keep_waiting:
        Sleep 250
        IntOp $R0 $R0 + 1
        IntCmp $R0 60 ${un}wait_done ${un}wait_loop ${un}wait_done   ; 15 s at most
    ${un}wait_done:
  ${EndIf}

  nsExec::Exec '"$SYSDIR\taskkill.exe" /F /IM ${PRODUCT_EXE}'
  Pop $0
  Sleep 500
FunctionEnd
!macroend
!insertmacro DefineCloseRunningApp ""
!insertmacro DefineCloseRunningApp "un."

Function SkipPageInUpdateMode
  ${If} $UpdateMode == 1
    Abort
  ${EndIf}
FunctionEnd

; Starts the app as the logged-on user. The installer runs with administrator rights, and a
; program it starts directly would run with them too; Explorer hands the request on to the
; shell that is already running.
Function LaunchApp
  Exec '"$WINDIR\explorer.exe" "$INSTDIR\${PRODUCT_EXE}"'
FunctionEnd

Function .onInstSuccess
  ${If} $UpdateMode == 1
    Call LaunchApp
  ${EndIf}
FunctionEnd

Function .onInit
  ${IfNot} ${RunningX64}
    MessageBox MB_OK "$(Requires64Bit)"
    Quit
  ${EndIf}
  SetRegView 64

  StrCpy $UpdateMode 0
  ${GetParameters} $R9
  ClearErrors
  ${GetOptions} $R9 "/UPDATE" $R8
  ${IfNot} ${Errors}
    StrCpy $UpdateMode 1
  ${EndIf}

  Call CloseRunningApp

  ; Remove the legacy MSI install so winget's correlation moves to the NSIS ARP entry (no duplicate).
  ReadRegStr $0 HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\${LEGACY_MSI_PRODUCTCODE}" "UninstallString"
  ${If} $0 != ""
    DetailPrint "$(RemovingLegacyMSI)"
    ExecWait 'msiexec /x ${LEGACY_MSI_PRODUCTCODE} /qn /norestart'
  ${EndIf}

  ; Previous NSIS install → uninstall it first for a clean upgrade (file list is regenerated each version).
  StrCpy $NeedUninstall 0
  ReadRegStr $0 ${PRODUCT_UNINST_ROOT_KEY} "${PRODUCT_UNINST_KEY}" "UninstallString"
  StrCmp $0 "" done
  StrCpy $NeedUninstall 1
done:
FunctionEnd

Section "CoreComponents" SEC01
  ${If} $UpdateMode == 1
    SetAutoClose true
    SetDetailsView hide
  ${EndIf}

  ${If} $NeedUninstall == 1
    DetailPrint "$(RemovingPrevious)"
    ReadRegStr $0 ${PRODUCT_UNINST_ROOT_KEY} "${PRODUCT_UNINST_KEY}" "UninstallString"
    ExecWait '"$0" /S _?=$INSTDIR'
  ${EndIf}

  SetOutPath "$INSTDIR"
  SetOverwrite on
  File "..\publish\x64\${PRODUCT_EXE}"
  File "..\publish\x64\ScreenRecorder.dll"
  File "..\publish\x64\ScreenRecorder.Engine.dll"

  CreateDirectory "$SMPROGRAMS\${PRODUCT_DISPLAY}"
  CreateShortCut "$SMPROGRAMS\${PRODUCT_DISPLAY}\${PRODUCT_DISPLAY}.lnk" "$INSTDIR\${PRODUCT_EXE}"
  CreateShortCut "$DESKTOP\${PRODUCT_DISPLAY}.lnk" "$INSTDIR\${PRODUCT_EXE}"
SectionEnd

Section "Dependencies" SEC02
  SetOutPath "$INSTDIR"
  ; <AUTO_INSTALL_START>
  ; <AUTO_INSTALL_END>
SectionEnd

Section -AdditionalIcons
  CreateShortCut "$SMPROGRAMS\${PRODUCT_DISPLAY}\$(UninstallLink).lnk" "$INSTDIR\uninst.exe"
SectionEnd

Section -Post
  WriteUninstaller "$INSTDIR\uninst.exe"
  WriteRegStr HKLM "${PRODUCT_DIR_REGKEY}" "" "$INSTDIR\${PRODUCT_EXE}"
  WriteRegStr ${PRODUCT_UNINST_ROOT_KEY} "${PRODUCT_UNINST_KEY}" "DisplayName" "${PRODUCT_NAME}"
  WriteRegStr ${PRODUCT_UNINST_ROOT_KEY} "${PRODUCT_UNINST_KEY}" "UninstallString" "$INSTDIR\uninst.exe"
  WriteRegStr ${PRODUCT_UNINST_ROOT_KEY} "${PRODUCT_UNINST_KEY}" "QuietUninstallString" '"$INSTDIR\uninst.exe" /S'
  WriteRegStr ${PRODUCT_UNINST_ROOT_KEY} "${PRODUCT_UNINST_KEY}" "DisplayIcon" "$INSTDIR\${PRODUCT_EXE}"
  WriteRegStr ${PRODUCT_UNINST_ROOT_KEY} "${PRODUCT_UNINST_KEY}" "DisplayVersion" "${PRODUCT_VERSION}"
  WriteRegStr ${PRODUCT_UNINST_ROOT_KEY} "${PRODUCT_UNINST_KEY}" "URLInfoAbout" "${PRODUCT_WEB_SITE}"
  WriteRegStr ${PRODUCT_UNINST_ROOT_KEY} "${PRODUCT_UNINST_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr ${PRODUCT_UNINST_ROOT_KEY} "${PRODUCT_UNINST_KEY}" "Publisher" "${PRODUCT_PUBLISHER}"
  WriteRegDWORD ${PRODUCT_UNINST_ROOT_KEY} "${PRODUCT_UNINST_KEY}" "NoModify" 1
  WriteRegDWORD ${PRODUCT_UNINST_ROOT_KEY} "${PRODUCT_UNINST_KEY}" "NoRepair" 1

  ${GetSize} "$INSTDIR" "/S=0K" $0 $1 $2
  IntFmt $0 "0x%08X" $0
  WriteRegDWORD ${PRODUCT_UNINST_ROOT_KEY} "${PRODUCT_UNINST_KEY}" "EstimatedSize" "$0"
SectionEnd

Function un.onInit
  SetRegView 64
  StrCpy $UpdateMode 0
  IfSilent +3 0
  MessageBox MB_ICONQUESTION|MB_YESNO|MB_DEFBUTTON2 "$(un.ConfirmRemoval)" IDYES +2
  Abort
FunctionEnd

Section Uninstall
  Call un.CloseRunningApp

  ; <AUTO_UNINSTALL_START>
  Delete "$INSTDIR\uninst.exe"
  ; <AUTO_UNINSTALL_END>

  ; SEC01 core files (installed manually, so deleted manually).
  Delete "$INSTDIR\${PRODUCT_EXE}"
  Delete "$INSTDIR\ScreenRecorder.dll"
  Delete "$INSTDIR\ScreenRecorder.Engine.dll"

  ; Windows may use a different display language at uninstall time.
  Delete "$SMPROGRAMS\${PRODUCT_DISPLAY}\${UNINSTALL_LINK_EN}.lnk"
  Delete "$SMPROGRAMS\${PRODUCT_DISPLAY}\${UNINSTALL_LINK_KO}.lnk"
  Delete "$SMPROGRAMS\${PRODUCT_DISPLAY}\${UNINSTALL_LINK_ZH}.lnk"
  Delete "$SMPROGRAMS\${PRODUCT_DISPLAY}\${PRODUCT_DISPLAY}.lnk"
  Delete "$DESKTOP\${PRODUCT_DISPLAY}.lnk"
  RMDir "$SMPROGRAMS\${PRODUCT_DISPLAY}"
  RMDir "$INSTDIR"
  RMDir "$PROGRAMFILES64\${PRODUCT_PUBLISHER}"

  DeleteRegKey ${PRODUCT_UNINST_ROOT_KEY} "${PRODUCT_UNINST_KEY}"
  DeleteRegKey HKLM "${PRODUCT_DIR_REGKEY}"
  SetAutoClose true
SectionEnd
