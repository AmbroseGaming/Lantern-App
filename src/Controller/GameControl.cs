using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Lantern;

// What Lantern may do to a game server. GameProbe only reads. Every command that changes something is in this file.
internal static class GameControl
{
    // The usual start script, run as if by hand from the home folder. The game itself goes on in its screen.
    internal static string StartCommand(string token,GameServer s)=>"t="+Quote(token)+"; f="+Quote(s.Script)+"""
        ; cd "$HOME" || exit 1
        if [ ! -f "$f" ] || [ ! -r "$f" ]; then printf '%s exit 1\nThe start script is not there any more.' "$t"; exit; fi
        [ -n "$TERM" ] && [ "$TERM" != dumb ] || export TERM=xterm
        if [ -x "$f" ]; then o=$(timeout 20 "$f" </dev/null 2>&1); else o=$(timeout 20 bash "$f" </dev/null 2>&1); fi
        c=$?
        printf '%s exit %s\n' "$t" "$c"; printf '%s' "$o" | tail -c 2000
        """.Replace("\r","");
    // Types a line into the console. Escape goes first and alone: a console that someone has scrolled back (Ctrl+A, then [) keeps
    // the first keys for itself, so the game would get "top" in place of "stop". The second one is for a search that is open there. Ctrl+U then clears a half typed line, twice, because
    // the line editor of a modded server can take the first one together with the Escape.
    internal const string Typing="type_(){ screen -S \"$screen\" -p 0 -X stuff \"$(printf '\\033\\033')\" && sleep 0.3 && screen -S \"$screen\" -p 0 -X stuff \"$(printf \"$1\")\"; }";
    // Saves the world and ends the server.
    internal static string StopCommand(string screen)=>$"screen={Quote(screen)}; {Typing}; type_ '\\025\\025stop\\r' && echo typed";
    // A server that has just opened its port can refuse the first stop with an error. Its log says when it has taken one.
    internal static string StopAgainCommand(GameServer s,string screen)=>$"l={Quote(s.Folder+"/logs/latest.log")}; [ -r \"$l\" ] && ! grep -qE 'Stopping (the )?server' \"$l\" && {{ {StopCommand(screen)}; }}; true";
    // The same as Ctrl+C in the console.
    internal static string InterruptCommand(string screen)=>$"screen={Quote(screen)}; {Typing}; type_ '\\003' && echo typed";
    // Palworld does not save on Ctrl+C. Its own web interface does, and its settings file holds the password for it, which stays on the server.
    internal static string PalworldCommand(string token,GameServer s,bool stop)=>$"t={Quote(token)}; f={Quote(s.Folder+"/Pal/Saved/Config/LinuxServer/PalWorldSettings.ini")}; go={(stop?1:0)}\n"+"""
        get(){ sed -n "s/.*[(,]$1=\"\{0,1\}\([^\",)]*\).*/\1/p" "$f" 2>/dev/null | head -n 1; }
        on=$(get RESTAPIEnabled); port=$(get RESTAPIPort); pass=$(get AdminPassword)
        [ "$on" = True ] && [ -n "$port" ] && [ -n "$pass" ] && command -v curl >/dev/null 2>&1 || { echo "$t off"; exit; }
        ask(){ printf 'user = "admin:%s"\n' "$pass" | curl -s -K - --noproxy '*' --max-time 15 -o /dev/null -w '%{http_code}' "$@"; }
        if [ $go = 0 ]; then [ "$(ask "http://127.0.0.1:$port/v1/api/info")" = 200 ] && echo "$t ready" || echo "$t off"; exit; fi
        code=$(ask -X POST -H 'Content-Type: application/json' -d '{"waittime":1,"message":"The server stops"}' "http://127.0.0.1:$port/v1/api/shutdown")
        [ "$code" = 200 ] && echo "$t typed" || echo "$t refused $code"
        """.Replace("\r","");
    // Satisfactory: signs in, saves, and ends only after that. The password comes through the input, because a command line is visible to others.
    internal static string FactoryCommand(string token,int port)=>$"t={Quote(token)}; u=https://127.0.0.1:{port}/api/v1\n"+"""
        command -v curl >/dev/null 2>&1 || { echo "$t nocurl"; exit; }
        ask(){ curl -sk --noproxy '*' --max-time 20 -H 'Content-Type: application/json' "$@" "$u"; }
        key=$(ask --data-binary @- | sed -n 's/.*"authenticationToken" *: *"\([^"]*\)".*/\1/p')
        [ -n "$key" ] || { echo "$t password"; exit; }
        with(){ printf 'header = "Authorization: Bearer %s"\n' "$key" | ask -K - -o /dev/null -w '%{http_code}' -d "$1"; }
        code=$(with '{"function":"SaveGame","data":{"SaveName":"LanternStop"}}')
        case "$code" in 2*) ;; *) echo "$t notsaved $code"; exit;; esac
        code=$(with '{"function":"Shutdown"}')
        case "$code" in 2*) echo "$t typed";; *) echo "$t refused $code";; esac
        """.Replace("\r","");
    internal static byte[] FactoryLogin(string password)=>System.Text.Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(new{function="PasswordLogin",data=new{MinimumPrivilegeLevel="Administrator",Password=password}}));
    // Null when the game has taken it.
    internal static string? Refused(string output,string token)=>
        output.Contains(token+" typed")?null:
        output.Contains(token+" password")?"The server did not accept this admin password, or its interface did not answer.":
        output.Contains(token+" notsaved")?"The game could not be saved.":
        output.Contains(token+" nocurl")?"Saving first needs curl on the server.":"The game did not take the command.";
    // Old versions of Forge wait in the console when the world has things that no mod has any more, for example after an update of a pack.
    // Prints how many, or nothing when it does not wait. Forge writes the question to the log last.
    internal static string MissingCommand(GameServer s)=>$"tail -n 15 {Quote(s.Folder+"/logs/latest.log")} 2>/dev/null | tr -d '\\r' | awk '/There are [0-9]+ missing entries/{{match($0,/There are [0-9]+/); n=substr($0,RSTART+10,RLENGTH-10)}} /\\/fml confirm/{{q=1}} /Done \\(|Stopping|Preparing/{{q=0}} END{{if(q) print \"waits \" (n==\"\"?\"some\":n)}}'";
    internal static string AnswerCommand(string screen,bool go)=>$"screen={Quote(screen)}; {Typing}; type_ '\\025\\025/fml {(go?"confirm":"cancel")}\\r' && echo typed";
    internal static string LastLineCommand(GameServer s)=>"tail -n 1 "+Quote(s.Folder+"/logs/latest.log")+" 2>/dev/null | head -c 300";
    // Seconds since Satisfactory last wrote a save. Empty when there is none that this account can see.
    internal static string SaveAgeCommand(string user)=>"h=$(getent passwd "+Quote(user)+" | cut -d: -f6); [ -n \"$h\" ] && n=$(find \"$h/.config/Epic/FactoryGame/Saved/SaveGames\" -name '*.sav' ! -name 'ServerSettings*' -printf '%T@\\n' 2>/dev/null | sort -n | tail -n 1 | cut -d. -f1); [ -n \"$n\" ] && echo $(($(date +%s)-n))";
    static string Quote(string text)=>GameProbe.Quote(text);

    internal static (int Code,string Said) Started(string output,string token)
    {
        int at=output.IndexOf(token+" exit ",StringComparison.Ordinal);
        if(at<0)return (-1,"");
        string rest=output[(at+token.Length+6)..];
        int end=rest.IndexOf('\n');
        return (int.TryParse(end<0?rest:rest[..end],out int code)?code:-1,end<0?"":rest[(end+1)..].Trim());
    }
    // Why a server cannot be started or stopped now. Null when it can.
    internal static string? NoStart(GameReading r)=>r.Backup?"A backup, restore or update is running.":r.Rival!=""&&!r.Satisfactory&&!r.Running?$"{r.Rival} runs from the same folder.":r.State switch{
        GameState.Off=>r.Server.Script==""?"It has no start script.":r.Server.Session==""?"Its start script opens no screen, so the game would end with this connection.":r.Taken?r.Note:null,
        GameState.Idle=>"Its screen is still open without a game. Open the console, type exit, then start it.",
        GameState.Missing=>"Its folder is gone.",GameState.Unknown=>r.Note==""?"Lantern cannot tell whether it runs.":r.Note,_=>"It is running."};
    internal static string? NoStop(GameReading r)=>
        r.Backup?"A backup is running. Wait until it is done.":
        !r.Running?"It is not running.":r.Screen==""?"It does not run in a screen that this account can open.":
        r.Satisfactory||r.Palworld||r.Valheim?null:
        !r.Kind.Contains("Minecraft")?"Lantern does not know a safe way to stop this game. Use its console.":
        r.State==GameState.Starting?"It is still starting. Wait until it is on.":null;
}

