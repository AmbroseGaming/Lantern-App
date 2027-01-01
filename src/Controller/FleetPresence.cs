using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Lantern;

// What the Controller knows about one system right now.
internal enum Health
{
    Checking,   // Just started looking
    Online,     // Ready to connect
    Paused,     // Running, but someone paused remote access there
    Outdated,   // An older Lantern is calling, which cannot check in
    Silent,     // Something answers at its address, but Lantern (or SSH) does not
    Gone,       // Nothing answers
    Restarting, // Asked to by this Controller, and not back yet
    Unknown     // The Controller cannot listen, so it cannot tell
}
internal sealed record HealthReport(Health State,DateTime? Seen=null,string? Address=null)
{
    internal bool NeedsChecking=>State is Health.Silent or Health.Gone;
}

// Listens for check-ins from paired PCs. It answers only packets that name a saved
// pairing, and the port is free whenever pairing or a new session needs it.
internal sealed class FleetPresence(Action changed,int port=0,bool loopback=false,Func<IPAddress,Task<bool>>? reach=null) : IDisposable
{
    internal const int Silence=30_000,Grace=15_000,Recheck=30_000;
    sealed class Entry(KnownPeer peer)
    {
        internal KnownPeer Peer=peer;
        internal long? Beat,Older,Asked;
        internal long Deaf,Back; // While it restarts: ignore its last calls until Deaf, expect it until Back
        internal AgentState State;
        internal string? Address;
        internal DateTime? Seen;
        internal bool? Answers;
        internal bool Asking;
        internal HealthReport Shown=new(Health.Checking);
        internal readonly List<(byte[] Number,IPEndPoint To)> Open=[];
    }
    readonly object sync=new();
    readonly Dictionary<string,Entry> entries=[];
    readonly Func<IPAddress,Task<bool>> answers=reach??Reach.Answers;
    string self="";
    UdpClient? socket;
    CancellationTokenSource? running;
    long since,ticked;
    bool blocked,busy;
    static long Now=>Environment.TickCount64;

    // The firewall rule is missing. A port that is not open yet stays closed until it is there.
    internal bool Blocked{get{lock(sync)return blocked;}set{lock(sync)blocked=value;Review();}}
    internal bool PortBusy{get{lock(sync)return busy;}}
    internal bool Listening{get{lock(sync)return socket!=null;}}

    internal void Follow(string pin,IEnumerable<KnownPeer> peers,IReadOnlyDictionary<string,DateTime>? seen=null)
    {
        lock(sync)
        {
            self=pin;
            var next=peers.ToDictionary(p=>p.Pin);
            foreach(string gone in entries.Keys.Where(k=>!next.ContainsKey(k)).ToArray())entries.Remove(gone);
            foreach(var p in next.Values)
            {
                if(entries.TryGetValue(p.Pin,out var e)){e.Peer=p;continue;}
                entries[p.Pin]=e=new(p);
                if(seen!=null&&seen.TryGetValue(p.Pin,out var at))e.Seen=at;
                e.Shown=new(Health.Checking,e.Seen);
            }
        }
    }
    internal HealthReport Look(string pin){lock(sync)return entries.TryGetValue(pin,out var e)?e.Shown:new(Health.Checking);}
    internal Dictionary<string,DateTime> Seen(){lock(sync)return entries.Where(e=>e.Value.Seen!=null).ToDictionary(e=>e.Key,e=>e.Value.Seen!.Value);}

    // An authenticated session is stronger evidence than a check-in.
    internal void Met(string pin,string? address=null)
    {
        lock(sync)if(entries.TryGetValue(pin,out var e)){e.Beat=Now;e.State=AgentState.Ready;e.Seen=DateTime.Now;e.Deaf=e.Back=0;e.Address=address??e.Address;}
        Review();
    }

    // It installs something, so it goes away and comes back by itself.
    internal void Installing(string pin)
    {
        lock(sync)if(entries.TryGetValue(pin,out var e)){e.Beat=e.Older=null;e.Deaf=Now+4_000;e.Back=Now+300_000;}
        Review();
    }
    // The PC still calls for a moment before it goes down. That does not mean that it is back.
    internal void Restarting(string pin,bool whole)
    {
        lock(sync)if(entries.TryGetValue(pin,out var e)){e.Beat=e.Older=null;e.Deaf=Now+(whole?20_000:4_000);e.Back=Now+(whole?600_000:90_000);}
        Review();
    }

    internal void Start()
    {
        CancellationToken ct;
        lock(sync)
        {
            if(running!=null)return;
            running=new();ct=running.Token;
            since=ticked=Now;
            foreach(var e in entries.Values){e.Asked=null;e.Answers=null;}
            Bind();
        }
        _=Listen(ct);
        _=Tick(ct);
    }
    // The port is free when this returns. Cards keep their last state until Start.
    internal void Stop()
    {
        lock(sync)
        {
            running?.Cancel();running=null;
            socket?.Dispose();socket=null;
            foreach(var e in entries.Values)e.Open.Clear();
        }
    }
    public void Dispose()=>Stop();

