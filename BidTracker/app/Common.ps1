# Common.ps1 - shared settings and helpers for "Bid Tracker"
# Compatible with Windows PowerShell 5.1 (built into Windows 10/11).

# Windows PowerShell 5.1 can serialize arrays as {"value":[...],"Count":n}; this prevents that.
Remove-TypeData System.Array -ErrorAction SilentlyContinue

$script:AppName      = 'Bid Tracker'
$script:AppVersion   = '1.0.0'
$script:TaskName     = 'Bid Tracker Sync'
$script:AppRoot      = Join-Path $env:LOCALAPPDATA 'BidTracker'
$script:AppDir       = Join-Path $script:AppRoot 'app'
$script:DataDir      = Join-Path $script:AppRoot 'data'
$script:LogDir       = Join-Path $script:DataDir 'logs'
$script:ConfigPath   = Join-Path $script:DataDir 'config.json'
$script:StatusPath   = Join-Path $script:DataDir 'status.json'
$script:StatePath    = Join-Path $script:DataDir 'state.json'
$script:HistoryPath  = Join-Path $script:DataDir 'history.json'
$script:ProjectsPath = Join-Path $script:DataDir 'bc-projects.json'
$script:LatestPath   = Join-Path $script:DataDir 'latest.json'
$script:SamplePath   = Join-Path $script:DataDir 'bc-sample.json'
$script:TokenPath    = Join-Path $script:DataDir 'bc-token.dat'
$script:LauncherPath = Join-Path $script:AppDir 'Launcher.vbs'
$script:TemplatePath = Join-Path $script:AppDir 'dashboard.html'

function Initialize-DataDir {
    foreach ($d in @($script:DataDir, $script:LogDir)) {
        if (-not (Test-Path -LiteralPath $d)) { New-Item -ItemType Directory -Path $d -Force | Out-Null }
    }
}

function Get-ErrorText($err) {
    $e = $err
    if ($e -is [System.Management.Automation.ErrorRecord]) { $e = $e.Exception }
    while ($e -and $e.InnerException) { $e = $e.InnerException }
    if ($e) { return $e.Message }
    return [string]$err
}

function Write-Log([string]$Message, [string]$Level = 'INFO') {
    $line = '{0} [{1}] {2}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $Level, $Message
    try {
        Initialize-DataDir
        $file = Join-Path $script:LogDir ('tracker-{0}.log' -f (Get-Date -Format 'yyyy-MM-dd'))
        Add-Content -LiteralPath $file -Value $line -Encoding UTF8
    } catch { }
}

function Get-TodayLogPath {
    return (Join-Path $script:LogDir ('tracker-{0}.log' -f (Get-Date -Format 'yyyy-MM-dd')))
}

function Remove-OldLogs([int]$KeepDays = 30) {
    try {
        $cutoff = (Get-Date).AddDays(-$KeepDays)
        Get-ChildItem -LiteralPath $script:LogDir -Filter 'tracker-*.log' -File -ErrorAction SilentlyContinue |
            Where-Object { $_.LastWriteTime -lt $cutoff } |
            Remove-Item -Force -ErrorAction SilentlyContinue
    } catch { }
}

function Write-AtomicText([string]$Path, [string]$Text) {
    $tmp = "$Path.tmp"
    [System.IO.File]::WriteAllText($tmp, $Text, (New-Object System.Text.UTF8Encoding($false)))
    try {
        if ([System.IO.File]::Exists($Path)) { [System.IO.File]::Replace($tmp, $Path, $null) }
        else { [System.IO.File]::Move($tmp, $Path) }
    } catch {
        Copy-Item -LiteralPath $tmp -Destination $Path -Force
        Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue
    }
}

function Read-JsonFile([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return $null }
    try { return ([System.IO.File]::ReadAllText($Path, [System.Text.Encoding]::UTF8) | ConvertFrom-Json) }
    catch { Write-Log ("Couldn't read {0}: {1}" -f $Path, (Get-ErrorText $_)) 'WARN'; return $null }
}

function Write-JsonFile([string]$Path, $Object, [int]$Depth = 8) {
    Write-AtomicText $Path (ConvertTo-Json -InputObject $Object -Depth $Depth -Compress)
}

