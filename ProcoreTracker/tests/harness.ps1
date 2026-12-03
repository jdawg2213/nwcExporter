# Test harness: runs the real Procore Tracker scripts against the fake Procore
# (procore-tracker/tests/fake_procore.py on port 9900), with stand-ins for the Windows-only parts,
# so it also runs under PowerShell 7 on Linux or macOS.
#   pwsh harness.ps1 api-login | edge-login | projects | sync | edge-only | no-coord
# Test files go to $env:TRACKER_TEST_DIR (default: a "work" folder next to this script).
param([string]$Step)
$ErrorActionPreference = 'Stop'
$S = $env:TRACKER_TEST_DIR
if (-not $S) { $S = Join-Path $PSScriptRoot 'work' }
New-Item -ItemType Directory -Path $S -Force | Out-Null
$env:LOCALAPPDATA = Join-Path $S 'local'
$app = Join-Path $PSScriptRoot '../app'
. (Join-Path $app 'Common.ps1'); . (Join-Path $app 'Procore.ps1'); . (Join-Path $app 'Tracker.ps1')

$script:TemplatePath = Join-Path $app 'dashboard.html'
function Protect-Text([string]$Text) { [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($Text)) }
function Unprotect-Text([string]$Data) { if (-not $Data) { return '' }; [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($Data)) }
function Find-Edge { if ($env:TEST_CHROMIUM) { $env:TEST_CHROMIUM } else { '/opt/pw-browsers/chromium' } }
function Start-Process {
    param([Parameter(Position = 0)]$FilePath, $ArgumentList)
    if ($FilePath -like 'http*') {   # "the user's browser" follows the Procore login redirects
        & sh -c "sleep 1; curl -s -L --noproxy '*' --max-time 10 '$FilePath' > '$S/browser.html' 2>&1 &"
    } else {                          # "Edge": headless Chromium
        & sh -c ("'$FilePath' --headless=new --no-sandbox " + ($ArgumentList -join ' ') + " > '$S/chromium.log' 2>&1 &")
    }
}

$cfg = New-DefaultConfig
$cfg.LoginUrl = 'http://127.0.0.1:9900'; $cfg.ApiUrl = 'http://127.0.0.1:9900'; $cfg.WebUrl = 'http://127.0.0.1:9900'
$cfg.Port = 8768; $cfg.EdgeDebugPort = 9334
$cfg.ExportFolder = Join-Path $S 'out'
$cfg.ClientId = 'x'; $cfg.ClientSecretEnc = (Protect-Text 'y')
$cfg.Projects = @(101, 103, 201); $cfg.ProjectsChosen = $true
if ($Step -eq 'edge-only') { $cfg.ClientId = ''; $cfg.ClientSecretEnc = '' }
if ($Step -eq 'no-coord') { $cfg.Modules = @('rfi', 'submittal'); $cfg.Projects = @(101, 102, 103, 201) }
Save-Config $cfg
$cfg = Get-Config

switch -Wildcard ($Step) {
    'api-login' { Invoke-ApiLogin $cfg $null 30; "token saved: " + [bool](Get-SavedToken) }
    'edge-login' { Invoke-EdgeLogin $cfg $null 60; "edge login saved: " + [bool](Get-SavedCookies) }
    'projects' {
        $s = Open-ProcoreSession $cfg; "session: " + $s.Kind
        $w = New-Object System.Collections.ArrayList
        $list = Get-ProcoreProjects $s $cfg $w
        "count: " + @($list).Count
        foreach ($p in $list) { "  {0} {1} | {2} | {3} | active={4}" -f $p.id, $p.number, $p.name, $p.company, $p.active }
    }
    default { (Invoke-TrackerSync $cfg { param($m) "  progress: $m" | Write-Host }).Message }
}
