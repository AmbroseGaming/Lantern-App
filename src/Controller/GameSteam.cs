namespace Lantern;

// A Steam game that Lantern can install. Ports says which numbers it takes, counted from the first. Memory is a rough need in GB.
internal sealed record SteamGame(int App,string Name,int Port,int[] Ports,int Room,int Memory,bool NeedsPassword)
{
    public override string ToString()=>Name;
}
internal sealed record GameSteamOrder(SteamGame Game,string Password);

// The games whose installing, ports, saves and stopping were tried on a real system. Steam offers their servers without an account.
internal static class GameSteam
{
    internal const string Account="steam",Files="https://steamcdn-a.akamaihd.net/client/installer/steamcmd_linux.tar.gz";
    internal static readonly SteamGame
        Satisfactory=new(1690800,"Satisfactory",7777,[0,1111],6,8,false),
        Palworld=new(2394010,"Palworld",8211,[0,1,2],9,8,false),
        Valheim=new(896660,"Valheim",2456,[0,1],5,4,true);
    internal static readonly SteamGame[] All=[Satisfactory,Palworld,Valheim];
    static string Quote(string text)=>GameProbe.Quote(text);

    // Why the password for joining cannot be used. Null when it can.
    internal static string? NoPassword(SteamGame g,string name,string password)=>
        password==""?g.NeedsPassword?$"{g.Name} needs a password for joining, of at least 5 characters.":null:
        password.Length is <5 or >32||!password.All(char.IsAsciiLetterOrDigit)?"Use 5 to 32 letters and digits for the password.":
        g==Valheim&&name.Contains(password,StringComparison.OrdinalIgnoreCase)?"Valheim does not allow a password that is part of the name.":null;

    // What the game server starts with. The folder of the game is the current one.
    internal static string Run(GameOrder o)
    {
        var (game,password)=(o.Steam!.Game,o.Steam.Password);
        return "#!/usr/bin/env bash\n# Made by Lantern.\n"+(
            game==Satisfactory?$"exec ./FactoryServer.sh -Port={o.Port} -ReliablePort={o.Port+1111}\n":
            game==Palworld?$"exec ./PalServer.sh -port={o.Port} -queryport={o.Port+1}\n":
            $"export LD_LIBRARY_PATH=./linux64\nexec ./valheim_server.x86_64 -nographics -batchmode -name {Quote(o.Name)} -port {o.Port} -world {Quote(o.Session)} -password {Quote(password)} -savedir \"$PWD/saves\" -public 0\n");
    }
    // Palworld takes its names and passwords from a file. Its web interface is the only way to end it that saves the world.
    static string Settings(GameOrder o)
    {
        if(o.Steam!.Game!=Palworld)return "";
        return $"join={Quote(o.Steam.Password)}; rest={o.Port+2}; port={o.Port}\n"+"""
            to=Pal/Saved/Config/LinuxServer; mkdir -p "$to" || no "The files could not be written."
            admin=$(head -c 300 /dev/urandom | tr -dc 'A-Za-z0-9' | head -c 24); [ ${#admin} = 24 ] || no "No password could be made."
            shown=$(printf %s "$name" | sed 's/[&/]/\\&/g')
            sed -e "s/\(ServerName=\)\"[^\"]*\"/\1\"$shown\"/" -e "s/\(AdminPassword=\)\"[^\"]*\"/\1\"$admin\"/" -e "s/\(ServerPassword=\)\"[^\"]*\"/\1\"$join\"/" \
              -e "s/\(RESTAPIEnabled=\)[A-Za-z]*/\1True/" -e "s/\(RESTAPIPort=\)[0-9]*/\1$rest/" -e "s/\(PublicPort=\)[0-9]*/\1$port/" DefaultPalWorldSettings.ini > "$to/PalWorldSettings.ini" || no "The files could not be written."
            chmod 600 "$to/PalWorldSettings.ini"
            grep -q "AdminPassword=\"$admin\"" "$to/PalWorldSettings.ini" && grep -q "RESTAPIEnabled=True" "$to/PalWorldSettings.ini" || no "The settings file of Palworld looks different than expected."

            """.Replace("\r","");
    }
    // SteamCMD comes from Valve and runs as the account of the server. It sometimes needs a second try.
    internal static string Install(GameOrder o)=>$"app={o.Steam!.Game.App}; files={Quote(Files)}; into=\"$dir\"\n"+"""
        as=; home="$HOME"; if [ -n "$user" ]; then as="runuser -u $user --"; home=$(getent passwd "$user" | cut -d: -f6); fi
        [ -d "$home" ] && [ "$home" != / ] || fail "The account $user has no home folder."
        cmd="$home/steamcmd"
        [ -z "$user" ] || chown "$user:" . || fail "The folder could not be given to $user."
        if [ ! -x "$cmd/steamcmd.sh" ]; then
          tell "running Downloading SteamCMD from Valve"
          if command -v curl >/dev/null 2>&1; then curl -fsSL --retry 3 --max-time 300 -o "$state.tar" "$files"; else wget -q -T 60 -O "$state.tar" "$files"; fi || { rm -f "${state:?}.tar"; fail "SteamCMD could not be downloaded."; }
          $as mkdir -p "$cmd" && $as tar -xzf - -C "$cmd" < "$state.tar"; code=$?; rm -f "${state:?}.tar"; [ $code = 0 ] || fail "SteamCMD could not be unpacked."
        fi

        """.Replace("\r","")+"log=\"$state.log\"; tool=\"$cmd/steamcmd.sh\"\n"+Download+"""
        tell "running Writing the settings"
        why=$($as env name="$name" sh -s <<'SETTINGS'
        no(){ echo "$1"; exit 1; }
        umask 077

        """.Replace("\r","")+Settings(o)+$"printf '%s' {Quote(Run(o))} > run.sh && chmod 700 run.sh || no \"The files could not be written.\"\nSETTINGS\n) || fail \"${{why:-The settings could not be written.}}\"\n";
    // Gets the newest version, also over an older one. "into" stays empty for a game in Steam's own library.
    internal static string Download=>"""
        tries=0
        while :; do
          tries=$((tries+1))
          timeout 7200 $as env HOME="$home" "$tool" ${into:++force_install_dir "$into"} +login anonymous +app_update "$app" validate +quit > "$log" 2>&1 </dev/null &
          job=$!
          while kill -0 "$job" 2>/dev/null; do
            sleep 1; done_=$(tr '\r' '\n' < "$log" | sed -n 's/.*progress: \([0-9]*\)\..*/\1/p' | tail -n 1)
            tell "running Steam is installing the game${done_:+, $done_ percent of this step}, $(du -sm . 2>/dev/null | cut -f1) MB on the disk"
          done
          wait "$job"; job=
          grep -q "Success! App '$app' fully installed" "$log" && break
          line=$(grep -aiE 'error|failed' "$log" | tail -n 1 | tr -cd ' -~' | cut -c1-160)
          [ $tries -lt 3 ] || { rm -f "${log:?}"; fail "Steam did not finish${line:+: $line}"; }
        done
        rm -f "${log:?}"

        """.Replace("\r","");
}
