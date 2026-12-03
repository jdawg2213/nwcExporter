# Tracker.ps1 - reads BuildingConnected and the SmartBid exports, works out what is new or changed,
# and writes the spreadsheets and the dashboard.

$script:InviteColumns = @('Source', 'Project Number', 'Project', 'Bid Package', 'Bids Due', 'Bidder', 'Contact', 'Email', 'Phone',
                          'Response', 'Source Status', 'Last Viewed', 'Invited', 'Bid Amount', 'Bid Submitted',
                          'Change', 'Changed Fields', 'Last Changed', 'Link')
$script:PackageColumns = @('Source', 'Project Number', 'Project', 'Bid Package', 'Bids Due', 'State',
                           'Invited', 'Viewed', 'Bidding', 'Undecided', 'Declined', 'No Response', 'Bids Received',
                           'Change', 'Changed Fields', 'Last Changed', 'Link')
$script:EventColumns = @('Detected', 'Change', 'Kind', 'Source', 'Project', 'Bid Package', 'Bidder', 'Response', 'Bid Amount',
                         'Bids Due', 'Changed Fields', 'Link')
# A change in any of these counts as an update.
$script:InviteTracked = @('Response', 'Bid Amount', 'Bid Submitted', 'Bid Package', 'Contact')
$script:PackageTracked = @('Bid Package', 'Bids Due', 'State')
$script:Responses = @('Bid submitted', 'Bidding', 'Undecided', 'Declined', 'Viewed', 'No response')
$script:HistoryKeep = 5000
$script:HistoryInDashboard = 3000

# ---------------------------------------------------------------- text helpers

# Dates and times as local time, 'yyyy-MM-ddTHH:mm' (or 'yyyy-MM-dd' for a plain date).
function Get-DateTimeText($v) {
    if ($null -eq $v -or "$v" -eq '') { return '' }
    if ($v -is [datetime]) {
        if ($v.Kind -eq [DateTimeKind]::Utc) { $v = $v.ToLocalTime() }
        return $v.ToString('yyyy-MM-ddTHH:mm')
    }
    if ($v -is [datetimeoffset]) { return $v.LocalDateTime.ToString('yyyy-MM-ddTHH:mm') }
    $s = ([string]$v).Trim()
    if ($s -match '^\d{4}-\d\d-\d\d$') { return $s }
    $dto = [DateTimeOffset]::MinValue
    if ([DateTimeOffset]::TryParse($s, [System.Globalization.CultureInfo]::InvariantCulture, [System.Globalization.DateTimeStyles]::AssumeLocal, [ref]$dto)) {
        return $dto.LocalDateTime.ToString('yyyy-MM-ddTHH:mm')
    }
    return $s
}

function Get-DateText($v) {
    $s = Get-DateTimeText $v
    if ($s -match '^\d{4}-\d\d-\d\d') { return $s.Substring(0, 10) }
    return $s
}

function Get-IsoText($v) { return (Get-DateTimeText $v) }

# 'NOT_BIDDING' -> 'Not Bidding'
function Get-StatusLabel([string]$s) {
    if (-not $s) { return '' }
    if ($s -ceq $s.ToUpper() -or $s -ceq $s.ToLower()) {
        return (Get-Culture).TextInfo.ToTitleCase($s.ToLower().Replace('_', ' ').Replace('-', ' '))
    }
    return $s
}

# Plain number for the spreadsheets ('125000.5'); the dashboard formats it. Leaves other text as is.
function Format-Money($v) {
    if ($null -eq $v) { return '' }
    $s = ([string]$v).Trim()
    $clean = $s -replace '[\$,\s]|USD', ''
    $d = 0.0
    if ($clean -and [double]::TryParse($clean, [System.Globalization.NumberStyles]::Float, [System.Globalization.CultureInfo]::InvariantCulture, [ref]$d)) {
        return $d.ToString('0.##', [System.Globalization.CultureInfo]::InvariantCulture)
    }
    return $s
}

