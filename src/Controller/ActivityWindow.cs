using System.Text;

namespace Lantern;

// Shows the activity log, newest first. Records can only be deleted with the owner password.
internal sealed class ActivityWindow : Form
{
    static readonly (string Kind,string Label)[] Kinds=[("","Everything"),(ActivityLog.Session,"Sessions"),(ActivityLog.Files,"File changes"),(ActivityLog.Install,"Programs and updates"),(ActivityLog.Access,"Access and settings"),(ActivityLog.Health,"Health")];
    readonly DarkList list=new(){MultiSelect=false,AccessibleName="Activity"};
    readonly TextBox search=new(){AccessibleName="Search activity",ForeColor=Color.White};
    readonly ComboBox kind=Choice("Type of activity"),system=Choice("System");
    readonly SoftCheck problems=new(){Text="Problems only",AutoSize=true,Margin=new(16,9,0,3)};
    readonly Label foot=FileLook.Text("Reading…",FileLook.Muted);
    readonly TextBox detail=new(){Dock=DockStyle.Fill,ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,ForeColor=Shelf.Muted,AccessibleName="Details"};
    readonly Dictionary<string,Activity> all=[];
    readonly System.Windows.Forms.Timer settle=new(){Interval=200};
    Activity[] shown=[];
    readonly string profiles;
    bool filling;
    int reading;
    int S(int v)=>v*DeviceDpi/96;
    protected override bool ShowWithoutActivation=>Opacity==0;
    static ComboBox Choice(string name)=>new SoftChoice{Width=170,AccessibleName=name,Margin=new(8,4,0,3)};
    internal ActivityWindow(string profiles,string only="")
    {
        this.profiles=profiles;
        Text="Lantern  •  Activity log";
        Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Font=new Font("Segoe UI",9.5f);BackColor=FileLook.Base;ForeColor=Color.White;
        StartPosition=FormStartPosition.CenterScreen;
        ClientSize=new(S(1120),S(660));MinimumSize=new(S(820),S(420));
        Padding=new(S(20),S(12),S(20),S(8));
        kind.Width=system.Width=S(170);
        kind.Items.AddRange([..Kinds.Select(k=>k.Label)]);kind.SelectedIndex=0;
        // The list holds real names and shows nicknames.
        system.FormattingEnabled=true;
        system.Format+=(_,e)=>e.Value=Looks.Shown((string)e.ListItem!);
        system.Items.Add("All systems");system.SelectedIndex=0;
        Only(only);

        var bar=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=3,RowCount=1,Margin=Padding.Empty};
        bar.ColumnStyles.Add(new(SizeType.Percent,100));bar.ColumnStyles.Add(new(SizeType.AutoSize));bar.ColumnStyles.Add(new(SizeType.AutoSize));
        var title=FileLook.Text("Activity log",Color.White);title.Font=new Font("Segoe UI",14.5f,FontStyle.Bold);title.Margin=Padding.Empty;
        bar.Controls.AddRange([title,FileLook.Button("Save as CSV…",Export,Shelf.Save),Shelf.Danger(FileLook.Button("Delete…",Delete,Shelf.Bin))]);
        var line=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=4,RowCount=1,Margin=Padding.Empty};
        line.RowStyles.Add(new(SizeType.Percent,100));line.ColumnStyles.Add(new(SizeType.Percent,100));
        for(int i=0;i<3;i++)line.ColumnStyles.Add(new(SizeType.AutoSize));
        line.Controls.AddRange([new SearchBox(search){Hint="Search",Dock=DockStyle.Fill,Margin=new(0,S(3),0,S(5))},kind,system,problems]);
        list.SetColumns(("When",15,false),("System",15,false),("Activity",42,false),("Result",28,false));
        list.Cell=Cell;
        var page=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=5,Margin=Padding.Empty};
        page.RowStyles.Add(new(SizeType.Absolute,S(46)));page.RowStyles.Add(new(SizeType.Absolute,S(50)));page.RowStyles.Add(new(SizeType.Percent,100));
        page.RowStyles.Add(new(SizeType.Absolute,S(108)));page.RowStyles.Add(new(SizeType.Absolute,S(30)));
        detail.Margin=new(S(14),S(21),S(14),S(12));
        Shelf.Field(detail,Shelf.Strip,38,13,false);
        page.Controls.AddRange([bar,line,list,detail,foot]);
        Controls.Add(page);
        FileLook.DarkTitle(this);

        search.TextChanged+=(_,_)=>Arrange();
        kind.SelectedIndexChanged+=(_,_)=>Arrange();
        system.SelectedIndexChanged+=(_,_)=>Arrange();
        problems.CheckedChanged+=(_,_)=>Arrange();
        list.SelectedIndexChanged+=(_,_)=>Describe();
        // Many lines can arrive at once.
        settle.Tick+=(_,_)=>{settle.Stop();Arrange();};
        ActivityLog.Changed+=Arrived;
        ActivityLog.Removed+=Reread;
        Disposed+=(_,_)=>{ActivityLog.Changed-=Arrived;ActivityLog.Removed-=Reread;settle.Dispose();};
        Shown+=async(_,_)=>await Read();
    }
    // Shows one system. It is in the list even when nothing was recorded for it yet.
    internal void Only(string name)
    {
        if(name=="")return;
        if(!system.Items.Contains(name))system.Items.Add(name);
        system.SelectedItem=name;
    }
    async Task Read()
    {
        int turn=++reading;
        try
        {
            var found=await Task.Run(ActivityLog.Read);
            // A later reading knows what was removed in the meantime.
            if(IsDisposed||turn!=reading)return;
            foreach(var a in found)Take(a);
            Arrange();
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException)
        {
            if(!IsDisposed){foot.ForeColor=FileLook.Amber;foot.Text="The log cannot be read right now. Close this window and open it again.";}
        }
    }
    void Reread()
    {
        try{if(IsHandleCreated&&!IsDisposed)BeginInvoke(async()=>{if(IsDisposed)return;all.Clear();await Read();});}
        catch(InvalidOperationException){} // The window is closing.
    }
    // An end that is already known is not undone by an older message.
    void Take(Activity a){if(!all.TryGetValue(a.Id,out var old)||old.End==null)all[a.Id]=a;}
    void Arrived(Activity a)
    {
        try{if(IsHandleCreated&&!IsDisposed)BeginInvoke(()=>{Take(a);if(!IsDisposed&&!settle.Enabled)settle.Start();});}
        catch(InvalidOperationException){} // The window is closing.
    }
    void Arrange()
    {
        if(filling||IsDisposed)return;
        filling=true;
        try
        {
            foreach(string name in all.Values.Select(a=>a.System).Distinct().Where(n=>!system.Items.Contains(n)).Order(StringComparer.CurrentCultureIgnoreCase).ToArray())system.Items.Add(name);
        }
        finally{filling=false;}
        string? picked=Picked?.Id,only=system.SelectedIndex>0?(string)system.SelectedItem!:null;
        string wanted=Kinds[kind.SelectedIndex].Kind,text=search.Text.Trim();
        bool Has(string s)=>s.Contains(text,StringComparison.CurrentCultureIgnoreCase);
        int first=list.VirtualListSize>0?list.TopItem?.Index??0:0;
        shown=[..all.Values.Where(a=>(wanted==""||a.Kind==wanted)&&(only==null||a.System==only)&&(!problems.Checked||a.Problem)&&
            (text==""||Has(a.What)||Has(a.System)||Has(Looks.Shown(a.System))||Has(a.Result)||Has(a.Detail)||Has(When(a)))).OrderByDescending(a=>a.At)];
        list.SelectedIndices.Clear();
        list.SetCount(shown.Length);
        int at=picked==null?-1:Array.FindIndex(shown,a=>a.Id==picked);
        if(at>=0)list.SelectedIndices.Add(at);
        // Stay at the top to follow along, or where the reader is.
        if(first>0&&first<shown.Length)list.TopItem=list.Items[first];
        Describe();
        foot.ForeColor=ActivityLog.Trouble==""?FileLook.Muted:FileLook.Amber;
        foot.Text=ActivityLog.Trouble!=""?ActivityLog.Trouble:all.Count==0?"Nothing recorded yet. Lantern adds a line for each session, file change, install and change of access.":
            (shown.Length==all.Count?$"{all.Count:N0} lines, newest first":$"{shown.Length:N0} of {all.Count:N0} lines, newest first")+$".  Lantern removes them after {ActivityLog.KeepDays} days.";
    }
    Activity? Picked=>list.Chosen is [var i]&&i<shown.Length?shown[i]:null;
    static string When(Activity a)=>a.At.ToLocalTime().ToString("g");
    internal static string Lasted(TimeSpan t)=>t.TotalSeconds<60?$"{t.TotalSeconds:N0} s":t.TotalMinutes<60?$"{t.TotalMinutes:N0} min":$"{(int)t.TotalHours} h {t.Minutes} min";
    static string Outcome(Activity a)
    {
        if(a.End is not {} end)return ActivityLog.Running(a.Id)?"In progress":"No end recorded";
        var took=end-a.At;
        return a.Result+(took.TotalSeconds<5?"":(a.Result==""?"":"  •  ")+Lasted(took));
    }
    (string,Color) Cell(int i,int column)
    {
        if(i>=shown.Length)return ("",Color.White);
        var a=shown[i];
        return column switch{
            0=>(When(a),FileLook.Muted),1=>(Looks.Shown(a.System),FileLook.Accent),2=>(a.What,Color.White),
            _=>(Outcome(a),a.Problem?FileLook.Bad:a.End!=null?FileLook.Muted:ActivityLog.Running(a.Id)?FileLook.Good:FileLook.Amber)};
    }
    static string Both(string real)=>Looks.Shown(real) is var nick&&nick!=real?$"{nick} ({real})":real;
    void Describe()
    {
        string text="";
        if(Picked is {} a)
        {
            text=$"{Both(a.System)}   •   {a.At.ToLocalTime():F}"+(a.End is {} end&&(end-a.At).TotalSeconds>=1?$"   to   {end.ToLocalTime():T}":"")+$"\r\n{a.What}\r\n{Outcome(a)}"+(a.Detail==""?"":"\r\n"+a.Detail);
            if(a.End==null&&!ActivityLog.Running(a.Id))text+=". Lantern or this PC stopped before it could write the end.";
        }
        if(detail.Text!=text)detail.Text=text;
    }
    void Export()
    {
        using var pick=new SaveFileDialog{Title="Save the lines that are shown",Filter="CSV file|*.csv",FileName=$"Lantern activity {DateTime.Now:yyyy-MM-dd}.csv",OverwritePrompt=true};
        if(pick.ShowDialog(this)!=DialogResult.OK)return;
        try{File.WriteAllText(pick.FileName,Csv(shown),new UTF8Encoding(true));foot.ForeColor=FileLook.Good;foot.Text=$"Saved {shown.Length:N0} lines.";}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){foot.ForeColor=FileLook.Amber;foot.Text="Could not save there. Choose another folder.";}
    }
    void Delete()
    {
        // Lines that arrive while the password is typed are not part of this.
        var ids=shown.Where(a=>!ActivityLog.Running(a.Id)).Select(a=>a.Id).ToHashSet();
        if(ids.Count==0){foot.ForeColor=FileLook.Amber;foot.Text="There is nothing to delete here. What still runs stays.";return;}
        bool? has=null;
        try{using var link=new PairLink(profiles);has=link.Protected;}
        catch(Exception ex)when(ex is not OutOfMemoryException){}
        if(has==null){foot.ForeColor=FileLook.Amber;foot.Text="The pairing profile is busy right now. Try again in a moment.";return;}
        if(has==false&&!OwnerDialog.Ensure(this,profiles))return;
        using var form=new DeleteRecordsDialog(ids,all.Count-ids.Count,Owner);
        form.ShowDialog(this);
        bool Owner(string secret){using var link=new PairLink(profiles);return link.IsOwner(secret);}
    }
    static string Csv(IEnumerable<Activity> rows)
    {
        // Spreadsheets run text that starts like a formula, and names of files come from other PCs.
        static string Field(string s)=>"\""+(s.Length>0&&"=+-@".Contains(s[0])?"'"+s:s).Replace("\"","\"\"")+"\"";
        static string Time(DateTime? t)=>t?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")??"";
        var text=new StringBuilder("Started,Ended,System,Type,Activity,Result,Problem,Details\r\n");
        foreach(var a in rows)text.AppendJoin(',',new[]{Time(a.At),Time(a.End),Both(a.System),Kinds.FirstOrDefault(k=>k.Kind==a.Kind).Label??a.Kind,a.What,a.End==null?Outcome(a):a.Result,a.Problem?"Yes":"",a.Detail}.Select(Field)).Append("\r\n");
        return text.ToString();
    }
    internal static void CheckUi()
    {
        static void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Activity window: "+what);}
        string dir=Directory.CreateTempSubdirectory("LanternActivity").FullName;
        try
        {
            ActivityLog.Open(dir);
            ActivityLog.Add(ActivityLog.Access,Environment.MachineName,"Lantern Controller opened","Version "+Application.ProductVersion.Split('+')[0]);
            ActivityLog.Add(ActivityLog.Access,Environment.MachineName,"Owner password entered","Wrong password",true);
            ActivityLog.Begin(ActivityLog.Session,"LAPTOP","Remote control").Done("Ended from the other PC");
            ActivityLog.Add(ActivityLog.Files,"LAPTOP","Upload folder mods","120 files, 45.2 MB",false,@"C:\Games\mods to D:\Server\mods");
            ActivityLog.Add(ActivityLog.Files,"Game server","=Delete old.log","Done",false,"/root/old.log");
            ActivityLog.Add(ActivityLog.Install,"LAPTOP","Uninstall Example Studio 1.7","Example Studio was not uninstalled. Its uninstaller reported error 1.",true);
            var session=ActivityLog.Begin(ActivityLog.Session,"Game server","Command line as root");
            using var form=new ActivityWindow(Path.Combine(dir,"pairing")){Opacity=0,ShowInTaskbar=false};
            void Until(Func<bool> done,string what)
            {
                var clock=System.Diagnostics.Stopwatch.StartNew();
                while(!done()){Require(clock.Elapsed.TotalSeconds<10,what);Application.DoEvents();Thread.Sleep(5);}
            }
            form.Show();
            Until(()=>form.shown.Length==7,"reads the log");
            Require(form.shown[0].Id==session.Id&&form.Cell(0,3).Item1=="In progress","newest first, with what is running");
            form.list.SelectedIndices.Add(3);form.Describe();
            Require(form.detail.Text.Contains(@"D:\Server\mods"),"details");
            using(var image=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(image,new(Point.Empty,image.Size));image.Save("activity.local.png");}
            session.Done("Ended");
            Until(()=>form.shown[0].End!=null,"a session ends while the window is open");
            Require(form.Picked?.What=="Upload folder mods","keeps the selection");
            form.problems.Checked=true;
            Require(form.shown.Length==2,"problems only");
            form.problems.Checked=false;form.kind.SelectedIndex=2;
            Require(form.shown.Length==2,"type of activity");
            form.kind.SelectedIndex=0;form.Only("Game server");
            Require(form.shown.Length==2,"one system");
            form.system.SelectedIndex=0;form.search.Text="example studio";
            Require(form.shown.Length==1,"search");
            form.search.Text="";
            string csv=Csv(form.shown);
            Require(csv.Split("\r\n").Length==9&&csv.Contains("\"'=Delete old.log\""),"CSV");
            Require(Lasted(TimeSpan.FromMinutes(125))=="2 h 5 min"&&Lasted(TimeSpan.FromSeconds(9))=="9 s","durations");
            form.Only("LAPTOP");
            DeleteRecordsDialog.CheckUi(form.shown.Select(a=>a.Id).ToHashSet(),form.all.Count-form.shown.Length,Path.Combine(dir,"pairing"));
            form.system.SelectedIndex=0;
            // Seven lines, less three of LAPTOP, plus the refused password and the deletion.
            Until(()=>form.shown.Length==6&&form.shown[0].What=="Activity records deleted"&&form.shown.All(a=>a.System!="LAPTOP"),"shows that records were deleted");
        }
        finally{ActivityLog.Shut();Directory.Delete(dir,true);}
    }
}

