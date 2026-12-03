# SmartBid.ps1 - reads the bidder lists you export from SmartBid.
#
# SmartBid has no public API, so the tracker reads the reports you export from it instead:
# in SmartBid, open a project's bidder list (for example "All Bidders List"), export it to Excel,
# and save it in the SmartBid exports folder. Each sync reads every file in that folder.
# Save a newer export over the old one (same file name) to keep a project up to date.
#
# Reads .xlsx and .csv directly. Old-style .xls files are read if they are really web pages
# (as some websites export them), otherwise through Excel if it is installed.

# Column headings the tracker recognizes, in order of preference (case and punctuation are ignored).
$script:SbHeadings = [ordered]@{
    Company  = @('company', 'company name', 'bidder', 'bidder name', 'bidder company', 'subcontractor', 'sub', 'vendor', 'firm', 'organization')
    Trade    = @('trade', 'trades', 'bid package', 'package', 'scope', 'scope of work', 'division', 'csi division', 'csi', 'category', 'cost code', 'work type')
    Contact  = @('contact', 'contact name', 'contacts', 'estimator', 'name', 'invitee', 'recipient')
    Email    = @('email', 'e mail', 'email address', 'contact email')
    Phone    = @('phone', 'phone number', 'office phone', 'office', 'cell', 'cell phone', 'mobile', 'contact phone')
    Response = @('response', 'bid response', 'bidding status', 'bid status', 'status', 'intent', 'intent to bid', 'will bid', 'bidding', 'rsvp', 'reply')
    Viewed   = @('last viewed', 'viewed', 'date viewed', 'viewed on', 'last accessed', 'downloaded', 'last download', 'plans viewed', 'opened')
    Amount   = @('bid amount', 'amount', 'base bid', 'bid', 'bid total', 'total', 'price', 'quote', 'quote amount')
    Due      = @('bid date', 'bid due', 'bids due', 'due date', 'bid due date', 'due', 'bid deadline')
    Project  = @('project', 'project name', 'job', 'job name')
    Number   = @('project number', 'project no', 'project #', 'job number', 'job no', 'job #')
    Invited  = @('invited', 'date invited', 'invite date', 'invited on', 'sent', 'date sent')
    Submitted = @('bid submitted', 'submitted', 'date submitted', 'bid received', 'received')
}

function ConvertTo-HeadingKey([string]$s) {
    return (($s.ToLower() -replace '[^a-z0-9#]+', ' ').Trim())
}

# ---------------------------------------------------------------- reading files into rows of text

function Read-XlsxRows([string]$Path) {
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    # Opened with sharing, so it still works while the file is open in Excel.
    $fs = [System.IO.File]::Open($Path, 'Open', 'Read', 'ReadWrite')
    $zip = New-Object System.IO.Compression.ZipArchive($fs, [System.IO.Compression.ZipArchiveMode]::Read)
    try {
        $readXml = {
            param([string]$Name)
            $e = $zip.GetEntry($Name)
            if (-not $e) { return $null }
            $sr = New-Object System.IO.StreamReader($e.Open(), [System.Text.Encoding]::UTF8)
            try { $x = New-Object System.Xml.XmlDocument; $x.XmlResolver = $null; $x.LoadXml($sr.ReadToEnd()); return $x } finally { $sr.Close() }
        }
        $strings = New-Object System.Collections.Generic.List[string]
        $ss = & $readXml 'xl/sharedStrings.xml'
        if ($ss) {
            foreach ($si in $ss.SelectNodes("//*[local-name()='si']")) {
                $t = ($si.SelectNodes(".//*[local-name()='t' and not(ancestor::*[local-name()='rPh'])]") | ForEach-Object { $_.InnerText }) -join ''
                $strings.Add($t)
            }
        }
        # The first sheet, in the workbook's own order.
        $sheetPath = 'xl/worksheets/sheet1.xml'
        $wb = & $readXml 'xl/workbook.xml'
        $rels = & $readXml 'xl/_rels/workbook.xml.rels'
        if ($wb -and $rels) {
            $first = $wb.SelectSingleNode("//*[local-name()='sheet']")
            if ($first) {
                $rid = $first.GetAttribute('id', 'http://schemas.openxmlformats.org/officeDocument/2006/relationships')
                foreach ($rel in $rels.SelectNodes("//*[local-name()='Relationship']")) {
                    if ($rel.GetAttribute('Id') -eq $rid) {
                        $t = $rel.GetAttribute('Target')
                        if ($t.StartsWith('/')) { $sheetPath = $t.TrimStart('/') } else { $sheetPath = 'xl/' + $t }
                    }
                }
            }
        }
        $sheet = & $readXml $sheetPath
        if (-not $sheet) { throw "No worksheet found in $([IO.Path]::GetFileName($Path))." }
        $rows = New-Object System.Collections.ArrayList
        foreach ($row in $sheet.SelectNodes("//*[local-name()='sheetData']/*[local-name()='row']")) {
            $cells = New-Object System.Collections.Generic.List[string]
            $col = 0
            foreach ($c in $row.SelectNodes("*[local-name()='c']")) {
                $ref = $c.GetAttribute('r')
                if ($ref -match '^([A-Z]+)') {
                    $col = 0
                    foreach ($ch in $Matches[1].ToCharArray()) { $col = $col * 26 + ([int]$ch - 64) }
                    $col--
                }
                while ($cells.Count -lt $col) { $cells.Add('') }
                $type = $c.GetAttribute('t')
                $v = $c.SelectSingleNode("*[local-name()='v']")
                $text = ''
                if ($type -eq 's' -and $v) { $i = [int]$v.InnerText; if ($i -lt $strings.Count) { $text = $strings[$i] } }
                elseif ($type -eq 'inlineStr') { $text = $c.InnerText }
                elseif ($type -eq 'b' -and $v) { if ($v.InnerText -eq '1') { $text = 'TRUE' } else { $text = 'FALSE' } }
                elseif ($v) { $text = $v.InnerText }
                $cells.Add($text.Trim())
                $col++
            }
            [void]$rows.Add(@($cells))
        }
        return ,$rows
    } finally {
        $zip.Dispose(); $fs.Close()
    }
}

