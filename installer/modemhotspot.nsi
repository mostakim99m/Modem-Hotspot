; Modem Hotspot installer (all users; the app needs administrator rights)
Unicode true
SetCompressor /SOLID lzma
!include "MUI2.nsh"
!include "x64.nsh"

!define APP      "Modem Hotspot"
!ifndef VERSION
  !define VERSION "5.5"  ; the GitHub workflow passes /DVERSION=x.y.z
!endif
!define EXE      "ModemHotspot.exe"
!define UNKEY    "Software\Microsoft\Windows\CurrentVersion\Uninstall\ModemHotspot"

Name "${APP}"
OutFile "..\dist\ModemHotspot-Setup-${VERSION}.exe"
InstallDir "$PROGRAMFILES64\Modem Hotspot"
InstallDirRegKey HKLM "${UNKEY}" "InstallLocation"
RequestExecutionLevel admin
BrandingText "${APP} ${VERSION}"

!ifndef VIVERSION
  !define VIVERSION "${VERSION}.0.0"  ; four parts, as Windows wants them (the workflow passes it)
!endif
VIProductVersion "${VIVERSION}"
VIAddVersionKey "ProductName" "${APP}"
VIAddVersionKey "FileDescription" "${APP} Setup"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "LegalCopyright" "Developed by Mostakim Alam"
VIAddVersionKey "CompanyName" "Mostakim Alam"

!define MUI_ICON   "..\app.ico"
!define MUI_UNICON "..\app.ico"
!define MUI_ABORTWARNING
!define MUI_FINISHPAGE_RUN "$INSTDIR\${EXE}"
!define MUI_FINISHPAGE_RUN_TEXT "Start Modem Hotspot now"
!define MUI_FINISHPAGE_SHOWREADME ""
!define MUI_FINISHPAGE_SHOWREADME_TEXT "Create a desktop shortcut"
!define MUI_FINISHPAGE_SHOWREADME_FUNCTION DesktopShortcut

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

; Ask a running copy to turn the hotspot off and close, then make sure it is gone.
!macro CloseApp
  IfFileExists "$INSTDIR\${EXE}" 0 +2
    ExecWait '"$INSTDIR\${EXE}" --exit'
  nsExec::Exec 'taskkill /F /IM ${EXE}'
!macroend

Function .onInit
  ${IfNot} ${RunningX64}
    MessageBox MB_ICONSTOP "Modem Hotspot needs 64-bit Windows 10 or 11."
    Abort
  ${EndIf}
FunctionEnd

Section "Install"
  SetShellVarContext all
  !insertmacro CloseApp
  SetOutPath "$INSTDIR"
  File "..\dist\app\${EXE}"
  File "..\dist\app\WinDivert.dll"
  File "..\dist\app\WinDivert64.sys"
  File "..\dist\app\WinDivert-LICENSE.txt"
  WriteUninstaller "$INSTDIR\Uninstall Modem Hotspot.exe"
  CreateShortCut "$SMPROGRAMS\${APP}.lnk" "$INSTDIR\${EXE}"

  WriteRegStr HKLM "${UNKEY}" "DisplayName" "${APP}"
  WriteRegStr HKLM "${UNKEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKLM "${UNKEY}" "Publisher" "Mostakim Alam"
  WriteRegStr HKLM "${UNKEY}" "DisplayIcon" "$INSTDIR\${EXE}"
  WriteRegStr HKLM "${UNKEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKLM "${UNKEY}" "UninstallString" '"$INSTDIR\Uninstall Modem Hotspot.exe"'
  WriteRegDWORD HKLM "${UNKEY}" "NoModify" 1
  WriteRegDWORD HKLM "${UNKEY}" "NoRepair" 1
SectionEnd

Section "Uninstall"
  SetShellVarContext all
  !insertmacro CloseApp
  nsExec::Exec 'schtasks /Delete /TN ModemHotspot /F'
  ; WinDivert's driver service goes away when nothing uses it; remove it now so the files can be deleted
  nsExec::Exec 'sc stop WinDivert'
  nsExec::Exec 'sc delete WinDivert'
  Delete "$SMPROGRAMS\${APP}.lnk"
  Delete "$DESKTOP\${APP}.lnk"
  RMDir /r "$INSTDIR"
  DeleteRegKey HKLM "${UNKEY}"
SectionEnd

; ticked on the last page
Function DesktopShortcut
  SetShellVarContext all
  CreateShortCut "$DESKTOP\${APP}.lnk" "$INSTDIR\${EXE}" "" "$INSTDIR\${EXE}" 0
FunctionEnd
