using System.Text;

namespace Lantern;

[Flags] internal enum Ink:byte{None=0,Bold=1,Dim=2,Italic=4,Underline=8,Reverse=16,Hidden=32,Strike=64}
// Colors: -1 is the default, 0 to 255 the palette, and from 0x1000000 a full RGB color.
internal readonly record struct Look(int Fore,int Back,Ink Ink){internal static readonly Look Plain=new(-1,-1,Ink.None);}
// Rune 0 is the right half of a wide character.
internal record struct Glyph(int Rune,Look Look){internal static Glyph Blank(Look look)=>new(' ',new(-1,look.Back,Ink.None));}

// What a program on the other side sees as its terminal. It understands what xterm does as far as shells, editors
// and full-screen tools need it. Requests that would reach this PC, such as reading or setting the clipboard, are ignored.
internal sealed class Terminal
{
    internal const int MaxHistory=10000;
    internal int Columns{get;private set;}
    internal int Rows{get;private set;}
    internal int Row,Column;
    internal bool ShowCursor=true,ArrowKeysForPrograms,BracketedPaste,Alternate;
    // Lines that scrolled off the top. Dropped counts those that are gone, so a line keeps its number.
    readonly List<Glyph[]> history=[];
    internal long Dropped{get;private set;}
    internal int History=>history.Count;
    internal Action<string> Reply=_=>{};
    Glyph[][] lines;
    Glyph[][]? main;
    Look look=Look.Plain;
    int top,bottom;
    bool wrap=true,wrapNext,insert,origin;
    bool[] tabs;
    (int Row,int Column,Look Look,bool Origin,bool G0,bool G1,bool Shift) saved,savedMain;
    bool drawing0,drawing1,shift; // The line drawing set in G0 or G1, and which of the two is in use.
    int last=' ';
    readonly Decoder decoder=new UTF8Encoding(false,false).GetDecoder();
    readonly char[] chars=new char[8192];
    char high;
    enum State{Text,Escape,Control,String,StringEscape,Charset0,Charset1,Hash,Skip}
    State state;
    readonly StringBuilder control=new();

    internal Terminal(int columns,int rows)
    {
        Columns=columns;Rows=rows;bottom=rows-1;
        lines=Fresh(rows,columns);tabs=Stops(columns);
    }
    static bool[] Stops(int columns)=>[..Enumerable.Range(0,columns).Select(i=>i%8==0)];
    static Glyph[] Line(int columns,Look look){var line=new Glyph[columns];Array.Fill(line,Glyph.Blank(look));return line;}
    static Glyph[][] Fresh(int rows,int columns)=>[..Enumerable.Range(0,rows).Select(_=>Line(columns,Look.Plain))];
    // Index 0 is the oldest line that is still kept.
    internal Glyph[] this[int line]=>line<history.Count?history[line]:lines[line-history.Count];
    internal int Total=>history.Count+Rows;
    internal string Text(int line)
    {
        var s=new StringBuilder();
        foreach(var g in this[line])if(g.Rune!=0)s.Append(new Rune(g.Rune).ToString());
        return s.ToString().TrimEnd();
    }
    internal void ClearHistory(){Dropped+=history.Count;history.Clear();}

