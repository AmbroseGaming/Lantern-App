namespace Lantern;

// What one look before a deletion showed. Problem is empty when the folder may go.
internal sealed record GameRemovalPlan(string Folder,string Link,long Size,string Problem,string[] Scripts,int Backups,long BackupSize,DateTime? Last,string BackupFolder);

// Deletes a game server for good. This is the most harmful thing that Lantern can do on such a system, so the
// checks run there twice: before the question, and once more in the script right before it deletes.
// Every rm names its folder as ${name:?}, so that the shell stops instead of deleting when a name is empty.
internal static class GameRemoval
{
    static string Quote(string text)=>GameProbe.Quote(text);
    static string State(GameServer s)=>"\"${HOME:?}\"/game-backups/.delete-"+GameBackups.Place(s);

    // Why it cannot be deleted now. All are the entries on the same folder. Null when it can.
    internal static string? No(IReadOnlyList<GameReading> all)=>
        all.Any(r=>r.Backup)?"A backup, restore or update is running.":
        all.FirstOrDefault(r=>r.Running) is {} on?$"{on.Server.Name} is running. Stop it first.":
        all.FirstOrDefault(r=>r.State==GameState.Idle) is {} open?$"The screen of {open.Server.Name} is still open. Open its console and type exit first.":
        all.Any(r=>r.State==GameState.Unknown)?"Lantern cannot tell whether it runs.":
        all.Any(r=>r.Real=="")?"Its folder is gone or cannot be opened. Take the entry off this list instead.":null;
    // What the game keeps somewhere else, or loses with the folder.
    internal static string Saves(GameReading r)=>
        r.Satisfactory?"Its saves are not in this folder. They stay in .config/Epic/FactoryGame/Saved in the home folder of its account.":
        r.Kind.Contains("Minecraft")?"The world, its players, mods and settings are in this folder and go with it.":
        r.World!=""?"The world and its settings are in this folder and go with it.":
        "Saves inside this folder go with it, and Lantern cannot back up this game. Copy them first if you need them.";

