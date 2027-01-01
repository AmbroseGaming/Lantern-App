using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lantern;

// One game server on a Linux system. Empty means not known. Port 0 lets Lantern find it out.
internal sealed record GameServer(string Name,string Folder="",string Session="",string Script="",string User="",int Port=0,int Keep=5)
{
    // What comes from a file is checked like what is typed.
    internal static GameServer Clean(GameServer s)
    {
        static string Tidy(string? t)=>new((t??"").Where(c=>!char.IsControl(c)).Take(400).ToArray());
        string folder=Tidy(s.Folder).Trim();
        if(folder.Length>1)folder=folder.TrimEnd('/');
        var name=Tidy(s.Name).Trim();
        return new(name.Length>60?name[..60]:name,folder,Tidy(s.Session).Trim(),Tidy(s.Script).Trim(),Tidy(s.User).Trim(),s.Port is >0 and <65536?s.Port:0,s.Keep is >0 and <=GameBackups.Most?s.Keep:GameBackups.Usual);
    }
    internal static GameServer Parse(string name,string folder,string session,string script,string port)
    {
        var s=Clean(new(name,folder,session,script));
        if(s.Name=="")throw new InvalidDataException("Enter a name.");
        if(s.Folder==""&&s.Session=="")throw new InvalidDataException("Enter the folder, the screen name or both. Lantern needs one of them to see whether the game runs.");
        if(s.Folder!=""&&(!s.Folder.StartsWith('/')||s.Folder=="/"))throw new InvalidDataException("Enter the whole path of the folder, such as /home/minecraft/world1.");
        if(s.Script!=""&&!s.Script.StartsWith('/'))throw new InvalidDataException("Enter the whole path of the start script, such as /root/start-world1.sh.");
        if(s.Session.Any(c=>char.IsWhiteSpace(c)||c is '/' or '\'' or '"'))throw new InvalidDataException("A screen name has no spaces, quotes or slashes.");
        int number=0;
        if(port.Trim()!=""&&(!int.TryParse(port.Trim(),System.Globalization.NumberStyles.None,null,out number)||number is <1 or >65535))throw new InvalidDataException("Enter a port from 1 to 65535, or leave it empty.");
        return s with{Port=number};
    }
}

// Whom the saved sign-in belongs to. Sudo only means that the account is in the group for it. Lantern never uses it.
internal enum GameAccount{Root,Sudo,Plain}
internal enum GameState{Off,Starting,On,Closed,Idle,Missing,Unknown}
// What one look at a server showed. Screen is what the console button opens, such as 1234.world1.
internal sealed record GameReading(GameServer Server,GameState State,string Kind="",int Port=0,TimeSpan? Up=null,string Screen="",string ScreenUser="",long Memory=0,int[]? Open=null,string Note="",GameNeed[]? Heard=null,bool Taken=false,bool Backup=false,string Twin="",string Rival="",string Real="",string World="",string About="")
{
    // Twin is another entry with the same folder, so the same world and settings. Rival is one that uses the same world right now.
    // About is the modpack or Minecraft with its version, when the folder says it.
    internal string Game=>About!=""?About:Kind;
    internal bool Satisfactory=>Kind=="Satisfactory";
    internal bool Palworld=>Kind=="Palworld";
    internal bool Valheim=>Kind=="Valheim";
    internal bool Running=>State is GameState.On or GameState.Starting or GameState.Closed;
    internal string Said=>State switch{GameState.On=>"On"+Since,GameState.Starting=>"Starting"+Since,GameState.Closed=>"Runs, port closed",GameState.Idle=>"Screen open, no game",
        GameState.Missing=>"Folder is gone",GameState.Off=>Twin!=""?"Off, same folder":"Off",_=>"Cannot tell"};
    string Since=>Up is {} u?", "+(u.TotalDays>=2?$"{(int)u.TotalDays} days":u.TotalHours>=1?$"{(int)u.TotalHours} h {u.Minutes} min":u.TotalMinutes>=1?$"{(int)u.TotalMinutes} min":$"{(int)u.TotalSeconds} s"):"";
}
internal sealed record GameLook(GameReading[] Servers,GameFound[] Others,string User,GameAccount Account,string Home,long MemoryFree,long MemoryAll,long DiskFree,int[]? Listening=null);
// Something that may be a game server, and how Lantern came across it.
internal sealed record GameFound(GameServer Server,string Why,bool Sure);

// Everything here only reads. What changes something is in GameControl.cs. The commands start nothing, stop nothing and write nothing on the other side.
internal static partial class GameProbe
{
    internal static string Token()=>"--lantern-"+Guid.NewGuid().ToString("N")+"--";
    internal static string Quote(string text)=>"'"+text.Replace("'","'\\''")+"'";

