# Test harness: runs the real Bid Tracker scripts against the fake BuildingConnected API
# (tests/fake_bc.py on port 9901) and sample SmartBid exports, with stand-ins for the Windows-only
# parts, so it also runs under PowerShell 7 on Linux or macOS.
#   pwsh harness.ps1 login | projects | sync
# Test files go to $env:TRACKER_TEST_DIR (default: a "work" folder next to this script).
param([string]$Step)
$ErrorActionPreference = 'Stop'
$S = $env:TRACKER_TEST_DIR
if (-not $S) { $S = Join-Path $PSScriptRoot 'work' }
New-Item -ItemType Directory -Path $S -Force | Out-Null
$env:LOCALAPPDATA = Join-Path $S 'local'
$app = Join-Path $PSScriptRoot '../app'
. (Join-Path $app 'Common.ps1'); . (Join-Path $app 'BuildingConnected.ps1'); . (Join-Path $app 'SmartBid.ps1'); . (Join-Path $app 'Tracker.ps1')

$script:TemplatePath = Join-Path $app 'dashboard.html'
function Protect-Text([string]$Text) { [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($Text)) }
function Unprotect-Text([string]$Data) { if (-not $Data) { return '' }; [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($Data)) }
function Start-Process {
    param([Parameter(Position = 0)]$FilePath, $ArgumentList)
    # "The user's browser": curl follows the Autodesk login redirects back to the tracker.
    $curl = 'curl'; if ($env:OS -eq 'Windows_NT') { $curl = 'curl.exe' }   # (in Windows PowerShell, "curl" is a different command)
    Microsoft.PowerShell.Management\Start-Process -FilePath $curl -ArgumentList @(
        '-s', '-L', '--noproxy', '"*"', '--max-time', '10', '-o', ('"{0}"' -f (Join-Path $S 'browser.html')), ('"{0}"' -f $FilePath))
}

$base = 'http://127.0.0.1:9901'
$cfg = New-DefaultConfig
$cfg.ApsUrl = $base; $cfg.BcApiUrl = "$base/construction/buildingconnected/v2"; $cfg.BcWebUrl = 'https://app.buildingconnected.com'
$cfg.Port = 8769
$cfg.ClientId = 'x'; $cfg.ClientSecretEnc = (Protect-Text 'y')
$cfg.BcProjects = @('p1', 'p2'); $cfg.BcProjectsChosen = $true
$cfg.SbEnabled = $true; $cfg.SbImportFolder = Join-Path $S 'sb'
$cfg.ExportFolder = Join-Path $S 'out'
Save-Config $cfg
$cfg = Get-Config

switch ($Step) {
    'login' { [void](Invoke-ApiLogin $cfg $null 30); "token saved: " + [bool](Get-SavedToken) }
    'projects' {
        $list = Get-BcProjects $cfg
        "count: " + @($list).Count
        foreach ($p in $list) { "  {0} {1} | {2} | active={3} | due {4}" -f $p.id, $p.number, $p.name, $p.active, $p.bids_due }
    }
    'expire' {   # pretend the access token expired, to exercise the refresh
        $t = Get-SavedToken; $t.obtained_at = 0; Save-SecretFile $script:TokenPath $t; 'token expired'
    }
    default { (Invoke-TrackerSync $cfg { param($m) "  progress: $m" | Write-Host }).Message }
}
