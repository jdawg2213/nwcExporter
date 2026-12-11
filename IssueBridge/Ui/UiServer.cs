using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using IssueBridge.Acc;
using IssueBridge.Core;
using IssueBridge.Navisworks;
using IssueBridge.Procore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace IssueBridge.Ui;

/// <summary>
/// The window interface: a page served on 127.0.0.1 and opened as an app window. Every API call
/// must carry a random per-run key, so other web pages and programs can't use it.
/// </summary>
public sealed class UiServer
{
    readonly Settings _settings;
    readonly HttpClient _http;
    readonly string _key = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    readonly ConcurrentDictionary<string, Job> _jobs = new();
    readonly ConcurrentDictionary<string, List<IssueRecord>> _issues = new();
    readonly ConcurrentDictionary<string, (string Path, string Name)> _downloads = new();
    readonly SemaphoreSlim _settingsLock = new(1, 1);
    DateTime _lastPing = DateTime.UtcNow;
    ProcoreClient _procore;
    AccClient _acc;

    UiServer(Settings settings)
    {
        _settings = settings;
        _http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("IssueBridge/1.0");
        (_procore, _acc) = MakeClients();
    }

    (ProcoreClient, AccClient) MakeClients() =>
        (new ProcoreClient(_settings.Procore, _http), new AccClient(_settings.Acc, _settings.Navisworks, _http));