    // The scripts are printed, never run. They are in the home folder of the account, which is /root for root.
    internal static string FindCommand(string token)=>"export LC_ALL=C; t="+Quote(token)+"""
        ; n=0
        for f in "$HOME"/*.sh; do
          [ -f "$f" ] && [ -r "$f" ] && [ $n -lt 200 ] || continue
          n=$((n+1)); printf '\n%s script %s\n' "$t" "$f"; head -c 65536 "$f"
        done
        timeout 10 find "$HOME" /home /opt /srv -xdev -maxdepth 7 \( -name node_modules -o -name .cache -o -name backups -o -name '.lantern-*' -o -name world \) -prune -o -type f \( -name server.properties -o -name 'appmanifest_*.acf' \) -print 2>/dev/null | head -n 200 | while IFS= read -r f; do
          d=${f%/*}
          case "$f" in
          */server.properties) printf '\n%s folder %s\n' "$t" "$d";;
          *) i=$(sed -n 's/^[[:space:]]*"installdir"[[:space:]]*"\(.*\)".*/\1/p' "$f" | head -n 1)
             if [ -n "$i" ] && [ -d "$d/common/$i" ]; then d="$d/common/$i"; else d=${d%/*}; fi
             printf '\n%s steam %s\n' "$t" "$d"; grep -E '"(appid|name)"' "$f" | head -n 2;;
          esac
        done
        true
        """.Replace("\r","");

    internal static string LookCommand(string token,IReadOnlyList<GameServer> servers)
    {
        var text=new StringBuilder("export LC_ALL=C; t="+Quote(token)+"""

            echo "$t who"; id -u; id -un; id -Gn; echo "$HOME"
            echo "$t ps"; ps -eww -o pid= -o ppid= -o etimes= -o rss= -o user:32= -o args= 2>/dev/null
            echo "$t cwd"; ls -l /proc/[0-9]*/cwd 2>/dev/null
            echo "$t near"; ls -d /proc/[0-9]*/cwd/server.properties /proc/[0-9]*/cwd/steamapps 2>/dev/null
            echo "$t ports"; ss -Hlntup 2>/dev/null
            echo "$t screen"; screen -ls 2>/dev/null; ls -d /run/screen/S-*/* 2>/dev/null
            echo "$t memory"; grep -E '^Mem(Total|Available):' /proc/meminfo

            """.Replace("\r",""));
        // The version of what is in the current folder. The log of the last start says it, unless the file is newer than that.
        text.Append("""
            jarversion(){
              as=; o=$(stat -c %U .); [ "$(id -u)" != 0 ] || [ "$o" = root ] || as="runuser -u $o --"
              command -v python3 >/dev/null 2>&1 && $as timeout 5 python3 -I -c 'import zipfile,json,sys; print(json.loads(zipfile.ZipFile(sys.argv[1]).read("version.json"))["id"])' "$1" 2>/dev/null </dev/null | head -n 1 | cut -d' ' -f1 | head -c 40
            }
            about(){
              [ -f .manifest.json ] && echo "pack $(head -c 3000 .manifest.json | tr '\n\r\t' '   ')"
              v=; l=logs/latest.log
              if [ -f .lantern-version ] && [ ! "$l" -nt .lantern-version ]; then v=$(head -c 40 .lantern-version)
              elif [ -f server.jar ] && [ ! "$l" -nt server.jar ]; then v=$(jarversion server.jar); fi
              [ -n "$v" ] || v=$(head -c 300000 "$l" 2>/dev/null | grep -aom1 'Starting minecraft server version [A-Za-z0-9.-]*' | head -n 1 | sed 's/.* //')
              echo "version $v"
            }

            """.Replace("\r",""));
        text.Append("echo \"$t disk\"; df -Pk "+Quote(servers.FirstOrDefault(s=>s.Folder!="")?.Folder??"/")+" 2>/dev/null || df -Pk /\n");
        for(int i=0;i<servers.Count;i++)
        {
            string f=servers[i].Folder;
            if(f=="")continue;
            text.Append($"echo \"$t at {i}\"; f={Quote(f)}; if [ -d \"$f\" ]; then echo dir; [ -d \"$f/mods\" ] && echo mods; [ -d \"$f/steamapps\" ] && echo steam; [ -f \"$f/FactoryServer.sh\" ] && echo satisfactory; [ -f \"$f/PalServer.sh\" ] && echo palworld; [ -f \"$f/valheim_server.x86_64\" ] && echo valheim; [ -d \"$f/saves/worlds_local\" ] && echo saves; ")
                .Append(GameBackups.RunningTest(servers[i])+"; ")
                // Where links lead, because two names can stand for one folder or one file.
                .Append("echo \"real $(readlink -f \"$f\")\"; [ -f \"$f/server.properties\" ] && echo \"file $(readlink -f \"$f/server.properties\")\"; ")
                .Append("[ -f \"$f/server.properties\" ] && (cd \"$f\" && about); ")
                .Append("[ -f \"$f/server.properties\" ] && echo minecraft && sed -n 's/^server-port[[:space:]]*=[[:space:]]*\\([0-9]*\\).*/port \\1/p' \"$f/server.properties\"; elif [ -e \"$f\" ] || [ -r \"${f%/*}\" ]; then echo gone; fi\n");
        }
        return text.Append("true").ToString();
    }

