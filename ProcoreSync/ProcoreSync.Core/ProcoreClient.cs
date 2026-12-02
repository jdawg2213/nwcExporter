using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace ProcoreSync;

public sealed record Company(long Id, string Name);
public sealed record Project(long Id, string Name, string? ProjectNumber);

public sealed class RemoteFolder
{
    public long Id { get; init; }
    public string Name { get; init; } = "";
    public bool HasChildren { get; init; } = true;
    public List<RemoteFolder> Folders { get; init; } = new();
    public List<RemoteFile> Files { get; init; } = new();
}

public sealed class RemoteFile
{
    public long Id { get; init; }
    public string Name { get; init; } = "";
    public long VersionId { get; init; }
    public string? DownloadUrl { get; init; }
    public long? Size { get; init; }
    public DateTime? ModifiedUtc { get; init; }
}

public sealed class ProcoreApiException : Exception
{
    public HttpStatusCode? Status { get; }
    public ProcoreApiException(string message, HttpStatusCode? status = null) : base(message) => Status = status;
}

/// <summary>
/// The parts of the Procore REST API that sync needs: companies, projects, the Documents
/// tool's folders/files, and file downloads. Handles token refresh, 429 rate limits
/// (Retry-After) and transient server errors.
/// </summary>
public sealed class ProcoreClient
{
    readonly HttpClient _http;      // must be created with AllowAutoRedirect = false
    readonly TokenStore _tokens;
    readonly string _apiBase;
    readonly Func<TimeSpan, CancellationToken, Task> _delay;
    const int MaxAttempts = 6;

    public ProcoreClient(HttpClient http, TokenStore tokens, string apiBase,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _http = http;
        _tokens = tokens;
        _apiBase = apiBase.TrimEnd('/');
        _delay = delay ?? Task.Delay;
    }

