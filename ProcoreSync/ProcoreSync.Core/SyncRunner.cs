namespace ProcoreSync;

/// <summary>
/// Glue used by both the window ("Sync now") and the scheduled task (--sync):
/// builds the API client from saved settings, takes the single-run lock,
/// syncs every enabled folder pair and writes a log file.
/// </summary>
public sealed class SyncRunner
{
    readonly AppPaths _paths;
    readonly ISecretProtector _protector;
    readonly Func<HttpClient> _httpFactory;

    public SyncRunner(AppPaths paths, ISecretProtector protector, Func<HttpClient>? httpFactory = null)
    {
        _paths = paths;
        _protector = protector;
        _httpFactory = httpFactory ?? (() => ProcoreClient.CreateHttpClient());
    }

    public string ManifestPath(SyncPair p) => Path.Combine(_paths.StateDir, p.Id + ".json");

    /// <summary>Builds an API client from the saved sign-in. Token refreshes are saved back to settings.</summary>
    public ProcoreClient CreateClient(AppSettings settings, HttpClient http)
    {
        var tokens = TokenStore.Deserialize(SafeUnprotect(settings.TokensProtected))
                     ?? throw new OAuthException("Not signed in to Procore. Open Procore Sync and click Sign in.");
        var oauth = CreateOAuth(settings, http);
        var store = new TokenStore(oauth, tokens, t =>
        {
            // Reload before saving so we don't overwrite changes made in the window meanwhile.
            lock (_paths)
            {
                var fresh = AppSettings.Load(_paths.SettingsFile);
                fresh.TokensProtected = _protector.Protect(TokenStore.Serialize(t));
                fresh.Save(_paths.SettingsFile);
                settings.TokensProtected = fresh.TokensProtected;
            }
        });
        return new ProcoreClient(http, store, settings.ApiBaseUrl);
    }

    public OAuthClient CreateOAuth(AppSettings settings, HttpClient http) =>
        new(http, settings.LoginBaseUrl, settings.ClientId, SafeUnprotect(settings.ClientSecretProtected), settings.RedirectUri);

    string SafeUnprotect(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        try { return _protector.Unprotect(s); } catch { return ""; }
    }

    /// <summary>Runs every enabled pair (or just <paramref name="onlyPairId"/>). Returns false if anything failed.</summary>
    public async Task<bool> RunAsync(Action<string> log, string? onlyPairId = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(_paths.LogDir);
        var logFile = Path.Combine(_paths.LogDir, $"sync-{DateTime.Now:yyyy-MM-dd}.log");
        void Log(string msg)
        {
            var line = $"{DateTime.Now:HH:mm:ss} {msg}";
            try { lock (_paths) File.AppendAllText(logFile, line + Environment.NewLine); } catch { /* logging must not stop sync */ }
            log(line);
        }

        using var runLock = TryLock();
        if (runLock == null)
        {
            Log("Another sync is already running; skipping this one.");
            return true;
        }

        PruneOldLogs();
        var settings = AppSettings.Load(_paths.SettingsFile);
        var pairs = settings.Pairs.Where(p => p.Enabled && (onlyPairId == null || p.Id == onlyPairId)).ToList();
        if (pairs.Count == 0) { Log("No folders are set up to sync."); return true; }

        using var http = _httpFactory();
        ProcoreClient api;
        try { api = CreateClient(settings, http); }
        catch (Exception ex) { Log("ERROR " + ex.Message); return false; }

        var engine = new SyncEngine(api, new SyncOptions
        {
            DeleteRemoved = settings.DeleteRemoved,
            MaxParallel = Math.Clamp(settings.MaxParallelDownloads, 1, 8),
            DeleteFile = DeleteFile,
        }, Log);

        bool ok = true;
        foreach (var pair in pairs)
        {
            ct.ThrowIfCancellationRequested();
            string outcome;
            try
            {
                var r = await engine.SyncAsync(pair, ManifestPath(pair), ct);
                outcome = r.Errors.Count == 0 ? r.Summary : $"{r.Summary}. First error: {r.Errors[0]}";
                ok &= r.Errors.Count == 0;
            }
            catch (OperationCanceledException) { Log("Cancelled."); throw; }
            catch (OAuthException ex) { Log("ERROR " + ex.Message); outcome = "Failed: " + ex.Message; ok = false; }
            catch (Exception ex) { Log($"ERROR syncing {pair.ProjectName}: {ex.Message}"); outcome = "Failed: " + ex.Message; ok = false; }

            // Save last-sync info onto the freshest copy of the settings.
            lock (_paths)
            {
                var fresh = AppSettings.Load(_paths.SettingsFile);
                var p = fresh.Pairs.FirstOrDefault(x => x.Id == pair.Id);
                if (p != null)
                {
                    p.LastSyncUtc = DateTime.UtcNow;
                    p.LastResult = outcome;
                    fresh.Save(_paths.SettingsFile);
                }
            }
        }
        return ok;
    }

    /// <summary>Set by the Windows app to send deletions to the Recycle Bin.</summary>
    public Action<string> DeleteFile { get; set; } = File.Delete;

    IDisposable? TryLock()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_paths.LockFile)!);
        try { return new FileStream(_paths.LockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { return null; }
    }

    void PruneOldLogs()
    {
        try
        {
            foreach (var f in Directory.GetFiles(_paths.LogDir, "sync-*.log"))
                if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-30)) File.Delete(f);
        }
        catch { /* best effort */ }
    }
}