// ---------------------------------------------------------------- server.properties

internal enum OptionKind{Text,Number,Switch,Choice,Secret}
// What Lantern knows about one entry. The rest of a file is shown as it is.
internal sealed record GameOption(string Key,string Group,string Name,string About,OptionKind Kind=OptionKind.Text,long Least=int.MinValue,long Most=int.MaxValue,string[]? Choices=null);

// The file as Minecraft keeps it. Only the lines of changed entries are written again. Everything else stays byte for byte.
internal sealed class GameProperties
{
    internal const int MaxSize=65536;
    internal const string FileName="server.properties";
    sealed class Entry{internal string Raw="",Key="",Value="";internal bool Set;}
    readonly List<Entry> lines=[];
    readonly string end;
    internal string Hash{get;}
    // One byte is one character here, so that nothing changes on the way through.
    internal GameProperties(byte[] data)
    {
        Hash=Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
        string text=Encoding.Latin1.GetString(data);
        end=text.Contains("\r\n")?"\r\n":"\n";
        for(int at=0;at<text.Length;)
        {
            int start=at;
            bool Comment()=>text.AsSpan(start).TrimStart(" \t\f") is ['#' or '!',..];
            // A line that ends with an odd number of backslashes goes on in the next one.
            bool comment=Comment();
            while(true)
            {
                int stop=text.IndexOf('\n',at);
                at=stop<0?text.Length:stop+1;
                string part=text[start..at].TrimEnd('\r','\n');
                if(comment||at>=text.Length||(part.Length-part.TrimEnd('\\').Length)%2==0)break;
            }
            lines.Add(Read(text[start..at],comment));
        }
    }
    static Entry Read(string raw,bool comment)
    {
        string line=Regex.Replace(raw.TrimEnd('\r','\n'),@"\\\r?\n[ \t\f]*","").TrimStart(' ','\t','\f');
        if(comment||line=="")return new(){Raw=raw};
        int i=0;
        while(i<line.Length&&line[i] is not ('=' or ':' or ' ' or '\t' or '\f'))i+=line[i]=='\\'?2:1;
        i=Math.Min(i,line.Length);
        string key=line[..i],rest=line[i..].TrimStart(' ','\t','\f');
        if(rest is ['=' or ':',..])rest=rest[1..].TrimStart(' ','\t','\f');
        return new(){Raw=raw,Key=Plain(key),Value=Plain(rest),Set=true};
    }
    static string Plain(string raw)
    {
        // Minecraft tries UTF-8 first, and Latin-1 when that fails.
        try{raw=new UTF8Encoding(false,true).GetString(Encoding.Latin1.GetBytes(raw));}catch(DecoderFallbackException){}
        var text=new StringBuilder();
        for(int i=0;i<raw.Length;i++)
        {
            if(raw[i]!='\\'||i+1>=raw.Length){if(raw[i]!='\\')text.Append(raw[i]);continue;}
            char c=raw[++i];
            if(c=='u'&&i+4<raw.Length&&ushort.TryParse(raw.AsSpan(i+1,4),NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out ushort code)){text.Append((char)code);i+=4;}
            else text.Append(c switch{'n'=>'\n','r'=>'\r','t'=>'\t','f'=>'\f',_=>c});
        }
        return text.ToString();
    }
    static string Escaped(string text)
    {
        var made=new StringBuilder();
        for(int i=0;i<text.Length;i++)made.Append(text[i] switch{'\\'=>"\\\\",'\n'=>"\\n",'\r'=>"\\r",'\t'=>"\\t",'\f'=>"\\f",' ' when i==0=>"\\ ",
            var c and (<' ' or >'~')=>$"\\u{(int)c:X4}",var c=>c.ToString()});
        return made.ToString();
    }
    // In the order of the file. If an entry is there twice, the last one counts, as in Minecraft.
    internal IEnumerable<string> Keys=>lines.Where(l=>l.Set).Select(l=>l.Key).Distinct();
    internal string? this[string key]=>lines.LastOrDefault(l=>l.Set&&l.Key==key)?.Value;
    internal byte[] With(IReadOnlyDictionary<string,string> changes)
    {
        var made=lines.Select(l=>l.Raw).ToList();
        foreach(var (key,value) in changes)
        {
            int at=lines.FindLastIndex(l=>l.Set&&l.Key==key);
            string name=Escaped(key).Replace("=","\\=").Replace(":","\\:").Replace(" ","\\ "),line=name+"="+Escaped(value)+end;
            if(at>=0)made[at]=line;
            else{if(made.Count>0&&!made[^1].EndsWith('\n'))made[^1]+=end;made.Add(line);}
        }
        return Encoding.Latin1.GetBytes(string.Concat(made));
    }

