using System;
using System.Drawing;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--inspect")
        {
            var inspection = new Thread(delegate()
            {
                var views = ConversationView.ReadAll();
                File.WriteAllLines(args[1], views.Select(view => String.Format(
                    "Chat={0}; title={1}; sidebar={2}; quota={3}; question={4}; composer={5}",
                    view.Id, view.Title, view.Links.Count, view.ErrorKey != null,
                    view.QuestionCard || view.TextQuestionKey != null, view.ComposerIdentified)));
            });
            inspection.Start();
            inspection.Join();
            return;
        }
        bool firstInstance;
        using (var mutex = new Mutex(true, @"Local\AntigravityResume.Monitor", out firstInstance))
        {
            if (!firstInstance)
                return;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                Application.Run(new MonitorForm(args.Length == 2 && args[0] == "--state-dir"
                    ? Path.GetFullPath(args[1]) : PreferenceStore.DefaultFolder));
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Antigravity Resume", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}

internal sealed class MonitorForm : Form
{
    private static readonly Color Ink = Color.FromArgb(232, 241, 252);
    private static readonly Color Secondary = Color.FromArgb(160, 177, 198);
    private static readonly Color Surface = Color.FromArgb(23, 36, 53);
    private static readonly Color Background = Color.FromArgb(13, 23, 36);
    private static readonly Color Accent = Color.FromArgb(104, 221, 193);
    private readonly MonitorEngine engine;
    private readonly DataGridView grid = new DataGridView();
    private readonly TextBox search = new TextBox();
    private readonly Label connection = new Label(), details = new Label();
    private readonly Label quotaClock = new Label();
    private readonly Button toggle;
    private readonly NotifyIcon tray;
    private readonly System.Windows.Forms.Timer clock;
    private ChatRow[] rows;
    private DateTimeOffset nextCheck;
    private DateTimeOffset? quotaReset;
    private readonly string stateFolder;
    private bool checking, rendering, exiting, pollSoon;

    internal MonitorForm(string stateFolder)
    {
        this.stateFolder = stateFolder;
        engine = new MonitorEngine(stateFolder);
        quotaReset = engine.QuotaReset;
        rows = engine.Rows();
        Text = "Antigravity Resume";
        ClientSize = new Size(800, 565);
        MinimumSize = new Size(660, 430);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Background;
        ForeColor = Ink;
        Icon = SystemIcons.Application;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 10);

        var layout = new TableLayoutPanel {
            ColumnCount = 1, RowCount = 5, Dock = DockStyle.Fill, Padding = new Padding(22, 16, 22, 14)
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 94));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 43));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        Controls.Add(layout);

        var header = new Panel { Dock = DockStyle.Fill };
        var title = new Label { Text = "Antigravity Resume", Font = new Font("Segoe UI", 24, FontStyle.Bold),
            ForeColor = Ink, Dock = DockStyle.Top, Height = 43 };
        header.Controls.Add(title);
        connection.Dock = DockStyle.Bottom;
        connection.Height = 22;
        connection.ForeColor = Accent;
        connection.Text = "Discovering chats…";
        header.Controls.Add(connection);
        quotaClock.Height = 27;
        quotaClock.Location = new Point(1, 44);
        quotaClock.Width = 680;
        quotaClock.Font = new Font("Segoe UI", 13, FontStyle.Bold);
        quotaClock.ForeColor = Ink;
        header.Controls.Add(quotaClock);
        layout.Controls.Add(header, 0, 0);

        var filters = new TableLayoutPanel { ColumnCount = 2, Dock = DockStyle.Fill };
        filters.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        filters.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 128));
        search.Dock = DockStyle.Top;
        search.AccessibleName = "Search chats";
        search.BackColor = Surface;
        search.ForeColor = Ink;
        search.BorderStyle = BorderStyle.FixedSingle;
        search.Font = new Font(Font.FontFamily, 13);
        search.Margin = new Padding(0, 6, 10, 0);
        search.TextChanged += delegate { Render(); };
        filters.Controls.Add(search, 0, 0);
        Button refresh = ActionButton("Refresh", false);
        refresh.Dock = DockStyle.Top;
        refresh.Click += delegate { CheckSoon(); };
        filters.Controls.Add(refresh, 1, 0);
        layout.Controls.Add(filters, 0, 1);

        grid.Dock = DockStyle.Fill;
        grid.BackgroundColor = Surface;
        grid.BorderStyle = BorderStyle.None;
        grid.EnableHeadersVisualStyles = false;
        grid.ColumnHeadersHeight = 38;
        grid.RowTemplate.Height = 36;
        grid.GridColor = Background;
        grid.ColumnHeadersDefaultCellStyle.BackColor = Background;
        grid.ColumnHeadersDefaultCellStyle.ForeColor = Secondary;
        grid.DefaultCellStyle.BackColor = Surface;
        grid.DefaultCellStyle.ForeColor = Ink;
        grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(39, 67, 82);
        grid.DefaultCellStyle.SelectionForeColor = Ink;
        grid.AllowUserToAddRows = false;
        grid.AllowUserToDeleteRows = false;
        grid.AllowUserToResizeRows = false;
        grid.RowHeadersVisible = false;
        grid.MultiSelect = false;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.EditMode = DataGridViewEditMode.EditOnEnter;
        grid.AccessibleName = "Antigravity chats";
        grid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "Watch", Width = 62 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Conversation", ReadOnly = true,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, MinimumWidth = 160 });
        grid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "Auto-answer", Width = 109 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Status", Width = 175, ReadOnly = true });
        foreach (DataGridViewColumn column in grid.Columns)
        {
            column.SortMode = DataGridViewColumnSortMode.NotSortable;
            column.HeaderCell.Style.Alignment = column.Index == 1 || column.Index == 3 ?
                DataGridViewContentAlignment.MiddleLeft : DataGridViewContentAlignment.MiddleCenter;
        }
        grid.CurrentCellDirtyStateChanged += delegate
        {
            if (grid.IsCurrentCellDirty) grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        grid.CellValueChanged += SaveSelection;
        grid.SelectionChanged += delegate { ShowDetails(); };
        layout.Controls.Add(grid, 0, 2);

        details.Dock = DockStyle.Fill;
        details.ForeColor = Secondary;
        details.TextAlign = ContentAlignment.MiddleLeft;
        details.AutoEllipsis = true;
        layout.Controls.Add(details, 0, 3);

        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        toggle = ActionButton(engine.Paused ? "Resume monitoring" : "Pause monitoring", true);
        toggle.Click += delegate
        {
            engine.Paused = !engine.Paused;
            toggle.Text = engine.Paused ? "Resume monitoring" : "Pause monitoring";
            CheckSoon();
        };
        Button hide = ActionButton("Hide to tray", false);
        hide.Click += delegate { Hide(); };
        Button remote = ActionButton("Remote Control", false);
        remote.Click += delegate { OpenRemote(); };
        actions.Controls.Add(toggle);
        actions.Controls.Add(hide);
        actions.Controls.Add(remote);
        layout.Controls.Add(actions, 0, 4);

        tray = new NotifyIcon { Text = Text, Icon = Icon, Visible = true };
        var trayMenu = new ContextMenuStrip();
        trayMenu.Items.Add("Show conversations", null, delegate { Show(); WindowState = FormWindowState.Normal; Activate(); });
        trayMenu.Items.Add("Quit", null, delegate { exiting = true; Close(); });
        tray.ContextMenuStrip = trayMenu;
        tray.DoubleClick += delegate { Show(); WindowState = FormWindowState.Normal; Activate(); };
        FormClosing += (sender, e) =>
        {
            if (exiting || e.CloseReason == CloseReason.WindowsShutDown)
            {
                engine.Exiting = true;
                clock.Stop();
                tray.Dispose();
            }
            else
            {
                e.Cancel = true;
                Hide();
            }
        };
        clock = new System.Windows.Forms.Timer { Interval = 500 };
        clock.Tick += delegate { UpdateTimers(); Check(); };
        clock.Start();
        Shown += delegate { Render(); Check(); };
    }

    private static Button ActionButton(string text, bool main)
    {
        var button = new Button { Text = text, Width = 128, Height = 35, FlatStyle = FlatStyle.Flat,
            BackColor = main ? Accent : Surface, ForeColor = main ? Background : Ink, Cursor = Cursors.Hand };
        button.FlatAppearance.BorderSize = 0;
        return button;
    }

    private void SaveSelection(object sender, DataGridViewCellEventArgs e)
    {
        if (rendering || e.RowIndex < 0 || (e.ColumnIndex != 0 && e.ColumnIndex != 2))
            return;
        var gridRow = grid.Rows[e.RowIndex];
        var chat = (ChatRow)gridRow.Tag;
        bool value = Equals(gridRow.Cells[e.ColumnIndex].Value, true);
        if (e.ColumnIndex == 0)
        {
            chat.Watched = value;
            gridRow.Cells[2].ReadOnly = !value;
            engine.Configure(chat.Id, chat.Title, value, null);
        }
        else
        {
            chat.AutoAnswer = value;
            engine.Configure(chat.Id, chat.Title, null, value);
        }
        CheckSoon();
    }

    private void CheckSoon()
    {
        pollSoon = true;
        nextCheck = DateTimeOffset.MinValue;
        Check();
    }

    private void Check()
    {
        if (checking || exiting || DateTimeOffset.UtcNow < nextCheck)
            return;
        checking = true;
        pollSoon = false;
        Task.Run(new Action(delegate
        {
            ChatRow[] snapshot;
            DateTimeOffset? observedReset = null;
            string error = null;
            try { snapshot = engine.Check(); observedReset = engine.QuotaReset; }
            catch (Exception ex)
            {
                snapshot = null;
                error = ex is UnauthorizedAccessException || ex is IOException
                    ? "Could not read or save settings" : "Antigravity check failed. Retrying…";
            }
            if (IsDisposed || !IsHandleCreated)
                return;
            BeginInvoke(new Action(delegate
            {
                checking = false;
                nextCheck = pollSoon ? DateTimeOffset.MinValue : DateTimeOffset.UtcNow.AddSeconds(5);
                if (snapshot != null && !pollSoon)
                {
                    rows = snapshot;
                    quotaReset = observedReset;
                    Render();
                }
                if (error != null) connection.Text = error;
            }));
        }));
    }

    private void Render()
    {
        string term = search.Text.Trim();
        var visible = rows.Where(chat => String.IsNullOrEmpty(term) ||
            (chat.Title ?? "").IndexOf(term, StringComparison.CurrentCultureIgnoreCase) >= 0).ToArray();
        var previous = grid.Rows.Cast<DataGridViewRow>().Select(row => ((ChatRow)row.Tag).Id);
        string selectedId = grid.CurrentRow == null ? null : ((ChatRow)grid.CurrentRow.Tag).Id;
        rendering = true;
        try
        {
            if (!previous.SequenceEqual(visible.Select(chat => chat.Id)))
            {
                int previousScroll = grid.FirstDisplayedScrollingRowIndex;
                grid.Rows.Clear();
                foreach (ChatRow item in visible)
                    grid.Rows[grid.Rows.Add(item.Watched, item.Title, item.AutoAnswer, item.Status)].Tag = item;
                var selected = grid.Rows.Cast<DataGridViewRow>().FirstOrDefault(row => ((ChatRow)row.Tag).Id == selectedId);
                if (selected != null) grid.CurrentCell = selected.Cells[1];
                if (previousScroll >= 0 && previousScroll < grid.Rows.Count)
                    grid.FirstDisplayedScrollingRowIndex = previousScroll;
            }
            for (int i = 0; i < visible.Length; i++)
            {
                var row = grid.Rows[i];
                row.Tag = visible[i];
                row.Cells[0].Value = visible[i].Watched;
                row.Cells[1].Value = visible[i].Title;
                row.Cells[2].Value = visible[i].AutoAnswer;
                row.Cells[2].ReadOnly = !visible[i].Watched;
                row.Cells[3].Value = visible[i].Status;
            }
        }
        finally { rendering = false; }
        connection.Text = engine.Paused ? "Monitoring paused" : engine.Connected
            ? String.Format("{0} watched · {1} available", rows.Count(chat => chat.Watched), rows.Length)
            : "Open Antigravity to discover conversations";
        ShowDetails();
        UpdateTimers();
    }

    private void UpdateTimers()
    {
        long remaining = quotaReset.HasValue ? Math.Max(0, (long)Math.Ceiling(
            (quotaReset.Value - DateTimeOffset.UtcNow).TotalSeconds)) : -1;
        string value = remaining < 0 ? "Shared quota reset   —" : String.Format(CultureInfo.InvariantCulture,
            "Shared quota reset   {0:00}:{1:00}:{2:00}", remaining / 3600, remaining / 60 % 60, remaining % 60);
        if (quotaClock.Text != value)
            quotaClock.Text = value;
    }

    private void ShowDetails()
    {
        details.Text = quotaReset.HasValue
            ? "Antigravity quota resets at " + quotaReset.Value.ToLocalTime().ToString("yyyy/MM/dd  HH:mm:ss")
            : "Choose which chats to watch and which can auto-answer.";
    }

    private void OpenRemote()
    {
        string path = Path.Combine(stateFolder, "bridge", "dashboard.url");
        Uri address;
        if (File.Exists(path) && Uri.TryCreate(File.ReadAllText(path).Trim(), UriKind.Absolute, out address) &&
            address.IsLoopback && address.Scheme == "http" && address.AbsolutePath == "/")
        {
            Process.Start(new ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true });
            return;
        }
        MessageBox.Show("Start the Remote Control service from the remote folder with npm start, then open its dashboard.",
            "Remote Control", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }
}
