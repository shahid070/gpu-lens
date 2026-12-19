; GPU Lens installer (NSIS 3). Build with:  makensis installer\GpuLens.nsi
; Installs for the current user only (no admin prompt), like the app itself,
; which only writes to the current user's settings.

Unicode true
!include "MUI2.nsh"

!define APP_NAME     "GPU Lens"
!define APP_EXE      "GpuLens.exe"
!define APP_VERSION  "0.3.0"
!define PUBLISHER    "Shahid Shaikh"
!define UNINST_KEY   "Software\Microsoft\Windows\CurrentVersion\Uninstall\GpuLens"

Name "${APP_NAME}"
OutFile "..\GpuLens-Setup-${APP_VERSION}.exe"
InstallDir "$LOCALAPPDATA\Programs\GPU Lens"
InstallDirRegKey HKCU "${UNINST_KEY}" "InstallLocation"
RequestExecutionLevel user
SetCompressor /SOLID lzma
BrandingText "${APP_NAME} ${APP_VERSION}"

VIProductVersion "${APP_VERSION}.0"
VIAddVersionKey "ProductName" "${APP_NAME}"
VIAddVersionKey "FileDescription" "${APP_NAME} installer"
VIAddVersionKey "FileVersion" "${APP_VERSION}"
VIAddVersionKey "ProductVersion" "${APP_VERSION}"
VIAddVersionKey "CompanyName" "${PUBLISHER}"
VIAddVersionKey "LegalCopyright" "(c) 2026 ${PUBLISHER}"

!define MUI_ICON   "..\Assets\GpuLens.ico"
!define MUI_UNICON "..\Assets\GpuLens.ico"
!define MUI_ABORTWARNING

!define MUI_WELCOMEPAGE_TITLE "Install GPU Lens"
!define MUI_WELCOMEPAGE_TEXT "GPU Lens shows which apps are using your graphics cards, explains what they are doing, and warns you when something hidden keeps a GPU busy.$\r$\n$\r$\nIt installs for your Windows account only and does not need administrator rights.$\r$\n$\r$\nClick Next to continue."
!insertmacro MUI_PAGE_WELCOME

; Terms: Next stays disabled until "I accept" is ticked
!define MUI_LICENSEPAGE_CHECKBOX
!define MUI_LICENSEPAGE_CHECKBOX_TEXT "I accept the terms of use"
!define MUI_PAGE_HEADER_TEXT "Terms of use"
!define MUI_PAGE_HEADER_SUBTEXT "Please read these terms before installing GPU Lens."
!insertmacro MUI_PAGE_LICENSE "TERMS.txt"

!define MUI_COMPONENTSPAGE_NODESC
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES

!define MUI_FINISHPAGE_RUN "$INSTDIR\${APP_EXE}"
!define MUI_FINISHPAGE_RUN_TEXT "Open GPU Lens now"
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "English"

; Close a running copy so its file can be replaced or removed.
!macro CloseApp
  nsExec::Exec 'taskkill /f /im ${APP_EXE}'
  Pop $0
  Sleep 800
!macroend

Section "GPU Lens (required)" SecApp
  SectionIn RO
  !insertmacro CloseApp
  SetOutPath "$INSTDIR"
  File "..\publish\${APP_EXE}"
  File "TERMS.txt"
  WriteUninstaller "$INSTDIR\Uninstall GPU Lens.exe"

  CreateShortcut "$SMPROGRAMS\${APP_NAME}.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\${APP_EXE}" 0

  ; Entry in Windows Settings > Apps
  WriteRegStr   HKCU "${UNINST_KEY}" "DisplayName"     "${APP_NAME}"
  WriteRegStr   HKCU "${UNINST_KEY}" "DisplayVersion"  "${APP_VERSION}"
  WriteRegStr   HKCU "${UNINST_KEY}" "Publisher"       "${PUBLISHER}"
  WriteRegStr   HKCU "${UNINST_KEY}" "DisplayIcon"     "$INSTDIR\${APP_EXE}"
  WriteRegStr   HKCU "${UNINST_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr   HKCU "${UNINST_KEY}" "UninstallString" '"$INSTDIR\Uninstall GPU Lens.exe"'
  WriteRegStr   HKCU "${UNINST_KEY}" "QuietUninstallString" '"$INSTDIR\Uninstall GPU Lens.exe" /S'
  WriteRegDWORD HKCU "${UNINST_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINST_KEY}" "NoRepair" 1
  SectionGetSize ${SecApp} $0
  WriteRegDWORD HKCU "${UNINST_KEY}" "EstimatedSize" $0
SectionEnd

Section "Desktop shortcut" SecDesktop
  CreateShortcut "$DESKTOP\${APP_NAME}.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\${APP_EXE}" 0
SectionEnd

Section /o "Start GPU Lens in the tray when Windows starts" SecStartup
  ; Same entry the app's own Settings checkbox uses, so the two stay in step.
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "GpuLens" '"$INSTDIR\${APP_EXE}" --tray'
SectionEnd

Section "Uninstall"
  !insertmacro CloseApp

  Delete "$INSTDIR\${APP_EXE}"
  Delete "$INSTDIR\TERMS.txt"
  Delete "$INSTDIR\Uninstall GPU Lens.exe"
  RMDir  "$INSTDIR"

  Delete "$SMPROGRAMS\${APP_NAME}.lnk"
  Delete "$DESKTOP\${APP_NAME}.lnk"

  ; Everything GPU Lens registered for itself
  DeleteRegValue HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "GpuLens"
  DeleteRegKey   HKCU "Software\Classes\gpulens"
  DeleteRegKey   HKCU "Software\Classes\AppUserModelId\GpuLens.App"
  DeleteRegKey   HKCU "${UNINST_KEY}"

  MessageBox MB_YESNO|MB_ICONQUESTION|MB_DEFBUTTON2 \
    "Also delete your GPU Lens settings and GPU history?$\r$\n$\r$\nChoose No to keep them in case you install GPU Lens again." \
    /SD IDNO IDNO keepData
    RMDir /r "$LOCALAPPDATA\GpuLens"
  keepData:
SectionEnd
