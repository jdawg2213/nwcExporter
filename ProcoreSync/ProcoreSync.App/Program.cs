namespace ProcoreSync.App;

static class Program
{
    /// <summary>
    ///   ProcoreSync.exe                 open the window
    ///   ProcoreSync.exe --sync          sync every folder now, no window (used by the scheduled task)
    ///   ProcoreSync.exe --sync &lt;id&gt;     sync one folder pair
    /// Exit code for --sync: 0 = OK, 1 = something failed (see the log).
    /// </summary>
    [STAThread]
    static int Main(string[] args)
    {
        var paths = new AppPaths();
        var protector = new DpapiProtector();

        if (args.Length > 0 && args[0].Equals("--sync", StringComparison.OrdinalIgnoreCase))
        {
            var runner = new SyncRunner(paths, protector) { DeleteFile = RecycleBin.Delete };
            try
            {
                var ok = runner.RunAsync(_ => { }, args.Length > 1 ? args[1] : null).GetAwaiter().GetResult();
                return ok ? 0 : 1;
            }
            catch (Exception ex)
            {
                try
                {
                    Directory.CreateDirectory(paths.LogDir);
                    File.AppendAllText(Path.Combine(paths.LogDir, $"sync-{DateTime.Now:yyyy-MM-dd}.log"),
                        $"{DateTime.Now:HH:mm:ss} FATAL {ex}{Environment.NewLine}");
                }
                catch { }
                return 2;
            }
        }

        using var single = new Mutex(true, @"Local\ProcoreSync.Window", out bool first);
        if (!first)
        {
            MessageBox.Show("Procore Sync is already open.", "Procore Sync", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }

        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm(paths, protector));
        return 0;
    }
}
