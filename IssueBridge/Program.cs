using System.Text.Json;
using IssueBridge.Acc;
using IssueBridge.Auth;
using IssueBridge.Core;
using IssueBridge.Navisworks;
using IssueBridge.Procore;

namespace IssueBridge;

public static class Program
{
    const string Usage = """
        IssueBridge — move coordination issues between Procore, Autodesk Construction Cloud and Navisworks.

        Commands
          procore-xml     --procore-project <id> [--out <file.xml>] [--status open,closed]
                          Procore coordination issues → Navisworks viewpoints XML
          acc-xml         --acc-project <id> [--out <file.xml>] [--status open]
                          ACC issues → Navisworks viewpoints XML
          procore-to-acc  --procore-project <id> --acc-project <id> [--status open] [--dry-run]
                          Create an ACC issue for each Procore coordination issue not already copied
          acc-types       --acc-project <id>      List the project's ACC issue types
          procore-dump    --procore-project <id> [--out <file.json>]
                          Save Procore's raw issue data, to check what fields it sends
          login procore | login acc               Sign in (opens your browser)
          logout                                  Forget saved sign-ins

        Options
          --config <file>   Settings file (default: issuebridge.json here, next to the exe, or in %APPDATA%\IssueBridge)

        In Navisworks: View → Windows → Saved Viewpoints, right-click → Import Viewpoints, pick the XML.
        Run with no command for a menu.
        """;

    public static async Task<int> Main(string[] args)
    {
        try
        {
            if (args.Length == 0) return await InteractiveAsync();
            return await RunAsync(args);
        }
        catch (UserError ex)
        {
            Console.Error.WriteLine("Error: " + ex.Message);
            return 1;
        }
        catch (HttpRequestException ex)
        {
            Console.Error.WriteLine("Network error: " + ex.Message);
            return 1;
        }
    }

    static async Task<int> RunAsync(string[] args)
    {
        var opts = ParseArgs(args, out var positional);
        if (positional.Count == 0 || positional[0] is "help" or "-h" or "--help" or "/?")
        {
            Console.WriteLine(Usage);
            return 0;
        }

        var command = positional[0].ToLowerInvariant();
        if (command == "logout")
        {
            TokenStore.Delete("procore");
            TokenStore.Delete("acc");
            Console.WriteLine("Saved sign-ins removed.");
            return 0;
        }

        var settings = Settings.Load(opts.GetValueOrDefault("config"));
        Console.WriteLine($"Using settings from {settings.LoadedFrom}");
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("IssueBridge/1.0");

        var procore = new ProcoreClient(settings.Procore, http);
        var acc = new AccClient(settings.Acc, settings.Navisworks, http);

        switch (command)
        {
            case "login":
                var which = positional.ElementAtOrDefault(1)?.ToLowerInvariant();
                if (which == "procore")
                {
                    if (settings.Procore.AuthMode.Equals("client_credentials", StringComparison.OrdinalIgnoreCase))
                        Console.WriteLine("Procore is set to client_credentials (service account); no browser sign-in is needed.");
                    else await procore.SignInAsync();
                }
                else if (which == "acc") await acc.SignInAsync();
                else throw new UserError("Say which: login procore, or login acc");
                return 0;

            case "procore-xml":
            {
                var project = Require(opts, "procore-project");
                Console.WriteLine($"Reading coordination issues from Procore project {project}…");
                var issues = FilterStatus(await procore.GetIssuesAsync(project), opts.GetValueOrDefault("status"));
                foreach (var i in issues) if (i.Camera != null) CameraFinder.Transform(i.Camera, settings.Navisworks);
                var outPath = opts.GetValueOrDefault("out") ?? $"Procore Issues {project} {DateTime.Now:yyyy-MM-dd}.xml";
                WriteXml(settings, outPath, $"Procore Issues {DateTime.Now:yyyy-MM-dd}", issues);
                return 0;
            }

            case "acc-xml":
            {
                var project = Require(opts, "acc-project");
                Console.WriteLine($"Reading issues from ACC project {project}…");
                var issues = await acc.GetIssuesAsync(project, opts.GetValueOrDefault("status"));
                var outPath = opts.GetValueOrDefault("out") ?? $"ACC Issues {DateTime.Now:yyyy-MM-dd}.xml";
                WriteXml(settings, outPath, $"ACC Issues {DateTime.Now:yyyy-MM-dd}", issues);
                return 0;
            }

            case "procore-to-acc":
            {
                var pcProject = Require(opts, "procore-project");
                var accProject = Require(opts, "acc-project");
                var dryRun = opts.ContainsKey("dry-run");
                Console.WriteLine($"Reading coordination issues from Procore project {pcProject}…");
                var issues = FilterStatus(await procore.GetIssuesAsync(pcProject), opts.GetValueOrDefault("status"));
                Console.WriteLine($"{issues.Count} issue(s). {(dryRun ? "Dry run: nothing will be created." : "Copying to ACC…")}");
                var outcome = await new ProcoreToAccSync(acc, settings.Sync).RunAsync(pcProject, accProject, issues, dryRun);
                Console.WriteLine($"Done. {(dryRun ? "Would create" : "Created")} {outcome.Created}, already in ACC {outcome.AlreadyThere}, failed {outcome.Failed}.");
                return outcome.Failed > 0 ? 2 : 0;
            }

            case "acc-types":
            {
                var project = Require(opts, "acc-project");
                foreach (var t in await acc.GetIssueTypesAsync(project))
                {
                    Console.WriteLine($"{t.Title}{(t.Active ? "" : "  (inactive)")}");
                    foreach (var s in t.Subtypes)
                        Console.WriteLine($"    {s.Title}{(s.Active ? "" : "  (inactive)")}    {s.Id}");
                }
                return 0;
            }

            case "procore-dump":
            {
                var project = Require(opts, "procore-project");
                var raw = await procore.GetIssuesRawAsync(project);
                var outPath = opts.GetValueOrDefault("out") ?? $"procore-issues-{project}.json";
                await File.WriteAllTextAsync(outPath, JsonSerializer.Serialize(raw, new JsonSerializerOptions { WriteIndented = true }));
                var withCam = raw.Count(r => CameraFinder.Search(r) != null);
                Console.WriteLine($"Saved {raw.Count} issue(s) to {Path.GetFullPath(outPath)}. {withCam} have a camera IssueBridge can read.");
                return 0;
            }

            default:
                throw new UserError($"Unknown command \"{positional[0]}\". Run IssueBridge help.");
        }
    }

