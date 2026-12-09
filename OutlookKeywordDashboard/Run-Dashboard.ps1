<#
  Outlook Keyword Dashboard
  -------------------------
  Scans your classic Outlook (desktop) mailbox for the keywords in keywords.json
  and writes an HTML dashboard of every matching email. Plain text matching only.

  Usage:
    .\Run-Dashboard.ps1                 # scan and open the dashboard
    .\Run-Dashboard.ps1 -EmailReport    # also email a summary to yourself
    .\Run-Dashboard.ps1 -NoOpen         # don't open the browser (for scheduled runs)
#>
param(
    [string]$ConfigPath = (Join-Path $PSScriptRoot 'keywords.json'),
    [string]$OutputDir  = (Join-Path $PSScriptRoot 'output'),
    [switch]$EmailReport,
    [switch]$NoOpen
)

$ErrorActionPreference = 'Stop'

# ---------- Config ----------
if (-not (Test-Path $ConfigPath)) { throw "Config file not found: $ConfigPath" }
$config = Get-Content $ConfigPath -Raw -Encoding UTF8 | ConvertFrom-Json

function Get-Setting($name, $default) {
    if ($null -ne $config.PSObject.Properties[$name] -and $null -ne $config.$name) { return $config.$name }
    return $default
}

$daysBack          = [int](Get-Setting 'daysBack' 30)
$accountsMode      = [string](Get-Setting 'accounts' 'default')
$folderNames       = @(Get-Setting 'folders' @('Inbox'))
$includeSubfolders = [bool](Get-Setting 'includeSubfolders' $true)
$searchIn          = @(Get-Setting 'searchIn' @('subject', 'body', 'sender'))
$wholeWord         = [bool](Get-Setting 'matchWholeWord' $true)
$maxPerFolder      = [int](Get-Setting 'maxEmailsPerFolder' 5000)

# Keywords: each entry is either a plain string or { "name": "...", "terms": [...] }
$categories = @()
foreach ($k in @($config.keywords)) {
    if ($k -is [string]) { $name = $k; $terms = @($k) }
    else { $name = [string]$k.name; $terms = @($k.terms | ForEach-Object { [string]$_ }) }
    $terms = @($terms | Where-Object { $_ -and $_.Trim() })
    if (-not $name -or $terms.Count -eq 0) { continue }

    $patterns = foreach ($t in $terms) {
        $escaped = [regex]::Escape($t.Trim())
        if ($wholeWord) { $escaped = "(?<![\w])$escaped(?![\w])" }
        [pscustomobject]@{
            Term  = $t.Trim()
            Regex = New-Object System.Text.RegularExpressions.Regex($escaped,
                    [System.Text.RegularExpressions.RegexOptions]'IgnoreCase, Compiled')
        }
    }
    $categories += [pscustomobject]@{ Name = $name; Patterns = @($patterns) }
}
if ($categories.Count -eq 0) { throw "No keywords found in $ConfigPath" }

# ---------- Outlook ----------
Write-Host "Connecting to Outlook..."
try {
    $outlook = New-Object -ComObject Outlook.Application
} catch {
    throw "Couldn't start Outlook. This program needs the classic Outlook desktop app (not 'new Outlook' or Outlook on the web)."
}
$ns = $outlook.GetNamespace('MAPI')

$olFolderInbox = 6; $olFolderSent = 5; $olMailItem = 43
$specialFolders = @{ 'inbox' = $olFolderInbox; 'sent items' = $olFolderSent; 'sent' = $olFolderSent }

$stores = @()
if ($accountsMode -eq 'all') { foreach ($s in $ns.Stores) { $stores += $s } }
else { $stores += $ns.DefaultStore }

function Resolve-Folder($store, [string]$path) {
    $parts = $path -split '[\\/]' | Where-Object { $_ }
    if ($parts.Count -eq 0) { return $null }
    $first = $parts[0]
    $folder = $null
    if ($specialFolders.ContainsKey($first.ToLower())) {
        try { $folder = $store.GetDefaultFolder($specialFolders[$first.ToLower()]) } catch { }
    }
    if (-not $folder) {
        try { $folder = $store.GetRootFolder().Folders.Item($first) } catch { return $null }
    }
    for ($i = 1; $i -lt $parts.Count; $i++) {
        try { $folder = $folder.Folders.Item($parts[$i]) } catch { return $null }
    }
    return $folder
}

function Get-AllFolders($folder) {
    $folder
    if ($includeSubfolders) {
        foreach ($sub in $folder.Folders) { Get-AllFolders $sub }
    }
}

$targets = @()
foreach ($store in $stores) {
    foreach ($fname in $folderNames) {
        $f = Resolve-Folder $store $fname
        if ($f) { $targets += @(Get-AllFolders $f) }
        else { Write-Warning "Folder '$fname' not found in '$($store.DisplayName)' - skipped." }
    }
}