# Turns whatever BuildingConnected or SmartBid calls a bidder's response into one of $script:Responses.
function Get-ResponseCategory([string]$raw) {
    $s = ([string]$raw).Trim().ToLower().Replace('_', ' ').Replace('-', ' ')
    if (-not $s) { return 'No response' }
    if ($s -match 'declin|not bid|no bid|won.?t bid|will not|not interested|pass|regret|^no$|^n$|not submitting|withdr') { return 'Declined' }
    if ($s -match 'submit|received|bid in|^bid$|bid placed|^bids?$|proposal|quoted|^won$|award|lost|leveled|^winner') { return 'Bid submitted' }
    if ($s -match 'accept|bidding|will bid|intend|^yes$|^y$|plan|interested|attending') { return 'Bidding' }
    if ($s -match 'undecid|maybe|tentative|consider|unsure|not sure|pending decision') { return 'Undecided' }
    if ($s -match 'view|open|read|download|seen|accessed') { return 'Viewed' }
    if ($s -match 'invit|pending|no response|not viewed|unread|sent|awaiting|none|^new$|not responded|delivered') { return 'No response' }
    return (Get-StatusLabel $raw)
}

function Get-ResponseRank([string]$r) {
    switch ($r) { 'Bid submitted' { 6 } 'Bidding' { 5 } 'Declined' { 4 } 'Undecided' { 3 } 'Viewed' { 2 } default { 1 } }
}

# ---------------------------------------------------------------- records

function New-PackageRecord([string]$Source, [string]$Number, [string]$Project, [string]$ProjectKey, [string]$Key,
                           [string]$Name, [string]$Due, [string]$State, [string]$Link) {
    return [ordered]@{
        'Kind' = 'Bid package'; 'Source' = $Source; 'Project Number' = $Number; 'Project' = $Project; 'Project Key' = $ProjectKey
        'Bid Package' = $Name; 'Package Key' = $Key; 'Bids Due' = $Due; 'State' = $State; 'Link' = $Link; 'Key' = $Key
        'Invited' = 0; 'Viewed' = 0; 'Bidding' = 0; 'Undecided' = 0; 'Declined' = 0; 'No Response' = 0; 'Bids Received' = 0
        'Change' = ''; 'Changed Fields' = ''; 'Last Changed' = ''; 'File' = ''
    }
}

function New-InviteRecord($Package, [string]$Company, [string]$Contact, [string]$Email, [string]$Phone,
                          [string]$Response, [string]$SourceStatus, [string]$Key) {
    return [ordered]@{
        'Kind' = 'Bidder'; 'Source' = $Package['Source']; 'Project Number' = $Package['Project Number']; 'Project' = $Package['Project']
        'Project Key' = $Package['Project Key']; 'Bid Package' = $Package['Bid Package']; 'Package Key' = $Package['Package Key']
        'Bids Due' = $Package['Bids Due']; 'Bidder' = $Company; 'Contact' = $Contact; 'Email' = $Email; 'Phone' = $Phone
        'Response' = $Response; 'Source Status' = $SourceStatus; 'Last Viewed' = ''; 'Invited' = ''; 'Bid Amount' = ''; 'Bid Submitted' = ''
        'Link' = $Package['Link']; 'Key' = $Key; 'Change' = ''; 'Changed Fields' = ''; 'Last Changed' = ''
    }
}

function ConvertTo-Dict($o) {
    if ($o -is [System.Collections.IDictionary]) { return $o }
    $d = [ordered]@{}
    foreach ($p in $o.PSObject.Properties) { if ($p.Value -is [datetime]) { $d[$p.Name] = ConvertTo-PlainText $p.Value } else { $d[$p.Name] = $p.Value } }
    return $d
}

