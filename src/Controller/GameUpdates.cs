using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lantern;

// What is installed in the folder of a server. Owner is the account that the folder belongs to, and Me the one that is signed in.
// Run is the file that starts Java, and Java its main number, or 0 when that is not clear.
internal sealed record GameInstalled(string Real,string Me,string Owner,bool Mine,bool Halfway,string Jar,string Version,string Sha1,string Run,bool HasJava,int Java,
    int Pack,int PackVersion,string PackName,string PackSays,string Minecraft,string Memory,long Build,bool Library,string Tool,GameBefore? Before,bool Mixed=false,string Stuck="",bool ByRoot=false)
{
    // The account that the work runs as. Empty when that is the one that is signed in. It is the owner of the folder, except
    // where the start script runs the game as root: then files in there belong to root, and the owner could not move them.
    internal string As=>Me=="root"&&Owner!="root"&&!(Mixed&&ByRoot)?Owner:"";
}
// The files of before the last update. Backup is the world of that moment, or empty when there was none.
internal sealed record GameBefore(string Version,string Backup,string Next);
// One thing that a server can be updated to. Java is a path to write into the start file, or empty to leave that alone.
internal sealed record GameUpdate(string To,GameJar? Jar=null,GamePackVersion? Pack=null,SteamGame? Steam=null,string Java="",string Package="");

// Brings a server to a newer version. Minecraft and FTB packs are updated in a copy beside the running files, and only a finished copy
// takes their place. The world is not part of that copy: it is backed up before, and stays where it is.
// Everything in the folder of the game is done as the account that owns it. A cut connection does not matter.
// Every rm names its folder as ${name:?}, so that the shell stops instead of deleting when a name is empty.
internal static partial class GameUpdates
{
    static string Quote(string text)=>GameProbe.Quote(text);
    internal static SteamGame? Steam(GameReading r)=>r.Satisfactory?GameSteam.Satisfactory:r.Palworld?GameSteam.Palworld:r.Valheim?GameSteam.Valheim:null;
    // Whether this kind of server can be updated at all.
    internal static bool Offered(GameReading r)=>r.Server.Folder!=""&&r.State!=GameState.Missing&&(r.Kind.Contains("Minecraft")||Steam(r)!=null);
    // Why it cannot be done now. All are the entries in the list. Null when it can.
    internal static string? No(GameReading r,IEnumerable<GameReading> all)=>
        r.Backup?"A backup, restore or update is running.":
        r.Running?"It is running. Stop it first.":
        all.FirstOrDefault(o=>o.Server!=r.Server&&o.Running&&(r.Real!=""&&o.Real==r.Real||o.Server.Name==r.Rival)) is {} other?$"{other.Server.Name} runs with the same files or world. Stop it first.":
        r.State==GameState.Idle?"Its screen is still open. Open its console and type exit first.":
        r.State!=GameState.Off?r.Note==""?"Lantern cannot tell whether it runs.":r.Note:null;

