using static Lantern.FleetWindow;

namespace Lantern;

internal sealed class PlanWindow : Form
{
    readonly Snapshot[] reports;
    readonly HashSet<int> selected = [];
    readonly TextBox name = Field("Registered application name"), publisher = Field("Publisher (optional)"),
        version = Field("Target version");
    readonly ComboBox scope = new SoftChoice { Dock=DockStyle.Fill,
        AccessibleName="Installation scope" };
    readonly DataGridView table = new();
    readonly Label file=LabelFor("Choose an installer or archive to record its name, size and SHA-256.",10,false);
    readonly TextBox hash=Field("SHA-256 fingerprint");
    readonly Button save=ButtonFor("Save preview"),browse=ButtonFor("Choose file");
    readonly Label summary=LabelFor("",10,true);
    readonly CancellationTokenSource stop=new();
    PackageRecord? package;
    string? path;
    bool busy;
    readonly Color dark=Color.FromArgb(29,30,43), violet=Color.FromArgb(196,164,255);

    static TextBox Field(string title)=>new() { PlaceholderText=title,AccessibleName=title,
        Dock=DockStyle.Fill, ForeColor=Color.White,BackColor=Color.FromArgb(36,37,51),MaxLength=2048,
        BorderStyle=BorderStyle.FixedSingle };
    PackageRule Rule=>new(name.Text.Trim(),publisher.Text.Trim(),scope.Text,version.Text.Trim());
    IEnumerable<Snapshot> Targets=>reports.Where((_,i)=>selected.Contains(i));

