using System.Net;
using System.Text;
using System.Text.Json;
using Xunit;

namespace ProcoreSync.Tests;

/// <summary>A small in-memory stand-in for Procore's API, OAuth and file storage.</summary>
sealed class FakeProcore : HttpMessageHandler
{
    public sealed class F { public long Id; public string Name = ""; public long Folder; public int Version = 1; public string Content = ""; }
    public sealed class D { public long Id; public string Name = ""; public long Parent; }

    public List<D> Folders = new();
    public List<F> Files = new();
    public HashSet<long> FailingFolders = new();
    public int RateLimitNext;
    public string ValidToken = "tok1";
    public int Refreshes;
    public List<string> Log = new();
    public List<(string Host, bool HadAuth)> Downloads = new();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        var u = req.RequestUri!;
        Log.Add($"{req.Method} {u.Host}{u.PathAndQuery}");

        if (u.Host == "login.test" && u.AbsolutePath == "/oauth/token")
        {
            var form = await req.Content!.ReadAsStringAsync(ct);
            Refreshes++;
            ValidToken = "tok" + (Refreshes + 1);
            return Json(new { access_token = ValidToken, refresh_token = "r" + Refreshes, expires_in = 5400 });
        }

        if (u.Host == "storage.test")
        {
            Downloads.Add((u.Host, req.Headers.Authorization != null));
            var id = long.Parse(u.AbsolutePath.Trim('/').Split('-')[0]);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Files.Single(f => f.Id == id).Content) };
        }

        if (RateLimitNext > 0)
        {
            RateLimitNext--;
            var r = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(1));
            return r;
        }

        if (req.Headers.Authorization?.Parameter != ValidToken)
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);

        if (u.AbsolutePath.StartsWith("/download/"))
        {
            // Procore download link redirects to storage
            var id = u.AbsolutePath.Split('/')[2];
            var r = new HttpResponseMessage(HttpStatusCode.Found);
            r.Headers.Location = new Uri($"https://storage.test/{id}-signed");
            return r;
        }

        if (u.AbsolutePath == "/rest/v1.0/folders") return Json(FolderJson(0));
        if (u.AbsolutePath.StartsWith("/rest/v1.0/folders/"))
        {
            var id = long.Parse(u.AbsolutePath.Split('/').Last());
            if (FailingFolders.Contains(id)) return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            return Json(FolderJson(id));
        }
        if (u.AbsolutePath == "/rest/v1.0/companies") return Json(new[] { new { id = 1, name = "Acme" } });
        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    object FolderJson(long id) => new
    {
        id = id == 0 ? 999 : id,
        name = id == 0 ? "" : Folders.Single(d => d.Id == id).Name,
        folders = Folders.Where(d => d.Parent == id).Select(d => new { id = d.Id, name = d.Name, has_children = true, is_recycle_bin = false }).ToList(),
        files = Files.Where(f => f.Folder == id).Select(f => new
        {
            id = f.Id,
            name = f.Name,
            is_deleted = false,
            file_versions = Enumerable.Range(1, f.Version).Select(v => new
            {
                id = f.Id * 100 + v,
                number = v,
                url = $"https://api.test/download/{f.Id}",
                created_at = new DateTime(2026, 1, v, 0, 0, 0, DateTimeKind.Utc).ToString("o"),
                prostore_file = new { filesize = Encoding.UTF8.GetByteCount(f.Content) },
            }).ToList(),
        }).ToList(),
    };

    static HttpResponseMessage Json(object o) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(o), Encoding.UTF8, "application/json") };
}

