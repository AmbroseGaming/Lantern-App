namespace Lantern;

// Chooses a program from the other PC's Start menu, or takes a path, a file or an address to open there.
internal sealed class StartProgram : SupportForm
{
    readonly TextBox name,extra;
    readonly SoftList list=new(){AccessibleName="Start menu"};
    readonly Button start;
    readonly StartItem[] items;
    internal string Target=>Picked?.Path??name.Text.Trim();
    internal string Extra=>extra.Text.Trim();
    internal string Chosen=>Picked?.Name??name.Text.Trim();
    // A name typed in full, or the marked line. Anything else is taken as typed.
    StartItem? Picked=>list.SelectedItem is Line line?line.Item:items.FirstOrDefault(i=>i.Name.Equals(name.Text.Trim(),StringComparison.CurrentCultureIgnoreCase));
    sealed record Line(StartItem Item){public override string ToString()=>Item.Name;}
    internal StartProgram(string pc,StartItem[] found):base("Start a program",560,500)
    {
        items=found;
        MinimizeBox=false;ShowInTaskbar=false;StartPosition=FormStartPosition.CenterParent;
        Head(Shelf.Apps,"Start a program",$"It opens on {pc}, on the screen of whoever is signed in there, with that person's rights.");
        name=Input("Search, or enter a path such as C:\\Tools\\app.exe");name.MaxLength=1000;name.AccessibleName="Program";
        Place(list,37,Y+10,426,240);
        Shelf.Field(list,Shelf.Strip,38,13,false);
        Y+=260+12;
        extra=Input("Arguments, usually empty");extra.MaxLength=4000;extra.AccessibleName="Arguments";
        start=Make("Start",(_,_)=>DialogResult=DialogResult.OK,true);start.Enabled=false;
        var cancel=Make("Cancel",(_,_)=>DialogResult=DialogResult.Cancel);
        Foot(cancel,start);
        AcceptButton=start;CancelButton=cancel;
        name.TextChanged+=(_,_)=>Fill();
        name.KeyDown+=(_,e)=>{
            if(e.KeyCode is not (Keys.Down or Keys.Up)||list.Items.Count==0)return;
            e.Handled=true;list.SelectedIndex=Math.Clamp(list.SelectedIndex+(e.KeyCode==Keys.Down?1:-1),0,list.Items.Count-1);
        };
        list.SelectedIndexChanged+=(_,_)=>start.Enabled=Target!="";
        list.DoubleClick+=(_,_)=>{if(list.SelectedItem!=null)DialogResult=DialogResult.OK;};
        Fill();
    }
    void Fill()
    {
        string text=name.Text.Trim();
        list.BeginUpdate();list.Items.Clear();
        list.Items.AddRange([..items.Where(i=>i.Name.Contains(text,StringComparison.CurrentCultureIgnoreCase)).Select(i=>new Line(i))]);
        // A path is opened as typed. A search marks its first result, so that Enter starts what is shown.
        if(text!=""&&list.Items.Count>0&&text.IndexOfAny(['\\','/',':'])<0)list.SelectedIndex=0;
        list.EndUpdate();
        start.Enabled=Target!="";
    }
    internal static void Check()
    {
        using var form=new StartProgram("PC-7",[new("Calculator",@"C:\Menu\Calculator.lnk"),new("Example Studio",@"C:\Menu\Example Studio.lnk"),new("Notepad",@"C:\Menu\Notepad.lnk")]){Opacity=0};
        form.Show();
        void Is(bool ok,string what){if(!ok)throw new InvalidOperationException("Start a program: "+what);}
        Is(form.list.Items.Count==3&&!form.start.Enabled,"list");
        form.name.Text="stud";
        Is(form is {Target:@"C:\Menu\Example Studio.lnk",Chosen:"Example Studio",start.Enabled:true},"search");
        using(var image=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(image,new Rectangle(Point.Empty,image.Size));image.Save("start-program.local.png");}
        form.name.Text=@"C:\Tools\app.exe";
        Is(form.Target==@"C:\Tools\app.exe"&&form.list.Items.Count==0,"path");
    }
}
