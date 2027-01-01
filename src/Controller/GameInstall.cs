using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lantern;

internal sealed record GameVersion(string Id,bool Release,DateTime At,string Url);
// What Mojang says about one version. Java is the main number that it needs, or 0 when a pack brings its own.
internal sealed record GameJar(string Id,string Url,string Sha1,long Size,int Java);
internal sealed record GameHost(bool Root,string Home,bool Apt,bool Screen,bool Fetch,(int Major,string Path)[] Java,int[] Offered,long Memory,long Free,string[] Taken,bool Lib32=false,bool X64=false,string[]? Factories=null);
internal sealed record GameOrder(string Name,string Folder,string Session,string Script,string User,int Port,int Memory,GameJar Jar,GamePackVersion? Pack=null,GameSteamOrder? Steam=null);

// Makes a new Minecraft server. The PC reads Mojang's list, and the game server downloads the file itself and checks it.
// The work goes on there when the connection breaks off. It never touches a folder or script that exists already.
internal static partial class GameInstall
{
    internal const string List="https://piston-meta.mojang.com/mc/game/version_manifest_v2.json",Terms="https://www.minecraft.net/eula",Account="minecraft";
    // 1.7.2. Older ones write their log elsewhere, and hardly anyone plays them.
    static readonly DateTime First=new(2013,10,20,0,0,0,DateTimeKind.Utc);
    // Versions before 1.18.1 let a chat message run programs on the server (Log4Shell). This is what Mojang says to do about it on
    // minecraft.net, "Important Message: Security vulnerability in Java Edition". The address of a file has its SHA-1 in it.
    internal static (string Flag,string Url) Guard(string id)
    {
        if(id.Split('-',' ')[0].Split('.') is not ["1",var second,..var rest]||!int.TryParse(second,out int minor))return ("","");
        static (string,string) File(string sha,string name)=>("-Dlog4j.configurationFile="+name,$"https://launcher.mojang.com/v1/objects/{sha}/{name}");
        return minor switch{
            >=7 and <=11=>File("4bb89a97a66f350bc9f73b3ca8509632682aea2e","log4j2_17-111.xml"),
            >=12 and <=16=>File("02937d122c86ce73319ef9975b58896fc1b491d1","log4j2_112-116.xml"),
            17=>("-Dlog4j2.formatMsgNoLookups=true",""),18 when rest.Length==0=>("-Dlog4j2.formatMsgNoLookups=true",""),_=>("","")};
    }
    static string Quote(string text)=>GameProbe.Quote(text);

    internal static GameVersion[] Versions(string json)
    {
        using var all=JsonDocument.Parse(json);
        return [..all.RootElement.GetProperty("versions").EnumerateArray().Select(v=>new GameVersion(v.GetProperty("id").GetString()!,v.GetProperty("type").GetString()=="release",v.GetProperty("releaseTime").GetDateTime(),v.GetProperty("url").GetString()!)).Where(v=>Ours(v.Url)&&v.Release&&v.At>=First)];
    }
    internal static GameJar Jar(string json)
    {
        using var about=JsonDocument.Parse(json);
        var root=about.RootElement;string id=root.GetProperty("id").GetString()!;
        if(!root.GetProperty("downloads").TryGetProperty("server",out var file))throw new InvalidDataException($"Mojang has no server for {id}.");
        string url=file.GetProperty("url").GetString()!,sha=file.GetProperty("sha1").GetString()!;
        if(!Ours(url)||!Regex.IsMatch(sha,"^[0-9a-f]{40}$"))throw new InvalidDataException("Mojang's answer looks different than expected. Nothing was changed.");
        // Old entries do not name a Java version. They need 8.
        return new(id,url,sha,file.GetProperty("size").GetInt64(),root.TryGetProperty("javaVersion",out var java)?java.GetProperty("majorVersion").GetInt32():8);
    }
    static bool Ours(string url)=>Uri.TryCreate(url,UriKind.Absolute,out var u)&&u.Scheme=="https"&&(u.Host=="mojang.com"||u.Host.EndsWith(".mojang.com"))&&!url.Any(c=>c is '\'' or '"' or ' '||char.IsControl(c));

