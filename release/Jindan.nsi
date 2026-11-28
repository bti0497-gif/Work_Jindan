Unicode true
!include "x64.nsh"
Name "기술진단팀 진단앱"
OutFile "${INSTALLER}"
InstallDir "$LOCALAPPDATA\Programs\Deojon.Jindan"
RequestExecutionLevel user
SetCompressor zlib
Page instfiles
UninstPage uninstConfirm
UninstPage instfiles

Function .onInit
  StrCpy $INSTDIR "$LOCALAPPDATA\Programs\Deojon.Jindan"
  ${IfNot} ${RunningX64}
    MessageBox MB_OK "Windows x64가 필요합니다."
    Abort
  ${EndIf}
  IfFileExists "$INSTDIR\*.*" 0 checkRuntime
  MessageBox MB_OK "기존 설치 폴더가 있습니다. 설치된 앱은 서명된 업데이트를 사용하세요."
  Abort
checkRuntime:
  FindFirst $0 $1 "$PROGRAMFILES64\dotnet\shared\Microsoft.WindowsDesktop.App\10.*"
runtimeLoop:
  StrCmp $1 "" missingRuntime
  IfFileExists "$PROGRAMFILES64\dotnet\shared\Microsoft.WindowsDesktop.App\$1\PresentationFramework.dll" runtimeOk
  FindNext $0 $1
  Goto runtimeLoop
missingRuntime:
  FindClose $0
  MessageBox MB_YESNO ".NET 10 Desktop Runtime x64가 필요합니다. Microsoft 다운로드 페이지를 여시겠습니까?" IDNO stop
  ExecShell "open" "https://dotnet.microsoft.com/download/dotnet/10.0"
  Goto stop
runtimeOk:
  FindClose $0
  SetRegView 32
  ReadRegStr $0 HKCU "Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}" "pv"
  StrCmp $0 "0.0.0.0" machine
  StrCmp $0 "" machine ready
machine:
  ReadRegStr $0 HKLM "Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}" "pv"
  StrCmp $0 "0.0.0.0" missingWeb
  StrCmp $0 "" missingWeb ready
missingWeb:
  MessageBox MB_YESNO "WebView2 Evergreen 런타임이 필요합니다. Microsoft 다운로드 페이지를 여시겠습니까?" IDNO stop
  ExecShell "open" "https://developer.microsoft.com/microsoft-edge/webview2/"
stop:
  Abort
ready:
FunctionEnd

Section
  SetShellVarContext current
  SetOutPath "$INSTDIR"
  File /r "${PAYLOAD}\*"
  CreateDirectory "$INSTDIR\.delivery"
  CreateDirectory "$INSTDIR\config"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  CreateShortCut "$SMPROGRAMS\기술진단팀 진단앱.lnk" "$INSTDIR\launcher\Jindan.Update.Tool.exe" 'installed "$INSTDIR"'
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Deojon.Jindan.Dotnet" "DisplayName" "기술진단팀 진단앱 (.NET)"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Deojon.Jindan.Dotnet" "UninstallString" '"$INSTDIR\Uninstall.exe"'
SectionEnd

Section "Uninstall"
  StrCmp $INSTDIR "$LOCALAPPDATA\Programs\Deojon.Jindan" +2 0
  Abort
  IfFileExists "$INSTDIR\launcher\Jindan.Update.Tool.exe" +2
  Abort
  ClearErrors
  FileOpen $0 "$INSTDIR\.delivery\supervisor.lock" a
  IfErrors 0 +3
  MessageBox MB_OK "진단앱을 닫고 다시 시도하세요."
  Abort
  ClearErrors
  FileOpen $1 "$INSTDIR\.jindan.application.lock" a
  IfErrors 0 +4
  FileClose $0
  MessageBox MB_OK "진단앱이 실행 중입니다."
  Abort
  Delete "$SMPROGRAMS\기술진단팀 진단앱.lnk"
  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Deojon.Jindan.Dotnet"
  RMDir /r "$INSTDIR\modules"
  RMDir /r "$INSTDIR\launcher"
  RMDir /r "$INSTDIR\.updates"
  FileClose $0
  FileClose $1
  RMDir /r "$INSTDIR\.delivery"
  Delete "$INSTDIR\.jindan.application.lock"
  Delete "$INSTDIR\baseline-trust.json"
  Delete "$INSTDIR\publisher.pem"
  Delete "$INSTDIR\config\diagnostic-drive.json"
  Delete "$INSTDIR\config\project-drive.json"
  Delete "$INSTDIR\config\update-folder.id"
  RMDir "$INSTDIR\config"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
SectionEnd
