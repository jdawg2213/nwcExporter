using System.Text.Json;
using System.Text.Json.Serialization;

namespace ProcoreSync;

/// <summary>One Procore folder (or a whole project) mirrored into one local folder.</summary>
public sealed class SyncPair
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public long CompanyId { get; set; }
    public string CompanyName { get; set; } = "";
    public long ProjectId { get; set; }
    public string ProjectName { get; set; } = "";
    /// <summary>Procore folder to start from. Null means the whole Documents tool of the project.</summary>
    public long? FolderId { get; set; }
    /// <summary>Display path of the Procore folder, e.g. "Drawings/Architectural".</summary>
    public string FolderPath { get; set; } = "";
    public string LocalPath { get; set; } = "";
    public bool Enabled { get; set; } = true;

    public DateTime? LastSyncUtc { get; set; }
    public string LastResult { get; set; } = "";

    [JsonIgnore]
    public string ProcoreDisplay => string.IsNullOrEmpty(FolderPath) ? "(all documents)" : FolderPath;
}

public sealed class AppSettings
{
    public string ClientId { get; set; } = "";
    /// <summary>Client secret, encrypted for the current Windows user (see ISecretProtector).</summary>
    public string ClientSecretProtected { get; set; } = "";
    public string RedirectUri { get; set; } = "http://localhost:53682/callback";
    public string LoginBaseUrl { get; set; } = "https://login.procore.com";
    public string ApiBaseUrl { get; set; } = "https://api.procore.com";

    /// <summary>OAuth tokens, encrypted for the current Windows user.</summary>
    public string TokensProtected { get; set; } = "";
    public string SignedInAs { get; set; } = "";

    public List<SyncPair> Pairs { get; set; } = new();

    /// <summary>When a file disappears from Procore, delete the local copy (only if it wasn't edited locally).</summary>
    public bool DeleteRemoved { get; set; }
    public int MaxParallelDownloads { get; set; } = 4;

    /// <summary>Schedule shown in the UI. The real schedule lives in Windows Task Scheduler.</summary>
    public string Schedule { get; set; } = "";

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static AppSettings Load(string path)
    {
        if (!File.Exists(path)) return new AppSettings();
        try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? new AppSettings(); }
        catch (JsonException) { return new AppSettings(); }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        FileUtil.WriteAllTextAtomic(path, JsonSerializer.Serialize(this, Json));
    }
}

/// <summary>Encrypts secrets at rest. The Windows app uses DPAPI (current user).</summary>
public interface ISecretProtector
{
    string Protect(string plain);
    string Unprotect(string protectedText);
}

/// <summary>No encryption. Used only by tests.</summary>
public sealed class PlainProtector : ISecretProtector
{
    public string Protect(string plain) => plain;
    public string Unprotect(string protectedText) => protectedText;
}

/// <summary>Where the app keeps its files.</summary>
public sealed class AppPaths
{
    public string SettingsFile { get; }
    public string StateDir { get; }
    public string LogDir { get; }
    public string LockFile { get; }

    public AppPaths(string? roamingRoot = null, string? localRoot = null)
    {
        roamingRoot ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ProcoreSync");
        localRoot ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProcoreSync");
        SettingsFile = Path.Combine(roamingRoot, "settings.json");
        StateDir = Path.Combine(localRoot, "state");
        LogDir = Path.Combine(localRoot, "logs");
        LockFile = Path.Combine(localRoot, "sync.lock");
    }
}