public class SyncTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "pstest-" + Guid.NewGuid().ToString("N"));
    readonly FakeProcore _fake = new();
    readonly string _local;
    readonly string _manifest;
    readonly SyncPair _pair;
    readonly List<string> _log = new();
    readonly SyncOptions _opt;

    public SyncTests()
    {
        _local = Path.Combine(_dir, "local");
        _manifest = Path.Combine(_dir, "manifest.json");
        _pair = new SyncPair { CompanyId = 1, ProjectId = 7, ProjectName = "Tower", LocalPath = _local };
        _opt = new SyncOptions { Now = () => new DateTime(2026, 12, 2, 14, 30, 0) };

        _fake.Folders.Add(new() { Id = 10, Name = "Drawings", Parent = 0 });
        _fake.Folders.Add(new() { Id = 11, Name = "Arch: Level 1", Parent = 10 });
        _fake.Files.Add(new() { Id = 1, Name = "Readme.txt", Folder = 0, Content = "hello" });
        _fake.Files.Add(new() { Id = 2, Name = "A101.pdf", Folder = 11, Content = "plan v1" });
        _fake.Files.Add(new() { Id = 3, Name = "a101.pdf", Folder = 11, Content = "dup" });
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    ProcoreClient Client(TokenSet? tokens = null)
    {
        var http = ProcoreClient.CreateHttpClient(_fake);
        var oauth = new OAuthClient(http, "https://login.test", "cid", "secret", "http://localhost/cb");
        var store = new TokenStore(oauth, tokens ?? new TokenSet { AccessToken = "tok1", RefreshToken = "r0", ExpiresAtUtc = DateTime.UtcNow.AddHours(1) }, _ => { });
        return new ProcoreClient(http, store, "https://api.test", (_, _) => Task.CompletedTask);
    }

    Task<SyncResult> Sync(SyncOptions? opt = null) =>
        new SyncEngine(Client(), opt ?? _opt, _log.Add).SyncAsync(_pair, _manifest);

    string P(params string[] parts) => Path.Combine(new[] { _local }.Concat(parts).ToArray());

    [Fact]
    public async Task FirstSyncDownloadsTreeAndSecondDoesNothing()
    {
        var r = await Sync();
        Assert.Empty(r.Errors);
        Assert.Equal(3, r.Downloaded);
        Assert.Equal("hello", File.ReadAllText(P("Readme.txt")));
        Assert.Equal("plan v1", File.ReadAllText(P("Drawings", "Arch_ Level 1", "A101.pdf")));
        Assert.Equal("dup", File.ReadAllText(P("Drawings", "Arch_ Level 1", "a101 (3).pdf")));
        Assert.Equal(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), File.GetLastWriteTimeUtc(P("Readme.txt")));
        // Storage never sees our Procore token.
        Assert.All(_fake.Downloads, d => Assert.False(d.HadAuth));

        var r2 = await Sync();
        Assert.Equal(0, r2.Downloaded + r2.Updated);
        Assert.Equal(3, r2.Unchanged);
    }

    [Fact]
    public async Task NewVersionIsDownloaded()
    {
        await Sync();
        var f = _fake.Files.Single(x => x.Id == 2);
        f.Version = 2; f.Content = "plan v2";
        var r = await Sync();
        Assert.Equal(1, r.Updated);
        Assert.Equal("plan v2", File.ReadAllText(P("Drawings", "Arch_ Level 1", "A101.pdf")));
    }

    [Fact]
    public async Task LocalEditIsKeptAndConflictCopyMadeWhenProcoreAlsoChanged()
    {
        await Sync();
        var readme = P("Readme.txt");
        File.WriteAllText(readme, "my notes");
        File.SetLastWriteTimeUtc(readme, DateTime.UtcNow);

        var r = await Sync();
        Assert.Equal(1, r.KeptLocalEdits);
        Assert.Equal("my notes", File.ReadAllText(readme));

        var f = _fake.Files.Single(x => x.Id == 1);
        f.Version = 2; f.Content = "hello v2";
        r = await Sync();
        Assert.Equal(1, r.Conflicts);
        Assert.Equal("hello v2", File.ReadAllText(readme));
        Assert.Equal("my notes", File.ReadAllText(P("Readme (local edit 2026-12-02 1430).txt")));
    }

    [Fact]
    public async Task RenameAndMoveInProcoreMovesLocalFile()
    {
        await Sync();
        var f = _fake.Files.Single(x => x.Id == 2);
        f.Name = "A101 - Floor Plan.pdf"; f.Folder = 10;
        var r = await Sync();
        // A101 moved; its old name clash is gone, so "a101 (3).pdf" becomes "a101.pdf".
        Assert.Equal(2, r.Moved);
        Assert.Equal(0, r.Downloaded);
        Assert.Equal("plan v1", File.ReadAllText(P("Drawings", "A101 - Floor Plan.pdf")));
        Assert.Equal("dup", File.ReadAllText(P("Drawings", "Arch_ Level 1", "a101.pdf")));
        Assert.False(File.Exists(P("Drawings", "Arch_ Level 1", "a101 (3).pdf")));
    }

    [Fact]
    public async Task SwappedNamesInProcoreAreSwappedLocally()
    {
        _fake.Files.Add(new() { Id = 4, Name = "B.txt", Folder = 0, Content = "bee" });
        await Sync();
        _fake.Files.Single(x => x.Id == 1).Name = "B.txt";
        _fake.Files.Single(x => x.Id == 4).Name = "Readme.txt";
        var r = await Sync();
        Assert.Equal(2, r.Moved);
        Assert.Equal(0, r.Conflicts + r.Downloaded);
        Assert.Equal("hello", File.ReadAllText(P("B.txt")));
        Assert.Equal("bee", File.ReadAllText(P("Readme.txt")));
    }

    [Fact]
    public async Task DeletedInProcoreIsRemovedOnlyWhenEnabledAndListingComplete()
    {
        await Sync();
        _fake.Files.RemoveAll(x => x.Id == 1);
        _fake.FailingFolders.Add(11);
        var opt = new SyncOptions { DeleteRemoved = true, Now = _opt.Now };

        var r = await Sync(opt);
        Assert.False(r.ListingComplete);
        Assert.True(File.Exists(P("Readme.txt")));   // failed listing: nothing deleted

        _fake.FailingFolders.Clear();
        r = await Sync(opt);
        Assert.Equal(1, r.Removed);
        Assert.False(File.Exists(P("Readme.txt")));
    }

    [Fact]
    public async Task DeletedInProcoreKeepsLocalFileByDefault()
    {
        await Sync();
        _fake.Files.RemoveAll(x => x.Id == 1);
        var r = await Sync();
        Assert.Equal(1, r.Removed);
        Assert.True(File.Exists(P("Readme.txt")));
    }

    [Fact]
    public async Task ExistingIdenticalFileIsAdoptedNotRedownloaded()
    {
        Directory.CreateDirectory(_local);
        File.WriteAllText(P("Readme.txt"), "hello");
        var r = await Sync();
        Assert.Equal(2, r.Downloaded);
        Assert.Equal(1, r.Unchanged);
    }

    [Fact]
    public async Task RetriesRateLimitAndRefreshesExpiredToken()
    {
        _fake.RateLimitNext = 2;
        _fake.ValidToken = "tok-new-only";   // our token is rejected -> refresh
        var api = Client();
        // after refresh the fake issues "tok2" and accepts it
        var companies = await api.GetCompaniesAsync();
        Assert.Single(companies);
        Assert.Equal(1, _fake.Refreshes);
    }

    [Fact]
    public async Task RunnerSyncsSavedPairsAndRecordsResult()
    {
        var paths = new AppPaths(Path.Combine(_dir, "roaming"), Path.Combine(_dir, "localapp"));
        var prot = new PlainProtector();
        var settings = new AppSettings
        {
            ClientId = "cid", ClientSecretProtected = "secret",
            LoginBaseUrl = "https://login.test", ApiBaseUrl = "https://api.test",
            // expired token: the runner must refresh it and save the new one
            TokensProtected = TokenStore.Serialize(new TokenSet { AccessToken = "old", RefreshToken = "r0", ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1) }),
            Pairs = { _pair },
        };
        settings.Save(paths.SettingsFile);
        _fake.ValidToken = "unused";

        var runner = new SyncRunner(paths, prot, () => ProcoreClient.CreateHttpClient(_fake));
        var lines = new List<string>();
        Assert.True(await runner.RunAsync(lines.Add));

        var saved = AppSettings.Load(paths.SettingsFile);
        Assert.Contains("3 new", saved.Pairs[0].LastResult);
        Assert.NotNull(saved.Pairs[0].LastSyncUtc);
        Assert.Equal("tok2", TokenStore.Deserialize(saved.TokensProtected)!.AccessToken);
        Assert.True(File.Exists(P("Readme.txt")));
        Assert.NotEmpty(Directory.GetFiles(paths.LogDir));
    }

    [Fact]
    public void SanitizesWindowsNames()
    {
        Assert.Equal("A_B_C", FileUtil.SanitizeName("A/B:C"));
        Assert.Equal("_CON.txt", FileUtil.SanitizeName("CON.txt"));
        Assert.Equal("name", FileUtil.SanitizeName("name. "));
    }
}