    // What the person agrees to before anything happens.
    internal static string Plan(GameOrder o,GameHost h)
    {
        var packages=Packages(h,o.Jar.Java,o.Steam!=null);
        return string.Join("\n",new[]{$"Folder: {o.Folder}",$"Start script: {o.Script}",$"{(o.Steam is {} g?$"{g.Game.Name} from Steam":o.Pack is {} p?$"{p.Name} {p.Version} with FTB's own installer":$"Minecraft {o.Jar.Id} from Mojang")}, {(o.Steam is {} k&&k.Game.Ports.Length>1?"ports "+string.Join(", ",k.Game.Ports.Select(x=>o.Port+x)):"port "+o.Port)}{(o.Steam==null?$", up to {o.Memory} GB of memory":"")}",
            o.Pack!=null?"FTB's installer gets most mods from CurseForge's servers, as FTB's list says. The pack brings its own Java":"",
            packages.Length>0?"Installs these packages: "+string.Join(", ",packages):"",o.User!=""?$"It runs as the limited account {o.User}, which is made if it does not exist":"",o.Steam?.Game==GameSteam.Palworld?$"Keep TCP port {o.Port+2} closed in the firewall. Palworld saves and stops through it, and its password travels unencrypted":"",Little(h,o.Memory)}.Where(l=>l!=""));
    }
    // Only a warning, because a virtual machine can get more memory once it needs it.
    internal static string Little(GameHost h,int memory)=>memory>=h.Memory/(double)(1L<<30)?$"Attention: this system has {h.Memory/(double)(1L<<30):0.#} GB of memory at the moment, and the server can need {memory} GB. It may end by itself when it needs more":"";
    // Only reads.
    internal static string HostCommand(string token)=>"export LC_ALL=C; t="+Quote(token)+"\n"+"""
        echo "$t root $(id -u)"; echo "$t home $HOME"
        command -v apt-get >/dev/null 2>&1 && echo "$t apt"; command -v screen >/dev/null 2>&1 && echo "$t screen"
        { command -v curl || command -v wget; } >/dev/null 2>&1 && echo "$t fetch"
        for j in /usr/lib/jvm/*/bin/java "$(command -v java)"; do
          [ -x "$j" ] || continue; j=$(readlink -f "$j")
          v=$("$j" -version 2>&1 | sed -n 's/.*version "\([0-9._]*\).*/\1/p' | head -n 1); case "$v" in 1.*) v=${v#1.};; esac
          echo "$t java ${v%%[._]*} $j"
        done
        apt-cache policy $(for v in 8 11 16 17 21 25 29; do echo "openjdk-$v-jre-headless"; done) 2>/dev/null | sed -n 's/^openjdk-\([0-9]*\)-.*/\1/;t keep;s/^ *Candidate: [0-9].*/y/;t show;b;:keep;h;b;:show;g;p' | while read -r v; do echo "$t offered $v"; done
        echo "$t memory $(sed -n 's/^MemTotal: *\([0-9]*\).*/\1/p' /proc/meminfo)"
        echo "$t free $(df -Pk /home | awk 'NR==2{print $4}')"
        [ -e /usr/lib32/libgcc_s.so.1 ] && echo "$t lib32"; [ "$(uname -m)" = x86_64 ] && echo "$t x64"
        for f in /home/steam "$HOME"; do [ -d "$f/.config/Epic/FactoryGame/Saved/SaveGames" ] && echo "$t factory $f"; done
        for f in "$HOME"/*.sh /home/minecraft/* /home/steam/* "$HOME"/servers/*; do [ -e "$f" ] && echo "$t taken $f"; done
        true
        """.Replace("\r","");
    internal static GameHost Host(string output,string token)
    {
        bool root=false,apt=false,screen=false,fetch=false,lib=false,x64=false;string home="";long memory=0,free=0;
        var java=new List<(int,string)>();var offered=new List<int>();var taken=new List<string>();var factories=new List<string>();
        foreach(string line in output.Split('\n').Where(l=>l.StartsWith(token+" ")))
        {
            var part=line[(token.Length+1)..].TrimEnd('\r').Split(' ',2);string rest=part.Length>1?part[1]:"";
            switch(part[0])
            {
                case "root":root=rest=="0";break;
                case "home":home=rest;break;
                case "apt":apt=true;break;
                case "screen":screen=true;break;
                case "fetch":fetch=true;break;
                case "lib32":lib=true;break;
                case "x64":x64=true;break;
                case "factory":factories.Add(rest);break;
                case "java":if(rest.Split(' ',2) is [var v,var path]&&int.TryParse(v,out int major)&&!java.Any(j=>j.Item2==path))java.Add((major,path));break;
                case "offered":if(int.TryParse(rest,out int o))offered.Add(o);break;
                case "memory":long.TryParse(rest,out memory);break;
                case "free":long.TryParse(rest,out free);break;
                case "taken":taken.Add(rest);break;
            }
        }
        if(!home.StartsWith('/'))throw new InvalidDataException("The server did not say enough about itself.");
        return new(root,home,apt,screen,fetch,[..java],[..offered],memory*1024,free*1024,[..taken],lib,x64,[..factories]);
    }