    // The parts between the marks. Nobody on the other side can guess a mark before it is sent.
    static IEnumerable<(string Name,string About,string Text)> Parts(string output,string token)
    {
        // Only at the start of a line. The list of programs also shows this command itself, with its mark somewhere in the line. When
        // Linux had started over with low numbers, everything after that line was lost, and servers with higher numbers looked off.
        foreach(string part in ("\n"+output).Split("\n"+token).Skip(1))
        {
            int end=part.IndexOf('\n');
            string head=(end<0?part:part[..end]).Trim(),text=end<0?"":part[(end+1)..];
            int gap=head.IndexOf(' ');
            yield return gap<0?(head,"",text):(head[..gap],head[(gap+1)..],text);
        }
    }

    [GeneratedRegex("""^[ \t]*(?:(?:export|readonly|local|declare(?:[ \t]+-\w+)*)[ \t]+)?([A-Za-z_]\w*)=(?:"((?:[^"\\\n]|\\.)*)"|'([^'\n]*)'|([^\s;#&|]*))""",RegexOptions.Multiline)] private static partial Regex Setting();
    [GeneratedRegex(@"\$(?:\{(\w+)\}|(\w+))")] private static partial Regex Variable();
    [GeneratedRegex("""^[^#\n]*?\bscreen\b[^\n#]*?[ \t]-[A-Za-z]*S[ \t]+(?:"([^"\n]+)"|'([^'\n]+)'|([^\s"';&|]+))""",RegexOptions.Multiline)] private static partial Regex Screened();
    [GeneratedRegex("""^[^#\n]*?\bcd[ \t]+(?:"([^"\n]+)"|'([^'\n]+)'|([^\s"';&|]+))""",RegexOptions.Multiline)] private static partial Regex Goes();
    [GeneratedRegex("""^[ \t]*echo[ \t]+"([^"\n]{1,60}?) is running in the background""",RegexOptions.Multiline)] private static partial Regex Says();
    static string First(Match m)=>m.Groups.Cast<Group>().Skip(1).FirstOrDefault(g=>g.Success)?.Value??"";

    // Reads what a start script says at its top. Null when it does not look like one for a game server.
    internal static GameServer? Script(string path,string text)
    {
        text=text.Replace("\r","");
        string home=path.StartsWith("/root/")?"/root":path[..Math.Max(0,path.LastIndexOf('/'))];
        var known=new Dictionary<string,string>{["HOME"]=home};
        // Only plain values. What would need the shell to work out stays unknown.
        string Fill(string value)
        {
            for(int i=0;i<4&&value.Contains('$');i++)value=Variable().Replace(value,m=>known.GetValueOrDefault(m.Groups[1].Success?m.Groups[1].Value:m.Groups[2].Value)??m.Value);
            if(value.StartsWith("~/"))value=home+value[1..];
            return value.Contains('$')||value.Contains('`')?"":value;
        }
        foreach(Match m in Setting().Matches(text))
        {
            string raw=m.Groups[2].Success?m.Groups[2].Value:m.Groups[3].Success?m.Groups[3].Value:m.Groups[4].Value;
            string value=m.Groups[3].Success?raw:Fill(raw);
            // As in the shell, a later line replaces an earlier one. An indented one may belong to an if, so it does not.
            if(!char.IsWhiteSpace(m.Value[0])&&value!="")known[m.Groups[1].Value]=value;else known.TryAdd(m.Groups[1].Value,value);
        }
        string Named(params string[] names)=>names.Select(n=>known.GetValueOrDefault(n)).FirstOrDefault(v=>!string.IsNullOrEmpty(v)&&!v.Contains('$'))??"";
        string session=Named("SESSION_NAME","SCREEN_NAME","SESSION","SCREEN");
        if(session=="")session=Screened().Matches(text).Select(m=>Fill(First(m))).FirstOrDefault(s=>s!="")??"";
        string folder=Named("SERVER_DIR","SERVER_PATH","SERVERDIR","GAME_DIR","INSTALL_DIR");
        if(!folder.StartsWith('/'))folder=Goes().Matches(text).Select(m=>Fill(First(m))).FirstOrDefault(s=>s.StartsWith('/')&&s.Length>1)??"";
        // A script without a screen counts only if it goes to a folder and starts something there.
        if(session==""&&(folder==""||!Regex.IsMatch(text,@"^[^#\n]*(\bjava\b|/(run|start|\w*server\w*)\.sh|\.x86_64)",RegexOptions.Multiline|RegexOptions.IgnoreCase)))return null;
        if(session.Any(c=>char.IsWhiteSpace(c)||c=='/'))session="";
        string file=path[(path.LastIndexOf('/')+1)..],name=Named("DISPLAY_NAME","SERVER_NAME");
        if(name=="")name=Fill(Says().Match(text) is {Success:true} said?said.Groups[1].Value:"");
        if(name=="")name=Regex.Replace(file,@"^(start|run)[-_ ]+|\.sh$","");
        return GameServer.Clean(new(name,folder,session,path,Named("RUN_USER","SERVER_USER")));
    }

