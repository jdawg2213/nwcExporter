using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace NwcExporter
{
    /// <summary>View picker: search box, checked list of 3D views, output folder and options.</summary>
    internal class ExportForm : Form
    {
        private readonly List<string> _allViews;
        private readonly HashSet<string> _checked;
        private bool _suppressCheckEvents;

        private readonly TextBox _search = new TextBox();
        private readonly CheckedListBox _list = new CheckedListBox();
        private readonly Label _count = new Label();
        private readonly TextBox _folder = new TextBox();
        private readonly CheckBox _links = new CheckBox();
        private readonly CheckBox _shared = new CheckBox();

        public ExportSettings Settings { get; private set; }

        public ExportForm(List<string> viewNames, ExportSettings current, string projectTitle)
        {
            _allViews = viewNames;
            _checked = new HashSet<string>(current.ViewNames.Where(viewNames.Contains), StringComparer.Ordinal);

            Text = "Export NWC – " + projectTitle;
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(520, 620);
            MinimumSize = new Size(420, 480);
            Font = new Font("Segoe UI", 9f);
            MinimizeBox = false;
            ShowInTaskbar = false;

            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(10),
                ColumnCount = 1,
                RowCount = 7
            };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // search
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));  // list
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // select all / none
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // folder label
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // folder row
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // options
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // buttons
            Controls.Add(layout);

            // Search
            _search.Dock = DockStyle.Fill;
            SetCue(_search, "Filter views…");
            _search.TextChanged += (s, e) => RefreshList();
            layout.Controls.Add(_search);

            // View list
            _list.Dock = DockStyle.Fill;
            _list.CheckOnClick = true;
            _list.IntegralHeight = false;
            _list.ItemCheck += OnItemCheck;
            layout.Controls.Add(_list);

            // Select all / none + count
            var selectRow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false };
            var all = new Button { Text = "Select shown", AutoSize = true };
            var none = new Button { Text = "Clear shown", AutoSize = true };
            all.Click += (s, e) => SetShown(true);
            none.Click += (s, e) => SetShown(false);
            _count.AutoSize = true;
            _count.Padding = new Padding(8, 7, 0, 0);
            selectRow.Controls.AddRange(new Control[] { all, none, _count });
            layout.Controls.Add(selectRow);

            // Folder
            layout.Controls.Add(new Label { Text = "Export folder (point this at the project's folder in the Autodesk Docs drive to upload with Desktop Connector):", AutoSize = true, Padding = new Padding(0, 8, 0, 2) });
            var folderRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoSize = true };
            folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _folder.Dock = DockStyle.Fill;
            _folder.Text = current.Folder;
            var browse = new Button { Text = "Browse…", AutoSize = true };
            browse.Click += OnBrowse;
            folderRow.Controls.Add(_folder, 0, 0);
            folderRow.Controls.Add(browse, 1, 0);
            layout.Controls.Add(folderRow);

            // Options
            var optionsRow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(0, 6, 0, 0) };
            _shared.Text = "Shared coordinates";
            _shared.AutoSize = true;
            _shared.Checked = current.SharedCoordinates;
            _links.Text = "Include linked models";
            _links.AutoSize = true;
            _links.Checked = current.IncludeLinks;
            optionsRow.Controls.AddRange(new Control[] { _shared, _links });
            layout.Controls.Add(optionsRow);

            // OK / Cancel
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 8, 0, 0) };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
            var export = new Button { Text = "Export", AutoSize = true };
            export.Click += OnExport;
            buttons.Controls.AddRange(new Control[] { cancel, export });
            layout.Controls.Add(buttons);

            AcceptButton = export;
            CancelButton = cancel;

            RefreshList();
        }

        private IEnumerable<string> ShownViews()
        {
            string filter = _search.Text.Trim();
            return filter.Length == 0
                ? _allViews
                : _allViews.Where(v => v.IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) >= 0);
        }

        private void RefreshList()
        {
            _suppressCheckEvents = true;
            _list.BeginUpdate();
            _list.Items.Clear();
            foreach (string v in ShownViews())
                _list.Items.Add(v, _checked.Contains(v));
            _list.EndUpdate();
            _suppressCheckEvents = false;
            UpdateCount();
        }

        private void OnItemCheck(object sender, ItemCheckEventArgs e)
        {
            if (_suppressCheckEvents) return;
            string name = (string)_list.Items[e.Index];
            if (e.NewValue == CheckState.Checked) _checked.Add(name);
            else _checked.Remove(name);
            BeginInvoke((Action)UpdateCount);
        }

        private void SetShown(bool check)
        {
            foreach (string v in ShownViews())
            {
                if (check) _checked.Add(v);
                else _checked.Remove(v);
            }
            RefreshList();
        }

        private void UpdateCount() => _count.Text = $"{_checked.Count} of {_allViews.Count} selected";

        private void OnBrowse(object sender, EventArgs e)
        {
            using (var dlg = new FolderBrowserDialog { Description = "Choose where to save the NWC files", SelectedPath = _folder.Text, ShowNewFolderButton = true })
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                    _folder.Text = dlg.SelectedPath;
            }
        }

        private void OnExport(object sender, EventArgs e)
        {
            if (_checked.Count == 0)
            {
                MessageBox.Show(this, "Select at least one 3D view.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            string folder = _folder.Text.Trim();
            bool folderOk;
            try { folderOk = folder.Length > 0 && System.IO.Path.IsPathRooted(folder); }
            catch (ArgumentException) { folderOk = false; }
            if (!folderOk)
            {
                MessageBox.Show(this, "Choose a full folder path to export to.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            Settings = new ExportSettings
            {
                Folder = folder,
                IncludeLinks = _links.Checked,
                SharedCoordinates = _shared.Checked,
                ViewNames = new HashSet<string>(_checked, StringComparer.Ordinal)
            };
            DialogResult = DialogResult.OK;
            Close();
        }

        // Grey placeholder text in the search box (Win32 EM_SETCUEBANNER).
        private static void SetCue(TextBox box, string cue)
        {
            box.HandleCreated += (s, e) => SendMessage(box.Handle, 0x1501, (IntPtr)1, cue);
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);
    }
}
