; Inno Setup script: packages the compiled add-in for Revit 2022-2025 into one Setup.exe.
; Installs per user (no admin rights needed) into %AppData%\Autodesk\Revit\Addins\<year>.
; Build after compiling all four versions:  ISCC.exe /DAppVersion=1.0.0 NwcExporter.iss

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif

[Setup]
AppId={{6E3C2B8A-4F1D-4C2E-9B7A-2D5E8F1A9C35}
AppName=NWC Exporter for Revit
AppVersion={#AppVersion}
AppVerName=NWC Exporter for Revit {#AppVersion}
AppPublisher=jdawg2213
DefaultDirName={userappdata}\NwcExporter
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=no
PrivilegesRequired=lowest
OutputDir=Output
OutputBaseFilename=NwcExporter-Setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
UninstallDisplayName=NWC Exporter for Revit
CloseApplications=yes
RestartApplications=no

[Messages]
ReadyLabel1=Setup will install the NWC Exporter add-in for Revit 2022, 2023, 2024 and 2025.
ReadyLabel2a=Close Revit before continuing, then click Install. Next time Revit opens, click "Always Load" when asked about NWC Exporter.

[Files]
Source: "..\NwcExporter\bin\2022\Release\NwcExporter.dll"; DestDir: "{userappdata}\Autodesk\Revit\Addins\2022\NwcExporter"; Flags: ignoreversion
Source: "..\NwcExporter\NwcExporter.addin";                DestDir: "{userappdata}\Autodesk\Revit\Addins\2022"; Flags: ignoreversion
Source: "..\NwcExporter\bin\2023\Release\NwcExporter.dll"; DestDir: "{userappdata}\Autodesk\Revit\Addins\2023\NwcExporter"; Flags: ignoreversion
Source: "..\NwcExporter\NwcExporter.addin";                DestDir: "{userappdata}\Autodesk\Revit\Addins\2023"; Flags: ignoreversion
Source: "..\NwcExporter\bin\2024\Release\NwcExporter.dll"; DestDir: "{userappdata}\Autodesk\Revit\Addins\2024\NwcExporter"; Flags: ignoreversion
Source: "..\NwcExporter\NwcExporter.addin";                DestDir: "{userappdata}\Autodesk\Revit\Addins\2024"; Flags: ignoreversion
Source: "..\NwcExporter\bin\2025\Release\NwcExporter.dll"; DestDir: "{userappdata}\Autodesk\Revit\Addins\2025\NwcExporter"; Flags: ignoreversion
Source: "..\NwcExporter\NwcExporter.addin";                DestDir: "{userappdata}\Autodesk\Revit\Addins\2025"; Flags: ignoreversion