# Fills in each bid package's counts of bidders by response.
function Update-PackageCounts($Packages, $Invites) {
    $byKey = @{}
    foreach ($p in $Packages) {
        foreach ($f in 'Invited', 'Viewed', 'Bidding', 'Undecided', 'Declined', 'No Response', 'Bids Received') { $p[$f] = 0 }
        $byKey[$p['Package Key']] = $p
    }
    foreach ($i in $Invites) {
        $p = $byKey[$i['Package Key']]
        if (-not $p) { continue }
        $p['Invited']++
        switch ($i['Response']) {
            'Bid submitted' { $p['Bids Received']++ }
            'Bidding'       { $p['Bidding']++ }
            'Undecided'     { $p['Undecided']++ }
            'Declined'      { $p['Declined']++ }
            'Viewed'        { $p['Viewed']++ }
            default         { $p['No Response']++ }
        }
    }
}

# ---------------------------------------------------------------- change detection

function Get-Scope([string]$Key) { $parts = $Key.Split(':'); return ($parts[0] + ':' + $parts[1]) }

# PowerShell 7 turns date text it reads back from the tracker's own files into dates; this turns
# them back into the same text (all of the tracker's own times are written as yyyy-MM-ddTHH:mm:ss).
function ConvertTo-PlainText($v) {
    if ($v -is [datetime]) { return $v.ToString('yyyy-MM-ddTHH:mm:ss') }
    return [string]$v
}

function Get-Prop($obj, [string]$Name) {
    if ($null -eq $obj) { return '' }
    if ($obj -is [System.Collections.IDictionary]) { return (ConvertTo-PlainText $obj[$Name]) }
    if ($obj.PSObject.Properties[$Name]) { return (ConvertTo-PlainText $obj.$Name) }
    return ''
}

function New-ChangeEvent($r, [string]$Change, [string]$Desc, [string]$When) {
    $e = [ordered]@{ 'Detected' = $When; 'Change' = $Change }
    foreach ($k in 'Kind', 'Source', 'Project', 'Project Key', 'Bid Package', 'Package Key', 'Bidder', 'Response', 'Bid Amount', 'Bids Due', 'Link', 'Key') {
        $e[$k] = Get-Prop $r $k
    }
    $e['Changed Fields'] = $Desc
    return $e
}

function Read-State {
    $state = @{ Invites = @{}; Packages = @{}; Scopes = @() }
    $s = Read-JsonFile $script:StatePath
    if ($s) {
        if ($s.invites) { foreach ($p in $s.invites.PSObject.Properties) { $state.Invites[$p.Name] = $p.Value } }
        if ($s.packages) { foreach ($p in $s.packages.PSObject.Properties) { $state.Packages[$p.Name] = $p.Value } }
        $state.Scopes = @($s.scopes)
    }
    return $state
}

function Save-State($State) {
    Write-JsonFile $script:StatePath ([ordered]@{ invites = $State.Invites; packages = $State.Packages; scopes = @($State.Scopes) })
}

