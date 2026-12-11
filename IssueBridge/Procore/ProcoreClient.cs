using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using IssueBridge.Auth;
using IssueBridge.Core;

namespace IssueBridge.Procore;

/// <summary>Reads coordination issues (the BIM / Coordination Issues tool) from Procore's REST API.</summary>
public sealed class ProcoreClient(ProcoreSettings settings, HttpClient http)
{
    const string TokenName = "procore";
    TokenSet? _token;

    async Task<string> AccessTokenAsync()
    {
        if (_token is { IsValid: true }) return _token.AccessToken;
        if (string.IsNullOrWhiteSpace(settings.ClientId))
            throw new UserError("Add your Procore app's clientId to issuebridge.json (procore.clientId).");
        var tokenUrl = settings.LoginBaseUrl.TrimEnd('/') + "/oauth/token";

        if (settings.AuthMode.Equals("client_credentials", StringComparison.OrdinalIgnoreCase))
        {
            _token = await OAuth.PostTokenAsync(http, tokenUrl, new()
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = settings.ClientId,
                ["client_secret"] = settings.ClientSecret,
            });
            return _token.AccessToken;
        }

        var saved = TokenStore.Load(TokenName);
        if (saved is { IsValid: true }) return (_token = saved).AccessToken;
        if (saved is { RefreshToken.Length: > 0 })
        {
            try
            {
                _token = await OAuth.PostTokenAsync(http, tokenUrl, new()
                {
                    ["grant_type"] = "refresh_token",
                    ["refresh_token"] = saved.RefreshToken,
                    ["client_id"] = settings.ClientId,
                    ["client_secret"] = settings.ClientSecret,
                    ["redirect_uri"] = settings.CallbackUrl,
                });
                TokenStore.Save(TokenName, _token);
                return _token.AccessToken;
            }
            catch (UserError) { /* fall through to a fresh sign-in */ }
        }
        await SignInAsync();
        return _token!.AccessToken;
    }

    public async Task SignInAsync()
    {
        var state = Convert.ToHexString(RandomNumberGenerator.GetBytes(8));
        var authorize = settings.LoginBaseUrl.TrimEnd('/') + "/oauth/authorize" +
                        $"?response_type=code&client_id={Uri.EscapeDataString(settings.ClientId)}" +
                        $"&redirect_uri={Uri.EscapeDataString(settings.CallbackUrl)}&state={state}";
        Log.Info("Signing in to Procore…");
        var code = await OAuth.GetCodeInBrowserAsync(authorize, settings.CallbackUrl, state);
        _token = await OAuth.PostTokenAsync(http, settings.LoginBaseUrl.TrimEnd('/') + "/oauth/token", new()
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["client_id"] = settings.ClientId,
            ["client_secret"] = settings.ClientSecret,
            ["redirect_uri"] = settings.CallbackUrl,
        });
        TokenStore.Save(TokenName, _token);
        Log.Info("Signed in to Procore.");
    }

    public bool HasSavedSignIn =>
        settings.AuthMode.Equals("client_credentials", StringComparison.OrdinalIgnoreCase)
            ? !string.IsNullOrWhiteSpace(settings.ClientId) && !string.IsNullOrWhiteSpace(settings.ClientSecret)
            : TokenStore.Load(TokenName) != null;

    public static void SignOut() => TokenStore.Delete(TokenName);

    public sealed record Named(string Id, string Name);

    public async Task<List<Named>> GetCompaniesAsync()
    {
        var list = new List<Named>();
        foreach (var c in await GetPagesAsync("/rest/v1.0/companies"))
            if (((JsonElement?)c.Get("is_active")).Bool() != false)
                list.Add(new Named(c.Str("id"), c.Str("name")));
        return list.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<List<Named>> GetProjectsAsync(long companyId)
    {
        settings.CompanyId = companyId;
        var list = new List<Named>();
        foreach (var p in await GetPagesAsync($"/rest/v1.0/projects?company_id={companyId}"))
        {
            if (((JsonElement?)p.Get("active")).Bool() == false) continue;
            var number = p.Str("project_number");
            var name = p.Str("display_name", "name");
            list.Add(new Named(p.Str("id"), number.Length > 0 && !name.StartsWith(number) ? $"{number} {name}" : name));
        }
        return list.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    async Task<List<JsonElement>> GetPagesAsync(string path)
    {
        const int perPage = 100;
        var sep = path.Contains('?') ? '&' : '?';
        var all = new List<JsonElement>();
        for (var page = 1; page < 1000; page++)
        {
            var root = await GetAsync($"{path}{sep}page={page}&per_page={perPage}");
            if (root.ValueKind != JsonValueKind.Array) break;
            var count = 0;
            foreach (var item in root.EnumerateArray()) { all.Add(item); count++; }
            if (count < perPage) break;
        }
        return all;
    }

    async Task<JsonElement> GetAsync(string pathAndQuery)
    {
        var url = settings.ApiBaseUrl.TrimEnd('/') + pathAndQuery;
        for (var attempt = 0; ; attempt++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await AccessTokenAsync());
            if (settings.CompanyId != 0)
                req.Headers.Add("Procore-Company-Id", settings.CompanyId.ToString());
            HttpResponseMessage res;
            try { res = await http.SendAsync(req); }
            catch (HttpRequestException) when (attempt < 3)
            {
                await Task.Delay(TimeSpan.FromSeconds(attempt + 1));
                continue;
            }
            using var _ = res;
            var body = await res.Content.ReadAsStringAsync();
            if ((int)res.StatusCode == 429 && attempt < 5)
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt + 1)));
                continue;
            }
            if (!res.IsSuccessStatusCode)
            {
                var hint = (int)res.StatusCode switch
                {
                    401 => " Check procore.clientId/clientSecret, or sign in again with: IssueBridge login procore",
                    403 => " Your Procore user or service account needs access to the Coordination Issues tool on this project.",
                    404 => " Check the project ID and procore.issuesPath in issuebridge.json.",
                    _ => "",
                };
                throw new UserError($"Procore returned {(int)res.StatusCode} for {url}.{hint}\n{OAuth.Trim(body)}");
            }
            return JsonDocument.Parse(body).RootElement.Clone();
        }
    }

    /// <summary>Raw issue JSON, every page.</summary>
    public async Task<List<JsonElement>> GetIssuesRawAsync(string projectId)
    {
        var path = settings.IssuesPath.Replace("{projectId}", Uri.EscapeDataString(projectId));
        var sep = path.Contains('?') ? '&' : '?';
        if (!settings.IssuesPath.Contains("{projectId}"))
            path += $"{sep}project_id={Uri.EscapeDataString(projectId)}";
        sep = path.Contains('?') ? '&' : '?';

        const int perPage = 100;
        var all = new List<JsonElement>();
        for (var page = 1; page < 1000; page++)
        {
            var root = await GetAsync($"{path}{sep}page={page}&per_page={perPage}");
            var items = root.ValueKind == JsonValueKind.Array
                ? root
                : root.Get("data", "coordination_issues", "issues", "results") ?? default;
            if (items.ValueKind != JsonValueKind.Array) break;
            var count = 0;
            foreach (var item in items.EnumerateArray()) { all.Add(item); count++; }
            if (count < perPage) break;
        }
        return all;
    }

    public async Task<List<IssueRecord>> GetIssuesAsync(string projectId)
    {
        var raw = await GetIssuesRawAsync(projectId);
        var list = new List<IssueRecord>();
        foreach (var el in raw)
        {
            var issue = Map(el, projectId);
            if (!string.IsNullOrWhiteSpace(settings.CommentsPath))
                await AddCommentsAsync(issue, projectId);
            list.Add(issue);
        }
        return list;
    }

    async Task AddCommentsAsync(IssueRecord issue, string projectId)
    {
        var path = settings.CommentsPath
            .Replace("{projectId}", Uri.EscapeDataString(projectId))
            .Replace("{issueId}", Uri.EscapeDataString(issue.Id));
        try
        {
            var root = await GetAsync(path);
            var items = root.ValueKind == JsonValueKind.Array ? root : root.Get("data", "comments", "results") ?? default;
            if (items.ValueKind == JsonValueKind.Array)
                issue.Comments.AddRange(ReadComments(items));
        }
        catch (UserError ex)
        {
            Log.Info($"  Couldn't read comments for issue {issue.DisplayName}: {ex.Message.Split('\n')[0]}");
        }
    }

    internal IssueRecord Map(JsonElement el, string projectId)
    {
        var assignee = el.Get("assignee", "assigned_to", "assignees");
        if (assignee is { ValueKind: JsonValueKind.Array } arr)
            assignee = arr.EnumerateArray().Select(x => (JsonElement?)x).FirstOrDefault();

        var issue = new IssueRecord
        {
            Source = "Procore",
            Id = el.Str("id"),
            Number = el.Str("number", "issue_number", "position", "display_id"),
            Title = el.Str("title", "name", "subject"),
            Description = el.Str("description", "details", "rich_text_description"),
            Status = el.Str("status", "state"),
            Priority = el.Str("priority"),
            Type = el.Str("issue_type", "type", "category"),
            Assignee = assignee.Text(),
            AssigneeEmail = assignee is { ValueKind: JsonValueKind.Object } a ? a.Str("email_address", "email", "login") : "",
            CreatedBy = el.Str("created_by", "creator", "author"),
            CreatedAt = el.Get("created_at").Date(),
            DueDate = el.Str("due_date", "due_at"),
            Location = el.Str("location", "location_name"),
            Trade = el.Str("trade", "trade_name"),
        };
        issue.Description = StripHtml(issue.Description);
        if (!string.IsNullOrWhiteSpace(settings.IssueWebUrl))
            issue.Url = settings.IssueWebUrl.Replace("{projectId}", projectId).Replace("{issueId}", issue.Id);

        var comments = el.Get("comments", "activities", "responses");
        if (comments is { ValueKind: JsonValueKind.Array } c)
            issue.Comments.AddRange(ReadComments(c));

        issue.Camera = CameraFinder.Search(el);
        return issue;
    }

    static IEnumerable<IssueComment> ReadComments(JsonElement array)
    {
        foreach (var c in array.EnumerateArray())
        {
            if (c.ValueKind != JsonValueKind.Object) continue;
            var body = StripHtml(c.Str("body", "comment", "text", "message", "description"));
            if (body.Length == 0) continue;
            yield return new IssueComment
            {
                Author = c.Str("created_by", "author", "user", "creator"),
                Body = body,
                CreatedAt = c.Get("created_at", "createdAt").Date(),
            };
        }
    }

    internal static string StripHtml(string s)
    {
        if (!s.Contains('<')) return s;
        s = System.Text.RegularExpressions.Regex.Replace(s, @"<\s*(br|/p|/div|/li)\s*/?>", "\n", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        s = System.Text.RegularExpressions.Regex.Replace(s, "<[^>]+>", "");
        return System.Net.WebUtility.HtmlDecode(s).Trim();
    }
}
