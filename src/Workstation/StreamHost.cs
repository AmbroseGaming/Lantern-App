using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace Lantern;

// Runs Lantern's own copy of Sunshine. It stays warm because a cold start can take half a
// minute, but its one paired client is disabled except during a Lantern session.
// A Sunshine that the user installed is separate and is never touched.
internal sealed class StreamHost(string folder,ILaunch launch,int port=StreamHost.DefaultPort,string more="") : IDisposable
{
    // Away from Sunshine's usual ports, so both copies can run on one PC.
    internal const int DefaultPort=48100;
    static string Exe=>Path.Combine(AppContext.BaseDirectory,"sunshine","sunshine.exe");
    internal static bool Available=>File.Exists(Exe);
    internal const string Ready="ready",Starting="starting",Missing="missing";
    internal string State=>!Available?Missing:ready?Ready:Starting;
    string Home=>Path.Combine(folder,"stream");
    string At(string name)=>Path.Combine(Home,name);
    readonly object sync=new();
    Process? process;
    ProcessJob? job;
    HttpClient? api;
    uint console;
    volatile bool ready,opened;
    volatile int generation;

    // The owner is the paired Controller, or null while unpaired.
    internal async Task Run(Func<string?> owner,CancellationToken ct)
    {
        if(!Available)return;
        int failures=0;
        try
        {
            while(true)
            {
                ct.ThrowIfCancellationRequested();
                string? pin=owner();
                if(pin==null||launch.Console is not uint id)
                {
                    Stop();
                    if(pin==null&&opened)Shut();
                    await Task.Delay(700,ct);continue;
                }
                if(process is {HasExited:false}&&console==id&&ready){await Task.Delay(700,ct);continue;}
                Stop();
                long started=Environment.TickCount64;
                try
                {
                    opened=true;launch.StreamAccess(true,Exe,port);
                    Start(id,pin);
                    while(!ready&&process is {HasExited:false}&&owner()==pin&&launch.Console==id&&Environment.TickCount64-started<90000)
                    {
                        await Task.Delay(500,ct);
                        if(await Clients(ct)==null)continue;
                        if(await Close(ct))ready=true;
                    }
                    if(ready){failures=0;continue;}
                }
                catch(Exception ex)when(!ct.IsCancellationRequested&&ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException){}
                Stop();
                await Task.Delay(Math.Min(300000,5000<<Math.Min(failures++,6)),ct);
            }
        }
        finally{Stop();Shut();}
    }
    // Firewall rules left behind lead nowhere, because Sunshine is already stopped.
    void Shut(){opened=false;try{launch.StreamAccess(false,Exe,port);}catch(Exception){}}
    void Start(uint id,string pin)
    {
        Directory.CreateDirectory(Home);
        // A different Controller never inherits the previous one's streaming pairing.
        if(!File.Exists(At("owner"))||File.ReadAllText(At("owner"))!=pin)
        {
            File.Delete(At("state.json"));
            File.WriteAllText(At("owner"),pin);
        }
        // The local API password lives in this process only. Sunshine receives a salted hash.
        string secret=Convert.ToHexString(RandomNumberGenerator.GetBytes(24)),salt=Convert.ToHexString(RandomNumberGenerator.GetBytes(8));
        File.WriteAllText(At("creds.json"),JsonSerializer.Serialize(new{username="lantern",salt,password=Hash(secret+salt)}));
        File.WriteAllText(At("apps.json"),"""{"env":{},"apps":[{"name":"Desktop"}]}""");
        string F(string name)=>At(name).Replace('\\','/');
        File.WriteAllText(At("sunshine.conf"),string.Join('\n',
            $"port = {port}","address_family = ipv4","upnp = disabled","origin_web_ui_allowed = pc","system_tray = disabled",
            $"sunshine_name = {Environment.MachineName}","controller = disabled","install_steam_audio_drivers = disabled",
            "nvenc_opengl_vulkan_on_dxgi = disabled","lan_encryption_mode = 2","wan_encryption_mode = 2",
            $"file_state = {F("state.json")}",$"credentials_file = {F("creds.json")}",$"file_apps = {F("apps.json")}",
            $"pkey = {F("key.pem")}",$"cert = {F("cert.pem")}",$"log_path = {F("sunshine.log")}")+"\n"+more);
        var handler=new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false,
            ServerCertificateCustomValidationCallback=(_,cert,_,_)=>cert!=null&&Cert is {Length:>0} own&&own==Convert.ToHexString(SHA256.HashData(cert.RawData))};
        var client=new HttpClient(handler){BaseAddress=new($"https://127.0.0.1:{port+1}/"),Timeout=TimeSpan.FromSeconds(15)};
        client.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Basic",Convert.ToBase64String(Encoding.UTF8.GetBytes("lantern:"+secret)));
        lock(sync)
        {
            api=client;job=new();console=id;
            process=launch.Stream(id,Exe,$"\"{At("sunshine.conf")}\"");
            try{job.Add(process);}catch{process.Kill();throw;}
        }
    }
    // Sunshine compares its own hex form, which is the digest in reverse byte order.
    internal static string Hash(string text)
    {
        var digest=SHA256.HashData(Encoding.UTF8.GetBytes(text));
        Array.Reverse(digest);
        return Convert.ToHexString(digest);
    }
    void Stop()
    {
        lock(sync)
        {
            if(ready)generation++;
            ready=false;
            // Wait, so a restart never meets the old copy's ports or files.
            try{if(process is {HasExited:false}){process.Kill();process.WaitForExit(5000);}}catch(Exception ex)when(ex is InvalidOperationException or System.ComponentModel.Win32Exception){}
            job?.Dispose();process?.Dispose();api?.Dispose();
            job=null;process=null;api=null;
        }
    }
    string Cert
    {
        get{try{return StreamStage.Fingerprint(File.ReadAllText(At("cert.pem")));}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){return "";}}
    }
    // The certificate that Sunshine stored for its only client.
    string Client
    {
        get
        {
            try
            {
                var devices=JsonNode.Parse(File.ReadAllText(At("state.json")))?["root"]?["named_devices"]?.AsArray();
                return devices is {Count:1}?StreamStage.Fingerprint((string?)devices[0]?["cert"]??""):"";
            }
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException){return "";}
        }
    }
    async Task<JsonNode?> Call(string path,object? body,CancellationToken ct)
    {
        if(api is not {} client)return null;
        try
        {
            HttpContent? content=null;
            if(body!=null)
            {
                content=new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body));
                content.Headers.ContentType=new("application/json");
            }
            using var reply=content==null?await client.GetAsync(path,ct):await client.PostAsync(path,content,ct);
            return reply.IsSuccessStatusCode?JsonNode.Parse(await reply.Content.ReadAsStringAsync(ct)):null;
        }
        catch(Exception ex)when(!ct.IsCancellationRequested&&ex is HttpRequestException or OperationCanceledException or JsonException or ObjectDisposedException or InvalidOperationException){return null;}
    }
    static bool Done(JsonNode? reply)=>reply?["status"] is JsonValue v&&(v.TryGetValue(out bool b)?b:v.ToString()=="true");
    async Task<string[]?> Clients(CancellationToken ct)=>
        (await Call("api/clients/list",null,ct))?["named_certs"] is JsonArray list?[..list.Select(c=>(string?)c?["uuid"]??"")]:null;
    // Turning a client off also ends its running stream.
    async Task<bool> Set(bool on,CancellationToken ct)
    {
        if(await Clients(ct) is not {} list||(on&&list.Length!=1))return false;
        foreach(var uuid in list)
            if(!Done(await Call("api/clients/update",new{uuid,enabled=on},ct)))return false;
        return true;
    }
    Task<bool> Close(CancellationToken ct)=>Set(false,ct);

    internal async Task Session(Stream remote,string address,Func<StageAsk,Func<StageReply,Task>,Task> staging,Action<string?> showing,CancellationToken ct)
    {
        // An installer's result can arrive while the streaming steps are talking.
        var sending=new SemaphoreSlim(1,1);
        async Task Send(StreamState state)
        {
            await sending.WaitAsync(ct);
            try{await DiagWire.Write(remote,state,ct);}finally{sending.Release();}
        }
        if(!Available){await Send(new(StreamStage.None,"Fast remote control is not installed on this PC."));return;}
        if(ready&&!launch.StreamAccess(true,Exe,port))
        {
            await Send(new(StreamStage.None,"Windows treats that PC's network as Public, so fast remote control is closed."));
            return;
        }
        var asks=Channel.CreateBounded<StreamGo>(8);
        var reading=Task.Run(async()=>{
            try
            {
                while(true)
                {
                    var go=await DiagWire.Read<StreamGo>(remote,ct);
                    if(go.Step!=StreamStage.Staging)await asks.Writer.WriteAsync(go,ct);
                    else await staging(go.Stage??throw new InvalidDataException(),reply=>Send(new(StreamStage.Staged,Staged:reply)));
                }
            }
            catch(Exception ex){asks.Writer.TryComplete(ex is IOException or OperationCanceledException?ex:new IOException("Unexpected message",ex));}
        },CancellationToken.None);
        async Task<StreamGo> Next()
        {
            try{return await asks.Reader.ReadAsync(ct);}
            catch(ChannelClosedException ex){throw new IOException("The Controller disconnected.",ex);}
        }
        var next=Next();
        using var end=CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task? monitors=null;
        int refused=0;
        try
        {
            while(true)
            {
                if(!ready)
                {
                    await Send(new(StreamStage.Wait,"Starting remote control on this PC…"));
                    long since=Environment.TickCount64;
                    while(!ready&&!next.IsCompleted&&Environment.TickCount64-since<100000)await Task.WhenAny(next,Task.Delay(300,ct));
                    if(!ready)
                    {
                        if(next.IsFaulted)await next;
                        await Send(new(StreamStage.None,"Fast remote control could not start on this PC."));
                        return;
                    }
                }
                int round=generation;
                await Send(new(StreamStage.Ready,Port:port,Cert:Cert,Client:Client));
                while(ready&&round==generation)
                {
                    if(!next.IsCompleted){await Task.WhenAny(next,Task.Delay(300,ct));ct.ThrowIfCancellationRequested();continue;}
                    var ask=await next;
                    next=Next();
                    if(ask.Step==StreamStage.Pair)
                    {
                        if(ask.Pin is not {Length:4}||!ask.Pin.All(char.IsAsciiDigit))throw new InvalidDataException("PIN");
                        if(!Done(await Call("api/clients/unpair-all",new{},ct)))break;
                        await Send(new(StreamStage.Pairing));
                        if(!await Pair(ask.Pin,address,ct))
                        {
                            // The Controller asks again with a new PIN. An older one ends with a message.
                            if(++refused>=6)throw new InvalidDataException("Pairing did not finish.");
                            if(!await Close(ct))break;
                            await Send(new(StreamStage.Ready,Port:port,Cert:Cert,Client:Client));
                            continue;
                        }
                        // Moonlight makes one more request before it saves the pairing.
                        await Send(new(StreamStage.Confirm,Port:port,Cert:Cert,Client:Client));
                    }
                    else if(ask.Step==StreamStage.Saved)
                    {
                        // Closed again until the Controller has compared both certificates.
                        if(!await Close(ct))break;
                        await Send(new(StreamStage.Ready,Port:port,Cert:Cert,Client:Client));
                    }
                    else if(ask.Step==StreamStage.Go)
                    {
                        if(Client is not {Length:>0} own||own!=ask.Client)throw new InvalidDataException("Streaming pairing does not match.");
                        if(!await Set(true,ct))break;
                        await Send(new(StreamStage.Go,Port:port));
                    }
                    // Asked only by a Controller that knows the answer. It lasts until the session ends.
                    else if(ask.Step==StreamStage.Monitors)
                        monitors??=new MonitorWatch(launch,At("sunshine.log"),all=>Send(new(StreamStage.Monitors,Monitors:all)),showing).Run(end.Token);
                    else throw new InvalidDataException();
                }
                if(ready)Stop();
            }
        }
        finally
        {
            end.Cancel();
            if(monitors!=null)await monitors.ContinueWith(t=>_=t.Exception,TaskScheduler.Default);
            // If access cannot be switched off, stop Sunshine. It restarts closed.
            using var limit=new CancellationTokenSource(5000);
            bool closed=false;
            try{closed=!ready||await Close(limit.Token);}catch(OperationCanceledException){}
            if(!closed)Stop();
            _=reading;_=next.ContinueWith(t=>_=t.Exception,TaskScheduler.Default);
        }
    }
    async Task<bool> Pair(string pin,string address,CancellationToken ct)
    {
        for(long since=Environment.TickCount64;Environment.TickCount64-since<30000;await Task.Delay(250,ct))
        {
            if((await Call("api/pin",null,ct))?["pairings"] is not JsonArray list)continue;
            // Only a request from the PC that holds this Lantern session counts.
            var mine=list.Where(p=>(string?)p?["address"]==address).ToArray();
            if(mine.Length!=1)continue;
            if(!Done(await Call("api/pin",new{pairing_id=(string?)mine[0]!["id"],pin,name="Lantern Controller"},ct)))return false;
            for(int i=0;i<20;i++,await Task.Delay(150,ct))if(Client!="")return true;
            return false;
        }
        return false;
    }
    public void Dispose()=>Stop();
}