    // One line on the screen. A line break shows as \n, and a backslash as two.
    internal static string Show(string value)=>value.Replace("\\","\\\\").Replace("\n","\\n").Replace("\r","\\r").Replace("\t","\\t");
    internal static string Typed(string shown)=>Regex.Replace(shown,@"\\(.)",m=>m.Groups[1].Value switch{"n"=>"\n","r"=>"\r","t"=>"\t","\\"=>"\\",_=>m.Value});

    internal static string ReadCommand(string token,GameServer s)=>"export LC_ALL=C; t="+Quote(token)+"; f="+Quote(s.Folder+"/"+FileName)+"""
        ; f=$(readlink -f "$f") || f=
        if [ ! -f "$f" ]; then echo "$t none"; elif [ ! -r "$f" ]; then echo "$t closed"; elif [ $(wc -c < "$f") -gt 65536 ]; then echo "$t large"
        else printf '%s data %s\n' "$t" "$([ -w "$f" ] && [ -w "${f%/*}" ] && echo yes)"; base64 "$f"; fi
        """.Replace("\r","");
    internal static (GameProperties File,bool Writable) FromAnswer(string output,string token)
    {
        int at=output.IndexOf(token+" ",StringComparison.Ordinal);
        if(at<0)throw new InvalidDataException("The server did not send the file.");
        string rest=output[(at+token.Length+1)..];
        int stop=rest.IndexOf('\n');
        string head=(stop<0?rest:rest[..stop]).Trim();
        if(!head.StartsWith("data"))throw new InvalidDataException(head switch{"none"=>"There is no server.properties yet. Minecraft makes it on its first start.","closed"=>"This account may not read server.properties.","large"=>"This server.properties is too large to be a usual one. Lantern leaves it alone.",_=>"The server did not send the file."});
        try{return (new(Convert.FromBase64String(Regex.Replace(rest[(stop+1)..],@"\s",""))),head.EndsWith("yes"));}
        catch(FormatException){throw new InvalidDataException("The file did not arrive in one piece. Try again.");}
    }
    // The new text comes through the input, because other users of the system can see a command line.
    // A copy of the old file stays beside it. The new one takes its place in one step, with the same owner and permissions.
    internal static string WriteCommand(string token,GameServer s,string oldHash,byte[] next,DateTime now)=>"export LC_ALL=C; t="+Quote(token)+"; f="+Quote(s.Folder+"/"+FileName)
        +$"; old={oldHash}; new={Convert.ToHexString(SHA256.HashData(next)).ToLowerInvariant()}; stamp={now:yyyyMMdd-HHmmss}\n"+"""
        say(){ echo "$t $1"; exit; }
        sum(){ sha256sum < "$1" | cut -d' ' -f1; }
        f=$(readlink -f "$f") && [ -f "$f" ] || say gone
        [ "$(sum "$f")" = "$old" ] || say changed
        copy="$f.before-$stamp"; work="$f.lantern-new"; umask 077
        [ ! -e "$copy" ] && cp -p "$f" "$copy" && [ "$(sum "$copy")" = "$old" ] || say nocopy
        rm -f "$work"; cp -p "$f" "$work" || { rm -f "$work"; say failed; }
        if [ "$(stat -c '%u %g %a' "$f")" != "$(stat -c '%u %g %a' "$work")" ]; then rm -f "$work" "$copy"; say owner; fi
        cat > "$work"
        [ "$(sum "$work")" = "$new" ] || { rm -f "$work"; say failed; }
        [ "$(sum "$f")" = "$old" ] || { rm -f "$work"; say changed; }
        mv -f "$work" "$f" && [ "$(sum "$f")" = "$new" ] || say failed
        say "saved ${copy##*/}"
        """.Replace("\r","");
    // The name of the copy. Throws with the reason when nothing was saved.
    internal static string Saved(string output,string token)
    {
        int at=output.IndexOf(token+" ",StringComparison.Ordinal);
        string said=at<0?"":output[(at+token.Length+1)..].Trim();
        if(said.StartsWith("saved "))return said[6..];
        throw new InvalidDataException(said switch{
            "gone"=>"server.properties is not there any more. Nothing was saved.",
            "changed"=>"Someone or the server itself changed the file in the meantime. Nothing was saved. Close this window and open it again.",
            "nocopy"=>"Lantern could not make a copy of the old file, so it left it alone.",
            "owner"=>"This account cannot keep the owner of the file, so nothing was saved. Sign in as root or as the owner.",
            _=>"The new file could not be written. The old one is still in place."});
    }
    static string Quote(string text)=>GameProbe.Quote(text);

