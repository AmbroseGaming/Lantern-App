using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Lantern;

// Shapes, colors and icons of every window. Both programs use this file.
internal static class Shelf
{
    internal static readonly Color Back=Color.FromArgb(17,18,26),Pane=Color.FromArgb(23,24,35),Strip=Color.FromArgb(28,29,41),Lit=Color.FromArgb(35,36,52),Line=Color.FromArgb(42,43,59),
        Muted=Color.FromArgb(183,182,202),Faint=Color.FromArgb(120,122,142),Purple=Color.FromArgb(196,164,255),Ink=Color.FromArgb(27,16,48),Amber=Color.FromArgb(255,191,98),Empty=Color.FromArgb(56,57,77),Badge=Color.FromArgb(58,47,85),
        Green=Color.FromArgb(74,222,128),Yellow=Color.FromArgb(255,210,77),Red=Color.FromArgb(255,77,87),Blue=Color.FromArgb(77,163,255),Rose=Color.FromArgb(255,139,147),
        Picked=Color.FromArgb(46,42,68),MenuBack=Color.FromArgb(38,39,56),MenuLine=Color.FromArgb(59,60,82),MenuPicked=Color.FromArgb(73,55,102),
        DarkRed=Color.FromArgb(58,31,42),DarkGreen=Color.FromArgb(23,58,48),DarkAmber=Color.FromArgb(58,46,29),DarkPurple=Color.FromArgb(46,37,68);
    // Windows 11 has the first one, Windows 10 the second. Both use the same codes.
    static readonly string icons=new System.Drawing.Text.InstalledFontCollection().Families.Any(f=>f.Name=="Segoe Fluent Icons")?"Segoe Fluent Icons":"Segoe MDL2 Assets";
    internal const string Menu="\uE700",Add="\uE710",Stage="\uE724",Update="\uE74A",Refresh="\uE72C",Log="\uE81C",Settings="\uE713",Lock="\uE72E",Search="\uE721",Health="\uE95E",
        Key="\uE8D7",Link="\uE71B",Bin="\uE74D",Play="\uE768",Stop="\uE71A",Tick="\uE73E",Close="\uE711",Chat="\uE8BD",Shield="\uEA18",Disk="\uEDA2",Page="\uE8A5",Folder="\uE8B7",Power="\uE7E8",Warn="\uE7BA",
        Info="\uE946",Ask="\uE9CE",Save="\uE74E",Up="\uE74A",Left="\uE72B",Right="\uE72A",Down="\uE896",Send="\uE898",Screen="\uE7F4",Apps="\uE71D",Pulse="\uE9D9",Parts="\uE964",Server="\uE839",Picture="\uE91B",Full="\uE740",Keys="\uE765",Mouse="\uE962",Box="\uE7B8",Home="\uE80F",More="\uE70D";
    // The scale of the window, which every part of it follows.
    internal static int Dpi(Control c)=>c.TopLevelControl?.DeviceDpi??c.DeviceDpi;
    internal static int S(Control c,int v)=>v*Dpi(c)/96;
    internal static Font Font(float pixels,bool bold=false)=>new("Segoe UI",pixels,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel);
    internal static GraphicsPath Round(RectangleF r,float radius)
    {
        var path=new GraphicsPath();
        float d=Math.Max(1,Math.Min(radius*2,Math.Min(r.Width,r.Height)));
        path.AddArc(r.X,r.Y,d,d,180,90);path.AddArc(r.Right-d,r.Y,d,d,270,90);
        path.AddArc(r.Right-d,r.Bottom-d,d,d,0,90);path.AddArc(r.X,r.Bottom-d,d,d,90,90);
        path.CloseFigure();
        return path;
    }
    internal static void Fill(Graphics g,RectangleF r,float radius,Color color)
    {
        if(r.Width<=0||r.Height<=0)return;
        var before=g.SmoothingMode;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        using var path=Round(r,radius);
        using var brush=new SolidBrush(color);
        g.FillPath(brush,path);
        g.SmoothingMode=before;
    }
    internal static void Edge(Graphics g,RectangleF r,float radius,Color color,float wide=1)
    {
        if(r.Width<=1||r.Height<=1)return;
        var before=g.SmoothingMode;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        using var path=Round(new RectangleF(r.X+wide/2,r.Y+wide/2,r.Width-wide-0.5f,r.Height-wide-0.5f),radius);
        using var pen=new Pen(color,wide);
        g.DrawPath(pen,path);
        g.SmoothingMode=before;
    }
    internal static void Circle(Graphics g,float x,float y,float radius,Color color)
    {
        using var brush=new SolidBrush(color);
        g.FillEllipse(brush,x-radius,y-radius,radius*2,radius*2);
    }
    // An arrow up in a ring, both around the same middle.
    internal static void Raise(Graphics g,float x,float y,float size,Color color)
    {
        var before=g.SmoothingMode;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        using var pen=new Pen(color,Math.Max(1.1f,size*0.075f)){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
        float r=size/2,a=size*0.23f,w=size*0.17f;
        g.DrawEllipse(pen,x-r,y-r,size,size);
        g.DrawLine(pen,x,y+a,x,y-a);
        g.DrawLines(pen,new[]{new PointF(x-w,y-a+w),new PointF(x,y-a),new PointF(x+w,y-a+w)});
        g.SmoothingMode=before;
    }
    internal static void Check(Graphics g,RectangleF r,Color color)
    {
        var before=g.SmoothingMode;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        using var pen=new Pen(color,Math.Max(1.4f,r.Width*0.1f)){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
        g.DrawLines(pen,new[]{new PointF(r.X+r.Width*0.27f,r.Y+r.Height*0.52f),new PointF(r.X+r.Width*0.43f,r.Y+r.Height*0.68f),new PointF(r.X+r.Width*0.73f,r.Y+r.Height*0.35f)});
        g.SmoothingMode=before;
    }
    internal static void Tickbox(Graphics g,RectangleF r,bool on,bool able)
    {
        if(on){Fill(g,r,r.Width*0.3f,able?Purple:Empty);Check(g,r,able?Ink:Faint);}
        else Edge(g,r,r.Width*0.3f,able?Color.FromArgb(107,109,136):Empty,1.5f);
    }
    internal static void Text(Graphics g,string value,Font font,Rectangle r,Color color,TextFormatFlags side=TextFormatFlags.Left)=>
        TextRenderer.DrawText(g,value,font,r,color,side|TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding);
    internal static void Glyph(Graphics g,string glyph,float pixels,Rectangle r,Color color)
    {
        using var font=new Font(icons,pixels,FontStyle.Regular,GraphicsUnit.Pixel);
        TextRenderer.DrawText(g,glyph,font,r,color,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding|TextFormatFlags.NoPrefix);
    }
    internal static Color Mix(Color a,Color b,double part)=>Color.FromArgb((int)(a.R+(b.R-a.R)*part),(int)(a.G+(b.G-a.G)*part),(int)(a.B+(b.B-a.B)*part));
    // What a control with round corners shows in those corners.
    internal static Color Behind(Control c)
    {
        for(var p=c.Parent;p!=null;p=p.Parent)if(p.BackColor.A==255)return p.BackColor;
        return Back;
    }

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window,int attribute,ref int value,int size);
    [DllImport("uxtheme.dll",CharSet=CharSet.Unicode)] static extern int SetWindowTheme(IntPtr window,string? app,string? id);
    static void Attribute(Control c,int attribute,int value){try{DwmSetWindowAttribute(c.Handle,attribute,ref value,4);}catch(DllNotFoundException){}}
    // A dark title bar. Windows 11 also gives it the color of the side pane.
    internal static void DarkTitle(Form form)
    {
        Attribute(form,20,1);
        Attribute(form,35,ColorTranslator.ToWin32(Pane));
    }
    // Dark scroll bars.
    internal static T DarkBars<T>(T c) where T:Control
    {
        void Set()=>SetWindowTheme(c.Handle,"DarkMode_Explorer",null);
        if(c.IsHandleCreated)Set();
        c.HandleCreated+=(_,_)=>Set();
        return c;
    }
    internal static Button Danger(Button b){b.BackColor=DarkRed;b.ForeColor=Rose;return b;}
    internal static Button Primary(Button b){b.BackColor=Purple;b.ForeColor=Ink;return b;}
    internal static Button Quiet(Button b){b.BackColor=Behind(b);b.ForeColor=Muted;if(b is SoftButton s)s.Quiet=true;return b;}

    // Draws a rounded field behind a text box without a border. It follows the text box wherever that goes.
    internal static T Field<T>(T c,Color? color=null,int tall=38,int side=13,bool ring=true) where T:Control
    {
        var fill=color??Lit;
        c.BackColor=fill;
        if(c is TextBoxBase t)t.BorderStyle=BorderStyle.None;
        if(c is NumericUpDown n&&n.Controls.Count>0)
        {
            // Windows draws light buttons there. These cover them.
            var buttons=n.Controls[0];
            buttons.Paint+=(_,e)=>{
                var g=e.Graphics;
                g.Clear(fill);
                g.SmoothingMode=SmoothingMode.AntiAlias;
                using var pen=new Pen(n.Enabled?Muted:Empty,Math.Max(1.2f,S(n,3)/2f)){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
                float x=buttons.Width/2f,a=S(n,3);
                foreach(int way in new[]{-1,1})
                {
                    float y=buttons.Height*(way<0?0.25f:0.75f);
                    g.DrawLines(pen,new[]{new PointF(x-a,y-way*a/2),new PointF(x,y+way*a/2),new PointF(x+a,y-way*a/2)});
                }
            };
        }
        Control? host=null;
        Rectangle Area()
        {
            var r=c.Bounds;
            int x=S(c,side),y=c is TextBox{Multiline:false}or NumericUpDown?Math.Max(0,(S(c,tall)-r.Height)/2):S(c,Math.Min(side,11));
            r.Inflate(x,y);
            return r;
        }
        void Draw(object? sender,PaintEventArgs e)
        {
            if(!c.Visible)return;
            var r=Area();
            Fill(e.Graphics,r,S(c,10),fill);
            if(ring&&c.Focused&&c is not TextBoxBase{ReadOnly:true})Edge(e.Graphics,r,S(c,10),Purple);
        }
        void Again(){if(host!=null){var r=Area();r.Inflate(2,2);host.Invalidate(r);}}
        void Hook()
        {
            if(host!=null){host.Paint-=Draw;host.Click-=Enter;}
            host=c.Parent;
            if(host!=null){host.Paint+=Draw;host.Click+=Enter;host.Invalidate();}
        }
        void Enter(object? sender,EventArgs e){if(c.Visible&&c.CanFocus&&host!=null&&Area().Contains(host.PointToClient(Cursor.Position)))c.Focus();}
        c.ParentChanged+=(_,_)=>Hook();
        c.GotFocus+=(_,_)=>Again();c.LostFocus+=(_,_)=>Again();
        void All(object? sender,EventArgs e)=>host?.Invalidate();
        c.VisibleChanged+=All;c.LocationChanged+=All;c.SizeChanged+=All;
        if(c.Parent!=null)Hook();
        if(c is TextBox{Multiline:true}or RichTextBox)DarkBars(c);
        if(c is TextBox{ReadOnly:false}box&&!string.IsNullOrEmpty(box.AccessibleName))Hint(box,box.AccessibleName);
        if(c is TextBox{Multiline:true,ReadOnly:true,WordWrap:true}long_)OnlyNeededBar(long_);
        return c;
    }

    // What belongs in a text box, while it is empty. Unlike PlaceholderText, it also shows while the box has the focus.
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TextBox,Extra> hints=new();
    internal static void Hint(TextBox box,string text)
    {
        if(!hints.TryGetValue(box,out var extra))
        {
            Extra made=null!;
            made=new Extra(box,g=>{
                if(box.TextLength==0)TextRenderer.DrawText(g,made.Text,box.Font,box.ClientRectangle,Faint,box.BackColor,
                    TextFormatFlags.NoPrefix|TextFormatFlags.NoPadding|TextFormatFlags.EndEllipsis|(box.Multiline?TextFormatFlags.WordBreak:TextFormatFlags.SingleLine));
            });
            extra=made;
            hints.Add(box,extra);
            box.TextChanged+=(_,_)=>box.Invalidate();
        }
        extra.Text=text;
        if(box.IsHandleCreated)box.Invalidate();
    }
    // A scroll bar only when the text is longer than its box.
    [DllImport("user32.dll")] static extern bool ShowScrollBar(IntPtr window,int bar,bool show);
    static void OnlyNeededBar(TextBox t)
    {
        bool busy=false;
        void Look()
        {
            // Setting ScrollBars would create the box again, which Windows does not allow at every moment.
            if(busy||!t.IsHandleCreated||t.Width<=0||t.ScrollBars!=ScrollBars.Vertical)return;
            int wide=t.Width-SystemInformation.VerticalScrollBarWidth;
            bool need=TextRenderer.MeasureText(t.Text,t.Font,new Size(Math.Max(1,wide),0),TextFormatFlags.WordBreak|TextFormatFlags.TextBoxControl|TextFormatFlags.NoPrefix).Height>t.Height;
            busy=true;
            try{ShowScrollBar(t.Handle,1,need);}finally{busy=false;}
        }
        t.TextChanged+=(_,_)=>Look();t.SizeChanged+=(_,_)=>Look();
        t.VisibleChanged+=(_,_)=>Look();
    }

    // The look of every table with rows and columns.
    internal static void Table(DataGridView t,Color? color=null,int row=36)
    {
        var back=color??Back;
        t.RowHeadersVisible=t.AllowUserToAddRows=t.AllowUserToDeleteRows=t.AllowUserToResizeRows=t.EnableHeadersVisualStyles=false;
        t.SelectionMode=DataGridViewSelectionMode.FullRowSelect;
        t.BackgroundColor=back;t.BorderStyle=BorderStyle.None;t.GridColor=back;
        t.CellBorderStyle=DataGridViewCellBorderStyle.None;t.ColumnHeadersBorderStyle=DataGridViewHeaderBorderStyle.None;
        t.ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        t.ColumnHeadersHeight=32;t.RowTemplate.Height=row;
        t.DefaultCellStyle=new DataGridViewCellStyle{BackColor=back,ForeColor=Color.White,SelectionBackColor=back,SelectionForeColor=Color.White,Padding=new Padding(8,0,0,0)};
        t.AlternatingRowsDefaultCellStyle.BackColor=back;
        t.ColumnHeadersDefaultCellStyle=new DataGridViewCellStyle{BackColor=back,ForeColor=Muted,SelectionBackColor=back,SelectionForeColor=Muted,Padding=new Padding(8,0,0,0)};
        DarkBars(t);
        foreach(var bar in t.Controls.OfType<ScrollBar>())DarkBars(bar);
        t.CellPainting+=(_,e)=>{
            if(e.ColumnIndex<0||e.Graphics is not {} g)return;
            using(var fill=new SolidBrush(back))g.FillRectangle(fill,e.CellBounds);
            if(e.RowIndex<0)
            {
                using(var line=new Pen(Line))g.DrawLine(line,e.CellBounds.Left,e.CellBounds.Bottom-1,e.CellBounds.Right,e.CellBounds.Bottom-1);
                e.PaintContent(e.CellBounds);
                e.Handled=true;return;
            }
            var whole=t.GetRowDisplayRectangle(e.RowIndex,false);
            whole.Width=t.Columns.GetColumnsWidth(DataGridViewElementStates.Visible)-t.HorizontalScrollingOffset;
            whole.Inflate(0,-1);
            if((e.State&DataGridViewElementStates.Selected)!=0&&t.Enabled)
            {
                var clip=g.Save();
                g.SetClip(e.CellBounds,CombineMode.Intersect);
                Fill(g,whole,S(t,8),Picked);
                g.Restore(clip);
            }
            if(t.Columns[e.ColumnIndex] is DataGridViewCheckBoxColumn)
            {
                float side=S(t,17);
                Tickbox(g,new RectangleF(e.CellBounds.X+S(t,10),e.CellBounds.Y+(e.CellBounds.Height-side)/2,side,side),e.FormattedValue is true or CheckState.Checked,t.Enabled);
            }
            else e.PaintContent(e.CellBounds);
            e.Handled=true;
        };
    }

    // One title of a list, above a thin line.
    internal static void ListHead(Graphics g,ListView list,Rectangle r,string title,TextFormatFlags side)
    {
        using(var fill=new SolidBrush(list.BackColor))g.FillRectangle(fill,r);
        using(var line=new Pen(Line))g.DrawLine(line,r.Left,r.Bottom-1,r.Right,r.Bottom-1);
        TextRenderer.DrawText(g,title,list.Font,Rectangle.Inflate(r,-S(list,8),0),Muted,side|TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);
    }
    // The part of a row behind one cell. A picked row is one long shape with round ends.
    internal static void ListRow(Graphics g,ListView list,int index,Rectangle cell,bool picked,bool active)
    {
        using(var fill=new SolidBrush(list.BackColor))g.FillRectangle(fill,cell);
        if(!picked||index<0)return;
        int wide=0;
        foreach(ColumnHeader c in list.Columns)wide+=c.Width;
        var whole=list.GetItemRect(index);
        var before=g.Save();
        g.SetClip(cell,CombineMode.Intersect);
        Fill(g,new RectangleF(whole.X,whole.Y+0.5f,wide-1,whole.Height-1.5f),S(list,8),active?Picked:Mix(Picked,list.BackColor,0.45));
        g.Restore(before);
    }
    // The look of a plain list with columns. Mark can put a dot before a text and change its color.
    internal static void List(ListView list,Func<ListViewItem,int,(Color? Dot,Color Text)> mark)
    {
        list.OwnerDraw=true;list.FullRowSelect=true;list.HideSelection=false;list.BorderStyle=BorderStyle.None;list.BackColor=Back;list.ForeColor=Color.White;
        list.SmallImageList=new ImageList{ImageSize=new(1,S(list,28))}; // Only sets the row height.
        DarkBars(list);
        list.HandleCreated+=(_,_)=>DarkHead(list);
        list.DrawColumnHeader+=(_,e)=>ListHead(e.Graphics,list,e.Bounds,e.Header?.Text??"",TextFormatFlags.Left);
        list.DrawItem+=(_,_)=>{};
        list.DrawSubItem+=(_,e)=>{
            if(e.Item==null||e.Bounds.Width<=0)return;
            var r=e.Bounds;
            if(e.ColumnIndex==0)r.Width=list.Columns[0].Width;
            ListRow(e.Graphics,list,e.ItemIndex,r,e.Item.Selected,true);
            var (dot,color)=mark(e.Item,e.ColumnIndex);
            r.Inflate(-S(list,8),0);
            if(dot is {} d)
            {
                e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
                Circle(e.Graphics,r.X+S(list,4),r.Y+r.Height/2f,S(list,4),d);
                r=Rectangle.FromLTRB(r.X+S(list,15),r.Y,r.Right,r.Bottom);
            }
            Text(e.Graphics,e.SubItem?.Text??"",list.Font,r,color);
        };
    }
    [DllImport("user32.dll")] static extern IntPtr SendMessageW(IntPtr window,int message,IntPtr a,IntPtr b);
    [StructLayout(LayoutKind.Sequential)] struct Area4{public int Left,Top,Right,Bottom;}
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr window,out Area4 area);
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ListView,Extra> heads=new();
    internal static void DarkHead(ListView list)
    {
        var header=SendMessageW(list.Handle,0x101F,IntPtr.Zero,IntPtr.Zero);
        if(header==IntPtr.Zero)return;
        SetWindowTheme(header,"DarkMode_ItemsView",null);
        // Windows paints the part after the last column by itself, in another color.
        heads.Remove(list);
        heads.Add(list,new Extra(header,g=>{
            int used=0;
            foreach(ColumnHeader c in list.Columns)used+=c.Width;
            if(!GetClientRect(header,out var r))return;
            if(used>=r.Right)return;
            using(var fill=new SolidBrush(list.BackColor))g.FillRectangle(fill,used,0,r.Right-used,r.Bottom);
            using(var line=new Pen(Line))g.DrawLine(line,used,r.Bottom-1,r.Right,r.Bottom-1);
        }));
    }
    // The look of every menu.
    internal static T Dress<T>(T menu) where T:ToolStripDropDown
    {
        menu.Renderer=new ShelfMenu();
        menu.BackColor=MenuBack;menu.ForeColor=Color.White;
        menu.Padding=new Padding(S(menu,5));
        if(menu is ToolStripDropDownMenu m)m.ShowImageMargin=false;
        void Size(){foreach(ToolStripItem i in menu.Items)if(i is not ToolStripSeparator)i.Padding=new Padding(S(menu,2),S(menu,5),S(menu,8),S(menu,5));}
        menu.Opening+=(_,_)=>Size();
        // Windows 11 rounds the corners smoothly. Windows 10 gets a plain cut.
        void Corners()
        {
            Attribute(menu,33,2);Attribute(menu,34,ColorTranslator.ToWin32(MenuLine));
            if(Environment.OSVersion.Version.Build>=22000)return;
            using var path=Round(new RectangleF(0,0,menu.Width,menu.Height),S(menu,8));
            var old=menu.Region;menu.Region=new Region(path);old?.Dispose();
        }
        menu.HandleCreated+=(_,_)=>Corners();
        menu.SizeChanged+=(_,_)=>{if(menu.IsHandleCreated)Corners();};
        return menu;
    }
}

// Draws something on top of a window that Windows paints itself.
internal sealed class Extra : NativeWindow
{
    readonly Action<Graphics> draw;
    internal string Text="";
    internal Extra(IntPtr window,Action<Graphics> draw){this.draw=draw;AssignHandle(window);}
    internal Extra(Control c,Action<Graphics> draw)
    {
        this.draw=draw;
        if(c.IsHandleCreated)AssignHandle(c.Handle);
        c.HandleCreated+=(_,_)=>{if(Handle!=IntPtr.Zero)ReleaseHandle();AssignHandle(c.Handle);};
    }
    protected override void WndProc(ref Message m)
    {
        var target=m.WParam;
        base.WndProc(ref m);
        if(Handle==IntPtr.Zero)return;
        if(m.Msg==0x000F){using var g=Graphics.FromHwnd(Handle);draw(g);}
        else if(m.Msg==0x0318&&target!=IntPtr.Zero){using var g=Graphics.FromHdc(target);draw(g);}
    }
}

internal sealed class ShelfMenu : ToolStripProfessionalRenderer
{
    internal ShelfMenu(){RoundedEdges=false;}
    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        using var fill=new SolidBrush(Shelf.MenuBack);
        e.Graphics.FillRectangle(fill,new Rectangle(Point.Empty,e.ToolStrip.Size));
    }
    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)=>
        Shelf.Edge(e.Graphics,new RectangleF(0,0,e.ToolStrip.Width,e.ToolStrip.Height),Environment.OSVersion.Version.Build>=22000?0.1f:Shelf.S(e.ToolStrip,8),Shelf.MenuLine);
    protected override void OnRenderImageMargin(ToolStripRenderEventArgs e){}
    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if(!e.Item.Selected||!e.Item.Enabled)return;
        Shelf.Fill(e.Graphics,new RectangleF(1,0,e.Item.Width-3,e.Item.Height),7,Shelf.MenuPicked);
    }
    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor=e.Item.Enabled?Color.White:Shelf.Faint;
        base.OnRenderItemText(e);
    }
    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        using var pen=new Pen(Shelf.MenuLine);
        int y=e.Item.Height/2;
        e.Graphics.DrawLine(pen,8,y,e.Item.Width-10,y);
    }
}