// Always asks for the owner password, also while Lantern is unlocked, and never unlocks it.
internal sealed class DeleteRecordsDialog : SupportForm
{
    readonly IReadOnlySet<string> ids;
    readonly Func<string,bool> owner;
    readonly TextBox secret;
    readonly Label status;
    readonly Button delete;
    internal DeleteRecordsDialog(IReadOnlySet<string> ids,int others,Func<string,bool> owner):base("Delete activity records",304)
    {
        this.ids=ids;this.owner=owner;
        StartPosition=FormStartPosition.CenterParent;MinimizeBox=false;ShowInTaskbar=false;
        Head(Shelf.Bin,ids.Count==1?"Delete 1 record?":$"Delete {ids.Count:N0} records?",
            (others==0?"This deletes the whole log.":$"This deletes the records in the list that have ended. {(others==1?"1 other record stays":$"{others:N0} other records stay")}.")+
            " It cannot be undone. One new line will say when records were deleted and how many.",Shelf.Rose,Shelf.DarkRed);
        secret=Input("Owner password",true);secret.MaxLength=200;
        status=Say("Enter the owner password to delete.",2,6);
        delete=Shelf.Danger(Make("Delete",async(_,_)=>await Begin()));
        var cancel=Make("Cancel",(_,_)=>DialogResult=DialogResult.Cancel);
        Foot(cancel,delete);CancelButton=cancel;
        AcceptButton=delete;
        Shown+=(_,_)=>secret.Focus();
    }
    async Task Begin()
    {
        if(secret.TextLength==0){status.Text="Enter the owner password to delete.";return;}
        delete.Enabled=secret.Enabled=false;status.Text="Checking…";
        string typed=secret.Text;
        secret.Clear();
        try
        {
            bool right=await Task.Run(()=>owner(typed));
            if(IsDisposed||DialogResult!=DialogResult.None)return; // Cancelled in the meantime.
            if(!right)
            {
                ActivityLog.Add(ActivityLog.Access,Environment.MachineName,"Deleting activity records refused","Wrong owner password",true);
                status.Text="That password does not match.";
                return;
            }
            await Task.Run(()=>ActivityLog.Delete(ids));
            if(!IsDisposed)DialogResult=DialogResult.OK;
        }
        catch(Exception ex)when(ex is not OutOfMemoryException)
        {
            if(!IsDisposed)status.Text="Lantern could not delete all of them. A file may be in use. Try again in a moment.";
        }
        finally{if(!IsDisposed){delete.Enabled=secret.Enabled=true;secret.Focus();}}
    }
    internal static void CheckUi(IReadOnlySet<string> ids,int others,string profiles)
    {
        static void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Delete records: "+what);}
        using var link=new PairLink(profiles);
        link.Protect("the right password");
        OwnerLock.Lock();
        int before=ActivityLog.Read().Count;
        using var form=new DeleteRecordsDialog(ids,others,link.IsOwner){Opacity=0};
        form.Show();
        void Try(string password)
        {
            form.secret.Text=password;form.delete.PerformClick();
            var clock=System.Diagnostics.Stopwatch.StartNew();
            while(!form.delete.Enabled){Require(clock.Elapsed.TotalSeconds<15,"answers");Application.DoEvents();Thread.Sleep(5);}
        }
        using(var shot=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(shot,new Rectangle(Point.Empty,shot.Size));shot.Save("activity-delete.local.png");}
        Try("");
        Require(ActivityLog.Read().Count==before&&form.secret.UseSystemPasswordChar,"needs a password");
        Try("the wrong password");
        Require(ActivityLog.Read().Count==before+1&&ActivityLog.Read()[^1].Problem&&form.DialogResult==DialogResult.None&&form.secret.Text=="","a wrong password deletes nothing and is recorded");
        Try("the right password");
        Require(form.DialogResult==DialogResult.OK&&ActivityLog.Read().All(a=>!ids.Contains(a.Id)),"the right password deletes them");
        Require(!OwnerLock.Unlocked,"does not unlock Lantern");
    }
}

