; Inno Setup script for Procore Sync (one self-contained ProcoreSync.exe, no .NET install needed).
; Installs per user (no admin rights) into %LocalAppData%\Programs\ProcoreSync.
; Build after publishing:  dotnet publish ProcoreSync/ProcoreSync.App -c Release -r win-x64 -o ProcoreSync/publish
;                          ISCC.exe /DAppVersion=1.0.0 ProcoreSync.iss

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif

[Setup]
AppId={{B7A4D2E1-3C6F-4F0A-9E2B-5D8C1A7F4E63}
AppName=Procore Sync
AppVersion={#AppVersion}
AppVerName=Procore Sync {#AppVersion}
AppPublisher=jdawg2213
DefaultDirName={localappdata}\Programs\ProcoreSync
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir=Output
OutputBaseFilename=ProcoreSync-Setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
UninstallDisplayName=Procore Sync
UninstallDisplayIcon={app}\ProcoreSync.exe
CloseApplications=yes

[Files]
Source: "..\ProcoreSync\publish\ProcoreSync.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\Procore Sync"; Filename: "{app}\ProcoreSync.exe"

[Run]
Filename: "{app}\ProcoreSync.exe"; Description: "Open Procore Sync"; Flags: nowait postinstall skipifsilent

[UninstallRun]
; Remove the automatic sync. Downloaded files and settings are left alone.
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /F /TN ""Procore Sync"""; Flags: runhidden; RunOnceId: "RemoveTask"
