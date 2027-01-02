using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Lantern;

internal static class FileLook
{
    internal static readonly Color Base=Shelf.Back,Card=Shelf.Strip,Head=Shelf.Lit,Accent=Shelf.Purple,Muted=Shelf.Muted,Amber=Shelf.Amber,
        Good=Shelf.Green,Bad=Shelf.Rose;
    internal static void DarkTitle(Form form)
    {
        if(form.IsHandleCreated)Shelf.DarkTitle(form);
        form.HandleCreated+=(_,_)=>Shelf.DarkTitle(form);
    }
    internal static SoftButton Button(string text,Action click,string icon="")
    {
        var b=new SoftButton{Text=text,Icon=icon,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,Margin=new(8,2,0,2),UseMnemonic=false};
        b.Click+=(_,_)=>click();
        return b;
    }
    // Only an icon. Its name shows on hover.
    static readonly ToolTip names=new();
    internal static SoftButton Mark(string icon,string name,Action click)
    {
        var b=Button("",click,icon);
        b.AccessibleName=name;names.SetToolTip(b,name);
        return b;
    }
    // Room around a text box for the rounded field that is drawn behind it.
    internal static TextBox Field(TextBox box,int right=0)
    {
        int S(int v)=>v*box.DeviceDpi/96;
        box.Dock=DockStyle.Fill;box.Margin=new(S(13),S(10),S(13+right),S(12));
        return Shelf.Field(box);
    }
    internal static Label Text(string text,Color color)=>new(){Text=text,ForeColor=color,Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,TextAlign=ContentAlignment.MiddleLeft};
}

// Windows' own small icons and type names, looked up by file extension only.
internal static class ShellIcons
{
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct Info{public nint Icon;public int Index;public uint Attributes;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)]public string Name;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=80)]public string Type;}
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct Stock{public int Size;public nint Icon;public int System,Index;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)]public string Path;}
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)] static extern nint SHGetFileInfoW(string path,uint attributes,ref Info info,int size,uint flags);
    [DllImport("shell32.dll")] static extern int SHGetStockIconInfo(int id,uint flags,ref Stock info);
    [DllImport("user32.dll")] static extern bool DestroyIcon(nint icon);
    static readonly Dictionary<string,(Bitmap? Icon,string Type)> known=[];
    static Bitmap? Take(nint icon)
    {
        if(icon==0)return null;
        try{using var i=Icon.FromHandle(icon);return i.ToBitmap();}finally{DestroyIcon(icon);}
    }
    internal static (Bitmap? Icon,string Type) Get(FileRow row)
    {
        string key=row.Note!=null?"drive":row.Folder?"folder":Path.GetExtension(row.Name).ToLowerInvariant();
        if(known.TryGetValue(key,out var found))return found;
        if(row.Note!=null)
        {
            var stock=new Stock{Size=Marshal.SizeOf<Stock>()};
            return known[key]=(SHGetStockIconInfo(8,0x101,ref stock)==0?Take(stock.Icon):null,"Drive");
        }
        var info=new Info();
        nint ok=SHGetFileInfoW(row.Folder?"folder":"file"+key,row.Folder?0x10u:0x80u,ref info,Marshal.SizeOf<Info>(),0x511);
        return known[key]=ok==0?(null,row.Folder?"File folder":"File"):(Take(info.Icon),info.Type??"");
    }
}

// A dark details list that stays quick with thousands of rows.
internal sealed class DarkList : ListView
{
    [StructLayout(LayoutKind.Sequential)] struct Item{public int Mask,Index,Sub,State,StateMask;public nint Text;public int Max,Image;public nint Param;public int Indent,Group,Columns;public nint ColumnList,Formats;public int GroupIndex;}
    [DllImport("user32.dll")] static extern nint SendMessageW(nint window,int message,nint a,ref Item b);
    internal Func<int,int,(string Text,Color Color)> Cell=(_,_)=>("",Color.White);
    internal Func<int,Bitmap?> Picture=_=>null;
    internal Func<int,double?> Bar=_=>null; // A progress bar in the column named by BarColumn.
    // Small buttons in the columns named by PushColumns, and a dot before the first text.
    internal Func<int,int,string?> Push=(_,_)=>null;
    internal Action<int,int> Pushed=(_,_)=>{};
    internal Func<int,Color?> Dot=_=>null;
    internal int[] PushColumns=[];
    (int Row,int Column)? over;
    internal bool OverPush=>over!=null;
    (int Row,int Column)? PushAt(Point p)=>HitTest(p) is {Item:{} item,SubItem:{} sub}&&item.SubItems.IndexOf(sub) is var c&&PushColumns.Contains(c)&&Push(item.Index,c)!=null?(item.Index,c):null;
    void Over((int,int)? next){if(next==over)return;over=next;Cursor=next!=null?Cursors.Hand:Cursors.Default;Invalidate();}
    protected override void OnMouseMove(MouseEventArgs e){base.OnMouseMove(e);if(PushColumns.Length>0)Over(PushAt(e.Location));}
    protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);if(PushColumns.Length>0)Over(null);}
    protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);if(PushColumns.Length>0&&e.Button==MouseButtons.Left&&PushAt(e.Location) is {} at)Pushed(at.Row,at.Column);}
    internal bool Paths;
    internal int BarColumn=-1,SortColumn=-1,Highlight=-1;
    internal bool Reverse;
    internal double[] Shares=[];
    internal int Tall=30; // The height of a row
    int S(int v)=>v*DeviceDpi/96;
    internal DarkList()
    {
        Dock=DockStyle.Fill;View=View.Details;FullRowSelect=true;HideSelection=false;BorderStyle=BorderStyle.None;Margin=Padding.Empty;
        BackColor=Shelf.Back;ForeColor=Color.White;OwnerDraw=true;VirtualMode=true;DoubleBuffered=true;
        RetrieveVirtualItem+=(_,e)=>{
            var item=new ListViewItem(Cell(e.ItemIndex,0).Text);
            for(int i=1;i<Columns.Count;i++)item.SubItems.Add(Cell(e.ItemIndex,i).Text);
            e.Item=item;
        };
        DrawColumnHeader+=(_,e)=>{
            string title=e.Header!.Text+(e.ColumnIndex==SortColumn?Reverse?"  ▾":"  ▴":"");
            Shelf.ListHead(e.Graphics,this,e.Bounds,title,e.Header.TextAlign==HorizontalAlignment.Right?TextFormatFlags.Right:TextFormatFlags.Left);
        };
        DrawItem+=(_,_)=>{};
        DrawSubItem+=(_,e)=>Draw(e);
        Resize+=(_,_)=>Fit();
    }
    static TextFormatFlags Flags(ColumnHeader column)=>TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|
        (column.TextAlign==HorizontalAlignment.Right?TextFormatFlags.Right:TextFormatFlags.Left);
    void Draw(DrawListViewSubItemEventArgs e)
    {
        if(e.Bounds.Width<=0)return;
        bool picked=e.ItemIndex==Highlight||SelectedIndices.Contains(e.ItemIndex);
        Shelf.ListRow(e.Graphics,this,e.ItemIndex,e.Bounds,picked,Focused||e.ItemIndex==Highlight);
        var area=Rectangle.Inflate(e.Bounds,-S(8),0);
        if(e.ColumnIndex==0&&Picture(e.ItemIndex) is {} icon)
        {
            int side=S(16);
            e.Graphics.DrawImage(icon,new Rectangle(area.X,area.Y+(area.Height-side)/2,side,side));
            area=Rectangle.FromLTRB(area.X+side+S(5),area.Y,area.Right,area.Bottom);
        }
        if(e.ColumnIndex==0&&Dot(e.ItemIndex) is {} dot)
        {
            var before=e.Graphics.SmoothingMode;
            e.Graphics.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            Shelf.Circle(e.Graphics,area.X+S(5),area.Y+area.Height/2f,S(5),dot);
            e.Graphics.SmoothingMode=before;
            area=Rectangle.FromLTRB(area.X+S(20),area.Y,area.Right,area.Bottom);
        }
        if(PushColumns.Contains(e.ColumnIndex)&&Push(e.ItemIndex,e.ColumnIndex) is {} label)
        {
            var key=Rectangle.Inflate(area,S(4),-S(6));
            Shelf.Fill(e.Graphics,key,S(9),over==(e.ItemIndex,e.ColumnIndex)?Shelf.MenuPicked:picked?Shelf.Empty:Shelf.Lit);
            Shelf.Text(e.Graphics,label,Font,key,Color.White,TextFormatFlags.HorizontalCenter);
            return;
        }
        if(e.ColumnIndex==BarColumn&&Bar(e.ItemIndex) is double part)
        {
            var track=new RectangleF(area.X,area.Y+(area.Height-S(6))/2f,area.Width,S(6));
            Shelf.Fill(e.Graphics,track,S(3),Shelf.Empty);
            if(part>0)Shelf.Fill(e.Graphics,track with{Width=Math.Max(S(6),(float)(track.Width*Math.Clamp(part,0,1)))},S(3),Shelf.Purple);
            return;
        }
        var (text,color)=Cell(e.ItemIndex,e.ColumnIndex);
        // Long paths are shortened in the middle, so that the file name stays readable.
        var flags=Flags(Columns[e.ColumnIndex]);
        if(Paths&&e.ColumnIndex is (0 or 2))flags=flags&~TextFormatFlags.EndEllipsis|TextFormatFlags.PathEllipsis;
        TextRenderer.DrawText(e.Graphics,text,Font,area,color,flags);
    }
    internal void SetColumns(params (string Title,double Share,bool Right)[] columns)
    {
        foreach(var c in columns)Columns.Add(c.Title,S(80),c.Right?HorizontalAlignment.Right:HorizontalAlignment.Left);
        Shares=columns.Select(c=>c.Share).ToArray();
        SmallImageList=new ImageList{ImageSize=new(1,S(Tall))}; // Only sets the row height.
        Fit();
    }
    bool fitting;
    internal void Fit()
    {
        // Changing one column can show or hide a scroll bar, which resizes the list again.
        if(fitting)return;
        fitting=true;
        try{SetWidths();}finally{fitting=false;}
    }
    void SetWidths()
    {
        // Room for the scroll bar is always kept, so that showing it never makes the columns too wide.
        int room=Width-SystemInformation.VerticalScrollBarWidth-(BorderStyle==BorderStyle.None?0:4),left=room;
        if(Shares.Length!=Columns.Count||Columns.Count==0||room<50)return;
        double total=Shares.Sum();
        for(int i=0;i<Columns.Count;i++)
        {
            int width=i==Columns.Count-1?left:(int)(room*Shares[i]/total);
            if(Columns[i].Width!=width)Columns[i].Width=width;
            left-=width;
        }
    }
    internal int[] Chosen=>[..SelectedIndices.Cast<int>()];
    internal void SetCount(int count)
    {
        // A shorter list with a selection past its end makes Windows ask for rows that are gone.
        if(count<VirtualListSize)SelectedIndices.Clear();
        VirtualListSize=count;
        Invalidate();
    }
    // Selecting thousands of rows one by one would take seconds.
    internal void SelectAll()
    {
        var item=new Item{State=2,StateMask=2};
        if(IsHandleCreated)SendMessageW(Handle,0x102B,-1,ref item);
        Invalidate();
    }
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Shelf.DarkBars(this);
        Shelf.DarkHead(this);
    }
    protected override void OnGotFocus(EventArgs e){base.OnGotFocus(e);Invalidate();}
    protected override void OnLostFocus(EventArgs e){base.OnLostFocus(e);Invalidate();}
}

