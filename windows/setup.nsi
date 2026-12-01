; SPDX-License-Identifier: GPL-2.0-only
Unicode true
!include "x64.nsh"

!define Product "ASUS X571LI Fan Control"
!define Service "AsusX571Fan"
!define UninstallKey "Software\Microsoft\Windows\CurrentVersion\Uninstall\AsusX571Fan"
Name "${Product}"
OutFile "${OUTPUT_FILE}"
InstallDir "$PROGRAMFILES64\ASUS X571LI Fan Control"
RequestExecutionLevel admin
SetCompressor /SOLID lzma
VIProductVersion "0.1.1.0"
VIAddVersionKey "ProductName" "${Product}"
VIAddVersionKey "FileDescription" "${Product} installer"
VIAddVersionKey "FileVersion" "0.1.1"
VIAddVersionKey "LegalCopyright" "GPL-2.0-only"

Page instfiles
UninstPage uninstConfirm
UninstPage instfiles

Function .onInit
    ${IfNot} ${RunningX64}
        MessageBox MB_ICONSTOP "This installer requires 64-bit Windows."
        Abort
    ${EndIf}
    SetRegView 64
    ReadRegStr $0 HKLM "HARDWARE\DESCRIPTION\System\BIOS" "BaseBoardProduct"
    ReadRegStr $1 HKLM "HARDWARE\DESCRIPTION\System\BIOS" "BIOSVersion"
    StrCmp $0 "X571LI" 0 unsupported
    StrCmp $1 "X571LI.311" 0 unsupported
    Return
unsupported:
    MessageBox MB_ICONSTOP "This build requires an ASUS X571LI with BIOS X571LI.311."
    Abort
FunctionEnd

!macro StopService
    nsExec::ExecToStack `"$SYSDIR\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -Command "$$ErrorActionPreference = 'Stop'; $$s = Get-Service ${Service} -ErrorAction SilentlyContinue; if ($$s -and $$s.Status -ne 'Stopped') { $$s.Stop(); $$s.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(20)) }; exit 0"`
    Pop $0
    Pop $1
    StrCmp $0 0 +3
    MessageBox MB_ICONSTOP "Setup could not stop the fan service. $1"
    Abort
!macroend

Section "Install"
    SetShellVarContext all
    !insertmacro StopService
    SetOutPath "$INSTDIR"
    File /r /x "*.pdb" "${PAYLOAD_DIR}\*"
    File /oname=LICENSE.txt "..\LICENSE"
    nsExec::ExecToStack '"$SYSDIR\sc.exe" query ${Service}'
    Pop $0
    Pop $1
    StrCmp $0 0 service_exists
    nsExec::ExecToStack '"$SYSDIR\sc.exe" create ${Service} binPath= "\"$INSTDIR\AsusX571Fan.exe\" --service" start= delayed-auto DisplayName= "${Product}"'
    Pop $0
    Pop $1
    StrCmp $0 0 service_exists
    MessageBox MB_ICONSTOP "Setup could not register the fan service. $1"
    Abort
service_exists:
    nsExec::ExecToStack '"$SYSDIR\sc.exe" failure ${Service} reset= 86400 actions= restart/1000/restart/1000/restart/1000'
    Pop $0
    Pop $1
    StrCmp $0 0 recovery_ready
    MessageBox MB_ICONSTOP "Setup could not configure service recovery. $1"
    Abort
recovery_ready:
    nsExec::ExecToStack '"$SYSDIR\sc.exe" failureflag ${Service} 1'
    Pop $0
    Pop $1
    nsExec::ExecToStack '"$SYSDIR\sc.exe" start ${Service}'
    Pop $0
    Pop $1
    StrCmp $0 0 service_started
    MessageBox MB_ICONSTOP "Setup could not start the fan service. $1"
    Abort
service_started:
    WriteUninstaller "$INSTDIR\Uninstall.exe"
    CreateDirectory "$SMPROGRAMS\${Product}"
    CreateShortcut "$SMPROGRAMS\${Product}\${Product}.lnk" "$INSTDIR\AsusX571Fan.exe"
    WriteRegStr HKLM "${UninstallKey}" "DisplayName" "${Product}"
    WriteRegStr HKLM "${UninstallKey}" "DisplayVersion" "0.1.1"
    WriteRegStr HKLM "${UninstallKey}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
    WriteRegDWORD HKLM "${UninstallKey}" "NoModify" 1
    WriteRegDWORD HKLM "${UninstallKey}" "NoRepair" 1
SectionEnd

Section "Uninstall"
    SetRegView 64
    SetShellVarContext all
    !insertmacro StopService
    nsExec::ExecToStack '"$SYSDIR\sc.exe" delete ${Service}'
    Pop $0
    Pop $1
    Delete "$SMPROGRAMS\${Product}\${Product}.lnk"
    RMDir "$SMPROGRAMS\${Product}"
    SetOutPath "$TEMP"
    RMDir /r "$PROGRAMFILES64\ASUS X571LI Fan Control"
    DeleteRegKey HKLM "${UninstallKey}"
SectionEnd