    sealed record Process(int Pid,int Parent,long Seconds,long Memory,string User,string Line)
    {
        // The program without its folder. Shells and wrappers are not the game.
        internal string Program=>Line.Split(' ',2)[0] is var p?p[(p.LastIndexOf('/')+1)..].TrimStart('-').TrimEnd(':'):"";
        internal bool Helper=>Program is "" or "screen" or "SCREEN" or "tmux" or "bash" or "sh" or "dash" or "zsh" or "sudo" or "su" or "runuser" or "tee" or "env" or "nice" or "timeout" or "sleep" or "tail" or "less" or "nano" or "vi" or "vim" or "top" or "htop" or "(sd-pam)";
    }
    sealed record Listener(bool Udp,bool Inside,int Port,int[] Pids);
    sealed record Session(int Pid,string Name,string User);

    [GeneratedRegex(@"^\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\S+)\s+(.*)$")] private static partial Regex ProcessLine();
    [GeneratedRegex(@"/proc/(\d+)/cwd -> (/.*)$")] private static partial Regex FolderLine();
    [GeneratedRegex(@"^/proc/(\d+)/cwd/(server\.properties|steamapps)$")] private static partial Regex NearLine();
    [GeneratedRegex(@"^\s+(\d+)\.(\S+)\s.*\((?!Dead)[^()]*\)\s*$")] private static partial Regex SessionLine();
    [GeneratedRegex(@"^/run/screen/S-([^/]+)/(\d+)\.([^/\s]+)$")] private static partial Regex SocketLine();
    [GeneratedRegex(@"pid=(\d+)")] private static partial Regex PidPart();
    [GeneratedRegex(@"[ ?]-(?:multihome=\S+ .*-)?port[= ](\d{1,5})\b",RegexOptions.IgnoreCase)] private static partial Regex PortWord();

