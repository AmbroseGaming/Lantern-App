using System.IO.Pipes;
using System.Security.Principal;

namespace Lantern;

// Chat for the person at this PC. The service holds the connection, this only shows it.
sealed partial class Station
{
    readonly ToolStripMenuItem chatItem=new("Chat…");
    readonly CancellationTokenSource chatEnd=new();
    readonly SemaphoreSlim chatWriting=new(1,1);
    readonly HashSet<string> announced=[];
    NamedPipeClientStream? chatPipe;
    ChatView? chat;
    ChatWindow? chatWindow;
    bool chatStarted;
    void InitChat(bool interactive)
    {
        menu.Items.Add(chatItem);
        menu.Items.Add(new ToolStripSeparator());
        chatItem.Click+=(_,_)=>OpenChat();
        tray.BalloonTipClicked+=(_,_)=>{if(chat?.Lines.Any(l=>!l.Mine&&!l.Done)==true)OpenChat();};
        Disposed+=(_,_)=>{chatEnd.Cancel();chatWindow?.Dispose();};
        ShowChat();
        if(interactive)FollowChat();
    }
    // Runs on the window's thread. It connects again whenever the service was away.
    async void FollowChat()
    {
        var ct=chatEnd.Token;
        while(!ct.IsCancellationRequested)
        {
            try
            {
                using var pipe=new NamedPipeClientStream(".",Agent.PipeName,PipeDirection.InOut,PipeOptions.Asynchronous,TokenImpersonationLevel.Identification);
                await pipe.ConnectAsync(700,ct);
                await pipe.WriteAsync("chat\n"u8.ToArray(),ct);
                chatPipe=pipe;
                ShareWallpaper(pipe);
                while(true)
                {
                    chat=await ChatWire.Read<ChatView>(pipe,ct,8*1024*1024);
                    ShowChat();
                    Announce(chat);
                }
            }
            catch(Exception ex)when(ex is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException){}
            chatPipe=null;chat=null;
            if(ct.IsCancellationRequested||IsDisposed)return;
            ShowChat();
            try{await Task.Delay(3000,ct);}catch(OperationCanceledException){return;}
        }
    }
    // The Controller shows it on this PC's card. A new service has not seen it yet.
    async void ShareWallpaper(NamedPipeClientStream pipe)
    {
        string sent="";
        try
        {
            while(chatPipe==pipe&&!IsDisposed)
            {
                string now=await Task.Run(Wallpaper.Stamp);
                if(now!=sent&&await Task.Run(Wallpaper.Read) is {} picture&&chatPipe==pipe){Tell(new(Picture:picture));sent=now;}
                await Task.Delay(30_000,chatEnd.Token);
            }
        }
        catch(Exception ex)when(ex is OperationCanceledException or ObjectDisposedException or System.Runtime.InteropServices.ExternalException){}
    }
    async void Tell(ChatSay say)
    {
        if(chatPipe is not {} pipe)return;
        try
        {
            await chatWriting.WaitAsync(chatEnd.Token);
            try{await ChatWire.Write(pipe,say,chatEnd.Token);}finally{chatWriting.Release();}
        }
        catch(Exception ex)when(ex is IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException){}
    }
    string? Say(string text)
    {
        if(ChatLog.Clean(text)==null)return $"Write a message of up to {ChatLog.MaxText:N0} characters.";
        if(chat==null||chatPipe==null)return "The Lantern service is not running. Try again in a moment.";
        if(chat.Controller==null)return "Set up remote access first.";
        if(chat.Lines.Count(l=>l.Mine&&!l.Done)>=ChatLog.MaxWaiting)return "Too many messages are still waiting to be delivered.";
        Tell(new(text));
        return null;
    }
    void Announce(ChatView now)
    {
        var fresh=now.Lines.Where(l=>!l.Mine&&!l.Done&&announced.Add(l.Id)).ToArray();
        bool start=!chatStarted;
        chatStarted=true;
        if(fresh.Length==0||chatWindow!=null&&Form.ActiveForm==chatWindow)return;
        tray.ShowBalloonTip(8000,"Message from "+now.Controller,start&&fresh.Length>1?$"{fresh.Length} new messages":ChatWindow.Preview(fresh[^1].Text),ToolTipIcon.None);
    }
    void ShowChat()
    {
        int unread=chat?.Lines.Count(l=>!l.Mine&&!l.Done)??0;
        string name=chat?.Controller??"your Controller";
        chatItem.Text=$"Chat with {name}"+(unread==0?"…":$"  •  {unread} new");
        chatButton.Text="Chat with "+name;
        chatButton.About=chat?.Controller==null?"Available when remote access is set up":unread==0?"No new messages":unread==1?"1 new message":$"{unread} new messages";
        chatButton.News=unread>0;
        chatItem.Enabled=chatButton.Enabled=chat?.Controller!=null;
        if(chatWindow==null)return;
        chatWindow.Display(chat?.Lines??[],chat switch{
            null=>"The Lantern service is not running.",
            {Problem:{} problem}=>problem,
            {Online:true}=>"Connected",
            _=>$"Not connected. Messages are delivered when Lantern is open on {name}."});
    }
    void OpenChat()
    {
        if(chat?.Controller is not {} name)return;
        if(chatWindow!=null)
        {
            if(chatWindow.WindowState==FormWindowState.Minimized)chatWindow.WindowState=FormWindowState.Normal;
            chatWindow.Activate();
            return;
        }
        chatWindow=new(name,Say,()=>Tell(new(Read:true)));
        chatWindow.FormClosed+=(_,_)=>{var old=chatWindow;chatWindow=null;old?.Dispose();};
        ShowChat();
        chatWindow.Show();
    }
}
