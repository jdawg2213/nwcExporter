using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IssueBridge.Auth;
using IssueBridge.Core;

namespace IssueBridge.Acc;

/// <summary>Autodesk Construction Cloud Issues API (construction/issues/v1). Needs a signed-in user (3-legged).</summary>
public sealed class AccClient(AccSettings settings, NavisworksSettings nav, HttpClient http)
{
    const string TokenName = "acc";
    const string Scopes = "data:read data:write account:read";
    TokenSet? _token;
    Dictionary<string, (string Name, string Email)>? _users;
    Dictionary<string, string>? _subtypeNames;

    string Api => settings.ApiBaseUrl.TrimEnd('/');
    string TokenUrl => Api + "/authentication/v2/token";

    public static string ProjectId(string id) => id.StartsWith("b.", StringComparison.OrdinalIgnoreCase) ? id[2..] : id;
    string IssuesBase(string projectId) => $"{Api}/construction/issues/v1/projects/{ProjectId(projectId)}";

    // ---------- sign-in ----------

    async Task<string> AccessTokenAsync()
    {
        if (_token is { IsValid: true }) return _token.AccessToken;
        if (string.IsNullOrWhiteSpace(settings.ClientId))
            throw new UserError("Add your Autodesk (APS) app's clientId to issuebridge.json (acc.clientId).");

        var saved = TokenStore.Load(TokenName);
        if (saved is { IsValid: true }) return (_token = saved).AccessToken;
        if (saved is { RefreshToken.Length: > 0 })
        {
            try
            {
                var form = new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token",
                    ["refresh_token"] = saved.RefreshToken,
                    ["scope"] = Scopes,
                };
                if (string.IsNullOrEmpty(settings.ClientSecret)) form["client_id"] = settings.ClientId;
                _token = await OAuth.PostTokenAsync(http, TokenUrl, form, settings.ClientId, settings.ClientSecret);
                TokenStore.Save(TokenName, _token); // Autodesk refresh tokens are single-use
                return _token.AccessToken;
            }
            catch (UserError) { /* fall through to a fresh sign-in */ }
        }
        await SignInAsync();
        return _token!.AccessToken;
    }

    public async Task SignInAsync()
    {
        var (verifier, challenge) = OAuth.NewPkce();
        var state = Convert.ToHexString(RandomNumberGenerator.GetBytes(8));
        var authorize = $"{Api}/authentication/v2/authorize?response_type=code" +
                        $"&client_id={Uri.EscapeDataString(settings.ClientId)}" +
                        $"&redirect_uri={Uri.EscapeDataString(settings.CallbackUrl)}" +
                        $"&scope={Uri.EscapeDataString(Scopes)}&state={state}" +
                        $"&code_challenge={challenge}&code_challenge_method=S256";
        Log.Info("Signing in to Autodesk Construction Cloud…");
        var code = await OAuth.GetCodeInBrowserAsync(authorize, settings.CallbackUrl, state);
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = settings.CallbackUrl,
            ["code_verifier"] = verifier,
        };
        if (string.IsNullOrEmpty(settings.ClientSecret)) form["client_id"] = settings.ClientId;
        _token = await OAuth.PostTokenAsync(http, TokenUrl, form, settings.ClientId, settings.ClientSecret);
        TokenStore.Save(TokenName, _token);
        Log.Info("Signed in to Autodesk Construction Cloud.");
    }

    // ---------- HTTP ----------

    async Task<JsonElement> SendAsync(HttpMethod method, string url, object? body = null)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var req = new HttpRequestMessage(method, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await AccessTokenAsync());
            if (!string.IsNullOrWhiteSpace(settings.Region)) req.Headers.Add("x-ads-region", settings.Region);
            if (body != null)
                req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            HttpResponseMessage res;
            try { res = await http.SendAsync(req); }
            catch (HttpRequestException) when (method == HttpMethod.Get && attempt < 3)
            {
                // Reads are safe to repeat after a dropped connection; writes are not (they could duplicate).
                await Task.Delay(TimeSpan.FromSeconds(attempt + 1));
                continue;
            }
            using var _ = res;
            var text = await res.Content.ReadAsStringAsync();
            if ((int)res.StatusCode == 429 && attempt < 5)
            {
                var wait = res.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(Math.Pow(2, attempt + 1));
                await Task.Delay(wait);
                continue;
            }
            if (!res.IsSuccessStatusCode)
            {
                var hint = (int)res.StatusCode switch
                {
                    401 => " Sign in again with: IssueBridge login acc",
                    403 => " Your Autodesk account needs Issues access on this project, and the APS app must be added in ACC Account Admin → Custom Integrations.",
                    404 => " Check the ACC project ID (from the project's URL, or with the b. prefix removed).",
                    _ => "",
                };
                throw new UserError($"ACC returned {(int)res.StatusCode} for {method} {url}.{hint}\n{OAuth.Trim(text)}");
            }
            return string.IsNullOrWhiteSpace(text) ? default : JsonDocument.Parse(text).RootElement.Clone();
        }
    }

    async Task<List<JsonElement>> GetAllAsync(string url, int limit)
    {
        var all = new List<JsonElement>();
        var sep = url.Contains('?') ? '&' : '?';
        for (var offset = 0; ; offset += limit)
        {
            var root = await SendAsync(HttpMethod.Get, $"{url}{sep}limit={limit}&offset={offset}");
            var results = root.Get("results");
            if (results is not { ValueKind: JsonValueKind.Array } arr) break;
            var count = 0;
            foreach (var r in arr.EnumerateArray()) { all.Add(r); count++; }
            var total = root.Get("pagination") is { } p ? ((JsonElement?)p.Get("totalResults")).Num() : null;
            if (count == 0 || count < limit || (total != null && offset + count >= total)) break;
        }
        return all;
    }

    // ---------- reading ----------

    public Task<List<JsonElement>> GetIssuesRawAsync(string projectId, string? statusFilter = null)
    {
        var url = IssuesBase(projectId) + "/issues";
        if (!string.IsNullOrWhiteSpace(statusFilter)) url += "?filter[status]=" + Uri.EscapeDataString(statusFilter);
        return GetAllAsync(url, 100);
    }

    public async Task<List<IssueRecord>> GetIssuesAsync(string projectId, string? statusFilter = null, bool withComments = true)
    {
        var raw = await GetIssuesRawAsync(projectId, statusFilter);
        await LoadUsersAsync(projectId);
        await LoadSubtypesAsync(projectId);

        var issues = raw.Select(r => Map(r)).ToList();

        // Pushpins: current API returns them from pins:batch-get; older projects still carry linkedDocuments.
        var pins = await GetPinCamerasAsync(projectId, issues.Select(i => i.Id).ToList());
        foreach (var (issue, el) in issues.Zip(raw))
        {
            issue.Camera = pins.GetValueOrDefault(issue.Id) ?? LegacyLinkedDocumentCamera(el);
            if (issue.Camera != null) CameraFinder.Transform(issue.Camera, nav);
        }

        if (withComments)
        {
            foreach (var issue in issues.Where(i => i.Comments.Count == 0))
            {
                try
                {
                    var comments = await GetAllAsync($"{IssuesBase(projectId)}/issues/{issue.Id}/comments", 100);
                    foreach (var c in comments)
                        issue.Comments.Add(new IssueComment
                        {
                            Author = UserName(c.Str("createdBy")),
                            Body = c.Str("body"),
                            CreatedAt = c.Get("createdAt").Date(),
                        });
                }
                catch (UserError ex)
                {
                    Log.Info($"  Couldn't read comments for {issue.DisplayName}: {ex.Message.Split('\n')[0]}");
                }
            }
        }
        return issues;
    }

    IssueRecord Map(JsonElement el)
    {
        var assignedTo = el.Str("assignedTo");
        var assignedType = el.Str("assignedToType");
        return new IssueRecord
        {
            Source = "ACC",
            Id = el.Str("id"),
            Number = el.Str("displayId"),
            Title = el.Str("title"),
            Description = el.Str("description"),
            Status = el.Str("status"),
            Type = _subtypeNames?.GetValueOrDefault(el.Str("issueSubtypeId")) ?? "",
            Assignee = assignedType == "user" || assignedType == "" ? UserName(assignedTo) : $"{assignedTo} ({assignedType})",
            CreatedBy = UserName(el.Str("createdBy")),
            CreatedAt = el.Get("createdAt").Date(),
            DueDate = el.Str("dueDate"),
            Location = el.Str("locationDetails"),
        };
    }

    Camera? LegacyLinkedDocumentCamera(JsonElement issue)
    {
        if (issue.Get("linkedDocuments") is not { ValueKind: JsonValueKind.Array } docs) return null;
        foreach (var d in docs.EnumerateArray())
        {
            if (d.Get("details") is not { } details) continue;
            if (CameraFromPin(details) is { } cam) return cam;
        }
        return null;
    }

    Camera? CameraFromPin(JsonElement pin)
    {
        if (pin.Get("viewerState") is { ValueKind: JsonValueKind.Object } vs &&
            CameraFinder.FromViewerState(vs, nav.AccAddGlobalOffset) is { } cam)
            return cam;
        // 2D pins have no z; only 3D pushpins make sense in Navisworks.
        if (pin.Get("position") is { } pos && pos.Get("z") != null && ((JsonElement?)pos).Vec() is { } p)
            return Camera.LookingAtPoint(p, nav.PushpinViewDistance / Math.Max(nav.Scale, 1e-9));
        return null;
    }

    async Task<Dictionary<string, Camera>> GetPinCamerasAsync(string projectId, List<string> issueIds)
    {
        var result = new Dictionary<string, Camera>();
        foreach (var batch in issueIds.Chunk(200))
        {
            try
            {
                var root = await SendAsync(HttpMethod.Post, IssuesBase(projectId) + "/pins:batch-get",
                    new Dictionary<string, object> { ["issueIds"] = batch });
                if (root.Get("results") is not { ValueKind: JsonValueKind.Array } arr) continue;
                foreach (var pin in arr.EnumerateArray())
                {
                    var id = pin.Str("issueId");
                    if (id.Length > 0 && !result.ContainsKey(id) && CameraFromPin(pin) is { } cam)
                        result[id] = cam;
                }
            }
            catch (UserError ex)
            {
                Log.Info($"  Couldn't read pushpins (falling back to linked documents): {ex.Message.Split('\n')[0]}");
                break;
            }
        }
        return result;
    }

    async Task LoadUsersAsync(string projectId)
    {
        if (_users != null) return;
        _users = new();
        try
        {
            var users = await GetAllAsync($"{Api}/construction/admin/v1/projects/{ProjectId(projectId)}/users", 200);
            foreach (var u in users)
            {
                var name = u.Str("name");
                if (name.Length == 0) name = $"{u.Str("firstName")} {u.Str("lastName")}".Trim();
                var entry = (name, u.Str("email"));
                foreach (var key in new[] { u.Str("autodeskId"), u.Str("id") }.Where(k => k.Length > 0))
                    _users[key] = entry;
            }
        }
        catch (UserError)
        {
            Log.Info("  Couldn't read the ACC project member list, so people show as Autodesk IDs.");
        }
    }

    string UserName(string id) =>
        id.Length > 0 && _users != null && _users.TryGetValue(id, out var u) && u.Name.Length > 0 ? u.Name : id;

    public async Task<string?> FindUserIdByEmailAsync(string projectId, string email)
    {
        await LoadUsersAsync(projectId);
        if (string.IsNullOrWhiteSpace(email) || _users == null) return null;
        // Issues are assigned by Autodesk ID; the member list is keyed by both IDs, so prefer the
        // key that looks like an Autodesk ID (no dashes).
        var matches = _users.Where(kv => string.Equals(kv.Value.Email, email, StringComparison.OrdinalIgnoreCase))
                            .Select(kv => kv.Key).ToList();
        return matches.FirstOrDefault(k => !k.Contains('-')) ?? matches.FirstOrDefault();
    }

    async Task LoadSubtypesAsync(string projectId)
    {
        if (_subtypeNames != null) return;
        _subtypeNames = new();
        try
        {
            foreach (var t in await GetIssueTypesAsync(projectId))
                foreach (var s in t.Subtypes)
                    _subtypeNames[s.Id] = s.Title;
        }
        catch (UserError) { /* type names are only cosmetic here */ }
    }

    public sealed record Subtype(string Id, string Title, bool Active);
    public sealed record IssueType(string Id, string Title, bool Active, List<Subtype> Subtypes);

    public async Task<List<IssueType>> GetIssueTypesAsync(string projectId)
    {
        var raw = await GetAllAsync(IssuesBase(projectId) + "/issue-types?include=subtypes", 200);
        return raw.Select(t => new IssueType(
            t.Str("id"), t.Str("title"), ((JsonElement?)t.Get("isActive")).Bool() ?? true,
            t.Get("subtypes") is { ValueKind: JsonValueKind.Array } subs
                ? subs.EnumerateArray().Select(s => new Subtype(s.Str("id"), s.Str("title"), ((JsonElement?)s.Get("isActive")).Bool() ?? true)).ToList()
                : new List<Subtype>())).ToList();
    }

    // ---------- writing ----------

    public Task<JsonElement> CreateIssueAsync(string projectId, Dictionary<string, object?> body) =>
        SendAsync(HttpMethod.Post, IssuesBase(projectId) + "/issues",
            body.Where(kv => kv.Value != null).ToDictionary(kv => kv.Key, kv => kv.Value));

    // ---------- hubs and projects (Data Management API) ----------

    public sealed record Named(string Id, string Name);

    public bool HasSavedSignIn => TokenStore.Load(TokenName) != null;

    public static void SignOut() => TokenStore.Delete(TokenName);

    /// <summary>ACC/BIM 360 accounts the signed-in user can see.</summary>
    public async Task<List<Named>> GetHubsAsync()
    {
        var hubs = new List<Named>();
        foreach (var h in await GetDataManagementPagesAsync($"{Api}/project/v1/hubs"))
        {
            var type = h.Get("attributes") is { } a ? a.Get("extension") is { } e ? e.Str("type") : "" : "";
            if (type.Length > 0 && !type.Contains("bim360", StringComparison.OrdinalIgnoreCase)) continue; // skip Fusion/A360 hubs
            hubs.Add(new Named(h.Str("id"), h.Get("attributes") is { } at ? at.Str("name") : h.Str("id")));
        }
        return hubs.OrderBy(h => h.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<List<Named>> GetProjectsAsync(string hubId) =>
        (await GetDataManagementPagesAsync($"{Api}/project/v1/hubs/{Uri.EscapeDataString(hubId)}/projects"))
            .Select(p => new Named(p.Str("id"), p.Get("attributes") is { } a ? a.Str("name") : p.Str("id")))
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();

    async Task<List<JsonElement>> GetDataManagementPagesAsync(string url)
    {
        var all = new List<JsonElement>();
        for (var page = 0; page < 200 && !string.IsNullOrEmpty(url); page++)
        {
            var root = await SendAsync(HttpMethod.Get, url);
            if (root.Get("data") is { ValueKind: JsonValueKind.Array } data)
                all.AddRange(data.EnumerateArray());
            url = root.Get("links") is { } links && links.Get("next") is { } next
                ? (next.ValueKind == JsonValueKind.String ? next.GetString() ?? "" : next.Str("href"))
                : "";
        }
        return all;
    }

    public Task UpdateIssueAsync(string projectId, string issueId, Dictionary<string, object?> body) =>
        SendAsync(HttpMethod.Patch, $"{IssuesBase(projectId)}/issues/{issueId}", body);

    public Task AddCommentAsync(string projectId, string issueId, string text) =>
        SendAsync(HttpMethod.Post, $"{IssuesBase(projectId)}/issues/{issueId}/comments",
            new Dictionary<string, object> { ["body"] = text.Length > 10000 ? text[..10000] : text });

    /// <summary>Issues whose title, description or number contains <paramref name="text"/>.</summary>
    public Task<List<JsonElement>> SearchIssuesAsync(string projectId, string text) =>
        GetAllAsync($"{IssuesBase(projectId)}/issues?filter[search]={Uri.EscapeDataString(text)}", 100);
}
