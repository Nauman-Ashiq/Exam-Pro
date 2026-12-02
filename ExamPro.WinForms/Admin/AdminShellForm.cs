using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using ExamPro.WinForms.Ui;

namespace ExamPro.WinForms.Admin;

/// <summary>Sign-in → console loop. Returns when the administrator signs out or cancels.</summary>
public static class AdminLauncher
{
    public static void Run(IWin32Window? owner)
    {
        while (true)
        {
            AdminLoginResult? session;
            using (var login = new FormLogin())
            {
                if (login.ShowDialog(owner) != DialogResult.OK || login.Session == null) return;
                session = login.Session;
            }

            ApiClient.AdminToken = session.Token;
            DialogResult result;
            try
            {
                using var shell = new AdminShellForm(session);
                result = shell.ShowDialog(owner);
            }
            finally
            {
                ApiClient.AdminToken = null;
            }

            // Retry = the sign-in expired: show the sign-in screen again. Anything else ends the console.
            if (result != DialogResult.Retry) return;
        }
    }
}

/// <summary>Administration console: dark sidebar navigation, page header and a status bar.</summary>
public sealed class AdminShellForm : Form
{
    private readonly AdminLoginResult session;
    private readonly Panel contentHost;
    private readonly Label lblPageTitle;
    private readonly Label lblPageSubtitle;
    private readonly ThemedButton btnRefresh;
    private readonly Label lblStatusLeft;
    private readonly Label lblStatusRight;
    private readonly List<(SidebarButton Button, Func<AdminPage> Factory)> navigation = new();
    private readonly Dictionary<SidebarButton, AdminPage> pages = new();
    private AdminPage? currentPage;
    private bool signingOut;
    private readonly ContentTransition pageTransition;