function Read-CsvRows([string]$Path) {
    Add-Type -AssemblyName Microsoft.VisualBasic
    $fs = [System.IO.File]::Open($Path, 'Open', 'Read', 'ReadWrite')
    $parser = New-Object Microsoft.VisualBasic.FileIO.TextFieldParser($fs, [System.Text.Encoding]::UTF8, $true)
    try {
        $parser.TextFieldType = 'Delimited'
        $parser.SetDelimiters(',')
        $parser.HasFieldsEnclosedInQuotes = $true
        $rows = New-Object System.Collections.ArrayList
        while (-not $parser.EndOfData) {
            try { [void]$rows.Add(@($parser.ReadFields() | ForEach-Object { ([string]$_).Trim() })) } catch { }
        }
        return ,$rows
    } finally { $parser.Close(); $fs.Close() }
}

# Some websites "export to Excel" as a web page with an .xls name. Reads the table rows from it.
function Read-HtmlTableRows([string]$Text) {
    Add-Type -AssemblyName System.Web
    $rows = New-Object System.Collections.ArrayList
    $text = [regex]::Replace($Text, '(?is)<(script|style)\b.*?</\1>', '')
    foreach ($tr in [regex]::Matches($text, '(?is)<tr\b[^>]*>(.*?)</tr>')) {
        $cells = New-Object System.Collections.Generic.List[string]
        foreach ($td in [regex]::Matches($tr.Groups[1].Value, '(?is)<t([dh])\b([^>]*)>(.*?)</t[dh]>')) {
            $v = [regex]::Replace($td.Groups[3].Value, '(?i)<br\s*/?>', ' ')
            $v = [System.Web.HttpUtility]::HtmlDecode([regex]::Replace($v, '<[^>]+>', ''))
            $cells.Add((($v -replace '\s+', ' ').Trim()))
            if ($td.Groups[2].Value -match '(?i)colspan\s*=\s*"?(\d+)') { for ($k = 1; $k -lt [int]$Matches[1]; $k++) { $cells.Add('') } }
        }
        [void]$rows.Add(@($cells))
    }
    return ,$rows
}

