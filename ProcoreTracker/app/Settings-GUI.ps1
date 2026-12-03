# Settings-GUI.ps1 - settings window for "Procore Tracker"
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Common.ps1')
. (Join-Path $PSScriptRoot 'Procore.ps1')
. (Join-Path $PSScriptRoot 'Tracker.ps1')
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
[System.Windows.Forms.Application]::EnableVisualStyles()

# Only one settings window at a time.
$script:GuiMutex = New-Object System.Threading.Mutex($false, 'Local\ProcoreTracker-GUI')
if (-not $script:GuiMutex.WaitOne(0)) {
    [System.Windows.Forms.MessageBox]::Show('Procore Tracker Settings is already open.', $script:AppName, 'OK', 'Information') | Out-Null
    exit 0
}

$script:Cfg = Get-Config
$script:Picked = New-Object 'System.Collections.Generic.HashSet[long]'
foreach ($p in @($script:Cfg.Projects)) { [void]$script:Picked.Add([long]$p) }
$script:Available = @()
$loadedProjects = Read-JsonFile $script:ProjectsPath
if ($loadedProjects) { $script:Available = @($loadedProjects) }
$script:Filling = $false
$script:Busy = $false

$font = New-Object System.Drawing.Font('Segoe UI', 9)
$bold = New-Object System.Drawing.Font('Segoe UI', 9, [System.Drawing.FontStyle]::Bold)

function New-Control([string]$Type, [int]$X, [int]$Y, [int]$W, [int]$H, [string]$Text = '') {
    $c = New-Object ("System.Windows.Forms.$Type")
    $c.Location = New-Object System.Drawing.Point($X, $Y)
    $c.Size = New-Object System.Drawing.Size($W, $H)
    if ($Text) { $c.Text = $Text }
    $c.Font = $font
    return $c
}

$form = New-Object System.Windows.Forms.Form
$form.Text = "$($script:AppName) $($script:AppVersion) - Settings"
$form.ClientSize = New-Object System.Drawing.Size(760, 760)
$form.FormBorderStyle = 'FixedDialog'
$form.MaximizeBox = $false
$form.StartPosition = 'CenterScreen'
$form.Font = $font
try { $form.Icon = [System.Drawing.Icon]::ExtractAssociatedIcon((Join-Path $env:SystemRoot 'System32\shell32.dll')) } catch { }

# ---------------------------------------------------------------- 1. Connect
$g1 = New-Control GroupBox 12 8 736 168 '1. Log in to Procore'
$g1.Font = $bold
$form.Controls.Add($g1)

$lblConn = New-Control Label 14 22 706 20 ''
$lblConn.Font = $bold
$g1.Controls.Add($lblConn)

$lblHelp = New-Control Label 14 44 706 32 ('Log in with your own Procore account. The tracker only sees what you can already see. ' +
    '"Log in with Edge" needs nothing else. For the official API, first create a free app at developers.procore.com (see README).')
$g1.Controls.Add($lblHelp)

$g1.Controls.Add((New-Control Label 14 84 70 20 'Client ID'))
$txtClientId = New-Control TextBox 90 81 250 22
$txtClientId.Text = $script:Cfg.ClientId
$g1.Controls.Add($txtClientId)
$g1.Controls.Add((New-Control Label 352 84 80 20 'Client secret'))
$txtSecret = New-Control TextBox 436 81 284 22
$txtSecret.UseSystemPasswordChar = $true
if ($script:Cfg.ClientSecretEnc) { $txtSecret.Text = '(saved)' }
$g1.Controls.Add($txtSecret)

$btnEdge = New-Control Button 14 118 190 32 'Log in with Edge'
$btnApi = New-Control Button 212 118 190 32 'Log in (official API)'
$btnLogout = New-Control Button 410 118 110 32 'Log out'
$lblRedirect = New-Control Label 530 114 200 40 ("API redirect URI:`nhttp://localhost:{0}/callback" -f $script:Cfg.Port)
$lblRedirect.ForeColor = [System.Drawing.Color]::DimGray
$g1.Controls.AddRange(@($btnEdge, $btnApi, $btnLogout, $lblRedirect))

