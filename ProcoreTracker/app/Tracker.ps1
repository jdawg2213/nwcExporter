# Tracker.ps1 - reads RFIs, Submittals and Coordination Issues, works out what is new or changed,
# and writes the spreadsheets and the dashboard.

$script:BaseColumns = @('Type', 'Company', 'Project Number', 'Project', 'Number', 'Title', 'Status',
                        'Ball In Court', 'Responsible', 'Due Date', 'Created', 'Updated')
$script:TailColumns = @('Change', 'Changed Fields', 'Last Changed', 'Link', 'Procore ID')
# A change in any of these counts as an update.
$script:Tracked = @('Number', 'Revision', 'Title', 'Status', 'Ball In Court', 'Responsible', 'Due Date', 'Priority', 'Updated')
$script:HistoryKeep = 5000
$script:HistoryInDashboard = 3000

# ---------------------------------------------------------------- reading Procore's objects

function Get-NameText($v) {
    if ($null -eq $v) { return '' }
    if ($v -is [string]) { return $v }
    if ($v -is [System.Collections.IEnumerable]) {
        $names = foreach ($x in $v) { $n = Get-NameText $x; if ($n) { $n } }
        return (@($names) -join '; ')
    }
    if ($v -is [System.Management.Automation.PSCustomObject]) {
        foreach ($k in 'name', 'full_name', 'login', 'label', 'status') {
            if ($v.PSObject.Properties[$k] -and $v.$k) { return [string]$v.$k }
        }
        return ''
    }
    return [string]$v
}

function Get-First($obj, [string[]]$Names) {
    foreach ($n in $Names) {
        if ($obj.PSObject.Properties[$n]) {
            $v = $obj.$n
            if ($null -eq $v) { continue }
            if ($v -is [string] -and $v -eq '') { continue }
            if ($v -is [array] -and $v.Count -eq 0) { continue }
            return $v
        }
    }
    return $null
}

