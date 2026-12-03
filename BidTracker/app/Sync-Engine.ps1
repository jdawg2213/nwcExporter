# Sync-Engine.ps1 - one sync. Run by the scheduled task, "Sync now", or the settings window.
#   -Manual          started by you (shows a notification when done)
#   -OpenDashboard   just open the dashboard in your browser
param([switch]$Manual, [switch]$OpenDashboard)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Common.ps1')
. (Join-Path $PSScriptRoot 'BuildingConnected.ps1')
. (Join-Path $PSScriptRoot 'SmartBid.ps1')
. (Join-Path $PSScriptRoot 'Tracker.ps1')

$cfg = Get-Config

if ($OpenDashboard) {
    $dash = Get-DashboardPath $cfg
    if (Test-Path -LiteralPath $dash) { Start-Process $dash }
    else {
        Add-Type -AssemblyName System.Windows.Forms
        [System.Windows.Forms.MessageBox]::Show("There's no dashboard yet.`n`nOpen 'Bid Tracker Settings' from the Start menu, set up BuildingConnected and/or SmartBid, and click 'Sync now'.",
            $script:AppName, 'OK', 'Information') | Out-Null
    }
    exit 0
}

# Only one sync at a time.
$mutex = New-Object System.Threading.Mutex($false, 'Local\BidTracker-Sync')
if (-not $mutex.WaitOne(0)) {
    if ($Manual) { Show-Notification $script:AppName 'A sync is already running.' }
    exit 0
}
try {
    Remove-OldLogs
    Write-Status 'running' 'Starting...'
    $result = Invoke-TrackerSync $cfg { param($m) Write-Status 'running' $m }
    $extra = @{ New = $result.New; Updated = $result.Updated; Removed = $result.Removed; Warnings = @($result.Warnings) }
    Write-Status 'ok' $result.Message $extra
    $changes = $result.New + $result.Updated + $result.Removed
    if ($cfg.NotifyOnChanges -and $changes -gt 0 -and -not $result.FirstRun) {
        $parts = @()
        if ($result.Bids) { $parts += "$($result.Bids) bids received" }
        if ($result.Bidding) { $parts += "$($result.Bidding) now bidding" }
        if ($result.Declined) { $parts += "$($result.Declined) declined" }
        $parts += ("{0} changes in all" -f $changes)
        Show-Notification 'Bid Tracker: bidder updates' (($parts -join ', ') + ". Open 'Bid Tracker' from the Start menu to see them.")
    } elseif ($Manual) {
        Show-Notification $script:AppName $result.Message
    }
}
catch {
    $msg = Get-ErrorText $_
    Write-Log ("Sync failed: {0}" -f $msg) 'ERROR'
    Write-Log ($_.ScriptStackTrace) 'ERROR'
    Write-Status 'error' $msg
    if ($Manual -or $cfg.NotifyOnErrors) { Show-Notification 'Bid Tracker: sync failed' $msg 'Warning' }
    exit 1
}
finally {
    $mutex.ReleaseMutex()
    $mutex.Dispose()
}
