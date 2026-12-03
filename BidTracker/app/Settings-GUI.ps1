# Settings-GUI.ps1 - settings window for "Bid Tracker"
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Common.ps1')
. (Join-Path $PSScriptRoot 'BuildingConnected.ps1')
. (Join-Path $PSScriptRoot 'SmartBid.ps1')
. (Join-Path $PSScriptRoot 'Tracker.ps1')
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
[System.Windows.Forms.Application]::EnableVisualStyles()

# Only one settings window at a time.
$script:GuiMutex = New-Object System.Threading.Mutex($false, 'Local\BidTracker-GUI')
if (-not $script:GuiMutex.WaitOne(0)) {
    [System.Windows.Forms.MessageBox]::Show('Bid Tracker Settings is already open.', $script:AppName, 'OK', 'Information') | Out-Null
    exit 0
}

$script:Cfg = Get-Config
$script:Picked = New-Object 'System.Collections.Generic.HashSet[string]'
foreach ($p in @($script:Cfg.BcProjects)) { [void]$script:Picked.Add([string]$p) }
$script:Available = @()
$loadedProjects = Read-JsonFile $script:ProjectsPath
if ($loadedProjects) { $script:Available = @($loadedProjects) }
$script:Shown = New-Object System.Collections.ArrayList
$script:Filling = $false
$script:Busy = $false

$font = New-Object System.Drawing.Font('Segoe UI', 9)
$bold = New-Object System.Drawing.Font('Segoe UI', 9, [System.Drawing.FontStyle]::Bold)
$gray = [System.Drawing.Color]::DimGray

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
$form.ClientSize = New-Object System.Drawing.Size(760, 712)
$form.FormBorderStyle = 'FixedDialog'
$form.MaximizeBox = $false
$form.StartPosition = 'CenterScreen'
$form.Font = $font
try { $form.Icon = [System.Drawing.Icon]::ExtractAssociatedIcon((Join-Path $env:SystemRoot 'System32\shell32.dll')) } catch { }

# ---------------------------------------------------------------- 1. BuildingConnected
$g1 = New-Control GroupBox 12 8 736 330 '1. BuildingConnected'
$g1.Font = $bold
$form.Controls.Add($g1)

$chkBc = New-Control CheckBox 14 22 200 22 'Track BuildingConnected'
$chkBc.Checked = [bool]$script:Cfg.BcEnabled
$lblConn = New-Control Label 220 25 500 20 ''
$lblConn.Font = $bold
$g1.Controls.AddRange(@($chkBc, $lblConn))

$lblHelp = New-Control Label 14 48 706 32 ('Log in with your own Autodesk account; the tracker only sees what you can see. First create a free app at ' +
    'aps.autodesk.com and copy its Client ID and Client secret here (see README). Needs a BuildingConnected Pro account.')
$lblHelp.ForeColor = $gray
$g1.Controls.Add($lblHelp)

$g1.Controls.Add((New-Control Label 14 89 70 20 'Client ID'))
$txtClientId = New-Control TextBox 90 86 250 22
$txtClientId.Text = $script:Cfg.ClientId
$g1.Controls.Add($txtClientId)
$g1.Controls.Add((New-Control Label 352 89 80 20 'Client secret'))
$txtSecret = New-Control TextBox 436 86 284 22
$txtSecret.UseSystemPasswordChar = $true
if ($script:Cfg.ClientSecretEnc) { $txtSecret.Text = '(saved)' }
$g1.Controls.Add($txtSecret)

$btnLogin = New-Control Button 14 118 220 30 'Log in to BuildingConnected'
$btnLogout = New-Control Button 242 118 100 30 'Log out'
$lblRedirect = New-Control Label 360 116 360 34 ("Callback URL for your Autodesk app:`nhttp://localhost:{0}/callback" -f $script:Cfg.Port)
$lblRedirect.ForeColor = $gray
$g1.Controls.AddRange(@($btnLogin, $btnLogout, $lblRedirect))

$txtSearch = New-Control TextBox 14 158 200 22
$lblSearch = New-Control Label 218 161 40 20 'Find'
$lblSearch.ForeColor = $gray
$chkClosed = New-Control CheckBox 262 157 170 24 'Show closed projects'
$chkClosed.Checked = [bool]$script:Cfg.BcShowClosed
$btnAll = New-Control Button 466 156 80 26 'Select all'
$btnNone = New-Control Button 550 156 60 26 'Clear'
$btnReload = New-Control Button 614 156 108 26 'Reload list'
$g1.Controls.AddRange(@($txtSearch, $lblSearch, $chkClosed, $btnAll, $btnNone, $btnReload))