# ---------------------------------------------------------------- 2. Projects
$g2 = New-Control GroupBox 12 182 736 300 '2. Projects to track'
$g2.Font = $bold
$form.Controls.Add($g2)

$txtSearch = New-Control TextBox 14 24 220 22
$g2.Controls.Add($txtSearch)
$lblSearch = New-Control Label 238 27 60 20 'Find'
$lblSearch.ForeColor = [System.Drawing.Color]::DimGray
$g2.Controls.Add($lblSearch)
$chkInactive = New-Control CheckBox 300 24 160 24 'Show inactive projects'
$g2.Controls.Add($chkInactive)
$btnAll = New-Control Button 466 22 80 26 'Select all'
$btnNone = New-Control Button 550 22 60 26 'Clear'
$btnReload = New-Control Button 614 22 108 26 'Reload list'
$g2.Controls.AddRange(@($btnAll, $btnNone, $btnReload))

$clb = New-Control CheckedListBox 14 54 708 214
$clb.CheckOnClick = $true
$clb.IntegralHeight = $false
$g2.Controls.Add($clb)
$lblCount = New-Control Label 14 272 708 20 ''
$g2.Controls.Add($lblCount)

# ---------------------------------------------------------------- 3. Modules, folder, schedule
$g3 = New-Control GroupBox 12 488 736 150 '3. What to track, and where to save it'
$g3.Font = $bold
$form.Controls.Add($g3)

$chkMods = [ordered]@{}
$x = 14
foreach ($m in $script:Modules.Keys) {
    $cb = New-Control CheckBox $x 24 170 24 $script:Modules[$m].Label
    $cb.Checked = (@($script:Cfg.Modules) -contains $m)
    $g3.Controls.Add($cb)
    $chkMods[$m] = $cb
    $x += 180
}

$g3.Controls.Add((New-Control Label 14 60 90 20 'Save files to'))
$txtFolder = New-Control TextBox 106 57 520 22
$txtFolder.Text = $script:Cfg.ExportFolder
$btnBrowse = New-Control Button 632 55 90 26 'Browse...'
$g3.Controls.AddRange(@($txtFolder, $btnBrowse))

$chkSchedule = New-Control CheckBox 14 90 190 24 'Sync automatically every'
$chkSchedule.Checked = [bool]$script:Cfg.ScheduleEnabled
$numInterval = New-Control NumericUpDown 206 91 60 22
$numInterval.Minimum = 15; $numInterval.Maximum = 1440; $numInterval.Increment = 15
$numInterval.Value = [decimal]$script:Cfg.IntervalMinutes
$lblMin = New-Control Label 272 94 120 20 'minutes'
$chkNotify = New-Control CheckBox 14 118 400 24 'Show a Windows notification when something changes'
$chkNotify.Checked = [bool]$script:Cfg.NotifyOnChanges
$g3.Controls.AddRange(@($chkSchedule, $numInterval, $lblMin, $chkNotify))

# ---------------------------------------------------------------- status and buttons
$form.Controls.Add((New-Control Label 12 646 100 18 'Status'))
$txtStatus = New-Control TextBox 12 666 736 50
$txtStatus.Multiline = $true
$txtStatus.ReadOnly = $true
$txtStatus.ScrollBars = 'Vertical'
$form.Controls.Add($txtStatus)

$btnSave = New-Control Button 12 724 90 28 'Save'
$btnSync = New-Control Button 108 724 100 28 'Sync now'
$btnDash = New-Control Button 214 724 130 28 'Open dashboard'
$btnFolder = New-Control Button 350 724 120 28 'Open folder'
$btnLog = New-Control Button 476 724 90 28 'Open log'
$btnClose = New-Control Button 658 724 90 28 'Close'
$form.Controls.AddRange(@($btnSave, $btnSync, $btnDash, $btnFolder, $btnLog, $btnClose))
$form.AcceptButton = $btnSave
$form.CancelButton = $btnClose

