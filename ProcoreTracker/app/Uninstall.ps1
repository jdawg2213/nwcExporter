# Uninstall.ps1 - removes "Procore Tracker". Never touches anything in Procore, or your exported spreadsheets.
$ErrorActionPreference = 'Continue'
Add-Type -AssemblyName System.Windows.Forms
. (Join-Path $PSScriptRoot 'Common.ps1')

$answer = [System.Windows.Forms.MessageBox]::Show(
    "Remove $($script:AppName)?`n`nThis stops the automatic sync. Nothing in Procore is changed, and the spreadsheets and dashboard in your export folder stay where they are.",
    $script:AppName, 'YesNo', 'Question')
if ($answer -ne [System.Windows.Forms.DialogResult]::Yes) { exit 0 }

$keepData = ([System.Windows.Forms.MessageBox]::Show(
    "Keep your settings and change history, in case you reinstall later?`n`nYes = keep them (your Procore login is removed either way)`nNo = delete everything",
    $script:AppName, 'YesNo', 'Question') -eq [System.Windows.Forms.DialogResult]::Yes)

Remove-SyncSchedule

$menuDir = Join-Path ([Environment]::GetFolderPath('Programs')) $script:AppName
Remove-Item -LiteralPath $menuDir -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\ProcoreTracker' -Recurse -Force -ErrorAction SilentlyContinue

if ($keepData) {
    foreach ($p in @($script:TokenPath, $script:CookiePath)) { Remove-Item -LiteralPath $p -Force -ErrorAction SilentlyContinue }
    Remove-Item -LiteralPath $script:EdgeProfile -Recurse -Force -ErrorAction SilentlyContinue
    # The app folder holds this script; Windows removes it once PowerShell exits.
    Start-Process -FilePath 'cmd.exe' -ArgumentList ('/c timeout /t 3 /nobreak >nul & rmdir /s /q "{0}"' -f $script:AppDir) -WindowStyle Hidden
} else {
    Start-Process -FilePath 'cmd.exe' -ArgumentList ('/c timeout /t 3 /nobreak >nul & rmdir /s /q "{0}"' -f $script:AppRoot) -WindowStyle Hidden
}

[System.Windows.Forms.MessageBox]::Show("$($script:AppName) has been removed.", $script:AppName, 'OK', 'Information') | Out-Null
