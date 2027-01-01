using System.Drawing.Drawing2D;

namespace Lantern;

// One option in the side pane: an icon, and its name while the pane is open.
internal sealed class PaneButton : Button
{
    readonly string icon;
    bool hot;
    int badge;
    bool picked;
    internal bool Slim,Accent,Ring;
    internal Color? Tint;
    internal PaneButton(string glyph,string text)
    {
        icon=glyph;Text=AccessibleName=text;
        FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;UseMnemonic=false;Cursor=Cursors.Hand;
        SetStyle(ControlStyles.AllPaintingInWmPaint|ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
    }
    // How many PCs this option is waiting for.
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal int Badge{get=>badge;set{if(badge==value)return;badge=value;AccessibleDescription=value==0?"":value.ToString();Invalidate();}}
    // The page that is open.
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool Picked{get=>picked;set{if(picked==value)return;picked=value;Invalidate();}}
    int S(int v)=>v*Shelf.Dpi(this)/96;
    protected override void OnMouseEnter(EventArgs e){hot=true;Invalidate();base.OnMouseEnter(e);}
    protected override void OnMouseLeave(EventArgs e){hot=false;Invalidate();base.OnMouseLeave(e);}
    protected override void OnTextChanged(EventArgs e){base.OnTextChanged(e);Invalidate();}
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;
        g.Clear(Shelf.Pane);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        if(picked||Enabled&&(hot||Focused&&ShowFocusCues))Shelf.Fill(g,new RectangleF(0,0,Width,Height),S(10),Shelf.Lit);
        var color=!Enabled?Color.FromArgb(120,122,142):Accent||picked?Shelf.Purple:Tint??Color.White;
        int middle=S(22);
        // An arrow in a circle. A letter from the icon font never sits exactly in the middle, so both are drawn.
        if(Ring)Shelf.Raise(g,middle,Height/2f,S(16),color);
        else Shelf.Glyph(g,icon,S(16),new(0,0,middle*2,Height),color);
        if(!Slim)
        {
            using var font=Shelf.Font(S(14));
            Shelf.Text(g,Text,font,new(S(44),0,Width-S(badge>0?80:50),Height),color);
        }
        if(badge==0)return;
        if(Slim){Shelf.Circle(g,S(32),S(12),S(4),Shelf.Purple);return;}
        using var small=Shelf.Font(S(12));
        string n=badge.ToString();
        int wide=Math.Max(S(20),TextRenderer.MeasureText(g,n,small,Size.Empty,TextFormatFlags.NoPadding).Width+S(12));
        var r=new Rectangle(Width-S(12)-wide,(Height-S(20))/2,wide,S(20));
        Shelf.Fill(g,r,S(10),Shelf.Badge);
        Shelf.Text(g,n,small,r,Shelf.Purple,TextFormatFlags.HorizontalCenter);
    }
}

// Every option that used to be in the top row. It pushes the systems aside and never covers them.
internal sealed class SidePane : Panel
{
    const int Open=236,Slim=60;
    readonly PaneButton menu=new(Shelf.Menu,"Collapse the side pane");
    readonly List<PaneButton> top=[],bottom=[];
    readonly ToolTip tip=new();
    readonly Bitmap? logo;
    bool collapsed;
    internal Action<bool>? Changed;
    internal SidePane(Icon? icon)
    {
        logo=icon==null?null:new Icon(icon,48,48).ToBitmap();
        Dock=DockStyle.Left;BackColor=Shelf.Pane;DoubleBuffered=true;TabStop=false;
        AccessibleName="Options";
        menu.Slim=true;
        menu.Click+=(_,_)=>{Collapsed=!collapsed;Changed?.Invoke(collapsed);};
        Controls.Add(menu);
    }
    int S(int v)=>v*Shelf.Dpi(this)/96;
    internal PaneButton Option(PaneButton button,Action? run,bool below=false)
    {
        (below?bottom:top).Add(button);
        if(run!=null)button.Click+=(_,_)=>run();
        button.TextChanged+=(_,_)=>Names();
        Controls.Add(button);
        return button;
    }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool Collapsed{get=>collapsed;set{collapsed=value;Names();Arrange();Invalidate();}}
    // Without its text, an icon needs a name on hover.
    void Names()
    {
        menu.Text=menu.AccessibleName=collapsed?"Open the side pane":"Collapse the side pane";
        tip.SetToolTip(menu,menu.Text);
        foreach(var b in top.Concat(bottom)){b.Slim=collapsed;b.AccessibleName=b.Text;tip.SetToolTip(b,collapsed?b.Text:"");b.Invalidate();}
    }
    internal void Arrange()
    {
        int wide=S(collapsed?Slim:Open);
        if(Width!=wide)Width=wide;
        menu.SetBounds(S(8),S(9),S(44),S(44));
        for(int i=0;i<top.Count;i++)top[i].SetBounds(S(8),S(66+46*i),wide-S(16),S(44));
        for(int i=0;i<bottom.Count;i++)bottom[i].SetBounds(S(8),Height-S(10+46*(bottom.Count-i)),wide-S(16),S(44));
    }
    protected override void OnLayout(LayoutEventArgs e){base.OnLayout(e);Arrange();}
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if(collapsed)return;
        e.Graphics.InterpolationMode=InterpolationMode.HighQualityBicubic;
        if(logo!=null)e.Graphics.DrawImage(logo,new Rectangle(S(61),S(18),S(28),S(28)));
        using var font=Shelf.Font(S(19),true);
        Shelf.Text(e.Graphics,"Lantern",font,new(S(98),S(14),S(120),S(36)),Color.White);
    }
    protected override void Dispose(bool disposing){if(disposing){tip.Dispose();logo?.Dispose();}base.Dispose(disposing);}
}

// A rounded search box around a plain text box.
internal sealed class SearchBox : Panel
{
    readonly TextBox box;
    internal SearchBox(TextBox text)
    {
        box=text;DoubleBuffered=true;SetStyle(ControlStyles.ResizeRedraw,true);Cursor=Cursors.IBeam;
        box.BorderStyle=BorderStyle.None;box.BackColor=Shelf.Lit;box.Dock=DockStyle.None;box.Margin=Padding.Empty;
        Controls.Add(box);
        box.GotFocus+=(_,_)=>Invalidate();box.LostFocus+=(_,_)=>Invalidate();
        Click+=(_,_)=>box.Focus();
    }
    string hint="";
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal string Hint{get=>hint;set{hint=value;Shelf.Hint(box,value);}}
    int S(int v)=>v*Shelf.Dpi(this)/96;
    protected override void OnLayout(LayoutEventArgs e){base.OnLayout(e);box.SetBounds(S(42),(Height-box.Height)/2,Width-S(60),box.Height);}
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        Shelf.Fill(g,new RectangleF(0,0,Width-1,Height-1),Height/2f,Shelf.Lit);
        if(box.Focused)
        {
            using var path=Shelf.Round(new RectangleF(0.5f,0.5f,Width-2,Height-2),Height/2f);
            using var pen=new Pen(Color.FromArgb(120,Shelf.Purple));
            g.DrawPath(pen,path);
        }
        Shelf.Glyph(g,Shelf.Search,S(14),new(S(12),0,S(26),Height),Shelf.Muted);
    }
}
