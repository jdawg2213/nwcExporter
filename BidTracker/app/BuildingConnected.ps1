# BuildingConnected.ps1 - talking to BuildingConnected through the official Autodesk API (APS).
#
# You log in with YOUR OWN Autodesk account, so the tracker only sees what you can see in
# BuildingConnected. It needs a free app you create at aps.autodesk.com (see README), and
# Autodesk only opens the BuildingConnected API to BuildingConnected Pro accounts.
# The tracker only reads. It never changes anything in BuildingConnected.

Add-Type -AssemblyName System.Web
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
try { [System.Net.WebRequest]::DefaultWebProxy.Credentials = [System.Net.CredentialCache]::DefaultCredentials } catch { }

function New-TrackerError([string]$Message, [int]$Status = 0) {
    $ex = New-Object System.Exception $Message
    $ex.Data['Status'] = $Status
    return $ex
}

function Get-ErrorStatus($err) {
    $e = $err
    if ($e -is [System.Management.Automation.ErrorRecord]) { $e = $e.Exception }
    while ($e) {
        if ($e.Data -and $e.Data.Contains('Status')) { return [int]$e.Data['Status'] }
        $e = $e.InnerException
    }
    return 0
}

# ---------------------------------------------------------------- HTTP

function ConvertTo-QueryString($Params) {
    if (-not $Params) { return '' }
    $parts = foreach ($k in $Params.Keys) {
        '{0}={1}' -f [uri]::EscapeDataString([string]$k), [uri]::EscapeDataString([string]$Params[$k])
    }
    return ($parts -join '&')
}

# One web request. Never throws for HTTP error codes; returns Status, Body, ContentType, RetryAfter.
function Invoke-Http {
    param(
        [string]$Method = 'GET',
        [string]$Url,
        [hashtable]$Headers = @{},
        [string]$FormBody = $null,
        [int]$TimeoutSec = 60
    )
    $req = [System.Net.HttpWebRequest]::Create($Url)
    $req.Method = $Method
    $req.Timeout = $TimeoutSec * 1000
    $req.ReadWriteTimeout = $TimeoutSec * 1000
    $req.UserAgent = "BidTracker/$($script:AppVersion) (Windows PowerShell)"
    $req.Accept = 'application/json'
    $req.AutomaticDecompression = [System.Net.DecompressionMethods]::GZip -bor [System.Net.DecompressionMethods]::Deflate
    if (([uri]$Url).IsLoopback) { $req.Proxy = $null }   # never send local requests through a company proxy
    foreach ($k in $Headers.Keys) {
        if ($k -eq 'Accept') { $req.Accept = $Headers[$k] } else { $req.Headers[$k] = $Headers[$k] }
    }
    if ($PSBoundParameters.ContainsKey('FormBody')) {   # (a [string] parameter is never $null)
        $bytes = [System.Text.Encoding]::UTF8.GetBytes($FormBody)
        $req.ContentType = 'application/x-www-form-urlencoded'
        $req.ContentLength = $bytes.Length
        $s = $req.GetRequestStream(); $s.Write($bytes, 0, $bytes.Length); $s.Close()
    }
    $resp = $null
    try {
        $resp = $req.GetResponse()
    } catch {
        # PowerShell wraps .NET errors; find the WebException, which carries the HTTP error response.
        $we = $_.Exception
        while ($we -and -not ($we -is [System.Net.WebException])) { $we = $we.InnerException }
        if ($we -and $we.Response) { $resp = $we.Response }
        else { throw (New-TrackerError ("Couldn't reach {0}: {1}" -f ([uri]$Url).Host, (Get-ErrorText $_)) 0) }
    }
    try {
        $reader = New-Object System.IO.StreamReader($resp.GetResponseStream(), [System.Text.Encoding]::UTF8)
        $body = $reader.ReadToEnd()
        $reader.Close()
        return [pscustomobject]@{
            Status      = [int]$resp.StatusCode
            Body        = $body
            ContentType = [string]$resp.ContentType
            RetryAfter  = [string]$resp.Headers['Retry-After']
        }
    } finally {
        $resp.Close()
    }
}

