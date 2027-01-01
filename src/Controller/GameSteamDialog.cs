namespace Lantern;

// Which Steam game a new server should be for. Nothing happens on the system before the summary is confirmed.
internal sealed class GameSteamDialog : SupportForm
{
    internal GameOrder? Result;
    readonly GameHost host;
    readonly Func<SteamGame,int> free;
    readonly Func<SteamGame,string,int,string,GameOrder> order;
    readonly TextBox name,port,password;
    readonly SoftChoice game;
    readonly Label about,join,status;
    readonly Button make;
    string given="";
    internal GameSteamDialog(string system,GameHost h,Func<SteamGame,int> freePort,Func<SteamGame,string,int,string,GameOrder> ask):base("New Steam server",520)
    {
        host=h;free=freePort;order=ask;
        StartPosition=FormStartPosition.CenterParent;MinimizeBox=false;
        Head(GameWindow.Glyph,"New Steam server",$"Lantern makes it on {system} with SteamCMD from Valve, without a Steam account. Servers that exist already stay as they are.");
        game=Block(new SoftChoice{AccessibleName="Game"},38,10);
        game.Items.AddRange([..GameSteam.All]);
        about=Say("",4,8);
        name=Input("Name of the server");name.MaxLength=40;
        Say("Port",1,2);
        port=Input("Port");port.MaxLength=5;
        join=Say("Password",1,2);
        password=Input("Password for joining");password.MaxLength=32;
        status=Say("",3,6);
        make=Make("Next",(_,_)=>Next(),true);
        var cancel=Make("Cancel",(_,_)=>DialogResult=DialogResult.Cancel);
        Foot(cancel,make);AcceptButton=make;CancelButton=cancel;
        game.SelectedIndexChanged+=(_,_)=>Choose();
        game.SelectedIndex=0;
    }
    SteamGame Game=>GameSteam.All[Math.Max(0,game.SelectedIndex)];
    void Choose()
    {
        var g=Game;
        port.Text=free(g).ToString();
        if(name.Text==given)name.Text=given=g.Name;
        bool factory=g==GameSteam.Satisfactory;
        password.Enabled=!factory;if(factory)password.Clear();
        join.Text=factory?"Satisfactory sets its passwords in the game":g.NeedsPassword?"Password that players need to join, at least 5 letters or digits":"Password that players need to join. Empty lets everyone in";
        about.Text=$"Takes about {g.Room-2} GB on the disk, and {g.Memory} GB of memory is a good start. "+(
            factory?"Claim the server in the game first, in the Server Manager. Keep the admin password, because Lantern needs it to save before a stop.":
            g==GameSteam.Palworld?"Lantern switches on its web interface with a random password, because only that saves the world before a stop.":
            "It is not in the public list of servers, so players join by its address.");
        status.Text="";
    }
    void Next()
    {
        void Warn(string text){status.ForeColor=Shelf.Amber;status.Text=text;}
        if(!int.TryParse(port.Text.Trim(),out int at)){Warn("Type a port from 1024 to 65534.");return;}
        GameOrder o;
        try{o=order(Game,name.Text,at,password.Text);}
        catch(InvalidDataException ex){Warn(ex.Message);return;}
        status.Text="";
        if(LanternBox.Show(this,$"Make {o.Name}?\n\n{GameInstall.Plan(o,host)}","Install",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        Result=o;DialogResult=DialogResult.OK;
    }
    internal string TestSaid=>status.Text;
    internal void Try(SteamGame g,string title,int at,string secret){game.SelectedIndex=Array.IndexOf(GameSteam.All,g);name.Text=title;port.Text=at.ToString();password.Text=secret;make.PerformClick();}
    internal static void CheckUi()
    {
        static void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("New Steam server: "+what);}
        var h=new GameHost(true,"/root",true,true,true,[],[],16L<<30,90L<<30,[],true,true);
        using var form=new GameSteamDialog("Game server",h,g=>g.Port+10,(g,n,p,s)=>throw new InvalidDataException($"{g.App} {n} {p} {s}")){Opacity=0,ShowInTaskbar=false};
        form.Show();Application.DoEvents();
        Require(form.name.Text=="Satisfactory"&&form.port.Text=="7787"&&!form.password.Enabled,"the first game, with a free port");
        form.game.SelectedIndex=2;Require(form.name.Text=="Valheim"&&form.port.Text=="2466"&&form.password.Enabled,"another game");
        form.name.Text="Mine";form.game.SelectedIndex=1;Require(form.name.Text=="Mine","keeps a name that was typed");
        form.Try(GameSteam.Valheim,"World",2500,"abc12");Require(form.TestSaid=="896660 World 2500 abc12"&&form.Result==null,"says why it cannot be done: "+form.TestSaid);
    }
}