    // Everything that one answer says about the system.
    sealed class Scene
    {
        internal string User="",Home="";
        internal GameAccount Account;
        internal readonly Dictionary<int,Process> Processes=[];
        internal readonly Dictionary<int,string> Folders=[];
        internal readonly List<Listener> Ports=[];
        internal readonly List<Session> Sessions=[];
        internal readonly HashSet<int> Near=[];
        internal readonly Dictionary<int,string[]> At=[];
        internal long Free,All,Disk;
        internal bool Heard;
        internal Scene(string output,string token)
        {
            foreach(var (name,about,text) in Parts(output,token))
            {
                var lines=text.Split('\n').Select(l=>l.TrimEnd('\r')).ToArray();
                switch(name)
                {
                    case "who":
                        if(lines.Length<4)break;
                        User=lines[1].Trim();Home=lines[3].Trim();
                        Account=lines[0].Trim()=="0"?GameAccount.Root:lines[2].Split(' ').Any(g=>g is "sudo" or "wheel" or "admin")?GameAccount.Sudo:GameAccount.Plain;
                        break;
                    case "ps":
                        foreach(var l in lines)if(ProcessLine().Match(l) is {Success:true} m&&int.TryParse(m.Groups[1].Value,out int pid)&&int.TryParse(m.Groups[2].Value,out int parent)&&long.TryParse(m.Groups[3].Value,out long up)&&long.TryParse(m.Groups[4].Value,out long memory))
                            Processes[pid]=new(pid,parent,up,memory*1024,m.Groups[5].Value,m.Groups[6].Value);
                        break;
                    case "cwd":foreach(var l in lines)if(FolderLine().Match(l) is {Success:true} m&&int.TryParse(m.Groups[1].Value,out int pid))Folders[pid]=m.Groups[2].Value;break;
                    case "near":foreach(var l in lines)if(NearLine().Match(l) is {Success:true} m&&int.TryParse(m.Groups[1].Value,out int pid))Near.Add(pid);break;
                    case "ports":
                        foreach(var l in lines)
                        {
                            var f=l.Split(' ',StringSplitOptions.RemoveEmptyEntries);
                            if(f.Length<5||f[0] is not ("tcp" or "udp"))continue;
                            int colon=f[4].LastIndexOf(':');
                            if(colon<0||!int.TryParse(f[4][(colon+1)..],out int port))continue;
                            string at=f[4][..colon];
                            Heard=true;
                            Ports.Add(new(f[0]=="udp",at.StartsWith("127.")||at.StartsWith("[::1]")||at.StartsWith("[::ffff:127."),port,[..PidPart().Matches(l).Select(m=>int.TryParse(m.Groups[1].Value,out int p)?p:0)]));
                        }
                        break;
                    case "screen":
                        foreach(var l in lines)
                        {
                            Session? s=SocketLine().Match(l) is {Success:true} a&&int.TryParse(a.Groups[2].Value,out int p)?new(p,a.Groups[3].Value,a.Groups[1].Value):
                                SessionLine().Match(l) is {Success:true} b&&int.TryParse(b.Groups[1].Value,out int q)?new(q,b.Groups[2].Value,User):null;
                            if(s!=null&&!Sessions.Any(o=>o.Pid==s.Pid))Sessions.Add(s);
                        }
                        break;
                    case "memory":
                        foreach(var l in lines)if(l.Split(' ',StringSplitOptions.RemoveEmptyEntries) is [var k,var v,..]&&long.TryParse(v,out long kb)){if(k=="MemTotal:")All=kb*1024;else if(k=="MemAvailable:")Free=kb*1024;}
                        break;
                    case "disk":if(lines.Skip(1).Select(l=>l.Split(' ',StringSplitOptions.RemoveEmptyEntries)).FirstOrDefault(f=>f.Length>=6) is {} d&&long.TryParse(d[3],out long left))Disk=left*1024;break;
                    case "at":if(int.TryParse(about,out int i))At[i]=lines;break;
                }
            }
            // A session whose program has ended leaves its socket behind.
            Sessions.RemoveAll(s=>Processes.Count>0&&!Processes.ContainsKey(s.Pid));
        }
        internal HashSet<int> Below(int pid)
        {
            var found=new HashSet<int>();var next=new Queue<int>([pid]);
            var children=Processes.Values.ToLookup(p=>p.Parent,p=>p.Pid);
            while(next.TryDequeue(out int p))foreach(int c in children[p])if(c!=pid&&found.Add(c))next.Enqueue(c);
            return found;
        }
        internal bool Listens(int pid)=>Ports.Any(p=>p.Pids.Contains(pid));
        internal static bool Within(string path,string folder)=>folder!=""&&(path==folder||path.StartsWith(folder+"/"));
        // Programs that run from a folder. An editor or a shell that happens to be there does not count.
        internal IEnumerable<int> From(string folder)=>Processes.Values.Where(p=>!p.Helper&&(Within(p.Line,folder)||Folders.TryGetValue(p.Pid,out var at)&&Within(at,folder)&&(Listens(p.Pid)||p.Program=="java"))).Select(p=>p.Pid);
    }

