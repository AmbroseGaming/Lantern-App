namespace Lantern;

// A question or a message in Lantern's own look, called like the one of Windows.
internal sealed class LanternBox : SupportForm
{
    readonly DialogResult escape;
    LanternBox(string text,string title,MessageBoxButtons buttons,MessageBoxIcon icon,MessageBoxDefaultButton first,bool owned):base(title,200,480)
    {
        Text=title is ""or"Lantern"?"Lantern":title.StartsWith("Lantern  ")?title:"Lantern  •  "+title;
        MinimizeBox=false;ShowInTaskbar=!owned;
        StartPosition=owned?FormStartPosition.CenterParent:FormStartPosition.CenterScreen;
        var (glyph,color,ground)=icon switch{
            MessageBoxIcon.Warning=>(Shelf.Warn,Shelf.Amber,Shelf.DarkAmber),MessageBoxIcon.Error=>(Shelf.Warn,Shelf.Rose,Shelf.DarkRed),
            MessageBoxIcon.Question=>(Shelf.Ask,Shelf.Purple,Shelf.DarkPurple),_=>(Shelf.Info,Shelf.Purple,Shelf.DarkPurple)};
        // The first sentence is the heading when it is short enough for one.
        var (head,rest)=Split(text,title);
        Head(glyph,head,rest,color,ground);
        Button Answer(string label,DialogResult result,bool main)
        {
            var b=Make(label,(_,_)=>DialogResult=result,main);
            b.DialogResult=result;
            return b;
        }
        string yes=buttons==MessageBoxButtons.YesNo&&title is not ("" or "Lantern" or "Private network")&&title.Length<=22&&!title.EndsWith('?')?title:"Yes";
        var list=buttons switch{
            MessageBoxButtons.YesNo=>new[]{Answer("No",DialogResult.No,false),Answer(yes,DialogResult.Yes,true)},
            MessageBoxButtons.OKCancel=>[Answer("Cancel",DialogResult.Cancel,false),Answer("OK",DialogResult.OK,true)],
            MessageBoxButtons.YesNoCancel=>[Answer("Cancel",DialogResult.Cancel,false),Answer("No",DialogResult.No,false),Answer("Yes",DialogResult.Yes,true)],
            _=>[Answer("OK",DialogResult.OK,true)]};
        Foot(list);
        // Windows counts the buttons from the first answer, here from the right.
        var start=list[Math.Max(0,list.Length-1-(first==MessageBoxDefaultButton.Button2?1:first==MessageBoxDefaultButton.Button3?2:0))];
        ActiveControl=start;AcceptButton=start;CancelButton=list[0];
        escape=list[0].DialogResult;
        Shown+=(_,_)=>{if(ActiveForm==this)System.Media.SystemSounds.Asterisk.Play();};
    }
    internal static (string Head,string Text) Split(string text,string title)
    {
        text=text.Replace("\r\n","\n").Trim();
        for(int end=text.IndexOfAny(['.','?','\n']);end>0&&end<=60;end=text.IndexOfAny(['.','?','\n'],end+1))
        {
            // A dot inside an address or a file name ends nothing.
            if(end<text.Length-1&&!char.IsWhiteSpace(text[end])&&!char.IsWhiteSpace(text[end+1]))continue;
            return (text[..(text[end]=='?'?end+1:end)],text[(end+1)..].Trim());
        }
        return (title==""?"Lantern":title.Replace("Lantern  •  ",""),text);
    }
    internal static DialogResult Show(string text,string title="Lantern")=>Show(null,text,title);
    internal static DialogResult Show(IWin32Window? owner,string text,string title="Lantern",MessageBoxButtons buttons=MessageBoxButtons.OK,MessageBoxIcon icon=MessageBoxIcon.None,MessageBoxDefaultButton first=MessageBoxDefaultButton.Button1)
    {
        using var form=new LanternBox(text,title,buttons,icon,first,owner!=null);
        if(owner is Form{TopMost:true})form.TopMost=true;
        var answer=form.ShowDialog(owner);
        // The X of a question means no.
        return answer is DialogResult.Cancel or DialogResult.None?form.escape:answer;
    }
    internal static void CheckUi()
    {
        void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Questions: "+what);}
        Require(Split("Restart X now? All programs close.","Restart PC") is ("Restart X now?","All programs close."),"heading");
        Require(Split("Trust PC (10.0.0.5)? Yes or no","Lantern").Head=="Trust PC (10.0.0.5)?","an address inside the heading");
        using var form=new LanternBox("Restart KITCHEN-PC now?\n\nAll programs there close, and work that was not saved is lost. KITCHEN-PC usually answers again within a few minutes, also when nobody signs in.","Restart PC",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2,false){Opacity=0,ShowInTaskbar=false};
        form.Show();Application.DoEvents();
        Require(form.AcceptButton is Button{DialogResult:DialogResult.No}&&form.escape==DialogResult.No,"the safe answer comes first");
        form.Fits();
        using var shot=new Bitmap(form.Width,form.Height);
        form.DrawToBitmap(shot,new Rectangle(Point.Empty,shot.Size));
        shot.Save("question.local.png");
    }
}