    static void WriteXml(Settings settings, string outPath, string folderName, List<IssueRecord> issues)
    {
        var result = new ViewpointXmlWriter(settings.Navisworks).Write(outPath, folderName, issues);
        Console.WriteLine($"Wrote {result.Written} viewpoint(s) to {Path.GetFullPath(outPath)}");
        if (result.Approximate > 0)
            Console.WriteLine($"  {result.Approximate} issue(s) only had a pushpin, so their camera looks at the pin from {settings.Navisworks.PushpinViewDistance} {settings.Navisworks.Units} away.");
        if (result.SkippedNoCamera.Count > 0)
        {
            Console.WriteLine($"  {result.SkippedNoCamera.Count} issue(s) have no 3D location and were left out:");
            foreach (var i in result.SkippedNoCamera.Take(25)) Console.WriteLine($"    {i.DisplayName}");
            if (result.SkippedNoCamera.Count > 25) Console.WriteLine("    …");
        }
        Console.WriteLine("In Navisworks: Saved Viewpoints window → right-click → Import Viewpoints.");
    }

    static List<IssueRecord> FilterStatus(List<IssueRecord> issues, string? statuses)
    {
        if (string.IsNullOrWhiteSpace(statuses)) return issues;
        var wanted = statuses.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => s.Replace(' ', '_')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return issues.Where(i => wanted.Contains(i.Status.Replace(' ', '_'))).ToList();
    }

    static string Require(Dictionary<string, string> opts, string name) =>
        opts.TryGetValue(name, out var v) && !string.IsNullOrWhiteSpace(v)
            ? v.Trim()
            : throw new UserError($"Missing --{name} <id>.");

    internal static Dictionary<string, string> ParseArgs(string[] args, out List<string> positional)
    {
        var opts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        positional = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (a.StartsWith("--"))
            {
                var key = a[2..];
                var eq = key.IndexOf('=');
                if (eq >= 0) { opts[key[..eq]] = key[(eq + 1)..]; continue; }
                if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) opts[key] = args[++i];
                else opts[key] = "true";
            }
            else positional.Add(a);
        }
        return opts;
    }

    /// <summary>Menu for people who double-click the exe.</summary>
    static async Task<int> InteractiveAsync()
    {
        Console.WriteLine("IssueBridge");
        Console.WriteLine("  1  Procore coordination issues → Navisworks XML");
        Console.WriteLine("  2  ACC issues → Navisworks XML");
        Console.WriteLine("  3  Copy Procore coordination issues into ACC");
        Console.WriteLine("  4  List ACC issue types");
        Console.Write("Choose 1-4: ");
        var choice = Console.ReadLine()?.Trim();
        string Ask(string q) { Console.Write(q); return Console.ReadLine()?.Trim() ?? ""; }

        string[] args = choice switch
        {
            "1" => new[] { "procore-xml", "--procore-project", Ask("Procore project ID: ") },
            "2" => new[] { "acc-xml", "--acc-project", Ask("ACC project ID: ") },
            "3" => Ask("Procore project ID: ") is var p && Ask("ACC project ID: ") is var a &&
                   Ask("Dry run first? (y/n): ").StartsWith("y", StringComparison.OrdinalIgnoreCase)
                ? new[] { "procore-to-acc", "--procore-project", p, "--acc-project", a, "--dry-run" }
                : new[] { "procore-to-acc", "--procore-project", p, "--acc-project", a },
            "4" => new[] { "acc-types", "--acc-project", Ask("ACC project ID: ") },
            _ => new[] { "help" },
        };

        int code;
        try { code = await RunAsync(args); }
        catch (UserError ex) { Console.Error.WriteLine("Error: " + ex.Message); code = 1; }
        catch (HttpRequestException ex) { Console.Error.WriteLine("Network error: " + ex.Message); code = 1; }
        Console.Write("Press Enter to close.");
        Console.ReadLine();
        return code;
    }
}
