using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ProcoreSync;

public sealed class TokenSet
{
    [JsonPropertyName("access_token")] public string AccessToken { get; set; } = "";
    [JsonPropertyName("refresh_token")] public string RefreshToken { get; set; } = "";
    [JsonPropertyName("expires_in")] public long ExpiresIn { get; set; }
    [JsonPropertyName("created_at")] public long CreatedAt { get; set; }
    /// <summary>Set by us when the token is received.</summary>
    public DateTime ExpiresAtUtc { get; set; }

    public bool IsExpiringSoon(DateTime nowUtc) => nowUtc >= ExpiresAtUtc - TimeSpan.FromMinutes(5);
}

public sealed class OAuthException : Exception
{
    public OAuthException(string message) : base(message) { }
}

/// <summary>Procore OAuth 2.0 authorization-code flow.</summary>
public sealed class OAuthClient
{
    readonly HttpClient _http;
    readonly string _loginBase;
    readonly string _clientId;
    readonly string _clientSecret;
    readonly string _redirectUri;

    public OAuthClient(HttpClient http, string loginBase, string clientId, string clientSecret, string redirectUri)
    {
        _http = http;
        _loginBase = loginBase.TrimEnd('/');
        _clientId = clientId;
        _clientSecret = clientSecret;
        _redirectUri = redirectUri;
    }

    public string AuthorizeUrl(string state) =>
        $"{_loginBase}/oauth/authorize?response_type=code" +
        $"&client_id={Uri.EscapeDataString(_clientId)}" +
        $"&redirect_uri={Uri.EscapeDataString(_redirectUri)}" +
        $"&state={Uri.EscapeDataString(state)}";

    public Task<TokenSet> ExchangeCodeAsync(string code, CancellationToken ct = default) =>
        PostTokenAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code.Trim(),
            ["client_id"] = _clientId,
            ["client_secret"] = _clientSecret,
            ["redirect_uri"] = _redirectUri,
        }, ct);

    public Task<TokenSet> RefreshAsync(string refreshToken, CancellationToken ct = default) =>
        PostTokenAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
            ["client_id"] = _clientId,
            ["client_secret"] = _clientSecret,
            ["redirect_uri"] = _redirectUri,
        }, ct);

    async Task<TokenSet> PostTokenAsync(Dictionary<string, string> form, CancellationToken ct)
    {
        using var resp = await _http.PostAsync($"{_loginBase}/oauth/token", new FormUrlEncodedContent(form), ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new OAuthException($"Procore sign-in failed ({(int)resp.StatusCode}): {Trim(body)}");
        var tokens = JsonSerializer.Deserialize<TokenSet>(body)
                     ?? throw new OAuthException("Procore returned an empty token response.");
        if (string.IsNullOrEmpty(tokens.AccessToken))
            throw new OAuthException("Procore's token response had no access_token.");
        tokens.ExpiresAtUtc = DateTime.UtcNow.AddSeconds(tokens.ExpiresIn > 0 ? tokens.ExpiresIn : 5400);
        // Procore may rotate refresh tokens; if none came back, keep using the old one.
        if (string.IsNullOrEmpty(tokens.RefreshToken) && form.TryGetValue("refresh_token", out var old))
            tokens.RefreshToken = old;
        return tokens;
    }

    static string Trim(string s) => s.Length > 500 ? s[..500] + "…" : s;
}

/// <summary>Holds the current tokens, refreshes them when needed and persists every change.</summary>
public sealed class TokenStore
{
    readonly OAuthClient _oauth;
    readonly Action<TokenSet> _persist;
    readonly SemaphoreSlim _gate = new(1, 1);
    TokenSet _tokens;

    public TokenStore(OAuthClient oauth, TokenSet tokens, Action<TokenSet> persist)
    {
        _oauth = oauth;
        _tokens = tokens;
        _persist = persist;
    }

    public async Task<string> GetAccessTokenAsync(CancellationToken ct, bool forceRefresh = false, string? rejectedToken = null)
    {
        await _gate.WaitAsync(ct);
        try
        {
            // Another request may already have refreshed after the same 401.
            bool alreadyRefreshed = rejectedToken != null && rejectedToken != _tokens.AccessToken;
            if (!alreadyRefreshed && (forceRefresh || _tokens.IsExpiringSoon(DateTime.UtcNow)))
            {
                if (string.IsNullOrEmpty(_tokens.RefreshToken))
                    throw new OAuthException("The Procore sign-in has expired. Open Procore Sync and click Sign in.");
                try { _tokens = await _oauth.RefreshAsync(_tokens.RefreshToken, ct); }
                catch (OAuthException ex)
                {
                    throw new OAuthException("Couldn't renew the Procore sign-in. Open Procore Sync and click Sign in again. " + ex.Message);
                }
                _persist(_tokens);
            }
            return _tokens.AccessToken;
        }
        finally { _gate.Release(); }
    }

    public static TokenSet? Deserialize(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<TokenSet>(json); } catch (JsonException) { return null; }
    }

    public static string Serialize(TokenSet t) => JsonSerializer.Serialize(t);
}