    // Asks every system again now instead of waiting for the next round.
    internal void CheckNow()
    {
        lock(sync)
        {
            if(running==null)return;
            foreach(var e in entries.Values)e.Asked=null;
        }
        Ask();
    }

    void Bind()
    {
        if(blocked&&!loopback){busy=false;return;}
        var udp=new UdpClient(AddressFamily.InterNetwork);
        try
        {
            udp.ExclusiveAddressUse=true;
            udp.Client.Bind(new IPEndPoint(loopback?IPAddress.Loopback:IPAddress.Any,port==0?Probes.Port:port));
            socket=udp;busy=false;
        }
        catch(SocketException){udp.Dispose();socket=null;busy=true;}
    }
    async Task Listen(CancellationToken ct)
    {
        while(!ct.IsCancellationRequested)
        {
            UdpClient? udp;
            lock(sync)
            {
                if(ct.IsCancellationRequested)return;
                if(socket==null){Bind();if(socket!=null)since=Now;}
                udp=socket;
            }
            try
            {
                while(udp!=null)
                {
                    UdpReceiveResult packet;
                    // Windows reports a closed port on the other PC here. It is not our error.
                    try{packet=await udp.ReceiveAsync(ct);}
                    catch(SocketException ex)when(ex.SocketErrorCode==SocketError.ConnectionReset){continue;}
                    try{if(Hear(udp,packet))Review();}
                    catch(SocketException){}
                }
            }
            catch(Exception ex)when(ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                if(ct.IsCancellationRequested)return;
                lock(sync){if(socket==udp)socket=null;}
                udp?.Dispose();
            }
            try{await Task.Delay(5000,ct);}catch(OperationCanceledException){return;}
        }
    }
    bool Hear(UdpClient udp,UdpReceiveResult packet)
    {
        var data=packet.Buffer;
        var from=packet.RemoteEndPoint;
        if(data.Length is <Probes.Size or >CheckInProof.MaxSize)return false;
        lock(sync)
        {
            if(udp!=socket)return false;
            if(data.Length>Probes.Size)
            {
                foreach(var e in entries.Values)
                {
                    int at=e.Open.FindIndex(o=>o.To.Equals(from)&&data.AsSpan(4,Probes.NonceSize).SequenceEqual(o.Number));
                    if(at<0)continue;
                    var number=e.Open[at].Number;
                    e.Open.RemoveAt(at); // One answer for each number.
                    if(CheckInProof.Verify(data,number,e.Peer.Pin,self) is not {} state)return false;
                    if(Now<e.Deaf)return false;
                    e.Back=0;
                    e.Beat=Now;e.Seen=DateTime.Now;
                    e.State=state;
                    e.Address=from.Address.ToString();
                    return true;
                }
                return false;
            }
            if(!LocalAddress.Available().Any(a=>a.Permits(from.Address)))return false;
            foreach(var e in entries.Values)
            {
                if(Probes.Matches(data,"LHQ1"u8,e.Peer.Pin,self))
                {
                    var number=RandomNumberGenerator.GetBytes(Probes.NonceSize);
                    if(e.Open.Count>=4)e.Open.RemoveAt(0);
                    e.Open.Add((number,from));
                    var ask=Probes.Packet("LHP1"u8,number,self,e.Peer.Pin);
                    udp.Send(ask,ask.Length,from);
                    return false;
                }
                // The service asking whether a session is wanted. Versions without check-ins send only this.
                if(Probes.Matches(data,"LSQ1"u8,e.Peer.Pin,self)){e.Older=Now;return true;}
            }
        }
        return false;
    }

    async Task Tick(CancellationToken ct)
    {
        try
        {
            Ask();
            while(true)
            {
                await Task.Delay(1000,ct);
                lock(sync)
                {
                    // This PC slept. Give everyone time to call before reporting them missing.
                    if(Now-ticked>10_000){since=Now;foreach(var e in entries.Values){e.Asked=null;e.Answers=null;}}
                    ticked=Now;
                }
                Ask();
                Review();
            }
        }
        catch(OperationCanceledException){}
    }
    // A direct ping tells a PC that is off from one where only Lantern is not running.
    void Ask()
    {
        Entry[] due;
        lock(sync)
        {
            due=running==null?[]:entries.Values.Where(e=>!e.Asking&&(e.Asked==null||Now-e.Asked>Recheck&&!Recent(e.Beat))).ToArray();
            foreach(var e in due){e.Asking=true;e.Asked=Now;}
        }
        foreach(var e in due)_=One(e);
        async Task One(Entry e)
        {
            bool found=false;
            try{found=await answers(IPAddress.Parse(e.Address??e.Peer.Address)).ConfigureAwait(false);}
            catch(Exception ex)when(ex is not OutOfMemoryException){}
            lock(sync){e.Asking=false;e.Answers=found;}
            Review();
        }
    }
    static bool Recent(long? at)=>at is {} t&&Now-t<Silence;
    void Review()
    {
        bool any=false;
        lock(sync)
        {
            if(running==null)return;
            foreach(var e in entries.Values)
            {
                var state=Recent(e.Beat)?e.State==AgentState.Paused?Health.Paused:Health.Online:
                    Now<e.Back?Health.Restarting:
                    Now-since<Grace?Health.Checking:
                    Recent(e.Older)?Health.Outdated:
                    blocked||socket==null?Health.Unknown:
                    e.Answers switch{true=>Health.Silent,false=>Health.Gone,_=>Health.Checking};
                if(state==Health.Outdated)e.Seen=DateTime.Now;
                var next=new HealthReport(state,e.Seen,e.Address);
                // The time of the last check-in moves constantly. Only a visible change matters.
                any|=next with{Seen=null}!=e.Shown with{Seen=null};
                e.Shown=next;
            }
        }
        if(any)changed();
    }
}

