using System.Security.Cryptography;
using System.Text;

namespace Lantern;

// How the owner wants a system to look in the Controller. Nothing of this is sent to the system.
// Picture is empty for its own wallpaper, or one of the two constants below.
internal sealed record SystemLook(string Real="",string Nick="",string Picture="");

internal static class Looks
{
    internal const string Here="this-pc",Own="own",Plain="icon";
    internal const int MaxNick=40;
    static string folder="";
    // Replaced as a whole on every change, because the activity log reads it from other threads.
    static volatile Dictionary<string,SystemLook> all=[];
    static readonly Dictionary<string,Bitmap?> images=[]; // The window's thread only
    static string ListFile=>Path.Combine(folder,"controller-systems.json");
    static string FileOf(string key,bool own)=>Path.Combine(folder,"Pictures",Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..32]+(own?".own.jpg":".jpg"));

    // Until this is called every system has its real name, so the self-tests never touch the real list.
    internal static void Open(string path){Shut();folder=path;all=Dashboard.ReadJson<Dictionary<string,SystemLook>>(ListFile)??[];}
    internal static void Shut(){folder="";all=[];foreach(var i in images.Values)i?.Dispose();images.Clear();}
    internal static SystemLook Of(string key)=>all.TryGetValue(key,out var look)?look:new();
    internal static string Title(string key,string real)=>Of(key) is {Nick:{Length:>0} nick}?nick:real;
    internal static string Title(this KnownPeer peer)=>Title(peer.Pin,peer.Name);
    // The activity log keeps real names and shows nicknames, so a new nickname also covers older lines.
    internal static string Real(string name)=>all.Values.FirstOrDefault(l=>l.Nick==name&&l.Real!="")?.Real??name;
    internal static string Shown(string real)=>all.Values.FirstOrDefault(l=>l.Real==real&&l.Nick!="")?.Nick??real;
    // Returns what is wrong with a nickname, or null.
    internal static string? Problem(string nick,IEnumerable<string> others)=>
        nick.Length>MaxNick||nick.Any(char.IsControl)?$"Use up to {MaxNick} characters.":
        others.Contains(nick,StringComparer.OrdinalIgnoreCase)?"Another system already has that name.":null;

    static bool Store(Dictionary<string,SystemLook> next)
    {
        if(folder==""||!Dashboard.Keep(ListFile,next))return false;
        all=next;
        return true;
    }
    static void Drop(string key){if(images.Remove(key,out var old))old?.Dispose();}
    static bool Write(string file,byte[] bytes)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file+".new",bytes);
            File.Move(file+".new",file,true);
            return true;
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){return false;}
    }
    // Own is a picture that the user has just picked, already made small.
    internal static bool Set(string key,SystemLook look,byte[]? own=null)
    {
        if(folder==""||own!=null&&!Write(FileOf(key,true),own))return false;
        Drop(key);
        return Store(new(all){[key]=look});
    }
    internal static bool HasWallpaper(string key)=>folder!=""&&File.Exists(FileOf(key,false));
    internal static bool KeepWallpaper(string key,byte[] bytes)
    {
        if(folder==""||!ChatWire.IsPicture(bytes)||!Write(FileOf(key,false),bytes))return false;
        Drop(key);
        return true;
    }
    // Names the wallpaper that is saved already, so a PC does not send it again.
    internal static string Digest(string key)
    {
        try{return HasWallpaper(key)?Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(FileOf(key,false)))):"";}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){return "";}
    }
    internal static Bitmap? Picture(string key)
    {
        if(images.TryGetValue(key,out var known))return known;
        return images[key]=Load(key,Of(key).Picture);
    }
    internal static Bitmap? Load(string key,string mode)
    {
        if(folder==""||mode==Plain)return null;
        try{var file=FileOf(key,mode==Own);return File.Exists(file)?Wallpaper.Open(File.ReadAllBytes(file),2_000_000):null;}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){return null;}
    }
    // The same system under a new key, after pairing it again or changing its address.
    internal static void Move(string from,string to)
    {
        if(folder==""||from==to)return;
        try{foreach(bool own in new[]{false,true})if(File.Exists(FileOf(from,own)))File.Move(FileOf(from,own),FileOf(to,own),true);}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}
        Drop(from);Drop(to);
        if(!all.TryGetValue(from,out var look))return;
        var next=new Dictionary<string,SystemLook>(all){[to]=look};
        next.Remove(from);
        Store(next);
    }
    internal static void Forget(string key)
    {
        if(folder=="")return;
        try{foreach(bool own in new[]{false,true})File.Delete(FileOf(key,own));}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}
        Drop(key);
        if(!all.ContainsKey(key))return;
        var next=new Dictionary<string,SystemLook>(all);
        next.Remove(key);
        Store(next);
    }
    internal static void Check()
    {
        static void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Names and pictures: "+what);}
        string dir=Directory.CreateTempSubdirectory("LanternLooks").FullName;
        try
        {
            var peer=new KnownPeer(new('A',64),"192.168.1.20","DESKTOP-1");
            Require(peer.Title()=="DESKTOP-1"&&!Set(peer.Pin,new("DESKTOP-1","Hall PC")),"nothing is saved before it is opened");
            Open(dir);
            Require(Set(peer.Pin,new("DESKTOP-1","Hall PC"))&&peer.Title()=="Hall PC","nickname");
            Require(Real("Hall PC")=="DESKTOP-1"&&Shown("DESKTOP-1")=="Hall PC"&&Real("Other")=="Other"&&Shown("Other")=="Other","both names lead to the same PC");
            Require(Problem("hall pc",["Hall PC"])!=null&&Problem(new('x',MaxNick+1),[])!=null&&Problem("Media PC",["Hall PC"])==null,"unusable nicknames");
            byte[] Paint(Color color){using var b=new Bitmap(32,18);using(var g=Graphics.FromImage(b))g.Clear(color);return Wallpaper.Shrink(b);}
            Require(Digest(peer.Pin)==""&&Picture(peer.Pin)==null,"starts without a picture");
            var red=Paint(Color.Red);
            Require(KeepWallpaper(peer.Pin,red)&&Digest(peer.Pin)==Convert.ToHexString(SHA256.HashData(red))&&Picture(peer.Pin)!.GetPixel(100,100).R>200,"wallpaper");
            Require(!KeepWallpaper(peer.Pin,"no picture"u8.ToArray()),"refuses other data");
            Require(Set(peer.Pin,Of(peer.Pin) with{Picture=Own},Paint(Color.Blue))&&Picture(peer.Pin)!.GetPixel(100,100).B>200,"chosen picture");
            KeepWallpaper(peer.Pin,red);
            Require(Picture(peer.Pin)!.GetPixel(100,100).B>200,"a new wallpaper does not replace a chosen picture");
            Open(dir);
            Require(peer.Title()=="Hall PC"&&Picture(peer.Pin)!.GetPixel(100,100).B>200,"kept after a restart");
            var again=peer with{Pin=new('B',64)};
            Move(peer.Pin,again.Pin);
            Require(again.Title()=="Hall PC"&&Picture(again.Pin)!=null&&peer.Title()=="DESKTOP-1"&&Picture(peer.Pin)==null,"moves to the new pairing");
            Forget(again.Pin);
            Require(again.Title()=="DESKTOP-1"&&Directory.GetFiles(Path.Combine(dir,"Pictures")).Length==0,"forgets");
        }
        finally{Shut();Directory.Delete(dir,true);}
    }
}

