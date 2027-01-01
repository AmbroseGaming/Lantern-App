namespace Lantern;

// Looks for files by name on one side of the file transfer window. The search runs on the system that holds the files.
internal sealed class FindWindow : Form
{
    readonly FilePane pane;
    readonly bool linux;
    readonly TextBox text=new(){MaxLength=200,ForeColor=Color.White,AccessibleName="Name to find"};
    readonly ComboBox where=new SoftChoice{Dock=DockStyle.Fill,AccessibleName="Where to look",Margin=new(8,5,0,6)};
    readonly DarkList list=new(){AccessibleName="Files found"};
    readonly Label foot=FileLook.Text("",FileLook.Muted);
    readonly Button go,show,send;
    readonly List<FileFound> found=[];
    FileFound[] rows=[];
    CancellationTokenSource? stop;
    int S(int v)=>v*DeviceDpi/96;
    protected override bool ShowWithoutActivation=>Opacity==0;
    internal FindWindow(FilePane side,string system,bool posix)
    {
        pane=side;linux=posix;
        Text="Find files on "+system;
        Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Font=new Font("Segoe UI",9.5f);BackColor=FileLook.Base;ForeColor=Color.White;
        StartPosition=FormStartPosition.CenterParent;ShowInTaskbar=false;MinimizeBox=false;
        ClientSize=new(S(900),S(520));MinimumSize=new(S(640),S(320));Padding=new(S(20),S(12),S(20),S(12));
        var page=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Margin=Padding.Empty};
        page.RowStyles.Add(new(SizeType.Absolute,S(50)));page.RowStyles.Add(new(SizeType.Percent,100));page.RowStyles.Add(new(SizeType.Absolute,S(48)));
        var top=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=3,RowCount=1,Margin=Padding.Empty};
        top.RowStyles.Add(new(SizeType.Percent,100));top.ColumnStyles.Add(new(SizeType.Percent,55));top.ColumnStyles.Add(new(SizeType.Percent,45));top.ColumnStyles.Add(new(SizeType.AutoSize));
        go=FileLook.Button("Find",()=>{if(stop==null)_=Look();else stop.Cancel();});Shelf.Primary(go).Margin=new(8,4,0,2);
        string all=linux?"The whole system":"All drives";
        // The folder that is open when the search starts, not the one from when this window opened.
        void Places(){int at=where.SelectedIndex;where.Items.Clear();where.Items.Add(all);if(pane.Folder!="")where.Items.Add("In "+pane.Folder);where.SelectedIndex=Math.Clamp(at<0?1:at,0,where.Items.Count-1);}
        Places();where.DropDown+=(_,_)=>Places();Activated+=(_,_)=>{if(stop==null)Places();};
        top.Controls.AddRange([new SearchBox(text){Hint="Part of the name, or a pattern such as *.iso",Dock=DockStyle.Fill,Margin=new(0,S(4),0,S(8))},where,go]);
        list.SetColumns(("Filename",30,false),("Folder",42,false),("Filesize",12,true),("Last modified",16,false));
        list.SortColumn=0;list.Paths=true;
        list.Cell=(i,c)=>i>=rows.Length?("",Color.White):c switch{0=>(rows[i].Row.Name,Color.White),1=>(rows[i].Folder,FileLook.Muted),2=>(rows[i].Row.Folder?"Folder":rows[i].Row.Size.ToString("N0"),FileLook.Muted),
            _=>(rows[i].Row.Modified.Year<1602?"":rows[i].Row.Modified.ToLocalTime().ToString("g"),FileLook.Muted)};
        list.Picture=i=>i<rows.Length?ShellIcons.Get(rows[i].Row).Icon:null;
        list.ColumnClick+=(_,e)=>{list.Reverse=list.SortColumn==e.Column&&!list.Reverse;list.SortColumn=e.Column;Arrange();};
        list.SelectedIndexChanged+=(_,_)=>Buttons();list.VirtualItemsSelectionRangeChanged+=(_,_)=>Buttons();
        list.DoubleClick+=(_,_)=>ShowIt();
        list.KeyDown+=(_,e)=>{if(e.KeyData==Keys.Enter){e.Handled=e.SuppressKeyPress=true;ShowIt();}else if(e.KeyData==(Keys.Control|Keys.A)){e.SuppressKeyPress=true;list.SelectAll();Buttons();}};
        text.KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;if(stop==null)_=Look();}};
        var bottom=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new(0,S(8),0,0),ColumnCount=3,RowCount=1,Margin=Padding.Empty};
        bottom.ColumnStyles.Add(new(SizeType.Percent,100));bottom.ColumnStyles.Add(new(SizeType.AutoSize));bottom.ColumnStyles.Add(new(SizeType.AutoSize));
        show=FileLook.Button("Show in folder",ShowIt,Shelf.Folder);
        send=FileLook.Button(pane.SendText,()=>pane.Send?.Invoke([..list.Chosen.Where(i=>i<rows.Length).Select(i=>(pane.Side!.Join(rows[i].Folder,rows[i].Row.Name),rows[i].Row))]));
        Shelf.Primary(send);
        bottom.Controls.AddRange([foot,show,send]);
        page.Controls.AddRange([top,list,bottom]);
        Controls.Add(page);
        FileLook.DarkTitle(this);
        void Gone(object? sender,EventArgs e)=>Close();
        pane.Disposed+=Gone;
        FormClosed+=(_,_)=>{pane.Disposed-=Gone;stop?.Cancel();};
        Buttons();
    }
    void Buttons()
    {
        int n=list.Chosen.Count(i=>i<rows.Length);
        show.Enabled=n==1;send.Enabled=n>0;send.Text=pane.SendText;
    }
    void ShowIt()
    {
        if(list.Chosen is not [var i]||i>=rows.Length)return;
        _=pane.Go(rows[i].Folder,rows[i].Row.Name);
        Owner?.Activate();
    }
    void Arrange()
    {
        var chosen=list.Chosen.Where(i=>i<rows.Length).Select(i=>rows[i]).ToHashSet(ReferenceEqualityComparer.Instance);
        object Key(FileFound f)=>list.SortColumn switch{1=>f.Folder,2=>f.Row.Size,3=>f.Row.Modified,_=>f.Row.Name};
        var compare=Comparer<object>.Create((a,b)=>a is string x&&b is string y?StringComparer.CurrentCultureIgnoreCase.Compare(x,y):Comparer<object>.Default.Compare(a,b));
        rows=[..list.Reverse?found.OrderByDescending(Key,compare):found.OrderBy(Key,compare)];
        list.SelectedIndices.Clear();
        list.SetCount(rows.Length);
        for(int i=0;i<rows.Length&&chosen.Count>0;i++)if(chosen.Contains(rows[i]))list.SelectedIndices.Add(i);
        list.Fit();list.Invalidate();Buttons();
    }
    internal async Task Look()
    {
        if(pane.Side is not {} side||stop!=null)return;
        using var c=new CancellationTokenSource();
        stop=c;go.Text="Stop";
        found.Clear();Arrange();
        foot.ForeColor=FileLook.Muted;foot.Text="Looking…";
        string place=where.SelectedIndex==1?pane.Folder:"",name=text.Text;
        FoundBatch last=new([],false);
        string? problem=null;
        try
        {
            await using var search=await Task.Run(()=>side.Search(place,name,c.Token));
            while(true)
            {
                last=await Task.Run(()=>search.More(c.Token));
                if(IsDisposed||c.IsCancellationRequested)break;
                if(last.Items.Length>0){found.AddRange(last.Items);Arrange();}
                foot.Text=$"Looking…   •   {found.Count:N0} found in {last.Looked:N0} folders";
                if(last.Done)break;
                if(last.Items.Length<FileSearch.AtOnce)await Task.Delay(300,c.Token);
            }
        }
        catch(OperationCanceledException){}
        catch(Exception ex)when(ex is not OutOfMemoryException){problem=FileText.Explain(ex);}
        finally{stop=null;}
        if(IsDisposed)return;
        go.Text="Find";
        if(problem!=null){foot.ForeColor=FileLook.Amber;foot.Text=problem;return;}
        foot.Text=(found.Count==0?"Nothing found":found.Count==1?"1 found":$"{found.Count:N0} found")+$" in {last.Looked:N0} folders"+(last.Full?$"   •   Only the first {FileSearch.Most:N0} are shown":!last.Done?"   •   Stopped":"")+
            (last.Skipped>0?$"   •   {last.Skipped:N0} folders could not be opened":"");
    }
    // For the check of the file transfer window.
    internal Task TestLook(string name,bool everywhere){text.Text=name;where.SelectedIndex=everywhere?0:1;return Look();}
    internal string[] TestFound=>[..rows.Select(r=>r.Row.Name)];
    internal void TestPick(params string[] names){list.SelectedIndices.Clear();foreach(string n in names)list.SelectedIndices.Add(Array.FindIndex(rows,r=>r.Row.Name==n));Buttons();}
    internal void TestSend()=>send.PerformClick();
    internal void TestShow()=>ShowIt();
    internal string TestSaid=>foot.Text;
}