# ---------------------------------------------------------------- behaviour

$script:Pump = { [System.Windows.Forms.Application]::DoEvents() }

function Update-Connection {
    $api = (Test-ApiConfigured $script:Cfg) -and (Get-SavedToken)
    $edge = [bool](Test-Path -LiteralPath $script:CookiePath)
    if ($api -and $edge) { $lblConn.Text = 'Logged in: official API (Edge login saved as a backup).'; $lblConn.ForeColor = [System.Drawing.Color]::DarkGreen }
    elseif ($api) { $lblConn.Text = 'Logged in with the official Procore API.'; $lblConn.ForeColor = [System.Drawing.Color]::DarkGreen }
    elseif ($edge) { $lblConn.Text = 'Logged in with Edge.'; $lblConn.ForeColor = [System.Drawing.Color]::DarkGreen }
    else { $lblConn.Text = 'Not logged in yet.'; $lblConn.ForeColor = [System.Drawing.Color]::DarkRed }
}

function Get-ProjectLabel($p) {
    $label = '{0}  |  {1} {2}' -f $p.company, $p.number, $p.name
    if (-not $p.active) { $label += '  (inactive)' }
    return $label
}

function Update-ProjectList {
    $script:Filling = $true
    $clb.BeginUpdate()
    $clb.Items.Clear()
    $q = $txtSearch.Text.Trim().ToLower()
    $script:Shown = New-Object System.Collections.ArrayList
    foreach ($p in $script:Available) {
        $picked = $script:Picked.Contains([long]$p.id)
        if (-not $p.active -and -not $chkInactive.Checked -and -not $picked) { continue }
        $label = Get-ProjectLabel $p
        if ($q -and -not $label.ToLower().Contains($q)) { continue }
        [void]$script:Shown.Add($p)
        [void]$clb.Items.Add($label, $picked)
    }
    $clb.EndUpdate()
    $script:Filling = $false
    Update-Count
}

function Update-Count {
    if (-not $script:Available.Count) {
        $lblCount.Text = 'No project list yet. Log in, then click "Reload list".'
    } else {
        $lblCount.Text = '{0} of {1} projects selected' -f $script:Picked.Count, $script:Available.Count
    }
}

function Set-Busy([bool]$On, [string]$Message = '') {
    $script:Busy = $On
    foreach ($b in @($btnEdge, $btnApi, $btnLogout, $btnReload, $btnSave, $btnSync)) { $b.Enabled = -not $On }
    if ($On) { $form.Cursor = [System.Windows.Forms.Cursors]::WaitCursor; $txtStatus.Text = $Message } else { $form.Cursor = [System.Windows.Forms.Cursors]::Default }
    [System.Windows.Forms.Application]::DoEvents()
}

function Show-Error([string]$Text) {
    [System.Windows.Forms.MessageBox]::Show($Text, $script:AppName, 'OK', 'Warning') | Out-Null
}

# Copies the window's values into the settings. Returns $false (and explains) if something is missing.
function Read-Form([bool]$Strict) {
    $c = $script:Cfg
    $c.ClientId = $txtClientId.Text.Trim()
    if ($txtSecret.Text -and $txtSecret.Text -ne '(saved)') { $c.ClientSecretEnc = Protect-Text $txtSecret.Text.Trim() }
    if (-not $txtSecret.Text) { $c.ClientSecretEnc = '' }
    $c.Modules = @($script:Modules.Keys | Where-Object { $chkMods[$_].Checked })
    $c.Projects = @($script:Picked | ForEach-Object { [long]$_ })
    if ($script:Picked.Count) { $c.ProjectsChosen = $true }
    $c.ExportFolder = $txtFolder.Text.Trim()
    $c.ScheduleEnabled = $chkSchedule.Checked
    $c.IntervalMinutes = [int]$numInterval.Value
    $c.NotifyOnChanges = $chkNotify.Checked
    if ($Strict) {
        if (-not $c.ExportFolder) { Show-Error 'Choose a folder to save the files to.'; return $false }
        if (-not @($c.Modules).Count) { Show-Error 'Tick at least one module (RFIs, Submittals or Coordination Issues).'; return $false }
        if (-not @($c.Projects).Count) { Show-Error 'Tick at least one project. If the list is empty, log in and click "Reload list".'; return $false }
    }
    return $true
}

