using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IssueBridge.Core;

namespace IssueBridge.Auth;

public sealed class TokenSet
{
    public string AccessToken { get; set; } = "";
    public string RefreshToken { get; set; } = "";
    public DateTimeOffset ExpiresAt { get; set; }
    public bool IsValid => !string.IsNullOrEmpty(AccessToken) && ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(2);
}

/// <summary>Saves refresh tokens under %APPDATA%\IssueBridge, encrypted to the Windows user.</summary>
public static class TokenStore
{
    static string FilePath(string name) => Path.Combine(Paths.AppDataFolder, $"{name}.token");

    public static TokenSet? Load(string name)
    {
        var path = FilePath(name);
        if (!File.Exists(path)) return null;
        try
        {
            var bytes = File.ReadAllBytes(path);
            if (OperatingSystem.IsWindows())
                bytes = ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<TokenSet>(bytes, Settings.JsonOptions);
        }
        catch { return null; }
    }

    public static void Save(string name, TokenSet tokens)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(tokens, Settings.JsonOptions);
        if (OperatingSystem.IsWindows())
            bytes = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(FilePath(name), bytes);
    }

    public static void Delete(string name)
    {
        if (File.Exists(FilePath(name))) File.Delete(FilePath(name));
    }
}

public static class OAuth
{
    public static TokenSet ParseTokenResponse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        var expiresIn = ((JsonElement?)r.Get("expires_in")).Num() ?? 3600;
        return new TokenSet
        {
            AccessToken = r.Str("access_token"),
            RefreshToken = r.Str("refresh_token"),
            ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(expiresIn),
        };
    }

    public static async Task<TokenSet> PostTokenAsync(HttpClient http, string url, Dictionary<string, string> form,
        string? basicId = null, string? basicSecret = null)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(form) };
        if (basicId != null && !string.IsNullOrEmpty(basicSecret))
            req.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes($"{basicId}:{basicSecret}")));
        using var res = await http.SendAsync(req);
        var body = await res.Content.ReadAsStringAsync();
        if (!res.IsSuccessStatusCode)
            throw new UserError($"Sign-in failed ({(int)res.StatusCode}) at {url}: {Trim(body)}");
        return ParseTokenResponse(body);
    }

    public static (string verifier, string challenge) NewPkce()
    {
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        return (verifier, challenge);
    }

    /// <summary>
    /// Opens the sign-in page in the default browser and waits for the redirect to the local
    /// callback URL. Returns the authorization code.
    /// </summary>
    public static async Task<string> GetCodeInBrowserAsync(string authorizeUrl, string callbackUrl, string expectedState)
    {
        // Listen on the whole host:port so the redirect matches with or without a trailing slash.
        var uri = new Uri(callbackUrl);
        var prefix = $"{uri.Scheme}://{uri.Authority}/";
        using var listener = new HttpListener();
        listener.Prefixes.Add(prefix);
        try { listener.Start(); }
        catch (Exception ex)
        {
            throw new UserError($"Couldn't listen on {prefix} for the sign-in redirect: {ex.Message}");
        }

        Console.WriteLine("Opening your browser to sign in. If it doesn't open, paste this address into it:");
        Console.WriteLine(authorizeUrl);
        try { Process.Start(new ProcessStartInfo(authorizeUrl) { UseShellExecute = true }); } catch { /* user can paste it */ }

        var getContext = listener.GetContextAsync();
        if (await Task.WhenAny(getContext, Task.Delay(TimeSpan.FromMinutes(5))) != getContext)
            throw new UserError("Timed out waiting for the browser sign-in.");
        var ctx = await getContext;

        var query = System.Web.HttpUtility.ParseQueryString(ctx.Request.Url?.Query ?? "");
        var code = query["code"];
        var state = query["state"];
        var error = query["error_description"] ?? query["error"];

        var ok = code != null && state == expectedState;
        var html = ok
            ? "<html><body style='font-family:sans-serif'><h2>Signed in.</h2>You can close this tab and go back to IssueBridge.</body></html>"
            : $"<html><body style='font-family:sans-serif'><h2>Sign-in failed</h2>{WebUtility.HtmlEncode(error ?? "Unexpected response")}</body></html>";
        var bytes = Encoding.UTF8.GetBytes(html);
        ctx.Response.ContentType = "text/html; charset=utf-8";
        ctx.Response.ContentLength64 = bytes.Length;
        await ctx.Response.OutputStream.WriteAsync(bytes);
        ctx.Response.Close();
        listener.Stop();

        if (!ok) throw new UserError($"Sign-in failed: {error ?? "the redirect didn't include a valid code"}");
        return code!;
    }

    static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string Trim(string s) => s.Length > 600 ? s[..600] + "…" : s;
}