    const OptionKind On=OptionKind.Switch,Num=OptionKind.Number,One=OptionKind.Choice,Hide=OptionKind.Secret;
    internal static readonly string[] Groups=["General","Players","World","Speed and distance","Resource pack","Network","Remote administration","Other entries"];
    internal static readonly GameOption[] Known=[
        new("motd","General","Message in the server list","What players see under the name of the server. \\n starts a second line."),
        new("server-port","General","Port","Players connect to it. A port forward in the router needs the same change.",Num,1,65534),
        new("max-players","General","Most players at once","",Num,0),
        new("gamemode","General","Game mode","For players who join for the first time.",One,Choices:["survival","creative","adventure","spectator"]),
        new("force-gamemode","General","Always use this game mode","Also sets it back when a player joins again.",On),
        new("difficulty","General","Difficulty","",One,Choices:["peaceful","easy","normal","hard"]),
        new("hardcore","General","Hardcore","Players who die can only watch. Meant for new worlds.",On),
        new("pvp","General","Players can hurt each other","",On),
        new("pause-when-empty-seconds","General","Pause when nobody is on","Seconds without players. -1 never pauses.",Num),
        new("white-list","Players","Only players on the whitelist","",On),
        new("enforce-whitelist","Players","Apply the whitelist right away","Players who are taken off the whitelist have to leave.",On),
        new("online-mode","Players","Check Minecraft accounts","Off lets anyone join under any name. Leave it on unless a proxy does this.",On),
        new("enforce-secure-profile","Players","Require signed chat keys","Only players with a key from Mojang can join.",On),
        new("prevent-proxy-connections","Players","Refuse proxies and VPNs","",On),
        new("player-idle-timeout","Players","Remove idle players","Minutes. 0 never does.",Num,0),
        new("op-permission-level","Players","Rights of operators","4 allows everything, also stopping the server.",Num,0,4),
        new("allow-flight","Players","Allow flight in survival","Many modpacks need this. Otherwise flying players are removed.",On),
        new("spawn-protection","Players","Protected area around the spawn","Blocks in each direction that only operators can change. 0 turns it off.",Num,0),
        new("hide-online-players","Players","Hide the player names","The server list then shows only the number.",On),
        new("chat-spam-threshold-seconds","Players","Limit for chat spam","0 turns it off.",Num,0),
        new("command-spam-threshold-seconds","Players","Limit for command spam","0 turns it off.",Num,0),
        new("enable-code-of-conduct","Players","Show a code of conduct","From the codeofconduct folder.",On),
        new("level-name","World","World folder","Another name opens another world, or makes a new one. The old world stays in its folder."),
        new("level-seed","World","Seed","Only for a new world. Empty means random."),
        new("level-type","World","World type","Only for a new world, such as minecraft:normal or minecraft:flat."),
        new("generator-settings","World","World generator settings","Only for a new world."),
        new("generate-structures","World","Villages and other structures","In parts of the world that are new.",On),
        new("max-world-size","World","World border","Blocks from the middle.",Num,1,29999984),
        new("spawn-animals","World","Animals","",On),
        new("spawn-monsters","World","Monsters","",On),
        new("spawn-npcs","World","Villagers","",On),
        new("allow-nether","World","Nether","",On),
        new("enable-command-block","World","Command blocks","",On),
        new("initial-enabled-packs","World","Data packs for a new world",""),
        new("initial-disabled-packs","World","Data packs left out of a new world",""),
        new("function-permission-level","World","Rights of functions","",Num,1,4),
        new("view-distance","Speed and distance","View distance","Chunks that players see. Less makes the server faster.",Num,3,32),
        new("simulation-distance","Speed and distance","Simulation distance","Chunks around players where things move and grow.",Num,3,32),
        new("entity-broadcast-range-percentage","Speed and distance","Range of creatures","Percent of the usual distance at which they show.",Num,10,1000),
        new("max-tick-time","Speed and distance","Stop the server when it hangs","Milliseconds for one step. -1 never does, which many modpacks advise.",Num,-1,long.MaxValue),
        new("sync-chunk-writes","Speed and distance","Write the world safely","Off is faster, but a crash can then damage the world.",On),
        new("region-file-compression","Speed and distance","World compression","",One,Choices:["deflate","lz4","none"]),
        new("max-chained-neighbor-updates","Speed and distance","Limit for chained block updates","Negative removes the limit.",Num),
        new("use-native-transport","Speed and distance","Faster network on Linux","",On),
        new("network-compression-threshold","Speed and distance","Compress packets from this size","Bytes. -1 turns it off.",Num,-1),
        new("resource-pack","Resource pack","Address of the pack","A direct download link."),
        new("resource-pack-sha1","Resource pack","SHA-1 of the pack",""),
        new("resource-pack-id","Resource pack","ID of the pack",""),
        new("resource-pack-prompt","Resource pack","Message with the pack",""),
        new("require-resource-pack","Resource pack","Players must accept it","",On),
        new("server-ip","Network","Listen only on this address","Leave it empty unless you know that you need it."),
        new("enable-status","Network","Show in the server list","Lantern also reads the number of players this way.",On),
        new("enable-legacy-status","Network","Answer very old versions","",On),
        new("accepts-transfers","Network","Accept players from other servers","",On),
        new("rate-limit","Network","Packets before a player is removed","0 turns it off.",Num,0),
        new("log-ips","Network","Write player addresses to the log","",On),
        new("enable-query","Network","Query","Lets tools ask for details, over UDP.",On),
        new("query.port","Network","Query port","",Num,1,65534),
        new("enable-rcon","Remote administration","Remote console (RCON)","Not encrypted. Lantern does not need it.",On),
        new("rcon.port","Remote administration","RCON port","",Num,1,65534),
        new("rcon.password","Remote administration","RCON password","",Hide),
        new("broadcast-rcon-to-ops","Remote administration","Show RCON commands to operators","",On),
        new("broadcast-console-to-ops","Remote administration","Show console commands to operators","",On),
        new("management-server-enabled","Remote administration","Management server","",On),
        new("management-server-host","Remote administration","Management address",""),
        new("management-server-port","Remote administration","Management port","0 picks a free one.",Num,0,65535),
        new("management-server-secret","Remote administration","Management secret","",Hide),
        new("management-server-allowed-origins","Remote administration","Management: allowed origins",""),
        new("management-server-tls-enabled","Remote administration","Management: encryption","",On),
        new("management-server-tls-keystore","Remote administration","Management: key store file",""),
        new("management-server-tls-keystore-password","Remote administration","Management: key store password","",Hide),
        new("enable-jmx-monitoring","Remote administration","JMX monitoring","",On)];
    // An entry that Lantern does not know, such as one of a mod, shows under its own name.
    internal static GameOption About(string key,string value)=>Known.FirstOrDefault(k=>k.Key==key) is {} known?
        // Older versions use numbers or other words. Those stay as text.
        known.Kind==OptionKind.Switch&&value is not ("true" or "false")||known.Kind==OptionKind.Choice&&!known.Choices!.Contains(value)||known.Kind==OptionKind.Number&&!long.TryParse(value,out _)?known with{Kind=OptionKind.Text}:known:
        new(key,Groups[^1],key,"",Regex.IsMatch(key,"password|secret|token|api.?key",RegexOptions.IgnoreCase)?OptionKind.Secret:value is "true" or "false"?OptionKind.Switch:OptionKind.Text);
    // What is wrong with a new value. Null when it is fine.
    internal static string? Wrong(GameOption o,string value)
    {
        if(o.Kind==OptionKind.Number)
        {
            if(!long.TryParse(value,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out long n))return $"{o.Name}: enter a whole number.";
            if(n<o.Least||n>o.Most)return $"{o.Name}: "+(o.Most>=int.MaxValue?$"enter {o.Least} or more.":$"enter a number from {o.Least} to {o.Most}.");
        }
        if(o.Key=="level-name"&&(value.Trim()==""||value.Contains("..")||value.StartsWith('/')))return $"{o.Name}: enter a folder name.";
        return null;
    }
}