    // The exact Java if it is there, then the exact one from the system's own packages, then the next newer one that is there.
    internal static (string Path,string Package) Java(GameHost h,int need)=>need==0?("its own",""):
        h.Java.FirstOrDefault(j=>j.Major==need).Path is {} exact?(exact,""):
        h.Root&&h.Apt&&h.Offered.Contains(need)?($"/usr/lib/jvm/java-{need}-openjdk-*/bin/java",$"openjdk-{need}-jre-headless"):
        h.Java.Where(j=>j.Major>need).OrderBy(j=>j.Major).FirstOrDefault().Path is {} newer?(newer,""):("","");
    internal static string[] Packages(GameHost h,int need,bool steam=false)=>[..new[]{Java(h,need).Package,steam&&!h.Lib32?"lib32gcc-s1":"",h.Screen?"":"screen",h.Fetch?"":"curl"}.Where(p=>p!="")];
    // Why it cannot be done. Null when it can.
    internal static string? No(GameHost h,GameJar jar,SteamGame? steam=null)
    {
        if(Java(h,jar.Java).Path=="")return $"Minecraft {jar.Id} needs Java {jar.Java}, which is not there"+(h.Root?" and is not in the packages of this system.":". Sign in as root once to install it.");
        var packages=Packages(h,jar.Java,steam!=null);
        if(steam!=null&&!h.X64)return "Steam has these servers only for 64-bit Intel and AMD processors.";
        if(!h.Root&&packages.Length>0)return $"{string.Join(" and ",packages)} must be installed first, which needs root.";
        if(packages.Length>0&&!h.Apt)return "Lantern can install packages only on Ubuntu and Debian.";
        // A server of that account has its saves there already, and the new one would open them.
        if(steam==GameSteam.Satisfactory&&(h.Factories??[]).Contains(h.Root?"/home/"+GameSteam.Account:h.Home))return "All Satisfactory servers of one account share their saves, and this account has some already. Lantern can make only one here.";
        long room=steam?.Room??(jar.Java==0?6:2);
        return h.Free<room<<30?$"The disk has less than {room} GB free.":null;
    }
    // Lower case letters, digits and lines, for the folder, the screen and the script.
    internal static string Short(string name)=>Regex.Replace(name.Trim().ToLowerInvariant(),"[^a-z0-9]+","-").Trim('-') is var s&&s.Length>30?s[..30].Trim('-'):s;
    internal static GameOrder Order(GameHost h,string name,int port,int memory,GameJar jar,IReadOnlyList<GameReading> known,IReadOnlyCollection<int> listening,GamePackVersion? pack=null,GameSteamOrder? steam=null)
    {
        name=name.Trim();string s=Short(name);
        if(s==""||name.Length>40||name.Any(c=>char.IsControl(c)||c is '"' or '\\' or '$' or '`' or '\''))throw new InvalidDataException("Type a name of at most 40 characters, without quotes, $ or \\.");
        string account=steam!=null?GameSteam.Account:Account,folder=(h.Root?"/home/"+account:h.Home+"/servers")+"/"+s,script=$"{h.Home}/start-{s}.sh";
        if(h.Taken.Contains(folder)||h.Taken.Contains(script)||known.Any(k=>k.Server.Folder==folder||k.Server.Script==script||k.Server.Session==s||k.Server.Name.Equals(name,StringComparison.OrdinalIgnoreCase)))throw new InvalidDataException($"There is already a server, folder or script called {s}. Choose another name.");
        if(port is <1024 or >65534)throw new InvalidDataException("Type a port from 1024 to 65534.");
        foreach(int at in steam==null?[port]:steam.Game.Ports.Select(p=>port+p))
        {
            if(at>65535)throw new InvalidDataException("Type a smaller port, because the game needs some above it.");
            string what=at==port?$"port {port}":$"port {at}, which {steam!.Game.Name} would need too";
            if(known.FirstOrDefault(k=>k.Port==at||k.Open?.Contains(at)==true) is {} other)throw new InvalidDataException($"{other.Server.Name} is set to {what}. Choose another one.");
            if(listening.Contains(at))throw new InvalidDataException($"Another program uses {what}. Choose another one.");
        }
        if(steam!=null&&GameSteam.NoPassword(steam.Game,name,steam.Password) is {} bad)throw new InvalidDataException(bad);
        if(memory is <1 or >1024)throw new InvalidDataException("Type the memory as a whole number of GB.");
        return new(name,folder,s,script,h.Root?account:"",port,memory,jar,pack,steam);
    }
    internal static GameJar Of(GamePackVersion p)=>new(p.Minecraft,"","",0,0);
    internal static int FreePort(IReadOnlyList<GameReading> known,IReadOnlyCollection<int> listening,SteamGame? steam=null)
    {
        int p=steam?.Port??25565;int[] all=steam?.Ports??[0];
        while(all.Any(a=>known.Any(k=>k.Port==p+a||k.Open?.Contains(p+a)==true)||listening.Contains(p+a)))p+=steam==null?1:10;
        return p;
    }