// Nickname and picture of one system. A Linux system already has a name of the owner's choice.
internal sealed class LookDialog : SupportForm
{
    readonly string key,real;
    readonly Func<string,byte[]?> read;
    readonly TextBox? nick;
    readonly PictureBox shown=new(){BackColor=Shelf.Strip,SizeMode=PictureBoxSizeMode.Zoom};
    readonly Label status;
    readonly Button wallpaper;
    string mode;
    internal SystemLook? Result;
    internal byte[]? Chosen;
    internal LookDialog(string key,string real,bool named,bool windows,IEnumerable<string> others,Func<string,byte[]?>? read=null):base("Name and picture",426)
    {
        this.key=key;this.real=real;
        this.read=read??(file=>{using var image=Wallpaper.Load(file);return image==null?null:Wallpaper.Shrink(image);});
        MinimizeBox=false;StartPosition=FormStartPosition.CenterParent;ShowInTaskbar=false;
        var look=Looks.Of(key);
        mode=look.Picture;
        Head(Shelf.Picture,named?"Name and picture":"Picture",named?$"The PC is called {real}. A nickname is only used in this Controller.":real);
        if(named){nick=Input("Nickname, such as Media PC");nick.Text=look.Nick;nick.MaxLength=Looks.MaxNick;}
        Place(shown,24,Y,288,162);
        void Round(){using var path=Shelf.Round(new RectangleF(0,0,shown.Width,shown.Height),Shelf.S(this,12));var old=shown.Region;shown.Region=new Region(path);old?.Dispose();}
        shown.SizeChanged+=(_,_)=>Round();Round();
        Action("Choose a picture…",328,Y,208,(_,_)=>Pick(),false,Shelf.Picture);
        wallpaper=Action("Use its wallpaper",328,Y+44,208,(_,_)=>Use(""),false,Shelf.Screen);
        wallpaper.Visible=windows;
        Action("No picture",328,Y+88,208,(_,_)=>Use(Looks.Plain),false,Shelf.Close);
        Y+=162+12;
        status=Say("",2,8);
        var taken=others.ToArray();
        var save=Make("Save",(_,_)=>{
            string name=nick?.Text.Trim()??"";
            if(name==real)name="";
            if(name!=""&&Looks.Problem(name,taken) is {} wrong){status.Text=wrong;return;}
            Result=new(real,name,mode);DialogResult=DialogResult.OK;
        },true);
        var cancel=Make("Cancel",(_,_)=>DialogResult=DialogResult.Cancel);
        Foot(cancel,save);AcceptButton=save;CancelButton=cancel;
        Use(mode);
    }
    void Display(Image? image){var old=shown.Image;shown.Image=image;old?.Dispose();}
    void Use(string next)
    {
        mode=next;
        if(next!=Looks.Own)Chosen=null;
        Display(Looks.Load(key,next));
        status.Text=next switch{
            Looks.Own=>"A picture that you chose",Looks.Plain=>"The Lantern icon",
            _=>!wallpaper.Visible?"The Lantern icon":Looks.HasWallpaper(key)?"Its wallpaper. It follows changes on that PC.":"Its wallpaper. It arrives by itself while the PC is on and someone is signed in."};
    }
    void Pick()
    {
        using var pick=new OpenFileDialog{Title="Choose a picture",Filter="Pictures|*.jpg;*.jpeg;*.jfif;*.png;*.bmp;*.gif;*.tif;*.tiff"};
        if(pick.ShowDialog(this)==DialogResult.OK)Take(pick.FileName);
    }
    void Take(string file)
    {
        if(read(file) is not {} bytes){status.Text="Lantern cannot read that picture. Try a JPG or PNG file.";return;}
        Chosen=bytes;mode=Looks.Own;
        Display(Wallpaper.Open(bytes,2_000_000));
        status.Text="Lantern keeps its own small copy.";
    }
    protected override void Dispose(bool disposing){if(disposing)shown.Image?.Dispose();base.Dispose(disposing);}
    internal static void CheckUi()
    {
        void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Name and picture: "+what);}
        using var sample=new Bitmap(320,180);
        using(var g=Graphics.FromImage(sample))
        using(var sky=new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0,0,320,180),Color.SteelBlue,Color.DarkOrange,60f))g.FillRectangle(sky,0,0,320,180);
        using var form=new LookDialog(new('A',64),"DESKTOP-1",true,true,["Media PC"],file=>file=="good"?Wallpaper.Shrink(sample):null){Opacity=0};
        form.Show();
        form.Take("bad");
        Require(form.Chosen==null&&form.status.Text.Contains("cannot read"),"refuses other files");
        form.Take("good");
        form.nick!.Text="media pc";((Button)form.AcceptButton!).PerformClick();
        Require(form.Result==null&&form.status.Text.Contains("already"),"a nickname is used once");
        form.nick.Text="Hall PC";
        using(var shot=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(shot,new Rectangle(Point.Empty,shot.Size));shot.Save("look.local.png");}
        ((Button)form.AcceptButton!).PerformClick();
        Require(form.Result==new SystemLook("DESKTOP-1","Hall PC",Looks.Own)&&ChatWire.IsPicture(form.Chosen!),"saves both");
    }
}