# Compares this sync's records with the last sync's. Projects seen for the first time are only
# recorded as the starting point, so adding a project doesn't flag all its bidders as new.
function Compare-Records($Records, [hashtable]$Store, [string[]]$Tracked, [hashtable]$Known, [hashtable]$FetchedScopes, [string]$SyncedAt) {
    $events = New-Object System.Collections.ArrayList
    $seen = @{}
    foreach ($r in $Records) {
        $key = $r['Key']
        $seen[$key] = $true
        $baseline = -not $Known.ContainsKey($r['Project Key'])
        $snap = [ordered]@{}
        foreach ($f in $Tracked) { $snap[$f] = [string]$r[$f] }
        $prev = $null
        if ($Store.ContainsKey($key)) { $prev = $Store[$key] }
        if ($null -eq $prev) {
            $change = 'New'; $last = $SyncedAt; $desc = ''
            if ($r['Kind'] -eq 'Bidder') { $desc = 'Invited' + $(if ($r['Response'] -ne 'No response') { ' (' + $r['Response'] + ')' } else { '' }) }
            else { $desc = 'New bid package' }
            if ($baseline) { $change = ''; $last = ''; $desc = '' }
            $entry = [ordered]@{ snap = $snap; last_changed = $last; change = $change; fields = $desc }
            if (-not $baseline) { [void]$events.Add((New-ChangeEvent $r 'New' $desc $SyncedAt)) }
        } else {
            $entry = [ordered]@{ snap = $prev.snap; last_changed = (Get-Prop $prev 'last_changed'); change = (Get-Prop $prev 'change'); fields = (Get-Prop $prev 'fields') }
            $diffs = New-Object System.Collections.ArrayList
            foreach ($f in $Tracked) {
                $old = Get-Prop $prev.snap $f
                if ($old -cne $snap[$f]) {
                    $o = $old; if (-not $o) { $o = '-' }
                    $n = $snap[$f]; if (-not $n) { $n = '-' }
                    [void]$diffs.Add(('{0}: {1} -> {2}' -f $f, $o, $n))
                }
            }
            if ($diffs.Count) {
                $desc = $diffs -join '; '
                $entry.snap = $snap; $entry.last_changed = $SyncedAt; $entry.change = 'Updated'; $entry.fields = $desc
                [void]$events.Add((New-ChangeEvent $r 'Updated' $desc $SyncedAt))
            }
        }
        $entry['info'] = New-ChangeEvent $r '' '' ''
        $Store[$key] = $entry
        $r['Change'] = $entry.change
        $r['Changed Fields'] = $entry.fields
        $r['Last Changed'] = $entry.last_changed
    }
    foreach ($key in @($Store.Keys)) {
        $scope = Get-Scope $key
        if (-not $seen.ContainsKey($key) -and $FetchedScopes.ContainsKey($scope)) {
            $old = $Store[$key]
            $Store.Remove($key)
            $info = $old.info
            if (-not $info) { $info = @{ Key = $key } }
            $what = 'No longer on the bidder list'
            if ((Get-Prop $info 'Kind') -eq 'Bid package') { $what = 'Bid package no longer listed' }
            [void]$events.Add((New-ChangeEvent $info 'Removed' $what $SyncedAt))
        }
    }
    return $events
}

# ---------------------------------------------------------------- output

function ConvertTo-SafeFileName([string]$Name) {
    $n = ($Name -replace '[<>:"/\\|?*\x00-\x1f]', '_').Trim(' ', '.')
    if ($n.Length -gt 120) { $n = $n.Substring(0, 120) }
    if (-not $n) { $n = 'Project' }
    return $n
}

function Export-Rows($Rows, [string[]]$Columns, [string]$Path, [switch]$Append, [switch]$NoRetry) {
    $objs = foreach ($r in @($Rows)) {
        $o = [ordered]@{}
        foreach ($c in $Columns) { $o[$c] = $r[$c] }
        [pscustomobject]$o
    }
    try {
        if (@($objs).Count -eq 0) {
            if (-not $Append) {
                $header = (($Columns | ForEach-Object { '"' + $_ + '"' }) -join ',') + "`r`n"
                [System.IO.File]::WriteAllText($Path, $header, (New-Object System.Text.UTF8Encoding($true)))
            }
        } elseif ($Append -and (Test-Path -LiteralPath $Path)) {
            $objs | Export-Csv -LiteralPath $Path -NoTypeInformation -Encoding UTF8 -Append -ErrorAction Stop
        } else {
            $objs | Export-Csv -LiteralPath $Path -NoTypeInformation -Encoding UTF8 -ErrorAction Stop
        }
    } catch {
        # Usually the file is open in Excel.
        if ($NoRetry) { Write-Log ("Couldn't save {0}: {1}" -f $Path, (Get-ErrorText $_)) 'WARN'; return }
        if ($Append) { Write-Log ("{0} is open in another program; this run's changes are in the dated file." -f (Split-Path $Path -Leaf)) 'WARN'; return }
        $alt = Join-Path (Split-Path $Path) ('{0} ({1}){2}' -f [IO.Path]::GetFileNameWithoutExtension($Path), (Get-Date -Format 'HHmmss'), [IO.Path]::GetExtension($Path))
        Write-Log ("{0} is open in another program, saved {1} instead." -f (Split-Path $Path -Leaf), (Split-Path $alt -Leaf)) 'WARN'
        Export-Rows $Rows $Columns $alt -NoRetry
    }
}