    public AdminShellForm(AdminLoginResult session)
    {
        this.session = session;
        Theme.ApplyWindowDefaults(this);
        Text = $"{Brand.AppName} - Administration";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = Theme.S(new Size(1100, 680));
        Size = Theme.S(new Size(1320, 820));
        WindowState = FormWindowState.Maximized;
        KeyPreview = true;
        DoubleBuffered = true;
        WindowFader.FadeInOnShow(this, 220);

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Theme.S(244)));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        // ---------------- Main area
        var main = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = new Padding(0), BackColor = Theme.Background };
        main.RowStyles.Add(new RowStyle(SizeType.Absolute, Theme.S(88)));
        main.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        main.RowStyles.Add(new RowStyle(SizeType.Absolute, Theme.S(30)));

        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = new Padding(0), Padding = Theme.S(32, 18, 32, 8), BackColor = Theme.Background };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var titles = UiFactory.Stack();
        lblPageTitle = titles.AddRow(UiFactory.Label("", Theme.H1, Theme.Text));
        lblPageSubtitle = titles.AddRow(UiFactory.Label("", Theme.Body, Theme.TextMuted));
        header.Controls.Add(titles, 0, 0);
        btnRefresh = new ThemedButton("Refresh", ButtonVariant.Secondary) { IconGlyph = Icons.Refresh, Anchor = AnchorStyles.Right | AnchorStyles.Top, Margin = new Padding(0, Theme.S(6), 0, 0) };
        btnRefresh.Size = btnRefresh.GetPreferredSize(Size.Empty);
        btnRefresh.Click += (_, _) => AsyncUi.Run(this, () => currentPage?.ReloadAsync() ?? Task.CompletedTask);
        header.Controls.Add(btnRefresh, 1, 0);
        main.Controls.Add(header, 0, 0);

        contentHost = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0), Padding = Theme.S(32, 8, 32, 24), BackColor = Theme.Background };
        main.Controls.Add(contentHost, 0, 1);
        pageTransition = new ContentTransition(contentHost);

        var status = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = new Padding(0), Padding = Theme.S(16, 0, 16, 0), BackColor = Theme.Surface };
        status.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        status.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        status.Paint += (_, e) => { using var pen = new Pen(Theme.Border); e.Graphics.DrawLine(pen, 0, 0, status.Width, 0); };
        lblStatusLeft = UiFactory.Label($"● Connected to {ApiClient.BaseUrl}", Theme.Small, Theme.TextMuted);
        lblStatusLeft.Anchor = AnchorStyles.Left;
        lblStatusRight = UiFactory.Label("", Theme.Small, Theme.TextMuted);
        lblStatusRight.Anchor = AnchorStyles.Right;
        status.Controls.Add(lblStatusLeft, 0, 0);
        status.Controls.Add(lblStatusRight, 1, 0);
        main.Controls.Add(status, 0, 2);

        root.Controls.Add(BuildSidebar(), 0, 0);
        root.Controls.Add(main, 1, 0);
        Controls.Add(root);

        ApiClient.AdminSessionExpired += OnSessionExpired;
        Shown += (_, _) => Navigate(navigation[0].Button);
    }

    private Control BuildSidebar()
    {
        var sidebar = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Sidebar, Margin = new Padding(0), Padding = new Padding(0, Theme.S(20), 0, Theme.S(16)) };

        // Bottom: signed-in user
        var user = new TableLayoutPanel { Dock = DockStyle.Bottom, ColumnCount = 2, AutoSize = true, BackColor = Theme.Sidebar, Padding = Theme.S(20, 12, 16, 0) };
        user.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        user.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var avatar = new Avatar(36) { Text = session.Username, Fill = Theme.SidebarActive, Margin = new Padding(0, 0, Theme.S(10), 0) };
        user.Controls.Add(avatar, 0, 0);
        var userText = UiFactory.Stack();
        userText.AddRow(new Label { Text = session.Username, Font = Theme.BodyStrong, ForeColor = Color.White, AutoSize = true, Margin = new Padding(0), UseMnemonic = false });
        userText.AddRow(new Label { Text = "Administrator", Font = Theme.Small, ForeColor = Theme.SidebarMuted, AutoSize = true, Margin = new Padding(0) });
        user.Controls.Add(userText, 1, 0);

        var actions = UiFactory.Row();
        actions.Margin = new Padding(0, Theme.S(12), 0, 0);
        var changePassword = SidebarLink("Change password", () =>
        {
            using var dialog = new ChangePasswordDialog();
            if (dialog.ShowDialog(this) == DialogResult.OK)
                Dialogs.Info(this, "Your password has been changed.");
        });
        var signOut = SidebarLink("Sign out", () => AsyncUi.Run(this, SignOutAsync));
        signOut.Margin = new Padding(Theme.S(14), 0, 0, 0);
        actions.Controls.Add(changePassword);
        actions.Controls.Add(signOut);
        user.Controls.Add(actions, 0, 1);
        user.SetColumnSpan(actions, 2);

        var divider = new Panel { Dock = DockStyle.Bottom, Height = 1, BackColor = Theme.SidebarHover };

        // Navigation (Dock=Top items stack in reverse order of adding)
        var nav = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Sidebar };
        var items = new (string Text, string Glyph, Func<AdminPage> Factory)[]
        {
            ("Dashboard", Icons.Home, () => new DashboardPage()),
            ("Students", Icons.People, () => new StudentsPage()),
            ("Question bank", Icons.Library, () => new QuestionsPage()),
            ("Exams", Icons.Exam, () => new ExamsPage()),
            ("Results", Icons.Chart, () => new ResultsPage()),
            ("Audit log", Icons.History, () => new AuditPage()),
            ("Administrators", Icons.Shield, () => new AdminsPage()),
        };

        var section = new Label { Text = "MENU", Font = Theme.Caption, ForeColor = Theme.SidebarMuted, Dock = DockStyle.Top, Height = Theme.S(30), Padding = Theme.S(24, 8, 0, 0) };
        for (int i = items.Length - 1; i >= 0; i--)
        {
            var (text, glyph, factory) = items[i];
            var button = new SidebarButton(text, glyph);
            button.Click += (_, _) => Navigate(button);
            nav.Controls.Add(button);
            navigation.Insert(0, (button, factory));
        }
        nav.Controls.Add(section);

        var brand = new FlowLayoutPanel { Dock = DockStyle.Top, Height = Theme.S(68), BackColor = Theme.Sidebar, Padding = Theme.S(20, 0, 0, 0), WrapContents = false };
        brand.Controls.Add(new LogoMark(42) { Margin = new Padding(0, 0, Theme.S(10), 0) });
        var brandText = UiFactory.Stack();
        brandText.AddRow(new Label { Text = Brand.AppName, Font = Theme.H3, ForeColor = Color.White, AutoSize = true, Margin = new Padding(0) });
        brandText.AddRow(new Label { Text = "Admin console", Font = Theme.Small, ForeColor = Theme.SidebarMuted, AutoSize = true, Margin = new Padding(0) });
        brandText.Margin = new Padding(0, Theme.S(3), 0, 0);
        brand.Controls.Add(brandText);

        // Institution row, just above the signed-in user.
        var university = new TableLayoutPanel { Dock = DockStyle.Bottom, ColumnCount = 2, RowCount = 1, AutoSize = true, BackColor = Theme.Sidebar, Padding = Theme.S(20, 10, 12, 12) };
        university.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        university.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        university.Controls.Add(new UniversityMark(34) { Margin = new Padding(0, 0, Theme.S(10), 0) }, 0, 0);
        var universityName = new Label { Text = Brand.UniversityName, Font = Theme.Small, ForeColor = Theme.SidebarText, AutoSize = true, MaximumSize = new Size(Theme.S(160), 0), Anchor = AnchorStyles.Left, Margin = new Padding(0), UseMnemonic = false };
        university.Controls.Add(universityName, 1, 0);

        sidebar.Controls.Add(nav);
        sidebar.Controls.Add(brand);
        sidebar.Controls.Add(university);
        sidebar.Controls.Add(divider);
        sidebar.Controls.Add(user);
        return sidebar;
    }

    private static LinkLabel SidebarLink(string text, Action onClick)
    {
        var link = UiFactory.Link(text, onClick);
        link.LinkColor = Theme.SidebarText;
        link.ActiveLinkColor = Color.White;
        link.VisitedLinkColor = Theme.SidebarText;
        link.Font = Theme.Small;
        return link;
    }

    private void Navigate(SidebarButton button)
    {
        int from = currentPage == null ? -1 : navigation.FindIndex(n => pages.TryGetValue(n.Button, out var p) && p == currentPage);
        int to = navigation.FindIndex(n => n.Button == button);
        if (from == to)
        {
            NavigateCore(button);
            return;
        }
        // Pages rise into place: down the menu moves content up, up the menu moves it down.
        pageTransition.Run(() => NavigateCore(button), null, to > from ? 1 : -1, TransitionAxis.Vertical, 18, 230);
    }

    private void NavigateCore(SidebarButton button)
    {
        foreach (var (b, _) in navigation) b.Active = b == button;

        if (!pages.TryGetValue(button, out var page))
        {
            page = navigation.Find(n => n.Button == button).Factory();
            page.Dock = DockStyle.Fill;
            page.StatusChanged += (_, text) => lblStatusRight.Text = text;
            page.OpenPageRequested += (_, name) =>
            {
                var target = navigation.Find(n => n.Button.Text == name).Button;
                if (target != null) Navigate(target);
            };
            pages[button] = page;
            contentHost.Controls.Add(page);
        }

        currentPage = page;
        page.BringToFront();
        foreach (Control c in contentHost.Controls) c.Visible = c == page;
        lblPageTitle.Text = page.Title;
        lblPageSubtitle.Text = page.Subtitle;

        // Data is (re)loaded every time a page is opened so it is never stale.
        AsyncUi.Run(this, page.ReloadAsync);
    }

    private async Task SignOutAsync()
    {
        if (!Dialogs.Confirm(this, "Sign out of the administration console?", "Sign out")) return;
        signingOut = true;
        try
        {
            await ApiClient.PostNoResult("api/admin/logout", null);
        }
        catch (ApiException)
        {
            // Token already invalid or server unreachable: signing out locally is enough.
        }
        DialogResult = DialogResult.OK;
        Close();
    }

    private void OnSessionExpired(object? sender, EventArgs e)
    {
        if (signingOut || IsDisposed) return;
        signingOut = true;
        BeginInvoke(() =>
        {
            Dialogs.Warning(this, "Your sign-in has expired. Please sign in again.", "Signed out");
            DialogResult = DialogResult.Retry;
            Close();
        });
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.F5)
        {
            btnRefresh.PerformClick();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        ApiClient.AdminSessionExpired -= OnSessionExpired;
        base.OnFormClosed(e);
    }
}