    // Prints one reason, or nothing. real is the folder without links, and others holds the folders of all other entries.
    static string Unfit(IEnumerable<GameServer> others)=>"""
        unfit(){
          case "$real/" in //|/bin/*|/boot/*|/dev/*|/etc/*|/lib*/*|/proc/*|/run/*|/sbin/*|/snap/*|/sys/*|/usr/*|/var/*) echo "It is a folder of the system."; return;; esac
          case "${real#/}" in */*) ;; *) echo "It is a main folder of the system, not the folder of one server."; return;; esac
          case "${real#/home/}" in "$real"|*/*) ;; *) echo "It is a home folder, not the folder of one server."; return;; esac
          getent passwd | cut -d: -f6 | while IFS= read -r h; do case "$(readlink -f "$h")/" in "$real"/*) echo "It is or holds the home folder of an account."; break;; esac; done
          keep=$(readlink -f "${HOME:?}")/game-backups
          case "$keep/" in "$real"/*) echo "It holds the backups of Lantern.";; esac
          case "$real/" in "$keep"/*) echo "It is in the backups of Lantern.";; esac
          cut -d' ' -f2 /proc/self/mounts | while IFS= read -r m; do case "$(printf '%b' "$m")/" in "$real"/*) echo "Another disk or share is connected inside it."; break;; esac; done
          for o in "$@"; do case "$(readlink -f "$o")" in "$real"/*) echo "It holds the folder of another server in the list: $o"; break;; esac; done
          x=$(find "$real" -mindepth 1 -name '.lantern-*' -prune -o -name eula.txt -type f ! -path "$real/eula.txt" -print -quit 2>/dev/null); [ -z "$x" ] || echo "It holds another Minecraft server: ${x%/*}"
          [ "$(ls "$real/steamapps/common" 2>/dev/null | wc -l)" -lt 2 ] || echo "It holds several Steam games."
          [ -f "$real/server.properties" ] || [ -d "$real/steamapps" ] || [ -n "$(find "$real" -maxdepth 1 \( -name eula.txt -o -name '*Server*.sh' -o -name '*.x86_64' \) -print -quit 2>/dev/null)" ] ||
            case "$real" in */steamapps/common/*) ;; *) echo "It does not look like the folder of a game server.";; esac
          # A screen comes last, because what runs in it says more.
          found=; for p in /proc/[0-9]*; do case "$(readlink "$p/cwd" 2>/dev/null)/" in "$real"/*) found=${p#/proc/}; [ "$(cat "$p/comm" 2>/dev/null)" = screen ] || break;; esac; done
          [ -z "$found" ] || user "$found"
        }
        # Names the program that is in the folder, since when, and how to end it. Follows its parents to where it was opened.
        user(){
          line=$(tr '\0' ' ' < "/proc/$1/cmdline" 2>/dev/null | head -c 80); since=$(ps -o lstart= -p "$1" | awk '{print $4" on "$2" "$3}')
          case "$(cat "/proc/$1/comm" 2>/dev/null)" in bash|sh|dash|zsh|fish) kind=shell;; *) kind=program;; esac
          from=; q=$1; n=0
          while [ -n "$q" ] && [ "$q" -gt 1 ] && [ $n -lt 12 ]; do
            case "$(ps -o args= -p "$q")" in
            sshd:*) ip=$(tr '\0' '\n' < "/proc/$1/environ" 2>/dev/null | sed -n 's/^SSH_CONNECTION=\([^ ]*\).*/\1/p')
              from="an SSH window"; [ -z "$ip" ] || { from="$from from $ip"; [ "$ip" != "${SSH_CONNECTION%% *}" ] || from="$from, which is this PC (Lantern's command line counts too)"; }; break;;
            SCREEN*|"screen "*) s=$(ls -d /run/screen/S-*/"$q".* 2>/dev/null | head -n 1); from="the screen ${s##*/}"; break;;
            login*|/bin/login*) from="a sign-in at the machine itself"; break;; esac
            q=$(ps -o ppid= -p "$q" | tr -d ' '); n=$((n+1))
          done
          if [ $kind = shell ]; then echo "A command line is still in it, open since $since${from:+ in $from}. Type cd there and press Enter, or close it, then try again."
          else echo "A program still uses it since $since${from:+ in $from}: $line. End it, then try again."; fi
        }
        whynot(){ unfit "$@" 2>/dev/null | head -n 1; }

        """.Replace("\r","")+"set -- "+string.Join(" ",others.Where(o=>o.Folder!="").Select(o=>Quote(o.Folder)))+"\n";
    // Only script files, and none that another server needs.
    internal static string[] Scripts(IEnumerable<GameServer> going,IEnumerable<GameServer> others)=>
        [..going.Select(g=>g.Script).Where(s=>s.StartsWith('/')&&s.EndsWith(".sh")&&!others.Any(o=>o.Script==s)).Distinct()];

    internal static string PlanCommand(string token,GameServer s,IEnumerable<GameServer> others,string[] scripts)=>"export LC_ALL=C; t="+Quote(token)+$"; f={Quote(s.Folder)}; keep={GameBackups.Folder(s)}\n"+Unfit(others)+"""
        real=$(readlink -f "$f"); [ -n "$real" ] && [ -d "$real" ] || { echo "$t gone"; exit; }
        echo "$t real $real"; [ -L "$f" ] && echo "$t link $f"
        echo "$t why $(whynot "$@")"
        echo "$t size $(timeout 20 du -sk "$real" 2>/dev/null | cut -f1)"
        echo "$t keep $keep"
        for b in "$keep"/*.tar.gz; do [ -f "$b" ] && echo "$t backup $(stat -c %s "$b") ${b##*/}"; done

        """.Replace("\r","")+string.Concat(scripts.Select(p=>$"[ -f {Quote(p)} ] && echo \"$t script \"{Quote(p)}\n"))+"true";
    internal static GameRemovalPlan Plan(string output,string token)
    {
        string real="",link="",keep="",why="The server did not say what is in the folder.";long size=-1,sum=0;int count=0;DateTime? last=null;
        var scripts=new List<string>();
        foreach(string line in output.Split('\n').Where(l=>l.StartsWith(token+" ")))
        {
            var part=line[(token.Length+1)..].TrimEnd('\r').Split(' ',2);string rest=part.Length>1?part[1]:"";
            switch(part[0])
            {
                case "gone":throw new InvalidDataException("Its folder is gone. Take the entry off this list instead.");
                case "real":real=rest;break;
                case "link":link=rest;break;
                case "why":why=rest.Trim();break;
                case "size":size=long.TryParse(rest,out long kb)?kb*1024:-1;break;
                case "keep":keep=rest;break;
                case "script":scripts.Add(rest);break;
                case "backup":
                    var file=rest.Split(' ',2);
                    if(file.Length==2&&long.TryParse(file[0],out long bytes)&&GameBackups.When(file[1]) is {} at){count++;sum+=bytes;if(last==null||at>last)last=at;}
                    break;
            }
        }
        if(!real.StartsWith('/'))throw new InvalidDataException("The server did not say what is in the folder.");
        return new(real,link,size,why,[..scripts],count,sum,last,keep);
    }