sealed partial class Dashboard
{
    ActivityWindow? activity;
    static string Version=>Application.ProductVersion.Split('+')[0];
    void InitActivity()
    {
        ActivityLog.Open(Path.Combine(DataFolder,"Activity"));
        ActivityLog.Add(ActivityLog.Access,Environment.MachineName,"Lantern Controller opened","Version "+Version);
        // Lantern can stay open for weeks.
        static void Expire()=>Task.Run(()=>ActivityLog.Expire(DateTime.UtcNow));
        var expiry=new System.Windows.Forms.Timer{Interval=3_600_000};
        expiry.Tick+=(_,_)=>Expire();
        expiry.Start();Expire();
        FormClosed+=(_,_)=>{
            expiry.Dispose();
            ActivityLog.FinishAll("Ended because Lantern was closed");
            ActivityLog.Add(ActivityLog.Access,Environment.MachineName,"Lantern Controller closed");
        };
    }
    void OpenActivity(string system="")
    {
        if(activity is {IsDisposed:false})
        {
            if(activity.WindowState==FormWindowState.Minimized)activity.WindowState=FormWindowState.Normal;
            activity.Only(system);
            activity.Activate();
            return;
        }
        activity=new(Profiles,system);
        activity.FormClosed+=(_,_)=>activity=null;
        activity.Show();
    }
    static void Note(string system,string what,string result="",bool problem=false)=>ActivityLog.Add(ActivityLog.Access,system,what,result,problem);
    // Which PCs are paired only changes in the pairing window.
    void NotePairings(Target[] before)
    {
        if(targetNote!="")return; // The list could not be read.
        var now=machines.Where(m=>m.Peer!=null).ToArray();
        foreach(var t in now.Where(t=>before.All(b=>b.Peer!.Pin!=t.Peer!.Pin)))Note(t.RealName,"Paired with this Controller");
        foreach(var t in before.Where(b=>now.All(t=>t.Peer!.Pin!=b.Peer!.Pin)))
        {
            Note(t.RealName,"Pairing removed from this Controller");
            // A PC that was paired again keeps its nickname and picture.
            if(now.FirstOrDefault(n=>n.RealName.Equals(t.RealName,StringComparison.OrdinalIgnoreCase)&&before.All(b=>b.Peer!.Pin!=n.Peer!.Pin)) is {} same)Looks.Move(KeyOf(t),KeyOf(same));
            else Looks.Forget(KeyOf(t));
        }
        if(view==View.Targets)Filter();
    }
}
