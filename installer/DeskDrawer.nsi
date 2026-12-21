; 桌面抽屉 安装脚本（NSIS 3.10，Unicode）
; 编译：从仓库根运行  makensis.exe /INPUTCHARSET UTF8 installer\DeskDrawer.nsi
;       （build.ps1 -Installer 会先替换 APPVERSION 再编译）
Unicode true
!include "MUI2.nsh"
!include "FileFunc.nsh"

!define APPNAME "桌面抽屉"
!define APPVERSION "1.6.0"
!define APPEXE "DeskDrawer.exe"
!define REGUNINST "Software\Microsoft\Windows\CurrentVersion\Uninstall\DeskDrawer"
; 右键菜单键：REGCTX1 是 1.1.0 及更早版本写的，其余四个是现在按右键对象分开的根键
!define REGCTX1 "Software\Classes\AllFilesystemObjects\shell\DeskDrawer"
!define REGCTX2 "Software\Classes\*\shell\DeskDrawer"
!define REGCTX3 "Software\Classes\Directory\shell\DeskDrawer"
!define REGCTX4 "Software\Classes\Directory\Background\shell\DeskDrawer"
!define REGCTX5 "Software\Classes\DesktopBackground\shell\DeskDrawer"
!define REGRUN "Software\Microsoft\Windows\CurrentVersion\Run"
!define REGAPP "Software\DeskDrawer"

Name "${APPNAME}"
; 相对路径以 .nsi 所在目录为基准（makensis 默认切到脚本目录）
OutFile "..\dist\DeskDrawer-Setup-${APPVERSION}-win-x64.exe"
InstallDir "$LOCALAPPDATA\Programs\DeskDrawer"
InstallDirRegKey HKCU "${REGAPP}" "InstallDir"
RequestExecutionLevel user
SetCompressor /SOLID lzma
SetCompressorDictSize 64
BrandingText "${APPNAME} ${APPVERSION}"
Icon "..\app.ico"
UninstallIcon "..\app.ico"
!define MUI_ICON "..\app.ico"
!define MUI_UNICON "..\app.ico"
!define MUI_ABORTWARNING

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\${APPEXE}"
!define MUI_FINISHPAGE_RUN_TEXT "立即启动桌面抽屉"
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"

VIProductVersion "${APPVERSION}.0"
VIAddVersionKey /LANG=${LANG_SIMPCHINESE} "ProductName" "${APPNAME}"
VIAddVersionKey /LANG=${LANG_SIMPCHINESE} "FileDescription" "${APPNAME} 安装程序"
VIAddVersionKey /LANG=${LANG_SIMPCHINESE} "FileVersion" "${APPVERSION}"
VIAddVersionKey /LANG=${LANG_SIMPCHINESE} "ProductVersion" "${APPVERSION}"
VIAddVersionKey /LANG=${LANG_SIMPCHINESE} "CompanyName" "DeskDrawer"
VIAddVersionKey /LANG=${LANG_SIMPCHINESE} "LegalCopyright" "DeskDrawer"

; 让正在运行的实例自己退出（它收到 --exit 会保存配置后退出）
!macro ExitApp
  IfFileExists "$INSTDIR\${APPEXE}" 0 +3
    ExecWait '"$INSTDIR\${APPEXE}" --exit'
    Sleep 800
!macroend

Section "${APPNAME}" SecMain
  SetOutPath "$INSTDIR"
  !insertmacro ExitApp
  File "/oname=${APPEXE}" "..\publish\self-contained\DeskDrawer.exe"
  File "/oname=README.md" "..\README.md"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  WriteRegStr HKCU "${REGAPP}" "InstallDir" "$INSTDIR"
  WriteRegStr HKCU "${REGUNINST}" "DisplayName" "${APPNAME}"
  WriteRegStr HKCU "${REGUNINST}" "DisplayVersion" "${APPVERSION}"
  WriteRegStr HKCU "${REGUNINST}" "DisplayIcon" "$INSTDIR\${APPEXE}"
  WriteRegStr HKCU "${REGUNINST}" "Publisher" "DeskDrawer"
  WriteRegStr HKCU "${REGUNINST}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${REGUNINST}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "${REGUNINST}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "${REGUNINST}" "NoModify" 1
  WriteRegDWORD HKCU "${REGUNINST}" "NoRepair" 1
  ${GetSize} "$INSTDIR" "/S=0K" $0 $1 $2
  IntFmt $0 "0x%08X" $0
  WriteRegDWORD HKCU "${REGUNINST}" "EstimatedSize" "$0"
  CreateDirectory "$SMPROGRAMS\${APPNAME}"
  CreateShortcut "$SMPROGRAMS\${APPNAME}\${APPNAME}.lnk" "$INSTDIR\${APPEXE}" "" "$INSTDIR\${APPEXE}" 0
  CreateShortcut "$SMPROGRAMS\${APPNAME}\卸载 ${APPNAME}.lnk" "$INSTDIR\Uninstall.exe"
SectionEnd

Section "Uninstall"
  ; 先让实例退出并清掉它写的右键菜单键和指向该 exe 的启动项，再删文件；不碰 %APPDATA% 里的用户数据
  IfFileExists "$INSTDIR\${APPEXE}" 0 +3
    ExecWait '"$INSTDIR\${APPEXE}" --uninstall-cleanup'
    Sleep 600
  Delete "$INSTDIR\${APPEXE}"
  Delete "$INSTDIR\README.md"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
  DeleteRegKey HKCU "${REGUNINST}"
  ; exe 已经不在时兜底：旧键和新版的四个根键都删掉
  DeleteRegKey HKCU "${REGCTX1}"
  DeleteRegKey HKCU "${REGCTX2}"
  DeleteRegKey HKCU "${REGCTX3}"
  DeleteRegKey HKCU "${REGCTX4}"
  DeleteRegKey HKCU "${REGCTX5}"
  ; 桌面空白处的类键是程序自己建的，空了才一并删掉
  DeleteRegKey /ifempty HKCU "Software\Classes\DesktopBackground\shell"
  DeleteRegKey /ifempty HKCU "Software\Classes\DesktopBackground"
  DeleteRegKey HKCU "${REGAPP}"
  Delete "$SMPROGRAMS\${APPNAME}\${APPNAME}.lnk"
  Delete "$SMPROGRAMS\${APPNAME}\卸载 ${APPNAME}.lnk"
  RMDir "$SMPROGRAMS\${APPNAME}"
SectionEnd
