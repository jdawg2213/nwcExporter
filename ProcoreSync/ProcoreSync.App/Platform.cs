using System.Diagnostics;
using System.Net;
using System.Security;
using System.Security.Cryptography;
using System.Text;

namespace ProcoreSync.App;

/// <summary>Encrypts secrets so only this Windows user on this PC can read them.</summary>
sealed class DpapiProtector : ISecretProtector
{
    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("ProcoreSync.v1");

    public string Protect(string plain) =>
        string.IsNullOrEmpty(plain) ? "" :
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Entropy, DataProtectionScope.CurrentUser));

    public string Unprotect(string protectedText) =>
        string.IsNullOrEmpty(protectedText) ? "" :
        Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(protectedText), Entropy, DataProtectionScope.CurrentUser));
}

/// <summary>Creates/removes the Windows Task Scheduler entry that runs "ProcoreSync.exe --sync".</summary>
static class Scheduler
{
    public const string TaskName = "Procore Sync";

    public sealed record Choice(string Label, string Key)
    {
        public override string ToString() => Label;
    }

    public static readonly Choice[] Choices =
    {
        new("Every 15 minutes", "m15"),
        new("Every 30 minutes", "m30"),
        new("Every hour", "h1"),
        new("Every 2 hours", "h2"),
        new("Every 4 hours", "h4"),
        new("Once a day", "d1"),
    };

    /// <param name="dailyAt">Time of day for "Once a day".</param>
    public static void Set(string key, TimeSpan dailyAt)
    {
        var exe = Environment.ProcessPath!;
        var start = DateTime.Now.AddMinutes(2).ToString("yyyy-MM-dd'T'HH:mm:ss");
        string trigger = key switch
        {
            "d1" => $"<CalendarTrigger><StartBoundary>{DateTime.Today.Add(dailyAt):yyyy-MM-dd'T'HH:mm:ss}</StartBoundary>" +
                    "<Enabled>true</Enabled><ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay></CalendarTrigger>",
            _ => $"<TimeTrigger><StartBoundary>{start}</StartBoundary><Enabled>true</Enabled>" +
                 $"<Repetition><Interval>{Interval(key)}</Interval><StopAtDurationEnd>false</StopAtDurationEnd></Repetition></TimeTrigger>",
        };

        // Written as XML (not schtasks switches) so the task also runs on battery power and
        // catches up after the PC was asleep or off. It runs as the current user, only while
        // they're signed in to Windows, which is what lets it read the protected Procore sign-in.
        var user = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
        var xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>Downloads new and changed Procore documents. Managed by Procore Sync.</Description></RegistrationInfo>
              <Triggers>{trigger}</Triggers>
              <Principals><Principal id="Author"><UserId>{SecurityElement.Escape(user)}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <StartWhenAvailable>true</StartWhenAvailable>
                <RunOnlyIfNetworkAvailable>true</RunOnlyIfNetworkAvailable>
                <ExecutionTimeLimit>PT12H</ExecutionTimeLimit>
                <Enabled>true</Enabled>
              </Settings>
              <Actions Context="Author"><Exec><Command>{SecurityElement.Escape(exe)}</Command><Arguments>--sync</Arguments></Exec></Actions>
            </Task>
            """;
        var file = Path.Combine(Path.GetTempPath(), "ProcoreSync-task.xml");
        File.WriteAllText(file, xml, Encoding.Unicode);
        try { Run($"/Create /F /TN \"{TaskName}\" /XML \"{file}\""); }
        finally { File.Delete(file); }
    }

    static string Interval(string key) => key switch
    {
        "m15" => "PT15M",
        "m30" => "PT30M",
        "h1" => "PT1H",
        "h2" => "PT2H",
        "h4" => "PT4H",
        _ => throw new ArgumentException("Unknown schedule " + key),
    };

    public static void Remove()
    {
        if (Exists()) Run($"/Delete /F /TN \"{TaskName}\"");
    }

    public static bool Exists() => Run($"/Query /TN \"{TaskName}\"", throwOnError: false).ExitCode == 0;

    /// <summary>"Next run: …" line from schtasks, or empty.</summary>
    public static string NextRun()
    {
        var r = Run($"/Query /TN \"{TaskName}\" /FO LIST", throwOnError: false);
        if (r.ExitCode != 0) return "";
        foreach (var line in r.Output.Split('\n'))
            if (line.TrimStart().StartsWith("Next Run Time", StringComparison.OrdinalIgnoreCase))
                return line.Split(':', 2)[1].Trim();
        return "";
    }

    static (int ExitCode, string Output) Run(string args, bool throwOnError = true)
    {
        var psi = new ProcessStartInfo("schtasks.exe", args)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEnd();
        var stderr = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (throwOnError && p.ExitCode != 0)
            throw new InvalidOperationException("Task Scheduler: " + (stderr.Trim().Length > 0 ? stderr.Trim() : stdout.Trim()));
        return (p.ExitCode, stdout);
    }
}

/// <summary>Gets an OAuth authorization code from Procore through the user's browser.</summary>
static class BrowserSignIn
{
    public static void OpenUrl(string url) =>
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

    public static bool UsesLocalhost(string redirectUri) =>
        Uri.TryCreate(redirectUri, UriKind.Absolute, out var u) && u.Scheme == "http" &&
        (u.Host == "localhost" || u.Host == "127.0.0.1");

    /// <summary>Opens the browser and waits for Procore to redirect back to http://localhost:port/….</summary>
    public static async Task<string> GetCodeViaLocalhostAsync(string authorizeUrl, string redirectUri, string state, CancellationToken ct)
    {
        var redirect = new Uri(redirectUri);
        var prefix = $"http://{redirect.Host}:{redirect.Port}{redirect.AbsolutePath.TrimEnd('/')}/";
        using var listener = new HttpListener();
        listener.Prefixes.Add(prefix);
        listener.Start();
        OpenUrl(authorizeUrl);

        using var reg = ct.Register(() => { try { listener.Stop(); } catch { } });
        while (true)
        {
            HttpListenerContext ctx;
            try { ctx = await listener.GetContextAsync(); }
            catch (Exception) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }

            var q = System.Web.HttpUtility.ParseQueryString(ctx.Request.Url?.Query ?? "");
            var code = q["code"];
            var error = q["error_description"] ?? q["error"];
            if (code == null && error == null)
            {
                ctx.Response.StatusCode = 404;     // e.g. favicon.ico
                ctx.Response.Close();
                continue;
            }

            bool ok = code != null && q["state"] == state;
            var html = ok
                ? "<h2>Signed in to Procore.</h2><p>You can close this tab and go back to Procore Sync.</p>"
                : $"<h2>Sign-in failed.</h2><p>{WebUtility.HtmlEncode(error ?? "Unexpected response.")}</p>";
            var bytes = Encoding.UTF8.GetBytes($"<html><body style='font-family:Segoe UI,sans-serif;margin:40px'>{html}</body></html>");
            ctx.Response.ContentType = "text/html; charset=utf-8";
            ctx.Response.ContentLength64 = bytes.Length;
            await ctx.Response.OutputStream.WriteAsync(bytes, ct);
            ctx.Response.Close();

            if (!ok) throw new OAuthException("Procore sign-in failed: " + (error ?? "state didn't match"));
            return code!;
        }
    }
}

static class RecycleBin
{
    public static void Delete(string path) =>
        Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path,
            Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
            Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
}