sealed partial class Dashboard
{
    static string KeyOf(Target t)=>t.Peer?.Pin??(t.Ssh is {} s?KeyOf(s):Looks.Here);
    static string KeyOf(SshSystem s)=>"ssh "+s.Address.ToLowerInvariant();
    string hereStamp="";
    void InitLooks()
    {
        Looks.Open(DataFolder);
        PairWindow.Called=p=>p.Title() is var nick&&nick!=p.Name?$"{nick} ({p.Name})":p.Name;
        var timer=new System.Windows.Forms.Timer{Interval=1000};
        timer.Tick+=async(_,_)=>{
            timer.Interval=60_000;
            // This PC's own card has a wallpaper too.
            string now=await Task.Run(Wallpaper.Stamp);
            if(now==hereStamp||IsDisposed)return;
            hereStamp=now;
            if(await Task.Run(Wallpaper.Read) is {} bytes&&!IsDisposed)TakeWallpaper(Looks.Here,bytes);
        };
        timer.Start();
        Disposed+=(_,_)=>timer.Dispose();
    }
    void TakeWallpaper(string key,byte[] bytes)
    {
        if(!IsDisposed&&Looks.KeepWallpaper(key,bytes)&&view==View.Targets)foreach(Control c in cards.Controls)c.Invalidate();
    }
    void EditLook(Target t)
    {
        string key=KeyOf(t),before=t.Name;
        var others=machines.Where(m=>KeyOf(m)!=key).SelectMany(m=>new[]{m.Name,m.RealName});
        using var form=new LookDialog(key,t.RealName,t.Ssh==null,t.Ssh==null,others);
        if(form.ShowDialog(this)!=DialogResult.OK||form.Result is not {} look)return;
        if(!Looks.Set(key,look,form.Chosen)){status.Text="Could not save that. Try again.";return;}
        if(t.Name!=before)Note(t.RealName,look.Nick==""?"Nickname removed":"Nickname set to "+look.Nick);
        status.Text=t.Name+" saved.";
        if(view==View.Targets)Filter();
    }
}