function Save-All([bool]$Quiet = $false) {
    if (-not (Read-Form $true)) { return $false }
    try {
        if (-not (Test-Path -LiteralPath $script:Cfg.ExportFolder)) { New-Item -ItemType Directory -Path $script:Cfg.ExportFolder -Force | Out-Null }
        Save-Config $script:Cfg
        $msg = Set-SyncSchedule $script:Cfg
        Write-Log 'Settings saved.'
        if (-not $Quiet) { $txtStatus.Text = "Saved. $msg" }
        return $true
    } catch {
        Show-Error ("Couldn't save the settings:`n`n{0}" -f (Get-ErrorText $_))
        return $false
    }
}

function Invoke-ReloadProjects {
    Set-Busy $true 'Loading your projects from Procore...'
    try {
        [void](Read-Form $false); Save-Config $script:Cfg
        $session = Open-ProcoreSession $script:Cfg
        $warnings = New-Object System.Collections.ArrayList
        $script:Available = @(Get-ProcoreProjects $session $script:Cfg $warnings)
        Update-ProjectList
        $txtStatus.Text = 'Found {0} projects you can see. Tick the ones to track, then click Save.' -f $script:Available.Count
        if ($warnings.Count) { $txtStatus.Text += "`r`n" + ($warnings -join "`r`n") }
    } catch {
        $txtStatus.Text = 'Could not load projects: ' + (Get-ErrorText $_)
    } finally {
        Set-Busy $false
    }
}

function Update-StatusBox {
    if ($script:Busy) { return }
    $s = Get-Status
    if (-not $s) {
        if (-not $txtStatus.Text) { $txtStatus.Text = 'Not synced yet.' }
        return
    }
    $text = switch ($s.State) {
        'running' { 'Syncing now... ' + $s.Message }
        'ok'      { 'Last sync {0}: {1}' -f $s.Time, $s.Message }
        'error'   { 'Last sync FAILED at {0}: {1}' -f $s.Time, $s.Message }
        default   { $s.Message }
    }
    if ($s.State -eq 'ok' -and $s.Warnings -and @($s.Warnings).Count) { $text += "`r`n" + (@($s.Warnings) -join "`r`n") }
    if ($txtStatus.Text -ne $text -and -not $txtStatus.Focused) { $txtStatus.Text = $text }
}

$clb.Add_ItemCheck({
    param($src, $e)
    if ($script:Filling) { return }
    $p = $script:Shown[$e.Index]
    if ($e.NewValue -eq [System.Windows.Forms.CheckState]::Checked) { [void]$script:Picked.Add([long]$p.id) }
    else { [void]$script:Picked.Remove([long]$p.id) }
    Update-Count
})
$txtSearch.Add_TextChanged({ Update-ProjectList })
$chkInactive.Add_CheckedChanged({ Update-ProjectList })
$btnAll.Add_Click({ foreach ($p in $script:Shown) { [void]$script:Picked.Add([long]$p.id) }; Update-ProjectList })
$btnNone.Add_Click({ $script:Picked.Clear(); Update-ProjectList })
$btnReload.Add_Click({ Invoke-ReloadProjects })