function Write-Dashboard($cfg, $Latest) {
    $template = [System.IO.File]::ReadAllText($script:TemplatePath, [System.Text.Encoding]::UTF8)
    # ConvertTo-Json escapes < and >, so the data can't break out of the page's script tag.
    $json = ConvertTo-Json -InputObject $Latest -Depth 8 -Compress
    $html = $template.Replace('/*__EMBEDDED_DATA__*/null', $json)
    Write-AtomicText (Get-DashboardPath $cfg) $html
}

function Write-Outputs($cfg, $Packages, $Invites, $Events, $Latest) {
    $out = $cfg.ExportFolder
    $changesDir = Join-Path $out 'Changes'
    $projDir = Join-Path $out 'Projects'
    foreach ($d in @($out, $changesDir, $projDir)) {
        if (-not (Test-Path -LiteralPath $d)) { New-Item -ItemType Directory -Path $d -Force | Out-Null }
    }
    $pk = @($Packages | Sort-Object { $_['Bids Due'] }, { $_['Project'] }, { $_['Bid Package'] })
    $inv = @($Invites | Sort-Object { $_['Project'] }, { $_['Bid Package'] }, { Get-ResponseRank $_['Response'] }, { $_['Bidder'] })
    Export-Rows $pk $script:PackageColumns (Join-Path $out 'All Bid Packages.csv')
    Export-Rows $inv $script:InviteColumns (Join-Path $out 'All Bidders.csv')
    $byProject = [ordered]@{}
    foreach ($r in $inv) {
        $name = ConvertTo-SafeFileName ((('{0} {1}' -f $r['Project Number'], $r['Project'])).Trim())
        if (-not $byProject.Contains($name)) { $byProject[$name] = New-Object System.Collections.ArrayList }
        [void]$byProject[$name].Add($r)
    }
    foreach ($name in $byProject.Keys) {
        $folder = Join-Path $projDir $name
        if (-not (Test-Path -LiteralPath $folder)) { New-Item -ItemType Directory -Path $folder -Force | Out-Null }
        Export-Rows $byProject[$name] $script:InviteColumns (Join-Path $folder 'Bidders.csv')
    }
    if ($Events.Count) {
        Export-Rows $Events $script:EventColumns (Join-Path $changesDir ('Changes {0}.csv' -f (Get-Date -Format 'yyyy-MM-dd HHmmss')))
        Export-Rows $Events $script:EventColumns (Join-Path $changesDir 'Change History.csv') -Append
    }
    Write-JsonFile $script:LatestPath $Latest
    Write-Dashboard $cfg $Latest
}

# ---------------------------------------------------------------- one sync