    internal static GameLook Judge(string output,string token,IReadOnlyList<GameServer> servers)
    {
        var s=new Scene(output,token);
        if(s.User==""||s.Processes.Count==0)throw new InvalidDataException("The server did not say which programs run there. This account may not run commands.");
        var sessions=servers.Select(g=>s.Sessions.FirstOrDefault(x=>g.Session!=""&&x.Name==g.Session)).ToArray();
        var below=s.Sessions.ToDictionary(x=>x.Pid,x=>s.Below(x.Pid));
        var taken=new HashSet<int>();
        var mine=new HashSet<int>[servers.Count];
        for(int i=0;i<servers.Count;i++)mine[i]=sessions[i] is {} x?[..below[x.Pid]]:[];
        foreach(var m in mine)taken.UnionWith(m);
        // The deepest folder first, so that a server inside another one's folder keeps its own programs.
        foreach(int i in Enumerable.Range(0,servers.Count).OrderByDescending(i=>servers[i].Folder.Length))
            if(servers[i].Folder!="")foreach(int pid in s.From(servers[i].Folder).ToArray())if(taken.Add(pid))mine[i].Add(pid);
        var readings=new GameReading[servers.Count];
        for(int i=0;i<servers.Count;i++)
        {
            var server=servers[i];
            var facts=s.At.GetValueOrDefault(i)??[];
            var games=mine[i].Where(s.Processes.ContainsKey).Select(p=>s.Processes[p]).Where(p=>!p.Helper).ToArray();
            string kind=facts.Contains("minecraft")?facts.Contains("mods")?"Modded Minecraft":"Minecraft":facts.Contains("satisfactory")?"Satisfactory":facts.Contains("palworld")?"Palworld":facts.Contains("valheim")?"Valheim":facts.Contains("steam")?"Steam":"";
            var open=s.Ports.Where(p=>p.Pids.Any(mine[i].Contains)).ToArray();
            int Port()
            {
                if(facts.FirstOrDefault(f=>f.StartsWith("port ")) is {} said&&int.TryParse(said[5..],out int own)&&own is >0 and <65536)return own;
                if(server.Port>0)return server.Port;
                foreach(var p in games)if(PortWord().Match(p.Line) is {Success:true} m&&int.TryParse(m.Groups[1].Value,out int given)&&given is >0 and <65536)return given;
                // High numbers are often handed out by chance.
                var seen=open.Where(p=>!p.Inside&&p.Port<32768).Select(p=>p.Port).ToArray();
                return seen.Length>0?seen.Min():0;
            }
            int port=Port(),next=0;
            // The file can already name another port than the one that the running game took from it at its start.
            if(kind.Contains("Minecraft")&&games.Length>0&&!open.Any(p=>p.Port==port)&&open.Where(p=>!p.Udp&&!p.Inside).Select(p=>p.Port).ToArray() is {Length:>0} still)(port,next)=(still.Min(),port);
            // Without root, Linux does not say whose port it is.
            bool listens=port>0?open.Any(p=>p.Port==port)||s.Ports.Any(p=>p.Port==port&&p.Pids.Length==0):open.Any(p=>!p.Inside);
            var up=games.Length==0?(TimeSpan?)null:TimeSpan.FromSeconds(games.Max(p=>p.Seconds));
            var state=games.Length>0?!s.Heard||listens?GameState.On:up>TimeSpan.FromMinutes(15)?GameState.Closed:GameState.Starting:
                sessions[i]!=null?GameState.Idle:facts.Contains("gone")?GameState.Missing:GameState.Off;
            string note="";bool busy=false;
            // Linux shows a normal account only its own screens and folders, so "off" would be a guess.
            if(state is GameState.Off&&s.Account!=GameAccount.Root)
            {
                string? why=server.User!=""&&server.User!=s.User?$"It runs as {server.User}":
                    s.Processes.Values.FirstOrDefault(p=>p.User!=s.User&&p.Program is "SCREEN" or "screen"&&server.Session!=""&&p.Line.Split(' ').Contains(server.Session)) is {} x?$"Its screen belongs to {x.User}":
                    port>0&&s.Ports.Any(p=>p.Port==port&&p.Pids.Length==0)?$"Port {port} is in use by another account":
                    server.Folder!=""&&!facts.Contains("dir")?"Its folder cannot be opened":
                    kind.Contains("Minecraft")&&s.Processes.Values.FirstOrDefault(p=>p.User!=s.User&&p.Program=="java") is {} j?$"{j.User} runs Java, which may be this server":null;
                if(why!=null){readings[i]=new(server,GameState.Unknown,kind,port,Note:$"{why}, and {s.User} cannot look into that.");continue;}
            }
            if(games.Length==0&&port>0&&s.Ports.FirstOrDefault(p=>p.Port==port) is {} other)
            {
                busy=true;
                int by=Array.FindIndex(mine,m=>other.Pids.Any(m.Contains));
                note=$"Port {port} is in use by "+(by>=0?servers[by].Name:"another program")+".";
            }
            else if(port>0&&servers.Where((_,j)=>j!=i&&Same(j)).Select(g=>g.Name).ToArray() is {Length:>0} also)note=string.Join(" and ",also)+(also.Length==1?" uses":" use")+" the same port, so only one of them can be on.";
            bool Same(int j)=>s.At.GetValueOrDefault(j)?.Contains("port "+port)==true||servers[j].Port==port&&s.At.GetValueOrDefault(j)?.Any(f=>f.StartsWith("port "))!=true;
            // Two entries on one folder are one server. A Steam game can run several times from one folder, so that is no mistake.
            string Real(int j,string what)=>s.At.GetValueOrDefault(j)?.FirstOrDefault(l=>l.StartsWith(what+" ")&&l.Length>what.Length+1)??"";
            bool Runs(int j)=>mine[j].Any(p=>s.Processes.TryGetValue(p,out var q)&&!q.Helper);
            string twin="",rival="";
            if(kind.Contains("Minecraft"))
            {
                var same=Enumerable.Range(0,servers.Count).Where(j=>j!=i&&Real(i,"real")!=""&&Real(j,"real")==Real(i,"real")).ToArray();
                if(same.Length>0)
                {
                    twin=string.Join(" and ",same.Select(j=>servers[j].Name));
                    rival=same.Where(Runs).Select(j=>servers[j].Name).FirstOrDefault()??"";
                    note=$"It has the same folder as {twin}, so both are one server with one world, one port and one settings file. If they should be two servers, correct the folder in the start script, then with Edit entry.";
                }
                else if(Enumerable.Range(0,servers.Count).Where(j=>j!=i&&Real(i,"file")!=""&&Real(j,"file")==Real(i,"file")).Select(j=>servers[j].Name).ToArray() is {Length:>0} linked)
                    note=$"A link makes its settings file the same file as that of {string.Join(" and ",linked)}. A change to one changes both.";
            }
            // All Satisfactory servers of one account keep their saves together.
            else if(kind=="Satisfactory")rival=Enumerable.Range(0,servers.Count).Where(j=>j!=i&&Runs(j)&&s.At.GetValueOrDefault(j)?.Contains("satisfactory")==true&&
                (servers[j].User==""?s.User:servers[j].User)==(server.User==""?s.User:server.User)).Select(j=>servers[j].Name).FirstOrDefault()??"";
            if(next>0)note=$"It still uses port {port}. After a restart it is {next}."+(twin==""?"":" "+note);
            readings[i]=new(server,state,kind,port,up,sessions[i] is {} own?own.Pid+"."+own.Name:"",sessions[i]?.User??"",games.Sum(p=>p.Memory),[..open.Select(p=>p.Port).Distinct().Order()],note,[..open.Where(p=>!p.Inside).Select(p=>new GameNeed(p.Port,p.Udp)).Distinct()],busy,facts.Contains("backup"),twin,rival,facts.Contains("dir")?Real(i,"real")[Math.Min(5,Real(i,"real").Length)..]:"",
                // Where the game keeps its world inside its folder, when Lantern knows that. Valheim can have it elsewhere.
                kind=="Palworld"?"Pal/Saved/SaveGames":kind=="Valheim"&&facts.Contains("saves")?"saves":"",kind.Contains("Minecraft")?Titled(kind,facts):"");
        }
        // What runs there and belongs to none of them.
        var others=new List<GameFound>();
        foreach(var x in s.Sessions.Where(x=>!sessions.Contains(x)))
        {
            var games=below[x.Pid].Where(p=>!s.Processes[p].Helper&&!taken.Contains(p)).ToArray();
            int? from=games.Length>0?games.OrderByDescending(s.Listens).ThenByDescending(p=>s.Processes[p].Memory).First():below[x.Pid].Cast<int?>().Max();
            taken.UnionWith(below[x.Pid]);
            string folder=from is {} f?s.Folders.GetValueOrDefault(f,""):"";
            if(games.Length==0&&below[x.Pid].Any(taken.Contains)&&servers.Any(g=>g.Folder!=""&&g.Folder==folder))continue;
            others.Add(new(GameServer.Clean(new(x.Name,folder is "/" or "/root"?"":folder,x.Name,"",x.User)),games.Length>0?$"Runs in the screen {x.Name}"+(x.User!=s.User&&x.User!=""?$" of {x.User}":". No script found"):$"The screen {x.Name} is open, without a game",games.Any(s.Listens)));
        }
        foreach(int pid in s.Near.Where(p=>!taken.Contains(p)&&s.Processes.TryGetValue(p,out var q)&&!q.Helper&&s.Folders.ContainsKey(p)))
        {
            string folder=s.Folders[pid];
            if(folder!="/"&&!others.Any(o=>o.Server.Folder==folder))others.Add(new(GameServer.Clean(new(folder[(folder.LastIndexOf('/')+1)..],folder,"","",s.Processes[pid].User)),"Runs without a screen. No script found",true));
        }
        return new(readings,[..others],s.User,s.Account,s.Home,s.Free,s.All,s.Disk,[..s.Ports.Select(p=>p.Port).Distinct()]);
    }

