# Procore.ps1 - talking to Procore: web requests, logging in, and reading data.
#
# Two ways to log in, both as YOU, with only your own Procore permissions:
#   API  - the official Procore API, with a free app you register at developers.procore.com.
#   Edge - you log in to Procore in an Edge window the tracker opens. The tracker keeps that
#          login (encrypted) and uses it to read the same data the Procore website shows you.

Add-Type -AssemblyName System.Web
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
try { [System.Net.WebRequest]::DefaultWebProxy.Credentials = [System.Net.CredentialCache]::DefaultCredentials } catch { }

function New-ProcoreError([string]$Message, [int]$Status = 0) {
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

# One web request. Never throws for HTTP error codes; returns Status, Body, ContentType, Location.
function Invoke-Http {
    param(
        [string]$Method = 'GET',
        [string]$Url,
        [hashtable]$Headers = @{},
        [string]$FormBody = $null,
        [switch]$NoRedirect,
        [int]$TimeoutSec = 60
    )
    $req = [System.Net.HttpWebRequest]::Create($Url)
    $req.Method = $Method
    $req.Timeout = $TimeoutSec * 1000
    $req.ReadWriteTimeout = $TimeoutSec * 1000
    $req.UserAgent = "ProcoreTracker/$($script:AppVersion) (Windows PowerShell)"
    $req.Accept = 'application/json'
    $req.AutomaticDecompression = [System.Net.DecompressionMethods]::GZip -bor [System.Net.DecompressionMethods]::Deflate
    if ($NoRedirect) { $req.AllowAutoRedirect = $false }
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
        else { throw (New-ProcoreError ("Couldn't reach {0}: {1}" -f ([uri]$Url).Host, (Get-ErrorText $_)) 0) }
    }
    try {
        $reader = New-Object System.IO.StreamReader($resp.GetResponseStream(), [System.Text.Encoding]::UTF8)
        $body = $reader.ReadToEnd()
        $reader.Close()
        return [pscustomobject]@{
            Status      = [int]$resp.StatusCode
            Body        = $body
            ContentType = [string]$resp.ContentType
            Location    = [string]$resp.Headers['Location']
            RetryAfter  = [string]$resp.Headers['Retry-After']
        }
    } finally {
        $resp.Close()
    }
}

function Get-ErrorMessageFromBody([string]$Body) {
    try {
        $j = $Body | ConvertFrom-Json
        foreach ($k in 'errors', 'error_description', 'error', 'message') {
            if ($j.$k) { return ([string]($j.$k | ConvertTo-Json -Compress -Depth 3)).Trim('"') }
        }
    } catch { }
    if ($Body.Length -gt 200) { return $Body.Substring(0, 200) }
    return $Body
}

# ---------------------------------------------------------------- official API login (OAuth)

function Get-RedirectUri($cfg) { return ('http://localhost:{0}/callback' -f $cfg.Port) }

function Save-Token($tok) {
    $tok | Add-Member -NotePropertyName obtained_at -NotePropertyValue ([DateTimeOffset]::UtcNow.ToUnixTimeSeconds()) -Force
    Save-SecretFile $script:TokenPath $tok
}

function Get-SavedToken { return (Read-SecretFile $script:TokenPath) }

function Remove-Logins {
    foreach ($p in @($script:TokenPath, $script:CookiePath)) {
        if (Test-Path -LiteralPath $p) { Remove-Item -LiteralPath $p -Force -ErrorAction SilentlyContinue }
    }
}

function Request-Token($cfg, [hashtable]$Form) {
    $Form['client_id'] = $cfg.ClientId
    $Form['client_secret'] = (Get-ClientSecret $cfg)
    $Form['redirect_uri'] = (Get-RedirectUri $cfg)
    $r = Invoke-Http -Method POST -Url ($cfg.LoginUrl + '/oauth/token') -FormBody (ConvertTo-QueryString $Form)
    if ($r.Status -ne 200) {
        throw (New-ProcoreError ("Procore refused the login ({0}): {1}" -f $r.Status, (Get-ErrorMessageFromBody $r.Body)) 401)
    }
    $tok = $r.Body | ConvertFrom-Json
    Save-Token $tok
    return $tok
}