function Get-ErrorMessageFromBody([string]$Body) {
    try {
        $j = $Body | ConvertFrom-Json
        foreach ($k in 'developerMessage', 'errors', 'error_description', 'detail', 'title', 'error', 'message') {
            if ($j.$k) { return ([string]($j.$k | ConvertTo-Json -Compress -Depth 3)).Trim('"') }
        }
    } catch { }
    if ($Body.Length -gt 200) { return $Body.Substring(0, 200) }
    return $Body
}

# ---------------------------------------------------------------- Autodesk login (OAuth, 3-legged)

function Get-RedirectUri($cfg) { return ('http://localhost:{0}/callback' -f $cfg.Port) }

function Save-Token($tok) {
    $tok | Add-Member -NotePropertyName obtained_at -NotePropertyValue ([DateTimeOffset]::UtcNow.ToUnixTimeSeconds()) -Force
    Save-SecretFile $script:TokenPath $tok
}

function Get-SavedToken { return (Read-SecretFile $script:TokenPath) }

function Remove-Logins {
    if (Test-Path -LiteralPath $script:TokenPath) { Remove-Item -LiteralPath $script:TokenPath -Force -ErrorAction SilentlyContinue }
}

function Request-Token($cfg, [hashtable]$Form) {
    $basic = [Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes(('{0}:{1}' -f $cfg.ClientId, (Get-ClientSecret $cfg))))
    $r = Invoke-Http -Method POST -Url ($cfg.ApsUrl + '/authentication/v2/token') -Headers @{ Authorization = "Basic $basic" } `
            -FormBody (ConvertTo-QueryString $Form)
    if ($r.Status -ne 200) {
        throw (New-TrackerError ("Autodesk refused the login ({0}): {1}" -f $r.Status, (Get-ErrorMessageFromBody $r.Body)) 401)
    }
    $tok = $r.Body | ConvertFrom-Json
    Save-Token $tok
    return $tok
}

# Opens the Autodesk login page in your normal browser and waits for it to send the browser back
# to http://localhost:<port>/callback. $Pump is called while waiting (keeps the window responsive).
function Invoke-ApiLogin($cfg, [scriptblock]$Pump = $null, [int]$TimeoutSec = 300) {
    if (-not (Test-ApiConfigured $cfg)) { throw 'Enter the Client ID and Client secret of your Autodesk app first.' }
    $state = [guid]::NewGuid().ToString('N')
    $listener = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::Loopback, [int]$cfg.Port)
    try { $listener.Start() } catch {
        throw ("Port {0} is in use by another program. Close it, or change Port in the settings file." -f $cfg.Port)
    }
    try {
        $q = ConvertTo-QueryString ([ordered]@{ response_type = 'code'; client_id = $cfg.ClientId; redirect_uri = (Get-RedirectUri $cfg)
                                               scope = $cfg.Scope; state = $state })
        Start-Process ($cfg.ApsUrl + '/authentication/v2/authorize?' + $q)
        $deadline = (Get-Date).AddSeconds($TimeoutSec)
        while ((Get-Date) -lt $deadline) {
            if (-not $listener.Pending()) {
                if ($Pump) { & $Pump }
                Start-Sleep -Milliseconds 150
                continue
            }
            $client = $listener.AcceptTcpClient()
            $ok = $false; $message = ''; $path = ''
            try {
                $stream = $client.GetStream()
                $stream.ReadTimeout = 5000
                $reader = New-Object System.IO.StreamReader($stream)
                $requestLine = $reader.ReadLine()
                if ($requestLine -match '^GET (\S+) ') { $path = $Matches[1] }
                if ($path -like '/callback*') {
                    $qs = [System.Web.HttpUtility]::ParseQueryString(([uri]('http://localhost' + $path)).Query)
                    if ($qs['state'] -ne $state) { $message = 'This login link has expired. Go back to Bid Tracker and click Log in again.' }
                    elseif ($qs['code']) { $code = $qs['code']; $ok = $true; $message = 'You are logged in. You can close this tab and go back to Bid Tracker.' }
                    else { $message = 'Login was cancelled: ' + $qs['error_description'] + $qs['error'] }
                }
                $html = '<html><body style="font-family:Segoe UI,sans-serif;padding:40px"><h2>Bid Tracker</h2><p>' +
                        [System.Web.HttpUtility]::HtmlEncode($message) + '</p></body></html>'
                $bytes = [System.Text.Encoding]::UTF8.GetBytes($html)
                $status = '200 OK'
                if (-not $path.StartsWith('/callback')) { $status = '404 Not Found' }
                $head = [System.Text.Encoding]::ASCII.GetBytes("HTTP/1.1 $status`r`nContent-Type: text/html; charset=utf-8`r`nContent-Length: $($bytes.Length)`r`nConnection: close`r`n`r`n")
                $stream.Write($head, 0, $head.Length)
                $stream.Write($bytes, 0, $bytes.Length)
                $stream.Flush()
            } catch {
                # Browsers sometimes open a connection and send nothing; ignore it.
                $path = ''
            } finally {
                $client.Close()
            }
            if ($ok) {
                [void](Request-Token $cfg @{ grant_type = 'authorization_code'; code = $code; redirect_uri = (Get-RedirectUri $cfg) })
                Write-Log 'Logged in to Autodesk (BuildingConnected).'
                return $true
            }
            if ($message -and $path.StartsWith('/callback')) { throw $message }
        }
        throw 'Timed out waiting for the Autodesk login.'
    } finally {
        $listener.Stop()
    }
}

function Get-AccessToken($cfg, [switch]$ForceRefresh) {
    $tok = Get-SavedToken
    if (-not $tok) { throw (New-TrackerError 'Not logged in to BuildingConnected. Open Bid Tracker Settings and click "Log in to BuildingConnected".' 401) }
    $expires = [long]$tok.obtained_at + [long]$tok.expires_in - 120
    if ($ForceRefresh -or [DateTimeOffset]::UtcNow.ToUnixTimeSeconds() -gt $expires) {
        try {
            $tok = Request-Token $cfg @{ grant_type = 'refresh_token'; refresh_token = [string]$tok.refresh_token; scope = $cfg.Scope }
        } catch {
            Remove-Item -LiteralPath $script:TokenPath -Force -ErrorAction SilentlyContinue
            throw (New-TrackerError 'Your BuildingConnected login expired. Open Bid Tracker Settings and log in again.' 401)
        }
    }
    return [string]$tok.access_token
}

# ---------------------------------------------------------------- reading data

function Invoke-BcGet($cfg, [string]$Url) {
    for ($attempt = 1; $attempt -le 4; $attempt++) {
        $token = Get-AccessToken $cfg -ForceRefresh:($attempt -eq 2 -and $script:LastBcStatus -eq 401)
        $r = Invoke-Http -Url $Url -Headers @{ Authorization = "Bearer $token" }
        $script:LastBcStatus = $r.Status
        if ($r.Status -eq 429 -and $attempt -lt 4) {
            $wait = 20; try { $wait = [int]$r.RetryAfter } catch { }
            Start-Sleep -Seconds ([Math]::Min([Math]::Max($wait, 5), 120))
            continue
        }
        if ($r.Status -eq 401 -and $attempt -eq 1) { continue }
        if ($r.Status -eq 401) {
            throw (New-TrackerError 'BuildingConnected refused your login. Open Bid Tracker Settings and log in again.' 401)
        }
        if ($r.Status -eq 403) {
            throw (New-TrackerError ('BuildingConnected refused access (403): {0}. The BuildingConnected API needs a BuildingConnected Pro account.' -f (Get-ErrorMessageFromBody $r.Body)) 403)
        }
        if ($r.Status -ge 500 -and $attempt -lt 3) { Start-Sleep -Seconds 5; continue }
        if ($r.Status -ge 400) {
            throw (New-TrackerError ("{0} {1}" -f $r.Status, (Get-ErrorMessageFromBody $r.Body)) $r.Status)
        }
        if ($r.ContentType -notlike '*json*') { throw (New-TrackerError 'BuildingConnected returned a web page instead of data.' 502) }
        return ($r.Body | ConvertFrom-Json)
    }
}

# Follows BuildingConnected's paging (pagination.nextUrl or pagination.cursorState) and returns every item.
function Get-BcAll($cfg, [string]$Path, [hashtable]$Query = @{}) {
    $all = New-Object System.Collections.ArrayList
    $q = [ordered]@{}
    foreach ($k in $Query.Keys) { $q[$k] = $Query[$k] }
    $q['limit'] = 100
    $url = $cfg.BcApiUrl + $Path + '?' + (ConvertTo-QueryString $q)
    $seen = @{}
    for ($page = 0; $page -lt 1000; $page++) {
        $seen[$url] = $true
        $r = Invoke-BcGet $cfg $url
        $items = $r
        if ($r -and -not ($r -is [array])) {
            if ($r.PSObject.Properties['results']) { $items = $r.results }
            elseif ($r.PSObject.Properties['data']) { $items = $r.data }
        }
        $items = @($items | Where-Object { $null -ne $_ })
        foreach ($i in $items) { [void]$all.Add($i) }
        if (-not $items.Count -or -not $r.PSObject.Properties['pagination'] -or -not $r.pagination) { break }
        $next = $null
        if ($r.pagination.nextUrl) {
            $next = [string]$r.pagination.nextUrl
            if ($next.StartsWith('/')) { $next = $cfg.ApsUrl + $next }
        } elseif ($r.pagination.cursorState) {
            $q['cursorState'] = [string]$r.pagination.cursorState
            $next = $cfg.BcApiUrl + $Path + '?' + (ConvertTo-QueryString $q)
        }
        if (-not $next -or $seen.ContainsKey($next)) { break }
        $url = $next
    }
    return ,$all
}

# Keeps the first raw object of each kind in data\bc-sample.json, so a field the tracker reads
# wrongly can be found and fixed. It stays on your PC.
$script:BcSamples = [ordered]@{}
function Add-BcSample([string]$Kind, $Items) {
    if (-not $script:BcSamples.Contains($Kind) -and @($Items).Count) { $script:BcSamples[$Kind] = @($Items)[0] }
}
function Save-BcSamples {
    try { if ($script:BcSamples.Count) { Write-JsonFile $script:SamplePath $script:BcSamples 10 } } catch { }
}

# ---------------------------------------------------------------- reading BuildingConnected's objects

# Reads a value by one of several names; a name can be a path like "bidder.company.name".
function Get-Any($obj, [string[]]$Names) {
    foreach ($n in $Names) {
        $v = $obj
        foreach ($part in $n.Split('.')) {
            if ($null -eq $v) { break }
            if ($v -is [array]) { if ($v.Count) { $v = $v[0] } else { $v = $null; break } }
            if ($v.PSObject -and $v.PSObject.Properties[$part]) { $v = $v.$part } else { $v = $null; break }
        }
        if ($null -eq $v) { continue }
        if ($v -is [string] -and $v -eq '') { continue }
        if ($v -is [array] -and $v.Count -eq 0) { continue }
        return $v
    }
    return $null
}

function Get-PersonName($p) {
    if ($null -eq $p) { return '' }
    if ($p -is [string]) { return $p }
    $full = [string](Get-Any $p @('name', 'fullName'))
    if ($full) { return $full }
    return (((@([string](Get-Any $p @('firstName')), [string](Get-Any $p @('lastName'))) | Where-Object { $_ }) -join ' ').Trim())
}

function Get-BcProjects($cfg) {
    $raw = Get-BcAll $cfg '/projects'
    Add-BcSample 'project' $raw
    $list = foreach ($p in $raw) {
        if (-not $p.id) { continue }
        $state = [string](Get-Any $p @('state', 'status'))
        $closed = [bool](Get-Any $p @('isArchived', 'archived', 'isClosed'))
        if ($state -match 'CLOSED|ARCHIV|AWARD|LOST|CANCEL|COMPLETE|WON') { $closed = $true }
        $name = [string](Get-Any $p @('name', 'title'))
        if (-not $name) { $name = "Project $($p.id)" }
        [pscustomobject][ordered]@{
            id = [string]$p.id; name = $name; number = [string](Get-Any $p @('number', 'projectNumber', 'jobNumber'))
            state = (Get-StatusLabel $state); active = (-not $closed)
            bids_due = (Get-DateTimeText (Get-Any $p @('bidsDueAt', 'dueAt', 'bidDueDate', 'dueDate')))
            location = ((@([string](Get-Any $p @('location.city', 'address.city')), [string](Get-Any $p @('location.state', 'address.state'))) | Where-Object { $_ }) -join ', ')
        }
    }
    $sorted = @($list | Sort-Object @{ Expression = { -not $_.active } }, @{ Expression = { $_.bids_due }; Descending = $true }, name)
    Write-JsonFile $script:ProjectsPath $sorted
    return $sorted
}

function Get-BcLink($cfg, [string]$ProjectId, [string]$PackageId) {
    if (-not $PackageId) { return ('{0}/projects/{1}' -f $cfg.BcWebUrl, $ProjectId) }
    return ([string]$cfg.BcLinkPattern).Replace('{web}', $cfg.BcWebUrl).Replace('{projectId}', $ProjectId).Replace('{bidPackageId}', $PackageId)
}

# Bids for one project: by project if the API allows it, otherwise one bid package at a time.
function Get-BcBids($cfg, $Project, $Packages, [System.Collections.ArrayList]$Warnings) {
    try {
        return (Get-BcAll $cfg '/bids' @{ 'filter[projectId]' = $Project.id })
    } catch {
        $st = Get-ErrorStatus $_
        if ($st -eq 401) { throw }
        if ($st -ne 400 -and $st -ne 404 -and $st -ne 422) {
            [void]$Warnings.Add(("{0}: couldn't read bids ({1})" -f $Project.name, (Get-ErrorText $_)))
            return ,(New-Object System.Collections.ArrayList)
        }
    }
    $all = New-Object System.Collections.ArrayList
    foreach ($pk in $Packages) {
        try {
            foreach ($b in (Get-BcAll $cfg '/bids' @{ 'filter[bidPackageId]' = $pk.id })) { [void]$all.Add($b) }
        } catch {
            if ((Get-ErrorStatus $_) -eq 401) { throw }
            [void]$Warnings.Add(("{0} / {1}: couldn't read bids ({2})" -f $Project.name, $pk.name, (Get-ErrorText $_)))
        }
    }
    return ,$all
}

function Get-BidAmount($bid) {
    $v = Get-Any $bid @('total', 'totalAmount', 'amount', 'baseBid', 'bidAmount', 'value', 'price')
    if ($v -is [System.Management.Automation.PSCustomObject]) { $v = Get-Any $v @('amount', 'value', 'total') }
    if ($null -ne $v -and "$v" -ne '') { return (Format-Money $v) }
    $sum = 0.0; $any = $false
    foreach ($li in @(Get-Any $bid @('lineItems', 'items'))) {
        if ($null -eq $li) { continue }
        $a = Get-Any $li @('value', 'amount', 'total', 'price')
        if ($a -is [System.Management.Automation.PSCustomObject]) { $a = Get-Any $a @('amount', 'value') }
        $d = 0.0
        if ($null -ne $a -and [double]::TryParse([string]$a, [System.Globalization.NumberStyles]::Any, [System.Globalization.CultureInfo]::InvariantCulture, [ref]$d)) { $sum += $d; $any = $true }
    }
    if ($any) { return (Format-Money $sum) }
    return ''
}

# Reads one BuildingConnected project: its bid packages, every invited bidder, and their bids.
# Returns @{ Packages = <package records>; Invites = <bidder records> }.
function Read-BcProject($cfg, $Project, [System.Collections.ArrayList]$Warnings) {
    $pkRaw = Get-BcAll $cfg '/bid-packages' @{ 'filter[projectId]' = $Project.id }
    Add-BcSample 'bidPackage' $pkRaw
    $packages = New-Object System.Collections.ArrayList
    $pkById = @{}
    foreach ($b in $pkRaw) {
        if (-not $b.id) { continue }
        $name = [string](Get-Any $b @('name', 'title', 'trade'))
        $num = [string](Get-Any $b @('number', 'packageNumber', 'code'))
        if (-not $name) { $name = 'Bid package' }
        $due = Get-DateTimeText (Get-Any $b @('bidsDueAt', 'dueAt', 'bidDueDate', 'dueDate'))
        if (-not $due) { $due = $Project.bids_due }
        $rec = New-PackageRecord 'BuildingConnected' $Project.number $Project.name ('bc:' + $Project.id) ('bc:' + $Project.id + ':' + $b.id) `
                    (((@($num, $name) | Where-Object { $_ }) -join ' ')) $due (Get-StatusLabel ([string](Get-Any $b @('state', 'status')))) `
                    (Get-BcLink $cfg $Project.id ([string]$b.id))
        [void]$packages.Add($rec)
        $pkById[[string]$b.id] = $rec
    }

    $invRaw = Get-BcAll $cfg '/invites' @{ 'filter[projectId]' = $Project.id }
    Add-BcSample 'invite' $invRaw
    $bidRaw = Get-BcBids $cfg $Project $pkRaw $Warnings
    Add-BcSample 'bid' $bidRaw

    # Latest bid for each invite (or, if a bid has no invite id, for each bid package and company).
    $bids = @{}
    foreach ($b in $bidRaw) {
        $keys = @()
        $iid = [string](Get-Any $b @('inviteId', 'invite.id'))
        if ($iid) { $keys += "i:$iid" }
        $pkid = [string](Get-Any $b @('bidPackageId', 'bidPackage.id')); $cid = [string](Get-Any $b @('bidderCompanyId', 'companyId', 'bidderCompany.id'))
        if ($pkid -and $cid) { $keys += "c:${pkid}:$cid" }
        $when = Get-IsoText (Get-Any $b @('submittedAt', 'createdAt', 'updatedAt'))
        foreach ($k in $keys) {
            if (-not $bids.ContainsKey($k) -or [string]$bids[$k].When -lt $when) { $bids[$k] = @{ Bid = $b; When = $when } }
        }
    }

    $invites = New-Object System.Collections.ArrayList
    foreach ($i in $invRaw) {
        if (-not $i.id) { continue }
        $pkid = [string](Get-Any $i @('bidPackageId', 'bidPackage.id'))
        $pk = $pkById[$pkid]
        if (-not $pk) {
            $pk = New-PackageRecord 'BuildingConnected' $Project.number $Project.name ('bc:' + $Project.id) ('bc:' + $Project.id + ':' + $pkid) `
                    'Bid package' $Project.bids_due '' (Get-BcLink $cfg $Project.id $pkid)
            if ($pkid) { [void]$packages.Add($pk); $pkById[$pkid] = $pk }
        }
        $cid = [string](Get-Any $i @('bidderCompanyId', 'companyId', 'bidder.companyId', 'bidderCompany.id', 'company.id'))
        $company = [string](Get-Any $i @('bidderCompany.name', 'bidder.company.name', 'company.name', 'bidder.name', 'bidderCompanyName', 'companyName', 'bidderName', 'name'))
        $people = @(Get-Any $i @('invitees', 'contacts', 'users', 'bidder.contacts'))
        $first = $null
        if ($people.Count) { $first = $people[0] }
        if (-not $company -and $first) { $company = [string](Get-Any $first @('companyName', 'company.name')) }
        if (-not $company) { $company = 'Company ' + $(if ($cid) { $cid } else { $i.id }) }
        $contact = ((@($people | ForEach-Object { Get-PersonName $_ } | Where-Object { $_ })) -join '; ')
        $email = ((@($people | ForEach-Object { [string](Get-Any $_ @('email', 'emailAddress')) } | Where-Object { $_ })) -join '; ')
        $phone = ''
        if ($first) { $phone = [string](Get-Any $first @('phoneNumber', 'phone', 'cellPhone', 'officePhone')) }

        $raw = [string](Get-Any $i @('state', 'status', 'bidStatus', 'responseStatus', 'response', 'bidIntent', 'intent'))
        $bid = $null
        if ($bids.ContainsKey("i:$($i.id)")) { $bid = $bids["i:$($i.id)"] } elseif ($cid -and $bids.ContainsKey("c:${pkid}:$cid")) { $bid = $bids["c:${pkid}:$cid"] }
        $viewed = Get-DateTimeText (Get-Any $i @('lastViewedAt', 'viewedAt', 'firstViewedAt'))
        $response = Get-ResponseCategory $raw
        if ($bid) { $response = 'Bid submitted' }
        elseif ($response -eq 'No response' -or -not $raw) {
            if (Get-Any $i @('declinedAt', 'isDeclined')) { $response = 'Declined' }
            elseif (Get-Any $i @('acceptedAt', 'isAccepted', 'willBid')) { $response = 'Bidding' }
            elseif ($viewed -or (Get-Any $i @('isViewed', 'viewed'))) { $response = 'Viewed' }
        }
        $r = New-InviteRecord $pk $company $contact $email $phone $response (Get-StatusLabel $raw) ('bc:' + $Project.id + ':' + $i.id)
        $r['Last Viewed'] = $viewed
        $r['Invited'] = Get-DateText (Get-Any $i @('invitedAt', 'createdAt', 'sentAt'))
        if ($bid) {
            $r['Bid Amount'] = Get-BidAmount $bid.Bid
            $r['Bid Submitted'] = Get-DateTimeText $bid.When
        }
        [void]$invites.Add($r)
    }
    return @{ Packages = $packages; Invites = $invites }
}
