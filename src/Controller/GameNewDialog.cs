namespace Lantern;

// What a new Minecraft server should be. Nothing happens on the system before the summary is confirmed.
internal sealed class GameNewDialog : SupportForm
{
    internal GameOrder? Result;
    readonly GameHost host;
    readonly GameVersion[] versions;
    readonly Func<GameVersion,string,int,int,Task<GameOrder>> order;
    readonly TextBox name,port,memory;
    readonly SoftChoice version;
    readonly SoftCheck terms;
    readonly Label status;
    readonly Button make;
    internal GameNewDialog(string system,GameHost h,GameVersion[] all,int free,Func<GameVersion,string,int,int,Task<GameOrder>> ask):base("New Minecraft server",520)
    {
        host=h;versions=all;order=ask;
        StartPosition=FormStartPosition.CenterParent;MinimizeBox=false;
        Head(GameWindow.Glyph,"New Minecraft server",$"Lantern makes it on {system}, with the original server from Mojang. Servers that exist already stay as they are.");
        name=Input("Name, such as Family world");name.MaxLength=40;
        Say("Version",1,2);
        version=Block(new SoftChoice{AccessibleName="Version"},38,12);
        version.Items.AddRange([..all.Select(v=>v.Id)]);version.SelectedIndex=0;
        Say("Port, and the most memory it may use in GB",1,2);
        port=Input("Port",false,0,250);port.Text=free.ToString();port.MaxLength=5;
        memory=Input("Memory in GB",false,262,250);memory.Text=Math.Clamp(h.Memory/(4L<<30),2,4).ToString();memory.MaxLength=3;
        terms=Tick("I accept Minecraft's EULA for this server");
        Say(GameInstall.Terms,1,8);
        status=Say("",3,6);
        make=Make("Next",async(_,_)=>await Next(),true);
        var cancel=Make("Cancel",(_,_)=>DialogResult=DialogResult.Cancel);
        var read=Make("Read the EULA",(_,_)=>Terms());
        Foot(cancel,read,make);AcceptButton=make;CancelButton=cancel;
    }
    internal static void Terms(){try{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(GameInstall.Terms){UseShellExecute=true});}catch(Exception ex)when(ex is System.ComponentModel.Win32Exception or InvalidOperationException){}}
    async Task Next()
    {
        void Say(string text){status.ForeColor=Shelf.Amber;status.Text=text;}
        if(!terms.Checked){Say("Minecraft does not start without its EULA. Read it and tick the box if you accept it.");return;}
        if(!int.TryParse(port.Text.Trim(),out int at)){Say("Type a port from 1024 to 65534.");return;}
        if(!int.TryParse(memory.Text.Trim(),out int most)){Say("Type the memory as a whole number of GB.");return;}
        make.Enabled=false;status.ForeColor=Shelf.Muted;status.Text="Checking…";
        try
        {
            var o=await order(versions[Math.Max(0,version.SelectedIndex)],name.Text,at,most);
            if(IsDisposed||DialogResult!=DialogResult.None)return;
            status.Text="";
            if(LanternBox.Show(this,$"Make {o.Name}?\n\n{GameInstall.Plan(o,host)}","Install",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            Result=o;DialogResult=DialogResult.OK;
        }
        catch(InvalidDataException ex){if(!IsDisposed)Say(ex.Message);}
        catch(OperationCanceledException){if(!IsDisposed)Say("The connection has ended.");}
        finally{if(!IsDisposed)make.Enabled=true;}
    }
    internal string TestSaid=>status.Text;
    internal bool TestReady=>make.Enabled;
    internal void Try(string title,int at,bool accept){name.Text=title;port.Text=at.ToString();memory.Text="1";terms.Checked=accept;make.PerformClick();}
    internal static void CheckUi()
    {
        static void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("New game server: "+what);}
        var h=new GameHost(true,"/root",true,true,true,[],[21],16L<<30,90L<<30,[]);int asked=0;
        using var form=new GameNewDialog("Game server",h,[new("1.21.11",true,default,""),new("1.20.1",true,default,"")],25566,(v,n,p,m)=>{asked++;throw new InvalidDataException($"{v.Id} {n} {p} {m}");}){Opacity=0,ShowInTaskbar=false};
        form.Show();Application.DoEvents();
        Require(form.port.Text=="25566"&&!form.terms.Checked,"a free port, and the EULA is not ticked");
        form.Try("World",25570,false);Require(asked==0&&form.TestSaid.Contains("EULA"),"nothing without the EULA");
        form.Try("World",25570,true);Require(asked==1&&form.TestSaid=="1.21.11 World 25570 1"&&form.Result==null,"says why it cannot be done: "+form.TestSaid);
    }
}
