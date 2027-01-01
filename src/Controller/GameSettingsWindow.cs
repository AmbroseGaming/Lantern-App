namespace Lantern;

// Every entry of a server.properties, with a fitting control for each. Only changed entries are written.
internal sealed class GameSettingsWindow : SupportForm
{
    const int Broad=820,Tall=440,Edge=24,Field=250;
    sealed class Row
    {
        internal GameOption Option=null!;internal string Old="";
        internal Label Name=null!,About=null!;internal Control Edit=null!;
        internal Func<string> Value=()=>"";
        // A hidden value stays as it is while nothing is typed.
        internal bool Changed=>Option.Kind==OptionKind.Secret?Value()!="":Value()!=Old;
    }
    readonly Panel view=Shelf.DarkBars(new Panel{AutoScroll=true,AccessibleName="Settings"});
    readonly List<Row> rows=[];
    readonly Dictionary<string,Label> heads=[];
    readonly TextBox search;
    readonly Label status;
    readonly Button save;
    readonly bool writable,running;
    readonly Func<int,string?> holder;
    readonly Func<int,string> firewall;
    readonly Func<IReadOnlyDictionary<string,string>,Task<string>> write;
    bool saving;
    internal string Copy="";
    internal IReadOnlyDictionary<string,string> Changes{get;private set;}=new Dictionary<string,string>();
    int S(int v)=>v*DeviceDpi/96;
    // Holder names who has a port, firewall says whether ufw lets it in, and write returns the name of the copy.
    internal GameSettingsWindow(string server,GameProperties file,bool canWrite,bool runs,Func<int,string?> holds,Func<int,string> wall,Func<IReadOnlyDictionary<string,string>,Task<string>> save_):base("Settings of "+server,640,Broad)
    {
        writable=canWrite;running=runs;holder=holds;firewall=wall;write=save_;
        MinimizeBox=false;StartPosition=FormStartPosition.CenterParent;
        Head(Shelf.Settings,"Settings of "+server,"From server.properties. Lantern keeps a copy of the old file and changes only what you change. "+
            (runs?"The server is running, so it uses new settings after a restart.":"The server uses them when it starts."));
        search=Input("Find a setting");
        Place(view,0,Y,Broad,Tall);Y+=Tall+10;
        view.BackColor=Shelf.Back;
        var small=new Font("Segoe UI",9);
        foreach(string key in file.Keys)
        {
            string value=file[key]??"";
            var o=GameProperties.About(key,value);
            var row=new Row{Option=o,Old=o.Kind is OptionKind.Text?GameProperties.Show(value):value};
            row.Name=new Label{Text=o.Name,UseMnemonic=false,ForeColor=Color.White,AutoEllipsis=true};
            row.About=new Label{Text=o.Name==key?"":o.About==""?key:o.About+"  ("+key+")",UseMnemonic=false,ForeColor=Shelf.Muted,Font=small};
            row.Edit=Control(row,value);
            row.Edit.Enabled=writable;
            view.Controls.AddRange([row.Name,row.About,row.Edit]);
            rows.Add(row);
        }
        // Known entries in the order of the list, the others in the order of the file.
        rows=[..rows.OrderBy(r=>Array.IndexOf(GameProperties.Groups,r.Option.Group)).ThenBy(r=>Array.FindIndex(GameProperties.Known,k=>k.Key==r.Option.Key))];
        for(int i=0;i<rows.Count;i++)rows[i].Edit.TabIndex=i;
        foreach(string group in rows.Select(r=>r.Option.Group).Distinct())
        {
            var head=new Label{Text=group,UseMnemonic=false,ForeColor=Shelf.Purple,Font=new Font("Segoe UI",11,FontStyle.Bold)};
            heads[group]=head;view.Controls.Add(head);
        }
        status=Say("",2,4);status.ForeColor=Shelf.Amber;
        save=Make("Save",async (_,_)=>await Save(),true);
        var cancel=Make(writable?"Cancel":"Close",(_,_)=>Close());
        Foot(cancel,save);CancelButton=cancel;
        save.Enabled=false;
        if(!writable)status.Text="This account may read the file but not change it.";
        search.TextChanged+=(_,_)=>Arrange();
        Load+=(_,_)=>Arrange();
        FormClosing+=(_,e)=>{
            if(saving){e.Cancel=true;return;}
            if(e.CloseReason!=CloseReason.UserClosing||DialogResult==DialogResult.OK||!rows.Any(r=>r.Changed))return;
            if(LanternBox.Show(this,"Close without saving?\n\nYour changes are lost.","Close",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)e.Cancel=true;
        };
    }
    Control Control(Row row,string value)
    {
        var o=row.Option;
        if(o.Kind==OptionKind.Switch)
        {
            var c=new SoftCheck{Switch=true,Checked=value=="true",AccessibleName=o.Name};
            row.Value=()=>c.Checked?"true":"false";
            c.CheckedChanged+=(_,_)=>Look(row);
            return c;
        }
        if(o.Kind==OptionKind.Choice)
        {
            var c=new SoftChoice{AccessibleName=o.Name};
            c.Items.AddRange([..o.Choices!.Select(t=>char.ToUpperInvariant(t[0])+t[1..])]);
            c.SelectedIndex=Array.IndexOf(o.Choices!,value);
            row.Value=()=>o.Choices![Math.Max(0,c.SelectedIndex)];
            c.SelectedIndexChanged+=(_,_)=>Look(row);
            // The wheel scrolls the page. It would otherwise change a setting on the way.
            c.MouseWheel+=(_,e)=>{if(!c.DroppedDown&&e is HandledMouseEventArgs h){h.Handled=true;Roll(e.Delta);}};
            return c;
        }
        var t=new TextBox{ForeColor=Color.White,BorderStyle=BorderStyle.None,MaxLength=o.Kind==OptionKind.Number?20:4000};
        if(o.Kind==OptionKind.Secret){t.UseSystemPasswordChar=true;t.AccessibleName=value==""?"Not set":"Hidden. Type to replace it";}
        else{t.AccessibleName="Empty";t.Text=row.Old;}
        row.Value=()=>o.Kind==OptionKind.Number?t.Text.Trim():t.Text;
        t.TextChanged+=(_,_)=>Look(row);
        Shelf.Field(t);
        t.AccessibleDescription=o.Name;
        return t;
    }
    void Roll(int delta)=>view.AutoScrollPosition=new(0,Math.Max(0,-view.AutoScrollPosition.Y-delta));
    void Arrange()
    {
        string find=search.Text.Trim();
        view.SuspendLayout();
        view.AutoScrollPosition=Point.Empty;
        int y=S(4),text=S(Broad-Field-3*Edge-24);
        foreach(string group in GameProperties.Groups)
        {
            if(!heads.TryGetValue(group,out var head))continue;
            var all=rows.Where(r=>r.Option.Group==group).ToArray();
            bool Fits(Row r)=>find==""||new[]{r.Option.Key,r.Option.Name,r.Option.About,group}.Any(t=>t.Contains(find,StringComparison.CurrentCultureIgnoreCase));
            head.Visible=all.Any(Fits);
            if(head.Visible){head.SetBounds(S(Edge-2),y+S(6),text,S(26));y+=S(38);}
            foreach(var r in all)
            {
                bool on=Fits(r);
                r.Name.Visible=r.Edit.Visible=on;r.About.Visible=on&&r.About.Text!="";
                if(!on)continue;
                int tall=r.About.Text==""?0:TextRenderer.MeasureText(r.About.Text,r.About.Font,new Size(text,0),TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix).Height+S(2);
                int high=Math.Max(S(46),S(24)+tall+S(8));
                r.Name.SetBounds(S(Edge-2),y+(tall==0?S(10):0),text,S(23));
                r.About.SetBounds(S(Edge-1),y+S(23),text,tall);
                int x=S(Broad-Field-Edge-20),mid=y+(high-S(8))/2;
                if(r.Edit is TextBox t)t.SetBounds(x+S(13),mid-t.PreferredHeight/2,S(Field-26),t.PreferredHeight);
                else if(r.Edit is SoftCheck)r.Edit.SetBounds(x+S(Field-46),mid-S(14),S(46),S(28));
                else r.Edit.SetBounds(x,mid-S(19),S(Field),S(38));
                y+=high+S(6);
            }
            if(head.Visible)y+=S(10);
        }
        view.AutoScrollMinSize=new(0,y);
        view.ResumeLayout();
        view.Invalidate(true);
    }
    // A changed entry gets a brighter name, and its problem shows at once.
    void Look(Row row)
    {
        row.Name.ForeColor=row.Changed?Shelf.Purple:Color.White;
        save.Enabled=writable&&!saving&&rows.Any(r=>r.Changed);
        status.ForeColor=Shelf.Amber;
        status.Text=Wrong(row)??Ports(row)??(rows.Select(Wrong).FirstOrDefault(w=>w!=null)??"");
    }
    static string? Wrong(Row r)=>r.Changed?GameProperties.Wrong(r.Option,r.Value()):null;
    string? Current(string key)=>rows.FirstOrDefault(r=>r.Option.Key==key)?.Value();
    string? Taken(Row r)
    {
        if(!r.Changed||r.Option.Key is not ("server-port" or "rcon.port")||!int.TryParse(r.Value(),out int port))return null;
        if(r.Option.Key=="rcon.port"&&Current("enable-rcon")!="true")return null;
        if(Current("enable-rcon")=="true"&&Current("server-port")==Current("rcon.port"))return "The game and RCON cannot share a port.";
        return holder(port) is {} who?$"Port {port} is already used by {who}. Only one of them can be on.":null;
    }
    string? Ports(Row r)=>Taken(r)??(r.Changed&&r.Option.Key=="server-port"&&int.TryParse(r.Value(),out int port)&&firewall(port) is {Length:>0} said?said:null);
    async Task Save()
    {
        if(saving||!writable)return;
        var changed=rows.Where(r=>r.Changed).ToArray();
        if(changed.Length==0)return;
        if(changed.FirstOrDefault(r=>Wrong(r)!=null) is {} bad){status.Text=Wrong(bad)!;Show(bad);return;}
        if(changed.Select(Taken).FirstOrDefault(t=>t!=null) is {} taken&&
            LanternBox.Show(this,taken+"\n\nSave anyway?","Save anyway",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        if(changed.Any(r=>r.Option.Key=="level-name")&&
            LanternBox.Show(this,"Use another world?\n\nThe server opens the world in the folder with this name, or makes a new one. The world you have now stays in its folder.","Use it",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        var next=changed.ToDictionary(r=>r.Option.Key,r=>r.Option.Kind==OptionKind.Text?GameProperties.Typed(r.Value()):r.Value());
        saving=true;save.Enabled=false;view.Enabled=false;
        status.ForeColor=Shelf.Muted;status.Text="Saving…";
        string? problem=null;
        try{Copy=await write(next);Changes=next;}
        catch(OperationCanceledException){problem="The connection has ended.";}
        catch(InvalidDataException ex){problem=ex.Message;}
        catch(Exception ex)when(ex is TimeoutException or IOException or ObjectDisposedException or InvalidOperationException or Renci.SshNet.Common.SshException or System.Net.Sockets.SocketException)
        {problem="The server did not answer. The settings may or may not be saved. Open this window again to see.";}
        saving=false;
        if(IsDisposed)return;
        if(problem==null){DialogResult=DialogResult.OK;return;}
        view.Enabled=true;save.Enabled=true;
        status.ForeColor=Shelf.Amber;status.Text=problem;
    }
    void Show(Row r){search.Text="";view.ScrollControlIntoView(r.Edit);r.Edit.Focus();}

    internal void TestSet(string key,string value)
    {
        var row=rows.First(r=>r.Option.Key==key);
        if(row.Edit is SoftCheck c)c.Checked=value=="true";else if(row.Edit is SoftChoice o)o.SelectedIndex=Array.IndexOf(row.Option.Choices!,value);else row.Edit.Text=value;
    }
    internal void TestSave()=>save.PerformClick();
    internal string TestSaid=>status.Text;
    internal void TestScroll(string key)=>view.ScrollControlIntoView(rows.First(r=>r.Option.Key==key).Edit);
    internal static void CheckUi()
    {
        static void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Game settings: "+what);}
        string text="#Minecraft server properties\n"+string.Concat(GameProperties.Known.Select(k=>k.Key+"="+(k.Kind switch{OptionKind.Switch=>"true",OptionKind.Number=>Math.Max(k.Least,3)+"",OptionKind.Choice=>k.Choices![0],OptionKind.Secret=>"hush",_=>"text"})+"\n"))+"some-mod.speed=1.5\nother-mod.on=false\n";
        var file=new GameProperties(System.Text.Encoding.UTF8.GetBytes(text));
        IReadOnlyDictionary<string,string>? got=null;
        using var form=new GameSettingsWindow("Builders",file,true,true,p=>p==25570?"Skies":null,p=>$"Firewall (ufw): {p}/tcp is closed.",c=>{got=c;return c.ContainsKey("motd")?Task.FromResult("copy"):throw new InvalidDataException("made up");}){Opacity=0,ShowInTaskbar=false};
        form.Show();Application.DoEvents();
        Require(form.rows.Count==file.Keys.Count()&&form.rows[^2].Option is {Key:"some-mod.speed",Group:"Other entries"}&&!form.save.Enabled,"every entry of the file");
        Require(!form.view.Controls.Cast<Control>().Any(c=>c.Text.Contains("hush")),"no password on the screen");
        foreach(var r in form.rows)
        {
            Require(r.About.Text==""||r.About.Bottom<=Math.Max(r.About.Bottom,r.Name.Bottom)&&r.About.Right<r.Edit.Left&&r.Name.Right<r.Edit.Left,"room for "+r.Option.Key);
            Require(TextRenderer.MeasureText(r.Name.Text,r.Name.Font).Width<=r.Name.Width,"the name of "+r.Option.Key);
        }
        var last=form.rows.Zip(form.rows.Skip(1)).FirstOrDefault(p=>p.First.Edit.Bottom>p.Second.Edit.Top);
        Require(last.First==null,"rows overlap at "+last.First?.Option.Key);
        using(var shot=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(shot,new(Point.Empty,shot.Size));shot.Save("game-settings.local.png");}
        form.TestSet("server-port","99999");Require(form.TestSaid.Contains("from 1 to 65534"),"a wrong port");
        form.TestSave();Require(got==null&&form.Copy=="","does not save a wrong value");
        form.TestSet("server-port","25570");Require(form.TestSaid.Contains("used by Skies"),"a port that another server has");
        form.TestSet("server-port","25580");Require(form.TestSaid.Contains("25580/tcp is closed"),"asks the firewall about the new port");
        form.search.Text="flight";Application.DoEvents();
        Require(form.rows.Count(r=>r.Edit.Visible)==1,"search");
        form.search.Text="";
        form.TestSave();Require(got is {Count:1}&&form.TestSaid=="made up"&&form.save.Enabled,"says why it was not saved");
        form.TestSet("allow-flight","false");form.TestSet("difficulty","hard");form.TestSet("rcon.password","new");form.TestSet("motd","Hi\\nyou");form.TestSet("server-port","3");
        form.TestSave();
        Require(form.Copy=="copy"&&got!.OrderBy(p=>p.Key).Select(p=>p.Key+"="+p.Value).SequenceEqual(["allow-flight=false","difficulty=hard","motd=Hi\nyou","rcon.password=new"]),"only the changes are saved: "+string.Join(", ",got!.Keys));
    }
}