    // Such as "StoneBlock 3 1.11.7" or "Minecraft 1.21.11".
    static string Titled(string kind,string[] facts)
    {
        string Of(string what)=>facts.FirstOrDefault(f=>f.StartsWith(what+" "))?[(what.Length+1)..].Trim()??"";
        var (name,release)=GameUpdates.Pack(Of("pack"));string version=new([..Of("version").Where(c=>char.IsAsciiLetterOrDigit(c)||c is '.' or '-').Take(40)]);
        return name!=""?(name+" "+release).Trim():version!=""?kind+" "+version:"";
    }

    // Entries whose start script names another folder or screen than Lantern remembers, because the script was edited since.
    internal static (GameServer Old,GameServer New)[] Moved(IEnumerable<GameFound> found,IEnumerable<GameServer> known)=>
        [..known.Where(k=>k.Script!="").SelectMany(k=>found.Where(f=>f.Server.Script==k.Script).Take(1).Select(f=>(Old:k,New:k with{Folder=f.Server.Folder==""?k.Folder:f.Server.Folder,Session=f.Server.Session==""?k.Session:f.Server.Session}))).Where(m=>m.Old!=m.New)];

    // Everything that could be a server: scripts first, then what runs, then folders that nothing explains.
    internal static GameFound[] Find(string output,string token,GameFound[] running)
    {
        var found=new List<GameFound>();
        var parts=Parts(output,token).ToArray();
        foreach(var (name,path,text) in parts)
            if(name=="script"&&!found.Any(f=>f.Server.Script==path)&&Script(path,text) is {} server)
                found.Add(new(server,"Start script "+path[(path.LastIndexOf('/')+1)..],server.Folder!=""||server.Session!=""));
        bool Known(GameServer g)=>found.Any(f=>g.Session!=""&&f.Server.Session==g.Session||g.Folder!=""&&f.Server.Folder==g.Folder);
        foreach(var r in running)if(!Known(r.Server))found.Add(r);
        foreach(var (name,path,text) in parts)
        {
            if(name is not ("folder" or "steam"))continue;
            string title=path[(path.LastIndexOf('/')+1)..];
            if(name=="steam")
            {
                if(Regex.Match(text,"\"appid\"\\s*\"(\\d+)\"").Groups[1].Value=="228980")continue; // Parts that Steam shares between games
                if(Regex.Match(text,"\"name\"\\s*\"([^\"]+)\"") is {Success:true} m)title=m.Groups[1].Value.Replace(" Dedicated Server","");
            }
            var server=GameServer.Clean(new(title,path));
            if(server.Folder.StartsWith('/')&&!Known(server))found.Add(new(server,(name=="steam"?"Steam server":"Minecraft server")+" folder. No script found",false));
        }
        return [..found];
    }