# ---------- Scan ----------
$since = (Get-Date).Date.AddDays(-$daysBack)
# Outlook's Restrict wants the date in the PC's short date/time format, without seconds.
$filter = "[ReceivedTime] >= '" + $since.ToString('g') + "'"

function Get-Snippet([string]$text, $match) {
    if (-not $match -or -not $match.Success) { return '' }
    $start = [Math]::Max(0, $match.Index - 90)
    $len = [Math]::Min($text.Length - $start, $match.Length + 180)
    $s = ($text.Substring($start, $len) -replace '\s+', ' ').Trim()
    if ($start -gt 0) { $s = '...' + $s }
    if ($start + $len -lt $text.Length) { $s = $s + '...' }
    return $s
}

$results = New-Object System.Collections.Generic.List[object]
$scanned = 0
$seen = @{}

foreach ($folder in $targets) {
    $folderPath = $folder.FolderPath
    Write-Host "Scanning $folderPath"
    try {
        $items = $folder.Items.Restrict($filter)
        $items.Sort('[ReceivedTime]', $true)   # newest first
    } catch { Write-Warning "Couldn't read $folderPath - skipped."; continue }

    $count = 0
    foreach ($item in $items) {
        if ($count -ge $maxPerFolder) { break }
        $count++
        try {
            if ($item.Class -ne $olMailItem) { continue }
            $id = $item.EntryID
            if ($seen.ContainsKey($id)) { continue }
            $seen[$id] = $true
            $scanned++

            $subject    = [string]$item.Subject
            $senderName = [string]$item.SenderName
            $senderAddr = [string]$item.SenderEmailAddress
            if ($item.SenderEmailType -eq 'EX') {
                try { $senderAddr = $item.Sender.GetExchangeUser().PrimarySmtpAddress } catch { }
            }
            $body = ''
            if ($searchIn -contains 'body') {
                $body = [string]$item.Body
                if ($body.Length -gt 50000) { $body = $body.Substring(0, 50000) }
            }

            $fields = @{}
            if ($searchIn -contains 'subject') { $fields['subject'] = $subject }
            if ($searchIn -contains 'body')    { $fields['body'] = $body }
            if ($searchIn -contains 'sender')  { $fields['sender'] = "$senderName $senderAddr" }

            $hitCats = @(); $hitTerms = @(); $where = @(); $snippetMatch = $null
            foreach ($cat in $categories) {
                $catHit = $false
                foreach ($p in $cat.Patterns) {
                    foreach ($field in $fields.Keys) {
                        $m = $p.Regex.Match($fields[$field])
                        if ($m.Success) {
                            $catHit = $true
                            if ($hitTerms -notcontains $p.Term) { $hitTerms += $p.Term }
                            if ($where -notcontains $field) { $where += $field }
                            if ($field -eq 'body' -and -not $snippetMatch) { $snippetMatch = $m }
                        }
                    }
                }
                if ($catHit) { $hitCats += $cat.Name }
            }
            if ($hitCats.Count -eq 0) { continue }

            if ($snippetMatch) { $snippet = Get-Snippet $body $snippetMatch }
            else {
                $plain = [string]$item.Body
                $snippet = Get-Snippet $plain ([regex]::Match($plain, '\S'))
            }

            $results.Add([pscustomobject]@{
                id          = $id
                received    = ([datetime]$item.ReceivedTime).ToString('yyyy-MM-ddTHH:mm:ss')
                subject     = $subject
                from        = $senderName
                fromAddress = $senderAddr
                folder      = $folderPath
                unread      = [bool]$item.UnRead
                important   = ($item.Importance -eq 2)
                attachments = [int]$item.Attachments.Count
                categories  = [string[]]$hitCats
                terms       = [string[]]$hitTerms
                foundIn     = [string[]]$where
                snippet     = $snippet
                isNew       = $false
            })
        } catch {
            # Skip items Outlook can't read (e.g. encrypted or corrupt), keep going.
        } finally {
            if ($item) { [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($item) }
        }
    }
}

# ---------- New-since-last-run tracking ----------
if (-not (Test-Path $OutputDir)) { New-Item -ItemType Directory -Path $OutputDir | Out-Null }
$statePath = Join-Path $OutputDir 'seen-ids.txt'
$firstRun = -not (Test-Path $statePath)
$previous = @{}
if (-not $firstRun) { Get-Content $statePath | ForEach-Object { $previous[$_] = $true } }
foreach ($r in $results) { $r.isNew = (-not $firstRun) -and (-not $previous.ContainsKey($r.id)) }
$newCount = @($results | Where-Object { $_.isNew }).Count
# Keep old IDs too, so an email that drops out of the date window isn't "new" again later.
$allIds = @($previous.Keys) + @($results | ForEach-Object { $_.id }) | Select-Object -Unique
Set-Content -Path $statePath -Value $allIds -Encoding ASCII

# ---------- Dashboard ----------
$mailbox = ($stores | ForEach-Object { $_.DisplayName }) -join ', '
$data = [pscustomobject]@{
    generated   = (Get-Date).ToString('yyyy-MM-ddTHH:mm:ss')
    since       = $since.ToString('yyyy-MM-ddTHH:mm:ss')
    daysBack    = $daysBack
    mailbox     = $mailbox
    folders     = [string[]]$folderNames
    scanned     = $scanned
    firstRun    = $firstRun
    categories  = [string[]]@($categories | ForEach-Object { $_.Name })
    emails      = $results.ToArray()
}
$json = ConvertTo-Json -InputObject $data -Depth 6 -Compress
$json = $json -replace '</', '<\/'   # keep the JSON from closing the <script> tag

$template = Get-Content (Join-Path $PSScriptRoot 'dashboard-template.html') -Raw -Encoding UTF8
$html = $template.Replace('"__EMAIL_DATA__"', $json)
$dashPath = Join-Path $OutputDir 'dashboard.html'
[System.IO.File]::WriteAllText($dashPath, $html, (New-Object System.Text.UTF8Encoding($false)))

$csvPath = Join-Path $OutputDir 'matches.csv'
$results | Select-Object received, from, fromAddress, subject,
    @{n = 'categories'; e = { $_.categories -join '; ' } },
    @{n = 'terms'; e = { $_.terms -join '; ' } },
    @{n = 'foundIn'; e = { $_.foundIn -join '; ' } },
    folder, unread, isNew, snippet |
    Export-Csv -Path $csvPath -NoTypeInformation -Encoding UTF8

Write-Host ""
Write-Host "Scanned $scanned emails from the last $daysBack days."
Write-Host "Matches: $($results.Count)   New since last run: $newCount"
Write-Host "Dashboard: $dashPath"

# ---------- Email report ----------
if ($EmailReport) {
    $rep = $config.emailReport
    $onlyNew = $true; $attach = $true; $to = ''
    if ($rep) {
        if ($null -ne $rep.onlyWhenNewMatches) { $onlyNew = [bool]$rep.onlyWhenNewMatches }
        if ($null -ne $rep.attachDashboard) { $attach = [bool]$rep.attachDashboard }
        if ($rep.to) { $to = [string]$rep.to }
    }
    if (-not $to) {
        try { $to = $ns.Accounts.Item(1).SmtpAddress } catch { $to = $ns.CurrentUser.Address }
    }

    $toReport = if ($firstRun) { @($results) } else { @($results | Where-Object { $_.isNew }) }
    if ($onlyNew -and $toReport.Count -eq 0) {
        Write-Host "No new matches - no report sent."
    } else {
        function Enc([string]$s) { [System.Net.WebUtility]::HtmlEncode($s) }
        $rows = foreach ($r in ($toReport | Sort-Object received -Descending | Select-Object -First 100)) {
            "<tr><td style='padding:4px 8px;white-space:nowrap'>$(Enc(([datetime]$r.received).ToString('MMM d, h:mm tt')))</td>" +
            "<td style='padding:4px 8px'>$(Enc $r.from)</td>" +
            "<td style='padding:4px 8px'>$(Enc $r.subject)</td>" +
            "<td style='padding:4px 8px'>$(Enc ($r.categories -join ', '))</td></tr>"
        }
        $counts = foreach ($c in $categories) {
            $n = @($toReport | Where-Object { $_.categories -contains $c.Name }).Count
            if ($n -gt 0) { "<li>$(Enc $c.Name): <b>$n</b></li>" }
        }
        $label = if ($firstRun) { 'matching emails' } else { 'new matching emails' }
        $body = @"
<div style='font-family:Segoe UI,Arial,sans-serif;font-size:14px;color:#191919'>
<h2 style='margin:0 0 8px'>Keyword report: $($toReport.Count) $label</h2>
<p style='color:#666;margin:0 0 12px'>Last $daysBack days &middot; $scanned emails scanned &middot; $($results.Count) matches in total</p>
<ul>$($counts -join '')</ul>
<table style='border-collapse:collapse;font-size:13px' border='1' bordercolor='#dddddd'>
<tr style='background:#f3f3f3'><th style='padding:4px 8px;text-align:left'>Received</th><th style='padding:4px 8px;text-align:left'>From</th><th style='padding:4px 8px;text-align:left'>Subject</th><th style='padding:4px 8px;text-align:left'>Keywords</th></tr>
$($rows -join "`n")
</table>
$(if ($toReport.Count -gt 100) { "<p>Showing the newest 100. Open the attached dashboard for all of them.</p>" })
</div>
"@
        $mail = $outlook.CreateItem(0)
        $mail.To = $to
        $mail.Subject = "Keyword report: $($toReport.Count) $label ($(Get-Date -Format 'MMM d'))"
        $mail.HTMLBody = $body
        if ($attach) { [void]$mail.Attachments.Add($dashPath) }
        $mail.Send()
        Write-Host "Report emailed to $to"
    }
}

if (-not $NoOpen) { Start-Process $dashPath }
