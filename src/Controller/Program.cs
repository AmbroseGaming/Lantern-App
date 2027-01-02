using System.Text.Json;

namespace Lantern;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if(args is ["--picture-check",var host,var home]&&File.Exists(Path.Combine(home,"portable.dat"))){ApplicationConfiguration.Initialize();return StreamWindow.Check(host,home);}
        if(args is ["--enable-private-lan"])return PrivateLan.Configure(true);
        if(args is ["--remove-private-lan"])return PrivateLan.Configure(false);
        // Package-Full.ps1 asks the finished program whether it accepts the update that it carries.
        if(args is ["--update-check"])return UpdateBundle.Whole()?0:1;
        // The main window alone, on a pretended screen with another scale.
        if(args is ["--scale-check"])
        {
            Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            using var scaled=new Dashboard(false){Opacity=0,ShowInTaskbar=false};
            scaled.Show();
            scaled.Display(Snapshot.Read() with{Memory="16 GB",Disk="125 GB free of 512 GB"});
            try{scaled.TestScales();}catch(Exception ex){File.WriteAllText("scale.local.log",ex.ToString());return 1;}
            return 0;
        }
        ApplicationConfiguration.Initialize();
        if(args is ["--pair-fixture",var id,var stage])
        {
            try{return PairFixture.Run(id,stage).GetAwaiter().GetResult();}
            catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        }
        if (args is ["--lab-test"])
        {
            using var log = new StreamWriter("lab.local.log", false) { AutoFlush = true };
            try { PairingLab.Run(log.WriteLine).GetAwaiter().GetResult(); return 0; }
            catch (Exception ex) { log.WriteLine(ex); return 1; }
        }
        if (args is ["--file-check"]) { Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException); FileTransferWindow.CheckUi(); return 0; }
        // The game server windows alone.
        if (args is ["--games-check"])
        {
            SupportForm.Misfits = [];
            try { SshDialog.CheckUi(); GameWindow.CheckUi(); ShellWindow.CheckUi(); SupportForm.CheckFit(); return 0; }
            catch (Exception ex) { File.WriteAllText("games.local.log", ex.ToString()); return 1; }
        }
        if (args is ["--terminal-check"]) { try { Terminal.Check(); return 0; } catch (Exception ex) { File.WriteAllText("terminal.local.log", ex.ToString()); return 1; } }
        if (args is ["--ssh-check", var sshFolder, var sshPart]) return SshChecks.Run(sshFolder, sshPart);
        if (args is ["--key-sample", var sampleFolder]) { SshChecks.MakeUp(sampleFolder); return 0; }
        if (args is ["--self-test"])
        {
            SupportForm.Misfits = [];
            Parcel.Check().GetAwaiter().GetResult();
            PairLink.CheckOlder().GetAwaiter().GetResult();
            PairLink.CheckRenewal();
            PairWindow.CheckUi();
            DiagnosticWindow.CheckUi();
            FileTransferWindow.CheckUi();
            Wallpaper.Check();
            Looks.Check();
            LookDialog.CheckUi();
            ActivityLog.Check();
            ActivityWindow.CheckUi();
            OwnerDialog.CheckUi();
            Backup.Check();
            BackupDialog.CheckUi();
            LockScreen.CheckUi();
            CloseRule.Check();
            CloseWindow.CheckUi();
            RemoteWindow.CheckUi();
            MonitorMap.Check();
            StreamWindow.CheckUi();
            StageWindow.CheckUi();
            SettingsDialog.CheckUi();
            LanternBox.CheckUi();
            StagedMenu.CheckUi();
            UpdateWindow.CheckUi();
            SshDialog.CheckUi();
            StorageWindow.Check();
            GameWindow.CheckUi();
            HealthProbe.Check();
            AlertBook.Check();
            HealthWindow.CheckUi();
            Dashboard.CheckHealth();
            Dashboard.CheckRemoval();
            SshSignInDialog.CheckUi();
            Terminal.Check();
            ShellWindow.CheckUi();
            ChatWindow.CheckUi("chat.local.png");
            var s = Snapshot.Read();
            var sample = s with { Apps = [new("Example", "1.7", "Studio", "Machine")] };
            if (sample.Filter(" studio ").Length != 1 || sample.Filter("2.0").Length != 0 ||
                s.Filter("").Length != s.Apps.Length || s.Apps.Distinct().Count() != s.Apps.Length ||
                JsonSerializer.Deserialize<Snapshot>(s.ToJson())?.Apps.SequenceEqual(s.Apps) != true)
                return 1;
            using var window = new Dashboard(false);
            window.Opacity = 0;
            window.ShowInTaskbar = false;
            window.Show();
            if (RunningApp.Read().All(r => r.Pid != Environment.ProcessId)) return 2;
            window.Display(sample with { Computer = "LANTERN-TEST", Processor = "Sample processor", Warnings = [],
                Windows = "Windows 11", Memory = "16 GB", Disk = "125 GB free of 512 GB" });
            window.TestViews();
            window.TestLock();
            window.TestClosing();
            Dashboard.TestStart();
            Dashboard.TestHidden();
            OneLantern.Check();
            FleetChecks.Run();
            using var bmp = new Bitmap(window.Width, window.Height);
            window.DrawToBitmap(bmp, new Rectangle(Point.Empty, bmp.Size));
            bmp.Save("preview.local.png");
            window.Close(); // What Exit does
            SupportForm.CheckFit();
            return window.IsDisposed ? 0 : 3;
        }
        // Windows starts Lantern like this at sign-in. Before there is an owner password, that would only be in the way.
        bool quiet = args is [OneLantern.Quiet];
        if (quiet && Dashboard.FirstStart()) return 0;
        using var one = new OneLantern();
        if (!one.First)
        {
            if (!quiet && !one.Call()) LanternBox.Show("Lantern is already running. Open it from its icon by the clock.");
            return 0;
        }
        using var dashboard = new Dashboard(true);
        if (quiet) dashboard.StartHidden();
        dashboard.Shown += (_,_) => one.Listen(dashboard.OpenFromOutside);
        Application.Run(dashboard);
        one.Dispose(); // The next one has to be the first again.
        if(dashboard.StartAgain)System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=true});
        return 0;
    }
}

