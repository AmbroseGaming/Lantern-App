using System.Security.Cryptography;
using System.Text.Json;

namespace Lantern;

internal sealed class FleetWindow : Form
{
    readonly Snapshot here;
    readonly Snapshot? recent;
    readonly FleetLibrary library;
    readonly Label title = LabelFor("Fleet inventory",19,true);
    readonly Label totals = LabelFor("",10,false);
    readonly Label note = LabelFor("",9,false);
    readonly Label result = LabelFor("",9,false);
    readonly Button devices = ButtonFor("Computers"), apps = ButtonFor("Software"),
        compare = ButtonFor("Compare"), forget = ButtonFor("Forget"), import = ButtonFor("Import JSON"),
        keep = ButtonFor("Save last report"), installed=ButtonFor("Installed programs");
    readonly TextBox query = new() { Dock=DockStyle.Fill, Margin=new(8,10,0,0), BackColor=Color.FromArgb(35,36,51),
        ForeColor=Color.White, BorderStyle=BorderStyle.FixedSingle, AccessibleName="Search fleet" };
    readonly SoftCheck mixed = new() { Text="Version differences",Dock=DockStyle.Fill, AutoSize=true };
    readonly SoftCheck gaps = new() { Text="Missing reports of app",Dock=DockStyle.Fill,AutoSize=true };
    readonly DataGridView table = new();
    Snapshot[] reports=[], filtered=[];
    SoftwareRow[] rows=[], visible=[];
    bool matrix;
    public Snapshot? Selected { get; private set; }

    static readonly Color Violet=Color.FromArgb(196,164,255), Ink=Color.FromArgb(17,18,26),
        PanelColor=Color.FromArgb(29,30,43), Light=Color.FromArgb(193,193,213);
    internal static Label LabelFor(string text,float size,bool bold) => new()
    {
        Text=text, Font=new Font("Segoe UI",size,bold?FontStyle.Bold:FontStyle.Regular),
        Dock=DockStyle.Fill, ForeColor=bold?Color.White:Light,TextAlign=ContentAlignment.MiddleLeft,
        AutoEllipsis=true, UseMnemonic=false
    };
    internal static Button ButtonFor(string text)
    {
        var button=new SoftButton { Text=text,Dock=DockStyle.Fill,Margin=new(2,5,6,5) };
        return button;
    }
    internal static TableLayoutPanel Line(params (Control control,int width)[] cells)
    {
        var panel=new TableLayoutPanel { Dock=DockStyle.Fill,ColumnCount=cells.Length,RowCount=1, Margin=Padding.Empty };
        panel.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        foreach(var (control,width) in cells)
        {
            panel.ColumnStyles.Add(width==0?new(SizeType.Percent,100):new(SizeType.Absolute,width));
            panel.Controls.Add(control);
        }
        return panel;
    }

