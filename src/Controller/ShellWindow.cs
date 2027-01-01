using System.Runtime.InteropServices;
using System.Text;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Lantern;

// Draws a Terminal and turns keys and the mouse into what programs on the other side expect.
internal sealed class TerminalView : Control
{
    [DllImport("uxtheme.dll",CharSet=CharSet.Unicode)] static extern int SetWindowTheme(nint window,string? app,string? id);
    static readonly Color Paper=Color.FromArgb(14,15,23),Letters=Color.FromArgb(228,228,238),Chosen=Color.FromArgb(84,64,122);
    static readonly Color[] Palette=MakePalette();
    readonly Terminal terminal;
    readonly object sync;
    readonly VScrollBar bar=new(){Dock=DockStyle.Right,Cursor=Cursors.Default,TabStop=false};
    readonly ContextMenuStrip menu=Shelf.Dress(new ContextMenuStrip());
    readonly Font[] fonts=new Font[4];
    Size cell;
    int back; // How many lines above the newest ones the view is.
    int wheel;
    (long Line,int Column)? from,to; // Line counts from the first line ever, so new output does not move the selection.
    bool dragging,live=true;
    string pending="";
    internal Action<string> Send=_=>{};
    // Asks before a key that can stop, freeze or end the program there. Null lets every key through.
    internal Func<string,bool>? Guard;
    internal static string? Risky(char c)=>c switch{'\x03'=>"Ctrl+C",'\x04'=>"Ctrl+D",'\x13'=>"Ctrl+S",'\x1a'=>"Ctrl+Z",'\x1c'=>"Ctrl+\\",_=>null};
    internal void Press(char c)
    {
        if(Guard!=null&&Risky(c) is {} key&&!Guard(key))return;
        Type(c switch{'\b'=>"\x7f",'\x7f'=>"\b",_=>c.ToString()});
    }
    internal Action<int,int> Sized=(_,_)=>{};
    int S(int v)=>v*DeviceDpi/96;
    static Color[] MakePalette()
    {
        var p=new Color[256];
        int[] first=[0x2B2C3B,0xFF6B7F,0x6ADCB5,0xFFC566,0x7AA2FF,0xC8A6FF,0x5FD3E8,0xD5D5E3,0x6C6E88,0xFF93A2,0x93F0CF,0xFFDB99,0xA5C0FF,0xDCC6FF,0x95E6F5,0xFFFFFF];
        for(int i=0;i<16;i++)p[i]=Color.FromArgb(unchecked((int)0xFF000000)|first[i]);
        static int Step(int v)=>v==0?0:55+40*v;
        for(int i=0;i<216;i++)p[16+i]=Color.FromArgb(Step(i/36),Step(i/6%6),Step(i%6));
        for(int i=0;i<24;i++)p[232+i]=Color.FromArgb(8+10*i,8+10*i,8+10*i);
        return p;
    }
    internal TerminalView(Terminal terminal,object sync)
    {
        this.terminal=terminal;this.sync=sync;
        Dock=DockStyle.Fill;BackColor=Paper;Cursor=Cursors.IBeam;TabStop=true;AccessibleName="Command line";AccessibleRole=AccessibleRole.Text;
        SetStyle(ControlStyles.AllPaintingInWmPaint|ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw|ControlStyles.Selectable,true);
        Controls.Add(bar);
        bar.HandleCreated+=(_,_)=>_=SetWindowTheme(bar.Handle,"DarkMode_Explorer",null);
        bar.Scroll+=(_,e)=>{lock(sync)back=Math.Max(0,terminal.History-e.NewValue);Invalidate();};
        MakeFonts();
    }
    void MakeFonts()
    {
        string name="Consolas";
        using(var test=new Font("Cascadia Mono",11))if(test.Name=="Cascadia Mono")name=test.Name;
        for(int i=0;i<4;i++){fonts[i]?.Dispose();fonts[i]=new(name,(float)Math.Round(11f*DeviceDpi/72),((i&1)!=0?FontStyle.Bold:0)|((i&2)!=0?FontStyle.Italic:0),GraphicsUnit.Pixel);}
        var ten=TextRenderer.MeasureText(new string('M',10),fonts[0],Size.Empty,Flags);
        cell=new(Math.Max(1,ten.Width/10),Math.Max(1,ten.Height+S(1)));
    }
    const TextFormatFlags Flags=TextFormatFlags.NoPadding|TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine|TextFormatFlags.PreserveGraphicsClipping;
    protected override void OnDpiChangedAfterParent(EventArgs e){base.OnDpiChangedAfterParent(e);MakeFonts();Fit();}
    protected override void OnResize(EventArgs e){base.OnResize(e);if(IsHandleCreated&&Width>0&&cell.Width>0)Fit();}
    protected override void OnHandleCreated(EventArgs e){base.OnHandleCreated(e);Fit();}
    internal void Fit()
    {
        int columns=Math.Clamp((Width-bar.Width-S(12))/cell.Width,10,1000),rows=Math.Clamp((Height-S(8))/cell.Height,3,500);
        lock(sync)
        {
            if(columns==terminal.Columns&&rows==terminal.Rows)return;
            terminal.Resize(columns,rows);
            from=to=null;back=0;
        }
        Sized(columns,rows);
        Updated();
    }
    internal void End(){live=false;Invalidate();}
    // Called on the window's thread after new output.
    long seen;
    internal void Updated()
    {
        lock(sync)
        {
            // Someone who scrolled up keeps seeing the same lines.
            long total=terminal.Dropped+terminal.History;
            if(back>0)back=(int)Math.Clamp(back+total-seen,0,terminal.History);
            seen=total;
            if(terminal.Alternate)back=0;
            int most=terminal.Alternate?0:terminal.History;
            bar.Enabled=most>0;
            bar.Maximum=most+terminal.Rows-1;bar.LargeChange=Math.Max(1,terminal.Rows);bar.SmallChange=1;
            bar.Value=Math.Clamp(most-back,0,Math.Max(0,most));
        }
        Invalidate();
    }
    void Look(int lines)
    {
        lock(sync)back=terminal.Alternate?0:Math.Clamp(back+lines,0,terminal.History);
        Updated();
    }
    static Color Pick(int code,Color none)=>code<0?none:code>=0x1000000?Color.FromArgb(unchecked((int)0xFF000000)|code&0xFFFFFF):Palette[code];
    (Color Fore,Color Back) Colors(Look look)
    {
        var fore=Pick((look.Ink&Ink.Bold)!=0&&look.Fore is >=0 and <8?look.Fore+8:look.Fore,Letters);
        var behind=Pick(look.Back,Paper);
        if((look.Ink&Ink.Reverse)!=0)(fore,behind)=(behind,fore);
        if((look.Ink&Ink.Dim)!=0)fore=Color.FromArgb((fore.R+behind.R)/2,(fore.G+behind.G)/2,(fore.B+behind.B)/2);
        if((look.Ink&Ink.Hidden)!=0)fore=behind;
        return (fore,behind);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;
        g.Clear(Paper);
        int x0=S(6),y0=S(4);
        lock(sync)
        {
            int first=terminal.History-back;
            var text=new StringBuilder();
            for(int row=0;row<terminal.Rows;row++)
            {
                var line=terminal[first+row];
                long number=terminal.Dropped+first+row;
                int y=y0+row*cell.Height;
                for(int start=0;start<line.Length;)
                {
                    var look=line[start].Look;
                    bool picked=Selected(number,start);
                    text.Clear();
                    int end=start;
                    // Plain letters go together. Everything else gets its own place, so that columns stay straight.
                    bool plain=line[start].Rune is >=0x20 and <0x7f;
                    while(end<line.Length&&line[end].Look==look&&Selected(number,end)==picked)
                    {
                        int r=line[end].Rune;
                        if(r is >=0x20 and <0x7f!=plain)break;
                        if(r!=0)text.Append(new Rune(r).ToString());
                        end++;
                        if(!plain){if(end<line.Length&&line[end].Rune==0)end++;break;}
                    }
                    var (fore,behind)=Colors(look);
                    if(picked){behind=Chosen;fore=Color.White;}
                    var area=new Rectangle(x0+start*cell.Width,y,(end-start)*cell.Width,cell.Height);
                    if(behind!=Paper)using(var fill=new SolidBrush(behind))g.FillRectangle(fill,area);
                    string s=text.ToString();
                    if(s.AsSpan().Trim(' ').Length>0)
                    {
                        if(plain||!Line(g,s,area,fore))
                            TextRenderer.DrawText(g,s,fonts[((look.Ink&Ink.Bold)!=0?1:0)|((look.Ink&Ink.Italic)!=0?2:0)],area.Location,fore,Flags);
                    }
                    if((look.Ink&(Ink.Underline|Ink.Strike))!=0)
                    {
                        using var pen=new Pen(fore,S(1));
                        if((look.Ink&Ink.Underline)!=0)g.DrawLine(pen,area.Left,area.Bottom-S(2),area.Right-1,area.Bottom-S(2));
                        if((look.Ink&Ink.Strike)!=0)g.DrawLine(pen,area.Left,area.Top+area.Height/2,area.Right-1,area.Top+area.Height/2);
                    }
                    start=end;
                }
            }
            if(terminal.ShowCursor&&live&&terminal.Row+back<terminal.Rows)
            {
                var spot=terminal[terminal.History+terminal.Row][terminal.Column];
                var at=new Rectangle(x0+terminal.Column*cell.Width,y0+(terminal.Row+back)*cell.Height,cell.Width*(spot.Rune>0&&Terminal.Width(spot.Rune)==2?2:1),cell.Height);
                if(Focused)
                {
                    using var fill=new SolidBrush(FileLook.Accent);
                    g.FillRectangle(fill,at);
                    if(spot.Rune>0x20)TextRenderer.DrawText(g,new Rune(spot.Rune).ToString(),fonts[0],at.Location,Paper,Flags);
                }
                else{using var pen=new Pen(FileLook.Accent);g.DrawRectangle(pen,at.X,at.Y,at.Width-1,at.Height-1);}
            }
        }
    }
    // Common lines are drawn from edge to edge, because letters would leave gaps between rows.
    static bool Line(Graphics g,string s,Rectangle a,Color color)
    {
        // Left, right, up, down.
        int arms=s switch{"─"=>12,"│"=>3,"┌" or "╭"=>5,"┐" or "╮"=>9,"└" or "╰"=>6,"┘" or "╯"=>10,"├"=>7,"┤"=>11,"┬"=>13,"┴"=>14,"┼"=>15,_=>0};
        if(arms==0&&s!="█")return false;
        using var fill=new SolidBrush(color);
        if(s=="█"){g.FillRectangle(fill,a);return true;}
        int thick=Math.Max(1,a.Width/8),x=a.X+(a.Width-thick)/2,y=a.Y+(a.Height-thick)/2;
        if((arms&8)!=0)g.FillRectangle(fill,a.X,y,x+thick-a.X,thick);
        if((arms&4)!=0)g.FillRectangle(fill,x,y,a.Right-x,thick);
        if((arms&2)!=0)g.FillRectangle(fill,x,a.Y,thick,y+thick-a.Y);
        if((arms&1)!=0)g.FillRectangle(fill,x,y,thick,a.Bottom-y);
        return true;
    }