# Opens Procore's login page in your normal browser and waits for Procore to send the
# browser back to http://localhost:<port>/callback. $Pump is called while waiting (keeps the window responsive).
function Invoke-ApiLogin($cfg, [scriptblock]$Pump = $null, [int]$TimeoutSec = 300) {
    if (-not (Test-ApiConfigured $cfg)) { throw 'Enter the Client ID and Client secret of your Procore app first.' }
    $state = [guid]::NewGuid().ToString('N')
    $listener = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::Loopback, [int]$cfg.Port)
    try { $listener.Start() } catch {
        throw ("Port {0} is in use by another program. Close it, or change Port in the settings file." -f $cfg.Port)
    }
    try {
        $q = ConvertTo-QueryString ([ordered]@{ response_type = 'code'; client_id = $cfg.ClientId; redirect_uri = (Get-RedirectUri $cfg); state = $state })
        Start-Process ($cfg.LoginUrl + '/oauth/authorize?' + $q)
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
                    if ($qs['state'] -ne $state) { $message = 'This login link has expired. Go back to Procore Tracker and click Log in again.' }
                    elseif ($qs['code']) { $code = $qs['code']; $ok = $true; $message = 'You are logged in. You can close this tab and go back to Procore Tracker.' }
                    else { $message = 'Login was cancelled: ' + $qs['error_description'] + $qs['error'] }
                }
                $html = '<html><body style="font-family:Segoe UI,sans-serif;padding:40px"><h2>Procore Tracker</h2><p>' +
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
                [void](Request-Token $cfg @{ grant_type = 'authorization_code'; code = $code })
                Write-Log 'Logged in with the official Procore API.'
                return $true
            }
            if ($message -and $path.StartsWith('/callback')) { throw $message }
        }
        throw 'Timed out waiting for the Procore login.'
    } finally {
        $listener.Stop()
    }
}

function Get-AccessToken($cfg, [switch]$ForceRefresh) {
    $tok = Get-SavedToken
    if (-not $tok) { throw (New-ProcoreError 'Not logged in to the Procore API.' 401) }
    $expires = [long]$tok.obtained_at + [long]$tok.expires_in - 120
    if ($ForceRefresh -or [DateTimeOffset]::UtcNow.ToUnixTimeSeconds() -gt $expires) {
        try {
            $tok = Request-Token $cfg @{ grant_type = 'refresh_token'; refresh_token = [string]$tok.refresh_token }
        } catch {
            Remove-Item -LiteralPath $script:TokenPath -Force -ErrorAction SilentlyContinue
            throw (New-ProcoreError 'Your Procore API login expired. Open Procore Tracker Settings and log in again.' 401)
        }
    }
    return [string]$tok.access_token
}

# ---------------------------------------------------------------- Edge login

function Find-Edge {
    $candidates = @(
        (Join-Path ${env:ProgramFiles(x86)} 'Microsoft\Edge\Application\msedge.exe'),
        (Join-Path $env:ProgramFiles 'Microsoft\Edge\Application\msedge.exe'),
        (Join-Path $env:LOCALAPPDATA 'Microsoft\Edge\Application\msedge.exe')
    )
    foreach ($c in $candidates) { if ($c -and (Test-Path -LiteralPath $c)) { return $c } }
    try {
        $p = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\msedge.exe' -ErrorAction Stop).'(default)'
        if ($p -and (Test-Path -LiteralPath $p)) { return $p }
    } catch { }
    throw 'Microsoft Edge was not found on this PC.'
}

# Sends one command to Edge's built-in DevTools connection and returns the result.
function Invoke-EdgeCommand([string]$WsUrl, [string]$Method, $Params = $null) {
    $ws = New-Object System.Net.WebSockets.ClientWebSocket
    try { $ws.Options.Proxy = $null } catch { }
    $cts = New-Object System.Threading.CancellationTokenSource(20000)
    try {
        $ws.ConnectAsync([uri]$WsUrl, $cts.Token).Wait()
        $msg = [ordered]@{ id = 1; method = $Method }
        if ($Params) { $msg['params'] = $Params }
        $bytes = [System.Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject $msg -Depth 6 -Compress))
        $ws.SendAsync((New-Object System.ArraySegment[byte] -ArgumentList @(, $bytes)),
                      [System.Net.WebSockets.WebSocketMessageType]::Text, $true, $cts.Token).Wait()
        $buffer = New-Object byte[] 65536
        while ($true) {
            $ms = New-Object System.IO.MemoryStream
            do {
                $seg = New-Object System.ArraySegment[byte] -ArgumentList @(, $buffer)
                $res = $ws.ReceiveAsync($seg, $cts.Token).Result
                $ms.Write($buffer, 0, $res.Count)
            } while (-not $res.EndOfMessage)
            $text = [System.Text.Encoding]::UTF8.GetString($ms.ToArray())
            $j = $text | ConvertFrom-Json
            if ($j.id -eq 1) {
                if ($j.error) { throw ("Edge: " + $j.error.message) }
                return $j.result
            }
        }
    } finally {
        try { $ws.Dispose() } catch { }
        $cts.Dispose()
    }
}