$clb = New-Control CheckedListBox 14 188 708 112
$clb.CheckOnClick = $true
$clb.IntegralHeight = $false
$g1.Controls.Add($clb)
$lblCount = New-Control Label 14 304 708 20 ''
$g1.Controls.Add($lblCount)

# ---------------------------------------------------------------- 2. SmartBid
$g2 = New-Control GroupBox 12 344 736 112 '2. SmartBid'
$g2.Font = $bold
$form.Controls.Add($g2)

$chkSb = New-Control CheckBox 14 22 400 22 'Track SmartBid (from bidder lists you export)'
$chkSb.Checked = [bool]$script:Cfg.SbEnabled
$g2.Controls.Add($chkSb)
$lblSbHelp = New-Control Label 14 46 706 32 ('In SmartBid, export a project''s bidder list (e.g. "All Bidders List") to Excel and save it in this folder. ' +
    'Each sync reads every file here. Save newer exports over the old file to keep a project up to date.')
$lblSbHelp.ForeColor = $gray
$g2.Controls.Add($lblSbHelp)
$g2.Controls.Add((New-Control Label 14 84 90 20 'Exports folder'))
$txtSbFolder = New-Control TextBox 106 81 420 22
$txtSbFolder.Text = $script:Cfg.SbImportFolder
$btnSbBrowse = New-Control Button 532 79 90 26 'Browse...'
$btnSbOpen = New-Control Button 628 79 94 26 'Open folder'
$g2.Controls.AddRange(@($txtSbFolder, $btnSbBrowse, $btnSbOpen))

# ---------------------------------------------------------------- 3. Folder and schedule
$g3 = New-Control GroupBox 12 462 736 118 '3. Where to save, and how often'
$g3.Font = $bold
$form.Controls.Add($g3)

$g3.Controls.Add((New-Control Label 14 28 90 20 'Save files to'))
$txtFolder = New-Control TextBox 106 25 520 22
$txtFolder.Text = $script:Cfg.ExportFolder
$btnBrowse = New-Control Button 632 23 90 26 'Browse...'
$g3.Controls.AddRange(@($txtFolder, $btnBrowse))

$chkSchedule = New-Control CheckBox 14 56 190 24 'Sync automatically every'
$chkSchedule.Checked = [bool]$script:Cfg.ScheduleEnabled
$numInterval = New-Control NumericUpDown 206 57 60 22
$numInterval.Minimum = 15; $numInterval.Maximum = 1440; $numInterval.Increment = 15
$numInterval.Value = [decimal]$script:Cfg.IntervalMinutes
$lblMin = New-Control Label 272 60 120 20 'minutes'
$chkNotify = New-Control CheckBox 14 84 420 24 'Show a Windows notification when bidders respond or bids arrive'
$chkNotify.Checked = [bool]$script:Cfg.NotifyOnChanges
$g3.Controls.AddRange(@($chkSchedule, $numInterval, $lblMin, $chkNotify))

# ---------------------------------------------------------------- status and buttons
$form.Controls.Add((New-Control Label 12 588 100 18 'Status'))
$txtStatus = New-Control TextBox 12 608 736 58
$txtStatus.Multiline = $true
$txtStatus.ReadOnly = $true
$txtStatus.ScrollBars = 'Vertical'
$form.Controls.Add($txtStatus)

$btnSave = New-Control Button 12 676 90 28 'Save'
$btnSync = New-Control Button 108 676 100 28 'Sync now'
$btnDash = New-Control Button 214 676 130 28 'Open dashboard'
$btnFolder = New-Control Button 350 676 120 28 'Open folder'
$btnLog = New-Control Button 476 676 90 28 'Open log'
$btnClose = New-Control Button 658 676 90 28 'Close'
$form.Controls.AddRange(@($btnSave, $btnSync, $btnDash, $btnFolder, $btnLog, $btnClose))
$form.AcceptButton = $btnSave
$form.CancelButton = $btnClose

# ---------------------------------------------------------------- behaviour