// A flat button with round corners, in the colors that it is given.
internal class SoftButton : Button
{
    bool hot,down;
    string icon="";
    internal bool Quiet;
    internal SoftButton()
    {
        FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;Cursor=Cursors.Hand;BackColor=Shelf.Lit;ForeColor=Color.White;
        SetStyle(ControlStyles.AllPaintingInWmPaint|ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
    }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal string Icon{get=>icon;set{icon=value;Invalidate();}}
    protected int S(int v)=>Shelf.S(this,v);
    protected bool Hot=>hot;
    protected override void OnMouseEnter(EventArgs e){hot=true;Invalidate();base.OnMouseEnter(e);}
    protected override void OnMouseLeave(EventArgs e){hot=down=false;Invalidate();base.OnMouseLeave(e);}
    protected override void OnMouseDown(MouseEventArgs e){down=true;Invalidate();base.OnMouseDown(e);}
    protected override void OnMouseUp(MouseEventArgs e){down=false;Invalidate();base.OnMouseUp(e);}
    protected override void OnTextChanged(EventArgs e){base.OnTextChanged(e);Invalidate();}
    TextFormatFlags Letters=>TextFormatFlags.SingleLine|TextFormatFlags.NoPadding|TextFormatFlags.VerticalCenter|(UseMnemonic?TextFormatFlags.HidePrefix:TextFormatFlags.NoPrefix);
    int TextWide=>Text==""?0:TextRenderer.MeasureText(Text,Font,new Size(int.MaxValue,int.MaxValue),Letters).Width;
    public override Size GetPreferredSize(Size proposed)
    {
        int wide=TextWide+(icon==""?0:S(Text==""?16:24))+S(Text==""?20:30);
        return new Size(Math.Max(wide,MinimumSize.Width),Math.Max(S(34),MinimumSize.Height));
    }
    protected void Ground(Graphics g,int radius)
    {
        g.Clear(Shelf.Behind(this));
        var color=Quiet?Shelf.Behind(this):BackColor;
        if(!Enabled)color=Quiet?color:Shelf.Strip;
        else if(down)color=Shelf.Mix(color,Color.Black,0.12);
        else if(hot)color=Shelf.Mix(color,Color.White,0.09);
        Shelf.Fill(g,new RectangleF(0,0,Width-0.5f,Height-0.5f),radius,color);
        if(Focused&&ShowFocusCues)Shelf.Edge(g,new RectangleF(0,0,Width,Height),radius,BackColor==Shelf.Purple?Color.White:Shelf.Purple,S(2));
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;
        Ground(g,S(10));
        var color=Enabled?ForeColor:Shelf.Faint;
        int text=TextWide,mark=icon==""?0:S(16),gap=mark>0&&text>0?S(8):0,room=Width-S(8);
        int x=Math.Max(S(4),(Width-Math.Min(room,text+mark+gap))/2);
        if(mark>0)
        {
            if(icon=="raise")Shelf.Raise(g,x+mark/2f,Height/2f,S(16),color);
            else Shelf.Glyph(g,icon,S(14),new Rectangle(x-S(2),0,mark+S(4),Height),color);
        }
        x+=mark+gap;
        if(text>0)TextRenderer.DrawText(g,Text,Font,new Rectangle(x,0,Math.Max(0,Width-x-S(3)),Height),color,Letters|TextFormatFlags.EndEllipsis);
    }
}

// A line in a window that opens something: an icon, a name, and what there is to know about it.
internal sealed class RowButton : SoftButton
{
    readonly string mark;
    string about="";
    bool news;
    internal RowButton(string glyph,string text){mark=glyph;Text=text;UseMnemonic=false;BackColor=Shelf.Strip;}
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal string About{get=>about;set{about=value;AccessibleDescription=value;Invalidate();}}
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool News{get=>news;set{news=value;Invalidate();}}
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;
        Ground(g,S(12));
        var color=Enabled?ForeColor:Shelf.Faint;
        Shelf.Glyph(g,mark,S(18),new Rectangle(S(12),0,S(26),Height),Enabled?Shelf.Purple:Shelf.Faint);
        var area=new Rectangle(S(52),0,Width-S(108),Height);
        if(about=="")Shelf.Text(g,Text,Font,area,color);
        else
        {
            using var small=Shelf.Font(S(12));
            Shelf.Text(g,Text,Font,new Rectangle(area.X,Height/2-S(20),area.Width,S(21)),color);
            Shelf.Text(g,about,small,new Rectangle(area.X,Height/2+S(1),area.Width,S(17)),Enabled?Shelf.Muted:Shelf.Faint);
        }
        g.SmoothingMode=SmoothingMode.AntiAlias;
        if(news)Shelf.Circle(g,Width-S(44),Height/2f,S(5),Shelf.Blue);
        using var pen=new Pen(Enabled?Shelf.Muted:Shelf.Empty,Math.Max(1.2f,S(3)/2f)){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
        float x=Width-S(22),y=Height/2f,a=S(4);
        g.DrawLines(pen,new[]{new PointF(x-a/2,y-a),new PointF(x+a/2,y),new PointF(x-a/2,y+a)});
    }
}

// A check box with round corners, or a switch at the right end of its line.
internal sealed class SoftCheck : CheckBox
{
    bool sliding;
    string about="";
    internal SoftCheck()
    {
        Cursor=Cursors.Hand;UseMnemonic=false;ForeColor=Color.White;
        SetStyle(ControlStyles.AllPaintingInWmPaint|ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
    }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool Switch{get=>sliding;set{sliding=value;Invalidate();}}
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal string About{get=>about;set{about=value;AccessibleDescription=value;Invalidate();}}
    int S(int v)=>Shelf.S(this,v);
    public override Size GetPreferredSize(Size proposed)=>new(TextRenderer.MeasureText(Text,Font,new Size(int.MaxValue,int.MaxValue),TextFormatFlags.SingleLine|TextFormatFlags.NoPadding|TextFormatFlags.NoPrefix).Width+S(sliding?56:32),Math.Max(S(28),MinimumSize.Height));
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;
        g.Clear(Shelf.Behind(this));
        var color=Enabled?ForeColor:Shelf.Faint;
        if(sliding)
        {
            var r=new RectangleF(Width-S(41),(Height-S(22))/2f,S(40),S(22));
            Shelf.Fill(g,r,r.Height/2,Checked&&Enabled?Shelf.Purple:Shelf.Empty);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            Shelf.Circle(g,Checked?r.Right-r.Height/2:r.X+r.Height/2,r.Y+r.Height/2,S(8),Checked&&Enabled?Shelf.Ink:Shelf.Muted);
            if(Focused&&ShowFocusCues)Shelf.Edge(g,RectangleF.Inflate(r,1,1),r.Height/2,Color.White);
            if(about=="")Shelf.Text(g,Text,Font,new Rectangle(0,0,Width-S(52),Height),color);
            else
            {
                using var small=Shelf.Font(S(12));
                Shelf.Text(g,Text,Font,new Rectangle(0,Height/2-S(20),Width-S(52),S(21)),color);
                Shelf.Text(g,about,small,new Rectangle(0,Height/2+S(1),Width-S(52),S(17)),Shelf.Muted);
            }
            return;
        }
        var box=new RectangleF(S(1),(Height-S(18))/2f,S(18),S(18));
        Shelf.Tickbox(g,box,Checked,Enabled);
        if(Focused&&ShowFocusCues)Shelf.Edge(g,RectangleF.Inflate(box,1,1),S(6),Color.White);
        Shelf.Text(g,Text,Font,new Rectangle(S(28),0,Width-S(28),Height),color);
    }
}

// One of a few choices beside each other.
internal sealed class SoftRadio : RadioButton
{
    internal SoftRadio()
    {
        Cursor=Cursors.Hand;UseMnemonic=false;
        SetStyle(ControlStyles.AllPaintingInWmPaint|ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;
        g.Clear(Shelf.Behind(this));
        var r=new RectangleF(0,0,Width-0.5f,Height-0.5f);
        Shelf.Fill(g,r,Shelf.S(this,10),Checked?Shelf.Badge:Shelf.Pane);
        if(Focused&&ShowFocusCues)Shelf.Edge(g,new RectangleF(0,0,Width,Height),Shelf.S(this,10),Shelf.Purple);
        Shelf.Text(g,Text,Font,ClientRectangle,!Enabled?Shelf.Faint:Checked?Color.White:Shelf.Muted,TextFormatFlags.HorizontalCenter);
    }
}

// A list that opens. Windows draws its own with a light button, so this one draws itself.
internal sealed class SoftChoice : ComboBox
{
    bool hot;
    internal SoftChoice()
    {
        DropDownStyle=ComboBoxStyle.DropDownList;DrawMode=DrawMode.OwnerDrawFixed;FlatStyle=FlatStyle.Flat;
        BackColor=Shelf.Lit;ForeColor=Color.White;ItemHeight=28;Cursor=Cursors.Hand;
        SetStyle(ControlStyles.AllPaintingInWmPaint|ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
        Shelf.DarkBars(this);
    }
    int S(int v)=>Shelf.S(this,v);
    protected override void OnMouseEnter(EventArgs e){hot=true;Invalidate();base.OnMouseEnter(e);}
    protected override void OnMouseLeave(EventArgs e){hot=false;Invalidate();base.OnMouseLeave(e);}
    protected override void OnSelectedIndexChanged(EventArgs e){Invalidate();base.OnSelectedIndexChanged(e);}
    protected override void OnGotFocus(EventArgs e){Invalidate();base.OnGotFocus(e);}
    protected override void OnLostFocus(EventArgs e){Invalidate();base.OnLostFocus(e);}
    protected override void OnDropDownClosed(EventArgs e){Invalidate();base.OnDropDownClosed(e);}
    protected override void OnHandleCreated(EventArgs e){base.OnHandleCreated(e);ItemHeight=S(28);}
    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        // Windows also asks for the closed part, which OnPaint draws.
        if((e.State&DrawItemState.ComboBoxEdit)!=0){Invalidate();return;}
        bool picked=(e.State&DrawItemState.Selected)!=0;
        using(var fill=new SolidBrush(Shelf.MenuBack))e.Graphics.FillRectangle(fill,e.Bounds);
        if(e.Index<0)return;
        if(picked)Shelf.Fill(e.Graphics,new RectangleF(e.Bounds.X+2,e.Bounds.Y+1,e.Bounds.Width-4,e.Bounds.Height-2),S(6),Shelf.MenuPicked);
        Shelf.Text(e.Graphics,GetItemText(Items[e.Index])??"",Font,new Rectangle(e.Bounds.X+S(11),e.Bounds.Y,e.Bounds.Width-S(16),e.Bounds.Height),Color.White);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;
        g.Clear(Shelf.Behind(this));
        Shelf.Fill(g,new RectangleF(0,0,Width-0.5f,Height-0.5f),S(10),!Enabled?Shelf.Strip:hot?Shelf.Mix(BackColor,Color.White,0.06):BackColor);
        if(Focused&&ShowFocusCues)Shelf.Edge(g,new RectangleF(0,0,Width,Height),S(10),Shelf.Purple);
        var color=Enabled?ForeColor:Shelf.Faint;
        if(SelectedIndex>=0)Shelf.Text(g,GetItemText(SelectedItem)??"",Font,new Rectangle(S(13),0,Width-S(42),Height),color);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        using var pen=new Pen(Enabled?Shelf.Muted:Shelf.Empty,Math.Max(1.2f,S(3)/2f)){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
        float x=Width-S(18),y=Height/2f,a=S(4);
        g.DrawLines(pen,new[]{new PointF(x-a,y-a/2),new PointF(x,y+a/2),new PointF(x+a,y-a/2)});
    }
}

// The icon at the top left of a window, on its own small square.
internal sealed class IconTile : Control
{
    readonly string mark;
    readonly Color tint,ground;
    internal IconTile(string glyph,Color color,Color back)
    {
        mark=glyph;tint=color;ground=back;TabStop=false;
        SetStyle(ControlStyles.AllPaintingInWmPaint|ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
        SetStyle(ControlStyles.Selectable,false);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Shelf.Behind(this));
        Shelf.Fill(e.Graphics,new RectangleF(0,0,Width-0.5f,Height-0.5f),Shelf.S(this,12),ground);
        if(mark=="raise")Shelf.Raise(e.Graphics,Width/2f,Height/2f,Shelf.S(this,20),tint);
        else Shelf.Glyph(e.Graphics,mark,Shelf.S(this,19),ClientRectangle,tint);
    }
}

// Six digits to compare, each on its own tile.
internal sealed class Digits : Label
{
    internal Digits(){DoubleBuffered=true;}
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;
        g.Clear(Shelf.Behind(this));
        var signs=Text.Where(c=>c!=' ').ToArray();
        if(signs.Length==0)return;
        int S(int v)=>Shelf.S(this,v);
        int wide=S(58),gap=S(10),middle=S(14),x=(Width-signs.Length*wide-(signs.Length-1)*gap-middle)/2;
        bool real=char.IsDigit(signs[0]);
        using var font=Shelf.Font(S(real?34:20),true);
        for(int i=0;i<signs.Length;i++)
        {
            var r=new Rectangle(x,0,wide,Height-1);
            Shelf.Fill(g,r,S(12),Shelf.Lit);
            Shelf.Text(g,signs[i].ToString(),font,r,real?Color.White:Shelf.Faint,TextFormatFlags.HorizontalCenter);
            x+=wide+gap+(i==signs.Length/2-1?middle:0);
        }
    }
}

// Names with a check box each.
internal sealed class TickList : ListBox
{
    readonly List<bool> on=new();
    internal TickList()
    {
        DrawMode=DrawMode.OwnerDrawFixed;ItemHeight=30;IntegralHeight=false;BorderStyle=BorderStyle.None;BackColor=Shelf.Back;ForeColor=Color.White;Cursor=Cursors.Hand;
        Shelf.DarkBars(this);
    }
    internal void Add(string name,bool ticked){on.Add(ticked);Items.Add(name);}
    internal bool GetItemChecked(int i)=>on[i];
    internal void SetItemChecked(int i,bool ticked){on[i]=ticked;if(IsHandleCreated)Invalidate(GetItemRectangle(i));}
    protected override void OnHandleCreated(EventArgs e){base.OnHandleCreated(e);ItemHeight=Shelf.S(this,30);}
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        int i=IndexFromPoint(e.Location);
        if(e.Button==MouseButtons.Left&&i>=0&&i<on.Count&&GetItemRectangle(i).Contains(e.Location))SetItemChecked(i,!on[i]);
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if(e.KeyCode==Keys.Space&&SelectedIndex>=0){SetItemChecked(SelectedIndex,!on[SelectedIndex]);e.Handled=e.SuppressKeyPress=true;}
        base.OnKeyDown(e);
    }
    protected override void OnGotFocus(EventArgs e){Invalidate();base.OnGotFocus(e);}
    protected override void OnLostFocus(EventArgs e){Invalidate();base.OnLostFocus(e);}
    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        using(var fill=new SolidBrush(BackColor))e.Graphics.FillRectangle(fill,e.Bounds);
        if(e.Index<0||e.Index>=on.Count)return;
        int side=Shelf.S(this,18);
        var box=new RectangleF(e.Bounds.X+1,e.Bounds.Y+(e.Bounds.Height-side)/2f,side,side);
        Shelf.Tickbox(e.Graphics,box,on[e.Index],Enabled);
        if(Focused&&SelectedIndex==e.Index)Shelf.Edge(e.Graphics,RectangleF.Inflate(box,1,1),side/3f,Color.White);
        Shelf.Text(e.Graphics,Items[e.Index].ToString()??"",Font,new Rectangle(e.Bounds.X+side+Shelf.S(this,10),e.Bounds.Y,e.Bounds.Width-side-Shelf.S(this,10),e.Bounds.Height),ForeColor);
    }
}

// Lines of text to choose one from.
internal sealed class SoftList : ListBox
{
    internal SoftList()
    {
        DrawMode=DrawMode.OwnerDrawFixed;ItemHeight=30;IntegralHeight=false;BorderStyle=BorderStyle.None;BackColor=Shelf.Strip;ForeColor=Color.White;
        Shelf.DarkBars(this);
    }
    protected override void OnHandleCreated(EventArgs e){base.OnHandleCreated(e);ItemHeight=Shelf.S(this,30);}
    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        using(var fill=new SolidBrush(BackColor))e.Graphics.FillRectangle(fill,e.Bounds);
        if(e.Index<0||e.Index>=Items.Count)return;
        if((e.State&DrawItemState.Selected)!=0)Shelf.Fill(e.Graphics,new RectangleF(e.Bounds.X,e.Bounds.Y+1,e.Bounds.Width-1,e.Bounds.Height-2),Shelf.S(this,8),Shelf.Picked);
        Shelf.Text(e.Graphics,Items[e.Index].ToString()??"",Font,new Rectangle(e.Bounds.X+Shelf.S(this,10),e.Bounds.Y,e.Bounds.Width-Shelf.S(this,16),e.Bounds.Height),ForeColor);
    }
}