sealed partial class Dashboard : Form
{
    static Color Hex(string value) => ColorTranslator.FromHtml("#" + value);
    static readonly Color Surface = Hex("1C1D29"), Muted = Hex("B7B6CA"), Purple = Hex("C4A4FF");
    readonly Label machine = Caption("", 19, Color.White, true);
    readonly Label details = Caption("", 10, Muted);
    readonly Label count = Caption("Reading inventory…", 10, Purple);
    readonly Label status = Caption("Local preview", 9, Muted);
    readonly PaneButton refresh = new(Shelf.Refresh, "Refresh"), addSystem = new(Shelf.Add, "Add or remove a system") { Accent = true },
        stagePcs = new(Shelf.Stage, "Stage for Remote Deploy"), updatePcs = new(Shelf.Update, "Update PCs") { Ring = true }, healthPane = new(Shelf.Health, "Health");
    readonly SidePane pane;
    readonly SearchBox finder;
    readonly TextBox search = new() { ForeColor = Color.White };
    readonly DataGridView grid = new();
    readonly NotifyIcon? tray;
    bool stays, toldHidden; // The X hides the window, and the owner was told so once.
    FormWindowState shape; // Before it was minimized
    readonly Control content;
    readonly ToolStripItem? lockItem;
    Snapshot? snapshot;
    Snapshot? saved;
    RunningApp[] processes = [];
    Difference[] changes = [];
    readonly Label hint = Caption("", 9, Muted);
    enum View { Software, Processes, Changes, Targets }
    View view;