/// <summary>
/// Base class for console pages: a toolbar row above a white card that holds the page body
/// (usually a grid). Pages load their data in <see cref="LoadAsync"/>.
/// </summary>
public abstract class AdminPage : UserControl
{
    private bool loading;
    protected readonly FlowLayoutPanel Toolbar;      // command buttons
    protected readonly FlowLayoutPanel ToolbarRight; // search and filters (second row)
    protected readonly CardPanel BodyCard;
    protected readonly StatusBanner PageBanner;

    protected AdminPage(string title, string subtitle)
    {
        Title = title;
        Subtitle = subtitle;
        BackColor = Theme.Background;
        Font = Theme.Body;
        Margin = new Padding(0);

        // Rows: commands, filters (hidden when a page has none), banner, body.
        layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Margin = new Padding(0), BackColor = Theme.Background };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        Toolbar = UiFactory.Row();
        Toolbar.Margin = new Padding(0, 0, 0, Theme.S(12));
        layout.Controls.Add(Toolbar, 0, 0);

        ToolbarRight = UiFactory.Row();
        ToolbarRight.Margin = new Padding(0, 0, 0, Theme.S(12));
        ToolbarRight.Visible = false;
        ToolbarRight.ControlAdded += (_, _) => ToolbarRight.Visible = true;
        layout.Controls.Add(ToolbarRight, 0, 1);

