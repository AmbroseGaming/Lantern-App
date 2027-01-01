namespace Lantern;

// Which FTB modpack a new server should get. Nothing happens on the system before the summary is confirmed.
internal sealed class GamePackDialog : SupportForm
{
    internal GameOrder? Result;
    readonly GameHost host;
    readonly Func<string,Task<GamePack[]>> find;
    readonly Func<GamePackVersion,string,int,int,Task<GameOrder>> order;
    readonly TextBox search,name,port,memory;
    readonly SoftChoice pack,version;
    readonly SoftCheck terms;
    readonly Label about,status;
    readonly Button make,look;
    bool busy;
    string given="";
    internal GamePackDialog(string system,GameHost h,GamePack[] popular,int free,Func<string,Task<GamePack[]>> seek,Func<GamePackVersion,string,int,int,Task<GameOrder>> ask):base("New FTB server",520)
    {
        host=h;find=seek;order=ask;
        StartPosition=FormStartPosition.CenterParent;MinimizeBox=false;
        Head(GameWindow.Glyph,"New FTB server",$"FTB's own installer makes it on {system}. Servers that exist already stay as they are.");
        search=Input("Search FTB, such as StoneBlock",false,0,366);search.MaxLength=60;
        look=Shelf.Quiet(Make("Search",async(_,_)=>await Search()));Place(look,24+378,Y,94,38);Y+=50;
        pack=Block(new SoftChoice{AccessibleName="Modpack"},38,10);
        about=Say("",3,8);
        Say("Version",1,2);
        version=Block(new SoftChoice{AccessibleName="Version"},38,12);
        name=Input("Name of the server");name.MaxLength=40;
        Say("Port, and the most memory it may use in GB",1,2);
        port=Input("Port",false,0,250);port.Text=free.ToString();port.MaxLength=5;
        memory=Input("Memory in GB",false,262,250);memory.MaxLength=3;
        terms=Tick("I accept Minecraft's EULA for this server");
        Say(GameInstall.Terms,1,8);
        status=Say("",3,6);
        make=Make("Next",async(_,_)=>await Next(),true);
        var cancel=Make("Cancel",(_,_)=>DialogResult=DialogResult.Cancel);
        var read=Make("Read the EULA",(_,_)=>GameNewDialog.Terms());
        Foot(cancel,read,make);AcceptButton=make;CancelButton=cancel;
        // Enter in the search box searches.
        search.Enter+=(_,_)=>AcceptButton=look;search.Leave+=(_,_)=>AcceptButton=make;
        pack.SelectedIndexChanged+=(_,_)=>Choose();
        version.SelectedIndexChanged+=(_,_)=>Suggest();
        Show(popular);
    }
    void Show(GamePack[] packs)
    {
        pack.Items.Clear();pack.Items.AddRange(packs);
        if(packs.Length>0)pack.SelectedIndex=0;else Choose();
    }
    void Choose()
    {
        var p=pack.SelectedItem as GamePack;
        about.Text=p?.About??"";
        version.Items.Clear();
        if(p!=null){version.Items.AddRange(p.Versions);version.SelectedIndex=0;}
        // A name that the person typed stays.
        if(name.Text==given)name.Text=given=p==null?"":p.Name.Length>40?p.Name[..40].Trim():p.Name;
        Free();
    }
    void Suggest()
    {
        if(version.SelectedItem is not GamePackVersion v)return;
        memory.Text=GamePacks.Memory(v,host.Memory).ToString();
        if(busy)return;
        double most=host.Memory/(double)(1L<<30);
        status.ForeColor=v.Least/1024.0>=most?Shelf.Amber:Shelf.Muted;
        status.Text=v.Best>0?$"FTB recommends {v.Best/1024.0:0.#} GB of memory for this pack{(v.Least>0?$", and at least {v.Least/1024.0:0.#} GB":"")}. This system has {most:0.#} GB.":"";
    }
    void Free(){make.Enabled=!busy&&pack.SelectedItem!=null;look.Enabled=!busy;}
    void Warn(string text){status.ForeColor=Shelf.Amber;status.Text=text;}
    async Task Work(string what,Func<Task> run)
    {
        if(busy)return;
        busy=true;Free();status.ForeColor=Shelf.Muted;status.Text=what;
        try{await run();}
        catch(InvalidDataException ex){if(!IsDisposed)Warn(ex.Message);}
        catch(OperationCanceledException){if(!IsDisposed)Warn("The connection has ended.");}
        finally{busy=false;if(!IsDisposed)Free();}
    }
    Task Search()=>Work("Searching…",async()=>{
        var found=await find(search.Text);
        if(IsDisposed||DialogResult!=DialogResult.None)return;
        if(found.Length==0){Warn($"FTB has no finished modpack for {search.Text.Trim()}.");return;}
        busy=false;Show(found);
    });
    Task Next()=>Work("Checking…",async()=>{
        if(version.SelectedItem is not GamePackVersion v)throw new InvalidDataException("Choose a modpack.");
        if(!terms.Checked)throw new InvalidDataException("Minecraft does not start without its EULA. Read it and tick the box if you accept it.");
        if(!int.TryParse(port.Text.Trim(),out int at))throw new InvalidDataException("Type a port from 1024 to 65534.");
        if(!int.TryParse(memory.Text.Trim(),out int most))throw new InvalidDataException("Type the memory as a whole number of GB.");
        var o=await order(v,name.Text,at,most);
        if(IsDisposed||DialogResult!=DialogResult.None)return;
        status.Text="";
        if(LanternBox.Show(this,$"Make {o.Name}?\n\n{GameInstall.Plan(o,host)}","Install",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        Result=o;DialogResult=DialogResult.OK;
    });
    internal string TestSaid=>status.Text;
    internal bool TestReady=>!busy;
    internal string TestPacks=>string.Join("|",pack.Items.Cast<object>());
    internal void TestSearch(string text){search.Text=text;look.PerformClick();}
    internal void Try(string title,int at,bool accept){name.Text=title;port.Text=at.ToString();memory.Text="1";terms.Checked=accept;make.PerformClick();}
    internal static void CheckUi()
    {
        static void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("New FTB server: "+what);}
        var h=new GameHost(true,"/root",true,true,true,[],[],16L<<30,90L<<30,[]);int asked=0;
        GamePack Pack(int id,string title,int best)=>new(id,title,"About "+title,[new(id,title,id*10+1,"1.1","1.21.1",21,4096,best),new(id,title,id*10,"1.0","1.21.1",21,4096,6144)]);
        using var form=new GamePackDialog("Game server",h,[Pack(1,"Stone",8192),Pack(2,"Sky",32768)],25566,text=>Task.FromResult(text=="none"?Array.Empty<GamePack>():[Pack(3,"Found "+text,0)]),
            (v,n,p,m)=>{asked++;throw new InvalidDataException($"{v.Id} {n} {p} {m}");}){Opacity=0,ShowInTaskbar=false};
        form.Show();Application.DoEvents();
        Require(form.name.Text=="Stone"&&form.memory.Text=="8"&&form.TestSaid.Contains("recommends 8 GB")&&form.version.Items.Count==2,"the most popular pack, with what it needs: "+form.TestSaid);
        form.pack.SelectedIndex=1;Require(form.name.Text=="Sky"&&form.memory.Text=="15","never more memory than there is: "+form.memory.Text);
        form.name.Text="Mine";form.pack.SelectedIndex=0;Require(form.name.Text=="Mine","keeps a name that was typed");
        form.TestSearch("none");Require(form.TestPacks=="Stone|Sky"&&form.TestSaid.Contains("no finished modpack"),"a search without a result changes nothing");
        form.TestSearch("One");Require(form.TestPacks=="Found One"&&form.TestReady&&form.make.Enabled,"a search: "+form.TestPacks);
        form.Try("World",25570,false);Require(asked==0&&form.TestSaid.Contains("EULA"),"nothing without the EULA");
        form.Try("World",25570,true);Require(asked==1&&form.TestSaid=="31 World 25570 1"&&form.Result==null,"says why it cannot be done: "+form.TestSaid);
    }
}