function Get-EdgeWsUrl([int]$Port) {
    try {
        $r = Invoke-Http -Url ("http://127.0.0.1:{0}/json/version" -f $Port) -TimeoutSec 3
        if ($r.Status -eq 200) { return ($r.Body | ConvertFrom-Json).webSocketDebuggerUrl }
    } catch { }
    return $null
}

function Get-CookieHeader($cookies, [string]$Url) {
    $urlHost = ([uri]$Url).Host
    $pairs = foreach ($c in @($cookies)) {
        $d = ([string]$c.domain).TrimStart('.')
        if ($urlHost -eq $d -or $urlHost.EndsWith('.' + $d)) { '{0}={1}' -f $c.name, $c.value }
    }
    return ($pairs -join '; ')
}

function Test-CookieLogin($cfg, $cookies) {
    try {
        $r = Invoke-Http -Url ($cfg.WebUrl + '/rest/v1.0/me') -NoRedirect -TimeoutSec 20 `
                -Headers @{ Cookie = (Get-CookieHeader $cookies $cfg.WebUrl) }
        return ($r.Status -eq 200 -and $r.ContentType -like '*json*')
    } catch { return $false }
}

# Opens a separate Edge window (its own profile, apart from your normal Edge), waits for you to log
# in to Procore, then saves that login (encrypted) and closes the window.
function Invoke-EdgeLogin($cfg, [scriptblock]$Pump = $null, [int]$TimeoutSec = 600) {
    $edge = Find-Edge
    $port = [int]$cfg.EdgeDebugPort
    if (-not (Test-Path -LiteralPath $script:EdgeProfile)) { New-Item -ItemType Directory -Path $script:EdgeProfile -Force | Out-Null }
    $edgeArgs = @("--remote-debugging-port=$port", "--user-data-dir=`"$($script:EdgeProfile)`"",
              '--no-first-run', '--no-default-browser-check', '--new-window', $cfg.WebUrl)
    Start-Process -FilePath $edge -ArgumentList $edgeArgs | Out-Null

    $ws = $null
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    while ((Get-Date) -lt $deadline) {
        for ($i = 0; $i -lt 20; $i++) { if ($Pump) { & $Pump }; Start-Sleep -Milliseconds 150 }
        if (-not $ws) { $ws = Get-EdgeWsUrl $port; if (-not $ws) { continue } }
        try {
            $cookies = @((Invoke-EdgeCommand $ws 'Storage.getCookies').cookies)
        } catch {
            if (-not (Get-EdgeWsUrl $port)) { throw 'The Edge window was closed before you finished logging in.' }
            continue
        }
        # Keep only Procore's cookies (those sent to the Procore website or its login page).
        $hosts = @(([uri]$cfg.WebUrl).Host, ([uri]$cfg.LoginUrl).Host)
        $procore = @($cookies | Where-Object {
            $d = ([string]$_.domain).TrimStart('.')
            @($hosts | Where-Object { $_ -eq $d -or $_.EndsWith('.' + $d) }).Count -gt 0
        })
        if ($procore.Count -and (Test-CookieLogin $cfg $procore)) {
            Save-SecretFile $script:CookiePath @{ saved = (Get-Date).ToString('o'); cookies = $procore }
            try { [void](Invoke-EdgeCommand $ws 'Browser.close') } catch { }
            Write-Log 'Logged in to Procore with Edge.'
            return $true
        }
    }
    throw 'Timed out waiting for you to log in to Procore in the Edge window.'
}

function Get-SavedCookies {
    $s = Read-SecretFile $script:CookiePath
    if ($s) { return @($s.cookies) }
    return $null
}