    // Only reads. Programs and files that the owner of the folder could have changed are opened as that account.
    internal static string LookCommand(string token,GameReading r)=>$"export LC_ALL=C; t={Quote(token)}; f={Quote(r.Server.Folder)}; s={Quote(r.Server.Script)}; app={Steam(r)?.App??0}\n"+"""
        cd "$f" 2>/dev/null || exit 0
        real=$(pwd -P); me=$(id -un); owner=$(stat -c %U .)
        echo "$t real $real"; echo "$t me $me"; echo "$t owner $owner"; [ -w . ] && echo "$t mine"; [ -e .lantern-swap ] && echo "$t halfway"
        as=; [ "$me" != root ] || [ "$owner" = root ] || as="runuser -u $owner --"
        # Files of another account, and the first folder that the owner could not move because of that.
        [ -n "$(find . \( -name .lantern-new -o -name .lantern-undone \) -prune -o ! -user "$owner" -print -quit 2>/dev/null)" ] && echo "$t mixed"
        for d in */ .[!.]*/ .lantern-before/*/; do
          d=${d%/}; [ -d "$d" ] && [ ! -L "$d" ] || continue
          case "$d" in .lantern-before|.lantern-new|.lantern-undone|logs|crash-reports|backups|simplebackups|*_nether|*_the_end) continue;; esac
          [ -e "$d/level.dat" ] || [ "$(stat -c %U "$d")" = "$owner" ] || { echo "$t stuck $(stat -c %U "$d") $d"; break; }
        done
        [ "$me" = root ] && [ -f "$s" ] && ! grep -qE 'runuser|sudo|setpriv|RUN_USER|(^|[^a-z])su ' "$s" && echo "$t byroot"
        [ -f .lantern-before/.lantern-about ] && echo "$t before $(head -n 1 .lantern-before/.lantern-about | head -c 300)"
        if [ "$app" != 0 ]; then
          home=$(getent passwd "$owner" | cut -d: -f6); m="steamapps/appmanifest_$app.acf"
          if [ ! -f "$m" ]; then case "$real" in "$home"/*/steamapps/common/*) m="../../appmanifest_$app.acf"; [ -f "$m" ] && echo "$t library";; esac; fi
          echo "$t build $(sed -n 's/^[[:space:]]*"buildid"[[:space:]]*"\([0-9]*\)".*/\1/p' "$m" 2>/dev/null | head -n 1)"
          for c in "$home/steamcmd/steamcmd.sh" "$home/Steam/steamcmd.sh" "$home/steamcmd.sh" /usr/games/steamcmd; do [ -x "$c" ] && { echo "$t tool $c"; break; }; done
          exit 0
        fi
        [ -f .manifest.json ] && echo "$t pack $(head -c 3000 .manifest.json | tr '\n\r\t' '   ')"
        jar=server.jar
        for r in run.sh start.sh "$s"; do
          [ -f "$r" ] && [ -r "$r" ] || continue
          l=$(grep -aE '^[^#]*[[:space:]]-jar[[:space:]]' "$r" | head -n 1 | head -c 2000); [ -n "$l" ] || continue
          echo "$t run $r"; jar=$(printf '%s' "$l" | sed -E "s/.*[[:space:]]-jar[[:space:]]+[\"']?([^\"'[:space:]]+).*/\1/"); jar=${jar#./}
          java=$(printf '%s' "$l" | sed -nE "s/^(.*[[:space:]\"'])?([^[:space:]\"']*java)[\"']?[[:space:]].*/\2/p")
          if [ -n "$java" ]; then
            echo "$t java"
            v=$($as timeout 10 "$java" -version 2>&1 </dev/null | sed -n 's/.*version "\([0-9._]*\).*/\1/p' | head -n 1); case "$v" in 1.*) v=${v#1.};; esac
            echo "$t major ${v%%[._]*}"
          fi
          break
        done
        echo "$t jar $jar"
        m=$(grep -haoE '^[^#]*-Xmx[0-9]+[kKmMgG]' user_jvm_args.txt 2>/dev/null | tail -n 1); [ -n "$m" ] || m=$(grep -haoE '^[^#]*-Xmx[0-9]+[kKmMgG]' run.sh start.sh 2>/dev/null | tail -n 1); echo "$t memory ${m##*-Xmx}"
        case "$jar" in */*) exit 0;; esac; [ -f "$jar" ] || exit 0
        echo "$t sha $(sha1sum "$jar" | cut -d' ' -f1)"
        v=; if command -v python3 >/dev/null 2>&1; then v=$($as python3 -I -c 'import zipfile,json,sys; print(json.loads(zipfile.ZipFile(sys.argv[1]).read("version.json"))["id"])' "$jar" 2>/dev/null </dev/null)
        elif command -v unzip >/dev/null 2>&1; then v=$($as unzip -p "$jar" version.json 2>/dev/null </dev/null | sed -n 's/^[[:space:]]*"id"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p' | head -n 1); fi
        # Before 1.14 only the log of the last start says it, or Lantern after an update.
        [ -n "$v" ] || [ ! -f .lantern-version ] || [ logs/latest.log -nt .lantern-version ] || v=$(head -c 40 .lantern-version)
        [ -n "$v" ] || v=$(grep -ao 'Starting minecraft server version [A-Za-z0-9.-]*' logs/latest.log 2>/dev/null | tail -n 1 | sed 's/.* //')
        echo "$t version ${v%% *}"
        """.Replace("\r","");
    [GeneratedRegex("\"(id|versionId)\"\\s*:\\s*(\\d+)")] private static partial Regex Numbers();
    [GeneratedRegex("\"(name|versionName|mcVersion)\"\\s*:\\s*\"([^\"\\\\]*)\"")] private static partial Regex Names();
    static string Plain(string t)=>new([..t.Where(c=>!char.IsControl(c)&&c is not ('"' or '\'' or '\\' or '$' or '`' or '|')).Take(60)]);
    // The name and the release from the first part of .manifest.json. The list of files follows, and has names and numbers of its own.
    static string Top(string about)=>about.IndexOf("\"files\"",StringComparison.Ordinal) is >=0 and var files?about[..files]:about;
    static string Named(string about,string name)=>Plain(Names().Matches(Top(about)).FirstOrDefault(m=>m.Groups[1].Value==name)?.Groups[2].Value??"");
    internal static (string Name,string Release) Pack(string about)=>(Named(about,"name"),Named(about,"versionName"));
    internal static GameInstalled Installed(string output,string token)
    {
        var said=new Dictionary<string,string>();
        foreach(string line in output.Split('\n').Where(l=>l.StartsWith(token+" ")))
        {
            var part=line[(token.Length+1)..].TrimEnd('\r').Split(' ',2);
            said.TryAdd(part[0],part.Length>1?part[1].Trim():"");
        }
        string Get(string name)=>said.GetValueOrDefault(name,"");
        if(Get("real")==""||Get("owner")=="")throw new InvalidDataException("The folder of the server cannot be opened.");
        string about=Top(Get("pack"));
        int Number(string name)=>Numbers().Matches(about).FirstOrDefault(m=>m.Groups[1].Value==name) is {} m&&int.TryParse(m.Groups[2].Value,out int n)?n:0;
        string Name(string name)=>Named(about,name);
        GameBefore? before=Get("before").Split('|') is [var was,var backup,var next]?new(Plain(was),GameBackups.When(backup)==null?"":backup,Plain(next)):null;
        return new(Get("real"),Get("me"),Get("owner"),said.ContainsKey("mine"),said.ContainsKey("halfway"),Get("jar"),Plain(Get("version")),Get("sha"),Get("run"),said.ContainsKey("java"),int.TryParse(Get("major"),out int major)?major:0,
            Number("id"),Number("versionId"),Name("name"),Name("versionName"),Name("mcVersion"),Regex.IsMatch(Get("memory"),"^[0-9]{1,7}[kKmMgG]$")?Get("memory"):"",long.TryParse(Get("build"),out long build)?build:0,said.ContainsKey("library"),Get("tool"),before,said.ContainsKey("mixed"),Get("stuck"),said.ContainsKey("byroot"));
    }
    // Why Lantern keeps away from this server, whatever the version. Null when it does not.
    internal static string? Unfit(GameReading r,GameInstalled i)=>
        i.Me!="root"&&(i.Owner!=i.Me||!i.Mine)?$"Its folder belongs to {i.Owner}. Sign in as {i.Owner} or as root to update it.":
        i.Stuck!=""&&(i.As!=""||i.Me!="root")||i.Mixed&&i.Library&&i.As==""&&i.Owner!="root"?$"Not everything in its folder belongs to {i.Owner}{(i.Stuck.Split(' ',2) is [var whose,var what]?$", such as {what}, which belongs to {whose}":"")}. Nothing was changed. If the game should run as {i.Owner}, this gives everything to that account: chown -R {i.Owner}: {GameProbe.Quote(i.Real)}":
        Steam(r) is {} g?i.Build==0?$"Steam has no record of {g.Name} in this folder, so it did not come from SteamCMD. Update it the way it was installed.":i.Tool==""?$"SteamCMD was not found in the home folder of {i.Owner}. Update it the way it was installed.":null:
        i.Pack>0?i.PackVersion>0?null:"The pack does not say which version it is.":
        r.Kind=="Modded Minecraft"?"This server has mods that did not come from FTB's installer. Lantern updates only FTB's modpacks, because nobody else says which mods fit together.":
        i.Sha1==""?$"Lantern did not find {(i.Jar.Contains('/')||i.Jar==""?"its server file":i.Jar)} in the folder.":
        i.Version==""?"Lantern cannot tell which version of Minecraft it is. Start it once, so that its log says it.":null;
    internal const string Foreign="This is not the original server from Mojang. It may be Paper, Fabric or another one, and Lantern does not update those.";