    internal void Feed(ReadOnlySpan<byte> data)
    {
        while(data.Length>0)
        {
            int part=Math.Min(data.Length,4096);
            int n=decoder.GetChars(data[..part],chars,false);
            for(int i=0;i<n;i++)Take(chars[i]);
            data=data[part..];
        }
    }
    void Take(char c)
    {
        if(char.IsHighSurrogate(c)){high=c;return;}
        int rune=char.IsLowSurrogate(c)?high!=0?char.ConvertToUtf32(high,c):0xFFFD:c;
        high='\0';
        // A new escape sequence ends an unfinished one.
        if(state is State.String or State.StringEscape)
        {
            if(state==State.StringEscape){state=State.Text;if(rune!='\\')Escape(rune);}
            else if(rune==0x1b)state=State.StringEscape;
            else if(rune is 0x07 or 0x18 or 0x1a)state=State.Text;
            return;
        }
        if(rune==0x1b){state=State.Escape;return;}
        if(rune is 0x18 or 0x1a){state=State.Text;return;}
        if(rune<0x20){Command(rune);return;}
        if(rune==0x7f)return;
        switch(state)
        {
            case State.Text:if(rune is >=0x80 and <0xa0)return;Print(rune);break;
            case State.Escape:Escape(rune);break;
            case State.Charset0:drawing0=rune=='0';state=State.Text;break;
            case State.Charset1:drawing1=rune=='0';state=State.Text;break;
            case State.Skip:state=State.Text;break;
            case State.Hash:
                state=State.Text;
                if(rune=='8')foreach(var line in lines)Array.Fill(line,new('E',Look.Plain));
                break;
            case State.Control:
                if(rune is >=0x40 and <=0x7e){state=State.Text;Control((char)rune);}
                else if(control.Length<256)control.Append((char)rune);
                break;
        }
    }
    void Command(int c)
    {
        switch(c)
        {
            case 8:if(Column>0)Column--;wrapNext=false;break;
            case 9:Tab(1);break;
            case 10 or 11 or 12:Down();break;
            case 13:Column=0;wrapNext=false;break;
            case 14:shift=true;break;
            case 15:shift=false;break;
        }
    }
    void Tab(int times)
    {
        for(;times>0&&Column<Columns-1;times--)do Column++;while(Column<Columns-1&&!tabs[Column]);
        for(;times<0&&Column>0;times++)do Column--;while(Column>0&&!tabs[Column]);
        wrapNext=false;
    }
    void Escape(int c)
    {
        state=State.Text;
        switch(c)
        {
            case '[':control.Clear();state=State.Control;break;
            case ']' or 'P' or '_' or '^' or 'X':state=State.String;break;
            case '(':state=State.Charset0;break;
            case ')':state=State.Charset1;break;
            case '*' or '+' or '%' or ' ':state=State.Skip;break; // One more character follows that Lantern has no use for.
            case '#':state=State.Hash;break;
            case '7':Save();break;
            case '8':Restore();break;
            case 'D':Down();break;
            case 'E':Column=0;Down();break;
            case 'M':
                wrapNext=false;
                if(Row==top)Scroll(top,bottom,-1);else if(Row>0)Row--;
                break;
            case 'H':tabs[Column]=true;break;
            case 'c':Reset();break;
        }
    }
    void Reset()
    {
        if(Alternate)Switch(false);
        look=Look.Plain;top=0;bottom=Rows-1;wrap=true;wrapNext=insert=origin=false;drawing0=drawing1=shift=false;
        ShowCursor=true;ArrowKeysForPrograms=BracketedPaste=false;tabs=Stops(Columns);
        lines=Fresh(Rows,Columns);Row=Column=0;saved=default;saved.Look=Look.Plain;
    }
    void Save()=>saved=(Row,Column,look,origin,drawing0,drawing1,shift);
    void Restore()
    {
        (Row,Column,look,origin,drawing0,drawing1,shift)=saved;
        Row=Math.Min(Row,Rows-1);Column=Math.Min(Column,Columns-1);wrapNext=false;
    }
    void Down()
    {
        wrapNext=false;
        if(Row==bottom)Scroll(top,bottom,1);else if(Row<Rows-1)Row++;
    }
    // Positive moves the text up.
    void Scroll(int from,int to,int count)
    {
        int size=to-from+1;
        for(int n=Math.Min(Math.Abs(count),size);n>0;n--)
            if(count>0)
            {
                // Only what leaves the top of the normal screen is worth keeping.
                if(from==0&&!Alternate)
                {
                    history.Add(lines[0]);
                    if(history.Count>MaxHistory+500){history.RemoveRange(0,500);Dropped+=500;}
                }
                Array.Copy(lines,from+1,lines,from,size-1);
                lines[to]=Line(Columns,look);
            }
            else
            {
                Array.Copy(lines,from,lines,from+1,size-1);
                lines[from]=Line(Columns,look);
            }
    }
    const string Boxes="◆▒␉␌␍␊°±␤␋┘┐┌└┼⎺⎻─⎼⎽├┤┴┬│≤≥π≠£·";
    internal static int Width(int r)
    {
        if(r<0x300)return 1;
        if(r is >=0x300 and <=0x36f or >=0x200b and <=0x200f or >=0xfe00 and <=0xfe0f or >=0x20d0 and <=0x20ff or 0xfeff or >=0xe0100 and <=0xe01ef)return 0;
        return r is >=0x1100 and <=0x115f or >=0x2e80 and <=0x303e or >=0x3041 and <=0xa4cf or >=0xac00 and <=0xd7a3 or >=0xf900 and <=0xfaff or
            >=0xfe30 and <=0xfe6f or >=0xff00 and <=0xff60 or >=0xffe0 and <=0xffe6 or >=0x1f300 and <=0x1f64f or >=0x1f680 and <=0x1f6ff or >=0x1f900 and <=0x1f9ff or >=0x20000 and <=0x3fffd?2:1;
    }
    void Print(int rune)
    {
        if((shift?drawing1:drawing0)&&rune is >=0x60 and <=0x7e)rune=Boxes[rune-0x60];
        int width=Width(rune);
        if(width==0||width>Columns)return;
        last=rune;
        if(wrapNext||width==2&&Column==Columns-1&&wrap){Column=0;Down();}
        if(width==2&&Column==Columns-1)return;
        var line=lines[Row];
        if(insert)Shift(line,Column,width);
        Split(line,Column);Split(line,Column+width);
        line[Column]=new(rune,look);
        if(width==2)line[Column+1]=new(0,look);
        Column+=width;
        if(Column>=Columns){Column=Columns-1;wrapNext=wrap;}
    }
    // Half of a wide character cannot stay behind.
    static void Split(Glyph[] line,int at)
    {
        if(at<=0||at>=line.Length||line[at].Rune!=0)return;
        line[at-1]=Glyph.Blank(line[at-1].Look);line[at]=Glyph.Blank(line[at].Look);
    }
    void Shift(Glyph[] line,int at,int count)
    {
        Split(line,at);
        count=Math.Clamp(count,-(Columns-at),Columns-at);
        if(count>0){Array.Copy(line,at,line,at+count,Columns-at-count);Array.Fill(line,Glyph.Blank(look),at,count);}
        else if(count<0){Split(line,at-count);Array.Copy(line,at-count,line,at,Columns-at+count);Array.Fill(line,Glyph.Blank(look),Columns+count,-count);}
        if(line[^1].Rune!=0&&Width(line[^1].Rune)==2)line[^1]=Glyph.Blank(line[^1].Look);
    }
    void Erase(int row,int from,int to)
    {
        var line=lines[row];
        Split(line,from);Split(line,to);
        Array.Fill(line,Glyph.Blank(look),from,to-from);
    }
    void Go(int row,int column)
    {
        int low=origin?top:0,high=origin?bottom:Rows-1;
        Row=(int)Math.Clamp((long)row+low,low,high);Column=Math.Clamp(column,0,Columns-1);wrapNext=false;
    }
    void Control(char final)
    {
        string text=control.ToString();
        char mark=text.Length>0&&text[0] is >='<' and <='?'?text[0]:'\0';
        if(mark!='\0')text=text[1..];
        char middle=text.Length>0&&text[^1] is >=' ' and <='/'?text[^1]:'\0';
        if(middle!='\0'){if(middle=='!'&&final=='p')Soft();return;}
        var fields=text.Split(';');
        int At(int i,int none)=>i<fields.Length&&long.TryParse(fields[i].Split(':')[0],out long v)&&v>0?(int)Math.Min(v,65535):none;
        int n=At(0,1);
        if(mark=='?')
        {
            if(final is 'h' or 'l')foreach(var f in fields)if(int.TryParse(f,out int mode))Mode(mode,final=='h');
            if(final is 'J' or 'K')Clear(final,At(0,0));
            return;
        }
        if(mark=='>'){if(final=='c')Reply("\x1b[>0;10;0c");return;}
        if(mark!='\0')return;
        switch(final)
        {
            case '@':Shift(lines[Row],Column,n);wrapNext=false;break;
            case 'A':Row=Math.Max(Row-n,Row>=top?top:0);wrapNext=false;break;
            case 'B' or 'e':Row=Math.Min(Row+n,Row<=bottom?bottom:Rows-1);wrapNext=false;break;
            case 'C' or 'a':Column=Math.Min(Column+n,Columns-1);wrapNext=false;break;
            case 'D':Column=Math.Max(Column-n,0);wrapNext=false;break;
            case 'E':Row=Math.Min(Row+n,Row<=bottom?bottom:Rows-1);Column=0;wrapNext=false;break;
            case 'F':Row=Math.Max(Row-n,Row>=top?top:0);Column=0;wrapNext=false;break;
            case 'G' or '`':Column=Math.Min(n,Columns)-1;wrapNext=false;break;
            case 'd':Go(n-1,Column);break;
            case 'H' or 'f':Go(n-1,At(1,1)-1);break;
            case 'I':Tab(n);break;
            case 'Z':Tab(-n);break;
            case 'J' or 'K':Clear(final,At(0,0));break;
            case 'L':if(Row>=top&&Row<=bottom){Scroll2(-n);Column=0;wrapNext=false;}break;
            case 'M':if(Row>=top&&Row<=bottom){Scroll2(n);Column=0;wrapNext=false;}break;
            case 'P':Shift(lines[Row],Column,-n);wrapNext=false;break;
            case 'X':Erase(Row,Column,Math.Min(Columns,Column+n));wrapNext=false;break;
            case 'S':Scroll(top,bottom,n);break;
            case 'T':if(fields.Length==1)Scroll(top,bottom,-n);break;
            case 'b':for(int i=Math.Min(n,Columns*Rows);i>0;i--)Print(last);break;
            case 'c':if(At(0,0)==0)Reply("\x1b[?1;2c");break;
            case 'g':if(At(0,0)==0)tabs[Column]=false;else if(At(0,0)==3)Array.Clear(tabs);break;
            case 'h' or 'l':foreach(var f in fields)if(f=="4")insert=final=='h';break;
            case 'm':Style(fields);break;
            case 'n':
                if(At(0,0)==5)Reply("\x1b[0n");
                else if(At(0,0)==6)Reply($"\x1b[{Row+1-(origin?top:0)};{Column+1}R");
                break;
            case 'r':
                int a=n-1,b=Math.Min(At(1,Rows),Rows)-1;
                if(a<b){top=a;bottom=b;Go(0,0);}
                break;
            case 's':Save();break;
            case 'u':Restore();break;
        }
    }
    // Inserting and deleting lines happens below the cursor and never belongs in the history.
    void Scroll2(int count)
    {
        bool normal=Alternate;Alternate=true;
        try{Scroll(Row,bottom,count);}finally{Alternate=normal;}
    }
    void Soft(){look=Look.Plain;top=0;bottom=Rows-1;wrap=true;insert=origin=wrapNext=false;ShowCursor=true;ArrowKeysForPrograms=false;drawing0=drawing1=shift=false;}
    void Clear(char kind,int part)
    {
        wrapNext=false;
        if(kind=='J')
        {
            if(part==3){ClearHistory();return;}
            for(int r=part==0?Row+1:0;r<(part==1?Row:Rows);r++)Erase(r,0,Columns);
            if(part==2)return;
        }
        Erase(Row,part==0?Column:0,part==1?Column+1:Columns);
    }
    void Mode(int mode,bool on)
    {
        switch(mode)
        {
            case 1:ArrowKeysForPrograms=on;break;
            case 6:origin=on;Go(0,0);break;
            case 7:wrap=on;wrapNext=false;break;
            case 25:ShowCursor=on;break;
            case 47 or 1047:Switch(on);break;
            case 1048:if(on)Save();else Restore();break;
            case 1049:
                if(on==Alternate)break;
                if(on){Save();savedMain=saved;Switch(true);}
                else{Switch(false);saved=savedMain;Restore();}
                break;
            case 2004:BracketedPaste=on;break;
        }
    }
    void Switch(bool on)
    {
        if(on==Alternate)return;
        if(on){main=lines;lines=Fresh(Rows,Columns);}
        else{lines=main!;main=null;}
        Alternate=on;top=0;bottom=Rows-1;wrapNext=false;
    }
    void Style(string[] fields)
    {
        for(int i=0;i<fields.Length;i++)
        {
            var parts=fields[i].Split(':');
            int code=int.TryParse(parts[0],out int v)?v:0;
            Ink On(Ink ink)=>look.Ink|ink;Ink Off(Ink ink)=>look.Ink&~ink;
            switch(code)
            {
                case 0:look=Look.Plain;break;
                case 1:look=look with{Ink=On(Ink.Bold)};break;
                case 2:look=look with{Ink=On(Ink.Dim)};break;
                case 3:look=look with{Ink=On(Ink.Italic)};break;
                case 4:look=look with{Ink=parts is [_,"0"]?Off(Ink.Underline):On(Ink.Underline)};break;
                case 7:look=look with{Ink=On(Ink.Reverse)};break;
                case 8:look=look with{Ink=On(Ink.Hidden)};break;
                case 9:look=look with{Ink=On(Ink.Strike)};break;
                case 21:look=look with{Ink=On(Ink.Underline)};break;
                case 22:look=look with{Ink=Off(Ink.Bold|Ink.Dim)};break;
                case 23:look=look with{Ink=Off(Ink.Italic)};break;
                case 24:look=look with{Ink=Off(Ink.Underline)};break;
                case 27:look=look with{Ink=Off(Ink.Reverse)};break;
                case 28:look=look with{Ink=Off(Ink.Hidden)};break;
                case 29:look=look with{Ink=Off(Ink.Strike)};break;
                case >=30 and <=37:look=look with{Fore=code-30};break;
                case 39:look=look with{Fore=-1};break;
                case >=40 and <=47:look=look with{Back=code-40};break;
                case 49:look=look with{Back=-1};break;
                case >=90 and <=97:look=look with{Fore=code-82};break;
                case >=100 and <=107:look=look with{Back=code-92};break;
                case 38 or 48 or 58:
                    int? color=null;
                    static int Byte(string s)=>int.TryParse(s,out int b)?Math.Clamp(b,0,255):0;
                    if(parts.Length>1)
                    {
                        if(parts[1]=="5"&&parts.Length>2)color=Byte(parts[2]);
                        else if(parts[1]=="2"&&parts.Length>4)color=0x1000000|Byte(parts[^3])<<16|Byte(parts[^2])<<8|Byte(parts[^1]);
                    }
                    else if(i+2<fields.Length&&fields[i+1]=="5"){color=Byte(fields[i+2]);i+=2;}
                    else if(i+4<fields.Length&&fields[i+1]=="2"){color=0x1000000|Byte(fields[i+2])<<16|Byte(fields[i+3])<<8|Byte(fields[i+4]);i+=4;}
                    else i=fields.Length;
                    if(color is {} c&&code!=58)look=code==38?look with{Fore=c}:look with{Back=c};
                    break;
            }
        }
    }
    internal void Resize(int columns,int rows)
    {
        if(columns==Columns&&rows==Rows)return;
        Glyph[] Fit(Glyph[] old)
        {
            if(old.Length==columns)return old;
            var line=Line(columns,Look.Plain);
            Array.Copy(old,line,Math.Min(old.Length,columns));
            if(columns<old.Length&&old[columns].Rune==0)line[^1]=Glyph.Blank(line[^1].Look);
            return line;
        }
        // The normal screen keeps its last lines. It gives lines to the history, or takes some back.
        Glyph[][] Tall(Glyph[][] old,ref int row)
        {
            var next=old.ToList();
            while(next.Count>rows)
            {
                if(row<next.Count-1){next.RemoveAt(next.Count-1);continue;}
                history.Add(next[0]);next.RemoveAt(0);row--;
            }
            while(next.Count<rows)
            {
                if(history.Count>0&&row==next.Count-1){next.Insert(0,history[^1]);history.RemoveAt(history.Count-1);row++;}
                else next.Add(Line(columns,Look.Plain));
            }
            return [..next.Select(Fit)];
        }
        if(Alternate)
        {
            main=Tall(main!,ref savedMain.Row);
            lines=[..Enumerable.Range(0,rows).Select(i=>i<lines.Length?Fit(lines[i]):Line(columns,Look.Plain))];
        }
        else lines=Tall(lines,ref Row);
        var stops=Stops(columns);Array.Copy(tabs,stops,Math.Min(tabs.Length,columns));tabs=stops;
        Columns=columns;Rows=rows;top=0;bottom=rows-1;wrapNext=false;
        Row=Math.Clamp(Row,0,rows-1);Column=Math.Clamp(Column,0,columns-1);
        savedMain.Row=Math.Clamp(savedMain.Row,0,rows-1);
    }