$btnEdge.Add_Click({
    Set-Busy $true 'An Edge window is opening. Log in to Procore there. It closes by itself when you are done (up to 10 minutes).'
    try {
        [void](Invoke-EdgeLogin $script:Cfg $script:Pump)
        Update-Connection
        Set-Busy $false
        $txtStatus.Text = 'Logged in with Edge.'
        Invoke-ReloadProjects
    } catch {
        Set-Busy $false
        $txtStatus.Text = 'Edge login did not finish: ' + (Get-ErrorText $_)
    }
})

$btnApi.Add_Click({
    [void](Read-Form $false)
    if (-not (Test-ApiConfigured $script:Cfg)) { Show-Error 'Enter the Client ID and Client secret of your Procore app first (see README). Or use "Log in with Edge".'; return }
    Save-Config $script:Cfg
    $txtSecret.Text = '(saved)'
    Set-Busy $true 'Your browser is opening Procore. Log in and click Allow, then come back here (up to 5 minutes).'
    try {
        [void](Invoke-ApiLogin $script:Cfg $script:Pump)
        Update-Connection
        Set-Busy $false
        Invoke-ReloadProjects
    } catch {
        Set-Busy $false
        $txtStatus.Text = 'API login did not finish: ' + (Get-ErrorText $_)
    }
})

$btnLogout.Add_Click({
    Remove-Logins
    Update-Connection
    $txtStatus.Text = 'Logged out. The tracker will not sync until you log in again.'
})

$btnBrowse.Add_Click({
    $d = New-Object System.Windows.Forms.FolderBrowserDialog
    $d.Description = 'Choose where to save the spreadsheets and the dashboard'
    if ($txtFolder.Text -and (Test-Path -LiteralPath $txtFolder.Text)) { $d.SelectedPath = $txtFolder.Text }
    if ($d.ShowDialog($form) -eq 'OK') { $txtFolder.Text = $d.SelectedPath }
})

$btnSave.Add_Click({ [void](Save-All) })
$btnSync.Add_Click({
    if (-not (Save-All $true)) { return }
    Start-Process -FilePath 'wscript.exe' -ArgumentList ('"{0}" manual' -f $script:LauncherPath)
    $txtStatus.Text = 'Sync started...'
})
$btnDash.Add_Click({
    $dash = Get-DashboardPath $script:Cfg
    if (Test-Path -LiteralPath $dash) { Start-Process $dash } else { Show-Error 'No dashboard yet. Click "Sync now" first.' }
})
$btnFolder.Add_Click({
    $f = $txtFolder.Text.Trim()
    if ($f -and (Test-Path -LiteralPath $f)) { Start-Process explorer.exe -ArgumentList ('"{0}"' -f $f) } else { Show-Error 'That folder does not exist yet. Click Save first.' }
})
$btnLog.Add_Click({
    $log = Get-TodayLogPath
    if (Test-Path -LiteralPath $log) { Start-Process notepad.exe -ArgumentList ('"{0}"' -f $log) }
    elseif (Test-Path -LiteralPath $script:LogDir) { Start-Process explorer.exe -ArgumentList ('"{0}"' -f $script:LogDir) }
    else { Show-Error 'No log yet.' }
})
$btnClose.Add_Click({ $form.Close() })

$timer = New-Object System.Windows.Forms.Timer
$timer.Interval = 2000
$timer.Add_Tick({ Update-StatusBox })
$timer.Start()

$form.Add_Shown({
    Update-Connection
    Update-ProjectList
    Update-StatusBox
    if (-not (Test-ApiConfigured $script:Cfg) -and -not (Test-Path -LiteralPath $script:CookiePath)) {
        $txtStatus.Text = 'Start by logging in: click "Log in with Edge", or enter your API app keys and click "Log in (official API)".'
    }
})

try {
    [void]$form.ShowDialog()
} catch {
    [System.Windows.Forms.MessageBox]::Show("Something went wrong:`n`n$(Get-ErrorText $_)", $script:AppName, 'OK', 'Error') | Out-Null
} finally {
    $timer.Stop()
    $script:GuiMutex.ReleaseMutex()
    $script:GuiMutex.Dispose()
}