# ---------------------------------------------------------------- secrets
# The login token is encrypted with Windows (DPAPI), so only you, on this PC, can read it.

function Protect-Text([string]$Text) {
    Add-Type -AssemblyName System.Security
    $bytes = [System.Text.Encoding]::UTF8.GetBytes($Text)
    $enc = [System.Security.Cryptography.ProtectedData]::Protect($bytes, $null, [System.Security.Cryptography.DataProtectionScope]::CurrentUser)
    return [Convert]::ToBase64String($enc)
}

function Unprotect-Text([string]$Data) {
    if (-not $Data) { return '' }
    Add-Type -AssemblyName System.Security
    try {
        $bytes = [System.Security.Cryptography.ProtectedData]::Unprotect([Convert]::FromBase64String($Data), $null, [System.Security.Cryptography.DataProtectionScope]::CurrentUser)
        return [System.Text.Encoding]::UTF8.GetString($bytes)
    } catch { return '' }
}

function Save-SecretFile([string]$Path, $Object) {
    Initialize-DataDir
    Write-AtomicText $Path (Protect-Text (ConvertTo-Json -InputObject $Object -Depth 6 -Compress))
}

function Read-SecretFile([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return $null }
    $text = Unprotect-Text ([System.IO.File]::ReadAllText($Path))
    if (-not $text) { return $null }
    try { return ($text | ConvertFrom-Json) } catch { return $null }
}

# ---------------------------------------------------------------- settings

function New-DefaultConfig {
    $docs = [Environment]::GetFolderPath('MyDocuments')
    if (-not $docs) { $docs = $env:USERPROFILE }
    if (-not $docs) { $docs = $HOME }
    $out = Join-Path $docs 'Bid Tracker'
    return [pscustomobject]@{
        Version           = 1
        # BuildingConnected (official Autodesk API)
        BcEnabled         = $true
        ClientId          = ''
        ClientSecretEnc   = ''
        BcProjects        = @()           # BuildingConnected project ids (text)
        BcProjectsChosen  = $false
        BcShowClosed      = $false
        # SmartBid (reads the bidder lists you export from SmartBid)
        SbEnabled         = $false
        SbImportFolder    = (Join-Path $out 'SmartBid exports')
        # Output and schedule
        ExportFolder      = $out
        ScheduleEnabled   = $true
        IntervalMinutes   = 60
        NotifyOnChanges   = $true
        NotifyOnErrors    = $true
        LowCoverage       = 3             # a bid package due soon with fewer bidders than this is flagged
        Port              = 8766
        ApsUrl            = 'https://developer.api.autodesk.com'
        BcApiUrl          = 'https://developer.api.autodesk.com/construction/buildingconnected/v2'
        BcWebUrl          = 'https://app.buildingconnected.com'
        BcLinkPattern     = '{web}/projects/{projectId}/bid-packages/{bidPackageId}'
        Scope             = 'data:read'
    }
}

function Get-Config {
    Initialize-DataDir
    $cfg = New-DefaultConfig
    $loaded = Read-JsonFile $script:ConfigPath
    if ($loaded) {
        foreach ($p in $loaded.PSObject.Properties) {
            if ($cfg.PSObject.Properties[$p.Name]) { $cfg.($p.Name) = $p.Value }
        }
    }
    $cfg.BcProjects = @(@($cfg.BcProjects) | Where-Object { $_ } | ForEach-Object { [string]$_ })
    foreach ($k in 'ApsUrl', 'BcApiUrl', 'BcWebUrl') { $cfg.$k = ([string]$cfg.$k).TrimEnd('/') }
    $n = 60
    try { $n = [int]$cfg.IntervalMinutes } catch { }
    if ($n -lt 15) { $n = 15 }
    if ($n -gt 1440) { $n = 1440 }
    $cfg.IntervalMinutes = $n
    return $cfg
}

function Save-Config($cfg) {
    Initialize-DataDir
    $cfg.BcProjects = @($cfg.BcProjects)
    Write-AtomicText $script:ConfigPath (ConvertTo-Json -InputObject $cfg -Depth 6)
}

function Get-ClientSecret($cfg) { return (Unprotect-Text $cfg.ClientSecretEnc) }

function Test-ApiConfigured($cfg) { return [bool]($cfg.ClientId -and $cfg.ClientSecretEnc) }

