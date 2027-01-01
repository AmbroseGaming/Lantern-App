namespace Lantern;

// Every small window. Its parts are placed from top to bottom in units of 1/96 inch, and the window
// scales them when it opens.
internal class SupportForm : Form
{
    protected static readonly Color PanelColor = Shelf.Lit;
    protected static readonly Color Accent = Shelf.Purple;
    const int Side=24;
    readonly int wide;
    // Where the next part goes.
    protected int Y=22;
    protected SupportForm(string title, int height, int width=560)
    {
        wide=width;
        Text="Lantern  •  "+title;
        Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Font=new Font("Segoe UI",10);
        BackColor=Shelf.Back;
        ForeColor=Color.White;
        StartPosition=FormStartPosition.CenterScreen;
        ClientSize=new(width,height);
        FormBorderStyle=FormBorderStyle.FixedSingle;
        MaximizeBox=false;DoubleBuffered=true;
        AutoScaleDimensions=new(96,96);
        AutoScaleMode=AutoScaleMode.Dpi;
        HandleCreated+=(_,_)=>Shelf.DarkTitle(this);
        Load+=(_,_)=>{if(Misfits!=null)try{Fits();}catch(InvalidOperationException ex){Misfits.Add(ex.Message);}};
    }
    protected int Room=>wide-2*Side;

    protected T Place<T>(T c,int x,int y,int w,int h) where T:Control
    {
        c.SetBounds(x,y,w,h);
        Controls.Add(c);
        c.BringToFront();
        return c;
    }
    int Tall(string text,Font font,int width)=>
        text==""?0:TextRenderer.MeasureText(text,font,new Size(width*DeviceDpi/96,0),TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix).Height*96/DeviceDpi+2;