    public PlanWindow(Snapshot[] sources,SoftwareRow? initial)
    {
        reports=sources;
        Text="Lantern  •  Deployment preview";
        BackColor=Color.FromArgb(17,18,26);
        ForeColor=Color.White;
        Font=new Font("Segoe UI",10);
        AutoScaleDimensions=new SizeF(96,96);
        AutoScaleMode=AutoScaleMode.Dpi;
        MinimumSize=new Size(860,565);
        ClientSize=new Size(1040,650);
        StartPosition=FormStartPosition.CenterParent;
        var page=new TableLayoutPanel {Dock=DockStyle.Fill,Padding=new Padding(22,10,22,12),ColumnCount=1,RowCount=10};
        foreach (int h in new[]{52,42,32,32,40,44,0,34,32,52})
            page.RowStyles.Add(h==0?new(SizeType.Percent,100):new(SizeType.Absolute,h));
        var badge=LabelFor("PREVIEW ONLY",10,true);
        badge.ForeColor=Color.FromArgb(255,191,67);
        page.Controls.Add(Line((LabelFor("Plan deployment",18,true),0),(badge,132)));
        page.Controls.Add(Line((browse,142),(file,0)));
        hash.ReadOnly=true;
        hash.Font=new Font("Consolas",10);
        page.Controls.Add(Line((LabelFor("SHA-256",10,false),94),(hash,0)));
        page.Controls.Add(Line((LabelFor("Registered name",10,true),0),(LabelFor("Publisher (optional)",10,true),202),
            (LabelFor("Scope",10,true),145),(LabelFor("Target version",10,true),158)));
        scope.Items.AddRange(["Machine","Current user"]);
        scope.SelectedIndex=initial?.Scope=="Current user"?1:0;
        name.Text=initial?.App??"";
        publisher.Text=initial?.Publisher??"";
        page.Controls.Add(Line((name,0),(publisher,202),(scope,145),(version,158)));
        var all=ButtonFor("Select all");
        var none=ButtonFor("Clear");
        page.Controls.Add(Line((LabelFor("Target computers",12,true),0),(all,110),(none,90)));
        table.Dock=DockStyle.Fill;
        Shelf.Table(table);
        table.MultiSelect=false;
        table.Columns.Add(new DataGridViewCheckBoxColumn {Width=42,HeaderText="Use",SortMode=DataGridViewColumnSortMode.NotSortable});
        foreach(var (label,width) in new[]{("Computer",20),("Scanned",18),("Recorded",17),("Finding",23),("Suggested action",22)})
            table.Columns.Add(new DataGridViewTextBoxColumn {HeaderText=label,FillWeight=width,AutoSizeMode=DataGridViewAutoSizeColumnMode.Fill,
                ReadOnly=true,SortMode=DataGridViewColumnSortMode.NotSortable});
        foreach (var s in reports)
            table.Rows.Add(false,s.Computer,s.Captured.ToLocalTime().ToString("g"));
        table.CurrentCellDirtyStateChanged+=(_,_)=>{
            if (table.IsCurrentCellDirty) table.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        table.CellValueChanged+=(_,e)=>{
            if(e.ColumnIndex!=0 || e.RowIndex<0) return;
            if (table[0,e.RowIndex].Value is true) selected.Add(e.RowIndex);
            else selected.Remove(e.RowIndex);
            Summary();
        };
        page.Controls.Add(table);
        page.Controls.Add(LabelFor("Saved reports can be out of date. A partial scan can miss applications. Confirm results before deploying.",9,false));
        page.Controls.Add(LabelFor("The hash identifies the file. Publisher and signature are unverified. Nothing is installed, sent or queued.",9,false));
        var close=ButtonFor("Close");
        page.Controls.Add(Line((summary,0),(save,143),(close,99)));
        Controls.Add(page);
        foreach(var field in new Control[]{name,publisher,version,scope}) field.TextChanged+=(_,_)=>UpdateRows();
        all.Click+=(_,_)=>SelectTargets(true);
        none.Click+=(_,_)=>SelectTargets(false);
        browse.Click+=async (_,_)=>await ChoosePackage();
        save.Click+=async (_,_)=>await SavePreview();
        close.Click+=(_,_)=>Close();
        FormClosing+=(_,e)=>{ if(busy){e.Cancel=true;stop.Cancel();} };
        UpdateRows();
    }

    void SelectTargets(bool value)
    {
        foreach(DataGridViewRow row in table.Rows) row.Cells[0].Value=value;
    }

    bool Complete=>Rule.Application.Length>0 && Rule.Version.Length>0;
    void UpdateRows()
    {
        var rule=Rule;
        for(int i=0;i<reports.Length;i++)
        {
            var match=DeploymentPreview.Inspect(reports[i],rule);
            table[3,i].Value=match.Recorded.Length==0?"—":string.Join(", ",match.Recorded.Select(v=>v==""?"Unknown":v));
            table[4,i].Value=Complete?match.Finding:"Enter name and version";
            table[5,i].Value=Complete?match.Action:"—";
            table[5,i].Style.ForeColor=match.Action=="Skip" ? Color.FromArgb(110,220,180) : violet;
            table[1,i].Value=match.Computer+(match.Partial?" (partial)":"");
        }
        Summary();
    }

    void Summary()
    {
        int skip=Complete?selected.Count(i=>table[5,i].Value as string=="Skip"):0;
        summary.Text=Complete?$"{selected.Count} selected    /    {skip} already match    /    {selected.Count-skip} to review":
            $"{selected.Count} selected    /    Enter the registered name and requested version";
        save.Enabled=!busy && Complete && package!=null && selected.Count>0;
    }

    void SetBusy(bool value)
    {
        busy=value;
        foreach(Control c in new Control[]{name,publisher,scope,version,browse,table}) c.Enabled=!value;
        Summary();
    }

    async Task ChoosePackage()
    {
        using var pick=new OpenFileDialog {Filter="Installer or archive|*.exe;*.msi;*.msix;*.zip",Title="Select a package to inspect"};
        if(pick.ShowDialog(this)!=DialogResult.OK) return;
        SetBusy(true);
        package=null; path=null; hash.Clear();
        file.Text="Reading package…";
        try
        {
            var found=await PackageRecord.Read(pick.FileName,stop.Token);
            path=pick.FileName;
            DisplayPackage(found);
        }
        catch(OperationCanceledException) { }
        catch(Exception ex) when (ex is UnauthorizedAccessException or IOException or InvalidDataException)
        { file.Text="Cannot read package. "+ex.Message; }
        finally { SetBusy(false); if(stop.IsCancellationRequested) Close(); }
    }
    void DisplayPackage(PackageRecord item)
    {
        package=item;
        hash.Text=item.Sha256;
        file.Text=$"{item.FileName}   /   {item.Bytes:N0} bytes";
        Summary();
    }
    async Task SavePreview()
    {
        if(package==null || path==null) return;
        using var saveAs=new SaveFileDialog { Filter="Preview JSON|*.json", FileName="Lantern-plan.json",Title="Save preview without deploying" };
        if(saveAs.ShowDialog(this)!=DialogResult.OK) return;
        if (!saveAs.FileName.EndsWith(".json",StringComparison.OrdinalIgnoreCase) ||
            string.Equals(saveAs.FileName,path,StringComparison.OrdinalIgnoreCase))
        { file.Text="Choose a separate .json file for the preview."; return; }
        var preview=DeploymentPreview.Create(package,Rule,Targets);
        SetBusy(true);
        try
        {
            if(await PackageRecord.Read(path,stop.Token)!=package)
            {
                package=null; hash.Clear();
                file.Text="The selected package changed. Choose it again to refresh the preview.";
                return;
            }
            await File.WriteAllTextAsync(saveAs.FileName,preview.ToJson(),stop.Token);
            file.Text="Preview saved. No changes were made to the target PCs.";
        }
        catch(OperationCanceledException) { }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException)
        {file.Text="Could not save preview. "+e.Message;}
        finally { SetBusy(false); if(stop.IsCancellationRequested) Close(); }
    }

    internal void TestPreview(PackageRecord fixture)
    {
        version.Text="140.1";
        DisplayPackage(fixture);
        SelectTargets(true);
        if (!save.Enabled || selected.Count!=3 || (string)table[5,0].Value!="Skip"
            || (string)table[5,1].Value!="Rescan" || (string)table[5,2].Value!="Review change")
            throw new InvalidOperationException("Preview classification");
        SelectTargets(false);
        if(save.Enabled) throw new InvalidOperationException("Empty selection");
        SelectTargets(true);
        table.ClearSelection();
    }
}
