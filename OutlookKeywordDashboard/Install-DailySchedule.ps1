<#
  Sets Windows to run the keyword scan every day and email you the new matches.
    .\Install-DailySchedule.ps1                 # every day at 7:45 AM
    .\Install-DailySchedule.ps1 -Time "4:30PM"  # pick your own time
    .\Install-DailySchedule.ps1 -Remove         # turn it off
  It runs only while you're signed in to Windows, because it uses your Outlook.
#>
param(
    [string]$Time = '7:45AM',
    [switch]$Remove
)
$ErrorActionPreference = 'Stop'
$taskName = 'Outlook Keyword Dashboard'

if ($Remove) {
    Unregister-ScheduledTask -TaskName $taskName -Confirm:$false
    Write-Host "Removed the daily scan."
    return
}

$script = Join-Path $PSScriptRoot 'Run-Dashboard.ps1'
$action = New-ScheduledTaskAction -Execute 'powershell.exe' `
    -Argument "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$script`" -EmailReport -NoOpen" `
    -WorkingDirectory $PSScriptRoot
$trigger  = New-ScheduledTaskTrigger -Daily -At $Time
$settings = New-ScheduledTaskSettingsSet -StartWhenAvailable -ExecutionTimeLimit (New-TimeSpan -Hours 1)

Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $trigger -Settings $settings `
    -Description 'Scans Outlook for keywords and emails a summary of new matches.' -Force | Out-Null
Write-Host "Done. The scan will run every day at $Time and email you any new matches."
Write-Host "To turn it off: .\Install-DailySchedule.ps1 -Remove"