    // Asks a Minecraft server what its own server list shows. Null when it does not answer.
    internal static async Task<(int Now,int Most,string Version)?> Players(string host,int port,CancellationToken ct)
    {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(2500);
        try
        {
            using var tcp=new TcpClient();
            await tcp.ConnectAsync(host,port,limit.Token).ConfigureAwait(false);
            var stream=tcp.GetStream();
            static byte[] Number(int v){var b=new List<byte>();uint u=(uint)v;do{b.Add((byte)(u&0x7F|(u>0x7F?0x80u:0)));u>>=7;}while(u>0);return [..b];}
            static byte[] Packet(byte[] body)=>[..Number(body.Length),..body];
            var name=Encoding.UTF8.GetBytes(host.Length>200?"server":host);
            await stream.WriteAsync((byte[])[..Packet([0,..Number(-1),..Number(name.Length),..name,(byte)(port>>8),(byte)port,1]),..Packet([0])],limit.Token).ConfigureAwait(false);
            var one=new byte[1];
            async Task<int> Read()
            {
                int value=0;
                for(int shift=0;shift<35;shift+=7){await stream.ReadExactlyAsync(one,limit.Token).ConfigureAwait(false);value|=(one[0]&0x7F)<<shift;if((one[0]&0x80)==0)return value;}
                throw new InvalidDataException();
            }
            int all=await Read().ConfigureAwait(false);
            if(all is <3 or >1<<20||await Read().ConfigureAwait(false)!=0)return null;
            int length=await Read().ConfigureAwait(false);
            if(length is <2 or >1<<20)return null;
            var data=new byte[length];
            await stream.ReadExactlyAsync(data,limit.Token).ConfigureAwait(false);
            using var json=JsonDocument.Parse(data);
            var players=json.RootElement.GetProperty("players");
            string version=json.RootElement.TryGetProperty("version",out var v)&&v.TryGetProperty("name",out var n)?n.GetString()??"":"";
            return (players.GetProperty("online").GetInt32(),players.GetProperty("max").GetInt32(),new(version.Where(c=>!char.IsControl(c)).Take(40).ToArray()));
        }
        catch(Exception ex)when(ex is SocketException or IOException or OperationCanceledException or JsonException or KeyNotFoundException or InvalidOperationException or InvalidDataException or FormatException)
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }
}