# A real (binary) .xls file: let Excel, if installed, save a copy as .xlsx.
function Convert-XlsWithExcel([string]$Path) {
    $excel = $null
    try { $excel = New-Object -ComObject Excel.Application } catch {
        throw ("{0} is an old-style Excel file. Open it in Excel and save it as .xlsx (Excel Workbook) or .csv." -f [IO.Path]::GetFileName($Path))
    }
    $tmp = Join-Path ([IO.Path]::GetTempPath()) ('bidtracker-' + [guid]::NewGuid().ToString('N') + '.xlsx')
    try {
        $excel.Visible = $false; $excel.DisplayAlerts = $false
        $wb = $excel.Workbooks.Open($Path, 0, $true)
        $wb.SaveAs($tmp, 51)
        $wb.Close($false)
        return $tmp
    } finally {
        $excel.Quit()
        [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($excel)
    }
}

function Read-SheetRows([string]$Path) {
    $ext = [IO.Path]::GetExtension($Path).ToLower()
    if ($ext -eq '.csv' -or $ext -eq '.txt') { return (Read-CsvRows $Path) }
    $head = New-Object byte[] 8
    $fs = [System.IO.File]::Open($Path, 'Open', 'Read', 'ReadWrite')
    try { [void]$fs.Read($head, 0, 8) } finally { $fs.Close() }
    if ($head[0] -eq 0x50 -and $head[1] -eq 0x4B) { return (Read-XlsxRows $Path) }           # zip = .xlsx
    if ($head[0] -eq 0xD0 -and $head[1] -eq 0xCF) {                                          # binary .xls
        $tmp = Convert-XlsWithExcel $Path
        try { return (Read-XlsxRows $tmp) } finally { Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue }
    }
    $fs = [System.IO.File]::Open($Path, 'Open', 'Read', 'ReadWrite')
    $sr = New-Object System.IO.StreamReader($fs, $true)
    try { $text = $sr.ReadToEnd() } finally { $sr.Close() }
    if ($text -match '(?i)<table') { return (Read-HtmlTableRows $text) }
    return (Read-CsvRows $Path)
}

# ---------------------------------------------------------------- turning rows into bidders

function Find-HeaderRow($Rows) {
    $best = -1; $bestScore = 0; $bestMap = $null
    $limit = [Math]::Min(@($Rows).Count, 40)
    for ($r = 0; $r -lt $limit; $r++) {
        $map = @{}
        $cells = @($Rows[$r])
        foreach ($field in $script:SbHeadings.Keys) {
            $names = $script:SbHeadings[$field]
            $hit = -1; $rank = 999
            for ($c = 0; $c -lt $cells.Count; $c++) {
                $k = ConvertTo-HeadingKey ([string]$cells[$c])
                if (-not $k) { continue }
                $i = [array]::IndexOf($names, $k)
                if ($i -ge 0 -and $i -lt $rank -and -not ($map.Values -contains $c)) { $hit = $c; $rank = $i }
            }
            if ($hit -ge 0) { $map[$field] = $hit }
        }
        $score = $map.Count
        if ($map.ContainsKey('Company') -and $score -gt $bestScore) { $best = $r; $bestScore = $score; $bestMap = $map }
    }
    if ($best -lt 0 -or $bestScore -lt 2) { return $null }
    return @{ Row = $best; Map = $bestMap }
}

# Excel stores dates as numbers (days since 1899-12-30); turns those back into dates.
function ConvertFrom-SheetDate([string]$s, [switch]$WithTime) {
    if (-not $s) { return '' }
    $d = 0.0
    if ([double]::TryParse($s, [System.Globalization.NumberStyles]::Float, [System.Globalization.CultureInfo]::InvariantCulture, [ref]$d) -and $d -gt 20000 -and $d -lt 80000) {
        $dt = [DateTime]::FromOADate($d)
        if ($WithTime -and $dt.TimeOfDay.TotalSeconds -gt 0) { return $dt.ToString('yyyy-MM-ddTHH:mm:ss') }
        return $dt.ToString('yyyy-MM-dd')
    }
    $parsed = [DateTime]::MinValue
    if ([DateTime]::TryParse($s, [System.Globalization.CultureInfo]::CurrentCulture, [System.Globalization.DateTimeStyles]::AllowWhiteSpaces, [ref]$parsed) -or
        [DateTime]::TryParse($s, [System.Globalization.CultureInfo]::InvariantCulture, [System.Globalization.DateTimeStyles]::AllowWhiteSpaces, [ref]$parsed)) {
        if ($WithTime -and $parsed.TimeOfDay.TotalSeconds -gt 0) { return $parsed.ToString('yyyy-MM-ddTHH:mm:ss') }
        return $parsed.ToString('yyyy-MM-dd')
    }
    return $s
}

function ConvertTo-KeyText([string]$s) { return (($s.ToLower() -replace '[^a-z0-9]+', ' ').Trim()) }

# Reads one export. Returns @{ Packages; Invites; ProjectKey } like Read-BcProject.
function Read-SbFile($cfg, [System.IO.FileInfo]$File) {
    $rows = Read-SheetRows $File.FullName
    $h = Find-HeaderRow $rows
    if (-not $h) {
        throw ("{0}: couldn't find the column headings (the tracker looks for a Company or Bidder column, plus columns such as Trade, Contact, Response)." -f $File.Name)
    }
    $map = $h.Map
    $get = {
        param($cells, [string]$field)
        if ($map.ContainsKey($field) -and $map[$field] -lt @($cells).Count) { return [string]$cells[$map[$field]] }
        return ''
    }

    # Project name: the Project column, else the title text above the headings, else the file name.
    $title = ''; $titleDue = ''
    for ($r = 0; $r -lt $h.Row; $r++) {
        foreach ($c in @($rows[$r])) {
            $t = [string]$c
            if (-not $t) { continue }
            if ($t -match '(?i)^\s*(bid date|bids due|due date|bid due)\s*:?\s*(.+)$') { $titleDue = ConvertFrom-SheetDate $Matches[2].Trim() -WithTime; continue }
            if ($t -match '(?i)^\s*project( name)?\s*:\s*(.+)$') { $title = $Matches[2].Trim(); continue }
            # "Harbor Point - All Bidders List" -> "Harbor Point"
            $t = ($t -replace '(?i)\s*[-:|]?\s*\(?(all |invited |project )?bidders?( list| report)?\)?\s*$', '').Trim()
            if (-not $title -and $t -and $t -notmatch '(?i)^(report|smartbid|printed|page \d)|^[\d/\s:apm.-]+$') { $title = $t }
        }
    }
    $fileName = [IO.Path]::GetFileNameWithoutExtension($File.Name)

    $packages = [ordered]@{}
    $invites = New-Object System.Collections.ArrayList
    $seen = @{}
    $section = ''
    for ($r = $h.Row + 1; $r -lt @($rows).Count; $r++) {
        $cells = @($rows[$r])
        $filled = @($cells | Where-Object { $_ })
        if (-not $filled.Count) { continue }
        $company = & $get $cells 'Company'
        # A row with a single value is a group heading (usually the trade), when there's no Trade column.
        if ($filled.Count -eq 1 -and -not $map.ContainsKey('Trade')) { $section = [string]$filled[0]; continue }
        if (-not $company) {
            if ($filled.Count -eq 1 -and -not $map.ContainsKey('Trade')) { $section = [string]$filled[0] }
            elseif ($filled.Count -eq 1 -and $map.ContainsKey('Trade') -and (& $get $cells 'Trade')) { $section = & $get $cells 'Trade' }
            continue
        }
        if ((ConvertTo-HeadingKey $company) -eq (ConvertTo-HeadingKey ([string]@($rows[$h.Row])[$map['Company']]))) { continue }   # repeated headings
        if ($company -match '(?i)^(total|count|number of)') { continue }

        $project = & $get $cells 'Project'
        if (-not $project) { $project = $title }
        if (-not $project) { $project = $fileName }
        $number = & $get $cells 'Number'
        $trade = & $get $cells 'Trade'
        if (-not $trade) { $trade = $section }
        if (-not $trade) { $trade = 'All trades' }
        $due = ConvertFrom-SheetDate (& $get $cells 'Due') -WithTime
        if (-not $due) { $due = $titleDue }

        $pkey = 'sb:' + (ConvertTo-KeyText $project)
        $pkgKey = $pkey + ':' + (ConvertTo-KeyText $trade)
        if (-not $packages.Contains($pkgKey)) {
            $packages[$pkgKey] = New-PackageRecord 'SmartBid' $number $project $pkey $pkgKey $trade $due '' ''
            $packages[$pkgKey]['File'] = $File.Name
        } elseif ($due -and -not $packages[$pkgKey]['Bids Due']) { $packages[$pkgKey]['Bids Due'] = $due }
        $pk = $packages[$pkgKey]

        $rawResponse = & $get $cells 'Response'
        $amount = & $get $cells 'Amount'
        $submitted = ConvertFrom-SheetDate (& $get $cells 'Submitted') -WithTime
        $response = Get-ResponseCategory $rawResponse
        if (($amount -and $amount -match '\d' -and $response -ne 'Declined') -or ($submitted -and $submitted -notmatch '(?i)^(no|false)$')) { $response = 'Bid submitted' }
        $viewed = ConvertFrom-SheetDate (& $get $cells 'Viewed') -WithTime
        if ($viewed -match '(?i)^(no|false|n)$') { $viewed = '' }
        if ($response -eq 'No response' -and $viewed) { $response = 'Viewed' }

        $key = $pkgKey + ':' + (ConvertTo-KeyText $company)
        if ($seen.ContainsKey($key)) {
            # Same company listed again in this trade (another contact): add the contact to the first row.
            $prev = $seen[$key]
            foreach ($f in 'Contact', 'Email', 'Phone') {
                $v = & $get $cells $f
                if ($v -and ([string]$prev[$f]).IndexOf($v) -lt 0) { $prev[$f] = ((@([string]$prev[$f], $v) | Where-Object { $_ }) -join '; ') }
            }
            if ((Get-ResponseRank $response) -gt (Get-ResponseRank $prev['Response'])) { $prev['Response'] = $response; $prev['Source Status'] = $rawResponse }
            continue
        }
        $rec = New-InviteRecord $pk $company (& $get $cells 'Contact') (& $get $cells 'Email') (& $get $cells 'Phone') $response $rawResponse $key
        $rec['Last Viewed'] = $viewed
        $rec['Invited'] = ConvertFrom-SheetDate (& $get $cells 'Invited')
        if ($response -eq 'Bid submitted') {
            if ($amount) { $rec['Bid Amount'] = Format-Money $amount }
            if ($submitted -match '^\d{4}-') { $rec['Bid Submitted'] = $submitted }
        }
        $seen[$key] = $rec
        [void]$invites.Add($rec)
    }
    if (-not $invites.Count) { throw ("{0}: found the headings but no bidders under them." -f $File.Name) }
    return @{ Packages = @($packages.Values); Invites = $invites }
}

# Reads every export in the SmartBid exports folder. When two files hold the same project,
# the newer file wins. Returns @{ Projects; Packages; Invites; Scopes }.
function Read-SbFolder($cfg, [System.Collections.ArrayList]$Warnings) {
    $folder = [string]$cfg.SbImportFolder
    $result = @{ Projects = (New-Object System.Collections.ArrayList); Packages = (New-Object System.Collections.ArrayList)
                 Invites = (New-Object System.Collections.ArrayList); Scopes = @{} }
    if (-not $folder) { [void]$Warnings.Add('SmartBid: no exports folder is set.'); return $result }
    if (-not (Test-Path -LiteralPath $folder)) {
        New-Item -ItemType Directory -Path $folder -Force | Out-Null
        [void]$Warnings.Add("SmartBid: the exports folder is empty. Export a bidder list from SmartBid to Excel and save it in $folder")
        return $result
    }
    $files = @(Get-ChildItem -LiteralPath $folder -File | Where-Object { $_.Extension -match '^\.(xlsx|xls|csv)$' -and -not $_.Name.StartsWith('~$') } |
               Sort-Object LastWriteTime)
    if (-not $files.Count) {
        [void]$Warnings.Add("SmartBid: no exports yet. Export a bidder list from SmartBid to Excel and save it in $folder")
        return $result
    }
    $byProject = [ordered]@{}
    foreach ($f in $files) {
        try {
            $one = Read-SbFile $cfg $f
            foreach ($scope in @($one.Packages | ForEach-Object { $_['Project Key'] } | Select-Object -Unique)) {
                $byProject[$scope] = @{
                    File = $f
                    Packages = @($one.Packages | Where-Object { $_['Project Key'] -eq $scope })
                    Invites = @($one.Invites | Where-Object { $_['Project Key'] -eq $scope })
                }
            }
        } catch {
            [void]$Warnings.Add(('SmartBid: ' + (Get-ErrorText $_)))
        }
    }
    foreach ($scope in $byProject.Keys) {
        $p = $byProject[$scope]
        $first = $p.Packages[0]
        [void]$result.Projects.Add([pscustomobject][ordered]@{
            key = $scope; source = 'SmartBid'; name = $first['Project']; number = $first['Project Number']
            file = $p.File.Name; exported = $p.File.LastWriteTime.ToString('yyyy-MM-ddTHH:mm:ss')
        })
        foreach ($x in $p.Packages) { [void]$result.Packages.Add($x) }
        foreach ($x in $p.Invites) { [void]$result.Invites.Add($x) }
        $result.Scopes[$scope] = $true
    }
    return $result
}