    internal static void Check()
    {
        static void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Terminal: "+what);}
        static Terminal Run(string text,int columns=20,int rows=5){var t=new Terminal(columns,rows);t.Feed(Encoding.UTF8.GetBytes(text));return t;}
        static string Screen(Terminal t)=>string.Join("|",Enumerable.Range(t.History,t.Rows).Select(t.Text)).TrimEnd('|');
        void Shows(string input,string expected,string what,int columns=20,int rows=5){var t=Run(input,columns,rows);Require(Screen(t)==expected,what+": "+Screen(t));}
        Shows("one\r\ntwo\b\bX","one|tXo","lines and backspace");
        Shows("abcdefg","abcde|fg","wrapping",5);
        Shows("abcde\rX","Xbcde","no wrap before the next character",5);
        Shows("a\tb\x1b[2Zc","c       b","tabs");
        Shows("12345\x1b[3D\x1b[P","1245","delete characters");
        Shows("12345\x1b[3D\x1b[2@","12  345","insert characters");
        Shows("12345\x1b[3D\x1b[K\r\nabc\x1b[1K","12","erase in line");
        Shows("a\r\nb\r\nc\x1b[2;1H\x1b[L","a||b|c","insert line");
        Shows("a\r\nb\r\nc\x1b[2;1H\x1b[M","a|c","delete line");
        Shows("a\r\nb\r\nc\r\nd\r\ne\x1b[2;4r\x1b[4;1H\nX","a|c|d|X|e","scroll region");
        Shows("a\r\nb\r\nc\x1b[1;2r\x1b[1;1H\x1bM","|a|c","reverse scroll in a region");
        Shows("\x1b(0lqk\x1b(B lqk","┌─┐ lqk","line drawing");
        Shows("\x1b]0;title\u0007A\x1b]52;c;aGk=\x1b\\B\x1bPq#0\x1b\\C","ABC","titles, clipboard and images are ignored");
        Shows("日本x\x1b[2DY","日 Yx","wide characters");
        Shows("x\x1b[3b","xxxx","repeat");
        Shows("e\u0301!","e!","combining marks do not move the cursor");
        Shows("\x1b[?1049hfull\x1b[?1049lshell","shell","the normal screen comes back");
        Shows("\x1b[99999999999;5HA\x1b[;;;mB","||||    AB","strange numbers");
        var split=new Terminal(20,2);
        foreach(byte b in "é\x1b[3"u8.ToArray())split.Feed([b]);
        split.Feed("1mr"u8);
        Require(split.Text(0)=="ér"&&split[0][1].Look.Fore==1,"sequences and characters in pieces");
        var color=Run("\x1b[1;38;5;200;48;2;1;2;3mA\x1b[0;7mB\x1b[38:2::9:8:7mC");
        Require(color[0][0].Look==new Look(200,0x1010203,Ink.Bold)&&color[0][1].Look==new Look(-1,-1,Ink.Reverse)&&color[0][2].Look.Fore==0x1090807,"colors");
        var scroll=Run(string.Join("\r\n",Enumerable.Range(1,12)),20,5);
        Require(scroll.History==7&&scroll.Text(0)=="1"&&scroll.Text(11)=="12","history");
        scroll.Resize(10,8);
        Require(scroll.History==4&&scroll.Text(11)=="12"&&scroll.Row==7,"taller window");
        scroll.Resize(30,3);
        Require(scroll.History==9&&scroll.Text(11)=="12"&&scroll.Row==2,"shorter window");
        var editor=Run("prompt\r\n\x1b[?1049h\x1b[2J\x1b[Hfile");
        editor.Resize(40,10);editor.Feed("\x1b[?1049l$"u8);
        Require(Screen(editor)=="prompt|$","resize behind an editor: "+Screen(editor));
        string said="";
        var ask=new Terminal(20,5){Reply=s=>said+=s};
        ask.Feed("ab\x1b[6n\x1b[c\x1b[5n"u8);
        Require(said=="\x1b[1;3R\x1b[?1;2c\x1b[0n","answers");
        // Whatever arrives, the terminal must survive it.
        var random=new Random(5);
        var noise=new Terminal(17,6);
        const string likely="\x1b[0123456789;?hlmHJKLMPS@XrABCDrT()#8\r\n\tab日";
        for(int i=0;i<3000;i++)
        {
            noise.Feed(Encoding.UTF8.GetBytes([..Enumerable.Range(0,20).Select(_=>likely[random.Next(likely.Length)])]));
            if(i%50==0)noise.Resize(random.Next(2,40),random.Next(2,20));
            Require(noise.Row>=0&&noise.Row<noise.Rows&&noise.Column>=0&&noise.Column<noise.Columns,"cursor stays inside");
        }
    }
}
