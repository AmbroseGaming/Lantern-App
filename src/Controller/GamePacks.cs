using System.Text.Json;

namespace Lantern;

// One release of a modpack. Least and Best are the memory that FTB names, in MB.
internal sealed record GamePackVersion(int Pack,string Name,int Id,string Version,string Minecraft,int Java,int Least,int Best)
{
    public override string ToString()=>Version+(Minecraft==""?"":"   •   Minecraft "+Minecraft);
}
internal sealed record GamePack(int Id,string Name,string About,GamePackVersion[] Versions){public override string ToString()=>Name;}

// Reads FTB's own list of modpacks. The packs come with FTB's own installer, which the game server downloads itself.
internal static class GamePacks
{
    const string Api="https://api.feed-the-beast.com/v1/modpacks/public/modpack/";
    internal static string Popular=>Api+"popular/installs/30";
    internal static string Search(string term)=>Api+"search/20?term="+Uri.EscapeDataString(term.Trim());
    internal static string About(int pack)=>Api+pack;
    internal static string Installer(GamePackVersion v)=>$"{Api}{v.Pack}/{v.Id}/server/";

    internal static int[] Ids(string json)
    {
        using var all=JsonDocument.Parse(json);
        return all.RootElement.TryGetProperty("packs",out var list)&&list.ValueKind==JsonValueKind.Array?[..list.EnumerateArray().Where(i=>i.ValueKind==JsonValueKind.Number&&i.TryGetInt32(out int n)&&n>0).Select(i=>i.GetInt32()).Distinct()]:[];
    }
    // Null when FTB does not offer a finished version of it. Texts come from outside, so only plain characters stay.
    internal static GamePack? Read(string json)
    {
        using var about=JsonDocument.Parse(json);
        var root=about.RootElement;
        int id=(int)Number(root,"id");
        if(id<1||!root.TryGetProperty("versions",out var versions)||versions.ValueKind!=JsonValueKind.Array)return null;
        string name=Text(root,"name",60);
        if(name==""||root.TryGetProperty("private",out var hidden)&&hidden.ValueKind==JsonValueKind.True)return null;
        var list=new List<(long At,GamePackVersion V)>();
        foreach(var v in versions.EnumerateArray())
        {
            if(!Text(v,"type",20).Equals("release",StringComparison.OrdinalIgnoreCase)||Number(v,"id")<1||v.TryGetProperty("private",out var no)&&no.ValueKind==JsonValueKind.True)continue;
            string game="";int java=0;
            if(v.TryGetProperty("targets",out var targets)&&targets.ValueKind==JsonValueKind.Array)
                foreach(var t in targets.EnumerateArray())
                {
                    if(Text(t,"type",20)=="game")game=Text(t,"version",20);
                    if(Text(t,"type",20)=="runtime"&&Text(t,"version",30).Split('.','+','-','_') is var part)int.TryParse(part[0]=="1"&&part.Length>1?part[1]:part[0],out java);
                }
            var specs=v.TryGetProperty("specs",out var s)&&s.ValueKind==JsonValueKind.Object?s:default;
            list.Add((Number(v,"updated"),new(id,name,(int)Number(v,"id"),Text(v,"name",30),game,java,(int)Number(specs,"minimum"),(int)Number(specs,"recommended"))));
        }
        // By their number, because "updated" also changes when FTB only edits the entry.
        return list.Count==0?null:new(id,name,Text(root,"synopsis",220),[..list.OrderByDescending(v=>v.V.Id).Select(v=>v.V)]);
    }
    static string Text(JsonElement e,string name,int most)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?new string([..v.GetString()!.Where(c=>!char.IsControl(c)&&c is not ('"' or '\'' or '\\' or '$' or '`'))]).Trim() is var t&&t.Length>most?t[..most].Trim():t:"";
    static long Number(JsonElement e,string name)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.Number&&v.TryGetInt64(out long n)?n:0;
    // The memory to suggest, in GB: what FTB recommends, or less on a small system, but never less than the pack needs.
    internal static int Memory(GamePackVersion v,long system)=>(int)Math.Ceiling(Math.Min(v.Best>0?v.Best:6144,Math.Max(v.Least>0?v.Least:4096,system/(1L<<20)-1024))/1024.0);
}