# Newer PowerShell versions turn Procore's date strings into dates; turn them back into ISO text.
function Get-IsoText($v) {
    if ($null -eq $v) { return '' }
    if ($v -is [datetime]) { return $v.ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ') }
    if ($v -is [datetimeoffset]) { return $v.UtcDateTime.ToString('yyyy-MM-ddTHH:mm:ssZ') }
    return [string]$v
}

function Get-DateText($v) {
    if (-not $v) { return '' }
    if ($v -is [datetime]) { return $v.ToString('yyyy-MM-dd') }   # a due date: keep the calendar day as written
    $s = Get-IsoText $v
    if ($s -match '^\d{4}-\d\d-\d\d') { return $s.Substring(0, 10) }
    return $s
}

function Get-StatusText($v) {
    $s = Get-NameText $v
    if ($s -and $s -ceq $s.ToLower()) { return (Get-Culture).TextInfo.ToTitleCase($s.Replace('_', ' ')) }
    return $s
}

function Get-SpecText($v) {
    if ($v -is [System.Management.Automation.PSCustomObject]) {
        return ((@([string]$v.number, [string]$v.description) | Where-Object { $_ }) -join ' ')
    }
    return (Get-NameText $v)
}

# ---------------------------------------------------------------- modules

function New-BaseRecord($raw, $project, $cfg, [string]$Module, [string]$LinkPath) {
    $m = $script:Modules[$Module]
    $pid_ = $project.id
    return [ordered]@{
        'Module' = $Module; 'Type' = $m.Singular; 'Company' = $project.company
        'Project Number' = [string]$project.number; 'Project' = $project.name
        'Number' = ''; 'Revision' = ''; 'Title' = ''; 'Status' = ''; 'Ball In Court' = ''; 'Responsible' = ''
        'Due Date' = ''; 'Created' = (Get-DateText $raw.created_at); 'Updated' = (Get-IsoText $raw.updated_at)
        'Spec Section' = ''; 'Priority' = ''; 'Issue Type' = ''; 'Location' = ''; 'Trade' = ''
        'Link' = ('{0}/{1}/project/{2}/{3}' -f $cfg.WebUrl, $pid_, $LinkPath, $raw.id)
        'Procore ID' = $raw.id; 'Key' = ('{0}:{1}:{2}' -f $m.Key, $pid_, $raw.id); 'Project ID' = $pid_
        'Change' = ''; 'Changed Fields' = ''; 'Last Changed' = ''
    }
}

$script:Modules = [ordered]@{
    rfi = @{
        Label = 'RFIs'; Singular = 'RFI'; Key = 'rfi'
        Paths = @(@{ Path = '/rest/v1.0/projects/{pid}/rfis'; Query = @{} })
        Columns = @('Spec Section')
        Normalize = {
            param($raw, $project, $cfg)
            $r = New-BaseRecord $raw $project $cfg 'rfi' 'rfi/show'
            $r['Number'] = [string](Get-First $raw @('full_number', 'number'))
            $r['Title'] = [string](Get-First $raw @('subject', 'title'))
            $r['Status'] = Get-StatusText $raw.status
            $r['Ball In Court'] = Get-NameText (Get-First $raw @('ball_in_court', 'ball_in_courts'))
            $r['Responsible'] = Get-NameText (Get-First $raw @('assignees', 'assignee', 'rfi_manager'))
            $r['Due Date'] = Get-DateText $raw.due_date
            $r['Spec Section'] = Get-SpecText $raw.specification_section
            return $r
        }
    }
    submittal = @{
        Label = 'Submittals'; Singular = 'Submittal'; Key = 'sub'
        Paths = @(@{ Path = '/rest/v1.1/projects/{pid}/submittals'; Query = @{} },
                  @{ Path = '/rest/v1.0/projects/{pid}/submittals'; Query = @{} })
        Columns = @('Revision', 'Spec Section')
        Normalize = {
            param($raw, $project, $cfg)
            $r = New-BaseRecord $raw $project $cfg 'submittal' 'submittal_logs'
            $r['Number'] = [string](Get-First $raw @('formatted_number', 'number'))
            if ($null -ne $raw.revision) { $r['Revision'] = [string]$raw.revision }
            $r['Title'] = [string]$raw.title
            $r['Status'] = Get-StatusText $raw.status
            $r['Ball In Court'] = Get-NameText $raw.ball_in_court
            $r['Responsible'] = Get-NameText (Get-First $raw @('responsible_contractor', 'submittal_manager'))
            $r['Due Date'] = Get-DateText (Get-First $raw @('due_date', 'required_on_site_date'))
            $r['Spec Section'] = Get-SpecText (Get-First $raw @('specification_section', 'spec_section'))
            return $r
        }
    }
    coordination = @{
        Label = 'Coordination Issues'; Singular = 'Coordination Issue'; Key = 'coord'
        Paths = @(@{ Path = '/rest/v1.0/projects/{pid}/coordination_issues'; Query = @{} },
                  @{ Path = '/rest/v1.0/coordination_issues'; Query = @{ project_id = '{pid}' } })
        Columns = @('Priority', 'Issue Type', 'Location', 'Trade')
        Normalize = {
            param($raw, $project, $cfg)
            $r = New-BaseRecord $raw $project $cfg 'coordination' 'coordination_issues'
            $assignee = Get-NameText (Get-First $raw @('assignee', 'assignees'))
            $r['Number'] = [string](Get-First $raw @('formatted_number', 'number', 'issue_number'))
            $r['Title'] = [string](Get-First $raw @('title', 'name'))
            $r['Status'] = Get-StatusText $raw.status
            $bic = Get-NameText $raw.ball_in_court
            if (-not $bic) { $bic = $assignee }
            $r['Ball In Court'] = $bic
            if ($assignee) { $r['Responsible'] = $assignee } else { $r['Responsible'] = Get-NameText (Get-First $raw @('assignee_company', 'responsible_company')) }
            $r['Due Date'] = Get-DateText $raw.due_date
            $r['Priority'] = Get-StatusText $raw.priority
            $r['Issue Type'] = Get-NameText (Get-First $raw @('issue_type', 'type'))
            $r['Location'] = Get-NameText $raw.location
            $r['Trade'] = Get-NameText (Get-First $raw @('trade', 'assignee_trade'))
            return $r
        }
    }
}

function Get-ModuleInfo {
    $info = [ordered]@{}
    foreach ($k in $script:Modules.Keys) { $info[$k] = [ordered]@{ label = $script:Modules[$k].Label; singular = $script:Modules[$k].Singular } }
    return $info
}

# ---------------------------------------------------------------- fetching

function Get-ProcoreProjects($Session, $cfg, [System.Collections.ArrayList]$Warnings) {
    $list = New-Object System.Collections.ArrayList
    $companies = @(Invoke-ProcoreGet $Session '/rest/v1.0/companies')
    if (@($cfg.CompanyIds).Count) { $companies = @($companies | Where-Object { @($cfg.CompanyIds) -contains [long]$_.id }) }
    foreach ($c in $companies) {
        try {
            $projects = Get-ProcoreAll $Session '/rest/v1.0/projects' @{ company_id = $c.id } $c.id
        } catch {
            [void]$Warnings.Add(("{0}: couldn't list projects ({1})" -f $c.name, (Get-ErrorText $_)))
            continue
        }
        foreach ($p in $projects) {
            $active = $true
            if ($p.PSObject.Properties['active'] -and $null -ne $p.active) { $active = [bool]$p.active }
            $name = [string]$p.name
            if (-not $name) { $name = "Project $($p.id)" }
            [void]$list.Add([pscustomobject][ordered]@{
                id = [long]$p.id; name = $name; number = [string]$p.project_number
                company = [string]$c.name; company_id = [long]$c.id; active = $active
            })
        }
    }
    $sorted = @($list | Sort-Object company, @{ Expression = { -not $_.active } }, number, name)
    Write-JsonFile $script:ProjectsPath $sorted
    return $sorted
}

function Get-ModuleItems($Session, $cfg, [string]$Module, $Project) {
    $m = $script:Modules[$Module]
    $lastError = $null
    foreach ($p in $m.Paths) {
        $path = $p.Path.Replace('{pid}', [string]$Project.id)
        $query = @{}
        foreach ($k in $p.Query.Keys) { $query[$k] = ([string]$p.Query[$k]).Replace('{pid}', [string]$Project.id) }
        try {
            $raw = Get-ProcoreAll $Session $path $query $Project.company_id
        } catch {
            if ((Get-ErrorStatus $_) -eq 404) { $lastError = $_; continue }
            throw
        }
        $out = New-Object System.Collections.ArrayList
        foreach ($x in $raw) {
            if ($x -and $x.PSObject.Properties['id']) { [void]$out.Add((& $m.Normalize $x $Project $cfg)) }
        }
        return ,$out
    }
    throw $lastError
}

# ---------------------------------------------------------------- change detection

function Get-Snapshot($r) {
    $s = [ordered]@{}
    foreach ($f in $script:Tracked) { $s[$f] = [string]$r[$f] }
    return $s
}

function New-ChangeEvent($r, [string]$Kind, [string]$Desc, [string]$When) {
    $e = [ordered]@{}
    foreach ($k in 'Module', 'Type', 'Key', 'Company', 'Project', 'Project ID', 'Number', 'Title', 'Status', 'Ball In Court', 'Due Date', 'Link') {
        $v = $null
        if ($r -is [System.Collections.IDictionary]) { $v = $r[$k] } elseif ($r -and $r.PSObject.Properties[$k]) { $v = $r.$k }
        if ($null -eq $v) { $v = '' }
        $e[$k] = $v
    }
    $e['Detected'] = $When; $e['Change'] = $Kind; $e['Changed Fields'] = $Desc
    return $e
}

function Get-Prop($obj, [string]$Name) {
    if ($null -eq $obj) { return '' }
    if ($obj -is [System.Collections.IDictionary]) { return [string]$obj[$Name] }
    if ($obj.PSObject.Properties[$Name]) { return (Get-IsoText $obj.$Name) }
    return ''
}

function Read-State {
    $items = @{}; $scopes = @()
    $s = Read-JsonFile $script:StatePath
    if ($s) {
        if ($s.items) { foreach ($p in $s.items.PSObject.Properties) { $items[$p.Name] = $p.Value } }
        $scopes = @($s.scopes)
    }
    return @{ Items = $items; Scopes = $scopes }
}

function Get-Scope([string]$Key) { $parts = $Key.Split(':'); return ($parts[0] + ':' + $parts[1]) }

# Projects or modules seen for the first time are only recorded as the starting point,
# so turning one on doesn't flag all its existing items as new.
function Compare-WithLastSync($Records, $State, $FetchedScopes, [string]$SyncedAt) {
    $items = $State.Items
    $known = @{}
    foreach ($sc in @($State.Scopes)) { if ($sc) { $known[[string]$sc] = $true } }
    $events = New-Object System.Collections.ArrayList
    $seen = @{}
    foreach ($r in $Records) {
        $key = $r['Key']
        $seen[$key] = $true
        $baseline = -not $known.ContainsKey((Get-Scope $key))
        $snap = Get-Snapshot $r
        $prev = $null
        if ($items.ContainsKey($key)) { $prev = $items[$key] }
        if ($null -eq $prev) {
            $change = 'New'; $last = $SyncedAt
            if ($baseline) { $change = ''; $last = '' }
            $entry = [ordered]@{ snap = $snap; first_seen = $SyncedAt; last_changed = $last; change = $change; fields = '' }
            if (-not $baseline) { [void]$events.Add((New-ChangeEvent $r 'New' '' $SyncedAt)) }
        } else {
            $entry = [ordered]@{ snap = $prev.snap; first_seen = (Get-Prop $prev 'first_seen'); last_changed = (Get-Prop $prev 'last_changed')
                                 change = (Get-Prop $prev 'change'); fields = (Get-Prop $prev 'fields') }
            $diffs = New-Object System.Collections.ArrayList
            foreach ($f in $script:Tracked) {
                if ($f -eq 'Updated') { continue }
                $old = Get-Prop $prev.snap $f
                if ($old -cne $snap[$f]) {
                    $o = $old; if (-not $o) { $o = '-' }
                    $n = $snap[$f]; if (-not $n) { $n = '-' }
                    [void]$diffs.Add(('{0}: {1} -> {2}' -f $f, $o, $n))
                }
            }
            if ($diffs.Count -or (Get-Prop $prev.snap 'Updated') -ne $snap['Updated']) {
                $desc = 'Edited in Procore'
                if ($diffs.Count) { $desc = ($diffs -join '; ') }
                $entry.snap = $snap; $entry.last_changed = $SyncedAt; $entry.change = 'Updated'; $entry.fields = $desc
                [void]$events.Add((New-ChangeEvent $r 'Updated' $desc $SyncedAt))
            }
        }
        $entry['info'] = New-ChangeEvent $r '' '' ''
        $items[$key] = $entry
        $r['Change'] = $entry.change
        $r['Changed Fields'] = $entry.fields
        $r['Last Changed'] = $entry.last_changed
    }
    foreach ($key in @($items.Keys)) {
        if (-not $seen.ContainsKey($key) -and $FetchedScopes.ContainsKey((Get-Scope $key))) {
            $old = $items[$key]
            $items.Remove($key)
            $info = $old.info
            if (-not $info) { $info = @{ Key = $key } }
            [void]$events.Add((New-ChangeEvent $info 'Removed' 'No longer in Procore (deleted or access removed)' $SyncedAt))
        }
    }
    $firstRun = ($known.Count -eq 0)
    foreach ($sc in $FetchedScopes.Keys) { $known[$sc] = $true }
    $State.Scopes = @($known.Keys | Sort-Object)
    return @{ Events = $events; FirstRun = $firstRun }
}

function Save-State($State) {
    Write-JsonFile $script:StatePath ([ordered]@{ items = $State.Items; scopes = @($State.Scopes) })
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

function Write-Outputs($cfg, $Records, $Events, $Latest) {
    $out = $cfg.ExportFolder
    $changesDir = Join-Path $out 'Changes'
    $projDir = Join-Path $out 'Projects'
    foreach ($d in @($out, $changesDir, $projDir)) {
        if (-not (Test-Path -LiteralPath $d)) { New-Item -ItemType Directory -Path $d -Force | Out-Null }
    }
    $sorted = @($Records | Sort-Object { $_['Company'] }, { $_['Project'] }, { $_['Number'] })
    $byProject = [ordered]@{}
    foreach ($r in $sorted) {
        $name = ConvertTo-SafeFileName ((('{0} {1}' -f $r['Project Number'], $r['Project'])).Trim())
        if (-not $byProject.Contains($name)) { $byProject[$name] = New-Object System.Collections.ArrayList }
        [void]$byProject[$name].Add($r)
    }
    foreach ($m in @($cfg.Modules)) {
        $mod = $script:Modules[$m]
        $cols = @($script:BaseColumns + $mod.Columns + $script:TailColumns)
        Export-Rows @($sorted | Where-Object { $_['Module'] -eq $m }) $cols (Join-Path $out ('All {0}.csv' -f $mod.Label))
        foreach ($name in $byProject.Keys) {
            $folder = Join-Path $projDir $name
            if (-not (Test-Path -LiteralPath $folder)) { New-Item -ItemType Directory -Path $folder -Force | Out-Null }
            Export-Rows @($byProject[$name] | Where-Object { $_['Module'] -eq $m }) $cols (Join-Path $folder ('{0}.csv' -f $mod.Label))
        }
    }
    if ($Events.Count) {
        $cols = @('Detected', 'Change', 'Type', 'Company', 'Project', 'Number', 'Title', 'Status', 'Ball In Court', 'Due Date', 'Changed Fields', 'Link')
        Export-Rows $Events $cols (Join-Path $changesDir ('Changes {0}.csv' -f (Get-Date -Format 'yyyy-MM-dd HHmmss')))
        Export-Rows $Events $cols (Join-Path $changesDir 'Change History.csv') -Append
    }
    Write-JsonFile $script:LatestPath $Latest
    Write-Dashboard $cfg $Latest
}

# ---------------------------------------------------------------- one sync

function Invoke-TrackerSync($cfg, [scriptblock]$Progress = $null) {
    $started = Get-Date
    $warnings = New-Object System.Collections.ArrayList
    if (-not $cfg.ProjectsChosen -or @($cfg.Projects).Count -eq 0) {
        throw 'No projects are selected yet. Open Procore Tracker Settings and tick the projects to track.'
    }
    if (@($cfg.Modules).Count -eq 0) { throw 'No modules are selected. Open Procore Tracker Settings and tick at least one.' }

    $session = Open-ProcoreSession $cfg
    $how = 'official API'; if ($session.Kind -eq 'edge') { $how = 'Edge login' }
    Write-Log "Connected to Procore ($how)."
    $available = Get-ProcoreProjects $session $cfg $warnings
    $byId = @{}
    foreach ($p in $available) { $byId[[long]$p.id] = $p }
    foreach ($id in @($cfg.Projects)) {
        if (-not $byId.ContainsKey([long]$id)) { [void]$warnings.Add("Project $id wasn't found. It may have been removed, or you no longer have access.") }
    }
    $selected = @($available | Where-Object { @($cfg.Projects) -contains [long]$_.id })

    $records = New-Object System.Collections.ArrayList
    $fetched = @{}
    foreach ($p in $selected) {
        if ($Progress) { & $Progress ("Reading {0}" -f $p.name) }
        foreach ($m in @($cfg.Modules)) {
            $mod = $script:Modules[$m]
            try {
                $rows = Get-ModuleItems $session $cfg $m $p
                foreach ($r in $rows) { [void]$records.Add($r) }
                $fetched[('{0}:{1}' -f $mod.Key, $p.id)] = $true
            } catch {
                $st = Get-ErrorStatus $_
                $why = Get-ErrorText $_
                if ($st -eq 403 -or $st -eq 404) { $why = "you don't have access to this tool, or it isn't turned on for the project" }
                if ($st -eq 401) { throw }
                [void]$warnings.Add(("{0}: {1} not readable ({2})" -f $p.name, $mod.Label, $why))
            }
        }
    }

    $syncedAt = (Get-Date).ToString('yyyy-MM-ddTHH:mm:sszzz')
    $state = Read-State
    $cmp = Compare-WithLastSync $records $state $fetched $syncedAt
    $history = New-Object System.Collections.ArrayList
    $oldHistory = Read-JsonFile $script:HistoryPath
    if ($oldHistory) { foreach ($e in @($oldHistory)) { [void]$history.Add($e) } }
    foreach ($e in $cmp.Events) { [void]$history.Add($e) }
    if ($history.Count -gt $script:HistoryKeep) { $history.RemoveRange(0, $history.Count - $script:HistoryKeep) }
    $recent = @($history)
    if ($recent.Count -gt $script:HistoryInDashboard) { $recent = $recent[($recent.Count - $script:HistoryInDashboard)..($recent.Count - 1)] }

    $latest = [ordered]@{
        synced_at = $syncedAt; mode = $session.Kind; first_run = $cmp.FirstRun
        modules = @($cfg.Modules); module_info = (Get-ModuleInfo)
        projects = $selected; warnings = @($warnings); items = @($records); history = $recent
        export_folder = $cfg.ExportFolder; interval_minutes = $cfg.IntervalMinutes; schedule_enabled = [bool]$cfg.ScheduleEnabled
        app_version = $script:AppVersion
    }
    Write-Outputs $cfg $records $cmp.Events $latest
    Write-JsonFile $script:HistoryPath @($history)
    Save-State $state

    $counts = @{ New = 0; Updated = 0; Removed = 0 }
    foreach ($e in $cmp.Events) { $counts[$e['Change']]++ }
    $secs = [int]((Get-Date) - $started).TotalSeconds
    $msg = "{0} items in {1} projects: {2} new, {3} updated, {4} removed ({5}s, via {6})." -f `
        $records.Count, $selected.Count, $counts.New, $counts.Updated, $counts.Removed, $secs, $how
    if ($cmp.FirstRun) { $msg += ' First sync: saved as the starting point.' }
    Write-Log $msg
    foreach ($w in $warnings) { Write-Log $w 'WARN' }
    return @{ Message = $msg; New = $counts.New; Updated = $counts.Updated; Removed = $counts.Removed; Warnings = @($warnings); FirstRun = $cmp.FirstRun }
}