    /// <summary>HttpClient set up the way ProcoreClient needs it.</summary>
    public static HttpClient CreateHttpClient(HttpMessageHandler? inner = null)
    {
        var handler = inner ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = TimeSpan.FromSeconds(30),
        };
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromHours(2) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("ProcoreSync/1.0");
        return http;
    }

    // ---------- API calls ----------

    public async Task<string> GetMeAsync(CancellationToken ct = default)
    {
        using var doc = await GetJsonAsync("/rest/v1.0/me", null, ct);
        var r = doc.RootElement;
        return Str(r, "login") ?? Str(r, "name") ?? Str(r, "email_address") ?? "Procore user";
    }

    public async Task<List<Company>> GetCompaniesAsync(CancellationToken ct = default)
    {
        var list = new List<Company>();
        await foreach (var e in GetPagedAsync("/rest/v1.0/companies", null, ct))
            list.Add(new Company(Long(e, "id") ?? 0, Str(e, "name") ?? "(unnamed company)"));
        return list.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public async Task<List<Project>> GetProjectsAsync(long companyId, CancellationToken ct = default)
    {
        var list = new List<Project>();
        await foreach (var e in GetPagedAsync($"/rest/v1.0/projects?company_id={companyId}", companyId, ct))
            list.Add(new Project(Long(e, "id") ?? 0, Str(e, "name") ?? "(unnamed project)", Str(e, "project_number")));
        return list.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Lists one folder (or the project's root when folderId is null): its subfolders and files.</summary>
    public async Task<RemoteFolder> GetFolderAsync(long companyId, long projectId, long? folderId, CancellationToken ct = default)
    {
        var path = folderId is null
            ? $"/rest/v1.0/folders?project_id={projectId}"
            : $"/rest/v1.0/folders/{folderId}?project_id={projectId}";
        using var doc = await GetJsonAsync(path, companyId, ct);
        return ParseFolder(doc.RootElement, folderId ?? 0);
    }

    /// <summary>Downloads a file into <paramref name="destination"/>, following redirects to storage.</summary>
    public async Task DownloadAsync(long companyId, string url, Stream destination, CancellationToken ct = default)
    {
        using var resp = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, Absolute(url)), companyId, ct,
            HttpCompletionOption.ResponseHeadersRead);
        await using var src = await resp.Content.ReadAsStreamAsync(ct);
        await src.CopyToAsync(destination, 1 << 16, ct);
    }

    // ---------- JSON parsing ----------

    internal static RemoteFolder ParseFolder(JsonElement e, long fallbackId)
    {
        var folders = new List<RemoteFolder>();
        var files = new List<RemoteFile>();

        if (e.TryGetProperty("folders", out var fs) && fs.ValueKind == JsonValueKind.Array)
            foreach (var f in fs.EnumerateArray())
            {
                if (Bool(f, "is_deleted") == true || Bool(f, "is_recycle_bin") == true) continue;
                folders.Add(new RemoteFolder
                {
                    Id = Long(f, "id") ?? 0,
                    Name = Str(f, "name") ?? "_",
                    HasChildren = Bool(f, "has_children") ?? true,
                });
            }

        if (e.TryGetProperty("files", out var fl) && fl.ValueKind == JsonValueKind.Array)
            foreach (var f in fl.EnumerateArray())
            {
                if (Bool(f, "is_deleted") == true) continue;
                var file = ParseFile(f);
                if (file != null) files.Add(file);
            }

        return new RemoteFolder
        {
            Id = Long(e, "id") ?? fallbackId,
            Name = Str(e, "name") ?? "",
            Folders = folders,
            Files = files,
        };
    }

    internal static RemoteFile? ParseFile(JsonElement f)
    {
        JsonElement? latest = null;
        if (f.TryGetProperty("file_versions", out var versions) && versions.ValueKind == JsonValueKind.Array)
        {
            long bestNumber = long.MinValue;
            int index = 0;
            foreach (var v in versions.EnumerateArray())
            {
                // Prefer the highest version number; fall back to the last entry.
                var n = Long(v, "number") ?? index;
                if (n >= bestNumber) { bestNumber = n; latest = v; }
                index++;
            }
        }

        string? url = null;
        long? size = Long(f, "size");
        long versionId = 0;
        DateTime? modified = Date(f, "updated_at");

        if (latest is { } lv)
        {
            versionId = Long(lv, "id") ?? 0;
            url = Str(lv, "url");
            size = Long(lv, "size") ?? size;
            modified = Date(lv, "created_at") ?? modified;
            if (lv.TryGetProperty("prostore_file", out var pf) && pf.ValueKind == JsonValueKind.Object)
            {
                url ??= Str(pf, "url");
                size = Long(pf, "filesize") ?? Long(pf, "size") ?? size;
            }
        }
        url ??= Str(f, "url");
        if (url == null) return null;   // nothing we can download

        // No version id: derive a stable one from size + timestamp so changes are still noticed.
        if (versionId == 0)
            versionId = unchecked((modified?.Ticks ?? 0) * 31 + (size ?? 0));

        return new RemoteFile
        {
            Id = Long(f, "id") ?? 0,
            Name = Str(f, "name") ?? "_",
            VersionId = versionId,
            DownloadUrl = url,
            Size = size,
            ModifiedUtc = modified,
        };
    }

    static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    static long? Long(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var p)) return null;
        if (p.ValueKind == JsonValueKind.Number && p.TryGetInt64(out var l)) return l;
        if (p.ValueKind == JsonValueKind.String && long.TryParse(p.GetString(), out l)) return l;
        return null;
    }

    static bool? Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind is JsonValueKind.True or JsonValueKind.False ? p.GetBoolean() : null;

    static DateTime? Date(JsonElement e, string name) =>
        Str(e, name) is { } s && DateTimeOffset.TryParse(s, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var d) ? d.UtcDateTime : null;

    // ---------- HTTP plumbing ----------

    Uri Absolute(string pathOrUrl) =>
        Uri.TryCreate(pathOrUrl, UriKind.Absolute, out var u) && u.Scheme.StartsWith("http") ? u : new Uri(_apiBase + pathOrUrl);

    async Task<JsonDocument> GetJsonAsync(string path, long? companyId, CancellationToken ct)
    {
        using var resp = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, Absolute(path)), companyId, ct);
        await using var s = await resp.Content.ReadAsStreamAsync(ct);
        return await JsonDocument.ParseAsync(s, cancellationToken: ct);
    }

    async IAsyncEnumerable<JsonElement> GetPagedAsync(string path, long? companyId,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        const int perPage = 100;
        var sep = path.Contains('?') ? '&' : '?';
        for (int page = 1; page < 1000; page++)
        {
            using var doc = await GetJsonAsync($"{path}{sep}page={page}&per_page={perPage}", companyId, ct);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) yield break;
            int n = 0;
            foreach (var e in doc.RootElement.EnumerateArray()) { n++; yield return e.Clone(); }
            if (n < perPage) yield break;
        }
    }

    /// <summary>Our token is only sent to Procore hosts, never to the storage service a download redirects to.</summary>
    bool IsProcoreHost(Uri u)
    {
        var api = new Uri(_apiBase);
        return u.Host.Equals(api.Host, StringComparison.OrdinalIgnoreCase)
               || u.Host.EndsWith(".procore.com", StringComparison.OrdinalIgnoreCase)
               || u.Host.Equals("procore.com", StringComparison.OrdinalIgnoreCase);
    }

    async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> make, long? companyId, CancellationToken ct,
        HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead)
    {
        string? rejected = null;
        for (int attempt = 1; ; attempt++)
        {
            HttpResponseMessage resp;
            string? tokenUsed = null;
            try
            {
                var req = make();
                var uri = req.RequestUri!;
                // Follow redirects ourselves so the Authorization header never leaves Procore.
                for (int hop = 0; ; hop++)
                {
                    if (IsProcoreHost(uri))
                    {
                        tokenUsed = await _tokens.GetAccessTokenAsync(ct, forceRefresh: rejected != null, rejectedToken: rejected);
                        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenUsed);
                        if (companyId is { } cid) req.Headers.TryAddWithoutValidation("Procore-Company-Id", cid.ToString());
                    }
                    resp = await _http.SendAsync(req, completion, ct);
                    if ((int)resp.StatusCode is >= 300 and < 400 && resp.Headers.Location is { } loc && hop < 10)
                    {
                        uri = loc.IsAbsoluteUri ? loc : new Uri(uri, loc);
                        resp.Dispose();
                        req.Dispose();
                        req = new HttpRequestMessage(HttpMethod.Get, uri);
                        continue;
                    }
                    req.Dispose();
                    break;
                }
            }
            catch (HttpRequestException) when (attempt < MaxAttempts)
            {
                await _delay(Backoff(attempt), ct);
                continue;
            }

            if (resp.IsSuccessStatusCode) return resp;

            var status = resp.StatusCode;
            if (status == HttpStatusCode.Unauthorized && rejected == null && tokenUsed != null)
            {
                rejected = tokenUsed;   // refresh once, then retry
                resp.Dispose();
                continue;
            }
            rejected = null;

            bool transient = status == HttpStatusCode.TooManyRequests || (int)status >= 500;
            if (transient && attempt < MaxAttempts)
            {
                var wait = RetryAfter(resp) ?? Backoff(attempt);
                resp.Dispose();
                await _delay(wait, ct);
                continue;
            }

            var body = await SafeBody(resp, ct);
            resp.Dispose();
            throw new ProcoreApiException(Describe(status, body), status);
        }
    }

    static TimeSpan Backoff(int attempt) => TimeSpan.FromSeconds(Math.Min(60, Math.Pow(2, attempt)));

    static TimeSpan? RetryAfter(HttpResponseMessage resp)
    {
        if (resp.Headers.RetryAfter?.Delta is { } d) return Clamp(d);
        if (resp.Headers.RetryAfter?.Date is { } date) return Clamp(date - DateTimeOffset.UtcNow);
        // Procore also reports when the rate-limit window resets (Unix seconds).
        if (resp.Headers.TryGetValues("X-Rate-Limit-Reset", out var v) && long.TryParse(v.FirstOrDefault(), out var reset))
            return Clamp(DateTimeOffset.FromUnixTimeSeconds(reset) - DateTimeOffset.UtcNow);
        return null;
        static TimeSpan Clamp(TimeSpan t) => t < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1)
            : t > TimeSpan.FromMinutes(15) ? TimeSpan.FromMinutes(15) : t;
    }

    static async Task<string> SafeBody(HttpResponseMessage r, CancellationToken ct)
    {
        try { var s = await r.Content.ReadAsStringAsync(ct); return s.Length > 300 ? s[..300] + "…" : s; }
        catch { return ""; }
    }

    static string Describe(HttpStatusCode status, string body) => status switch
    {
        HttpStatusCode.Unauthorized => "Procore rejected the sign-in (401). Sign in again.",
        HttpStatusCode.Forbidden => "Procore denied access (403). Check that your Procore user can see this project's Documents and that the app is installed in the company. " + body,
        HttpStatusCode.NotFound => "Not found in Procore (404) – the project or folder may have been deleted or moved. " + body,
        _ => $"Procore returned {(int)status} {status}. {body}",
    };
}