    // Selecting and copying.
    ((long Line,int Column) A,(long Line,int Column) B)? Range()
    {
        if(from is not {} a||to is not {} b||a==b)return null;
        return a.CompareTo(b)<=0?(a,b):(b,a);
    }
    bool Selected(long line,int column)=>Range() is {} r&&(line,column).CompareTo(r.A)>=0&&(line,column).CompareTo(r.B)<0;
    (long,int) Place(Point p)
    {
        int row=Math.Clamp((p.Y-S(4))/cell.Height,0,terminal.Rows-1),column=Math.Clamp((p.X-S(6)+cell.Width/2)/cell.Width,0,terminal.Columns);
        return (terminal.Dropped+terminal.History-back+row,column);
    }
    internal string Selection()
    {
        lock(sync)
        {
            if(Range() is not {} r)return "";
            var text=new StringBuilder();
            for(long n=Math.Max(r.A.Line,terminal.Dropped);n<=r.B.Line&&n-terminal.Dropped<terminal.Total;n++)
            {
                var line=terminal[(int)(n-terminal.Dropped)];
                int a=n==r.A.Line?r.A.Column:0,b=n==r.B.Line?Math.Min(r.B.Column,line.Length):line.Length;
                var part=new StringBuilder();
                for(int i=a;i<b;i++)if(line[i].Rune!=0)part.Append(new Rune(line[i].Rune).ToString());
                if(n>r.A.Line)text.Append("\r\n");
                text.Append(part.ToString().TrimEnd());
            }
            return text.ToString();
        }
    }
    internal void SelectAll(){lock(sync){from=(terminal.Dropped,0);to=(terminal.Dropped+terminal.Total-1,terminal.Columns);}Invalidate();}
    void Copy()
    {
        string text=Selection();
        if(text!="")try{Clipboard.SetText(text);}catch(ExternalException){}
        from=to=null;Invalidate();
    }
    void Paste()
    {
        string text;
        try{text=Clipboard.GetText();}catch(ExternalException){return;}
        Paste(text,(lines,first)=>LanternBox.Show(FindForm(),$"Paste {lines} lines?\n\nThe program there may run each line as a command right away.\n\nThe first one is:\n{first}","Lantern  •  Paste",
            MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes);
    }
    internal void Paste(string text,Func<int,string,bool> sure)
    {
        // Hidden control characters in copied text could otherwise act as keys.
        text=new(text.Replace("\r\n","\r").Replace('\n','\r').Where(c=>c is '\r' or '\t'||!char.IsControl(c)).ToArray());
        if(text==""||!live)return;
        bool marked;lock(sync)marked=terminal.BracketedPaste;
        // With this on, the shell waits for Enter after a paste.
        if(marked){Type("\x1b[200~"+text+"\x1b[201~");return;}
        var lines=text.Split('\r',StringSplitOptions.RemoveEmptyEntries);
        if(text.Contains('\r')&&!sure(lines.Length,lines.Length==0?"":lines[0].Length>120?lines[0][..120]+"…":lines[0]))return;
        Type(text);
    }
    void Type(string text)
    {
        from=to=null;
        if(back>0){back=0;Updated();}
        if(live)Send(text);
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if(e.Button!=MouseButtons.Left)return;
        lock(sync){from=Place(e.Location);to=e.Clicks==2?null:from;}
        dragging=e.Clicks!=2;
        if(e.Clicks==2)Word(e.Location);
        Invalidate();
    }
    void Word(Point p)
    {
        lock(sync)
        {
            int column=Math.Min(terminal.Columns-1,Math.Max(0,(p.X-S(6))/cell.Width));
            long line=Place(p).Item1;
            var cells=terminal[(int)(line-terminal.Dropped)];
            bool Part(int i)=>i>=0&&i<cells.Length&&(cells[i].Rune==0||cells[i].Rune>0x20&&!"\"'`()[]{}<>|;,".Contains((char)Math.Min(cells[i].Rune,0xffff)));
            if(column>=cells.Length||!Part(column)){from=to=null;return;}
            int a=column,b=column+1;
            while(Part(a-1))a--;while(Part(b))b++;
            from=(line,a);to=(line,b);
        }
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if(!dragging)return;
        if(e.Y<0)Look(1);else if(e.Y>Height)Look(-1);
        lock(sync)to=Place(e.Location);
        Invalidate();
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if(e.Button==MouseButtons.Left)dragging=false;
        if(e.Button!=MouseButtons.Right)return;
        while(menu.Items.Count>0)menu.Items[0].Dispose();
        void Add(string label,bool enabled,Action run){var item=menu.Items.Add(label);item.Enabled=enabled;item.Click+=(_,_)=>run();}
        Add("Copy",Range()!=null,Copy);
        Add("Paste",live,Paste);
        menu.Items.Add(new ToolStripSeparator());
        Add("Select all",true,SelectAll);
        Add("Clear earlier lines",true,()=>{lock(sync){terminal.ClearHistory();back=0;from=to=null;}Updated();});
        menu.Show(this,e.Location);
    }
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        wheel+=e.Delta;
        int steps=wheel/40;
        wheel-=steps*40;
        if(steps==0)return;
        bool program,application;
        lock(sync){program=terminal.Alternate;application=terminal.ArrowKeysForPrograms;}
        // Editors and viewers have no earlier lines, so the wheel moves in the file itself.
        // In a game console the arrow keys bring back earlier commands, so the wheel does nothing there.
        if(program&&Guard!=null)return;
        if(program){if(live)Send(string.Concat(Enumerable.Repeat((application?"\x1bO":"\x1b[")+(steps>0?"A":"B"),Math.Abs(steps))));}
        else Look(steps);
    }
    protected override void OnGotFocus(EventArgs e){base.OnGotFocus(e);Invalidate();}
    protected override void OnLostFocus(EventArgs e){base.OnLostFocus(e);Invalidate();}