// ---------------------------------------------------------------- ufw

internal enum WallState{Unasked,NotRoot,Missing,Off,On,Failed}
internal enum WallView{Unknown,Open,Partly,Shut,Refused}
// One rule for what comes in. Udp is null when it counts for both.
internal sealed record WallRule(bool Allow,int First,int Last,bool? Udp,string From);
internal sealed record GameNeed(int Port,bool Udp){internal string Said=>Port+(Udp?"/udp":"/tcp");}
internal sealed partial record GameWall(WallState State,bool OpenByDefault,WallRule[] Rules)
{
    internal static readonly GameWall Unasked=new(WallState.Unasked,false,[]);
    // Only root may ask. Both commands leave the firewall as it is.
    internal static string ReadCommand(string token)=>"export LC_ALL=C; PATH=$PATH:/usr/sbin:/sbin; t="+GameProbe.Quote(token)+"""
        ; if [ "$(id -u)" != 0 ]; then echo "$t notroot"; elif ! command -v ufw >/dev/null 2>&1; then echo "$t missing"
        else echo "$t status"; timeout 15 ufw status verbose 2>&1; fi
        """.Replace("\r","");
    // Exactly what Lantern shows before it runs.
    internal static string Rule(GameNeed n)=>$"ufw allow {n.Port}/{(n.Udp?"udp":"tcp")}";
    // Adds rules only while ufw is on. It never turns ufw on, and it changes no other rule.
    internal static string OpenCommand(IEnumerable<GameNeed> needs)=>"export LC_ALL=C; PATH=$PATH:/usr/sbin:/sbin; ufw status | grep -q '^Status: active' || exit 3\n"+string.Join(" && ",needs.Select(n=>Rule(n)+" 2>&1"));