    // The same layout as the scripts that people already use, so it can be read and run by hand as well.
    internal static string StartScript(GameOrder o)=>$"""
        #!/usr/bin/env bash
        # Made by Lantern.
        set -euo pipefail

        SESSION_NAME="{o.Session}"
        SERVER_DIR="{o.Folder}"
        START_SCRIPT="./run.sh"
        """.Replace("\r","")+(o.User==""?"":$"\nRUN_USER=\"{o.User}\"")+"""


        if screen -list | grep -q "[.]${SESSION_NAME}[[:space:]]"; then
            echo "Screen session '$SESSION_NAME' is already running."
            exit 0
        fi
        cd "$SERVER_DIR"

        """.Replace("\r","")+
        // The game is the program of the screen itself, so nothing has to be typed into a shell that may not be ready yet.
        (o.User==""?"screen -dmS \"$SESSION_NAME\" \"$START_SCRIPT\"\n":"screen -dmS \"$SESSION_NAME\" runuser -u \"$RUN_USER\" -- \"$START_SCRIPT\"\n")+
        $"sleep 2\nscreen -list | grep -q \"[.]${{SESSION_NAME}}[[:space:]]\" || {{ echo \"It ended at once. {(o.Steam==null?"See logs/latest.log in $SERVER_DIR.":"To see why, type: cd $SERVER_DIR && "+(o.User==""?"":$"runuser -u {o.User} -- ")+"$START_SCRIPT")}\"; exit 1; }}\necho \"{o.Name} is running in the background.\"\necho \"View the console with: screen -r '$SESSION_NAME'\"\n";

