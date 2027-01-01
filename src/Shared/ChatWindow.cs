using System.Runtime.InteropServices;

namespace Lantern;

// The conversation with one PC. Both programs use the same window.
internal sealed class ChatWindow : SupportForm
{
    [StructLayout(LayoutKind.Sequential)] struct Flash{public int Size;public nint Window;public int Flags,Count,Timeout;}
    [DllImport("user32.dll")] static extern bool FlashWindowEx(ref Flash info);
    static readonly Color Quiet=Shelf.Muted;
    readonly string other;
    readonly Func<string,string?> say;
    readonly Action read;
    readonly Talk talk;
    readonly TextBox entry;
    readonly Button send;
    readonly Label state;
    ChatLine[]? shown;
    string about="";
    // Say returns what went wrong, or null once the message is accepted.
    internal ChatWindow(string name,Func<string,string?> onSay,Action onRead):base("Chat with "+name,560)
    {
        other=name;say=onSay;read=onRead;
        Place(new IconTile(Shelf.Chat,Accent,Shelf.DarkPurple),24,Y,44,44);
        Place(new Label{Text=name,UseMnemonic=false,AutoEllipsis=true,Font=new Font("Segoe UI",14.5f,FontStyle.Bold),ForeColor=Color.White},81,Y-3,455,28);
        state=Place(new Label{UseMnemonic=false,AutoEllipsis=true,ForeColor=Quiet},83,Y+25,453,22);
        Y+=44+12;
        talk=Block(new Talk{AccessibleName="Conversation"},380,14);
        talk.SetBounds(12,talk.Top,536,380);
        entry=Place(new TextBox{AccessibleName="Write a message",Multiline=true,ForeColor=Color.White},40,Y+13,416,38);
        Shelf.Field(entry,null,38,16);
        entry.Height=38;
        entry.MaxLength=ChatLog.MaxText;entry.AcceptsReturn=true;
        send=Action("",484,Y+6,52,(_,_)=>Send(),true,Shelf.Stage);send.Height=52;send.AccessibleName="Send";
        End(60);
        entry.KeyDown+=(_,e)=>{
            if(e.KeyCode is Keys.PageUp or Keys.PageDown){talk.Turn(e.KeyCode==Keys.PageDown);e.SuppressKeyPress=true;return;}
            // Shift+Enter starts a new line.
            if(e.KeyCode!=Keys.Enter||e.Shift||e.Control||e.Alt)return;
            e.SuppressKeyPress=true;Send();
        };
        entry.TextChanged+=(_,_)=>send.Enabled=!string.IsNullOrWhiteSpace(entry.Text);
        send.Enabled=false;
        Activated+=(_,_)=>Seen();
        Shown+=(_,_)=>{entry.Focus();talk.ToEnd();};
        ActiveControl=entry;
    }
    void Send()
    {
        if(string.IsNullOrWhiteSpace(entry.Text))return;
        if(say(entry.Text) is {} problem){state.Text=problem;state.ForeColor=Shelf.Amber;return;}
        state.Text=about;state.ForeColor=Quiet;
        entry.Clear();entry.Focus();
    }
    void Seen(){if(ActiveForm==this&&shown?.Any(l=>!l.Mine&&!l.Done)==true)read();}
    internal void Display(ChatLine[] lines,string text)
    {
        if(IsDisposed)return;
        if(text!=about){about=text;state.Text=text;state.ForeColor=Quiet;}
        if(shown!=null&&shown.SequenceEqual(lines))return;
        bool news=lines.LastOrDefault(l=>!l.Mine&&!l.Done) is {} last&&shown?.Any(l=>l.Id==last.Id)==false;
        shown=lines;
        talk.Display(lines);
        Seen();
        if(news&&Visible&&ActiveForm!=this)
        {
            // Until the window comes to the front. Never takes the keyboard from someone.
            var info=new Flash{Size=Marshal.SizeOf<Flash>(),Window=Handle,Flags=15,Count=int.MaxValue};
            FlashWindowEx(ref info);
        }
    }
    internal static string Preview(string text)
    {
        text=text.Replace('\n',' ');
        return text.Length<=120?text:text[..120]+"…";
    }
    internal static void CheckUi(string picture)
    {
        void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Chat window: "+what);}
        var said=new List<string>();
        string? answer=null;
        using var form=new ChatWindow("STUDY-PC",t=>{if(answer==null)said.Add(t);return answer;},()=>{}){Opacity=0,ShowInTaskbar=false};
        form.Show();
        form.Display([],"Connected");
        Require(form.talk.Text.StartsWith("No messages")&&!form.send.Enabled,"starts empty");
        var now=DateTimeOffset.Now;
        form.Display([new("1",now.AddDays(-1),false,"Is the printer on?",true),new("2",now.AddMinutes(-3),true,"Yes, try it again.",true),
            new("3",now.AddMinutes(-2),false,"It works now. Thank you!\nDinner in ten minutes 🍝"),new("4",now,true,"On my way.")],"Not connected");
        Require(form.talk.Text.Contains("Thank you!")&&form.talk.Text.Split("not delivered yet").Length==2,"shows the conversation");
        form.entry.Text="Hello";answer="No room.";form.send.PerformClick();
        Require(form.entry.Text=="Hello"&&form.state.Text=="No room.","keeps a message that was not accepted");
        answer=null;form.send.PerformClick();
        Require(said.SequenceEqual(["Hello"])&&form.entry.Text==""&&!form.send.Enabled&&form.state.Text=="Not connected","sends once");
        Require(form.talk.Bottom<=form.entry.Top&&form.entry.Right<=form.send.Left&&form.send.Bottom<=form.ClientSize.Height,"layout");
        Application.DoEvents();
        using var shot=new Bitmap(form.Width,form.Height);
        form.DrawToBitmap(shot,new Rectangle(Point.Empty,shot.Size));
        shot.Save(picture);
    }
}