# ---------------------------------------------------------------- status

function Write-Status([string]$State, [string]$Message, $Extra = $null) {
    $s = [ordered]@{ State = $State; Message = $Message; Time = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss') }
    if ($Extra) { foreach ($k in $Extra.Keys) { $s[$k] = $Extra[$k] } }
    try { Initialize-DataDir; Write-AtomicText $script:StatusPath (ConvertTo-Json -InputObject $s -Depth 4) } catch { }
}

function Get-Status { return (Read-JsonFile $script:StatusPath) }

# ---------------------------------------------------------------- schedule

function Remove-SyncSchedule {
    $removed = $false
    try {
        $t = Get-ScheduledTask -TaskName $script:TaskName -ErrorAction SilentlyContinue
        if ($t) { Unregister-ScheduledTask -TaskName $script:TaskName -Confirm:$false -ErrorAction Stop; $removed = $true }
    } catch { }
    if (-not $removed) {
        try { Start-Process -FilePath 'schtasks.exe' -ArgumentList ('/Delete /F /TN "{0}"' -f $script:TaskName) -WindowStyle Hidden -Wait | Out-Null } catch { }
    }
}

function Set-SyncSchedule($cfg) {
    if (-not $cfg.ScheduleEnabled) {
        Remove-SyncSchedule
        return 'Automatic sync is off. Use "Sync now" to update.'
    }
    $n = [int]$cfg.IntervalMinutes
    try {
        $action   = New-ScheduledTaskAction -Execute 'wscript.exe' -Argument ('"{0}" sync' -f $script:LauncherPath)
        $trigger  = New-ScheduledTaskTrigger -Daily -At '00:00'
        $rep      = New-ScheduledTaskTrigger -Once -At '00:00' -RepetitionInterval (New-TimeSpan -Minutes $n) -RepetitionDuration (New-TimeSpan -Days 1)
        $trigger.Repetition = $rep.Repetition
        $settings = New-ScheduledTaskSettingsSet -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
                        -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Hours 2)
        $user     = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name
        $principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Limited
        Register-ScheduledTask -TaskName $script:TaskName -Action $action -Trigger $trigger -Settings $settings `
            -Principal $principal -Description 'Checks BuildingConnected and SmartBid for bidder responses and bid package changes.' `
            -Force -ErrorAction Stop | Out-Null
    } catch {
        $first = Get-ErrorText $_
        Write-Log "Register-ScheduledTask failed ($first); trying schtasks.exe instead." 'WARN'
        $tr = 'wscript.exe \"{0}\" sync' -f $script:LauncherPath
        $argLine = '/Create /F /SC MINUTE /MO {0} /TN "{1}" /TR "{2}"' -f $n, $script:TaskName, $tr
        $p = Start-Process -FilePath 'schtasks.exe' -ArgumentList $argLine -WindowStyle Hidden -Wait -PassThru
        if ($p.ExitCode -ne 0) { throw "Windows would not create the scheduled task. $first" }
    }
    return ("Automatic sync is on: every {0} minutes while you're signed in to Windows." -f $n)
}

# ---------------------------------------------------------------- notifications

function Show-Notification([string]$Title, [string]$Text, [string]$Kind = 'Info') {
    try {
        Add-Type -AssemblyName System.Windows.Forms, System.Drawing
        $ni = New-Object System.Windows.Forms.NotifyIcon
        if ($Kind -eq 'Warning') {
            $ni.Icon = [System.Drawing.SystemIcons]::Warning
            $ni.BalloonTipIcon = [System.Windows.Forms.ToolTipIcon]::Warning
        } else {
            $ni.Icon = [System.Drawing.SystemIcons]::Information
            $ni.BalloonTipIcon = [System.Windows.Forms.ToolTipIcon]::Info
        }
        $ni.Text = $script:AppName
        $ni.BalloonTipTitle = $Title
        $ni.BalloonTipText = $Text
        $ni.Visible = $true
        $ni.ShowBalloonTip(10000)
        Start-Sleep -Seconds 8
        $ni.Dispose()
    } catch { }
}

function Get-DashboardPath($cfg) { return (Join-Path $cfg.ExportFolder 'Dashboard.html') }
