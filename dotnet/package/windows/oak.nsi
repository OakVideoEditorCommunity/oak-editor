Unicode true
RequestExecutionLevel user
!include "MUI2.nsh"
!include "FileFunc.nsh"
!include "x64.nsh"
SetCompressor /SOLID zlib
!ifndef VERSION
 !define VERSION "0.6.0.0"
!endif
!ifndef DISPLAY_VERSION
 !define DISPLAY_VERSION "0.6.0-beta-rc1"
!endif
!ifndef STAGE
 !define STAGE "stage"
!endif
!ifndef ICON
 !define ICON "oak.ico"
!endif
!ifndef DELETE_LIST
 !define DELETE_LIST "delete.nsh"
!endif
!define VCREDIST_X64 "https://aka.ms/vs/17/release/vc_redist.x64.exe"
VIProductVersion "${VERSION}"
VIAddVersionKey "ProductName" "Oak Editor"
VIAddVersionKey "ProductVersion" "${DISPLAY_VERSION} (${REV})"
VIAddVersionKey "FileVersion" "${DISPLAY_VERSION} (${REV})"
VIAddVersionKey "FileDescription" "Oak Editor Installer"
Name "Oak Editor"
OutFile "${OUTPUT}"
InstallDir "$LOCALAPPDATA\Programs\Oak Editor"
!define MUI_ICON "${ICON}"
!define MUI_UNICON "${ICON}"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_LICENSE "${STAGE}\LICENSE-Oak.txt"
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\oak-editor.exe"
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"
!insertmacro MUI_LANGUAGE "SimpChinese"
!define KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\OakEditor"
Function .onInit
 ${IfNot} ${RunningX64}
  MessageBox MB_OK "Oak requires 64-bit Windows"
  Abort
 ${EndIf}
 ${GetParameters} $0
 ClearErrors
 ${GetOptions} $0 "/EXTRACT" $1
 IfErrors check_runtime
 Goto init_done
 check_runtime:
 ${DisableX64FSRedirection}
 StrCpy $R0 ""
 IfFileExists "$SYSDIR\vcruntime140.dll" +2
  StrCpy $R0 "$R0$\r$\n- vcruntime140.dll"
 IfFileExists "$SYSDIR\vcruntime140_1.dll" +2
  StrCpy $R0 "$R0$\r$\n- vcruntime140_1.dll"
 IfFileExists "$SYSDIR\msvcp140.dll" +2
  StrCpy $R0 "$R0$\r$\n- msvcp140.dll"
 ${EnableX64FSRedirection}
 StrCmp $R0 "" init_done
 MessageBox MB_YESNO|MB_ICONEXCLAMATION "Oak requires the Microsoft Visual C++ 2015-2022 x64 runtime. Missing:$R0$\r$\nOpen the official Microsoft x64 installer download? Install it, then run Oak Setup again." IDYES download_runtime
 Abort
 download_runtime:
 ExecShell "open" "${VCREDIST_X64}"
 Abort
 init_done:
FunctionEnd
Section
 SetOutPath "$INSTDIR"
 File "${STAGE}\*"
 ${GetParameters} $0
 ClearErrors
 ${GetOptions} $0 "/EXTRACT" $1
 IfErrors install
 Quit
 install:
 WriteUninstaller "$INSTDIR\Uninstall.exe"
 CreateShortCut "$SMPROGRAMS\Oak Editor.lnk" "$INSTDIR\oak-editor.exe" "" "$INSTDIR\oak.ico"
 WriteRegStr HKCU "${KEY}" "DisplayName" "Oak Editor"
 WriteRegStr HKCU "${KEY}" "DisplayIcon" "$INSTDIR\oak.ico"
 WriteRegStr HKCU "${KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
SectionEnd
Section "Uninstall"
 Delete "$SMPROGRAMS\Oak Editor.lnk"
 DeleteRegKey HKCU "${KEY}"
 !include "${DELETE_LIST}"
 Delete "$INSTDIR\Uninstall.exe"
 RMDir "$INSTDIR"
SectionEnd
