!include "MUI2.nsh"
!include "x64.nsh"

Name "Android XYD"
OutFile "${OUT_FILE}"
InstallDir "$PROGRAMFILES64\Android XYD"
RequestExecutionLevel admin
Unicode True

!define MUI_ICON "${REPO_ROOT}\Assets\branding\application\AndroidXYD.ico"
!define MUI_UNICON "${REPO_ROOT}\Assets\branding\application\AndroidXYD.ico"
!define MUI_ABORTWARNING

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\AndroidXYD.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Launch Android XYD"
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "English"

Function .onInit
  ${IfNot} ${RunningX64}
    MessageBox MB_OK|MB_ICONSTOP "Android XYD requires 64-bit Windows 11 (x64)."
    Abort
  ${EndIf}
FunctionEnd

Section "Android XYD" SecMain
  SetOutPath "$INSTDIR"
  File /r "${PUBLISH_DIR}\*.*"

  !ifdef INCLUDE_PAYLOAD
    SetOutPath "$INSTDIR\payload"
    File /r "${PAYLOAD_DIR}\*.*"
  !endif

  CreateDirectory "$SMPROGRAMS\Android XYD"
  CreateShortcut "$SMPROGRAMS\Android XYD\Android XYD.lnk" "$INSTDIR\AndroidXYD.exe" "" "$INSTDIR\AndroidXYD.exe" 0
  CreateShortcut "$DESKTOP\Android XYD.lnk" "$INSTDIR\AndroidXYD.exe" "" "$INSTDIR\AndroidXYD.exe" 0

  WriteUninstaller "$INSTDIR\Uninstall.exe"
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\AndroidXYD" "DisplayName" "Android XYD"
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\AndroidXYD" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\AndroidXYD" "DisplayIcon" "$INSTDIR\AndroidXYD.exe"
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\AndroidXYD" "Publisher" "Android XYD"
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\AndroidXYD" "DisplayVersion" "${PRODUCT_VERSION}"
SectionEnd

Section "Uninstall"
  Delete "$DESKTOP\Android XYD.lnk"
  RMDir /r "$SMPROGRAMS\Android XYD"
  RMDir /r "$INSTDIR"
  DeleteRegKey HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\AndroidXYD"
SectionEnd