    // The folder must still be the one that the person saw. It gets another name first, so nothing can start from it any more.
    static string Script(GameServer s,GameRemovalPlan plan,IEnumerable<GameServer> others,bool withScripts,bool withBackups,DateTime now)=>
        $"export LC_ALL=C; umask 077; state={State(s)}; keep={GameBackups.Folder(s)}; f={Quote(s.Folder)}; shown={Quote(plan.Folder)}; stamp={now:yyyyMMdd-HHmmss}\n"+Unfit(others)+"""
        tell(){ printf '%s\n' "$1" > "$state.new" && mv -f "$state.new" "$state"; }
        fail(){ tell "failed $1"; exit 1; }
        real=$(readlink -f "$f"); [ -n "$real" ] && [ "$real" = "$shown" ] && [ -d "$real" ] || fail "The folder is not the same as before. Nothing was deleted."
        why=$(whynot "$@"); [ -z "$why" ] || fail "$why Nothing was deleted."
        going="${real%/*}/.lantern-delete-$stamp"; [ ! -e "$going" ] || fail "Try again. Nothing was deleted."
        mv -T -- "$real" "$going" 2>/dev/null || fail "This account may not delete the folder. Nothing was deleted."
        tell "running Deleting the folder"
        rm -rf --one-file-system -- "${going:?}" 2>/dev/null
        [ ! -e "$going" ] || fail "Some files could not be deleted. What is left is in $going"
        [ -L "$f" ] && rm -f -- "${f:?}"
        left=

        """.Replace("\r","")+
        (withScripts?string.Concat(plan.Scripts.Select(p=>$"rm -f -- {Quote(p)}; [ -e {Quote(p)} ] && left=\"$left \"{Quote(p)}\n")):"")+
        (withBackups?"""
        for b in "$keep"/*.tar.gz; do case "${b##*/}" in [0-9][0-9][0-9][0-9][0-9][0-9][0-9][0-9]-[0-9][0-9][0-9][0-9][0-9][0-9]*) rm -f -- "${b:?}"; [ -e "$b" ] && left="$left $b";; esac; done
        rm -f "${keep:?}/.state" "${keep:?}/.list"; rmdir "$keep" 2>/dev/null

        """.Replace("\r",""):"")+"[ ! -e \"$shown\" ] || left=\"$left $shown\"\n[ -z \"$left\" ] || fail \"The folder is gone, but this is still there:$left\"\ntell done\n";
    internal static string DeleteCommand(string token,GameServer s,GameRemovalPlan plan,IEnumerable<GameServer> others,bool scripts,bool backups,DateTime now)=>
        $"mkdir -p \"${{HOME:?}}/game-backups\" && chmod 700 \"$HOME/game-backups\" && echo 'running Starting' > {State(s)} || exit\nsetsid sh -c {Quote(Script(s,plan,others,scripts,backups,now))} lantern-delete >/dev/null 2>&1 </dev/null &\necho {Quote(token)} begun";
    internal static string StateCommand(string token,GameServer s)=>$"echo {Quote(token)} \"$(head -c 600 {State(s)} 2>/dev/null)\"";
    // Clears the note about how far it was, and the folder for backups when nothing else is in it.
    internal static string TidyCommand(GameServer s)=>$"rm -f {State(s)}; rmdir \"${{HOME:?}}/game-backups\" 2>/dev/null; true";
    internal static string Said(string output,string token)
    {
        int at=output.IndexOf(token+" ",StringComparison.Ordinal);
        return at<0?"":output[(at+token.Length+1)..].Trim();
    }
}