    // What to do about Java. A start file outside the folder is only read. Problem is empty when it works.
    internal static (string Path,string Package,string Problem) Java(GameInstalled i,GameHost h,GameJar was,GameJar next)
    {
        bool inside=i.Run is "run.sh" or "start.sh";
        if(!inside&&GameInstall.Guard(next.Id).Flag!="")return ("","","This version needs Mojang's security fix in its start file, and Lantern cannot write that into "+(i.Run==""?"a file that it did not find":i.Run)+". Choose 1.18.1 or newer.");
        // Newer versions of Minecraft also run with a newer Java. Old ones do not.
        if(next.Java==was.Java||i.Java==next.Java||next.Java>=17&&i.Java>next.Java)return ("","","");
        if(GameInstall.No(h with{Free=long.MaxValue,Screen=true,Fetch=true},next) is {} no)return ("","",no);
        if(!inside||!i.HasJava)return ("","",$"Minecraft {next.Id} needs Java {next.Java}. {(i.Run==""?"Lantern did not find the file that starts Java":"Lantern cannot change the Java in "+i.Run)}, so change that there first.");
        var (path,package)=GameInstall.Java(h,next.Java);
        return (path,package,"");
    }

    // Asks Steam for the newest version, in the background because Steam can take its time.
    static string Asked(GameServer s)=>"\"${HOME:?}\"/.lantern-steam-"+GameBackups.Place(s);
    internal static string SteamCommand(string token,GameReading r,GameInstalled i)=>$"o={Asked(r.Server)}; rm -f \"${{o:?}}\" \"${{o:?}}.new\"\nsetsid sh -c {Quote($"o={Asked(r.Server)}; user={Quote(i.As)}; tool={Quote(i.Tool)}; app={Steam(r)!.App}\n"+"""
        umask 077; export LC_ALL=C; cd / || exit
        as=; home="$HOME"; if [ -n "$user" ]; then as="runuser -u $user --"; home=$(getent passwd "$user" | cut -d: -f6); fi
        timeout 120 $as env HOME="$home" "$tool" +login anonymous +app_info_update 1 +app_info_print "$app" +quit 2>/dev/null </dev/null | sed -n '/"branches"/,$p' | head -c 4000 > "$o.new"
        mv -f "$o.new" "$o"
        """.Replace("\r",""))} >/dev/null 2>&1 </dev/null &\necho {Quote(token)} begun";
    internal static string SteamAnswer(string token,GameServer s)=>$"o={Asked(s)}; [ -f \"$o\" ] && {{ cat \"$o\"; echo; echo {Quote(token)} end; rm -f \"${{o:?}}\"; }}; true";
    [GeneratedRegex("\"public\"\\s*\\{([^}]*)\\}")] private static partial Regex Public();
    // Null while Steam has not answered. Build 0 when its answer says nothing.
    internal static (long Build,DateTime At)? SteamNewest(string output,string token)
    {
        if(!output.Contains(token+" end"))return null;
        string about=Public().Match(output).Groups[1].Value;
        long Of(string name)=>long.TryParse(Regex.Match(about,$"\"{name}\"\\s*\"(\\d{{1,15}})\"").Groups[1].Value,out long n)?n:0;
        long at=Of("timeupdated");
        return (Of("buildid"),at is >0 and <20_000_000_000?DateTimeOffset.FromUnixTimeSeconds(at).LocalDateTime:default);
    }

    // What the scripts share. They run as the owner of the folder and write how far they are.
    static string Opening(GameServer s,string world)=>$"top={Quote(s.Folder)}; w={Quote(world.Split('/')[0])}\n"+"""
        export LC_ALL=C; umask 022; job=; as=; user=
        tell(){ printf '%s\n' "$1"; }
        cd "$top" && top=$(pwd -P) || { tell "failed The folder of the game cannot be opened."; exit 1; }
        fail(){
          [ -z "$job" ] || { kill "$job" 2>/dev/null; wait "$job"; }
          cd "${top:?}"; back; rm -rf "${top:?}/.lantern-new"; tell "failed $1"; exit 1
        }
        # Worlds, logs and backups of mods stay where they are.
        stays(){ case "$1" in "$w"|"$w"_nether|"$w"_the_end|"$w".before-restore-*|"$w"_nether.before-restore-*|"$w"_the_end.before-restore-*|backups|simplebackups|logs|crash-reports|.lantern-*) return 0;; esac; return 1; }
        each(){ for e in * .[!.]* ..?*; do if [ -e "$e" ] || [ -L "$e" ]; then stays "$e" || "$@" "./$e" || return 1; fi; done; }
        to(){ mv -- "$2" "$1/"; }
        # Undoes a change of places that did not get to its end. 1: the old files are on their way out. 2: the new ones are on their way in.
        back(){
          [ -e .lantern-swap ] || return 0
          if [ "$(cat .lantern-swap)" = 2 ]; then mkdir -p .lantern-new && each to .lantern-new && echo 1 > .lantern-swap || return 1; fi
          for e in .lantern-before/* .lantern-before/.[!.]* .lantern-before/..?*; do
            if [ -e "$e" ] || [ -L "$e" ]; then case "$e" in */.lantern-about) ;; *) mv -- "$e" ./ || return 1;; esac; fi
          done
          rm -rf "${top:?}/.lantern-before"; rm -f .lantern-swap
        }
        runs(){ for p in /proc/[0-9]*; do case "$(readlink "$p/cwd" 2>/dev/null)/" in "$top"/*) case "$(cat "$p/comm" 2>/dev/null)" in java|*erver*|Pal*|Factory*|valheim*) return 0;; esac;; esac; done; return 1; }
        back || { tell "failed An earlier update was cut off, and its files could not be put back."; exit 1; }
        ! runs || fail "The game is running. Stop it first."

        """.Replace("\r","");
    // Runs one of them from outside: takes the same lock as a backup, installs what is missing and keeps the last word.
    static string Around(GameServer s,string user,string package,string java,string script)=>
        $"dir={GameBackups.Folder(s)}; user={Quote(user)}; package={Quote(package)}; java=\n"+"""
        umask 077; export LC_ALL=C; state="$dir/.state"; mine=
        tell(){ printf '%s\n' "$1" > "$state.new" && mv -f "$state.new" "$state"; }
        fail(){ tell "failed $1"; exit 1; }
        trap '[ -z "$mine" ] || rm -f "${dir:?}/.running"' EXIT; trap 'fail "It was interrupted."' HUP INT TERM
        ( set -C; echo "$$ " > "$dir/.running" ) 2>/dev/null || exit 1
        mine=1; cd / || exit 1
        if [ -n "$package" ]; then
          tell "running Installing $package"; export DEBIAN_FRONTEND=noninteractive
          apt-get update -q >/dev/null 2>&1
          ( umask 022; apt-get install -yq --no-install-recommends $package ) >/dev/null 2>&1 || fail "The package $package could not be installed. Nothing was changed."
        fi

        """.Replace("\r","")+(java==""?"":$"for java in {(java.Contains('*')?java:Quote(java))}; do [ -x \"$java\" ] && break; done; [ -x \"$java\" ] || fail \"Java was not found. Nothing was changed.\"\n")+"""
        as=; home="$HOME"; if [ -n "$user" ]; then as="runuser -u $user --"; home=$(getent passwd "$user" | cut -d: -f6); fi

        """.Replace("\r","")+$"$as env HOME=\"$home\" java=\"$java\" sh -c {Quote(script)} 2>/dev/null </dev/null | while IFS= read -r l; do tell \"$l\"; done\n"+"""
        case "$(cat "$state")" in done*|failed*) ;; *) fail "It ended before it was finished. Choose Update again.";; esac
        """.Replace("\r","");

    // A copy of everything but the worlds, the new version in it, and then both change places.
    static string Minecraft(GameServer s,string world,GameInstalled i,GameUpdate u,string from,string backup)
    {
        string inner=u.Pack is {} p?"""
            # What an older release brought. Its start file could otherwise go on using the old Forge.
            rm -f ./serverinstall_* ./ftb-server-installer.log ./forge-*.jar
            # Old packs have only start.sh, and Lantern adds a run.sh that calls it. With that one there, the installer leaves start.sh as it was.
            calls=; if [ -f start.sh ] && [ -f run.sh ] && [ "$(grep -cvE '^[[:space:]]*(#|$)' run.sh)" = 1 ] && grep -qxF 'exec sh ./start.sh' run.sh; then calls=1; rm -f run.sh; fi

            """.Replace("\r","")+GameInstall.PackInstaller(p)+$"memory={Quote(i.Memory)}; id={p.Id}\n"+"""
            tell "running Writing the settings"
            grep -qE "\"versionId\"[[:space:]]*:[[:space:]]*$id([^0-9]|$)" .manifest.json || fail "The installer of FTB ended without the new version. Nothing was changed."
            [ -f run.sh ] || [ -f start.sh ] || fail "The new version came without a start file. Nothing was changed."
            if [ -n "$calls" ] && [ ! -f run.sh ]; then printf '#!/bin/sh\nexec sh ./start.sh\n' > run.sh || fail "The files could not be written."; fi
            for f in run.sh start.sh; do
              [ -f "$f" ] || continue
              chmod 755 "$f"; needs=$(grep -aE '^[^#]*[[:space:]]-jar[[:space:]]' "$f" | head -n 1 | sed -E "s/.*[[:space:]]-jar[[:space:]]+[\"']?([^\"'[:space:]]+).*/\1/")
              case "$needs" in ''|*'$'*) ;; *) [ -f "$needs" ] || fail "The new version starts with $needs, which is not there. Nothing was changed.";; esac
            done
            # The pack adds its own limit below the one of the owner, and the last one counts.
            if [ -n "$memory" ]; then
              for f in user_jvm_args.txt start.sh run.sh; do [ ! -f "$f" ] || sed -i -E "s/^([^#]*)-Xmx[0-9]+[kKmMgG]/\1-Xmx$memory/" "$f" || fail "The files could not be written."; done
              grep -qs -- "^[^#]*-Xmx$memory" user_jvm_args.txt start.sh run.sh || { [ ! -f user_jvm_args.txt ] || printf -- '\n-Xmx%s\n' "$memory" >> user_jvm_args.txt; }
            fi
            # Some packs have a mod that copies this file over the other one, so both have to say the same.
            if [ -f default-server.properties ] && [ -f server.properties ]; then cat server.properties > default-server.properties || fail "The files could not be written."; fi

            """.Replace("\r",""):
            $"jar={Quote(i.Jar)}; url={Quote(u.Jar!.Url)}; sha={u.Jar.Sha1}; guard={Quote(GameInstall.Guard(u.Jar.Id).Url)}; flag={Quote(GameInstall.Guard(u.Jar.Id).Flag)}; run={Quote(i.Run is "run.sh" or "start.sh"?i.Run:"")}\nmkdir .lantern-get && cd .lantern-get || fail \"The folder could not be made.\"\n"+GameInstall.JarDownload+"""
            tell "running Writing the settings"
            cd .. || fail "The folder cannot be opened."
            [ "$(id -u)" != 0 ] || chown --reference="./$jar" .lantern-get/* || fail "The files could not be written."
            rm -f "./$jar" && mv .lantern-get/server.jar "./$jar" || fail "The files could not be written."
            [ -z "$guard" ] || mv -f ".lantern-get/${guard##*/}" ./ || fail "The files could not be written."
            rmdir .lantern-get
            if [ -n "$run" ]; then
              sed -i -E "s#-Dlog4j\.configurationFile=log4j2_[0-9-]+\.xml ##; s#-Dlog4j2\.formatMsgNoLookups=true ##" "$run" || fail "The files could not be written."
              [ -z "$flag" ] || { sed -i -E "s#^([^\#]*[[:space:]])-jar([[:space:]])#\1$flag -jar\2#" "$run" && grep -qF -- "$flag -jar" "$run"; } || fail "Mojang's security fix could not be written into $run."
              if [ -n "$java" ]; then
                shown=$(printf '%s' "$java" | sed 's/[\\&#]/\\&/g')
                sed -i -E "/^[^#]*[[:space:]]-jar[[:space:]]/ s#^(.*[[:space:]\"'])?[^[:space:]\"']*java([\"']?[[:space:]])#\1$shown\2#" "$run" && grep -qF -- "$java" "$run" || fail "The new Java could not be written into $run."
              fi
            fi

            """.Replace("\r","");
        return Opening(s,world)+$"about={Quote($"{from}|{backup}|{u.To}")}; room={(u.Pack==null?512:2048)}\n"+"""
            tell "running Copying the files of the game"
            rm -rf "${top:?}/.lantern-new" && mkdir .lantern-new || fail "The folder could not be made."
            need=0; add(){ need=$((need+$(du -sk -- "$1" | cut -f1))); }; each add
            free=$(df -Pk . | awk 'NR==2{print $4}'); [ "$free" -gt $((need+need/10+room*1024)) ] || fail "There is not enough free space on the disk. Nothing was changed."
            copy(){ cp -a -- "$1" .lantern-new/; }; each copy || fail "Some files could not be copied. Nothing was changed."
            cd .lantern-new || fail "The folder cannot be opened."

            """.Replace("\r","")+inner+"""
            cd "$top" || fail "The folder cannot be opened."
            tell "running Putting the new version in its place"
            sync; ! runs || fail "The game was started in the meantime. Nothing was changed."
            rm -rf "${top:?}/.lantern-before" "${top:?}/.lantern-undone" && mkdir .lantern-before && printf '%s\n' "$about" > .lantern-before/.lantern-about || fail "The folder could not be made."
            echo 1 > .lantern-swap && each to .lantern-before && echo 2 > .lantern-swap || fail "The files could not change places. Everything is as it was."
            in_(){ for e in .lantern-new/* .lantern-new/.[!.]* .lantern-new/..?*; do if [ -e "$e" ] || [ -L "$e" ]; then stays "${e#.lantern-new/}" || mv -- "$e" ./ || return 1; fi; done; }
            in_ || fail "The files could not change places. Everything is as it was."
            rm -f .lantern-swap; rm -rf "${top:?}/.lantern-new"

            """.Replace("\r","")+Version(u.Pack==null?u.To:"")+"tell done\n";
    }
    // Until the next start, the log still names the version of before.
    static string Version(string v)=>v==""?"rm -f .lantern-version\n":$"rm -f .lantern-version; printf '%s' {Quote(v)} > .lantern-version\n";
    // Steam replaces its own files and leaves everything else alone. It checks them all, so a second run mends a broken one.
    static string FromSteam(GameServer s,string world,GameInstalled i,SteamGame g)=>Opening(s,world)+$"app={g.App}; tool={Quote(i.Tool)}; m={(i.Library?"../..":"steamapps")}/appmanifest_{g.App}.acf; into={(i.Library?"":"\"$top\"")}; home=\"$HOME\"\n"+"""
        [ "$(df -Pk . | awk 'NR==2{print $4}')" -gt 3145728 ] || fail "The disk has less than 3 GB free. Nothing was changed."
        log=$(mktemp) || fail "There is no room for temporary files."

        """.Replace("\r","")+GameSteam.Download+"""
        tell "done $(sed -n 's/^[[:space:]]*"buildid"[[:space:]]*"\([0-9]*\)".*/\1/p' "$m" 2>/dev/null | head -n 1)"
        """.Replace("\r","");
    internal static string Command(string token,GameServer s,string world,GameInstalled i,GameUpdate u,string from,string backup)=>
        GameBackups.Launch(token,s,Around(s,i.As,u.Package,u.Java,u.Steam is {} g?FromSteam(s,world,i,g):Minecraft(s,world,i,u,from,backup)));
    // Brings the files of before the last update back. The world comes from its backup before this, so that an older game never opens a newer world.
    internal static string UndoCommand(string token,GameServer s,string world,GameInstalled i)=>GameBackups.Launch(token,s,Around(s,i.As,"","",Opening(s,world)+"""
        [ -f .lantern-before/.lantern-about ] || fail "The files of before the update are not there any more."
        tell "running Putting the old version in its place"
        rm -rf "${top:?}/.lantern-new" "${top:?}/.lantern-undone" && echo 2 > .lantern-swap || fail "The files could not be changed."
        back || fail "The files could not change places."
        # Who may join and who may not is newer there.
        for f in ops.json whitelist.json banned-players.json banned-ips.json; do [ ! -f ".lantern-new/$f" ] || cp -p ".lantern-new/$f" ./; done
        mv .lantern-new .lantern-undone

        """.Replace("\r","")+Version(i.Pack==0?i.Before?.Version??"":"")+"tell done\n"));
    // Puts the files back after a power failure in the middle of the change.
    internal static string RepairCommand(string token,GameServer s,string world,GameInstalled i)=>GameBackups.Launch(token,s,Around(s,i.As,"","",Opening(s,world)+"rm -rf \"${top:?}/.lantern-new\"; tell done\n"));

    // What the person agrees to before anything happens.
    internal static string Plan(GameReading r,GameInstalled i,GameUpdate u,string from,bool world,bool known)=>string.Join("\n",new[]{
        $"From {from} to {u.To}",
        world?"Backs up the world first. If that fails, nothing is updated":known?"There is no world yet, so there is nothing to back up":"Attention: Lantern does not know where this server keeps its world, so it makes no backup. Steam leaves saves alone",
        u.Steam!=null?"Steam replaces the files of the game. Saves and settings stay":u.Pack!=null?"FTB's own installer updates a copy, which takes the place of the old files only when it is complete. Your memory limit, server.properties and mods that you added stay. Settings of the pack that you changed can be replaced":"The new file comes from Mojang and is checked. Everything else stays",
        u.Package!=""?"Installs this package: "+u.Package:"",u.Java!=""?$"Starts with Java {u.Jar!.Java} from then on":"",
        i.As!=""?"Works as the account "+i.As:i.Me=="root"&&i.Owner!="root"?"Works as root, because the start script runs this server as root":"",
        u.Steam!=null?"Steam has only the newest version, so this cannot be undone. Players need the new version of the game too":"You can undo it later in this window"}.Where(l=>l!=""));
}