    [GeneratedRegex(@"^(.+?)\s{2,}(ALLOW|DENY|REJECT|LIMIT)(?: (IN|OUT|FWD))?\s{2,}(.+?)\s*(?:\s#.*)?$")] private static partial Regex Line();
    [GeneratedRegex(@"^([\d:,]+)(?:/(tcp|udp))?(?: \([^)]*\))?$")] private static partial Regex Target();
    internal static GameWall Parse(string output,string token)
    {
        int at=output.IndexOf(token+" ",StringComparison.Ordinal);
        if(at<0)return new(WallState.Failed,false,[]);
        var lines=output[(at+token.Length+1)..].Split('\n').Select(l=>l.TrimEnd()).ToArray();
        if(lines[0]=="notroot")return new(WallState.NotRoot,false,[]);
        if(lines[0]=="missing")return new(WallState.Missing,true,[]);
        if(lines.Contains("Status: inactive"))return new(WallState.Off,true,[]);
        if(!lines.Contains("Status: active"))return new(WallState.Failed,false,[]);
        bool open=lines.Any(l=>l.StartsWith("Default: allow (incoming)"));
        var rules=new List<WallRule>();
        foreach(string l in lines)
        {
            if(Line().Match(l) is not {Success:true} m||m.Groups[3].Value is "OUT" or "FWD"||m.Groups[1].Value.Contains("(v6)"))continue;
            string to=m.Groups[1].Value.Trim(),from=m.Groups[4].Value.Trim();
            bool allow=m.Groups[2].Value is "ALLOW" or "LIMIT";
            if(from=="Anywhere")from="";
            if(to=="Anywhere"){rules.Add(new(allow,1,65535,null,from));continue;}
            // Rules for one network card or one address of the server say nothing about the others.
            if(Target().Match(to) is not {Success:true} t)continue;
            bool? udp=t.Groups[2].Value switch{"udp"=>true,"tcp"=>false,_=>null};
            foreach(string part in t.Groups[1].Value.Split(','))
            {
                var ends=part.Split(':');
                if(int.TryParse(ends[0],out int first)&&int.TryParse(ends[^1],out int last))rules.Add(new(allow,first,last,udp,from));
            }
        }
        return new(WallState.On,open,[..rules]);
    }
    // The first rule that fits decides, as in ufw. From names who gets in when not everyone does.
    internal (WallView View,string From) See(GameNeed n)
    {
        if(State is WallState.Missing or WallState.Off)return (WallView.Open,"");
        if(State!=WallState.On)return (WallView.Unknown,"");
        var some=new List<string>();
        foreach(var r in Rules.Where(r=>n.Port>=r.First&&n.Port<=r.Last&&(r.Udp??n.Udp)==n.Udp))
        {
            if(r.From!=""){if(r.Allow)some.Add(r.From);continue;}
            return r.Allow?(WallView.Open,""):some.Count>0?(WallView.Partly,string.Join(", ",some)):(WallView.Refused,"");
        }
        return OpenByDefault?(WallView.Open,""):some.Count>0?(WallView.Partly,string.Join(", ",some.Distinct())):(WallView.Shut,"");
    }
    internal bool HasRule(GameNeed n)=>State==WallState.On&&Rules.Any(r=>r is {Allow:true}&&r.First==n.Port&&r.Last==n.Port&&(r.Udp??n.Udp)==n.Udp);
    // The worst of all the ports that a server needs.
    internal WallView All(GameNeed[] needs)=>needs.Length==0?WallView.Unknown:needs.Select(n=>See(n).View).Aggregate((a,b)=>a==WallView.Unknown||b==WallView.Unknown?WallView.Unknown:(WallView)Math.Max((int)a,(int)b));
    internal GameNeed[] Missing(GameNeed[] needs)=>[..needs.Where(n=>See(n).View is WallView.Shut or WallView.Partly)];
    internal string Said(GameNeed[] needs)
    {
        if(State==WallState.Unasked)return "";
        if(State==WallState.NotRoot)return "Firewall: cannot be checked, because only root may read ufw.";
        if(State==WallState.Failed)return "Firewall: ufw gave no clear answer.";
        if(State==WallState.Missing)return "Firewall: ufw is not installed, so it blocks nothing. Lantern does not check others.";
        if(State==WallState.Off)return "Firewall: ufw is off, so it blocks nothing.";
        if(needs.Length==0)return "Firewall: the ports are known once the game runs.";
        return "Firewall (ufw): "+string.Join(", ",needs.Select(n=>n.Said+See(n) switch{(WallView.Open,_)=>" is open",(WallView.Partly,var f)=>" is open only for "+f,(WallView.Refused,_)=>" is blocked by a rule",_=>" is closed"}))+".";
    }
    // Satisfactory needs its game port twice and a second one for messages. Of other games, only what they listen on is known.
    internal static GameNeed[] Needs(GameReading r)
    {
        if(r.Kind.Contains("Minecraft"))return r.Port>0?[new(r.Port,false)]:[];
        var heard=(r.Heard??[]).Where(h=>h.Port<32768).Distinct();
        // The web interface of Palworld must not be open to others.
        if(r.Palworld)return [new(r.Port>0?r.Port:8211,true)];
        if(r.Valheim){int first=r.Port>0?r.Port:2456;return [new(first,true),new(first+1,true)];}
        if(!r.Satisfactory)return [..heard.OrderBy(n=>n.Port)];
        int port=r.Port>0?r.Port:7777;
        var tcp=heard.Where(h=>!h.Udp&&h.Port!=port).ToArray();
        return [new(port,false),new(port,true),..tcp.Length>0?tcp:[new(8888,false)]];
    }
}