    // The heading of the window with its icon, and what the window is for.
    protected Label Head(string glyph,string title,string text="",Color? color=null,Color? ground=null)
    {
        int x=Side;
        if(glyph!=""){Place(new IconTile(glyph,color??Accent,ground??Shelf.DarkPurple),Side,Y,44,44);x+=60;}
        var font=new Font("Segoe UI",14.5f,FontStyle.Bold);
        int width=wide-Side-x,tall=Math.Max(28,Tall(title,font,width));
        int y=Y+(text==""&&glyph!=""&&tall<=30?8:-2);
        var head=Place(new Label{Text=title,UseMnemonic=false,Font=font,ForeColor=Color.White,AutoEllipsis=true},x-3,y,width+3,tall);
        y+=tall+2;
        if(text!="")
        {
            int h=Tall(text,Font,width);
            Place(new Label{Text=text,UseMnemonic=false,ForeColor=Shelf.Muted},x-1,y,width+1,h);
            y+=h;
        }
        Y=Math.Max(y,glyph==""?0:Y+44)+16;
        return head;
    }
    // A line of text with room for this many lines, or for exactly this text.
    protected Label Say(string text,int lines=0,int gap=14)
    {
        int h=lines>0?lines*18+4:Tall(text,Font,Room);
        var label=Place(new Label{Text=text,UseMnemonic=false,ForeColor=Shelf.Muted},Side-2,Y,Room+4,h);
        Y+=h+gap;
        return label;
    }
    protected TextBox Input(string label,bool secret=false,int x=0,int width=0)
    {
        if(width==0)width=Room;
        var box=Place(new TextBox{AccessibleName=label,ForeColor=Color.White,BorderStyle=BorderStyle.None},Side+x+13,Y+10,width-26,18);
        if(secret)box.UseSystemPasswordChar=true;
        Shelf.Field(box);
        if(x+width>=Room)Y+=38+12;
        return box;
    }
    protected TextBox Lines(string label,int height)
    {
        var box=Place(new TextBox{AccessibleName=label,ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,ForeColor=Shelf.Muted,BorderStyle=BorderStyle.None,TabStop=false},Side+13,Y+11,Room-26,height-22);
        Shelf.Field(box,Shelf.Strip);
        Y+=height+14;
        return box;
    }
    protected SoftCheck Tick(string text,bool on=false,bool slide=false,string about="")
    {
        int h=about!=""?44:slide?32:26;
        var c=Place(new SoftCheck{Text=text,Checked=on,Switch=slide,About=about},Side,Y,Room,h);
        Y+=h+(slide?8:12);
        return c;
    }
    protected T Block<T>(T c,int height,int gap=14) where T:Control
    {
        Place(c,Side,Y,Room,height);
        Y+=height+gap;
        return c;
    }
    protected Button Make(string text,EventHandler click,bool primary=false)
    {
        var b=new SoftButton{Text=text,UseMnemonic=false,BackColor=primary?Accent:PanelColor,ForeColor=primary?Shelf.Ink:Color.White};
        if(primary)b.Font=new Font(Font,FontStyle.Bold);else b.Font=Font;
        b.Click+=click;
        return b;
    }
    protected Button Action(string text,int x,int y,int width,EventHandler click,bool primary=false,string icon="")
    {
        var b=Make(text,click,primary);
        ((SoftButton)b).Icon=icon;
        return Place(b,x,y,width,36);
    }
    internal static int Wide(Button b)=>Math.Max(84,b.GetPreferredSize(Size.Empty).Width*96/b.DeviceDpi+4);
    // The buttons at the bottom, from left to right, up to the right edge. Ends the window below them.
    protected void Foot(params Button[] buttons)
    {
        int x=wide-Side;
        Y+=4;
        foreach(var b in buttons.Reverse())
        {
            int w=b.Width>90?b.Width:Wide(b);
            x-=w;
            if(b.Text is "Cancel" or "Later" or "No"&&b is SoftButton soft){soft.Quiet=true;soft.ForeColor=Shelf.Muted;}
            Place(b,x,Y,w,36);
            x-=8;
        }
        // Tab goes from left to right, after everything above.
        foreach(var b in buttons)b.TabIndex=Controls.Count+Array.IndexOf(buttons,b);
        End(36);
    }
    // A button at the left end of the row that Foot has made.
    protected Button Aside(string text,EventHandler click)
    {
        var b=Make(text,click);
        Place(b,Side,Y-36,Wide(b),36);
        return b;
    }
    // Makes the last text of a window take only the room it needs. The window grows with it.
    protected Action Trail(Label last)
    {
        bool open=false;int most=0;
        void Fit()
        {
            if(!open)return;
            int S(int v)=>v*DeviceDpi/96;
            if(last.Text!="")most=Math.Max(most,Tall(last.Text,last.Font,last.Width*96/DeviceDpi));
            last.Height=S(most);
            ClientSize=new(ClientSize.Width,(most==0?last.Top-S(8):last.Bottom)+S(22));
        }
        last.TextChanged+=(_,_)=>Fit();
        Load+=(_,_)=>{open=true;Fit();};
        return Fit;
    }
    protected void End(int height=0){Y+=height;ClientSize=new(wide,Y+22);}

    // The self-tests collect here what does not fit in any window that they open.
    internal static List<string>? Misfits;
    internal static void CheckFit()
    {
        if(Misfits is {Count:>0} found)throw new InvalidOperationException("Text that does not fit:\n"+string.Join("\n",found.Distinct()));
    }
    // Finds text that does not fit and parts outside the window. Used by the self-tests.
    internal void Fits()
    {
        foreach(Control c in Controls)
        {
            if(!c.Visible)continue;
            if(c.Right>ClientSize.Width||c.Bottom>ClientSize.Height||c.Left<0||c.Top<0)throw new InvalidOperationException($"{Text}: {c.GetType().Name} “{c.Text}” is outside the window");
            int need=c switch{
                Label{AutoEllipsis:false} l when l.Text!=""=>TextRenderer.MeasureText(l.Text,l.Font,new Size(l.Width,0),TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix).Height-l.Height-2,
                RowButton=>0,
                Button b=>b.GetPreferredSize(Size.Empty).Width-b.Width-Shelf.S(b,14),_=>0};
            if(need>0)throw new InvalidOperationException($"{Text}: “{c.Text}” needs {need} more pixels");
            foreach(Control d in Controls)
                if(d!=c&&d.Visible&&Controls.GetChildIndex(c)<Controls.GetChildIndex(d)&&Rectangle.Intersect(c.Bounds,d.Bounds) is {Width:>4,Height:>4} r)
                    throw new InvalidOperationException($"{Text}: “{c.Text}” and “{d.Text}” overlap at {r}");
        }
    }
}
