namespace Lantern;

// One system in the lower list. Empty Detail has nothing to add.
internal sealed record HealthRow(string Key,string Name,(string Text,Color Color) Space,(string Text,Color Color) Drives,(string Text,Color Color) Heat,string Read,string Detail);

// Problems at the top, and below them what every system reports.
internal sealed class HealthWindow : Form
{
    readonly DarkList problems=new(){MultiSelect=false,AccessibleName="Problems"},systems=new(){MultiSelect=false,AccessibleName="All systems"};
    readonly Label title=FileLook.Text("",Color.White),foot=FileLook.Text("",FileLook.Muted);
    readonly TextBox detail=new(){Dock=DockStyle.Fill,ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,ForeColor=Shelf.Muted,AccessibleName="Details"};
    readonly Button ignore;
    Alert[] alerts=[];
    HealthRow[] rows=[];
    bool upper=true,filling;
    int S(int v)=>v*DeviceDpi/96;
    protected override bool ShowWithoutActivation=>Opacity==0;
    internal HealthWindow(Action<Alert,bool> ignoring,Action limits)
    {
        Text="Lantern  •  Health";
        Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Font=new Font("Segoe UI",9.5f);BackColor=FileLook.Base;ForeColor=Color.White;
        StartPosition=FormStartPosition.CenterScreen;
        ClientSize=new(S(1000),S(640));MinimumSize=new(S(760),S(460));
        Padding=new(S(20),S(12),S(20),S(8));
        title.Font=new Font("Segoe UI",14.5f,FontStyle.Bold);
        ignore=FileLook.Button("Ignore",()=>{if(Picked is {} a)ignoring(a,!a.Ignored);});
        var bar=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=3,RowCount=1,Margin=Padding.Empty};
        bar.ColumnStyles.Add(new(SizeType.Percent,100));bar.ColumnStyles.Add(new(SizeType.AutoSize));bar.ColumnStyles.Add(new(SizeType.AutoSize));
        bar.Controls.AddRange([title,ignore,FileLook.Button("Limits…",limits,Shelf.Settings)]);
        problems.SetColumns(("System",18,false),("Problem",16,false),("Details",50,false),("Since",16,false));
        systems.SetColumns(("System",20,false),("Least free space",28,false),("Drives",20,false),("Temperature",20,false),("Read",12,false));
        problems.Cell=(i,c)=>i>=alerts.Length?("",Color.White):Dim(alerts[i],c switch{0=>(NameOf(alerts[i].System),Color.White),
            1=>(alerts[i].Short,alerts[i].Level>1?FileLook.Bad:FileLook.Amber),2=>(alerts[i].Text,Color.White),_=>(alerts[i].Ignored?"Ignored":alerts[i].Since.ToString("g"),FileLook.Muted)});
        systems.Cell=(i,c)=>i>=rows.Length?("",Color.White):c switch{0=>(rows[i].Name,Color.White),1=>rows[i].Space,2=>rows[i].Drives,3=>rows[i].Heat,_=>(rows[i].Read,FileLook.Muted)};
        var page=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=6,Margin=Padding.Empty};
        page.RowStyles.Add(new(SizeType.Absolute,S(48)));page.RowStyles.Add(new(SizeType.Percent,42));
        page.RowStyles.Add(new(SizeType.Absolute,S(44)));page.RowStyles.Add(new(SizeType.Percent,58));
        page.RowStyles.Add(new(SizeType.Absolute,S(124)));page.RowStyles.Add(new(SizeType.Absolute,S(28)));
        var second=FileLook.Text("All systems",Color.White);second.Font=new Font("Segoe UI",11,FontStyle.Bold);
        title.Margin=second.Margin=Padding.Empty;
        detail.Margin=new(S(14),S(21),S(14),S(12));
        Shelf.Field(detail,Shelf.Strip,38,13,false);
        page.Controls.AddRange([bar,problems,second,systems,detail,foot]);
        Controls.Add(page);
        FileLook.DarkTitle(this);
        problems.SelectedIndexChanged+=(_,_)=>{if(filling)return;if(problems.Chosen is [_])upper=true;Describe();};
        systems.SelectedIndexChanged+=(_,_)=>{if(filling)return;if(systems.Chosen is [_])upper=false;Describe();};
        problems.GotFocus+=(_,_)=>{upper=true;Describe();};
        systems.GotFocus+=(_,_)=>{upper=false;Describe();};
    }
    static (string,Color) Dim(Alert a,(string Text,Color Color) cell)=>a.Ignored?(cell.Text,FileLook.Muted):cell;
    string NameOf(string key)=>rows.FirstOrDefault(r=>r.Key==key)?.Name??"Removed system";
    Alert? Picked=>problems.Chosen is [var i]&&i<alerts.Length?alerts[i]:null;
    HealthRow? Chosen=>systems.Chosen is [var i]&&i<rows.Length?rows[i]:null;
    internal void Display(Alert[] next,HealthRow[] all,string note)
    {
        if(IsDisposed)return;
        var picked=Picked;string? chosen=Chosen?.Key;
        filling=true;
        try
        {
            alerts=next;rows=all;
            void Fill(DarkList list,int count,int at)
            {
                list.SelectedIndices.Clear();
                list.SetCount(count);
                if(at>=0)list.SelectedIndices.Add(at);
                list.Invalidate();
            }
            Fill(problems,alerts.Length,picked==null?-1:Array.FindIndex(alerts,a=>a.System==picked.System&&a.Id==picked.Id));
            Fill(systems,rows.Length,Array.FindIndex(rows,r=>r.Key==chosen));
        }
        finally{filling=false;}
        int now=alerts.Count(a=>!a.Ignored);
        title.Text=now==0?"Nothing needs attention":now==1?"1 thing needs attention":$"{now} things need attention";
        title.ForeColor=now==0?FileLook.Good:FileLook.Amber;
        foot.Text=note;
        Describe();
    }
    internal void Point(string key)
    {
        int at=Array.FindIndex(rows,r=>r.Key==key);
        if(at<0)return;
        upper=false;systems.SelectedIndices.Clear();systems.SelectedIndices.Add(at);systems.EnsureVisible(at);Describe();
    }
    void Describe()
    {
        ignore.Enabled=Picked!=null;
        ignore.Text=Picked is {Ignored:true}?"Stop ignoring":"Ignore";
        string text=upper&&Picked is {} a?$"{NameOf(a.System)}   •   {a.Short}\n{a.Text}\nSince {a.Since:f}"+(a.Ignored?"\nIgnored: Lantern sends no notification for it.":""):
            Chosen is {} r?r.Name+"\n"+r.Detail:"Choose a line to see everything about it.";
        text=text.Replace("\n","\r\n");
        if(detail.Text!=text)detail.Text=text;
    }
    internal static void CheckUi()
    {
        static void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Health window: "+what);}
        (Alert,bool)? asked=null;
        using var form=new HealthWindow((a,yes)=>asked=(a,yes),()=>{}){Opacity=0,ShowInTaskbar=false};
        form.Show();
        HealthRow Row(string key,string name,string space,Color c,string drives,string heat)=>new(key,name,(space,c),(drives,drives=="1 failing"?FileLook.Bad:Color.White),(heat,Color.White),"10:42 PM",space+"\nMore about it");
        var rows=new[]{Row("a","Kitchen PC","C:  6.1 GB (2.6%)",FileLook.Bad,"2 good","Drive 41 °C"),Row("b","Attic PC","D:  310 GB (31%)",Color.White,"1 failing","Drive 38 °C, PC 52 °C"),Row("c","Home NAS","/volume1  4.45 TB (41%)",Color.White,"All present","46 °C")};
        var alerts=new Alert[]{new("b","disk:0","Drive failing","WDC WD10EZEX (drive 0) may fail. The drive expects to fail soon. Copy what matters from it to another drive soon.",2,DateTime.Now),
            new("a","space:C:","Almost full","Drive C: has 6.1 GB free of 238 GB (2.6%).",2,DateTime.Now.AddHours(-3)),new("c","space:/volume2","Low disk space","Volume /volume2 has 80 GB free of 1.8 TB (4%).",1,DateTime.Now.AddDays(-9),true)};
        form.Display(alerts,rows,"Read every few minutes.");
        Require(form.title.Text.StartsWith("2 things")&&!form.ignore.Enabled,"counts what is not ignored");
        form.problems.SelectedIndices.Add(2);
        Require(form.ignore is {Enabled:true,Text:"Stop ignoring"}&&form.detail.Text.Contains("no notification"),"an ignored one");
        form.ignore.PerformClick();
        Require(asked is ({Id:"space:/volume2"},false),"stops ignoring it");
        form.Display(alerts[1..],rows,"");
        Require(form.Picked?.Id=="space:/volume2","keeps the choice when the list changes");
        form.Point("b");
        Require(form.detail.Text.StartsWith("Attic PC"),"shows a system");
        form.Display(alerts,rows,"PCs report every 5 minutes, the NAS every 15.");
        Application.DoEvents();
        using(var shot=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(shot,new Rectangle(System.Drawing.Point.Empty,shot.Size));shot.Save("health.local.png");}
        form.Display([],rows,"");
        Require(form.title.Text=="Nothing needs attention"&&!form.ignore.Enabled,"all good");
        LimitsDialog.CheckUi();
    }
}