    public FleetWindow(Snapshot snapshot,Snapshot? last,FleetLibrary storage)
    {
        here=snapshot;
        recent=last;
        library=storage;
        Text="Lantern  •  Fleet inventory";
        BackColor=Ink;
        ForeColor=Color.White;
        Font=new Font("Segoe UI",10);
        AutoScaleDimensions=new SizeF(96,96);
        AutoScaleMode=AutoScaleMode.Dpi;
        ClientSize=new Size(1060,644);
        MinimumSize=new Size(855,490);
        StartPosition=FormStartPosition.CenterParent;
        var page=new TableLayoutPanel { Dock=DockStyle.Fill,Padding=new(22,12,22,10),ColumnCount=1,RowCount=7 };
        foreach (int h in new[]{56,45,52,40,0,38,36})
            page.RowStyles.Add(h==0?new(SizeType.Percent,100):new(SizeType.Absolute,h));
        var plan=ButtonFor("Plan deployment");
        plan.Click+=(_,_)=>{
            SoftwareRow? selected=matrix && table.SelectedRows.Count==1 ? visible[table.SelectedRows[0].Index] : null;
            using var dialog=new PlanWindow(reports,selected) { Icon=Icon };
            dialog.ShowDialog(this);
        };
        page.Controls.Add(Line((title,0),(keep,159),(import,132),(plan,165)));
        totals.Padding=new Padding(10,0,0,0);
        totals.BackColor=PanelColor;
        totals.ForeColor=Violet;
        page.Controls.Add(totals);
        page.Controls.Add(Line((devices,125),(apps,115),(TextLineSearch(),70),(query,0)));
        Label TextLineSearch()
        {
            var label=LabelFor("Search",10,false);
            label.TextAlign=ContentAlignment.MiddleRight;
            return label;
        }
        gaps.Text="Not on every PC";
        var filters=Line((gaps,165),(mixed,192),(new Panel(),0));
        var actions=Line((installed,180),(compare,116),(forget,100),(new Panel(),0));
        var tools=new Panel {Dock=DockStyle.Fill,Margin=Padding.Empty};
        page.Controls.Add(tools);
        table.Dock=DockStyle.Fill;
        table.Margin=Padding.Empty;
        table.VirtualMode=true;
        Shelf.Table(table);
        table.ReadOnly=true;table.MultiSelect=false;
        table.CellValueNeeded+=(_,e)=>e.Value=Cell(e.RowIndex,e.ColumnIndex);
        table.CellFormatting+=(_,e)=>{
            if (!matrix || e.RowIndex<0 || e.RowIndex>=visible.Length || e.ColumnIndex<3) return;
            var row=visible[e.RowIndex];
            if (e.ColumnIndex==3 && row.Incomplete) e.CellStyle!.ForeColor=Color.FromArgb(255,194,87);
            if (e.ColumnIndex>=4 && row.Versions[e.ColumnIndex-4]==null) e.CellStyle!.ForeColor=Light;
            else if (e.ColumnIndex>=4 && row.Mixed) e.CellStyle!.ForeColor=Violet;
        };
        table.SelectionChanged+=(_,_)=>UpdateActions();
        table.CellDoubleClick+=(_,e)=>{ if (e.RowIndex>=0 && !matrix) installed.PerformClick(); };
        page.Controls.Add(table);
        page.Controls.Add(note);
        page.Controls.Add(result);
        Controls.Add(page);
        keep.Visible=recent!=null && !recent.Computer.Trim().Equals(here.Computer.Trim(),StringComparison.OrdinalIgnoreCase);
        keep.Click+=(_,_)=>TryAction(()=>Save(recent!));
        import.Click+=(_,_)=>TryAction(Import);
        forget.Click+=(_,_)=>TryAction(Forget);
        installed.Click+=(_,_)=>{
            if (Choice(true) is not Snapshot pc) return;
            using var dialog=new InstalledWindow(pc,ReferenceEquals(pc,here)){Icon=Icon};
            dialog.ShowDialog(this);
        };
        compare.Click+=(_,_)=>CompareSelected();
        devices.Click+=(_,_)=>ShowMode(false);
        apps.Click+=(_,_)=>ShowMode(true);
        query.TextChanged+=(_,_)=>Filter();
        gaps.CheckedChanged+=(_,_)=>Filter();
        mixed.CheckedChanged+=(_,_)=>Filter();
        void ShowMode(bool software)
        {
            tools.Controls.Clear();
            tools.Controls.Add(software?filters:actions);
            ChangeView(software);
        }
        Disposed+=(_,_)=>{ filters.Dispose(); actions.Dispose(); };
        LoadReports();
        ShowMode(false);
    }

    void LoadReports()
    {
        reports=[here,..library.Saved];
        rows=SoftwareRow.Build(reports);
        int partial=reports.Count(s=>s.Warnings.Length>0);
        totals.Text=$"Computers   {reports.Length}       /       Applications   {rows.Length:N0}       /       Version differences   {rows.Count(r=>r.Mixed):N0}       /       Partial reports   {partial}";
    }

    void ChangeView(bool software)
    {
        table.RowCount=0;
        table.Columns.Clear();
        matrix=software;
        devices.BackColor=software?PanelColor:Violet;
        devices.ForeColor=software?Color.White:Ink;
        apps.BackColor=software?Violet:PanelColor;
        apps.ForeColor=software?Ink:Color.White;
        void Column(string header,int width)
        {
            table.Columns.Add(new DataGridViewTextBoxColumn { HeaderText=header,Width=LogicalToDeviceUnits(width),
                SortMode=DataGridViewColumnSortMode.NotSortable });
        }
        if (software)
        {
            Column("Application",205); Column("Publisher",154); Column("Scope",115); Column("PCs",74);
            foreach (var pc in reports) Column(pc.Computer,150);
            table.Columns[0].Frozen=true;
            query.PlaceholderText="Search application, publisher, scope or version";
        }
        else
        {
            Column("Computer",176); Column("Source",102); Column("Captured",160);
            Column("Windows",210); Column("RAM",90); Column("Apps",66); Column("Scan",105); Column("System drive",236);
            query.PlaceholderText="Search computer, processor or Windows version";
        }
        if (query.TextLength==0) Filter(); else query.Clear();
    }

    object? Cell(int row,int col)
    {
        if (row<0 || col<0) return null;
        if (!matrix)
        {
            if (row>=filtered.Length) return null;
            var p=filtered[row];
            return col switch { 0=>p.Computer,1=>ReferenceEquals(p,here)?"This PC":"Saved",2=>p.Captured.ToLocalTime().ToString("g"),
                3=>p.Windows,4=>p.Memory,5=>p.Apps.Length,6=>p.Warnings.Length==0?"OK":"Partial",7=>p.Disk,_=>null };
        }
        if (row>=visible.Length) return null;
        var app=visible[row];
        return col switch { 0=>app.App,1=>app.Publisher,2=>app.Scope,3=>$"{app.Installed} / {reports.Length}",
            _=>app.Versions[col-4]??(reports[col-4].Warnings.Length==0?"—":"Uncertain") };
    }