    static string State(GameOrder o)=>"\"${HOME:?}\"/.lantern-new-"+o.Session;
    static string Script(GameOrder o,GameHost h)
    {
        var (java,_)=Java(h,o.Jar.Java);string packages=string.Join(" ",Packages(h,o.Jar.Java,o.Steam!=null));
        return $"export LC_ALL=C; umask 022; state={State(o)}; dir={Quote(o.Folder)}; start={Quote(o.Script)}; user={Quote(o.User)}; url={Quote(o.Jar.Url)}; sha={o.Jar.Sha1}; packages={Quote(packages)}; name={Quote(o.Name)}; guard={Quote(Guard(o.Jar.Id).Url)}\n"+"""
        made=; job=; tell(){ printf '%s\n' "$1" > "$state.new" && mv -f "$state.new" "$state"; }
        fail(){ [ -z "$job" ] || { kill "$job" 2>/dev/null; wait "$job"; }; [ -n "$made" ] && rm -rf "${dir:?}"; tell "failed $1"; exit 1; }
        trap 'fail "It was interrupted."' HUP INT TERM
        [ ! -e "$dir" ] && [ ! -L "$dir" ] && [ ! -e "$start" ] || fail "The folder or the start script exists already. Nothing was changed."
        if [ -n "$packages" ]; then
          tell "running Installing $packages"
          export DEBIAN_FRONTEND=noninteractive
          apt-get update -q >/dev/null 2>&1
          apt-get install -yq --no-install-recommends $packages > "$state.log" 2>&1 || fail "The packages could not be installed: $(grep '^E:' "$state.log" | head -n 1 | cut -c1-200)"
          rm -f "${state:?}.log"
        fi

        """.Replace("\r","")+(o.Pack!=null||o.Steam!=null?"":$"for java in {(java.Contains('*')?java:Quote(java))}; do [ -x \"$java\" ] && break; done; [ -x \"$java\" ] || fail \"Java was not found.\"\n")+"""
        if [ -n "$user" ] && ! id "$user" >/dev/null 2>&1; then useradd --create-home --home-dir "/home/$user" --shell /usr/sbin/nologin "$user" 2>/dev/null || fail "The account $user could not be made."; fi
        mkdir -p "${dir%/*}" && mkdir "$dir" || fail "The folder could not be made."
        made=1; cd "$dir" || fail "The folder cannot be opened."

        """.Replace("\r","")+(o.Steam!=null?GameSteam.Install(o):o.Pack is {} pack?Pack(o,pack):Vanilla(o))+
        "[ -z \"$user\" ] || chown -R \"$user:\" . || fail \"The folder could not be given to $user.\"\n"+
        $"( set -C; printf '%s' {Quote(StartScript(o))} > \"$start\" ) 2>/dev/null && chmod 755 \"$start\" || fail \"The start script could not be written.\"\ntell done\n";
    }
    // Also used for updates. Leaves the file as server.jar in the current folder.
    internal static string JarDownload=>"""
        tell "running Downloading Minecraft"
        if command -v curl >/dev/null 2>&1; then curl -fsSL --retry 3 --max-time 900 -o server.jar "$url"; else wget -q -T 60 -O server.jar "$url"; fi || fail "The download did not work."
        [ "$(sha1sum server.jar | cut -d' ' -f1)" = "$sha" ] || fail "The download is not the file that Mojang names. It was deleted."
        if [ -n "$guard" ]; then
          g=${guard##*/}; s=${guard%/*}; s=${s##*/}
          if command -v curl >/dev/null 2>&1; then curl -fsSL --retry 3 --max-time 60 -o "$g" "$guard"; else wget -q -T 60 -O "$g" "$guard"; fi || fail "Mojang's security fix for this version could not be downloaded."
          [ "$(sha1sum "$g" | cut -d' ' -f1)" = "$s" ] || fail "Mojang's security fix for this version is not the expected file. It was deleted."
        fi

        """.Replace("\r","");
    static string Vanilla(GameOrder o)=>JarDownload+"tell \"running Writing the settings\"\n"+
        $"printf '%s\\n' '# Accepted by the owner in Lantern: {Terms}' 'eula=true' > eula.txt\nprintf '%s\\n' 'server-port={o.Port}' \"motd=$name\" > server.properties\n"+
        $"printf '#!/usr/bin/env bash\\nexec \"%s\" -Xms1G -Xmx{o.Memory}G {(Guard(o.Jar.Id).Flag is {Length:>0} flag?flag+" ":"")}-jar server.jar nogui\\n' \"$java\" > run.sh && chmod 755 run.sh || fail \"The files could not be written.\"\n";
    // FTB's installer wants an empty folder and learns the pack from its own file name. It runs as the account of the server, never as root.
    // Run again in the folder of a pack, it updates the pack. So updates use it as well.
    internal static string PackInstaller(GamePackVersion p)=>$"file=serverinstall_{p.Pack}_{p.Id}; base={Quote(GamePacks.Installer(p))}\n"+"""
        tell "running Downloading the installer of FTB"
        case "$(uname -m)" in x86_64) base=${base}linux;; aarch64) base=${base}arm/linux;; *) fail "FTB has no installer for this kind of processor.";; esac
        if command -v curl >/dev/null 2>&1; then curl -fsSL --retry 3 --max-time 600 -o "$file" "$base"; else wget -q -T 60 -O "$file" "$base"; fi || fail "The installer of FTB could not be downloaded."
        [ "$(head -c 4 "$file" | tail -c 3)" = ELF ] || fail "FTB sent something else than its installer."
        chmod 755 "$file"
        # Its helpers leave files in the folder for temporary files, so it gets one of its own.
        temp=$(mktemp -d) || fail "There is no room for temporary files."
        [ -z "$user" ] || chown "$user:" . "$file" "$temp"
        as=; [ -z "$user" ] || as="runuser -u $user --"
        timeout 3000 $as env HOME="$temp" TMPDIR="$temp" JAVA_TOOL_OPTIONS="-Djava.io.tmpdir=$temp" "./$file" -auto -accept-eula -no-colours >/dev/null 2>&1 </dev/null &
        job=$!
        while kill -0 "$job" 2>/dev/null; do
          sleep 1; line=$(tr -d '\r' < ftb-server-installer.log 2>/dev/null | grep -aE '(INFO|SUCCESS): ' | tail -n 1 | sed 's/.*\(INFO\|SUCCESS\): //' | tr -cd ' -~' | cut -c1-80)
          tell "running Installing the pack, $(du -sm . 2>/dev/null | cut -f1) MB so far${line:+: $line}"
        done
        wait "$job"; code=$?; job=; rm -rf "${temp:?}"
        if [ $code != 0 ] || ! grep -aq 'Modpack installed successfully' ftb-server-installer.log; then
          line=$(grep -aE 'ERROR|FATAL|WARNING' ftb-server-installer.log 2>/dev/null | tail -n 1 | tr -cd ' -~' | cut -c1-200)
          fail "The installer of FTB did not finish${line:+: $line}"
        fi

        """.Replace("\r","");
    static string Pack(GameOrder o,GamePackVersion p)=>PackInstaller(p)+$"memory={o.Memory}; port={o.Port}\n"+"""
        tell "running Writing the settings"
        # Also as that account, because the files of the pack come from outside.
        why=$($as env memory="$memory" port="$port" name="$name" sh -s <<'SETTINGS'
        no(){ echo "$1"; exit 1; }
        # Older packs have start.sh instead of run.sh, with the memory in it.
        [ -f run.sh ] || { [ -f start.sh ] && printf '#!/bin/sh\nexec sh ./start.sh\n' > run.sh; } || no "The pack came without a start file."
        chmod 755 run.sh
        for f in user_jvm_args.txt start.sh run.sh; do [ -f "$f" ] && sed -i -E "s/^([^#]*)-Xmx[0-9]+[kKmMgG]/\1-Xmx${memory}G/; s/^([^#]*)-Xms[0-9]+[kKmMgG]/\1-Xms1G/" "$f"; done
        grep -qs -- "^[^#]*-Xmx${memory}G" user_jvm_args.txt start.sh run.sh || { [ -f user_jvm_args.txt ] && printf -- '\n-Xmx%sG\n' "$memory" >> user_jvm_args.txt; }
        { [ -f default-server.properties ] && grep -vE '^(server-port|motd)=' default-server.properties; printf 'server-port=%s\nmotd=%s\n' "$port" "$name"; } > server.properties || no "The files could not be written."
        # Some packs have a mod that copies this file over the other one at the first start, so both have to say the same.
        [ ! -f default-server.properties ] || cat server.properties > default-server.properties || no "The files could not be written."
        grep -qs '^eula=true' eula.txt || printf 'eula=true\n' > eula.txt || no "The files could not be written."
        SETTINGS
        ) || fail "${why:-The settings could not be written.}"

        """.Replace("\r","");
    internal static string Command(string token,GameOrder o,GameHost h)=>$"echo 'running Starting' > {State(o)} || exit\nsetsid sh -c {Quote(Script(o,h))} lantern-new >/dev/null 2>&1 </dev/null &\necho {Quote(token)} begun";
    internal static string StateCommand(string token,GameOrder o)=>$"echo {Quote(token)} \"$(head -c 600 {State(o)} 2>/dev/null)\"";
    internal static string TidyCommand(GameOrder o)=>$"rm -f {State(o)}; true";
    internal static GameServer Entry(GameOrder o)=>new(o.Name,o.Folder,o.Session,o.Script,o.User,o.Port);
}