        PageBanner = new StatusBanner { Dock = DockStyle.Fill };
        layout.Controls.Add(PageBanner, 0, 2);

        BodyCard = new CardPanel { Dock = DockStyle.Fill, Padding = Theme.S(1, 1, 1, 8), Margin = new Padding(0) };
        layout.Controls.Add(BodyCard, 0, 3);
        Controls.Add(layout);
    }

    private readonly TableLayoutPanel layout;

    /// <summary>Adds a full-width block between the banner and the body card (e.g. dashboard tiles).</summary>
    protected void InsertAboveBody(Control control)
    {
        layout.RowStyles.Insert(3, new RowStyle(SizeType.AutoSize));
        layout.RowCount++;
        layout.SetRow(BodyCard, 4);
        control.Dock = DockStyle.Fill;
        layout.Controls.Add(control, 0, 3);
    }

    public string Title { get; }
    public string Subtitle { get; }

    public event EventHandler<string>? StatusChanged;
    public event EventHandler<string>? OpenPageRequested;

    protected void ReportStatus(string text) => StatusChanged?.Invoke(this, text);
    protected void OpenPage(string name) => OpenPageRequested?.Invoke(this, name);

    public async Task ReloadAsync()
    {
        if (loading) return;
        loading = true;
        UseWaitCursor = true;
        try
        {
            ReportStatus("Loading…");
            await LoadAsync();
            ReportStatus($"Updated {DateTime.Now:HH:mm:ss}");
        }
        catch (ApiException ex)
        {
            ReportStatus("Could not load data");
            PageBanner.Show(ex.Message, BannerKind.Error);
            return;
        }
        finally
        {
            loading = false;
            UseWaitCursor = false;
        }
        if (PageBanner.Visible && PageBanner.Text.Length > 0 && !keepBanner) PageBanner.Clear();
        keepBanner = false;
    }

    private bool keepBanner;

    /// <summary>Shows a message above the page body that survives the next reload.</summary>
    protected void Notify(string message, BannerKind kind)
    {
        keepBanner = true;
        PageBanner.Show(message, kind);
    }

    protected abstract Task LoadAsync();

    protected ThemedButton AddToolbarButton(string text, string glyph, Func<Task> onClick, ButtonVariant variant = ButtonVariant.Secondary)
    {
        var button = new ThemedButton(text, variant) { IconGlyph = glyph };
        button.Size = button.GetPreferredSize(Size.Empty);
        button.Margin = new Padding(0, 0, Theme.S(8), Theme.S(4));
        button.Click += (_, _) => AsyncUi.Run(this, async () =>
        {
            button.Enabled = false;
            try { await onClick(); }
            finally { if (!button.IsDisposed) button.Enabled = true; UpdateCommands(); }
        });
        Toolbar.Controls.Add(button);
        return button;
    }

    protected ThemedTextBox AddSearchBox(string placeholder, Action onChanged, int width = 260)
    {
        var box = new ThemedTextBox { PlaceholderText = placeholder, Width = Theme.S(width), Margin = new Padding(0, 0, Theme.S(10), Theme.S(4)) };
        var debounce = new System.Windows.Forms.Timer { Interval = 250 };
        debounce.Tick += (_, _) => { debounce.Stop(); onChanged(); };
        box.TextChanged += (_, _) => { debounce.Stop(); debounce.Start(); };
        Disposed += (_, _) => debounce.Dispose();
        ToolbarRight.Controls.Add(box);
        return box;
    }

    protected CheckBox AddToggle(string text, Action onChanged)
    {
        var check = new CheckBox
        {
            Text = text,
            AutoSize = true,
            Font = Theme.Small,
            ForeColor = Theme.TextSecondary,
            Margin = new Padding(Theme.S(4), Theme.S(10), Theme.S(16), 0),
            Cursor = Cursors.Hand
        };
        check.CheckedChanged += (_, _) => onChanged();
        ToolbarRight.Controls.Add(check);
        return check;
    }

    /// <summary>Enables/disables selection-dependent commands. Called after selection changes and commands.</summary>
    protected virtual void UpdateCommands() { }

    protected DataGridView AddGrid()
    {
        var grid = GridStyler.Create();
        grid.SelectionChanged += (_, _) => UpdateCommands();
        BodyCard.Controls.Add(grid);
        return grid;
    }

    protected static T? Selected<T>(DataGridView grid) where T : class =>
        grid.CurrentRow?.DataBoundItem as T;
}