// The messages, each in a bubble. Lines of this PC are on the right.
internal sealed class Talk : Panel
{
    enum Kind{Day,Note,Mine,Theirs}
    sealed record Part(Kind Kind,string Text,string Below){internal Rectangle Box;internal int Top,Bottom;}
    readonly List<Part> parts=[];
    readonly ContextMenuStrip menu=Shelf.Dress(new ContextMenuStrip());
    string copied="";
    int laid=-1;
    int S(int v)=>Shelf.S(this,v);
    internal Talk()
    {
        DoubleBuffered=true;AutoScroll=true;BackColor=Shelf.Back;
        Shelf.DarkBars(this);
        menu.Items.Add("Copy",null,(_,_)=>{try{Clipboard.SetText(copied);}catch(ExternalException){}});
        MouseUp+=(_,e)=>{
            if(e.Button!=MouseButtons.Right)return;
            var at=new Point(e.X,e.Y-AutoScrollPosition.Y);
            if(parts.FirstOrDefault(p=>p.Kind>=Kind.Mine&&p.Box.Contains(at)) is not {} p)return;
            copied=p.Text;menu.Show(this,e.Location);
        };
        SizeChanged+=(_,_)=>Arrange();
        ParentChanged+=(_,_)=>Arrange();
    }
    protected override void Dispose(bool disposing){if(disposing)menu.Dispose();base.Dispose(disposing);}
    internal void Display(ChatLine[] lines)
    {
        parts.Clear();
        if(lines.Length==0)parts.Add(new(Kind.Note,"No messages yet.",""));
        DateTime day=default;
        foreach(var line in lines)
        {
            var at=line.Time.LocalDateTime;
            if(at.Date!=day){day=at.Date;parts.Add(new(Kind.Day,day==DateTime.Today?"Today":day.ToString("D"),""));}
            parts.Add(new(line.Mine?Kind.Mine:Kind.Theirs,line.Text,at.ToString("t")+(line.Mine&&!line.Done?"  •  not delivered yet":"")));
        }
        Text=string.Join("\n",parts.Select(p=>p.Text+(p.Below==""?"":"\n"+p.Below)));
        AccessibleDescription=Text.Length>2000?Text[^2000..]:Text;
        laid=-1;Arrange();
        ToEnd();
        Invalidate();
    }
    const TextFormatFlags Wrap=TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix|TextFormatFlags.NoPadding|TextFormatFlags.TextBoxControl;
    void Arrange()
    {
        if(ClientSize.Width==laid||ClientSize.Width<S(200))return;
        laid=ClientSize.Width;
        int y=S(4),most=laid*66/100;
        foreach(var p in parts)
        {
            p.Top=y;
            if(p.Kind<Kind.Mine){p.Box=new(0,y,laid,S(24));y+=S(34);}
            else
            {
                var size=TextRenderer.MeasureText(p.Text,Font,new Size(most-S(28),0),Wrap);
                int wide=Math.Min(size.Width+2,most-S(28))+S(28);
                p.Box=new(p.Kind==Kind.Mine?laid-wide-S(16):S(12),y,wide,size.Height+S(18));
                y=p.Box.Bottom+S(28);
            }
            p.Bottom=y;
        }
        AutoScrollMinSize=new(0,y);
    }
    internal void ToEnd()=>AutoScrollPosition=new(0,AutoScrollMinSize.Height);
    internal void Turn(bool down)=>AutoScrollPosition=new(0,Math.Max(0,-AutoScrollPosition.Y+(down?1:-1)*ClientSize.Height*3/4));
    protected override void OnScroll(ScrollEventArgs e){base.OnScroll(e);Invalidate();}
    protected override void OnMouseWheel(MouseEventArgs e){base.OnMouseWheel(e);Invalidate();}
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;
        using var small=Shelf.Font(S(12));
        int off=AutoScrollPosition.Y;
        foreach(var p in parts)
        {
            if(p.Bottom+off<0||p.Top+off>Height)continue;
            var r=p.Box;r.Offset(0,off);
            if(p.Kind<Kind.Mine){Shelf.Text(g,p.Text,small,r,Shelf.Muted,TextFormatFlags.HorizontalCenter);continue;}
            bool mine=p.Kind==Kind.Mine;
            Shelf.Fill(g,r,S(14),mine?Color.FromArgb(76,56,120):Shelf.Lit);
            TextRenderer.DrawText(g,p.Text,Font,Rectangle.FromLTRB(r.X+S(14),r.Y+S(9),r.Right-S(12),r.Bottom),Color.White,Wrap);
            Shelf.Text(g,p.Below,small,new(mine?0:r.X+S(6),r.Bottom+S(2),mine?r.Right-S(6):laid-r.X-S(6),S(18)),Shelf.Muted,mine?TextFormatFlags.Right:TextFormatFlags.Left);
        }
    }
}
