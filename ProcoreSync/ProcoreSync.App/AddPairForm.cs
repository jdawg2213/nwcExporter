namespace ProcoreSync.App;

/// <summary>Pick company → project → Procore folder → local folder.</summary>
sealed class AddPairForm : Form
{
    readonly ProcoreClient _api;
    readonly ComboBox _company = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 420 };
    readonly ComboBox _project = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 420 };
    readonly TreeView _tree = new() { Dock = DockStyle.Fill, HideSelection = false };
    readonly TextBox _local = new() { Width = 420 };
    readonly Button _browse = new() { Text = "Browse…", AutoSize = true };
    readonly Button _ok = new() { Text = "Add", DialogResult = DialogResult.None, AutoSize = true };
    readonly Button _cancelBtn = new() { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
    readonly Label _status = new() { AutoSize = true, ForeColor = SystemColors.GrayText };

    public SyncPair? Result { get; private set; }

    sealed record Item(long Id, string Name) { public override string ToString() => Name; }
    const string Placeholder = "\u0001loading";

    public AddPairForm(ProcoreClient api)
    {
        _api = api;
        Text = "Add a folder to sync";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(640, 620);
        MinimumSize = new Size(560, 480);
        Font = SystemFonts.MessageBoxFont!;
        AcceptButton = _ok;
        CancelButton = _cancelBtn;

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(10) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 6; i++) grid.RowStyles.Add(new RowStyle(i == 2 ? SizeType.Percent : SizeType.AutoSize, 100));

        Label L(string t) => new() { Text = t, AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Top, Padding = new Padding(0, 6, 6, 0) };
        grid.Controls.Add(L("Company"), 0, 0); grid.Controls.Add(_company, 1, 0);
        grid.Controls.Add(L("Project"), 0, 1); grid.Controls.Add(_project, 1, 1);
        grid.Controls.Add(L("Procore folder"), 0, 2); grid.Controls.Add(_tree, 1, 2);
        var localRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        localRow.Controls.Add(_local); localRow.Controls.Add(_browse);
        grid.Controls.Add(L("Save to"), 0, 3); grid.Controls.Add(localRow, 1, 3);
        grid.Controls.Add(_status, 1, 4);
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill };
        buttons.Controls.Add(_cancelBtn); buttons.Controls.Add(_ok);
        grid.Controls.Add(buttons, 1, 5);
        Controls.Add(grid);

        Shown += async (_, _) => await LoadCompaniesAsync();
        _company.SelectedIndexChanged += async (_, _) => await LoadProjectsAsync();
        _project.SelectedIndexChanged += async (_, _) => await LoadRootAsync();
        _tree.BeforeExpand += async (_, e) => await ExpandAsync(e.Node!);
        _browse.Click += (_, _) =>
        {
            using var fb = new FolderBrowserDialog { Description = "Where should the Procore files go?", UseDescriptionForTitle = true, SelectedPath = _local.Text };
            if (fb.ShowDialog(this) == DialogResult.OK) _local.Text = fb.SelectedPath;
        };
        _ok.Click += (_, _) => Accept();
    }

    async Task Busy(string what, Func<Task> work)
    {
        _status.Text = what;
        UseWaitCursor = true;
        try { await work(); _status.Text = ""; }
        catch (Exception ex) { _status.Text = ""; MessageBox.Show(this, ex.Message, "Procore Sync", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        finally { UseWaitCursor = false; }
    }

    Task LoadCompaniesAsync() => Busy("Loading companies…", async () =>
    {
        var companies = await _api.GetCompaniesAsync();
        _company.Items.Clear();
        foreach (var c in companies) _company.Items.Add(new Item(c.Id, c.Name));
        if (_company.Items.Count > 0) _company.SelectedIndex = 0;
        else _status.Text = "Your Procore login can't see any companies.";
    });

    Task LoadProjectsAsync() => Busy("Loading projects…", async () =>
    {
        _project.Items.Clear();
        _tree.Nodes.Clear();
        if (_company.SelectedItem is not Item c) return;
        foreach (var p in await _api.GetProjectsAsync(c.Id))
            _project.Items.Add(new Item(p.Id, string.IsNullOrEmpty(p.ProjectNumber) ? p.Name : $"{p.ProjectNumber} – {p.Name}"));
        if (_project.Items.Count > 0) _project.SelectedIndex = 0;
    });

    Task LoadRootAsync() => Busy("Loading folders…", async () =>
    {
        _tree.Nodes.Clear();
        if (_company.SelectedItem is not Item c || _project.SelectedItem is not Item p) return;
        var root = await _api.GetFolderAsync(c.Id, p.Id, null);
        var node = new TreeNode("All documents") { Tag = (long?)null };
        AddChildren(node, root);
        _tree.Nodes.Add(node);
        node.Expand();
        _tree.SelectedNode = node;

        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        _local.Text = Path.Combine(docs, "Procore", FileUtil.SanitizeName(p.Name));
    });

    static void AddChildren(TreeNode parent, RemoteFolder folder)
    {
        parent.Nodes.Clear();
        foreach (var f in folder.Folders.OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var n = new TreeNode(f.Name) { Tag = (long?)f.Id };
            if (f.HasChildren) n.Nodes.Add(new TreeNode(Placeholder));
            parent.Nodes.Add(n);
        }
    }

    async Task ExpandAsync(TreeNode node)
    {
        if (node.Nodes.Count != 1 || node.Nodes[0].Text != Placeholder) return;
        if (_company.SelectedItem is not Item c || _project.SelectedItem is not Item p || node.Tag is not long id) return;
        await Busy("Loading folders…", async () =>
        {
            var folder = await _api.GetFolderAsync(c.Id, p.Id, id);
            _tree.BeginUpdate();
            AddChildren(node, folder);
            _tree.EndUpdate();
        });
    }

    void Accept()
    {
        if (_company.SelectedItem is not Item c || _project.SelectedItem is not Item p)
        {
            MessageBox.Show(this, "Choose a company and project.", Text); return;
        }
        var node = _tree.SelectedNode;
        var local = _local.Text.Trim();
        if (local.Length == 0 || !Path.IsPathFullyQualified(local))
        {
            MessageBox.Show(this, "Choose a folder on this computer to save the files in.", Text); return;
        }

        var parts = new List<string>();
        for (var n = node; n != null && n.Tag is long; n = n.Parent) parts.Insert(0, n.Text);

        Result = new SyncPair
        {
            CompanyId = c.Id,
            CompanyName = c.Name,
            ProjectId = p.Id,
            ProjectName = p.Name,
            FolderId = node?.Tag as long?,
            FolderPath = string.Join("/", parts),
            LocalPath = local,
        };
        DialogResult = DialogResult.OK;
        Close();
    }
}
