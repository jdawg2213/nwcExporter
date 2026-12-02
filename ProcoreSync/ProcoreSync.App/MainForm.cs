using System.Diagnostics;
using System.Security.Cryptography;

namespace ProcoreSync.App;

sealed class MainForm : Form
{
    readonly AppPaths _paths;
    readonly ISecretProtector _protector;
    readonly SyncRunner _runner;

    readonly TextBox _clientId = new() { Width = 380 };
    readonly TextBox _clientSecret = new() { Width = 380, UseSystemPasswordChar = true };
    readonly TextBox _redirect = new() { Width = 380 };
    readonly Button _signIn = new() { Text = "Sign in to Procore…", AutoSize = true };
    readonly Label _signedIn = new() { AutoSize = true, Padding = new Padding(0, 6, 0, 0) };

    readonly ListView _pairs = new()
    {
        View = View.Details, FullRowSelect = true, CheckBoxes = true, HideSelection = false,
        Dock = DockStyle.Fill, MinimumSize = new Size(0, 140),
    };
    readonly Button _add = new() { Text = "Add…", AutoSize = true };
    readonly Button _remove = new() { Text = "Remove", AutoSize = true };
    readonly Button _openLocal = new() { Text = "Open folder", AutoSize = true };

    readonly ComboBox _schedule = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 160 };
    readonly DateTimePicker _dailyAt = new() { Format = DateTimePickerFormat.Time, ShowUpDown = true, Width = 110, Value = DateTime.Today.AddHours(6) };
    readonly Button _scheduleOn = new() { Text = "Turn on schedule", AutoSize = true };
    readonly Button _scheduleOff = new() { Text = "Turn off", AutoSize = true };
    readonly Label _scheduleStatus = new() { AutoSize = true, Padding = new Padding(0, 6, 0, 0) };
    readonly CheckBox _deleteRemoved = new()
    {
        AutoSize = true,
        Text = "When a file is deleted in Procore, move my copy to the Recycle Bin (only if I haven't edited it)",
    };

    readonly Button _syncNow = new() { Text = "Sync now", AutoSize = true, Font = new Font(SystemFonts.MessageBoxFont!, FontStyle.Bold) };
    readonly Button _cancel = new() { Text = "Stop", AutoSize = true, Enabled = false };
    readonly Button _openLogs = new() { Text = "Open logs", AutoSize = true };
    readonly TextBox _log = new()
    {
        Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false,
        Dock = DockStyle.Fill, Font = new Font(FontFamily.GenericMonospace, 9f), MinimumSize = new Size(0, 160),
    };

    CancellationTokenSource? _cts;
    bool _loading;

    public MainForm(AppPaths paths, ISecretProtector protector)
    {
        _paths = paths;
        _protector = protector;
        _runner = new SyncRunner(paths, protector) { DeleteFile = RecycleBin.Delete };

        Text = "Procore Sync";
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(940, 780);
        MinimumSize = new Size(760, 640);
        Font = SystemFonts.MessageBoxFont!;
        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); } catch { }

        BuildLayout();
        WireEvents();
        LoadSettings();
    }

    // ---------- layout ----------

    void BuildLayout()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(10) };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 55));

        // 1. Connect
        var connect = new GroupBox { Text = "1. Connect to Procore", Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(8) };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoSize = true };
        void Row(string label, Control c)
        {
            grid.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Padding = new Padding(0, 6, 0, 0) });
            grid.Controls.Add(c);
        }
        Row("Client ID", _clientId);
        Row("Client secret", _clientSecret);
        Row("Redirect URI", _redirect);
        var signRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        signRow.Controls.Add(_signIn);
        signRow.Controls.Add(_signedIn);
        Row("", signRow);
        var help = new LinkLabel
        {
            AutoSize = true,
            Text = "Get a Client ID and secret by creating a free app at developers.procore.com (see README).",
            Padding = new Padding(0, 4, 0, 0),
        };
        help.LinkClicked += (_, _) => BrowserSignIn.OpenUrl("https://developers.procore.com");
        Row("", help);
        connect.Controls.Add(grid);
        root.Controls.Add(connect);

        // 2. Folders
        var folders = new GroupBox { Text = "2. Folders to sync (Procore → this computer)", Dock = DockStyle.Fill, Padding = new Padding(8) };
        _pairs.Columns.Add("Project", 170);
        _pairs.Columns.Add("Procore folder", 150);
        _pairs.Columns.Add("Local folder", 230);
        _pairs.Columns.Add("Last sync", 120);
        _pairs.Columns.Add("Result", 400);
        var pairButtons = new FlowLayoutPanel { Dock = DockStyle.Right, FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        pairButtons.Controls.AddRange(new Control[] { _add, _remove, _openLocal });
        folders.Controls.Add(_pairs);
        folders.Controls.Add(pairButtons);
        root.Controls.Add(folders);

        // 3. Schedule
        var sched = new GroupBox { Text = "3. Automatic sync", Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(8) };
        var schedFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        var schedRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        _schedule.Items.AddRange(Scheduler.Choices);
        _schedule.SelectedIndex = 2;
        schedRow.Controls.AddRange(new Control[]
        {
            _schedule,
            new Label { Text = "at", AutoSize = true, Padding = new Padding(0, 6, 0, 0) },
            _dailyAt, _scheduleOn, _scheduleOff, _scheduleStatus,
        });
        schedFlow.Controls.Add(schedRow);
        schedFlow.Controls.Add(_deleteRemoved);
        sched.Controls.Add(schedFlow);
        root.Controls.Add(sched);

        // Sync + log
        var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1 };
        bottom.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        bottom.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var syncRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        syncRow.Controls.AddRange(new Control[] { _syncNow, _cancel, _openLogs });
        bottom.Controls.Add(syncRow);
        bottom.Controls.Add(_log);
        root.Controls.Add(bottom);

        Controls.Add(root);
    }

    void WireEvents()
    {
        _signIn.Click += async (_, _) => await SignInAsync();
        _add.Click += async (_, _) => await AddPairAsync();
        _remove.Click += (_, _) => RemovePair();
        _openLocal.Click += (_, _) =>
        {
            if (Selected() is { } p && Directory.Exists(p.LocalPath)) Process.Start("explorer.exe", $"\"{p.LocalPath}\"");
        };
        _pairs.DoubleClick += (_, _) => _openLocal.PerformClick();
        _pairs.ItemChecked += (_, e) =>
        {
            if (_loading || e.Item.Tag is not SyncPair p) return;
            Mutate(s => { var x = s.Pairs.FirstOrDefault(q => q.Id == p.Id); if (x != null) x.Enabled = e.Item.Checked; });
        };
        _schedule.SelectedIndexChanged += (_, _) => _dailyAt.Enabled = (_schedule.SelectedItem as Scheduler.Choice)?.Key == "d1";
        _scheduleOn.Click += (_, _) => TurnOnSchedule();
        _scheduleOff.Click += (_, _) =>
        {
            try { Scheduler.Remove(); Mutate(s => s.Schedule = ""); }
            catch (Exception ex) { Error(ex.Message); }
            RefreshSchedule();
        };
        _deleteRemoved.CheckedChanged += (_, _) => { if (!_loading) Mutate(s => s.DeleteRemoved = _deleteRemoved.Checked); };
        _syncNow.Click += async (_, _) => await SyncNowAsync();
        _cancel.Click += (_, _) => _cts?.Cancel();
        _openLogs.Click += (_, _) => { Directory.CreateDirectory(_paths.LogDir); Process.Start("explorer.exe", $"\"{_paths.LogDir}\""); };
        Activated += (_, _) => { if (_cts == null) RefreshPairs(); };
    }

    // ---------- settings ----------

    AppSettings LoadSettingsFile() => AppSettings.Load(_paths.SettingsFile);

    /// <summary>Reload, change, save: the scheduled sync may have written to the file meanwhile.</summary>
    void Mutate(Action<AppSettings> change)
    {
        var s = LoadSettingsFile();
        change(s);
        s.Save(_paths.SettingsFile);
    }

    void LoadSettings()
    {
        _loading = true;
        var s = LoadSettingsFile();
        _clientId.Text = s.ClientId;
        _clientSecret.Text = SafeUnprotect(s.ClientSecretProtected);
        _redirect.Text = s.RedirectUri;
        _deleteRemoved.Checked = s.DeleteRemoved;
        var choice = Scheduler.Choices.FirstOrDefault(c => c.Key == s.Schedule.Split('@')[0]);
        if (choice != null) _schedule.SelectedItem = choice;
        if (s.Schedule.Contains('@') && TimeSpan.TryParse(s.Schedule.Split('@')[1], out var t)) _dailyAt.Value = DateTime.Today.Add(t);
        _dailyAt.Enabled = (_schedule.SelectedItem as Scheduler.Choice)?.Key == "d1";
        _loading = false;
        RefreshSignedIn(s);
        RefreshPairs();
        RefreshSchedule();
    }

    string SafeUnprotect(string s) { try { return _protector.Unprotect(s); } catch { return ""; } }

    void SaveConnection() => Mutate(s =>
    {
        s.ClientId = _clientId.Text.Trim();
        s.ClientSecretProtected = _protector.Protect(_clientSecret.Text.Trim());
        s.RedirectUri = _redirect.Text.Trim();
    });

    void RefreshSignedIn(AppSettings s) =>
        _signedIn.Text = string.IsNullOrEmpty(s.TokensProtected) ? "Not signed in" : $"Signed in as {s.SignedInAs}";

    void RefreshPairs()
    {
        _loading = true;
        var selectedId = Selected()?.Id;
        _pairs.BeginUpdate();
        _pairs.Items.Clear();
        foreach (var p in LoadSettingsFile().Pairs)
        {
            var item = new ListViewItem(p.ProjectName) { Tag = p, Checked = p.Enabled };
            item.SubItems.Add(p.ProcoreDisplay);
            item.SubItems.Add(p.LocalPath);
            item.SubItems.Add(p.LastSyncUtc?.ToLocalTime().ToString("g") ?? "never");
            item.SubItems.Add(p.LastResult);
            if (p.LastResult.StartsWith("Failed") || p.LastResult.Contains("error")) item.ForeColor = Color.Firebrick;
            _pairs.Items.Add(item);
            if (p.Id == selectedId) item.Selected = true;
        }
        _pairs.EndUpdate();
        _loading = false;
    }

    void RefreshSchedule()
    {
        try
        {
            if (!Scheduler.Exists()) { _scheduleStatus.Text = "Off – sync only runs when you click Sync now."; return; }
            var s = LoadSettingsFile();
            var label = Scheduler.Choices.FirstOrDefault(c => c.Key == s.Schedule.Split('@')[0])?.Label ?? "On";
            var next = Scheduler.NextRun();
            _scheduleStatus.Text = $"On: {label}{(next.Length > 0 ? $" (next: {next})" : "")}";
        }
        catch (Exception ex) { _scheduleStatus.Text = "Couldn't read the schedule: " + ex.Message; }
    }

    SyncPair? Selected() => _pairs.SelectedItems.Count > 0 ? _pairs.SelectedItems[0].Tag as SyncPair : null;

    // ---------- actions ----------

    async Task SignInAsync()
    {
        if (_clientId.Text.Trim() == "" || _clientSecret.Text.Trim() == "" || _redirect.Text.Trim() == "")
        {
            Error("Enter the Client ID, Client secret and Redirect URI from your Procore developer app first.");
            return;
        }
        SaveConnection();
        var settings = LoadSettingsFile();
        using var http = ProcoreClient.CreateHttpClient();
        var oauth = _runner.CreateOAuth(settings, http);
        var state = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var url = oauth.AuthorizeUrl(state);

        _signIn.Enabled = false;
        try
        {
            string code;
            if (BrowserSignIn.UsesLocalhost(settings.RedirectUri))
            {
                _signedIn.Text = "Finish signing in in your browser…";
                using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                code = await BrowserSignIn.GetCodeViaLocalhostAsync(url, settings.RedirectUri, state, cts.Token);
            }
            else
            {
                BrowserSignIn.OpenUrl(url);
                code = Microsoft.VisualBasic.Interaction.InputBox(
                    "Sign in to Procore in the browser window that just opened.\n\nThen copy the authorization code Procore shows you and paste it here:",
                    "Procore Sync – sign in").Trim();
                if (code.Length == 0) { RefreshSignedIn(LoadSettingsFile()); return; }
            }

            var tokens = await oauth.ExchangeCodeAsync(code);
            Mutate(s => s.TokensProtected = _protector.Protect(TokenStore.Serialize(tokens)));
            var api = _runner.CreateClient(LoadSettingsFile(), http);
            var me = await api.GetMeAsync();
            Mutate(s => s.SignedInAs = me);
            Log($"Signed in to Procore as {me}.");
        }
        catch (OperationCanceledException) { Error("Sign-in timed out. Try again."); }
        catch (System.Net.HttpListenerException ex)
        {
            Error($"Couldn't listen on {settings.RedirectUri} ({ex.Message}). Pick another port in the Redirect URI, and use the same one in your Procore app.");
        }
        catch (Exception ex) { Error(ex.Message); }
        finally
        {
            _signIn.Enabled = true;
            RefreshSignedIn(LoadSettingsFile());
        }
    }

    async Task AddPairAsync()
    {
        var settings = LoadSettingsFile();
        if (string.IsNullOrEmpty(settings.TokensProtected)) { Error("Sign in to Procore first."); return; }
        using var http = ProcoreClient.CreateHttpClient();
        ProcoreClient api;
        try { api = _runner.CreateClient(settings, http); }
        catch (Exception ex) { Error(ex.Message); return; }

        using var dlg = new AddPairForm(api);
        if (dlg.ShowDialog(this) != DialogResult.OK || dlg.Result == null) return;
        var pair = dlg.Result;
        if (LoadSettingsFile().Pairs.Any(p => string.Equals(Path.GetFullPath(p.LocalPath), Path.GetFullPath(pair.LocalPath), StringComparison.OrdinalIgnoreCase)))
        {
            Error("Another sync already uses that local folder. Choose a different one.");
            return;
        }
        Mutate(s => s.Pairs.Add(pair));
        RefreshPairs();
        Log($"Added {pair.ProjectName} / {pair.ProcoreDisplay} → {pair.LocalPath}");
        if (MessageBox.Show(this, "Download it now?", "Procore Sync", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            await SyncNowAsync(pair.Id);
    }

    void RemovePair()
    {
        if (Selected() is not { } p) return;
        if (MessageBox.Show(this,
                $"Stop syncing {p.ProjectName} / {p.ProcoreDisplay}?\n\nFiles already downloaded to {p.LocalPath} are kept.",
                "Procore Sync", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        Mutate(s => s.Pairs.RemoveAll(x => x.Id == p.Id));
        try { File.Delete(_runner.ManifestPath(p)); } catch { }
        RefreshPairs();
    }

    void TurnOnSchedule()
    {
        if (LoadSettingsFile().Pairs.Count == 0) { Error("Add a folder to sync first."); return; }
        if (_schedule.SelectedItem is not Scheduler.Choice c) return;
        try
        {
            var at = _dailyAt.Value.TimeOfDay;
            Scheduler.Set(c.Key, new TimeSpan(at.Hours, at.Minutes, 0));
            Mutate(s => s.Schedule = c.Key == "d1" ? $"d1@{at:hh\\:mm}" : c.Key);
            Log($"Automatic sync turned on: {c.Label}{(c.Key == "d1" ? $" at {at:hh\\:mm}" : "")}. It runs while you're signed in to Windows.");
        }
        catch (Exception ex) { Error(ex.Message); }
        RefreshSchedule();
    }

    async Task SyncNowAsync(string? onlyPairId = null)
    {
        _cts = new CancellationTokenSource();
        _syncNow.Enabled = _add.Enabled = _remove.Enabled = false;
        _cancel.Enabled = true;
        try
        {
            var ok = await Task.Run(() => _runner.RunAsync(line => BeginInvoke(() => AppendLog(line)), onlyPairId, _cts.Token));
            if (!ok) AppendLog("Finished with errors – see above.");
        }
        catch (OperationCanceledException) { AppendLog("Stopped."); }
        catch (Exception ex) { AppendLog("ERROR " + ex.Message); }
        finally
        {
            _cts.Dispose();
            _cts = null;
            _syncNow.Enabled = _add.Enabled = _remove.Enabled = true;
            _cancel.Enabled = false;
            RefreshPairs();
        }
    }

    void Log(string msg) => AppendLog($"{DateTime.Now:HH:mm:ss} {msg}");

    void AppendLog(string line)
    {
        if (_log.TextLength > 500_000) _log.Text = _log.Text[^200_000..];
        _log.AppendText(line + Environment.NewLine);
    }

    void Error(string msg) => MessageBox.Show(this, msg, "Procore Sync", MessageBoxButtons.OK, MessageBoxIcon.Warning);

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_cts != null &&
            MessageBox.Show(this, "A sync is running. Stop it and close?", "Procore Sync", MessageBoxButtons.YesNo) != DialogResult.Yes)
        {
            e.Cancel = true;
            return;
        }
        _cts?.Cancel();
        base.OnFormClosing(e);
    }
}
