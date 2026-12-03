# Install.ps1 - per-user install of "Procore Tracker". No administrator rights needed.
# Installs to %LOCALAPPDATA%\ProcoreTracker, adds Start Menu shortcuts and an Apps & features entry.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms

$pkgApp = Join-Path $PSScriptRoot 'app'
if (-not (Test-Path -LiteralPath (Join-Path $pkgApp 'Sync-Engine.ps1'))) {
    [System.Windows.Forms.MessageBox]::Show("Please extract the whole zip file first (right-click > Extract All), then run Install.cmd from the extracted folder.", 'Procore Tracker', 'OK', 'Warning') | Out-Null
    exit 1
}

. (Join-Path $pkgApp 'Common.ps1')

try {
    # Copy program files (settings, logins and history in the data folder are kept on upgrade).
    foreach ($d in @($script:AppRoot, $script:AppDir)) {
        if (-not (Test-Path -LiteralPath $d)) { New-Item -ItemType Directory -Path $d -Force | Out-Null }
    }
    Get-ChildItem -LiteralPath $pkgApp -File | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName -Destination $script:AppDir -Force
    }
    # Remove the "downloaded from the internet" mark so Windows doesn't block the scripts.
    Get-ChildItem -LiteralPath $script:AppDir -File | Unblock-File -ErrorAction SilentlyContinue
    Initialize-DataDir

    # Start Menu shortcuts
    $menuDir = Join-Path ([Environment]::GetFolderPath('Programs')) $script:AppName
    if (-not (Test-Path -LiteralPath $menuDir)) { New-Item -ItemType Directory -Path $menuDir -Force | Out-Null }
    $wscript = Join-Path $env:SystemRoot 'System32\wscript.exe'
    $shell = New-Object -ComObject WScript.Shell
    $shortcuts = @(
        @{ Name = $script:AppName;                Mode = 'dashboard'; Icon = 'imageres.dll,144'; Desc = 'Dashboard of new and changed RFIs, Submittals and Coordination Issues' },
        @{ Name = "$($script:AppName) Settings";  Mode = 'gui';       Icon = 'shell32.dll,316';  Desc = 'Log in, choose projects and modules' },
        @{ Name = 'Sync now';                     Mode = 'manual';    Icon = 'shell32.dll,238';  Desc = 'Check Procore for changes now' }
    )
    foreach ($s in $shortcuts) {
        $lnk = $shell.CreateShortcut((Join-Path $menuDir ($s.Name + '.lnk')))
        $lnk.TargetPath = $wscript
        $lnk.Arguments = '"{0}" {1}' -f $script:LauncherPath, $s.Mode
        $lnk.WorkingDirectory = $script:AppDir
        $parts = $s.Icon.Split(',')
        $lnk.IconLocation = (Join-Path $env:SystemRoot ('System32\' + $parts[0])) + ',' + $parts[1]
        $lnk.Description = $s.Desc
        $lnk.Save()
    }
    # Old 1.x shortcut names, if any
    Remove-Item -LiteralPath (Join-Path $menuDir 'Procore Tracker Dashboard.lnk') -Force -ErrorAction SilentlyContinue

    $uninstallArgs = '-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "{0}"' -f (Join-Path $script:AppDir 'Uninstall.ps1')
    $lnk = $shell.CreateShortcut((Join-Path $menuDir "Uninstall $($script:AppName).lnk"))
    $lnk.TargetPath = 'powershell.exe'
    $lnk.Arguments = $uninstallArgs
    $lnk.WorkingDirectory = $script:AppDir
    $lnk.Save()

    # Apps & features entry (per-user, no admin needed)
    $reg = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\ProcoreTracker'
    if (-not (Test-Path $reg)) { New-Item -Path $reg -Force | Out-Null }
    Set-ItemProperty -Path $reg -Name DisplayName -Value $script:AppName
    Set-ItemProperty -Path $reg -Name DisplayVersion -Value $script:AppVersion
    Set-ItemProperty -Path $reg -Name Publisher -Value 'Internal tool'
    Set-ItemProperty -Path $reg -Name InstallLocation -Value $script:AppRoot
    Set-ItemProperty -Path $reg -Name UninstallString -Value ('powershell.exe ' + $uninstallArgs)
    Set-ItemProperty -Path $reg -Name DisplayIcon -Value ((Join-Path $env:SystemRoot 'System32\imageres.dll') + ',144')
    Set-ItemProperty -Path $reg -Name NoModify -Value 1 -Type DWord
    Set-ItemProperty -Path $reg -Name NoRepair -Value 1 -Type DWord

    # On upgrade, re-apply the existing schedule so it points at the installed launcher.
    if (Test-Path -LiteralPath $script:ConfigPath) {
        $cfg = Get-Config
        if ($cfg.ProjectsChosen) { try { [void](Set-SyncSchedule $cfg) } catch { } }
    }

    Write-Log "Installed version $($script:AppVersion)."
    [System.Windows.Forms.MessageBox]::Show(
        "Installed.`n`nThe settings window opens next:`n  1. Log in to Procore`n  2. Tick your projects and the modules you want`n  3. Click Save, then Sync now`n`nAfterwards, open the dashboard from the Start menu: '$($script:AppName)'.",
        $script:AppName, 'OK', 'Information') | Out-Null

    Start-Process -FilePath $wscript -ArgumentList ('"{0}" gui' -f $script:LauncherPath)
}
catch {
    [System.Windows.Forms.MessageBox]::Show("Installation failed:`n`n$(Get-ErrorText $_)", $script:AppName, 'OK', 'Error') | Out-Null
    exit 1
}