    void Filter()
    {
        string term=query.Text.Trim();
        bool Match(string s)=>s.Contains(term,StringComparison.OrdinalIgnoreCase);
        table.RowCount=0;
        if (matrix)
        {
            visible=rows.Where(r=>(!mixed.Checked || r.Mixed) && (!gaps.Checked || r.Incomplete) &&
                (term.Length==0 || r.Matches(term))).ToArray();
            table.RowCount=visible.Length;
            note.Text=$"{visible.Length:N0} applications shown. Purple indicates differing versions. A dash means no registration. Partial scans can miss apps.";
        }
        else
        {
            filtered=reports.Where(s=>Match(s.Computer)||Match(s.Windows)||Match(s.Processor)).ToArray();
            table.RowCount=filtered.Length;
            note.Text=reports.Length==1?"Import a Lantern JSON export to add another PC. Reports are protected under your Windows account.":
                "Saved reports show past scans. Select one to compare with this PC. Forget removes only the saved copy.";
        }
        table.ClearSelection();
        table.Invalidate();
        UpdateActions();
    }

    Snapshot? Choice(bool includeLocal=false)
    {
        if (matrix || table.SelectedRows.Count==0) return null;
        int i=table.SelectedRows[0].Index;
        return i>=0 && i<filtered.Length && (includeLocal || filtered[i]!=here)?filtered[i]:null;
    }
    void UpdateActions()
    {
        installed.Enabled=Choice(true)!=null;
        compare.Enabled=forget.Enabled=Choice()!=null;
        var selected=Choice();
        result.Text=selected==null?"":$"{selected.Processor}    /    {selected.Disk}";
    }
    void CompareSelected()
    {
        if (Choice() is not Snapshot choice) return;
        Selected=choice;
        DialogResult=DialogResult.OK;
    }
    void TryAction(Action action)
    {
        try { action(); }
        catch(Exception e) when (e is InvalidDataException or JsonException or IOException or CryptographicException or UnauthorizedAccessException)
        {
            LanternBox.Show(this,e is JsonException?"Invalid inventory JSON.":e.Message,"Fleet inventory",MessageBoxButtons.OK,MessageBoxIcon.Warning);
        }
    }
    void Save(Snapshot report)
    {
        var old=library.Find(report.Computer);
        string message=old==null?"Save this report for your Windows account?":$"Replace the report saved for this name from {old.Captured:g}?";
        if (LanternBox.Show(this,$"{message}\n\n{report.Computer}   •   {report.Captured:g}\n{report.Apps.Length} software records\n\nVerify the source. Computer names are not proof of identity.",
            "Save inventory",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return;
        library.Save(report,old!=null);
        Reload($"Saved {report.Computer}.");
    }
    void Import()
    {
        using var picker=new OpenFileDialog { Title="Add a saved inventory",Filter="Lantern inventory|*.json" };
        if (picker.ShowDialog(this)!=DialogResult.OK) return;
        using var input=File.OpenRead(picker.FileName);
        Save(Difference.Load(input));
    }
    void Forget()
    {
        if (Choice() is not Snapshot report) return;
        if (LanternBox.Show(this,$"Forget the saved copy for {report.Computer}? The source file and PC stay unchanged.",
            "Remove report",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return;
        library.Forget(report.Computer);
        Reload($"Removed the saved copy for {report.Computer}.");
    }
    void Reload(string message)
    {
        LoadReports();
        ChangeView(matrix);
        result.Text=message;
    }
    internal void TestFilters()
    {
        apps.PerformClick();
        if(mixed.Bottom>mixed.Parent!.ClientSize.Height) throw new InvalidOperationException("Filter clipped");
        mixed.Checked=true;
        if (table.RowCount!=1 || !mixed.Visible || !gaps.Visible) throw new InvalidOperationException("Version filter");
        mixed.Checked=false;
        gaps.Checked=true;
        query.Text="Daybook";
        if (table.RowCount!=1) throw new InvalidOperationException("Fleet search");
        query.Clear();
        gaps.Checked=false;
        devices.PerformClick();
        table.Rows[0].Selected=true;
        if(!installed.Enabled||compare.Enabled||forget.Enabled)throw new InvalidOperationException("Local actions");
        table.Rows[1].Selected=true;
        InstalledWindow.Check(Choice(true)!);
        if (!compare.Enabled || Choice()==null) throw new InvalidOperationException("Saved comparison");
        apps.PerformClick();
    }
}