    static Label Caption(string value, float size, Color color, bool bold = false) => new()
    {
        Text = value, Font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular),
        ForeColor = color, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
        AutoEllipsis = true, UseMnemonic = false
    };

    static Button ActionButton(string title, bool primary)
    {
        var button = new SoftButton { Text = title, Dock = DockStyle.Fill, Margin = new(8,9,0,9),
            BackColor = primary ? Purple : Surface, ForeColor = primary ? Hex("211338") : Color.White,
            Icon = title.StartsWith("Back") || title == "Systems" ? Shelf.Left : "" };
        return button;
    }

    static TableLayoutPanel Row(params int[] widths)
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = widths.Length,
            RowCount = 1, Margin = Padding.Empty };
        panel.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        foreach (int w in widths)
            panel.ColumnStyles.Add(w == 0 ? new(SizeType.Percent,100) : new(SizeType.Absolute,w));
        return panel;
    }

    public Dashboard(bool interactive)
    {
        Text = "Lantern  •  Fleet controller";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        BackColor = Hex("11121A");
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 10);
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1240,700);
        MinimumSize = new Size(1150,520);
        AutoScaleDimensions = new SizeF(96,96);
        AutoScaleMode = AutoScaleMode.Dpi;
        pane = new(Icon);
        pane.Option(addSystem, OpenAdd);
        pane.Option(stagePcs, () => OpenStage(null));
        pane.Option(updatePcs, () => OpenUpdate(null));
        pane.Option(healthPane, () => OpenHealth());
        pane.Option(refresh, null);
        pane.Option(new(Shelf.Log, "Activity log"), () => OpenActivity(), true);
        pane.Option(new(Shelf.Settings, "Settings"), BoardSettings, true);
        pane.Option(new(Shelf.Lock, "Lock Lantern"), () => LockFleet(), true);
        pane.Changed = _ => { SaveView(); ArrangeCards(); };
        var page = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = Padding.Empty, ColumnCount = 1, RowCount = 4 };
        content = new Panel { Dock = DockStyle.Fill };
        foreach (var h in new[] { 68, 112, 0, 44 })
            page.RowStyles.Add(h == 0 ? new(SizeType.Percent,100) : new(SizeType.Absolute,h));
        var tools = Row(0,334,0);
        tools.Padding = new(28,14,28,18);
        tools.ColumnStyles[0] = new(SizeType.Absolute,0);
        tools.Controls.Add(targets);
        targets.Margin = new(0,0,12,0);
        targets.Click+=(_,_)=>SwitchView(View.Targets);
        search.AccessibleName = "Search";
        finder = new(search) { Dock = DockStyle.Fill, Margin = new(0,0,14,0) };
        tools.Controls.Add(finder);
        count.Margin = Padding.Empty;
        count.ForeColor = Muted;
        tools.Controls.Add(count);
        page.Controls.Add(tools,0,0);
        var card = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = BackColor,
            Padding = new(0,0,0,4), ColumnCount = 1, RowCount = 2, Margin = new(28,0,28,12) };
        card.RowStyles.Add(new RowStyle(SizeType.Absolute,42));
        card.Controls.Add(machine);
        card.Controls.Add(details);
        page.Controls.Add(card,0,1);
        ConfigureGrid();
        ConfigureTargets(interactive);
        var workspace=new Panel{Dock=DockStyle.Fill,Margin=Padding.Empty};
        workspace.Controls.Add(grid);
        workspace.Controls.Add(BuildBoard());
        page.Controls.Add(workspace,0,2);
        var footer=Row(0,0);
        footer.Padding=new(28,0,28,8);
        arrangeTargets=visible=>{
            card.Visible=!visible;
            page.RowStyles[1].Height=visible?0:112*DeviceDpi/96f;
            tools.ColumnStyles[0].Width=visible?0:132*DeviceDpi/96f;
            // Hiding the button would shift the rest of the row into its column.
            targets.Enabled=targets.TabStop=!visible;
            targets.BackColor=visible?BackColor:Surface;
            workspace.Padding=visible?Padding.Empty:new(ScalePx(28),0,ScalePx(28),0);
            footer.ColumnStyles[0].Width=visible?45:70;footer.ColumnStyles[1].Width=visible?55:30;
            board.Visible=visible;
            grid.Visible=!visible;
        };
        status.TextAlign=ContentAlignment.MiddleRight;
        hint.Margin=status.Margin=Padding.Empty;
        footer.Controls.Add(hint);
        footer.Controls.Add(status);
        page.Controls.Add(footer,0,3);
        content.Controls.Add(page);
        content.Controls.Add(pane);
        Controls.Add(content);
        HandleCreated+=(_,_)=>FileLook.DarkTitle(this);
        // The sizes above are for 96 DPI until the window knows its screen.
        void Fit(){pane.Arrange();arrangeTargets(view==View.Targets);ArrangeCards();}
        Load+=(_,_)=>Fit();
        DpiChanged+=(_,_)=>BeginInvoke(Fit);
        SwitchView(interactive?View.Targets:View.Software);
        search.TextChanged += (_,_) => Filter();
        refresh.Click += async (_,_) => {if(view==View.Targets)LoadTargets();CheckAll();await Scan();};
        Resize += (_,_) => { if (WindowState != FormWindowState.Minimized) shape = WindowState; };
        stays = interactive;
        if (!interactive) return;
        Shown += async (_,_) => await Scan();
        var menu = Shelf.Dress(new ContextMenuStrip());
        menu.Items.Add("Open Lantern", null, (_,_) => RestoreWindow());
        // Also works while another window waits for an answer.
        lockItem = menu.Items.Add("Lock Lantern", null, (_,_) => LockFleet("From the tray icon"));
        lockItem.Enabled = !covered;
        menu.Items.Add("Exit", null, (_,_) => Close());
        tray = new NotifyIcon { Text = "Lantern · Local inventory", Icon = Icon, ContextMenuStrip = menu, Visible = true };
        tray.DoubleClick += (_,_) => RestoreWindow();
        tray.BalloonTipClicked += (_,_) => { RestoreWindow(); if (healthTip) OpenHealth(); };
        FormClosed += (_,_) => { tray.Dispose(); menu.Dispose(); };
    }

    bool quiet; // Opens beside the clock, without taking the keyboard from anything
    protected override bool ShowWithoutActivation => quiet;
    // The window has to be shown once, because that starts the checks on the other systems.
    internal void StartHidden()
    {
        quiet = true;
        Opacity = 0;
        Shown += (_,_) => BeginInvoke(() => { Hide(); Opacity = 1; quiet = false; });
    }
    internal void OpenFromOutside() => OnWindow(RestoreWindow);
    internal static void TestHidden()
    {
        using var window = new Dashboard(false);
        window.StartHidden();
        window.Show();
        Application.DoEvents();
        if (window.Visible || window.Opacity != 1 || window.quiet || window.IsDisposed) throw new InvalidOperationException("Starting beside the clock");
    }

    void RestoreWindow()
    {
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = shape;
        Activate();
        gate?.Type();
    }

    // The X, Alt+F4 and Close window on the taskbar all arrive as this command. Exit, a restart after a restored
    // backup, the installer and Windows shutting down do not, so those still end Lantern.
    protected override void WndProc(ref Message m)
    {
        const int command = 0x112, close = 0xF060;
        if (stays && m.Msg == command && (m.WParam.ToInt64() & 0xFFF0) == close)
        {
            // Not while another window waits for an answer.
            if (CanFocus) HideToTray();
            return;
        }
        base.WndProc(ref m);
    }
    void HideToTray()
    {
        Hide();
        if (tray == null || toldHidden) return;
        toldHidden = true;
        SaveView();
        healthTip = false;
        tray.ShowBalloonTip(8000, "Lantern is still running", "Double-click its icon by the clock to open it. To end it, right-click the icon and choose Exit.", ToolTipIcon.None);
    }
    internal void TestClosing()
    {
        void Require(bool ok, string what) { if (!ok) throw new InvalidOperationException("Minimize and close: " + what); }
        stays = true;
        WindowState = FormWindowState.Minimized;
        Require(Visible, "a minimized window stays on the taskbar");
        PostMessageW(Handle, 0x112, 0xF060, 0);
        Application.DoEvents();
        Require(!IsDisposed && !Visible, "the X hides a minimized window");
        RestoreWindow();
        Require(Visible && WindowState == FormWindowState.Normal, "opens again from the icon");
        WindowState = FormWindowState.Maximized;
        WindowState = FormWindowState.Minimized;
        RestoreWindow();
        Require(WindowState == FormWindowState.Maximized, "comes back maximized");
        PostMessageW(Handle, 0x112, 0xF060, 0);
        Application.DoEvents();
        Require(!IsDisposed && !Visible, "the X hides the window");
        RestoreWindow();
        Require(Visible && WindowState == FormWindowState.Maximized, "keeps its size while hidden");
        WindowState = FormWindowState.Normal;
    }

    void ConfigureGrid()
    {
        grid.Dock = DockStyle.Fill;
        grid.Margin = Padding.Empty;
        Shelf.Table(grid);
        grid.ReadOnly = true;
    }

    void SwitchView(View next)
    {
        view = next;
        arrangeTargets(next==View.Targets);
        if(next==View.Targets)LoadTargets();
        grid.Rows.Clear();
        grid.Columns.Clear();
        (string, int)[] columns = view switch
        {
            View.Targets => [("Target PC",26),("Connection",22),("Address",22),("Available actions",30)],
            View.Processes => [("Process",43), ("PID",14), ("Memory (MiB)",25), ("Threads",18)],
            View.Changes => [("Difference",18), ("Application",23), ("Local",14), ("Saved",14), ("Publisher",17), ("Scope",14)],
            _ => [("Application",40), ("Version",17), ("Publisher",27), ("Scope",16)]
        };
        foreach (var (name, weight) in columns)
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = name, FillWeight = weight,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, SortMode = DataGridViewColumnSortMode.Automatic });
        finder.Hint = view==View.Targets?"Find a system":view == View.Processes ? "Process or PID" : "Application or publisher";
        if (search.TextLength == 0) Filter();
        else search.Clear();
    }

    async Task Scan()
    {
        refresh.Enabled = false;
        status.Text = "Reading local registrations…";
        try
        {
            var data = await Task.Run(() => (Snapshot.Read(), RunningApp.Read()));
            if (IsDisposed) return;
            processes = data.Item2;
            Display(data.Item1);
        }
        catch (Exception ex) { status.Text = $"Refresh failed. {ex.Message}"; }
        finally { refresh.Enabled = true; }
    }

    internal void Display(Snapshot data)
    {
        snapshot = data;
        if (saved != null) changes = Difference.Compare(data, saved);
        machine.Text = data.Computer;
        details.Text = $"{data.Windows}     /     {data.Memory} RAM     /     {data.Disk}\n{data.Processor}";
        status.Text = $"Updated {data.Captured:T}    " + string.Join(" ",data.Warnings);
        Filter();
    }

    void Filter()
    {
        if (snapshot == null && view!=View.Targets) return;
        grid.Rows.Clear();
        string query = search.Text.Trim();
        bool Match(string s) => s.Contains(query, StringComparison.OrdinalIgnoreCase);
        int total;
        if(view==View.Targets){DisplayTargets(query);return;} if(snapshot==null)return;
        if (view == View.Processes)
        {
            total = processes.Length;
            foreach (var p in processes.Where(p => Match(p.Name) || Match(p.Pid.ToString())))
                grid.Rows.Add(p.Name, p.Pid, p.MemoryMiB, p.Threads);
            hint.Text = "Read-only snapshot. Refresh to update working memory and thread counts.";
        }
        else if (view == View.Changes && saved != null)
        {
            total = changes.Length;
            foreach (var c in changes.Where(c => Match(c.Name) || Match(c.Publisher) || Match(c.Status) ||
                Match(c.Here) || Match(c.Saved) || Match(c.Scope)))
                grid.Rows.Add(c.Status, c.Name, c.Here, c.Saved, c.Publisher, c.Scope);
            var partial = saved.Warnings.Length + snapshot.Warnings.Length > 0 ? "Partial inventory. " : "";
            hint.Text = $"{partial}Saved: {saved.Computer} · {saved.Captured:g}    /    " +
                (total == 0 ? "No differences in recorded software." : "Only differences shown.");
        }
        else
        {
            total = snapshot.Apps.Length;
            foreach (var item in snapshot.Filter(query)) grid.Rows.Add(item.Name, item.Version, item.Publisher, item.Scope);
            hint.Text = "Windows uninstall registrations for this PC and current user. Portable and Store apps may be missing.";
        }
        grid.ClearSelection();
        count.Text = $"{grid.Rows.Count} of {total}";
    }

    internal void TestViews()
    {
        processes = [new("Test worker", 1234, 42.8, 3), new("Example", 4567, 7.2, 9)];
        SwitchView(View.Processes);
        grid.Sort(grid.Columns[2], System.ComponentModel.ListSortDirection.Ascending);
        if ((double)grid[2,0].Value != 7.2) throw new InvalidOperationException("Numeric sorting");
        search.Text = "1234";
        if (grid.Rows.Count != 1 || (int)grid[1,0].Value != 1234) throw new InvalidOperationException("PID search");
        var sample = snapshot! with { Computer = "TEST-PC", Apps = [
            new("Daybook", "1.1", "Personal", "Current user"),
            new("Example", "1.6", "Studio", "Machine"),
            new("Example", "1.7", "Studio", "Machine"),
            new("Lantern", "0.2", "Personal", "Machine")] };
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(sample.ToJson()));
        saved = Difference.Load(stream);
        Display(snapshot! with { Apps = [new("EXAMPLE","1.7","studio","Machine"),
            new("Daybook","1.1","Personal","Current user"), new("Text editor","", "Studio", "Machine")] });
        SwitchView(View.Changes);
        if (grid.Rows.Count != 3 || changes.Select(c => c.Status).Distinct().Count() != 3 ||
            changes[0].Saved != "1.6, 1.7") throw new InvalidOperationException("Comparison");
        search.Text = "saved only";
        if (grid.Rows.Count != 1) throw new InvalidOperationException("Comparison search");
        search.Clear();
        TestTargets();
        SwitchView(View.Software);
        if (Difference.Compare(sample,sample).Length != 0) throw new InvalidOperationException("Identical inventory");
        var scopeChange = sample with { Apps = sample.Apps.Select(a => a.Name == "Lantern"
            ? a with { Scope = "Current user" } : a).ToArray() };
        if (Difference.Compare(sample,scopeChange).Length != 2) throw new InvalidOperationException("Installation scope");
        try { Difference.Load(new MemoryStream("{}"u8.ToArray())); throw new InvalidOperationException("Invalid import"); }
        catch (InvalidDataException) { }
    }
}