    public static async Task RunAsync(Settings settings, int port, bool openWindow)
    {
        var ui = new UiServer(settings);
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Services.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
            o.SerializerOptions.PropertyNameCaseInsensitive = true;
            o.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
        });
        builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
        var app = builder.Build();
        ui.Map(app);

        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        var url = $"{address}/?key={ui._key}";
        Console.WriteLine($"IssueBridge is running at {url}");
        Console.WriteLine("Close the IssueBridge window to quit.");

        if (openWindow)
        {
            Launcher.OpenAppWindow(url);
            // Quit a while after the window stops checking in (it pings every 15 s; hidden windows
            // can be throttled to once a minute), but never in the middle of a job.
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(10));
                var running = ui._jobs.Values.Any(j => j.State == "running");
                if (!running && DateTime.UtcNow - ui._lastPing > TimeSpan.FromMinutes(3)) break;
            }
            await app.StopAsync();
        }
        else
        {
            await app.WaitForShutdownAsync();
        }
    }

    // ---------------------------------------------------------------- routes

    void Map(WebApplication app)
    {
        app.Use(async (ctx, next) =>
        {
            var path = ctx.Request.Path.Value ?? "";
            if (path.StartsWith("/api/"))
            {
                var key = ctx.Request.Headers["X-IssueBridge-Key"].FirstOrDefault() ?? ctx.Request.Query["key"].FirstOrDefault();
                if (key != _key) { ctx.Response.StatusCode = 403; return; }
                try { await next(); }
                catch (Exception ex) when (ex is UserError or HttpRequestException or TaskCanceledException)
                {
                    ctx.Response.StatusCode = 400;
                    await ctx.Response.WriteAsJsonAsync(new { error = ex.Message });
                }
                return;
            }
            await next();
        });

        app.MapGet("/", () => Asset("index.html"));
        app.MapGet("/{file}", (string file) => Asset(file));

        app.MapPost("/api/ping", () => { _lastPing = DateTime.UtcNow; return Results.Ok(); });

        app.MapGet("/api/status", Status);

        app.MapGet("/api/settings", () => Results.Json(new { settings = _settings, path = _settings.LoadedFrom }, Settings.JsonOptions));
        app.MapPut("/api/settings", async (HttpRequest req) =>
        {
            var incoming = await JsonSerializer.DeserializeAsync<Settings>(req.Body, Settings.JsonOptions)
                           ?? throw new UserError("No settings sent.");
            await _settingsLock.WaitAsync();
            try
            {
                var authChanged = incoming.Procore.ClientId != _settings.Procore.ClientId ||
                                  incoming.Procore.AuthMode != _settings.Procore.AuthMode ||
                                  incoming.Procore.LoginBaseUrl != _settings.Procore.LoginBaseUrl;
                var accChanged = incoming.Acc.ClientId != _settings.Acc.ClientId || incoming.Acc.ApiBaseUrl != _settings.Acc.ApiBaseUrl;
                _settings.Procore = incoming.Procore;
                _settings.Acc = incoming.Acc;
                _settings.Navisworks = incoming.Navisworks;
                _settings.Sync = incoming.Sync;
                _settings.Save();
                if (authChanged) ProcoreClient.SignOut();
                if (accChanged) AccClient.SignOut();
                (_procore, _acc) = MakeClients();
                _issues.Clear(); // cameras depend on the coordinate settings
            }
            finally { _settingsLock.Release(); }
            return Status();
        });

        app.MapPost("/api/login/{service}", (string service) => service switch
        {
            "procore" => StartJob("Sign in to Procore", async _ => { await _procore.SignInAsync(); return null; }),
            "acc" => StartJob("Sign in to ACC", async _ => { await _acc.SignInAsync(); return null; }),
            _ => throw new UserError("Unknown service."),
        });
        app.MapPost("/api/logout/{service}", (string service) =>
        {
            if (service == "procore") ProcoreClient.SignOut(); else AccClient.SignOut();
            (_procore, _acc) = MakeClients();
            return Status();
        });

        app.MapGet("/api/procore/companies", async () => Results.Ok(await _procore.GetCompaniesAsync()));
        app.MapGet("/api/procore/projects", async (long companyId) =>
        {
            var projects = await _procore.GetProjectsAsync(companyId);
            Remember(s => s.Ui.ProcoreCompanyId = companyId.ToString());
            return Results.Ok(projects);
        });
        app.MapGet("/api/acc/hubs", async () => Results.Ok(await _acc.GetHubsAsync()));
        app.MapGet("/api/acc/projects", async (string hubId) =>
        {
            var projects = await _acc.GetProjectsAsync(hubId);
            Remember(s => s.Ui.AccHubId = hubId);
            return Results.Ok(projects);
        });
        app.MapGet("/api/acc/issue-types", async (string projectId) =>
        {
            var types = await _acc.GetIssueTypesAsync(projectId);
            return Results.Ok(types.Where(t => t.Active).SelectMany(t => t.Subtypes.Where(s => s.Active)
                .Select(s => new { id = s.Id, name = $"{t.Title} › {s.Title}", title = s.Title })));
        });

        app.MapPost("/api/issues/load", (LoadRequest r) => StartJob($"Load {r.Source} issues", async log =>
        {
            List<IssueRecord> issues;
            if (r.Source == "procore")
            {
                if (long.TryParse(r.CompanyId, out var companyId)) _settings.Procore.CompanyId = companyId;
                issues = await _procore.GetIssuesAsync(r.ProjectId);
                foreach (var i in issues) if (i.Camera != null) CameraFinder.Transform(i.Camera, _settings.Navisworks);
                Remember(s => { s.Ui.ProcoreProjectId = r.ProjectId; s.Ui.ProcoreCompanyId = r.CompanyId ?? s.Ui.ProcoreCompanyId; });
            }
            else
            {
                issues = await _acc.GetIssuesAsync(r.ProjectId);
                Remember(s => s.Ui.AccProjectId = r.ProjectId);
            }
            _issues[CacheKey(r.Source, r.ProjectId)] = issues;
            log($"Loaded {issues.Count} issue(s).");
            return issues.Select(IssueRow.From).ToList();
        }));

        app.MapPost("/api/export", (ExportRequest r) =>
        {
            var issues = Selected(r.Source, r.ProjectId, r.Ids);
            var label = r.Source == "procore" ? "Procore Issues" : "ACC Issues";
            var date = DateTime.Now.ToString("yyyy-MM-dd");
            var name = SafeFileName($"{label} - {r.ProjectName} - {date}.xml");
            var path = Path.Combine(Path.GetTempPath(), $"issuebridge-{Guid.NewGuid():N}.xml");
            var result = new ViewpointXmlWriter(_settings.Navisworks).Write(path, $"{label} {date}", issues);
            var id = Guid.NewGuid().ToString("N");
            _downloads[id] = (path, name);
            return Results.Ok(new
            {
                url = $"/api/download/{id}?key={_key}",
                fileName = name,
                written = result.Written,
                approximate = result.Approximate,
                skipped = result.SkippedNoCamera.Select(i => i.DisplayName).ToList(),
            });
        });
        app.MapGet("/api/download/{id}", (string id) =>
            _downloads.TryGetValue(id, out var d) && File.Exists(d.Path)
                ? Results.File(d.Path, "application/xml", d.Name)
                : Results.NotFound());

        app.MapPost("/api/copy-to-acc", (CopyRequest r) => StartJob(r.DryRun ? "Preview copy to ACC" : "Copy to ACC", async log =>
        {
            var issues = Selected("procore", r.ProcoreProjectId, r.Ids);
            var sync = new ProcoreToAccSync(_acc, _settings.Sync);
            var outcome = await sync.RunAsync(r.ProcoreProjectId, r.AccProjectId, issues, r.DryRun, r.IssueTypeId);
            log(r.DryRun
                ? $"Preview: {outcome.Created} to create, {outcome.AlreadyThere} already in ACC, {outcome.Failed} with problems."
                : $"Done: {outcome.Created} created, {outcome.AlreadyThere} already in ACC, {outcome.Failed} failed.");
            if (!string.IsNullOrEmpty(r.IssueTypeId)) Remember(s => s.Sync.AccIssueType = r.IssueTypeId);
            Remember(s => s.Ui.AccProjectId = r.AccProjectId);
            return outcome;
        }));

        app.MapGet("/api/jobs/{id}", (string id) =>
            _jobs.TryGetValue(id, out var job) ? Results.Ok(job.Snapshot()) : Results.NotFound());
    }

    IResult Status() => Results.Ok(new
    {
        settingsPath = _settings.LoadedFrom,
        version = typeof(UiServer).Assembly.GetName().Version?.ToString(3),
        ui = _settings.Ui,
        procore = new
        {
            configured = !string.IsNullOrWhiteSpace(_settings.Procore.ClientId),
            serviceAccount = _settings.Procore.AuthMode.Equals("client_credentials", StringComparison.OrdinalIgnoreCase),
            signedIn = _procore.HasSavedSignIn,
        },
        acc = new
        {
            configured = !string.IsNullOrWhiteSpace(_settings.Acc.ClientId),
            signedIn = _acc.HasSavedSignIn,
        },
    });

    void Remember(Action<Settings> change)
    {
        _settingsLock.Wait();
        try { change(_settings); _settings.Save(); }
        catch (IOException) { /* remembering choices is a convenience */ }
        finally { _settingsLock.Release(); }
    }

    List<IssueRecord> Selected(string source, string projectId, List<string>? ids)
    {
        if (!_issues.TryGetValue(CacheKey(source, projectId), out var all))
            throw new UserError("Load the issues again first.");
        if (ids == null) return all;
        var set = ids.ToHashSet();
        return all.Where(i => set.Contains(i.Id)).ToList();
    }

    static string CacheKey(string source, string projectId) => $"{source}:{projectId}";

    static string SafeFileName(string name) =>
        string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c is ':' or '/' or '\\' ? '_' : c));

    static IResult Asset(string file)
    {
        var stream = typeof(UiServer).Assembly.GetManifestResourceStream("wwwroot/" + file);
        if (stream == null) return Results.NotFound();
        var type = Path.GetExtension(file) switch
        {
            ".html" => "text/html; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".js" => "text/javascript; charset=utf-8",
            ".svg" => "image/svg+xml",
            _ => "application/octet-stream",
        };
        return Results.Stream(stream, type);
    }

    // ---------------------------------------------------------------- jobs

    IResult StartJob(string title, Func<Action<string>, Task<object?>> work)
    {
        var job = new Job(Guid.NewGuid().ToString("N"), title);
        _jobs[job.Id] = job;
        _ = Task.Run(async () =>
        {
            using var _ = Log.To(job.Add);
            try
            {
                job.Result = await work(job.Add);
                job.State = "done";
            }
            catch (Exception ex)
            {
                job.Error = ex is UserError or HttpRequestException or TaskCanceledException ? ex.Message : ex.ToString();
                job.State = "failed";
            }
        });
        return Results.Ok(new { jobId = job.Id });
    }

    sealed class Job(string id, string title)
    {
        readonly List<string> _log = new();
        public string Id { get; } = id;
        public string Title { get; } = title;
        public volatile string State = "running";
        public object? Result;
        public string? Error;

        public void Add(string line) { lock (_log) _log.Add(line.Trim()); }

        public object Snapshot()
        {
            lock (_log)
                return new { id = Id, title = Title, state = State, log = _log.ToList(), result = State == "done" ? Result : null, error = Error };
        }
    }

    // ---------------------------------------------------------------- DTOs

    public sealed record LoadRequest(string Source, string ProjectId, string? CompanyId);
    public sealed record ExportRequest(string Source, string ProjectId, string ProjectName, List<string>? Ids);
    public sealed record CopyRequest(string ProcoreProjectId, string AccProjectId, List<string>? Ids, bool DryRun, string? IssueTypeId);

    public sealed record IssueRow(string Id, string Number, string Title, string Status, string Priority, string Type,
        string Assignee, string DueDate, string Location, string Trade, string Description, int Comments, string View)
    {
        public static IssueRow From(IssueRecord i) => new(i.Id, i.Number, i.Title, i.Status, i.Priority, i.Type,
            i.Assignee, i.DueDate.Length >= 10 ? i.DueDate[..10] : i.DueDate, i.Location, i.Trade,
            i.Description.Length > 400 ? i.Description[..400] + "…" : i.Description, i.Comments.Count,
            i.Camera == null ? "none" : i.Camera.Approximate ? "pushpin" : "camera");
    }
}
