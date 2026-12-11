using System.Text.Json;
using System.Text.Json.Serialization;

namespace IssueBridge.Core;

public sealed class Settings
{
    public ProcoreSettings Procore { get; set; } = new();
    public AccSettings Acc { get; set; } = new();
    public NavisworksSettings Navisworks { get; set; } = new();
    public SyncSettings Sync { get; set; } = new();
    public UiState Ui { get; set; } = new();

    [JsonIgnore] public string LoadedFrom { get; set; } = "";

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
    };

    /// <summary>Like <see cref="Load"/>, but starts with empty settings (saved to %APPDATA%) when there's no file.</summary>
    public static Settings LoadOrDefault(string? explicitPath)
    {
        try { return Load(explicitPath); }
        catch (UserError) when (explicitPath == null)
        {
            return new Settings { LoadedFrom = Path.Combine(Paths.AppDataFolder, "issuebridge.json") };
        }
    }

    public void Save()
    {
        var path = string.IsNullOrEmpty(LoadedFrom) ? Path.Combine(Paths.AppDataFolder, "issuebridge.json") : LoadedFrom;
        try
        {
            File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch (UnauthorizedAccessException)
        {
            // e.g. the exe sits in a read-only folder: fall back to the user's profile.
            path = Path.Combine(Paths.AppDataFolder, "issuebridge.json");
            File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
        }
        LoadedFrom = path;
    }

    /// <summary>
    /// Loads settings from --config, else issuebridge.json in the current folder, else next to the exe,
    /// else %APPDATA%\IssueBridge\issuebridge.json.
    /// </summary>
    public static Settings Load(string? explicitPath)
    {
        var candidates = explicitPath != null
            ? new[] { explicitPath }
            : new[]
            {
                Path.Combine(Environment.CurrentDirectory, "issuebridge.json"),
                Path.Combine(AppContext.BaseDirectory, "issuebridge.json"),
                Path.Combine(Paths.AppDataFolder, "issuebridge.json"),
            };

        foreach (var path in candidates)
        {
            if (!File.Exists(path)) continue;
            var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), JsonOptions) ?? new Settings();
            s.LoadedFrom = Path.GetFullPath(path);
            return s;
        }

        if (explicitPath != null)
            throw new UserError($"Settings file not found: {explicitPath}");
        throw new UserError(
            "No issuebridge.json found. Copy issuebridge.sample.json to issuebridge.json next to IssueBridge.exe " +
            "and fill in your Procore and Autodesk app details.");
    }
}

public sealed class ProcoreSettings
{
    public string ClientId { get; set; } = "";
    public string ClientSecret { get; set; } = "";
    /// <summary>client_credentials (service account) or authorization_code (sign in as yourself in a browser).</summary>
    public string AuthMode { get; set; } = "authorization_code";
    public string CallbackUrl { get; set; } = "http://localhost:8765/callback";
    public long CompanyId { get; set; }
    public string ApiBaseUrl { get; set; } = "https://api.procore.com";
    public string LoginBaseUrl { get; set; } = "https://login.procore.com";
    /// <summary>List endpoint for coordination issues. {projectId} is replaced.</summary>
    public string IssuesPath { get; set; } = "/rest/v1.0/projects/{projectId}/coordination_issues";
    /// <summary>Optional list endpoint for an issue's comments. {projectId} and {issueId} are replaced. Leave empty to skip.</summary>
    public string CommentsPath { get; set; } = "";
    /// <summary>Optional link to an issue in the Procore web app. {projectId} and {issueId} are replaced.</summary>
    public string IssueWebUrl { get; set; } = "";
}

public sealed class AccSettings
{
    public string ClientId { get; set; } = "";
    /// <summary>Leave empty for an APS "Desktop, Mobile, Single-Page App" (PKCE). Fill in for a "Traditional Web App".</summary>
    public string ClientSecret { get; set; } = "";
    public string CallbackUrl { get; set; } = "http://localhost:8765/callback";
    /// <summary>US or EMEA. Empty lets Autodesk route the request.</summary>
    public string Region { get; set; } = "";
    public string ApiBaseUrl { get; set; } = "https://developer.api.autodesk.com";
}

public sealed class NavisworksSettings
{
    /// <summary>Units written into the XML; should match the units of the Navisworks model (ft, in, m, cm, mm).</summary>
    public string Units { get; set; } = "ft";
    /// <summary>Multiplies every source coordinate (e.g. 0.3048 to turn feet into metres).</summary>
    public double Scale { get; set; } = 1.0;
    /// <summary>Added to every position after scaling, to line up coordinate systems.</summary>
    public Vec3Setting Offset { get; set; } = new();
    /// <summary>ACC viewer cameras are relative to the model's global offset. Add it back so cameras land in model coordinates.</summary>
    public bool AccAddGlobalOffset { get; set; } = true;
    /// <summary>Camera distance used when an issue has only a pushpin and no saved view.</summary>
    public double PushpinViewDistance { get; set; } = 25;
    public bool GroupByStatus { get; set; } = true;
}

/// <summary>Remembers the window's last choices.</summary>
public sealed class UiState
{
    public string ProcoreCompanyId { get; set; } = "";
    public string ProcoreProjectId { get; set; } = "";
    public string AccHubId { get; set; } = "";
    public string AccProjectId { get; set; } = "";
}

public sealed class Vec3Setting
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Z { get; set; }
    public Vec3 ToVec3() => new(X, Y, Z);
}

public sealed class SyncSettings
{
    /// <summary>ACC issue type (subtype) for new issues: its name, e.g. "Clash", or its ID.</summary>
    public string AccIssueType { get; set; } = "";
    /// <summary>Procore status → ACC status. Unlisted statuses become "open".</summary>
    public Dictionary<string, string> StatusMap { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["open"] = "open",
        ["draft"] = "draft",
        ["in_progress"] = "in_progress",
        ["in progress"] = "in_progress",
        ["ready_for_review"] = "in_review",
        ["ready for review"] = "in_review",
        ["resolved"] = "completed",
        ["closed"] = "closed",
        ["void"] = "closed",
    };
    /// <summary>Match the Procore assignee to an ACC project member by email.</summary>
    public bool MatchAssigneeByEmail { get; set; } = true;
    public bool CopyComments { get; set; } = true;
    public bool Published { get; set; } = true;
}

public static class Paths
{
    public static string AppDataFolder
    {
        get
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "IssueBridge");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }
}

/// <summary>An error with a message meant for the person running the tool (no stack trace).</summary>
public sealed class UserError(string message) : Exception(message);