    // Every key belongs to the program on the other side, apart from the few that copy, paste and scroll.
    protected override bool IsInputKey(Keys key)=>(key&Keys.Alt)==0||base.IsInputKey(key);
    protected override bool IsInputChar(char c)=>true;
    internal static string? KeyText(Keys key,bool application)
    {
        var code=key&Keys.KeyCode;
        int held=1+((key&Keys.Shift)!=0?1:0)+((key&Keys.Alt)!=0?2:0)+((key&Keys.Control)!=0?4:0);
        string? end=code switch{Keys.Up=>"A",Keys.Down=>"B",Keys.Right=>"C",Keys.Left=>"D",Keys.Home=>"H",Keys.End=>"F",_=>null};
        if(end!=null)return held>1?$"\x1b[1;{held}{end}":(application?"\x1bO":"\x1b[")+end;
        end=code switch{Keys.F1=>"P",Keys.F2=>"Q",Keys.F3=>"R",Keys.F4=>"S",_=>null};
        if(end!=null)return held>1?$"\x1b[1;{held}{end}":"\x1bO"+end;
        int number=code switch{Keys.Insert=>2,Keys.Delete=>3,Keys.PageUp=>5,Keys.PageDown=>6,Keys.F5=>15,Keys.F6=>17,Keys.F7=>18,Keys.F8=>19,Keys.F9=>20,Keys.F10=>21,Keys.F11=>23,Keys.F12=>24,_=>0};
        if(number>0)return held>1?$"\x1b[{number};{held}~":$"\x1b[{number}~";
        if(code==Keys.Tab&&(key&Keys.Modifiers)==Keys.Shift)return "\x1b[Z";
        if(code==Keys.Space&&(key&Keys.Modifiers)==Keys.Control)return "\0";
        return null;
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        bool done=true;
        switch(e.KeyData)
        {
            case Keys.Control|Keys.C when Range()!=null:
            case Keys.Control|Keys.Shift|Keys.C:
            case Keys.Control|Keys.Insert:Copy();break;
            case Keys.Control|Keys.Shift|Keys.V:
            case Keys.Shift|Keys.Insert:Paste();break;
            case Keys.Shift|Keys.PageUp:Look(terminal.Rows-1);break;
            case Keys.Shift|Keys.PageDown:Look(1-terminal.Rows);break;
            case Keys.Alt|Keys.F4:done=false;break;
            default:
                bool application;lock(sync)application=terminal.ArrowKeysForPrograms;
                if(KeyText(e.KeyData,application) is {} text)Type(text);else done=false;
                break;
        }
        if(done)e.Handled=e.SuppressKeyPress=true;
    }
    internal Action? Dismiss;
    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        base.OnKeyPress(e);
        e.Handled=true;
        if(!live){if(e.KeyChar is '\r' or '\x1b')Dismiss?.Invoke();return;}
        // An emoji arrives in two halves.
        if(char.IsHighSurrogate(e.KeyChar)){pending=e.KeyChar.ToString();return;}
        string text=pending+e.KeyChar;pending="";
        if(text.Length==1)Press(text[0]);else Type(text);
    }
    public override bool PreProcessMessage(ref Message m)
    {
        // Alt with a letter, which would otherwise look for a menu. Alt with Space stays Windows' own.
        if(m.Msg==0x106&&(char)m.WParam is not ' ' and var c){if(live)Type("\x1b"+(c=='\b'?'\x7f':c));return true;}
        return base.PreProcessMessage(ref m);
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing){menu.Dispose();foreach(var f in fonts)f?.Dispose();}
        base.Dispose(disposing);
    }
}