$script:Pump = { [System.Windows.Forms.Application]::DoEvents() }

function Update-Connection {
    if ((Test-ApiConfigured $script:Cfg) -and (Get-SavedToken)) {
        $lblConn.Text = 'Logged in.'; $lblConn.ForeColor = [System.Drawing.Color]::DarkGreen
    } else {
        $lblConn.Text = 'Not logged in yet.'; $lblConn.ForeColor = [System.Drawing.Color]::DarkRed
    }
}

function Get-ProjectLabel($p) {
    $label = (@($p.number, $p.name) | Where-Object { $_ }) -join '  '
    $extra = @()
    if ($p.bids_due) { $extra += 'bids due ' + ([string]$p.bids_due).Substring(0, [Math]::Min(10, ([string]$p.bids_due).Length)) }
    if ($p.state) { $extra += $p.state }
    if ($p.location) { $extra += $p.location }
    if ($extra.Count) { $label += '   (' + ($extra -join ', ') + ')' }
    return $label
}

function Update-ProjectList {
    $script:Filling = $true
    $clb.BeginUpdate()
    $clb.Items.Clear()
    $q = $txtSearch.Text.Trim().ToLower()
    $script:Shown.Clear()
    foreach ($p in $script:Available) {
        $picked = $script:Picked.Contains([string]$p.id)
        if (-not $p.active -and -not $chkClosed.Checked -and -not $picked) { continue }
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
    foreach ($b in @($btnLogin, $btnLogout, $btnReload, $btnSave, $btnSync)) { $b.Enabled = -not $On }
    if ($On) { $form.Cursor = [System.Windows.Forms.Cursors]::WaitCursor; $txtStatus.Text = $Message } else { $form.Cursor = [System.Windows.Forms.Cursors]::Default }
    Update-Enabled
    [System.Windows.Forms.Application]::DoEvents()
}

function Show-Error([string]$Text) {
    [System.Windows.Forms.MessageBox]::Show($Text, $script:AppName, 'OK', 'Warning') | Out-Null
}

# Copies the window's values into the settings. Returns $false (and explains) if something is missing.
function Read-Form([bool]$Strict) {
    $c = $script:Cfg
    $c.BcEnabled = $chkBc.Checked
    $c.ClientId = $txtClientId.Text.Trim()
    if ($txtSecret.Text -and $txtSecret.Text -ne '(saved)') { $c.ClientSecretEnc = Protect-Text $txtSecret.Text.Trim() }
    if (-not $txtSecret.Text) { $c.ClientSecretEnc = '' }
    $c.BcProjects = @($script:Picked | ForEach-Object { [string]$_ })
    if ($script:Picked.Count) { $c.BcProjectsChosen = $true }
    $c.BcShowClosed = $chkClosed.Checked
    $c.SbEnabled = $chkSb.Checked
    $c.SbImportFolder = $txtSbFolder.Text.Trim()
    $c.ExportFolder = $txtFolder.Text.Trim()
    $c.ScheduleEnabled = $chkSchedule.Checked
    $c.IntervalMinutes = [int]$numInterval.Value
    $c.NotifyOnChanges = $chkNotify.Checked
    if ($Strict) {
        if (-not $c.BcEnabled -and -not $c.SbEnabled) { Show-Error 'Tick "Track BuildingConnected", "Track SmartBid", or both.'; return $false }
        if (-not $c.ExportFolder) { Show-Error 'Choose a folder to save the files to.'; return $false }
        if ($c.BcEnabled -and -not @($c.BcProjects).Count) {
            Show-Error 'Tick at least one BuildingConnected project. If the list is empty, log in and click "Reload list". (Or untick "Track BuildingConnected".)'; return $false
        }
        if ($c.SbEnabled -and -not $c.SbImportFolder) { Show-Error 'Choose the folder where you save SmartBid exports.'; return $false }
    }
    return $true
}

function Save-All([bool]$Quiet = $false) {
    if (-not (Read-Form $true)) { return $false }
    try {
        foreach ($d in @($script:Cfg.ExportFolder, $(if ($script:Cfg.SbEnabled) { $script:Cfg.SbImportFolder }))) {
            if ($d -and -not (Test-Path -LiteralPath $d)) { New-Item -ItemType Directory -Path $d -Force | Out-Null }
        }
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
    Set-Busy $true 'Loading your projects from BuildingConnected...'
    try {
        [void](Read-Form $false); Save-Config $script:Cfg
        $script:Available = @(Get-BcProjects $script:Cfg)
        Save-BcSamples
        Update-ProjectList
        $txtStatus.Text = 'Found {0} BuildingConnected projects you can see. Tick the ones to track, then click Save.' -f $script:Available.Count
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

function Update-Enabled {
    foreach ($c in @($txtClientId, $txtSecret, $btnLogin, $btnLogout, $txtSearch, $chkClosed, $btnAll, $btnNone, $btnReload, $clb)) { $c.Enabled = $chkBc.Checked -and -not $script:Busy }
    foreach ($c in @($txtSbFolder, $btnSbBrowse, $btnSbOpen)) { $c.Enabled = $chkSb.Checked }
}

$clb.Add_ItemCheck({
    param($src, $e)
    if ($script:Filling) { return }
    $p = $script:Shown[$e.Index]
    if ($e.NewValue -eq [System.Windows.Forms.CheckState]::Checked) { [void]$script:Picked.Add([string]$p.id) }
    else { [void]$script:Picked.Remove([string]$p.id) }
    Update-Count
})
$txtSearch.Add_TextChanged({ Update-ProjectList })
$chkClosed.Add_CheckedChanged({ Update-ProjectList })
$chkBc.Add_CheckedChanged({ Update-Enabled })
$chkSb.Add_CheckedChanged({ Update-Enabled })
$btnAll.Add_Click({ foreach ($p in $script:Shown) { [void]$script:Picked.Add([string]$p.id) }; Update-ProjectList })
$btnNone.Add_Click({ $script:Picked.Clear(); Update-ProjectList })
$btnReload.Add_Click({ Invoke-ReloadProjects })

$btnLogin.Add_Click({
    [void](Read-Form $false)
    if (-not (Test-ApiConfigured $script:Cfg)) { Show-Error 'Enter the Client ID and Client secret of your Autodesk app first (see README).'; return }
    Save-Config $script:Cfg
    $txtSecret.Text = '(saved)'
    Set-Busy $true 'Your browser is opening the Autodesk login. Log in and click Allow, then come back here (up to 5 minutes).'
    try {
        [void](Invoke-ApiLogin $script:Cfg $script:Pump)
        Update-Connection
        Set-Busy $false
        Invoke-ReloadProjects
    } catch {
        Set-Busy $false
        $txtStatus.Text = 'Login did not finish: ' + (Get-ErrorText $_)
    }
})

$btnLogout.Add_Click({
    Remove-Logins
    Update-Connection
    $txtStatus.Text = 'Logged out. BuildingConnected will not sync until you log in again.'
})

function Select-Folder([System.Windows.Forms.TextBox]$Box, [string]$Description) {
    $d = New-Object System.Windows.Forms.FolderBrowserDialog
    $d.Description = $Description
    if ($Box.Text -and (Test-Path -LiteralPath $Box.Text)) { $d.SelectedPath = $Box.Text }
    if ($d.ShowDialog($form) -eq 'OK') { $Box.Text = $d.SelectedPath }
}
function Open-Folder([string]$f) {
    if ($f -and -not (Test-Path -LiteralPath $f)) { try { New-Item -ItemType Directory -Path $f -Force | Out-Null } catch { } }
    if ($f -and (Test-Path -LiteralPath $f)) { Start-Process explorer.exe -ArgumentList ('"{0}"' -f $f) } else { Show-Error "Couldn't open that folder." }
}

$btnBrowse.Add_Click({ Select-Folder $txtFolder 'Choose where to save the spreadsheets and the dashboard' })
$btnSbBrowse.Add_Click({ Select-Folder $txtSbFolder 'Choose the folder where you save SmartBid exports' })
$btnSbOpen.Add_Click({ Open-Folder $txtSbFolder.Text.Trim() })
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
$btnFolder.Add_Click({ Open-Folder $txtFolder.Text.Trim() })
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
    Update-Enabled
    Update-StatusBox
    if (-not (Get-Status)) {
        $txtStatus.Text = 'Start here: tick BuildingConnected and/or SmartBid. For BuildingConnected, enter your Autodesk app keys and click "Log in to BuildingConnected".'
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