internal static class Reach
{
    [DllImport("iphlpapi.dll")] static extern int SendARP(uint to,uint from,byte[] mac,ref int length);
    // Windows often blocks ping, but a PC on the same network still has to answer ARP.
    // A sleeping PC can answer too, and so can another device that took over the address.
    internal static async Task<bool> Answers(IPAddress address)
    {
        try
        {
            using var ping=new Ping();
            if((await ping.SendPingAsync(address,1000).ConfigureAwait(false)).Status==IPStatus.Success)return true;
        }
        catch(PingException){}
        return await Task.Run(()=>{
            var mac=new byte[8];
            int length=mac.Length;
            return SendARP(BitConverter.ToUInt32(address.GetAddressBytes()),0,mac,ref length)==0&&length>0;
        }).ConfigureAwait(false);
    }
}

// A Linux system that Lantern reaches over SSH. It needs nothing installed.
internal sealed record SshSystem(string Name,string Host,int Port=22,bool Nas=false,bool Games=false)
{
    internal string Address=>Port==22?Host:Host.Contains(':')?$"[{Host}]:{Port}":$"{Host}:{Port}";
    internal static SshSystem Parse(string name,string host,string port)
    {
        name=name.Trim();host=host.Trim();
        if(name.Length is <1 or >63||name.Any(char.IsControl))throw new InvalidDataException("Enter a name of up to 63 characters.");
        if(host.Length>253||Uri.CheckHostName(host)==UriHostNameType.Unknown)throw new InvalidDataException("Enter a host name or IP address, without a user name or port.");
        if(!int.TryParse(port.Trim(),System.Globalization.NumberStyles.None,null,out int number)||number is <1 or >65535)throw new InvalidDataException("Enter a port from 1 to 65535. SSH normally uses 22.");
        return new(name,host,number);
    }
}
internal static class SshCheck
{
    // Whether the system is on. It uses ping or ARP, and leaves SSH alone: servers can count a call that ends without
    // a sign-in as an attack, and then turn this PC away. A NAS did (0.43.1).
    internal static async Task<bool> Look(SshSystem system,CancellationToken ct)
    {
        try
        {
            foreach(var a in (await Dns.GetHostAddressesAsync(system.Host,AddressFamily.InterNetwork,ct)).Take(2))
                if(await Reach.Answers(a))return true;
        }
        catch(SocketException){}
        ct.ThrowIfCancellationRequested();
        return false;
    }
    // The online check up to 0.43.0. Only the tests still use it, to show what it sets off.
    // A server greets first. Lantern reads the greeting, introduces itself and leaves
    // without signing in, so no user name, password or key is involved.
    internal static async Task<Health> Test(SshSystem system,CancellationToken ct,int limit=8000)
    {
        using var wait=CancellationTokenSource.CreateLinkedTokenSource(ct);
        wait.CancelAfter(limit);
        bool connected=false;
        try
        {
            using var tcp=new TcpClient();
            await tcp.ConnectAsync(system.Host,system.Port,wait.Token);
            connected=true;
            var stream=tcp.GetStream();
            var data=new byte[4096];
            int used=0;
            while(used<data.Length)
            {
                int read=await stream.ReadAsync(data.AsMemory(used),wait.Token);
                if(read==0)break;
                used+=read;
                // Other lines may come before the version line.
                foreach(var line in Encoding.ASCII.GetString(data,0,used).Split('\n').SkipLast(1))
                    if(line.StartsWith("SSH-2.0-")||line.StartsWith("SSH-1.99-"))
                    {
                        try{await stream.WriteAsync("SSH-2.0-Lantern\r\n"u8.ToArray(),wait.Token);}catch(IOException){}
                        return Health.Online;
                    }
            }
            return Health.Silent;
        }
        catch(SocketException ex)when(ex.SocketErrorCode==SocketError.ConnectionRefused){return Health.Silent;}
        catch(Exception ex)when(ex is SocketException or IOException or OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            return connected?Health.Silent:Health.Gone;
        }
    }
}