// A command line on a Linux system, inside Lantern.
internal sealed class ShellWindow : Form
{
    readonly string name;
    readonly string? game,first;
    readonly CancellationTokenSource session;
    readonly Terminal terminal=new(100,30);
    readonly object sync=new();
    readonly TerminalView view;
    readonly Label info;
    readonly System.Windows.Forms.Timer tick=new(){Interval=16};
    readonly System.Threading.Channels.Channel<byte[]> keys=System.Threading.Channels.Channel.CreateUnbounded<byte[]>();
    ShellStream? shell;
    (int Columns,int Rows) told;
    int sinceResize;
    volatile bool changed;
    bool ended;
    protected override bool ShowWithoutActivation=>Opacity==0;
    // With a game, this is the console of its server, which the command opens.
    internal ShellWindow(string system,string user,CancellationTokenSource c,string? game=null,string? command=null)
    {
        name=system;session=c;this.game=game;first=command;
        Text=game==null?$"Lantern  •  Command line  •  {system}":$"Lantern  •  Console of {game}  •  {system}";
        Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Font=new Font("Segoe UI",9.5f);BackColor=FileLook.Base;ForeColor=Color.White;
        AutoScaleDimensions=new(96,96);AutoScaleMode=AutoScaleMode.Dpi;
        StartPosition=FormStartPosition.CenterScreen;
        ClientSize=new(1000,620);MinimumSize=new(480,260);
        Padding=new(16,8,16,14);
        view=new(terminal,sync);
        view.Send=text=>keys.Writer.TryWrite(Encoding.UTF8.GetBytes(text));
        view.Dismiss=Close;
        if(game!=null)view.Guard=key=>LanternBox.Show(this,$"Send {key} to {game}?\n\n"+(key=="Ctrl+C"?"This usually stops the server right away. To copy text, select it first, then press Ctrl+C.":"This can stop or freeze the server."),
            "Console",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
        terminal.Reply=text=>keys.Writer.TryWrite(Encoding.UTF8.GetBytes(text));
        var header=new TableLayoutPanel{Dock=DockStyle.Top,AutoSize=true,ColumnCount=2,RowCount=1,Margin=Padding.Empty,Padding=new(0,0,0,8)};
        header.ColumnStyles.Add(new(SizeType.Percent,100));header.ColumnStyles.Add(new(SizeType.AutoSize));
        info=FileLook.Text(game==null?$"{user} on {system}   •   select and right-click to copy, right-click to paste":$"Console of {game}   •   closing this window leaves the server running",user=="root"&&game==null?FileLook.Amber:FileLook.Good);
        var end=FileLook.Button(game==null?"End session":"Close console",Close,Shelf.Close);if(game==null)Shelf.Danger(end);end.TabStop=false;
        header.Controls.AddRange([info,end]);
        Controls.Add(view);Controls.Add(header);
        FileLook.DarkTitle(this);
        Shown+=(_,_)=>view.Focus();
        Activated+=(_,_)=>view.Focus();
        tick.Tick+=(_,_)=>Tick();
        FormClosing+=(_,e)=>{
            bool busy;lock(sync)busy=terminal.Alternate;
            if(game==null&&!ended&&!session.IsCancellationRequested&&busy&&e.CloseReason==CloseReason.UserClosing&&LanternBox.Show(this,"A full-screen program, such as an editor, is still open there. End the session anyway?\n\nWork that is not saved may be lost.",
                "End session",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes){e.Cancel=true;return;}
            try{session.Cancel();}catch(ObjectDisposedException){}
        };
    }
    // Runs until the window closes. The text stays readable after the other side ends the session.
    internal async Task Run(SshClient client,CancellationToken ct)
    {
        view.Fit();
        lock(sync)told=(terminal.Columns,terminal.Rows);
        shell=await Task.Run(()=>client.CreateShellStream("xterm-256color",(uint)told.Columns,(uint)told.Rows,0,0,64*1024),ct);
        // Leaving a blocked read or write needs the connection to close.
        using var stop=ct.Register(()=>Task.Run(()=>{try{shell.Dispose();client.Disconnect();}catch(Exception ex)when(ex is SshException or ObjectDisposedException or IOException or InvalidOperationException or System.Net.Sockets.SocketException){}}));
        if(first!=null)keys.Writer.TryWrite(Encoding.UTF8.GetBytes(first));
        tick.Start();
        var typing=Task.Run(()=>Write(shell,ct));
        await Task.Factory.StartNew(()=>Read(shell),CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
        keys.Writer.TryComplete();
        ct.ThrowIfCancellationRequested();
        ended=true;
        Tick();
        tick.Stop();
        view.End();
        info.ForeColor=FileLook.Amber;info.Text=(game==null?$"The session with {name} ended":$"The console of {game} closed")+"   •   press Enter to close";
        await Task.Delay(Timeout.Infinite,ct);
    }
    void Read(ShellStream from)
    {
        var data=new byte[32*1024];
        try
        {
            while(true)
            {
                int n=from.Read(data,0,data.Length);
                if(n<=0)return;
                lock(sync)terminal.Feed(data.AsSpan(0,n));
                changed=true;
            }
        }
        catch(ObjectDisposedException){}
    }
    async Task Write(ShellStream to,CancellationToken ct)
    {
        try
        {
            await foreach(var data in keys.Reader.ReadAllAsync(ct)){to.Write(data,0,data.Length);to.Flush();}
        }
        catch(Exception ex)when(ex is OperationCanceledException or ObjectDisposedException or SshException or IOException or System.Net.Sockets.SocketException){}
    }
    void Tick()
    {
        if(changed){changed=false;view.Updated();}
        // Programs redraw everything after a new size, so wait until the window stops moving.
        if(told!=(terminal.Columns,terminal.Rows)&&++sinceResize>6&&shell is {} s&&!ended)
        {
            sinceResize=0;told=(terminal.Columns,terminal.Rows);
            try{s.ChangeWindowSize((uint)told.Columns,(uint)told.Rows,0,0);}
            catch(Exception ex)when(ex is ObjectDisposedException or SshException or System.Net.Sockets.SocketException){}
        }
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing)tick.Dispose();
        base.Dispose(disposing);
    }

    // For the checks: what is on screen, typing, and a picture.
    internal string Screen(){lock(sync)return string.Join("\n",Enumerable.Range(0,terminal.Total).Select(terminal.Text)).TrimEnd();}
    internal void Type(string text)=>view.Send(text);
    internal TerminalView View=>view;
    internal (int Columns,int Rows) Grid{get{lock(sync)return (terminal.Columns,terminal.Rows);}}
    internal void Show(byte[] recorded){lock(sync)terminal.Feed(recorded);view.Updated();}
    internal void Shot(string file)
    {
        using var image=new Bitmap(Width,Height);
        DrawToBitmap(image,new(Point.Empty,image.Size));
        image.Save(file);
    }
    internal static void CheckUi()
    {
        static void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Command line: "+what);}
        using var c=new CancellationTokenSource();
        using var form=new ShellWindow("Example","root",c){Opacity=0,ShowInTaskbar=false};
        form.Show();
        form.Show(Encoding.UTF8.GetBytes("root@example:~# ls\r\n\x1b[1;34mbackups\x1b[0m  \x1b[1;32mstart.sh\x1b[0m  notes.txt\r\nroot@example:~# \x1b[7m reverse \x1b[0m \x1b(0lqqwqqk\x1b(B 日本 \x1b[38;5;208morange\x1b[0m\r\nroot@example:~# "));
        string sent="";
        form.view.Send=s=>sent+=s;
        form.view.Paste("ls\nrm x\x1b[201~",(_,_)=>false);
        Require(sent=="","several pasted lines need a yes");
        form.view.Paste("ls\nrm x",(n,first)=>n==2&&first=="ls");
        Require(sent=="ls\rrm x","confirmed paste");
        sent="";form.terminal.Feed("\x1b[?2004h"u8);
        form.view.Paste("a\r\nb\x1b[201~c",(_,_)=>false);
        Require(sent=="\x1b[200~a\rb[201~c\x1b[201~","a paste cannot leave its marks");
        Require(TerminalView.KeyText(Keys.Up,false)=="\x1b[A"&&TerminalView.KeyText(Keys.Up,true)=="\x1bOA"&&TerminalView.KeyText(Keys.Control|Keys.Left,true)=="\x1b[1;5D"&&TerminalView.KeyText(Keys.Delete,false)=="\x1b[3~"&&TerminalView.KeyText(Keys.F5,false)=="\x1b[15~"&&TerminalView.KeyText(Keys.A,false)==null,"keys");
        form.view.SelectAll();
        Require(form.view.Selection().StartsWith("root@example:~# ls\r\nbackups  start.sh  notes.txt\r\n"),"copied text");
        form.view.Paste("x",(_,_)=>true); // Typing ends the selection.
        Require(form.view.Selection()=="","selection ends");
        form.Shot("shell.local.png");
        // The console of a game: a key that could stop it needs a yes.
        sent="";string asked="";
        form.view.Press('\x03');
        Require(sent=="\x03","the command line itself passes Ctrl+C on");
        sent="";bool yes=false;
        form.view.Guard=key=>{asked+=key+" ";return yes;};
        foreach(char k in "\x03\x04\x13\x1a\x1c")form.view.Press(k);
        Require(sent==""&&asked=="Ctrl+C Ctrl+D Ctrl+S Ctrl+Z Ctrl+\\ ","a console asks first");
        form.view.Press('a');yes=true;form.view.Press('\x03');
        Require(sent=="a\x03","and passes on what was confirmed");
        using var end=new CancellationTokenSource();
        using var console=new ShellWindow("Example","root",end,"Builders","x"){Opacity=0,ShowInTaskbar=false};
        console.Show();
        console.Show(Encoding.UTF8.GetBytes("[10:42:07] [Server thread/INFO]: Robin joined the game\r\n> "));
        Require(console.view.Guard!=null&&console.Text.Contains("Console of Builders"),"the console window");
        console.Shot("console.local.png");
    }
}