// One of the two file lists.
internal sealed class FilePane : UserControl
{
    internal const string DragFormat="Lantern.RemoteFiles";
    static readonly FileRow Above=new("..",true,0,default);
    readonly TextBox address=FileLook.Field(new(){ForeColor=Color.White,AccessibleName="Folder path"});
    readonly Label foot=FileLook.Text("",FileLook.Muted);
    readonly Button up,top,send,find;
    readonly bool remote,linux,left;
    readonly Button? choose;
    bool between; // Neither side is this PC.
    // Opens the list of systems for this side.
    internal Action<Control>? Choose;
    readonly string owner;
    readonly ContextMenuStrip menu=Shelf.Dress(new ContextMenuStrip());
    internal readonly DarkList List=new(){AllowDrop=true,AllowColumnReorder=false,Tall=24,BackColor=Shelf.Pane};
    internal IFileSide? Side{get;private set;}
    internal string Folder{get;private set;}="";
    internal bool Loaded{get;private set;}
    internal FileRow[] Rows{get;private set;}=[];
    // Copy these rows of this pane to the other side.
    internal Action<(string Path,FileRow Row)[]>? Send;
    // Files dropped on this pane. The folder is where they should go.
    internal Action<string[]?,string>? Dropped;
    // A change that is not a copy. The last value says what went wrong.
    internal Action<string,string,string?>? Changed;
    FileListing? listing;
    int turn;
    bool dirty,loading;
    internal FilePane(string name,bool other,bool posix=false,bool first=false)
    {
        remote=other;linux=posix;owner=name;left=first;
        Dock=DockStyle.Fill;BackColor=Shelf.Back;Margin=Padding.Empty;DoubleBuffered=true;
        int S(int v)=>v*DeviceDpi/96;
        Padding=new(S(12),S(10),S(12),S(6));
        SetStyle(ControlStyles.ResizeRedraw,true);
        Paint+=(_,e)=>Shelf.Fill(e.Graphics,new RectangleF(0,0,Width-1,Height-1),Shelf.S(this,14),Shelf.Pane);
        List.AccessibleName="Files on "+name;
        var table=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Margin=Padding.Empty,BackColor=Shelf.Pane};
        table.RowStyles.Add(new(SizeType.AutoSize));table.RowStyles.Add(new(SizeType.AutoSize));
        table.RowStyles.Add(new(SizeType.Percent,100));table.RowStyles.Add(new(SizeType.AutoSize));
        var title=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=6,RowCount=1,Margin=Padding.Empty};
        title.ColumnStyles.Add(new(SizeType.Percent,100));
        for(int i=0;i<5;i++)title.ColumnStyles.Add(new(SizeType.AutoSize));
        string text=(remote?"Remote:  ":"This PC:  ")+name;
        Control caption=FileLook.Text(text,Color.White);
        if(left)
        {
            caption=choose=FileLook.Button(text+"  ▾",()=>Choose?.Invoke(choose!));
            choose.Margin=new(0,2,0,2);choose.AccessibleName="System on the left: "+name;
        }
        up=FileLook.Mark(Shelf.Up,"Up",GoUp);
        top=FileLook.Mark(linux?Shelf.Home:Shelf.Disk,linux?"Home":"Drives",()=>_=Go(""));
        send=Shelf.Primary(FileLook.Button(left?remote?"Copy  →":"Upload  →":"←  Download",SendChosen));
        title.Controls.AddRange([caption,up,top,find=FileLook.Mark(Shelf.Search,"Find files…",()=>Find()),FileLook.Mark(Shelf.Refresh,"Refresh",()=>_=Refresh_()),send]);
        foot.Height=24;foot.Margin=new(0,2,0,2);
        table.Controls.AddRange([title,address,List,foot]);
        Controls.Add(table);
        if(linux)List.SetColumns(("Filename",25,false),("Filesize",12,true),("Filetype",12,false),("Last modified",23,false),("Permissions",15,false),("Owner",13,false));
        else List.SetColumns(("Filename",34,false),("Filesize",15,true),("Filetype",21,false),("Last modified",30,false));
        List.SortColumn=0;
        List.Cell=Cell;
        List.Picture=i=>i<Rows.Length?ShellIcons.Get(Rows[i]).Icon:null;
        List.ColumnClick+=(_,e)=>{
            List.Reverse=List.SortColumn==e.Column&&!List.Reverse;List.SortColumn=e.Column;
            Arrange(Chosen.Select(r=>r.Name).ToHashSet());
        };
        List.DoubleClick+=(_,_)=>Open();
        List.SelectedIndexChanged+=(_,_)=>Describe();
        List.VirtualItemsSelectionRangeChanged+=(_,_)=>Describe();
        List.KeyDown+=(_,e)=>{
            switch(e.KeyData)
            {
                case Keys.Enter:Open();break;
                case Keys.Back:GoUp();break;
                case Keys.F5:_=Refresh_();break;
                case Keys.F2:Rename();break;
                case Keys.Delete:_=Delete();break;
                case Keys.Control|Keys.A:List.SelectAll();Describe();break;
                case Keys.Control|Keys.F:Find();break;
                default:return;
            }
            e.Handled=e.SuppressKeyPress=true;
        };
        List.SearchForVirtualItem+=(_,e)=>{
            for(int n=0;n<Rows.Length;n++)
            {
                int i=(e.StartIndex+n)%Rows.Length;
                if(Rows[i].Name.StartsWith(e.Text??"",StringComparison.CurrentCultureIgnoreCase)){e.Index=i;return;}
            }
        };
        List.MouseUp+=(_,e)=>{if(e.Button==MouseButtons.Right)ShowMenu(e.Location);};
        address.KeyDown+=(_,e)=>{
            if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;_=Go(address.Text.Trim());}
            else if(e.KeyCode==Keys.Escape){e.SuppressKeyPress=true;address.Text=Folder;}
        };
        List.ItemDrag+=(_,_)=>{
            var rows=Chosen;
            if(rows.Length==0||Folder=="")return;
            // Files of this PC also work in Explorer and other programs.
            var data=remote?new DataObject(DragFormat,left?"left":"right"):new DataObject(DataFormats.FileDrop,rows.Select(r=>Side!.Join(Folder,r.Name)).ToArray());
            List.DoDragDrop(data,DragDropEffects.Copy);
        };
        List.DragOver+=(_,e)=>{
            string? target=DropFolder(e,out int row);
            e.Effect=target==null?DragDropEffects.None:DragDropEffects.Copy;
            Mark(target==null?-1:row);
        };
        List.DragLeave+=(_,_)=>Mark(-1);
        List.DragDrop+=(_,e)=>{
            string? target=DropFolder(e,out int _);
            Mark(-1);
            if(target!=null)Dropped?.Invoke(left?null:e.Data?.GetData(DataFormats.FileDrop) as string[],target);
        };
        Disposed+=(_,_)=>menu.Dispose();
        SetButtons();
    }
    void Mark(int row){if(List.Highlight==row)return;List.Highlight=row;List.Invalidate();}
    // The folder under the pointer, or else the open one. Null when nothing can go there.
    string? DropFolder(DragEventArgs e,out int row)
    {
        row=-1;
        if(!Loaded||Side==null||e.Data is not {} data||!(data.GetData(DragFormat) is string from?from==(left?"right":"left"):!left&&data.GetDataPresent(DataFormats.FileDrop)))return null;
        var at=List.PointToClient(new(e.X,e.Y));
        if(List.GetItemAt(at.X,at.Y) is {} item&&item.Index<Rows.Length&&Rows[item.Index].Folder&&Rows[item.Index]!=Above)
        {row=item.Index;return Side.Join(Folder,Rows[row].Name);}
        return Folder==""?null:Folder;
    }
    (string,Color) Cell(int i,int column)
    {
        if(i>=Rows.Length)return ("",Color.White);
        var r=Rows[i];
        var color=(r.Attributes&(FileAttributes.Hidden|FileAttributes.System))!=0?FileLook.Muted:Color.White;
        if(r==Above)return (column==0?"..":"",Color.White);
        return (column switch{
            0=>r.Name,
            1=>r.Note!=null?$"{r.Size/1073741824d:N1} GB":r.Folder?"":r.Size.ToString("N0"),
            2=>r.Note??(r.Link?"Link to a folder":ShellIcons.Get(r).Type),
            4=>r.Rights??"",
            5=>r.Owner??"",
            _=>r.Modified.Year<1602?"":r.Modified.ToLocalTime().ToString("G")},column==0?color:FileLook.Muted);
    }
    internal FileRow[] Chosen=>[..List.Chosen.Where(i=>i<Rows.Length).Select(i=>Rows[i]).Where(r=>r!=Above)];
    void Describe()
    {
        SetButtons();
        if(loading||listing==null)return;
        var chosen=Chosen;
        var of=chosen.Length>0?chosen:listing.Rows;
        int folders=of.Count(r=>r.Folder),files=of.Length-folders;
        static string Count(int n,string one,string many)=>n==1?"1 "+one:$"{n:N0} {many}";
        string text=Folder==""?Count(folders,"drive","drives"):$"{Count(files,"file","files")} and {Count(folders,"folder","folders")}";
        if(files>0)text+=$". Total size: {of.Where(r=>!r.Folder).Sum(r=>r.Size):N0} bytes";
        foot.ForeColor=listing.Partial?FileLook.Amber:FileLook.Muted;
        foot.Text=(chosen.Length>0?"Selected ":"")+text+(listing.Partial?"   •   Some items could not be listed":"");
    }
    void SetButtons()
    {
        up.Enabled=Loaded&&Side?.Up(Folder)!=null;
        top.Enabled=Loaded&&Folder!="";
        find.Enabled=Loaded;
        send.Enabled=Loaded&&Folder!=""&&Chosen.Length>0;
    }
    // With another system on the left, files are copied from one to the other, not to or from this PC.
    internal void Between(bool two)
    {
        between=two;
        send.Text=left?remote?"Copy  →":"Upload  →":two?"←  Copy":"←  Download";
    }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool CanChoose{set{if(choose!=null)choose.Enabled=value;}}
    internal void Say(string text,Color color){foot.ForeColor=color;foot.Text=text;}
    internal void Use(IFileSide side,string start){Side=side;_=Go(start);}
    internal async Task Go(string path,string? select=null)
    {
        if(Side==null)return;
        int mine=++turn;
        loading=true;dirty=false;
        bool same=Loaded&&path==Folder;
        var keep=same?Chosen.Select(r=>r.Name).ToHashSet():select==null?[]:new HashSet<string>{select};
        int first=same&&Rows.Length>0?List.TopItem?.Index??0:0;
        if(!same)Say("Opening…",FileLook.Muted);
        FileListing next;
        try{next=await Task.Run(()=>Side.Browse(path,CancellationToken.None));}
        catch(Exception ex)
        {
            if(mine!=turn||IsDisposed)return;
            loading=false;
            address.Text=Folder;
            Say(FileText.Explain(ex),FileLook.Amber);
            return;
        }
        if(mine!=turn||IsDisposed)return;
        loading=false;Loaded=true;
        listing=next;Folder=next.Path;address.Text=Folder;
        Shelf.Hint(address,linux?"":"All drives");
        Arrange(keep);
        if(same&&first<Rows.Length)List.TopItem=List.Items[first];
        else if(List.Chosen is [var at,..])List.EnsureVisible(at);
        else if(Rows.Length>0)List.EnsureVisible(0);
        Describe();
    }
    Task Refresh_()=>Go(Folder);
    void GoUp()
    {
        if(Side?.Up(Folder) is not {} parent)return;
        string name=Side.NameOf(Folder);
        _=Go(parent,name==""?Folder:name);
    }
    void Arrange(HashSet<string> select)
    {
        if(listing==null)return;
        object Key(FileRow r)=>List.SortColumn switch{1=>r.Size,3=>r.Modified,2=>r.Note??ShellIcons.Get(r).Type,4=>r.Rights??"",5=>r.Owner??"",_=>r.Name};
        var compare=Comparer<object>.Create((a,b)=>a is string x&&b is string y?StringComparer.CurrentCultureIgnoreCase.Compare(x,y):Comparer<object>.Default.Compare(a,b));
        var folders=listing.Rows.OrderByDescending(r=>r.Folder);
        var sorted=(List.Reverse?folders.ThenByDescending(Key,compare):folders.ThenBy(Key,compare)).ThenBy(r=>r.Name,StringComparer.CurrentCultureIgnoreCase);
        List.SelectedIndices.Clear();
        Rows=[..Side?.Up(Folder)==null?Array.Empty<FileRow>():[Above],..sorted];
        List.SetCount(Rows.Length);
        if(select.Count>0)for(int i=0;i<Rows.Length;i++)if(select.Contains(Rows[i].Name)&&Rows[i]!=Above)List.SelectedIndices.Add(i);
        if(!linux)List.Shares=Folder==""?[24,18,48,10]:[34,15,21,30]; // Drives have a longer description and no date.
        List.Fit();
    }
    void Open()
    {
        if(List.Chosen is not [var i]||i>=Rows.Length||Side==null)return;
        var row=Rows[i];
        if(row==Above)GoUp();
        else if(row.Folder)_=Go(Side.Join(Folder,row.Name));
        else SendChosen();
    }
    internal (string Path,FileRow Row)[] Items=>Folder==""?[]:[..Chosen.Select(r=>(Side!.Join(Folder,r.Name),r))];
    internal void SendChosen(){if(Items is {Length:>0} items)Send?.Invoke(items);}
    internal string SendText=>send.Text;
    internal FindWindow? Finder{get;private set;}
    internal void Find()
    {
        if(Side==null||!Loaded)return;
        if(Finder is {IsDisposed:false}){Finder.Activate();return;}
        Finder=new(this,owner,linux);
        Finder.Opacity=FindForm()!.Opacity;Finder.ShowInTaskbar=Finder.Opacity>0;
        Finder.Show(FindForm());
    }
    // Shows new files soon after they arrive, without listing the folder again for each one.
    internal void Arrived(string folder){if(folder.Equals(Folder,Same))dirty=true;}
    StringComparison Same=>linux?StringComparison.Ordinal:StringComparison.OrdinalIgnoreCase;
    internal void Tick(){if(dirty&&!loading&&Loaded)_=Refresh_();}

    void ShowMenu(Point at)
    {
        while(menu.Items.Count>0)menu.Items[0].Dispose();
        var rows=Chosen;
        bool inFolder=Loaded&&Folder!="",some=inFolder&&rows.Length>0;
        void Add(string label,bool enabled,Action run){var item=menu.Items.Add(label);item.Enabled=enabled;item.Click+=(_,_)=>run();}
        Add(between||left&&remote?"Copy to the other side":remote?"Download":"Upload",some,SendChosen);
        if(rows is [{Folder:true}])Add("Open",Loaded,Open);
        menu.Items.Add(new ToolStripSeparator());
        Add("New folder…",inFolder,NewFolder);
        Add("Rename…",inFolder&&rows.Length==1,Rename);
        Add("Delete…",some,()=>_=Delete());
        menu.Items.Add(new ToolStripSeparator());
        Add("Copy path",some,()=>{try{Clipboard.SetText(string.Join("\r\n",rows.Select(r=>Side!.Join(Folder,r.Name))));}catch(ExternalException){}});
        Add("Find files…",Loaded,Find);
        Add("Refresh",Side!=null,()=>_=Refresh_());
        menu.Show(List,at);
    }
    internal async Task Change(string what,string detail,Func<IFileSide,Task> work,string? select)
    {
        if(Side is not {} side)return;
        string where=Folder;
        string? problem=null;
        try{await Task.Run(()=>work(side));}
        catch(Exception ex){problem=FileText.Explain(ex);}
        Changed?.Invoke(what,detail,problem);
        if(IsDisposed)return;
        if(Folder==where)await Go(where,select);
        if(problem!=null&&!IsDisposed)Say(problem,FileLook.Amber);
    }
    void NewFolder()
    {
        if(Folder==""||FilePrompt.Ask(this,"New folder","Name","") is not {} name)return;
        if(!GoodName(name))return;
        string path=Side!.Join(Folder,name);
        if(Rows.Any(r=>r.Name.Equals(name,Same))){Say("That name is already in use.",FileLook.Amber);return;}
        _=Change("Create folder "+name,path,s=>s.MakeFolder(path,default),name);
    }
    void Rename()
    {
        if(Folder==""||Chosen is not [var row]||FilePrompt.Ask(this,"Rename","New name",row.Name) is not {} name||name==row.Name||!GoodName(name))return;
        string from=Side!.Join(Folder,row.Name),to=Side.Join(Folder,name);
        _=Change($"Rename {row.Name} to {name}",$"{from} to {to}",s=>s.Rename(from,to,default),name);
    }
    bool GoodName(string name)
    {
        if(name is not ("." or "..")&&!name.Contains('/')&&(linux||!name.Contains('\\')))return true;
        Say((linux?"Linux":"Windows")+" does not allow that name.",FileLook.Amber);
        return false;
    }
    async Task Delete()
    {
        var rows=Chosen;
        if(Folder==""||rows.Length==0)return;
        string what=rows.Length==1?$"“{rows[0].Name}”"+(rows[0].Link?" (only the link)":rows[0].Folder?" and everything in it":""):$"these {rows.Length:N0} items"+(rows.Any(r=>r.Folder)?", including everything inside the folders":"");
        string how=linux?$"This cannot be undone. {owner} keeps no copy.":remote?$"This cannot be undone. {owner} does not keep them in its Recycle Bin.":"They go to the Recycle Bin when the drive has one. Otherwise they are gone.";
        if(LanternBox.Show(FindForm(),$"Delete {what}?\n\n{Folder}\n\n{how}",remote?"Delete on "+owner:"Delete on this PC",
            MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        var paths=rows.Select(r=>Side!.Join(Folder,r.Name)).ToArray();
        Say("Deleting…",FileLook.Muted);
        await Change(rows.Length==1?$"Delete {(rows[0].Folder?"folder ":"")}{rows[0].Name}":$"Delete {rows.Length:N0} items",string.Join(", ",paths),async s=>{
            var failed=new List<string>();
            foreach(string path in paths)
                try{await s.Delete(path,default);}
                catch(Exception ex)when(ex is not OperationCanceledException){failed.Add(s.NameOf(path)+": "+FileText.Explain(ex));}
            if(failed.Count>0)throw new FileProblem((failed.Count==1?"":$"{failed.Count} items were not deleted. ")+failed[0]);
        },null);
    }
}

internal static class FilePrompt
{
    sealed class NameDialog : SupportForm
    {
        internal readonly TextBox Box;
        internal NameDialog(string title,string label,string value,int longest,string done):base(title,150,420)
        {
            Text=title;MinimizeBox=false;ShowInTaskbar=false;StartPosition=FormStartPosition.CenterParent;
            Head("",title);
            Box=Input(label);Box.MaxLength=longest;Box.Text=value;
            Button ok=Make(done,(_,_)=>DialogResult=DialogResult.OK,true),no=Make("Cancel",(_,_)=>DialogResult=DialogResult.Cancel);
            Foot(no,ok);
            AcceptButton=ok;CancelButton=no;
            // Renaming usually keeps the file extension.
            Shown+=(_,_)=>{int dot=value.LastIndexOf('.');Box.Focus();Box.Select(0,dot>0?dot:value.Length);};
        }
    }
    internal static string? Ask(Control owner,string title,string label,string value,int longest=255)
    {
        using var form=new NameDialog(title,label,value,longest,value==""?"Create":"Rename");
        return form.ShowDialog(owner.FindForm())==DialogResult.OK&&form.Box.Text.Trim() is {Length:>0} text?text:null;
    }
    sealed class TakenDialog : SupportForm
    {
        internal readonly CheckBox All;
        internal TakenDialog(FileJob job,FileRow old):base("File already exists",300)
        {
            Text="File already exists";MinimizeBox=false;ShowInTaskbar=false;StartPosition=FormStartPosition.CenterParent;
            static string About(long size,DateTime at)=>$"{size:N0} bytes"+(at.Year<1602?"":"   •   "+at.ToLocalTime().ToString("G"));
            Head(Shelf.Page,"Overwrite this file?",$"{job.Name} is already in {(job.Folder.Length<=46?job.Folder:job.Folder[..3]+"…"+job.Folder[^40..])}");
            void Fact(string label,string text)
            {
                Place(new Label{Text=label,ForeColor=Shelf.Muted,TextAlign=ContentAlignment.MiddleLeft},22,Y,100,24);
                Place(new Label{Text=text,ForeColor=Color.White,TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true},124,Y,412,24);
                Y+=28;
            }
            Fact("There now",About(old.Size,old.Modified));Fact("New file",About(job.Size,job.Modified));
            Y+=8;
            All=Tick("Do the same for the other files in the queue");
            Button over=Shelf.Danger(Make("Overwrite",(_,_)=>DialogResult=DialogResult.Yes)),skip=Make("Skip",(_,_)=>DialogResult=DialogResult.No,true);
            Foot(over,skip);
            AcceptButton=skip;CancelButton=skip;ActiveControl=skip;
        }
    }
    internal static Form Taken(FileJob job,FileRow old,out CheckBox all)
    {
        var form=new TakenDialog(job,old);
        all=form.All;
        return form;
    }
}

// Another system for the left side. Join connects, hands over its files and returns when that is over.
// Its InvalidDataException says what went wrong.
internal sealed record FilePartner(string Name,bool Posix,Func<CancellationTokenSource,Func<IFileSide,Func<bool>,string,CancellationToken,Task>,Task> Join,string Key="");

// This PC on the left, the paired PC on the right and the queue below, in the way FileZilla is laid out.
internal sealed class FileTransferWindow : Form
{
    readonly string name;
    readonly CancellationTokenSource session;
    readonly Func<bool> closed;
    // The left side is this PC, or another system after choosing one there.
    FilePane here;
    readonly FilePane there;
    readonly LocalSide local=new(network:true,recycle:true);
    readonly DarkList jobs=new(){Tall=26};
    readonly Label info,summary;
    readonly Button cancel,cancelAll,retry,clear;
    readonly FileQueue queue;
    readonly SplitContainer halves=new(){Dock=DockStyle.Fill,SplitterWidth=12,Margin=Padding.Empty},parts=new(){Dock=DockStyle.Fill,Orientation=Orientation.Horizontal,SplitterWidth=12,FixedPanel=FixedPanel.Panel2,Margin=Padding.Empty};
    readonly System.Windows.Forms.Timer tick=new(){Interval=250};
    IFileSide? remote;
    // Every system that could go on the left.
    internal Func<FilePartner[]>? Systems;
    FilePartner? partner;
    IFileSide? partnerSide;
    Func<bool> partnerClosed=()=>false;
    CancellationTokenSource? partnerStop;
    Task partnerRun=Task.CompletedTask;
    string rightRights="";
    // For copies that were interrupted: the system on the right, and where the list is kept.
    internal string Key="";
    internal string? Store;
    internal bool FindFirst;
    UnfinishedJob[] offered=[];
    readonly TableLayoutPanel offer=new(){Dock=DockStyle.Top,AutoSize=true,ColumnCount=3,RowCount=1,Margin=Padding.Empty,Visible=false};
    readonly Label offerText=FileLook.Text("",FileLook.Amber);
    long lastKept;
    bool switching;
    readonly bool linux;
    int ticks;
    bool ending;
    // Bytes copied at recent moments, for the speed.
    readonly Queue<(long At,long Bytes)> pace=new();
    long finished;
    int S(int v)=>v*DeviceDpi/96;
    // The invisible test window leaves the keyboard with whoever is typing.
    protected override bool ShowWithoutActivation=>Opacity==0;
    internal FileTransferWindow(string pc,CancellationTokenSource c,Func<bool> peerClosed,bool posix=false)
    {
        linux=posix;name=pc;session=c;closed=peerClosed;
        Text=$"Lantern  •  File transfer  •  {pc}";
        Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Font=new Font("Segoe UI",9.5f);BackColor=FileLook.Base;ForeColor=Color.White;
        StartPosition=FormStartPosition.CenterScreen;
        ClientSize=new(S(posix?1400:1240),S(740));MinimumSize=new(S(860),S(480));
        Padding=new(S(16),S(10),S(16),S(10));
        here=new(Environment.MachineName,false,first:true);there=new(pc,true,linux);
        queue=new(Taken,Changed,session.Token);

        var bar=new TableLayoutPanel{Dock=DockStyle.Top,AutoSize=true,ColumnCount=2,RowCount=1,Margin=Padding.Empty};
        bar.ColumnStyles.Add(new(SizeType.Percent,100));bar.ColumnStyles.Add(new(SizeType.AutoSize));
        info=FileLook.Text(linux?"Signing in to "+pc+"…":"Waiting for the Lantern service on "+pc+"…",FileLook.Amber);
        var end=Shelf.Danger(FileLook.Button("End session",Close,Shelf.Close));
        end.Margin=new(8,2,0,S(8));info.Margin=new(0,0,0,S(6));
        bar.Controls.AddRange([info,end]);

        var bottom=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=2,Margin=Padding.Empty};
        bottom.RowStyles.Add(new(SizeType.AutoSize));bottom.RowStyles.Add(new(SizeType.Percent,100));
        var tools=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=5,RowCount=1,Margin=Padding.Empty};
        tools.ColumnStyles.Add(new(SizeType.Percent,100));
        for(int i=0;i<4;i++)tools.ColumnStyles.Add(new(SizeType.AutoSize));
        summary=FileLook.Text("",FileLook.Muted);
        cancel=Shelf.Quiet(FileLook.Button("Cancel selected",()=>queue.Cancel(Picked())));
        cancelAll=Shelf.Quiet(FileLook.Button("Cancel all",()=>queue.Cancel(queue.Jobs)));
        retry=FileLook.Button("Try failed again",()=>queue.Retry());
        clear=FileLook.Button("Clear finished",()=>{Record(true,false);queue.Clear();});
        tools.Controls.AddRange([summary,cancel,cancelAll,retry,clear]);
        jobs.SetColumns(("Local file",32,false),("",5,false),("Remote file",32,false),("Size",11,true),("Progress",11,false),("Status",17,false));
        jobs.AccessibleName="Transfer queue";
        jobs.Cell=JobCell;jobs.BarColumn=4;jobs.Paths=true;
        jobs.Bar=i=>i<queue.Jobs.Count&&queue.Jobs[i] is {State:JobState.Running,IsFolder:false} j?(double)Interlocked.Read(ref j.Copied)/Math.Max(1,j.Size):null;
        jobs.KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Delete){e.Handled=true;queue.Cancel(Picked());}else if(e.KeyData==(Keys.Control|Keys.A)){e.SuppressKeyPress=true;jobs.SelectAll();}};
        bottom.Controls.AddRange([tools,jobs]);

        halves.BackColor=parts.BackColor=FileLook.Base;
        halves.Panel1.Controls.Add(here);halves.Panel2.Controls.Add(there);
        parts.Panel1.Controls.Add(halves);parts.Panel2.Controls.Add(bottom);
        offer.ColumnStyles.Add(new(SizeType.Percent,100));offer.ColumnStyles.Add(new(SizeType.AutoSize));offer.ColumnStyles.Add(new(SizeType.AutoSize));
        offer.Controls.AddRange([offerText,FileLook.Button("Continue",Continue),FileLook.Button("Discard",()=>_=DropOffer())]);
        Controls.Add(parts);Controls.Add(offer);Controls.Add(bar);
        FileLook.DarkTitle(this);
        Load+=(_,_)=>{halves.SplitterDistance=(halves.Width-halves.SplitterWidth)/2;parts.SplitterDistance=Math.Max(S(200),parts.Height-S(190));};
        // Keep the two lists the same size when the window grows.
        double share=0.5;
        halves.SplitterMoved+=(_,_)=>{if(halves.ContainsFocus||halves.Capture)share=(double)halves.SplitterDistance/Math.Max(1,halves.Width);};
        halves.Resize+=(_,_)=>{int at=(int)(halves.Width*share);if(at>halves.Panel1MinSize&&at<halves.Width-halves.Panel2MinSize-halves.SplitterWidth)halves.SplitterDistance=at;};

        Wire(here);
        there.Send=items=>Download(items,here.Folder);
        there.Dropped=(paths,folder)=>{if(paths==null)SendLeft(here.Items,folder);else _=Drop(paths,folder);};
        there.Changed=(what,detail,problem)=>ActivityLog.Add(ActivityLog.Files,name,what,problem??"Done",problem!=null,detail);
        tick.Tick+=(_,_)=>Tick();
        tick.Start();
        FormClosing+=(_,e)=>{
            if(ending)return;
            if(remote!=null&&queue.Waiting>0&&LanternBox.Show(this,$"{Files(queue.Waiting)} not finished. End the session anyway?\n\nLantern keeps what was copied so far and offers to continue next time.",
                "End session",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes){e.Cancel=true;return;}
            ending=true;
            End();
        };
        here.Use(local,Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        ShowQueue();
    }
    void End(){try{session.Cancel();}catch(ObjectDisposedException){}}
    void Wire(FilePane pane)
    {
        string system=partner?.Name??Environment.MachineName;
        pane.Send=items=>SendLeft(items,there.Folder);
        pane.Dropped=(_,folder)=>Download(there.Items,folder);
        pane.Changed=(what,detail,problem)=>ActivityLog.Add(ActivityLog.Files,system,what,problem??"Done",problem!=null,detail);
        pane.Choose=ChooseLeft;
    }
    void SendLeft((string Path,FileRow Row)[] items,string folder)
    {
        IFileSide from=partner==null?local:partnerSide!;
        if(from==null){Say("Not connected yet.");return;}
        Upload(items,folder,from);
    }
    void ChooseLeft(Control button)
    {
        if(Systems==null)return;
        var menu=Shelf.Dress(new ContextMenuStrip());
        void Add(string label,FilePartner? next)
        {
            var item=menu.Items.Add(label);
            item.Click+=(_,_)=>_=Pick(next);
        }
        Add("This PC:  "+Environment.MachineName,null);
        var others=Systems();
        if(others.Length>0)menu.Items.Add(new ToolStripSeparator());
        foreach(var o in others)Add(o.Name+(o.Posix?"  •  SSH":""),o);
        menu.Closed+=(_,_)=>BeginInvoke(menu.Dispose);
        menu.Show(button,new Point(0,button.Height));
    }
    // Puts another system on the left, or this PC again.
    internal async Task Pick(FilePartner? next)
    {
        if(remote==null){Say("Not connected yet.");return;}
        if(queue.Waiting>0){Say("Finish or cancel the transfers in the queue first.");return;}
        if(next==null&&partner==null)return;
        if(switching)return;
        switching=true;here.CanChoose=false;
        KeepUnfinished();offered=[];ShowOffer();
        Record(true,false);queue.Clear();
        StopPartner();
        try{await partnerRun;}finally{switching=false;}
        if(ending||IsDisposed||session.IsCancellationRequested)return;
        partner=next;
        var pane=next==null?new FilePane(Environment.MachineName,false,first:true):new FilePane(next.Name,true,next.Posix,true);
        var old=here;
        here=pane;
        Wire(pane);
        halves.Panel1.Controls.Add(pane);halves.Panel1.Controls.Remove(old);old.Dispose();
        there.Between(next!=null);
        jobs.Columns[0].Text=next==null?"Local file":"File on "+next.Name;
        jobs.Columns[2].Text=next==null?"Remote file":"File on "+name;
        if(next==null)pane.Use(local,Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        else{pane.Say("Connecting…",FileLook.Amber);partnerRun=Run(next);}
        ShowInfo();ShowQueue();
    }
    void StopPartner(){try{partnerStop?.Cancel();}catch(ObjectDisposedException){}}
    // Only the Controller has both connections. The two systems never talk to each other.
    async Task Run(FilePartner next)
    {
        using var c=CancellationTokenSource.CreateLinkedTokenSource(session.Token);
        partnerStop=c;
        bool reached=false;
        string? problem=null;
        try
        {
            await next.Join(c,async(side,gone,rights,ct)=>{
                reached=true;
                partnerSide=side;partnerClosed=gone;
                here.Use(side,"");
                ShowInfo();Offer();
                try{await Task.Delay(Timeout.Infinite,ct);}
                finally
                {
                    partnerSide=null;partnerClosed=()=>false;
                    // Gives an interrupted copy the moment it needs to remove its partial file.
                    await Task.WhenAny(queue.Idle,Task.Delay(3000,CancellationToken.None));
                    if(!switching)KeepUnfinished();
                }
            });
        }
        catch(OperationCanceledException){}
        catch(InvalidDataException ex){problem=ex.Message;}
        catch(Exception ex)when(ex is not OutOfMemoryException){} // Said below.
        finally{partnerStop=null;}
        if(ending||IsDisposed||session.IsCancellationRequested||partner!=next)return;
        if(switching)return; // Another choice is already under way.
        Say(reached?$"The connection to {next.Name} ended. Choose it again on the left to go on.":(problem?.Split('\n')[0]??$"Not connected to {next.Name}."));
        here.Say("Not connected",FileLook.Amber);
        if(problem!=null&&!reached)LanternBox.Show(this,problem,"Could not connect to "+next.Name,MessageBoxButtons.OK,MessageBoxIcon.Warning);
    }
    void ShowInfo()
    {
        info.ForeColor=FileLook.Good;
        if(partner==null){info.Text=$"Connected to {name}   •   {rightRights}";return;}
        if(partnerSide==null){info.ForeColor=FileLook.Amber;info.Text=$"Connecting to {partner.Name}…";return;}
        info.Text=$"Connected to {partner.Name} and {name}. Files pass through this PC and are not kept here.";
    }
    static string Files(int n)=>n==1?"1 transfer is":$"{n:N0} transfers are";
    FileJob[] Picked()=>[..jobs.Chosen.Where(i=>i<queue.Jobs.Count).Select(i=>queue.Jobs[i])];

    internal async Task Run(Stream stream,CancellationToken ct)
    {
        await Serve(await RemoteSide.Greet(stream,name,session,ct),"all drives",ct);
    }
    internal async Task Serve(IFileSide side,string rights,CancellationToken ct)
    {
        remote=side;
        rightRights=rights;ShowInfo();
        there.Use(remote,"");
        Offer();
        int left=0;
        try{await Task.Delay(Timeout.Infinite,ct);}
        finally
        {
            left=queue.Waiting;
            tick.Stop();
            // Gives an interrupted download the moment it needs to remove its partial file.
            await Task.WhenAny(queue.Idle,Task.Delay(3000,CancellationToken.None));
            // Its connection shares the pairing profile with this one.
            await Task.WhenAny(partnerRun,Task.Delay(5000,CancellationToken.None));
            KeepUnfinished();
            Record(true,true);
            if(!ending&&left>0)throw new InvalidDataException($"The connection to {name} ended. {Files(left)} not finished.\n\nConnect again and choose Continue. Lantern goes on where it stopped.");
        }
    }
    void Tick()
    {
        ticks++;
        if(queue.Current!=null){jobs.Invalidate();ShowSummary();}
        if(ticks%4==0){here.Tick();there.Tick();}
        if(FindFirst&&there.Loaded){FindFirst=false;there.Find();}
        // Also for a PC that loses its power in the middle of a copy.
        if(queue.Current!=null&&Environment.TickCount64-lastKept>(queue.Jobs.Count>2000?60_000:5_000))KeepUnfinished();
        if(partnerSide is {} other)
        {
            if(ticks%80==0&&other is RemoteSide second)_=second.KeepAlive();
            else if(other is RemoteSide idle?idle.Closed(partnerClosed):partnerClosed())StopPartner();
        }
        if(remote==null)return;
        if(ticks%80==0&&remote is RemoteSide link)_=link.KeepAlive();
        // End at once when the other PC ends the session, without waiting for the next request.
        else if(remote is RemoteSide busy?busy.Closed(closed):closed())End();
    }

    void Upload(IEnumerable<(string Path,FileRow Row)> items,string folder,IFileSide from)
    {
        if(remote==null||!there.Loaded){Say("Not connected yet.");return;}
        if(folder==""){Say(linux?"Open a folder first.":"Open a drive on "+name+" first.");return;}
        queue.Add(items.Select(i=>new FileJob(from,remote,i.Path,folder,i.Row.Name,i.Row.Folder,i.Row.Size,true){Modified=i.Row.Modified,Origin=LeftKey,Between=from==local?null:(partner!.Name,name)}));
    }
    void Download((string Path,FileRow Row)[] items,string folder)
    {
        if(remote==null||items.Length==0)return;
        IFileSide to=partner==null?local:partnerSide!;
        if(to==null){Say("Not connected yet.");return;}
        if(folder==""){Say(partner==null?"Open a drive on this PC first.":partner.Posix?"Open a folder first.":"Open a drive on "+partner.Name+" first.");return;}
        queue.Add(items.Select(i=>new FileJob(remote,to,i.Path,folder,i.Row.Name,i.Row.Folder,i.Row.Size,false){Modified=i.Row.Modified,Origin=Key,Between=partner==null?null:(name,partner.Name)}));
    }
    async Task Drop(string[] paths,string folder)
    {
        var items=await Task.Run(()=>paths.Where(p=>Path.GetDirectoryName(p)!=null).Select(p=>{
            bool dir=Directory.Exists(p);
            var file=new FileInfo(p);
            return (p,new FileRow(Path.GetFileName(p),dir,!dir&&file.Exists?file.Length:0,file.LastWriteTimeUtc));
        }).ToArray());
        if(!IsDisposed)Upload(items,folder,local);
    }
    void Say(string text){info.ForeColor=FileLook.Amber;info.Text=text;}
    Task<(TakenChoice,bool)> Taken(FileJob job,FileRow old)
    {
        if(IsDisposed)return Task.FromResult((TakenChoice.Skip,true));
        using var form=FilePrompt.Taken(job,old,out var all);
        // The session can end while the question is open.
        using var gone=session.Token.Register(()=>{try{form.BeginInvoke(form.Close);}catch(InvalidOperationException){}});
        var answer=form.ShowDialog(this);
        return Task.FromResult((answer==DialogResult.Yes?TakenChoice.Overwrite:TakenChoice.Skip,all.Checked));
    }
    void Changed(FileJob? job)
    {
        if(IsDisposed)return;
        if(job is {State:JobState.Done or JobState.Failed})
        {
            if(!job.IsFolder&&job.State==JobState.Done)finished+=job.Size;
            (job.Upload?there:here).Arrived(job.Folder);
        }
        if(job!=null)Record(false,false);
        if(job!=null&&queue.Waiting==0)KeepUnfinished();
        ShowQueue();
    }
    string LeftKey=>partner?.Key??"";
    // What still has to be copied between the two systems that are open, for the next time.
    void KeepUnfinished()
    {
        lastKept=Environment.TickCount64;
        if(Store==null||Key=="")return;
        UnfinishedCopies.Save(Store,LeftKey,Key,[..offered,..queue.Jobs.Where(j=>j.Open).Select(UnfinishedJob.Of)]);
    }
    void Offer()
    {
        offered=Store==null||Key==""?[]:UnfinishedCopies.Load(Store,LeftKey,Key);
        ShowOffer();
    }
    void ShowOffer()
    {
        offer.Visible=offered.Length>0;
        if(offered.Length>0)offerText.Text=$"{(offered.Length==1?$"The copy of {offered[0].Name} was":$"{offered.Length:N0} copies were")} not finished last time.";
    }
    bool Ready=>remote!=null&&(partner==null||partnerSide!=null);
    void Continue()
    {
        if(!Ready){Say("Not connected yet.");return;}
        var jobs=offered;offered=[];ShowOffer();
        IFileSide other=partner==null?local:partnerSide!;
        queue.Add(UnfinishedJob.Jobs(jobs,other,remote!,LeftKey,Key,partner==null?null:(partner.Name,name)));
        KeepUnfinished();
    }
    async Task DropOffer()
    {
        if(!Ready){Say("Not connected yet.");return;}
        if(LanternBox.Show(this,"Forget these copies and delete what was copied so far?\n\nThe originals and all finished files stay.","Discard unfinished copies",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes||!Ready)return;
        await DiscardOffer();
    }
    async Task DiscardOffer()
    {
        var jobs=offered;offered=[];ShowOffer();
        IFileSide other=partner==null?local:partnerSide!,far=remote!;
        KeepUnfinished();
        await Task.Run(async()=>{
            foreach(var j in jobs.Where(j=>j.Ticket!=null))
                try{await (j.Upload?far:other).Discard(j.Folder,j.Ticket!,default);}
                catch(Exception ex)when(ex is FileProblem or IOException or UnauthorizedAccessException or OperationCanceledException){}
        });
    }
    // One line in the activity log for each file or folder that was chosen, once all of it is done.
    // Partly: also folders that still have files waiting. Last: the session is over, so nothing follows.
    void Record(bool partly,bool last)
    {
        static bool Open(FileJob j)=>j.State is JobState.Waiting or JobState.Running;
        static FileJob Top(FileJob j)=>j.Within??j;
        var busy=partly?[]:queue.Jobs.Where(Open).Select(Top).ToHashSet();
        foreach(var group in queue.Jobs.Where(j=>!j.Logged&&(last||!Open(j))&&!busy.Contains(Top(j))).GroupBy(Top).ToArray())
        {
            var top=group.Key;
            var files=group.Where(j=>!j.IsFolder).ToArray();
            var failed=group.Where(j=>j.State==JobState.Failed).ToArray();
            int skipped=files.Count(j=>j.State==JobState.Skipped),canceled=files.Count(j=>j.State==JobState.Canceled),left=group.Count(Open);
            var copied=files.Where(j=>j.State==JobState.Done).ToArray();
            foreach(var j in group)j.Logged=true;
            // Skipped, or canceled before it began.
            if(copied.Length==0&&failed.Length==0&&!group.Any(j=>j.IsFolder&&j.State==JobState.Done||j.Copied>0))continue;
            var parts=new List<string>();
            if(top.IsFolder||copied.Length>0)parts.Add((top.IsFolder?copied.Length==1?"1 file, ":$"{copied.Length:N0} files, ":"Copied, ")+StageWindow.Amount(copied.Sum(j=>j.Size)));
            if(top.IsFolder)
            {
                if(failed.Length>0)parts.Add($"{failed.Length:N0} failed");
                if(skipped>0)parts.Add($"{skipped:N0} skipped");
                if(canceled>0)parts.Add($"{canceled:N0} canceled");
                if(left>0)parts.Add($"{left:N0} not finished");
            }
            else if(failed.Length>0)parts.Add("Failed. "+failed[0].Note);
            else if(canceled>0)parts.Add("Canceled");
            else if(left>0)parts.Add("Not finished");
            string what=(top.IsFolder?"folder ":"")+top.Name;
            // Between two other systems, both of them get a line.
            foreach(var (system,action) in top.Between is {} two?new[]{(two.From,$"Copy {what} to {two.To}"),(two.To,$"Copy {what} from {two.From}")}:[(name,(top.Upload?"Upload ":"Download ")+what)])
            ActivityLog.Add(ActivityLog.Files,system,action,string.Join(", ",parts),failed.Length>0||left>0,
                $"From {top.Source} to {top.Target}"+(top.IsFolder?string.Concat(failed.Take(10).Select(j=>$". {j.Name}: {j.Note}")):""));
        }
    }
    void ShowQueue()
    {
        if(jobs.VirtualListSize!=queue.Jobs.Count)jobs.SetCount(queue.Jobs.Count);else jobs.Invalidate();
        if(queue.Current is {} now&&!jobs.Focused&&queue.Jobs.IndexOf(now) is >=0 and var at)jobs.EnsureVisible(at);
        int waiting=queue.Waiting;
        cancel.Enabled=cancelAll.Enabled=waiting>0;
        retry.Enabled=queue.Jobs.Any(j=>j.State is JobState.Failed or JobState.Canceled);
        clear.Enabled=queue.Jobs.Count>waiting;
        ShowSummary();
    }
    void ShowSummary()
    {
        var list=queue.Jobs;
        if(queue.Current is not {} now)
        {
            pace.Clear();
            int done=list.Count(j=>j is {State:JobState.Done,IsFolder:false}),bad=list.Count(j=>j.State==JobState.Failed);
            summary.ForeColor=bad>0?FileLook.Bad:FileLook.Muted;
            summary.Text=list.Count==0?"Double-click a file, or drag it to the other side, to copy it.":$"{done:N0} copied"+(bad>0?$"   •   {bad:N0} failed":"")+(list.Count(j=>j.State==JobState.Skipped) is >0 and var skipped?$"   •   {skipped:N0} skipped":"");
            return;
        }
        if(now.Checking)
        {
            pace.Clear();
            summary.ForeColor=FileLook.Accent;summary.Text=$"Checking what is already there   •   {StageWindow.Amount(Interlocked.Read(ref now.Copied))}";
            return;
        }
        long at=Environment.TickCount64,bytes=finished+Interlocked.Read(ref now.Copied);
        // A retried file starts from zero, so older readings no longer count.
        if(pace.Count>0&&bytes<pace.Last().Bytes)pace.Clear();
        pace.Enqueue((at,bytes));
        while(pace.Count>2&&at-pace.Peek().At>5000)pace.Dequeue();
        var (from,start)=pace.Peek();
        double speed=at-from<500?0:(bytes-start)*1000d/(at-from);
        long rest=list.Where(j=>j is {IsFolder:false,State:JobState.Waiting or JobState.Running}).Sum(j=>j.Size)-Interlocked.Read(ref now.Copied);
        summary.ForeColor=FileLook.Accent;
        summary.Text=$"{queue.Waiting:N0} in the queue   •   {rest/1048576d:N1} MB left"+(speed>0?$"   •   {speed/1048576:N1} MB/s   •   about {Time(rest/speed)}":"");
    }
    static string Time(double seconds)=>seconds<60?$"{Math.Max(1,seconds):N0} s":seconds<3600?$"{seconds/60:N0} min":$"{seconds/3600:N1} h";
    (string,Color) JobCell(int i,int column)
    {
        if(i>=queue.Jobs.Count)return ("",Color.White);
        var j=queue.Jobs[i];
        if(column==5)return (j.State switch{
            JobState.Waiting=>"Waiting",JobState.Running=>j.IsFolder?"Opening folder":j.Checking?"Checking":j.Began>0?"Copying the rest":"Copying",JobState.Done=>j.IsFolder?"Folder ready":j.To.Posix?"Copied, size checked":j.From.Posix?"Copied":"Copied and checked",
            JobState.Skipped=>"Skipped",JobState.Failed=>"Failed",_=>"Canceled"}+(j is {State:JobState.Done,Began:>0}?$", continued at {100*j.Began/Math.Max(1,j.Size)} %":"")+(j.Note==""?"":". "+j.Note),
            j.State switch{JobState.Done=>j.Note==""?FileLook.Good:FileLook.Amber,JobState.Failed=>FileLook.Bad,JobState.Running=>FileLook.Accent,_=>FileLook.Muted});
        return (column switch{0=>j.Here,1=>j.Upload?"-->":"<--",2=>j.There,3=>j.IsFolder?"":j.Size.ToString("N0"),_=>""},column is 0 or 2?Color.White:FileLook.Muted);
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing)tick.Dispose();
        base.Dispose(disposing);
    }

    // The real window against the throwaway Linux server of the SSH test.
    internal static void CheckLinux(SftpSide side,Func<bool> closed,string local,string drop)
    {
        static void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Linux files: "+what);}
        using var c=new CancellationTokenSource(TimeSpan.FromSeconds(60));
        using var form=new FileTransferWindow("Throwaway",c,closed,true){Opacity=0,ShowInTaskbar=false};
        void Until(Func<bool> done,string what)
        {
            var clock=Stopwatch.StartNew();
            while(!done()){Require(clock.Elapsed.TotalSeconds<20,what);Application.DoEvents();Thread.Sleep(5);}
        }
        void Open(FilePane pane,string path){var go=pane.Go(path);Until(()=>go.IsCompleted,"opening "+path);Require(pane.Folder==path,"open folder "+pane.Folder);}
        void Pick(FilePane pane,params string[] names)
        {
            pane.List.SelectedIndices.Clear();
            foreach(string n in names)pane.List.SelectedIndices.Add(Array.FindIndex(pane.Rows,r=>r.Name==n));
        }
        void Copied(int failed){Until(()=>form.queue.Waiting==0&&form.queue.Idle.IsCompleted,"copy");Require(form.queue.Jobs.Count(j=>j.State==JobState.Failed)==failed,"failed copies: "+string.Join("; ",form.queue.Jobs.Select(j=>j.Name+" "+j.State+" "+j.Note)));}
        Directory.CreateDirectory(Path.Combine(local,"mods","deep"));
        File.WriteAllText(Path.Combine(local,"mods","deep","測試 b.txt"),"b");
        File.WriteAllBytes(Path.Combine(local,"world.dat"),new byte[3_000_000]);
        form.Show();
        var running=form.Serve(side,"signed in as root",c.Token);
        Until(()=>form.there.Loaded&&form.here.Loaded,"both sides open");
        Require(form.there.Folder=="/root","home folder");
        Open(form.here,local);Open(form.there,"/srv/game");
        Pick(form.here,"mods","world.dat");form.here.SendChosen();Copied(0);
        Until(()=>form.there.Rows.Any(r=>r.Name=="mods")&&form.there.Rows.Any(r=>r.Name=="world.dat"),"new files show by themselves");
        using(var image=new Bitmap(form.Width,form.Height))
        {
            form.DrawToBitmap(image,new(Point.Empty,image.Size));
            image.Save(Path.Combine(local,"..","files-linux.png"));
        }
        string back=Directory.CreateDirectory(Path.Combine(local,"back")).FullName;
        Open(form.here,back);
        Pick(form.there,"mods","start.sh");form.there.SendChosen();Copied(0);
        Require(File.ReadAllText(Path.Combine(back,"mods","deep","測試 b.txt"))=="b"&&File.Exists(Path.Combine(back,"start.sh")),"download");
        // Linux allows names that would mean another place on Windows.
        Open(form.there,"/srv/names");
        form.queue.Clear();
        Pick(form.there,"C:\\evil.txt","..\\evil.txt","a:b");form.there.SendChosen();Copied(3);
        Require(Directory.GetFiles(local,"*evil*",SearchOption.AllDirectories).Length==0,"names stay inside the folder");
        // A dropped connection ends the session.
        File.WriteAllText(drop,"");
        Until(()=>running.IsCompleted,"a lost connection ends the session");
        form.ending=true;
        try{running.GetAwaiter().GetResult();}catch(OperationCanceledException){}
    }
    // The real window, protocol and file handling, joined by a local pipe instead of the network.
    internal static void CheckUi()
    {
        var root=Directory.CreateTempSubdirectory("LanternFiles");
        // A stuck check says where it is and ends by itself.
        using var watchdog=new System.Threading.Timer(_=>{
            Console.Error.WriteLine("File transfer check stuck at: "+step+". Open windows: "+string.Join(", ",Application.OpenForms.Cast<Form>().Select(f=>f.Text)));
            Environment.Exit(3);
        },null,60000,Timeout.Infinite);
        try{Check(root.FullName);}
        finally
        {
            foreach(var f in root.EnumerateFiles("*",SearchOption.AllDirectories))f.Attributes=FileAttributes.Normal;
            root.Delete(true);
        }
    }
    static volatile string step="start";
    static void Check(string root)
    {
        static void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("File transfer: "+what);}
        string left=Directory.CreateDirectory(Path.Combine(root,"left")).FullName,right=Directory.CreateDirectory(Path.Combine(root,"right")).FullName;
        string At(string side,params string[] parts)=>Path.Combine([side,..parts]);
        var big=new byte[RemoteSide.Piece*2+12345];new Random(7).NextBytes(big);
        var stamp=new DateTime(2024,3,5,6,7,8,DateTimeKind.Utc);
        File.WriteAllBytes(At(left,"serverinstall.bin"),big);File.SetLastWriteTimeUtc(At(left,"serverinstall.bin"),stamp);
        File.WriteAllText(At(left,"eula.txt"),"yes");File.WriteAllText(At(left,"run.cmd"),"rem");File.WriteAllBytes(At(left,"empty.log"),[]);
        Directory.CreateDirectory(At(left,"win","deep"));File.WriteAllText(At(left,"win","a.txt"),"a");File.WriteAllText(At(left,"win","deep","测试 b.txt"),"b");
        File.WriteAllText(At(right,"eula.txt"),"old");File.WriteAllText(At(right,"hidden.ini"),"h");File.SetAttributes(At(right,"hidden.ini"),FileAttributes.Hidden|FileAttributes.System);
        File.WriteAllText(At(right,"locked.txt"),"ro");File.SetAttributes(At(right,"locked.txt"),FileAttributes.ReadOnly);

        var history=new List<string>();
        using var c=new CancellationTokenSource(TimeSpan.FromSeconds(90));
        string pipe="Lantern.Files."+Guid.NewGuid().ToString("N");
        using var server=new System.IO.Pipes.NamedPipeServerStream(pipe,System.IO.Pipes.PipeDirection.InOut,1,System.IO.Pipes.PipeTransmissionMode.Byte,System.IO.Pipes.PipeOptions.Asynchronous|System.IO.Pipes.PipeOptions.CurrentUserOnly);
        using var client=new System.IO.Pipes.NamedPipeClientStream(".",pipe,System.IO.Pipes.PipeDirection.InOut,System.IO.Pipes.PipeOptions.Asynchronous|System.IO.Pipes.PipeOptions.CurrentUserOnly);
        var host=Task.Run(async()=>{
            await server.WaitForConnectionAsync(c.Token);
            await server.WriteAsync("LDG1"u8.ToArray(),c.Token);
            await using var desk=new FileDesk((what,detail)=>{lock(history)history.Add(what+" "+detail);});
            while(true)
            {
                var q=await DiagWire.Read<DiagRequest>(server,c.Token);
                if(q.Disk is {} ask)await desk.Answer(server,ask,c.Token);
                else await DiagWire.Write(server,new DiagResult("ready"),c.Token);
            }
        });
        client.Connect(5000);
        var form=new FileTransferWindow("LANTERN-TEST",c,()=>false){Opacity=0,ShowInTaskbar=false};
        void Until(Func<bool> done,string what)
        {
            step=what;
            var clock=Stopwatch.StartNew();
            while(!done()){Require(clock.Elapsed.TotalSeconds<20,what);Application.DoEvents();Thread.Sleep(5);}
        }
        void Finish(Task task){Until(()=>task.IsCompleted,"an operation finishes");task.GetAwaiter().GetResult();}
        void Shot(Form window,string file)
        {
            step=file;
            Application.DoEvents();
            using var image=new Bitmap(window.Width,window.Height);
            window.DrawToBitmap(image,new(Point.Empty,image.Size));
            image.Save(file);
        }
        void Select(FilePane pane,params string[] names)
        {
            pane.List.SelectedIndices.Clear();
            foreach(string n in names)pane.List.SelectedIndices.Add(Array.FindIndex(pane.Rows,r=>r.Name==n));
            Require(pane.Chosen.Length==names.Length,"selection");
        }
        async Task<string> Fails(Func<Task> work){try{await work();}catch(FileProblem ex){return ex.Message;}return "";}
        string log=Directory.CreateTempSubdirectory("LanternActivity").FullName;
        ActivityLog.Open(log);
        step="show";
        form.Show();
        var running=form.Run(client,c.Token);
        Until(()=>form.there.Loaded&&form.here.Loaded,"both sides open");
        Require(form.there.Folder==""&&form.there.Rows.Any(r=>r.Name.Equals(Path.GetPathRoot(root),StringComparison.OrdinalIgnoreCase)),"starts at all drives");
        Shot(form,"files-drives.local.png");
        Finish(form.here.Go(left));Finish(form.there.Go(right));
        Require(form.there.Rows.Length==4&&form.there.Rows[0].Name==".."&&form.here.Rows[1].Name=="win","parent first, then folders, with hidden files");

        // Upload everything, with one name already in use.
        bool asked=false;
        using(var answer=new System.Windows.Forms.Timer{Interval=30})
        {
            answer.Tick+=(_,_)=>{
                if(Application.OpenForms.Cast<Form>().FirstOrDefault(f=>f.Text=="File already exists") is not {} question)return;
                answer.Stop(); // Drawing pumps messages, which would ask again.
                Shot(question,"files-exists.local.png");
                asked=true;
                question.DialogResult=DialogResult.Yes;
            };
            answer.Start();
            Select(form.here,"serverinstall.bin","eula.txt","run.cmd","empty.log","win");
            form.here.SendChosen();
            Until(()=>form.queue.Idle.IsCompleted&&form.queue.Waiting==0,"upload");
        }
        Require(asked&&form.queue.Jobs.All(j=>j.State==JobState.Done),"every upload is done: "+string.Join("; ",form.queue.Jobs.Where(j=>j.State!=JobState.Done).Select(j=>j.Name+" "+j.Note)));
        Require(File.ReadAllBytes(At(right,"serverinstall.bin")).SequenceEqual(big)&&File.GetLastWriteTimeUtc(At(right,"serverinstall.bin"))==stamp,"content and date");
        Require(File.ReadAllText(At(right,"eula.txt"))=="yes"&&File.ReadAllText(At(right,"win","deep","测试 b.txt"))=="b"&&new FileInfo(At(right,"empty.log")).Length==0,"overwrite, folders and empty files");
        Until(()=>new[]{"serverinstall.bin","eula.txt","run.cmd","empty.log","win"}.All(n=>form.there.Rows.Any(r=>r.Name==n)),"the list shows new files by itself");
        Select(form.there,"serverinstall.bin");
        form.here.List.Focus();
        Shot(form,"files.local.png");

        // Back again into another folder.
        string back=Directory.CreateDirectory(At(left,"back")).FullName;
        Finish(form.here.Go(back));
        Select(form.there,"win","serverinstall.bin","hidden.ini");
        form.there.SendChosen();
        Until(()=>form.queue.Waiting==0,"download");
        Require(File.ReadAllBytes(At(back,"serverinstall.bin")).SequenceEqual(big)&&File.ReadAllText(At(back,"win","deep","测试 b.txt"))=="b"&&File.Exists(At(back,"hidden.ini")),"download");

        // Another system on the left: copies go from there to the right and back, and this PC keeps nothing.
        // Lantern has one main loop, so its window thread keeps its context. The short loops here would replace it.
        WindowsFormsSynchronizationContext.AutoInstall=false;
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        string third=Directory.CreateDirectory(Path.Combine(root,"third")).FullName;
        File.WriteAllText(At(third,"plan.txt"),"plan");Directory.CreateDirectory(At(third,"set"));File.WriteAllText(At(third,"set","s.txt"),"s");
        CancellationTokenSource? drop=null;
        var other=new FilePartner("STUDY-PC",false,async(stop,serve)=>{drop=stop;await serve(new LocalSide(network:false,recycle:false),()=>false,"all drives",stop.Token);});
        form.Systems=()=>[other];
        Finish(form.Pick(other));
        Until(()=>form.here.Loaded&&form.partnerSide!=null,"the other system opens");
        Finish(form.here.Go(third));
        Select(form.here,"plan.txt","set");form.here.SendChosen();
        Until(()=>form.queue.Waiting==0&&form.queue.Idle.IsCompleted,"copy between two systems");
        Require(File.ReadAllText(At(right,"plan.txt"))=="plan"&&File.ReadAllText(At(right,"set","s.txt"))=="s"&&File.Exists(At(third,"plan.txt")),"copied from the left system to the right one");
        Select(form.there,"serverinstall.bin");form.there.SendChosen();
        Until(()=>form.queue.Waiting==0&&form.queue.Idle.IsCompleted,"copy back between two systems");
        Require(File.ReadAllBytes(At(third,"serverinstall.bin")).SequenceEqual(big),"copied from the right system to the left one");
        Until(()=>form.here.Rows.Any(r=>r.Name=="serverinstall.bin"),"the left list shows it by itself");
        Shot(form,"files-two.local.png");
        drop!.Cancel();
        Until(()=>form.partnerRun.IsCompleted,"losing the left system");
        Require(form.info.Text.Contains("STUDY-PC ended")&&!running.IsCompleted,"the right one stays: "+form.info.Text);
        Select(form.here,"plan.txt");form.here.SendChosen();
        Require(form.queue.Waiting==0,"nothing starts without a connection");
        Finish(form.Pick(null));
        Until(()=>form.here.Loaded,"this PC again");
        Require(form.partner==null&&form.queue.Jobs.Count==0&&form.jobs.Columns[0].Text=="Local file","this PC on the left again");
        var between=ActivityLog.Read().Where(l=>l.What.Contains(" to ")||l.What.Contains(" from ")).Select(l=>l.System+": "+l.What).ToArray();
        Require(between.Contains("STUDY-PC: Copy folder set to LANTERN-TEST")&&between.Contains("LANTERN-TEST: Copy plan.txt from STUDY-PC")&&between.Length==6,"both systems get a line:\n"+string.Join("\n",between));
        File.Delete(At(right,"plan.txt"));Directory.Delete(At(right,"set"),true);
        Finish(form.here.Go(left));Finish(form.there.Go(right));
        SynchronizationContext.SetSynchronizationContext(null);
        WindowsFormsSynchronizationContext.AutoInstall=true;

        // Folders open while a copy runs, and canceling leaves nothing behind.
        var side=form.remote!;
        using(var slow=new FileStream(At(left,"slow.bin"),FileMode.CreateNew))slow.SetLength(600L*1024*1024);
        form.queue.Add([new(form.local,side,At(left,"slow.bin"),right,"slow.bin",false,1,true)]);
        Until(()=>form.queue.Current is {Copied:>0},"a long copy starts");
        Finish(form.there.Go(At(right,"win")));
        Require(form.queue.Current!=null&&form.there.Rows.Any(r=>r.Name=="a.txt"),"browsing during a copy");
        Shot(form,"files-copying.local.png");
        form.queue.Cancel(form.queue.Jobs);
        Until(()=>form.queue.Waiting==0&&form.queue.Idle.IsCompleted,"cancel");
        Require(form.queue.Jobs.Last().State==JobState.Canceled&&!File.Exists(At(right,"slow.bin"))&&Directory.GetFiles(right,"*.partial").Length==0,"nothing left after a cancel");

        // A copy that was interrupted goes on where it stopped, and only with what is really there.
        Task Work(Func<Task> work)=>Task.Run(work);
        string store=Path.Combine(root,"unfinished.json");
        form.Key="RIGHT";form.Store=store;
        var movie=new byte[150*1024*1024+77];new Random(9).NextBytes(movie);
        string original=At(left,"movie.bin"),copy=At(right,"movie.bin");
        File.WriteAllBytes(original,movie);File.SetLastWriteTimeUtc(original,stamp);
        FileRow About()=>new("movie.bin",false,new FileInfo(original).Length,File.GetLastWriteTimeUtc(original));
        string TicketNow()=>Unfinished.Ticket("",original,About(),copy);
        string Part(string ticket)=>At(right,ticket+".partial");
        async Task Half(IFileSide to,int bytes,bool keep=true)
        {
            await using var target=await to.Write(copy,movie.Length,stamp,true,default,TicketNow());
            for(int at=0;at<bytes;at+=RemoteSide.Piece)await target.Next(movie.AsMemory(at,Math.Min(RemoteSide.Piece,bytes-at)),default);
            target.Keep=keep;
        }
        FileJob Job(string? ticket=null)=>new(form.local,side,original,right,"movie.bin",false,movie.Length,true){Modified=stamp,Ticket=ticket};
        FileJob Again(FileJob job,string what,bool ok=true)
        {
            form.queue.Add([job]);
            Until(()=>form.queue.Waiting==0&&form.queue.Idle.IsCompleted,what);
            Require((job.State==JobState.Done)==ok,what+": "+job.State+" "+job.Note);
            if(ok)Require(File.ReadAllBytes(copy).AsSpan().SequenceEqual(File.ReadAllBytes(original))&&Directory.GetFiles(right,"*.partial").Length==0,what+": complete, with nothing left over");
            if(ok)File.Delete(copy);
            return job;
        }
        const int most=140*1024*1024;
        Finish(Work(()=>Half(side,most)));
        Require(new FileInfo(Part(TicketNow())).Length==most,"an interrupted copy keeps its part");
        Require(Again(Job(),"going on").Began==most,"goes on where it stopped");
        Finish(Work(()=>Half(side,most)));
        using(var part=new FileStream(Part(TicketNow()),FileMode.Open)){part.Position=100*1024*1024;part.WriteByte((byte)(movie[100*1024*1024]^1));}
        Require(Again(Job(),"a damaged part").Began==64*1024*1024,"goes back to before the damage");
        Finish(Work(()=>Half(side,20*1024*1024,false)));
        Require(!File.Exists(Part(TicketNow())),"canceling leaves nothing");
        Finish(Work(()=>Half(side,4*1024*1024)));
        Require(!File.Exists(Part(TicketNow())),"a tiny part is not kept");
        // The original changed, so its old part goes.
        Finish(Work(()=>Half(side,most)));
        string old=TicketNow();
        movie[5]^=1;File.WriteAllBytes(original,movie);File.SetLastWriteTimeUtc(original,stamp.AddMinutes(1));
        Require(old!=TicketNow()&&Again(Job(old),"a changed original").Began==0&&!File.Exists(Part(old)),"starts again");
        // It changes while the rest is copied.
        Finish(Work(async()=>{
            await using var source=await form.local.Read(original,default);
            await source.Start(movie.Length-10,default);await source.Next(new byte[10],default);
            File.SetLastWriteTimeUtc(original,stamp.AddMinutes(2));
            Require((await Fails(()=>source.Finish(default))).Contains("changed"),"a change in the middle is noticed");
        }));
        // The service writes with full rights, so it must not follow a link that someone else put there.
        string victim=At(root,"victim.bin");
        File.WriteAllBytes(victim,new byte[9*1024*1024]);
        using(var link=Process.Start(new ProcessStartInfo("cmd.exe",$"/c mklink /H \"{Part(TicketNow())}\" \"{victim}\""){CreateNoWindow=true,UseShellExecute=false})!)link.WaitForExit();
        form.queue.Add([Job()]);
        Until(()=>form.queue.Waiting==0&&form.queue.Idle.IsCompleted,"a planted link");
        Require(form.queue.Jobs[^1] is {State:JobState.Done,Began:0}&&File.ReadAllBytes(victim).All(b=>b==0)&&File.ReadAllBytes(copy).SequenceEqual(movie),"a planted link stays untouched");
        File.Delete(copy);File.Delete(Part(TicketNow()));
        // A lost connection says nothing. The service keeps the part by itself, but only for a Controller that asked for it.
        foreach(bool with in new[]{true,false})
            Finish(Work(async()=>{
                await using(var desk=new FileDesk((_,_)=>{}))
                {
                    var talk=new MemoryStream();
                    await desk.Answer(talk,new("write-open",copy,Size:movie.Length,Modified:stamp,Ticket:with?TicketNow():null),default);
                    for(int at=0;at<10;at+=2){var put=new MemoryStream();put.Write(movie,at<<20,2<<20);put.Position=0;await desk.Answer(put,new("write",Id:1,Count:2<<20),default);}
                }
                Require(File.Exists(Part(TicketNow()))==with&&Directory.GetFiles(right,"*.partial").Length==(with?1:0),"a lost connection, ticket "+with);
                if(with)await side.Discard(right,TicketNow(),default);
            }));
        // The list for the next time.
        Finish(Work(()=>Half(side,most)));
        UnfinishedTop inside=new(left,right,"left");
        UnfinishedCopies.Save(store,"","OTHER",[new("x","y","z",false,1,stamp,true)]);
        UnfinishedCopies.Save(store,"","RIGHT",[new(original,right,"movie.bin",false,movie.Length,stamp,true,TicketNow(),inside),new(At(left,"run.cmd"),right,"later.cmd",false,3,stamp,true,null,inside)]);
        form.Offer();
        Require(form.offered.Length==2&&form.offer.Visible&&form.offerText.Text.StartsWith("2 copies"),"offers to go on");
        Shot(form,"files-offer.local.png");
        form.queue.Clear();form.Continue();
        Until(()=>form.queue.Waiting==0&&form.queue.Idle.IsCompleted,"continue");
        Require(form.queue.Jobs is [{State:JobState.Done,Began:most} a,{State:JobState.Done} b]&&a.Within==b.Within&&File.ReadAllBytes(copy).SequenceEqual(movie)&&!form.offer.Visible,"continues the list");
        Require(UnfinishedCopies.Load(store,"","RIGHT").Length==0&&UnfinishedCopies.Load(store,"","OTHER").Length==1,"the list is done, others stay");
        File.Delete(copy);
        Finish(Work(()=>Half(side,most)));
        UnfinishedCopies.Save(store,"","RIGHT",[new(original,right,"movie.bin",false,movie.Length,stamp,true,TicketNow())]);
        form.Offer();Finish(form.DiscardOffer());
        Require(!File.Exists(Part(TicketNow()))&&UnfinishedCopies.Load(store,"","RIGHT").Length==0,"discards the list and the part");
        form.queue.Clear();File.Delete(original);File.Delete(At(right,"later.cmd"));

        // Finding files on the other side.
        Finish(form.there.Go(right));
        form.there.Find();
        var finder=form.there.Finder!;
        Until(()=>finder.TestLook("txt b",false).IsCompleted,"a search");
        Until(()=>!finder.TestSaid.StartsWith("Looking"),"a search ends");
        Require(finder.TestFound is ["测试 b.txt"],"finds words in any order: "+finder.TestSaid);
        var look=finder.TestLook("*.TXT",false);Until(()=>look.IsCompleted,"a pattern");
        Require(finder.TestFound.Length==4,"finds a pattern: "+string.Join(", ",finder.TestFound));
        Shot(finder,"files-find.local.png");
        finder.TestPick("a.txt");
        Finish(form.here.Go(back));File.Delete(At(back,"a.txt"));
        finder.TestSend();
        Until(()=>form.queue.Waiting==0&&form.queue.Idle.IsCompleted,"copying what was found");
        Require(File.ReadAllText(At(back,"a.txt"))=="a","copies what was found");
        finder.TestShow();
        Until(()=>form.there.Folder==At(right,"win")&&form.there.Chosen is [{Name:"a.txt"}],"shows it in its folder");
        look=finder.TestLook("",false);Until(()=>look.IsCompleted,"an empty name");
        Require(finder.TestSaid.Contains("Type part"),"asks for a name");
        finder.Close();
        Require(FileSearch.Matcher("a?c*")("ABCD")&&!FileSearch.Matcher("a?c")("xabc")&&FileSearch.Matcher("(1")("x (1).txt"),"patterns");

        // Changes on the other side, and what it refuses.
        Finish(form.there.Go(right));
        Finish(Work(()=>side.MakeFolder(At(right,"new"),default)));
        Finish(Work(()=>side.Rename(At(right,"new"),At(right,"newer"),default)));
        Require(Directory.Exists(At(right,"newer")),"folder and rename");
        Finish(Work(async()=>{
            Require(await Fails(()=>side.Rename(At(right,"newer"),At(right,"win"),default))!="","rename onto a used name");
            Require(await Fails(()=>side.Delete(Path.GetPathRoot(root)!,default))!="","a whole drive is not deleted");
            Require(await Fails(()=>side.Browse(@"\\localhost\c$",default))!="","no network paths through the other PC");
            Require(await Fails(()=>side.Delete(At(right,"eula.txt."),default))!=""&&File.Exists(At(right,"eula.txt")),"no lookalike names");
            Require(await Fails(()=>side.Read(At(right,"missing.txt"),default))!="","missing file");
            Require(await Fails(()=>side.Browse(At(right,"eula.txt"),default))!="","a file is not a folder");
            await using(var target=await side.Write(At(right,"bad.bin"),3,stamp,false,default))
            {
                await target.Next("abc"u8.ToArray(),default);
                Require(await Fails(()=>target.Finish(new string('0',64),default))!="","a wrong copy is refused");
            }
            Require(!File.Exists(At(right,"bad.bin"))&&Directory.GetFiles(right,"*.partial").Length==0,"a refused copy is removed");
        }));
        // Deleting a folder removes a link inside it, but never what the link points to.
        using(var link=Process.Start(new ProcessStartInfo("cmd.exe",$"/c mklink /J \"{At(right,"win","link")}\" \"{left}\""){CreateNoWindow=true,UseShellExecute=false})!)link.WaitForExit();
        Require(Directory.Exists(At(right,"win","link","win")),"test link");
        Finish(Work(()=>side.Delete(At(right,"win"),default)));
        Finish(Work(()=>side.Delete(At(right,"locked.txt"),default)));
        Require(!Directory.Exists(At(right,"win"))&&!File.Exists(At(right,"locked.txt"))&&File.Exists(At(left,"win","a.txt")),"delete keeps link targets");
        lock(history)foreach(string what in new[]{"received ","sent ","created folder ","renamed ","deleted "})Require(history.Any(h=>h.StartsWith(what)),"history of "+what);

        // The panes' own actions, and one failed copy inside a folder.
        Finish(form.there.Change("Create folder logged",At(right,"logged"),s=>s.MakeFolder(At(right,"logged"),default),null));
        Finish(form.there.Change("Delete nothing",At(right,"missing"),s=>s.Delete(At(right,"missing"),default),null));
        Directory.CreateDirectory(At(left,"part","in"));
        File.WriteAllText(At(left,"part","ok.txt"),"ok");File.WriteAllText(At(left,"part","in","busy.txt"),"busy");
        using(new FileStream(At(left,"part","in","busy.txt"),FileMode.Open,FileAccess.Read,FileShare.None))
        {
            form.queue.Add([new(form.local,side,At(left,"part"),right,"part",true,0,true)]);
            Until(()=>form.queue.Waiting==0&&form.queue.Idle.IsCompleted,"a folder with a locked file");
        }
        form.queue.Retry();
        Until(()=>form.queue.Waiting==0&&form.queue.Idle.IsCompleted,"trying again");
        form.queue.Cancel(form.queue.Jobs);
        form.ending=true;
        c.Cancel();
        Until(()=>running.IsCompleted&&host.IsCompleted,"the session ends");
        var lines=ActivityLog.Read();
        string all=string.Join("\n",lines.Select(l=>$"{l.System}: {l.What}: {l.Result}"));
        Require(lines.Where(l=>l.System!="STUDY-PC").All(l=>l.System=="LANTERN-TEST"&&l.Kind==ActivityLog.Files&&l.End!=null),"the log names the other PC");
        Require(lines.Count(l=>l.What=="Upload folder win"&&l.Result.StartsWith("2 files"))==1&&lines.Count(l=>l.What=="Upload serverinstall.bin")==1&&
            lines.Any(l=>l.What=="Download hidden.ini")&&lines.Any(l=>l.What=="Upload slow.bin"&&l.Result.Contains("Canceled")),"one log line for each chosen file or folder:\n"+all);
        Require(lines.Any(l=>l is {What:"Create folder logged",Result:"Done",Problem:false})&&lines.Any(l=>l is {What:"Delete nothing",Problem:true}),"changes in the log:\n"+all);
        Require(lines.Where(l=>l.What=="Upload folder part").ToArray() is [{Problem:true} once,{Problem:false} twice]&&once.Result.StartsWith("1 file,")&&once.Result.EndsWith("1 failed")&&once.Detail.Contains("busy.txt: ")&&twice.Result.StartsWith("1 file,"),"a failed file and its second try:\n"+all);
        ActivityLog.Shut();
        Directory.Delete(log,true);
        form.Dispose();
    }
}