internal sealed class LimitsDialog : SupportForm
{
    internal AlertLimits? Result;
    readonly TickList names;
    readonly NumericUpDown[] numbers;
    readonly CheckBox notify;
    internal LimitsDialog(AlertLimits now,(string Key,string Name)[] systems):base("Limits",520)
    {
        MinimizeBox=false;
        Head(Shelf.Health,"When Lantern warns you","Lantern checks every paired PC and your NAS, also while its window is hidden.");
        NumericUpDown Number(string label,string unit,int value,int least,int most)
        {
            Place(new Label{Text=label,ForeColor=Color.White,TextAlign=ContentAlignment.MiddleLeft,UseMnemonic=false},22,Y,370,36);
            Place(new Label{Text=unit,ForeColor=Shelf.Muted,TextAlign=ContentAlignment.MiddleLeft},476,Y,62,36);
            var box=Place(new NumericUpDown{Minimum=least,Maximum=most,Value=Math.Clamp(value,least,most),ForeColor=Color.White,BorderStyle=BorderStyle.None,AccessibleName=label},406,Y+9,56,18);
            Shelf.Field(box,null,36,9);
            Y+=36+6;
            return box;
        }
        numbers=[Number("A drive has less free space than","%",now.Space,1,50),
            Number("A drive that has no limit of its own is warmer than","°C",now.Drive,30,100),
            Number("Windows or the NAS reports a temperature above","°C",now.Heat,40,120),
            Number("A system stops answering for","minutes",now.Offline,1,240)];
        Y+=4;
        notify=Tick("Also show a Windows notification on this PC",now.Notify,true);
        Y+=6;
        Place(new Label{Text="Tell me when these stop answering",ForeColor=Shelf.Muted},22,Y,512,22);Y+=26;
        names=new TickList{AccessibleName="Systems to watch"};
        Block(names,Math.Clamp(systems.Length*32+12,76,172));
        foreach(var (key,name) in systems)names.Add(name,now.Watches(key));
        var save=Make("Save",(_,_)=>{
            // A choice for a system that is not in the list right now stays.
            var known=systems.Select(s=>s.Key).ToHashSet();
            Result=new AlertLimits((int)numbers[0].Value,(int)numbers[1].Value,(int)numbers[2].Value,(int)numbers[3].Value,notify.Checked,
                [..(now.Quiet??[]).Where(q=>!known.Contains(q)),..systems.Where((_,i)=>!names.GetItemChecked(i)).Select(s=>s.Key)]).Sane();
            DialogResult=DialogResult.OK;
        },true);
        var cancel=Make("Cancel",(_,_)=>DialogResult=DialogResult.Cancel);
        Foot(cancel,save);AcceptButton=save;CancelButton=cancel;
    }
    internal static void CheckUi()
    {
        using var form=new LimitsDialog(new AlertLimits(Quiet:["b","gone"]).Sane(),[("a","Kitchen PC"),("b","Attic PC"),("c","Home NAS")]){Opacity=0,ShowInTaskbar=false};
        form.Show();Application.DoEvents();
        using(var shot=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(shot,new Rectangle(Point.Empty,shot.Size));shot.Save("limits.local.png");}
        form.numbers[0].Value=15;form.names.SetItemChecked(2,false);
        ((Button)form.AcceptButton!).PerformClick();
        if(form.Result is not {Space:15,Offline:5,Notify:true} r||!r.Quiet!.Order().SequenceEqual(["b","c","gone"]))throw new InvalidOperationException("Limits");
    }
}
