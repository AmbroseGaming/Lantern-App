using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Lantern;

// The backups of one folder. Owner is the entry in the list that they belong to, or empty when its server is gone.
internal sealed record GameBackupPlace(string Place,int Count,long Size,DateTime Last,string Owner);
internal sealed record GameBackup(string File,DateTime At,string Version,long Size);
// Free and Need are bytes. Need is what the world takes now, before it is packed.
internal sealed record GameBackupList(string Folder,GameBackup[] Backups,long Free,long Need,bool Running,bool Broken,string State);

// Copies of a world, kept on the game server itself and outside the folder of the game.
// The work goes on there when the connection breaks off. Lantern only starts it and reads how it went.
// Every rm names its folder as ${name:?}, so that the shell stops instead of deleting when a name is empty.
internal static partial class GameBackups
{
    internal const int Usual=5,Most=100;
    // The mark by which the running script is known, so that another program with its old number is not taken for it.
    const string Mark="lantern-backup";
    static string Quote(string text)=>GameProbe.Quote(text);
    // The folder name and a bit of its whole path, because two servers can have folders of the same name.
    internal static string Place(GameServer s)
    {
        string name=Regex.Replace(s.Folder[(s.Folder.LastIndexOf('/')+1)..],"[^A-Za-z0-9._-]","_").TrimStart('.','-');
        return (name.Length>40?name[..40]:name)+"-"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s.Folder)))[..6].ToLowerInvariant();
    }
    internal static string Folder(GameServer s)=>"\"${HOME:?}\"/game-backups/"+Place(s);
    // Prints "backup" while one runs. It is part of the look at every server.
    internal static string RunningTest(GameServer s)=>$"p=$(cut -d' ' -f1 {Folder(s)}/.running 2>/dev/null); [ -n \"$p\" ] && tr '\\0' ' ' < \"/proc/$p/cmdline\" 2>/dev/null | grep -q {Mark} && echo backup";

    // Why it cannot be done now. Null when it can.
    internal static string? NoBackup(GameReading r)=>
        r.Backup?"A backup, restore or update is running.":
        r.Server.Folder==""?"Lantern does not know its folder.":
        !r.Satisfactory&&!r.Kind.Contains("Minecraft")&&r.World==""?r.Valheim?"This server keeps its world outside its folder, so Lantern does not know where.":"Lantern does not know where this game keeps its world.":
        r.State==GameState.Missing?"Its folder is gone.":r.State==GameState.Unknown?r.Note==""?"Lantern cannot tell whether it runs.":r.Note:
        !r.Running&&r.Rival!=""&&!r.Satisfactory?$"{r.Rival} runs with the same world. Make the backup there.":
        r.Satisfactory||!r.Running?null:
        // Nothing tells these games to hold their saving.
        r.World!=""?"Stop the server first. Lantern cannot pause the saving of this game.":
        r.State==GameState.Starting?"It is still starting. Wait until it is on.":
        r.Screen==""?"It runs without a screen that this account can open, so Lantern cannot pause its saving. Stop it first.":null;
    internal static string? NoRestore(GameReading r)=>r.Running?"Stop the server first.":r.Rival!=""?$"Stop {r.Rival} first. It uses the same {(r.Satisfactory?"saves":"world")}.":r.State==GameState.Idle?"Its screen is still open. Close it first.":NoBackup(r);
    // The world must be a folder of the server. Null when Lantern should stay away from it.
    internal static string? World(string? level)
    {
        level=(level??"world").Trim().TrimEnd('/');
        if(level.StartsWith("./"))level=level[2..];
        return level==""||level.StartsWith('/')||level.StartsWith('-')||level.Split('/').Any(p=>p is "" or "." or "..")||level.Any(char.IsControl)?null:level;
    }

    // What both scripts share. b is the folder that holds the world, w the world itself.
    static string Opening(GameServer s,string world,string user,DateTime now)=>
        $"dir={Folder(s)}; w={Quote(world)}; stamp={now:yyyyMMdd-HHmmss}\n"+(user==""?$"b={Quote(s.Folder)}\n":$"b=$(getent passwd {Quote(user)} | cut -d: -f6)/.config/Epic/FactoryGame/Saved\n")+GameControl.Typing+"\n"+"""
        umask 077; export LC_ALL=C; state="$dir/.state"; part=; tmp=; off=; mine=
        tell(){ printf '%s\n' "$1" > "$state.new" && mv -f "$state.new" "$state"; }
        finish(){
          [ -n "$off" ] && type_ '\025\025save-on\r'
          [ -n "$part" ] && rm -f "${dir:?}/${part:?}" "${dir:?}/.list"
          [ -n "$tmp" ] && rm -rf "${b:?}/.lantern-restore-${stamp:?}"
          [ -n "$mine" ] && rm -f "${dir:?}/.running"
        }
        fail(){ tell "failed $1"; exit 1; }
        trap finish EXIT; trap 'fail "It was interrupted."' HUP INT TERM
        ( set -C; echo "$$ $screen" > "$dir/.running" ) 2>/dev/null || exit 1
        mine=1
        cd "$b" 2>/dev/null || fail "The folder of the game cannot be opened."

        """.Replace("\r","");

    // Pauses the saving of a running Minecraft server, packs the world, opens the pack again and only then removes old ones.
    static string BackupScript(GameServer s,string world,string screen,string user,string version,int keep,DateTime now)=>
        $"screen={Quote(screen)}; keep={Math.Clamp(keep,1,Most)}; name={now:yyyyMMdd-HHmmss}{Tag(version)}.tar.gz\n"+Opening(s,world,user,now)+"""
        [ -d "$w" ] || fail "There is no world yet."
        if [ -L "$w" ]; then fail "The world is a link to another folder. Lantern does not back that up."; fi
        set -- "$w"; for more in "${w}_nether" "${w}_the_end"; do [ -d "$more" ] && [ ! -L "$more" ] && set -- "$@" "$more"; done
        tell "running Checking the free space"
        need=$(du -skc -- "$@" 2>/dev/null | tail -n 1 | cut -f1); free=$(df -Pk "$dir" | awk 'NR==2{print $4}')
        [ "$free" -gt $((need+need/10+524288)) ] || fail "There is not enough free space on the disk."
        if [ -n "$screen" ]; then
          log=logs/latest.log; [ -r "$log" ] || fail "The log of the server cannot be read, so Lantern cannot tell when the world is saved. Stop the server first."
          tell "running Saving the world"
          at=$(wc -c < "$log"); off=1; type_ '\025\025save-off\r' && type_ '\025\025save-all flush\r' || fail "The console did not take the command."
          i=0; until tail -c +$((at+1)) "$log" | grep -qE 'Saved the (game|world)'; do i=$((i+1)); [ $i -lt 240 ] || fail "The server did not say that it has saved the world. Stop it first."; sleep 0.5; done
        fi
        tell "running Packing the world"
        part=".$name.part"; ok=
        for try in 1 2 3; do
          if nice -n 10 tar --exclude=session.lock -czf "$dir/$part" -- "$@" 2>/dev/null; then ok=1; break; fi
          sleep 3
        done
        [ -n "$ok" ] || fail "The world changed while it was packed, or could not be read. Try again, or stop the server first."
        if [ -n "$off" ]; then type_ '\025\025save-on\r'; off=; fi
        tell "running Checking the backup"
        tar -tzf "$dir/$part" > "$dir/.list" 2>/dev/null || fail "The backup could not be read back."
        grep -qE '/level\.dat$|\.sav$|\.db2?$' "$dir/.list" || fail "The backup holds no world."
        sync "$dir/$part" 2>/dev/null; mv "$dir/$part" "$dir/$name" || fail "The backup could not be put in its place."
        ls "$dir" | grep -E '^[0-9]{8}-[0-9]{6}(_[A-Za-z0-9.-]+)?\.tar\.gz$' | sort -r | tail -n +$((keep+1)) | while IFS= read -r old; do rm -f -- "${dir:?}/${old:?}"; done
        tell "done $name"
        """.Replace("\r","");
    // Unpacks beside the world first. The world of now is moved aside, never deleted.
    static string RestoreScript(GameServer s,string world,string user,string file,DateTime now)=>$"screen=; file={Quote(file)}\n"+Opening(s,world,user,now)+"""
        tell "running Checking the backup"
        part=.none; tar -tzf "$dir/$file" > "$dir/.list" 2>/dev/null || fail "The backup could not be read."
        grep -qE '^/|(^|/)\.\.(/|$)' "$dir/.list" && fail "The backup has names that do not belong there."
        W="$w" awk 'BEGIN{w=ENVIRON["W"]} { if (index($0,w"/")!=1 && index($0,w"_nether/")!=1 && index($0,w"_the_end/")!=1) bad=1; else if (index($0,w"/")==1) good=1 } END { exit !(good && !bad) }' "$dir/.list" || fail "The backup is of another world than the one in the settings of the server."
        [ -L "$w" ] && fail "The world is a link to another folder. Lantern leaves it alone."
        need=$(tar -tvzf "$dir/$file" 2>/dev/null | awk '{n+=$3} END {printf "%d", n/1024}'); free=$(df -Pk . | awk 'NR==2{print $4}')
        [ "$free" -gt $((need+need/10+524288)) ] || fail "There is not enough free space on the disk."
        tell "running Unpacking the backup"
        new=".lantern-restore-$stamp"; mkdir "$new" || fail "The backup could not be unpacked. The world is as it was."
        tmp=1; tar -C "$new" -xpzf "$dir/$file" 2>/dev/null || fail "The backup could not be unpacked. The world is as it was."
        tell "running Putting the world in its place"
        aside=".before-restore-$stamp"
        back(){ for x in "$w" "${w}_nether" "${w}_the_end"; do [ -e "$x$aside" ] && { [ -e "$x" ] && mv "$x" "$new/undo-$(basename "$x")"; mv "$x$aside" "$x"; }; done; }
        for x in "$w" "${w}_nether" "${w}_the_end"; do
          if [ -e "$x" ]; then mv "$x" "$x$aside" || { back; fail "The world could not be moved aside. It is as it was."; }; fi
          if [ -e "$new/$x" ]; then mv "$new/$x" "$x" || { back; fail "The backup could not be put in its place. The world is as it was."; }; fi
        done
        tell "done $w$aside"
        """.Replace("\r","");
    static string Tag(string version)=>Regex.Replace(version,"[^A-Za-z0-9.-]","") is {Length:>0} v?"_"+(v.Length>30?v[..30]:v):"";

    internal static string Launch(string token,GameServer s,string script)=>"export LC_ALL=C; t="+Quote(token)+"\n("+RecoverCommand(s)+$") >/dev/null 2>&1; dir={Folder(s)}\n"+"""
        umask 077; mkdir -p "$dir" || { echo "$t failed"; exit; }

        """.Replace("\r","")+$"if [ \"$({RunningTest(s)})\" = backup ]; then echo \"$t busy\"; exit; fi\n"+
        $"echo 'running Starting' > \"$dir/.state\"\nsetsid sh -c {Quote(script)} {Mark} >/dev/null 2>&1 </dev/null &\n"+
        // Until it has left its number, a look would take it for one that was cut off.
        "i=0; while [ $i -lt 30 ] && [ ! -e \"$dir/.running\" ] && grep -q '^running Starting' \"$dir/.state\"; do i=$((i+1)); sleep 0.1; done; echo \"$t begun\"";
    internal static string BackupCommand(string token,GameServer s,string world,string screen,string user,string version,int keep,DateTime now)=>Launch(token,s,BackupScript(s,world,screen,user,version,keep,now));
    internal static string RestoreCommand(string token,GameServer s,string world,string user,GameBackup backup,DateTime now)=>Launch(token,s,RestoreScript(s,world,user,backup.File,now));
    internal static void Begun(string output,string token)
    {
        if(output.Contains(token+" begun"))return;
        throw new InvalidDataException(output.Contains(token+" busy")?"A backup, restore or update is running already.":"The folder for backups could not be made.");
    }
    // After a crash of the system or a kill, the saving of a running server could still be paused.
    internal static string RecoverCommand(GameServer s)=>$"dir={Folder(s)}; [ \"$({RunningTest(s)})\" = backup ] && exit; [ -f \"$dir/.running\" ] || exit; s=$(cut -d' ' -f2 \"$dir/.running\"); "+
        GameControl.Typing+"; screen=$s; [ -n \"$s\" ] && type_ '\\025\\025save-on\\r' >/dev/null; rm -f \"${dir:?}\"/.*.part \"${dir:?}/.running\"; echo recovered";

    internal static string ListCommand(string token,GameServer s,string world,string user)=>"export LC_ALL=C; t="+Quote(token)+$"; dir={Folder(s)}; w={Quote(world)}\n"+(user==""?$"b={Quote(s.Folder)}\n":$"b=$(getent passwd {Quote(user)} | cut -d: -f6)/.config/Epic/FactoryGame/Saved\n")+
        // Asked before the rest. When it is over by then, what follows is its last word.
        $"[ \"$({RunningTest(s)})\" = backup ] && echo \"$t running\"\n"+"""
        echo "$t folder $dir"
        d="$dir"; while [ ! -d "$d" ]; do d=${d%/*}; [ -n "$d" ] || d=/; done
        echo "$t free $(df -Pk "$d" | awk 'NR==2{print $4}')"
        echo "$t need $(cd "$b" 2>/dev/null && timeout 15 du -skc -- "$w" "${w}_nether" "${w}_the_end" 2>/dev/null | tail -n 1 | cut -f1)"
        [ -f "$dir/.running" ] && echo "$t marker"
        echo "$t state $(head -c 400 "$dir/.state" 2>/dev/null)"
        for f in "$dir"/*.tar.gz; do [ -f "$f" ] && echo "$t file $(stat -c %s "$f") ${f##*/}"; done

        """.Replace("\r","");
    // How far a backup, a restore or an update is, without looking at anything else.
    internal static string StateCommand(string token,GameServer s)=>$"t={Quote(token)}; r=$({RunningTest(s)}); echo \"$t state $(head -c 400 {Folder(s)}/.state 2>/dev/null | head -n 1)\"; [ \"$r\" = backup ] && echo \"$t running\"; true";
    internal static (bool Running,string Said) State(string output,string token)
    {
        string? said=output.Split('\n').FirstOrDefault(l=>l.StartsWith(token+" state "))?[(token.Length+7)..].Trim();
        return (output.Contains(token+" running"),said??throw new InvalidDataException("The server did not say how far it is."));
    }
    [GeneratedRegex(@"^(\d{8}-\d{6})(?:_([A-Za-z0-9.-]+))?\.tar\.gz$")] private static partial Regex Named();
    // Every folder with backups, also of servers that are deleted.
    internal static string EveryCommand(string token)=>"export LC_ALL=C; t="+Quote(token)+"""

        cd "${HOME:?}/game-backups" 2>/dev/null || exit 0
        for d in */; do d=${d%/}; [ -L "$d" ] && continue; for f in "$d"/*.tar.gz; do [ -f "$f" ] && echo "$t file $(stat -c %s "$f") $d/${f##*/}"; done; done
        true
        """.Replace("\r","");
    internal static GameBackupPlace[] Every(string output,string token,IEnumerable<GameServer> known)
    {
        var owners=known.GroupBy(Place).ToDictionary(g=>g.Key,g=>string.Join(" and ",g.Select(s=>s.Name)));
        return [..output.Split('\n').Where(l=>l.StartsWith(token+" file ")).Select(l=>l[(token.Length+6)..].TrimEnd('\r').Split(' ',2)).Where(p=>p.Length==2&&long.TryParse(p[0],out _))
            .Select(p=>(Size:long.Parse(p[0]),Path:p[1].Split('/'))).Where(f=>f.Path.Length==2&&Placed().IsMatch(f.Path[0])&&When(f.Path[1])!=null)
            .GroupBy(f=>f.Path[0]).Select(g=>new GameBackupPlace(g.Key,g.Count(),g.Sum(f=>f.Size),g.Max(f=>When(f.Path[1])!.Value),owners.GetValueOrDefault(g.Key,""))).OrderByDescending(p=>p.Last)];
    }
    [GeneratedRegex("^[A-Za-z0-9._-]*-[0-9a-f]{6}$")] private static partial Regex Placed();
    // Deletes the backups in one of these folders, and the folder when nothing else is in it. Says how many are left.
    internal static string ForgetCommand(string token,string place)
    {
        if(!Placed().IsMatch(place))throw new InvalidDataException("That is not a folder of backups.");
        return "export LC_ALL=C; t="+Quote(token)+$"; dir=\"${{HOME:?}}\"/game-backups/{Quote(place)}\n"+"""
            [ -d "$dir" ] && [ ! -L "$dir" ] || { echo "$t left 0"; exit; }
            p=$(cut -d' ' -f1 "$dir/.running" 2>/dev/null); [ -n "$p" ] && tr '\0' ' ' < "/proc/$p/cmdline" 2>/dev/null | grep -q lantern-backup && { echo "$t busy"; exit; }
            n=0; for f in "$dir"/*.tar.gz; do case "${f##*/}" in [0-9][0-9][0-9][0-9][0-9][0-9][0-9][0-9]-[0-9][0-9][0-9][0-9][0-9][0-9]*) rm -f -- "${f:?}"; [ -e "$f" ] && n=$((n+1));; esac; done
            [ $n -gt 0 ] || rm -f "${dir:?}/.state" "${dir:?}/.list" "${dir:?}/.running"
            rmdir "$dir" 2>/dev/null; rmdir "${HOME:?}/game-backups" 2>/dev/null; echo "$t left $n"
            """.Replace("\r","");
    }
    internal static void Forgotten(string output,string token)
    {
        if(output.Contains(token+" left 0"))return;
        throw new InvalidDataException(output.Contains(token+" busy")?"A backup, restore or update is running there.":"Not all of these backups could be deleted.");
    }
    // When a backup was made, from its name. Null for any other file.
    internal static DateTime? When(string file)=>Named().Match(file) is {Success:true} m&&DateTime.TryParseExact(m.Groups[1].Value,"yyyyMMdd-HHmmss",CultureInfo.InvariantCulture,DateTimeStyles.None,out var at)?at:null;
    internal static GameBackupList List(string output,string token)
    {
        string folder="",state="";long free=0,need=0;bool running=false,marker=false;
        var found=new List<GameBackup>();
        foreach(string line in output.Split('\n'))
        {
            if(!line.StartsWith(token+" "))continue;
            var part=line[(token.Length+1)..].TrimEnd('\r').Split(' ',2);
            string rest=part.Length>1?part[1]:"";
            switch(part[0])
            {
                case "folder":folder=rest;break;
                case "free":free=long.TryParse(rest,out long f)?f*1024:0;break;
                case "need":need=long.TryParse(rest,out long n)?n*1024:0;break;
                case "state":state=rest;break;
                case "marker":marker=true;break;
                case "running":running=true;break;
                case "file":
                    var file=rest.Split(' ',2);
                    if(file.Length==2&&long.TryParse(file[0],out long size)&&When(file[1]) is {} at)found.Add(new(file[1],at,Named().Match(file[1]).Groups[2].Value,size));
                    break;
            }
        }
        if(folder=="")throw new InvalidDataException("The server did not say which backups it has.");
        // A script that ended without a word was killed.
        bool broken=!running&&(marker||state.StartsWith("running "));
        return new(folder,[..found.OrderByDescending(f=>f.At)],free,need,running,broken,state);
    }
}
