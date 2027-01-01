using static Lantern.FleetWindow;

namespace Lantern;

internal sealed class InstalledWindow : Form
{
    readonly Snapshot report;
    readonly TextBox search=new(){Dock=DockStyle.Fill,BackColor=Color.FromArgb(35,36,51),ForeColor=Color.White,
        Margin=new(0,9,10,0),PlaceholderText="Search name, version, publisher or scope",AccessibleName="Search installed programs"};
    readonly DataGridView grid=new();
    readonly Button review=ButtonFor("Preview uninstall");
    readonly Label count=LabelFor("",10,false);
    Entry[] rows=[];
    public InstalledWindow(Snapshot pc,bool local)
    {
        report=pc;
        Text="Lantern   •   Installed programs";
        Font=new Font("Segoe UI",10);
        BackColor=Color.FromArgb(17,18,26);
        ForeColor=Color.White;
        StartPosition=FormStartPosition.CenterParent;
        AutoScaleDimensions=new(96,96);
        AutoScaleMode=AutoScaleMode.Dpi;
        ClientSize=new(900,560);
        MinimumSize=new(700,420);
        var layout=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=1,RowCount=6,Padding=new(20,10,20,10)};
        foreach(int h in new[]{54,34,48,0,32,32})
            layout.RowStyles.Add(h==0?new(SizeType.Percent,100):new(SizeType.Absolute,h));
        layout.Controls.Add(LabelFor(pc.Computer,18,true));
        var source=LabelFor($"{(local?"This PC":"Saved report")}    /    Scanned {pc.Captured.LocalDateTime:g}    /    "
            +(pc.Warnings.Length==0?"No scan warnings":"Partial scan • Some programs may be missing"),10,false);
        source.ForeColor=pc.Warnings.Length==0?Color.Aquamarine:Color.Orange;
        layout.Controls.Add(source);
        layout.Controls.Add(Line((search,0),(review,180)));
        grid.Dock=DockStyle.Fill;
        Shelf.Table(grid);
        grid.ReadOnly=grid.VirtualMode=true;grid.MultiSelect=false;
        foreach(var (label,width) in new[]{("Application",36),("Version",17),("Publisher",28),("Scope",19)})
            grid.Columns.Add(new DataGridViewTextBoxColumn{HeaderText=label,AutoSizeMode=DataGridViewAutoSizeColumnMode.Fill,
                FillWeight=width,SortMode=DataGridViewColumnSortMode.NotSortable});
        grid.CellValueNeeded+=(_,e)=>{
            if(e.RowIndex<0||e.RowIndex>=rows.Length)return;
            var app=rows[e.RowIndex];
            e.Value=e.ColumnIndex switch {0=>app.Name,1=>app.Version,2=>app.Publisher,_=>app.Scope};
        };
        grid.SelectionChanged+=(_,_)=>review.Enabled=Selected()!=null;
        review.Click+=(_,_)=>{
            if(Selected() is Entry app)
                LanternBox.Show(this,Summary(app),"Uninstall preview only",MessageBoxButtons.OK,MessageBoxIcon.Information);
        };
        layout.Controls.Add(grid);
        layout.Controls.Add(count);
        layout.Controls.Add(LabelFor("Machine and current-user desktop registrations only. Store, portable and other users’ apps may be missing.",9,false));
        Controls.Add(layout);
        search.TextChanged+=(_,_)=>Filter();
        Shown+=(_,_)=>Filter();
    }
    string Summary(Entry app) =>
        $"Computer    {report.Computer}\nReport    {report.Captured.LocalDateTime:g}\n\nProgram    {app.Name}\nVersion    {app.Version}\nPublisher    {app.Publisher}\nScope    {app.Scope}\n\n"
        +"No changes will be made here. To uninstall it, open Diagnostics on that PC, choose Programs and right-click it.";
    Entry? Selected()=>grid.SelectedRows.Count==1 && grid.SelectedRows[0].Index is int i && i>=0 && i<rows.Length?rows[i]:null;
    void Filter()
    {
        grid.RowCount=0;
        rows=report.Filter(search.Text);
        grid.RowCount=rows.Length;
        grid.ClearSelection();
        review.Enabled=false;
        count.Text=$"{rows.Length:N0} of {report.Apps.Length:N0} registrations    /    To uninstall one, open Diagnostics on that PC and choose Programs.";
        grid.Invalidate();
    }
    internal static void Check(Snapshot pc)
    {
        using var window=new InstalledWindow(pc,false){Opacity=0,ShowInTaskbar=false};
        window.Show();
        Application.DoEvents();
        // Windows may have given the window the focus meanwhile, which selects its first row.
        window.Filter();
        if(window.grid.RowCount!=pc.Apps.Length || window.review.Enabled)throw new InvalidOperationException("Device inventory");
        if(pc.Apps.Length>0)
        {
            window.search.Text=pc.Apps[0].Name;
            window.grid.Rows[0].Selected=true;
            if(!window.review.Enabled || window.Selected() is not Entry app || app!=pc.Apps[0] ||
                !window.Summary(app).Contains(pc.Computer))throw new InvalidOperationException("Uninstall preview");
            window.search.Text=Guid.NewGuid().ToString();
            if(window.review.Enabled||window.grid.RowCount!=0)throw new InvalidOperationException("Stale selection");
            window.search.Clear();
        }
        using var image=new Bitmap(window.Width,window.Height);
        window.DrawToBitmap(image,new Rectangle(Point.Empty,image.Size));
        image.Save("installed.local.png");
        window.Close();
    }
}