function Invoke-TrackerSync($cfg, [scriptblock]$Progress = $null) {
    $started = Get-Date
    $warnings = New-Object System.Collections.ArrayList
    if (-not $cfg.BcEnabled -and -not $cfg.SbEnabled) {
        throw 'Neither BuildingConnected nor SmartBid is turned on. Open Bid Tracker Settings and turn on at least one.'
    }
    $packages = New-Object System.Collections.ArrayList
    $invites = New-Object System.Collections.ArrayList
    $projects = New-Object System.Collections.ArrayList
    $fetched = @{}
    $expected = @{}       # projects that should be on the dashboard even if this sync couldn't read them
    $sources = [ordered]@{}

    # ---- BuildingConnected
    if ($cfg.BcEnabled) {
        $src = [ordered]@{ enabled = $true; ok = $false; message = '' }
        $sources['BuildingConnected'] = $src
        try {
            if (-not $cfg.BcProjectsChosen -or @($cfg.BcProjects).Count -eq 0) {
                throw 'No BuildingConnected projects are selected yet. Open Bid Tracker Settings and tick the projects to track.'
            }
            if ($Progress) { & $Progress 'Connecting to BuildingConnected' }
            foreach ($id in @($cfg.BcProjects)) { $expected["bc:$id"] = $true }
            $available = Get-BcProjects $cfg
            $byId = @{}
            foreach ($p in $available) { $byId[[string]$p.id] = $p }
            foreach ($id in @($cfg.BcProjects)) {
                if (-not $byId.ContainsKey([string]$id)) {
                    [void]$warnings.Add("BuildingConnected project $id wasn't found. It may have been removed, or you no longer have access.")
                    $expected.Remove("bc:$id")
                }
            }
            $failed = 0
            foreach ($p in @($available | Where-Object { @($cfg.BcProjects) -contains [string]$_.id })) {
                [void]$projects.Add([pscustomobject][ordered]@{ key = "bc:$($p.id)"; source = 'BuildingConnected'; name = $p.name; number = $p.number
                                                                state = $p.state; bids_due = $p.bids_due; location = $p.location })
                if ($Progress) { & $Progress ("Reading {0}" -f $p.name) }
                try {
                    $one = Read-BcProject $cfg $p $warnings
                    foreach ($x in $one.Packages) { [void]$packages.Add($x) }
                    foreach ($x in $one.Invites) { [void]$invites.Add($x) }
                    $fetched["bc:$($p.id)"] = $true
                } catch {
                    if ((Get-ErrorStatus $_) -eq 401) { throw }
                    $failed++
                    [void]$warnings.Add(("BuildingConnected: {0} not readable ({1})" -f $p.name, (Get-ErrorText $_)))
                }
            }
            $src.ok = ($failed -eq 0)
            $src.message = 'Read {0} projects.' -f ($fetched.Keys | Where-Object { $_ -like 'bc:*' } | Measure-Object).Count
        } catch {
            $src.message = Get-ErrorText $_
            if (-not $cfg.SbEnabled) { throw }
            [void]$warnings.Add('BuildingConnected: ' + $src.message)
        } finally {
            Save-BcSamples
        }
    }

    # ---- SmartBid
    if ($cfg.SbEnabled) {
        $src = [ordered]@{ enabled = $true; ok = $true; message = '' }
        $sources['SmartBid'] = $src
        if ($Progress) { & $Progress 'Reading SmartBid exports' }
        $before = $warnings.Count
        $sb = Read-SbFolder $cfg $warnings
        foreach ($x in $sb.Packages) { [void]$packages.Add($x) }
        foreach ($x in $sb.Invites) { [void]$invites.Add($x) }
        foreach ($x in $sb.Projects) { [void]$projects.Add($x) }
        foreach ($k in $sb.Scopes.Keys) { $fetched[$k] = $true }
        $src.ok = ($warnings.Count -eq $before)
        $src.message = 'Read {0} projects from exported files.' -f $sb.Projects.Count
    }

    # Projects that should be shown but couldn't be read this time keep what the last sync saw.
    $prevLatest = Read-JsonFile $script:LatestPath
    if ($prevLatest) {
        foreach ($k in @($expected.Keys)) {
            if ($fetched.ContainsKey($k)) { continue }
            foreach ($x in @($prevLatest.packages) | Where-Object { $_ -and $_.'Project Key' -eq $k }) { [void]$packages.Add((ConvertTo-Dict $x)) }
            foreach ($x in @($prevLatest.items) | Where-Object { $_ -and $_.'Project Key' -eq $k }) { [void]$invites.Add((ConvertTo-Dict $x)) }
            if (-not @($projects | Where-Object { $_.key -eq $k }).Count) {
                foreach ($x in @($prevLatest.projects) | Where-Object { $_ -and $_.key -eq $k }) { [void]$projects.Add($x) }
            }
        }
    }
    $freshPackages = @($packages | Where-Object { $fetched.ContainsKey($_['Project Key']) })
    $freshInvites = @($invites | Where-Object { $fetched.ContainsKey($_['Project Key']) })
    Update-PackageCounts $freshPackages $freshInvites

    $syncedAt = (Get-Date).ToString('yyyy-MM-ddTHH:mm:ss')
    $state = Read-State
    $known = @{}
    foreach ($sc in @($state.Scopes)) { if ($sc) { $known[[string]$sc] = $true } }
    $firstRun = ($known.Count -eq 0)
    $events = New-Object System.Collections.ArrayList
    foreach ($e in (Compare-Records $freshPackages $state.Packages $script:PackageTracked $known $fetched $syncedAt)) { [void]$events.Add($e) }
    foreach ($e in (Compare-Records $freshInvites $state.Invites $script:InviteTracked $known $fetched $syncedAt)) { [void]$events.Add($e) }
    foreach ($sc in $fetched.Keys) { $known[$sc] = $true }
    $state.Scopes = @($known.Keys | Sort-Object)

    $history = New-Object System.Collections.ArrayList
    $oldHistory = Read-JsonFile $script:HistoryPath
    if ($oldHistory) { foreach ($e in @($oldHistory)) { if ($e) { [void]$history.Add((ConvertTo-Dict $e)) } } }
    foreach ($e in $events) { [void]$history.Add($e) }
    if ($history.Count -gt $script:HistoryKeep) { $history.RemoveRange(0, $history.Count - $script:HistoryKeep) }
    $recent = @($history)
    if ($recent.Count -gt $script:HistoryInDashboard) { $recent = $recent[($recent.Count - $script:HistoryInDashboard)..($recent.Count - 1)] }

    $latest = [ordered]@{
        synced_at = $syncedAt; first_run = $firstRun; sources = $sources
        projects = @($projects); packages = @($packages); items = @($invites); history = $recent; warnings = @($warnings)
        export_folder = $cfg.ExportFolder; sb_folder = $cfg.SbImportFolder; interval_minutes = $cfg.IntervalMinutes
        schedule_enabled = [bool]$cfg.ScheduleEnabled; low_coverage = [int]$cfg.LowCoverage; app_version = $script:AppVersion
    }
    Write-Outputs $cfg $packages $invites $events $latest
    Write-JsonFile $script:HistoryPath @($history)
    Save-State $state

    # A short summary of what matters most to an estimator.
    $c = @{ New = 0; Updated = 0; Removed = 0; Bids = 0; Bidding = 0; Declined = 0 }
    foreach ($e in $events) {
        $c[$e['Change']]++
        if ($e['Kind'] -eq 'Bidder' -and $e['Change'] -ne 'Removed' -and ($e['Change'] -eq 'Updated' -and $e['Changed Fields'] -like '*Response:*' -or $e['Change'] -eq 'New')) {
            switch ($e['Response']) { 'Bid submitted' { $c.Bids++ } 'Bidding' { $c.Bidding++ } 'Declined' { $c.Declined++ } }
        }
    }
    $secs = [int]((Get-Date) - $started).TotalSeconds
    $msg = "{0} bidders on {1} bid packages in {2} projects: {3} new, {4} updated, {5} removed ({6}s)." -f `
        $invites.Count, $packages.Count, $projects.Count, $c.New, $c.Updated, $c.Removed, $secs
    if ($firstRun) { $msg += ' First sync: saved as the starting point.' }
    Write-Log $msg
    foreach ($w in $warnings) { Write-Log $w 'WARN' }
    return @{ Message = $msg; New = $c.New; Updated = $c.Updated; Removed = $c.Removed; Bids = $c.Bids; Bidding = $c.Bidding
              Declined = $c.Declined; Warnings = @($warnings); FirstRun = $firstRun }
}