# ---------------------------------------------------------------- reading data

# A "session" is how this run talks to Procore: Kind = 'api' or 'edge'.
function Open-ProcoreSession($cfg) {
    $mode = [string]$cfg.Mode
    if ($mode -ne 'edge' -and (Test-ApiConfigured $cfg) -and (Get-SavedToken)) {
        $s = [pscustomobject]@{ Kind = 'api'; Cfg = $cfg; Cookies = $null }
        try {
            [void](Invoke-ProcoreGet $s '/rest/v1.0/companies')
            return $s
        } catch {
            $status = Get-ErrorStatus $_
            if ($mode -eq 'api' -or ($status -ne 401 -and $status -ne 403)) { throw }
            Write-Log ("Procore refused the API app ({0}). Trying the Edge login instead. To use the API, a company admin may need to install the app." -f (Get-ErrorText $_)) 'WARN'
        }
    } elseif ($mode -eq 'api') {
        throw (New-ProcoreError 'Not logged in. Open Procore Tracker Settings and click "Log in (official API)".' 401)
    }
    $cookies = Get-SavedCookies
    if (-not $cookies) {
        throw (New-ProcoreError 'Not logged in. Open Procore Tracker Settings and click a Log in button.' 401)
    }
    $s = [pscustomobject]@{ Kind = 'edge'; Cfg = $cfg; Cookies = $cookies }
    [void](Invoke-ProcoreGet $s '/rest/v1.0/me')
    return $s
}

function Invoke-ProcoreGet($Session, [string]$Path, [hashtable]$Query = $null, $CompanyId = $null) {
    $cfg = $Session.Cfg
    $qs = ConvertTo-QueryString $Query
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        $headers = @{}
        if ($CompanyId) { $headers['Procore-Company-Id'] = [string]$CompanyId }
        if ($Session.Kind -eq 'api') {
            $base = $cfg.ApiUrl
            $headers['Authorization'] = 'Bearer ' + (Get-AccessToken $cfg -ForceRefresh:($attempt -gt 1))
        } else {
            $base = $cfg.WebUrl
            $headers['Cookie'] = Get-CookieHeader $Session.Cookies $cfg.WebUrl
        }
        $url = $base + $Path
        if ($qs) { $url += '?' + $qs }
        $r = Invoke-Http -Url $url -Headers $headers -NoRedirect:($Session.Kind -eq 'edge')

        if ($r.Status -eq 429 -and $attempt -lt 3) {
            $wait = 30; try { $wait = [int]$r.RetryAfter } catch { }
            Start-Sleep -Seconds ([Math]::Min([Math]::Max($wait, 5), 120))
            continue
        }
        if ($r.Status -eq 401 -and $Session.Kind -eq 'api' -and $attempt -eq 1) { continue }
        if ($Session.Kind -eq 'edge' -and ($r.Status -eq 401 -or ($r.Status -ge 300 -and $r.Status -lt 400))) {
            throw (New-ProcoreError 'Your Edge login to Procore has expired. Open Procore Tracker Settings and click "Log in with Edge".' 401)
        }
        if ($r.Status -ge 400) {
            throw (New-ProcoreError ("{0} {1}" -f $r.Status, (Get-ErrorMessageFromBody $r.Body)) $r.Status)
        }
        if ($r.ContentType -notlike '*json*') {
            throw (New-ProcoreError 'Procore returned a web page instead of data.' 502)
        }
        return ($r.Body | ConvertFrom-Json)
    }
}

# Follows Procore's page/per_page paging and returns every item.
function Get-ProcoreAll($Session, [string]$Path, [hashtable]$Query = @{}, $CompanyId = $null) {
    $all = New-Object System.Collections.ArrayList
    $page = 1
    while ($true) {
        $q = @{}
        foreach ($k in $Query.Keys) { $q[$k] = $Query[$k] }
        $q['page'] = $page
        $q['per_page'] = 100
        $batch = Invoke-ProcoreGet $Session $Path $q $CompanyId
        if ($batch -and -not ($batch -is [array]) -and $batch.PSObject.Properties['data']) { $batch = $batch.data }
        $items = @($batch | Where-Object { $null -ne $_ })
        foreach ($i in $items) { [void]$all.Add($i) }
        if ($items.Count -lt 100) { break }
        $page++
    }
    return ,$all
}
