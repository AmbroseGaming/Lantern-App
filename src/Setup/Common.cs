using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8",FrameworkDisplayName=".NET Framework 4.8")]
[assembly: AssemblyCompany("Lantern")]
[assembly: AssemblyProduct("Lantern")]

namespace Lantern;

// Shared by the setup program and the uninstaller. Both use only what Windows 10 and 11 already have.
internal static class Role
{
#if WORKSTATION
    internal const string Name="Workstation",Other="Controller",App="Lantern.Workstation";
    internal static readonly string[] Families=["{0D1C53E2-6B0B-4C53-9F1D-6E9B6A0E7A41}","{57534942-0807-4345-BC69-B09E4BF46BB8}"];
#else
    internal const string Name="Controller",Other="Workstation",App="Lantern";
    internal static readonly string[] Families=["{5B6F7C3E-93B4-4D0A-8E42-1F6D7D0B2C95}","{2265BAD9-7773-423C-90DB-B5B36C391248}"];
#endif
    internal static string Installed=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Lantern",Name);
    internal static bool Administrator
    {
        get{using var me=WindowsIdentity.GetCurrent();return new WindowsPrincipal(me).IsInRole(WindowsBuiltInRole.Administrator);}
    }
    internal static int Run(string program,string arguments)
    {
        using var p=Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,program),arguments){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Environment.SystemDirectory})!;
        p.WaitForExit();
        return p.ExitCode;
    }
    // True for a file inside one of the folders, and never for a neighbor whose name only begins the same.
    internal static bool Inside(string file,IEnumerable<string> folders)=>
        folders.Any(f=>file.StartsWith(f.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase));
    // Ends only programs that run from Lantern's own folders. A Sunshine or Moonlight that the owner installed runs from elsewhere.
    internal static void Close(IReadOnlyCollection<string> folders)
    {
        int self;using(var me=Process.GetCurrentProcess())self=me.Id;
        var ours=new List<Process>();
        foreach(var p in Process.GetProcesses())
        {
            bool match=false;
            try{match=p.Id!=self&&p.Id>4&&PathOf(p.Id) is {} file&&Inside(file,folders);}
            catch(Exception ex)when(ex is InvalidOperationException or System.ComponentModel.Win32Exception){}
            if(match)ours.Add(p);else p.Dispose();
        }
        foreach(var p in ours)try{p.CloseMainWindow();}catch(InvalidOperationException){}
        for(int i=0;i<20&&ours.Any(Alive);i++)Thread.Sleep(100);
        foreach(var p in ours)
            using(p)
                try{if(Alive(p)){p.Kill();p.WaitForExit(5000);}}
                catch(Exception ex)when(ex is InvalidOperationException or System.ComponentModel.Win32Exception){}
    }
    static bool Alive(Process p){try{return !p.HasExited;}catch(Exception ex)when(ex is InvalidOperationException or System.ComponentModel.Win32Exception){return false;}}
    [DllImport("kernel32.dll",SetLastError=true)] static extern IntPtr OpenProcess(int access,bool inherit,int id);
    [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode)] static extern bool QueryFullProcessImageNameW(IntPtr process,int flags,StringBuilder name,ref int size);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    static string? PathOf(int id)
    {
        IntPtr handle=OpenProcess(0x1000,false,id);
        if(handle==IntPtr.Zero)return null;
        try{int size=1024;var name=new StringBuilder(size);return QueryFullProcessImageNameW(handle,0,name,ref size)?name.ToString():null;}
        finally{CloseHandle(handle);}
    }
}

internal sealed class Product(string code,string name,string version,bool machine)
{
    internal string Code=>code;
    internal bool Machine=>machine;
    internal Version Version=>System.Version.TryParse(version,out var v)?v:new Version(0,0);
    public override string ToString()=>$"{name} {version}, installed for {(machine?"everyone on this PC":"this Windows account")}";

    [DllImport("msi.dll",CharSet=CharSet.Unicode)] static extern int MsiEnumRelatedProductsW(string family,int reserved,int index,StringBuilder product);
    [DllImport("msi.dll",CharSet=CharSet.Unicode)] static extern int MsiGetProductInfoW(string product,string property,StringBuilder? value,ref int length);
    static string Info(string code,string property)
    {
        int length=256;
        var text=new StringBuilder(length);
        return MsiGetProductInfoW(code,property,text,ref length)==0?text.ToString():"";
    }
    // Windows Installer finds every version by its upgrade code, including ones without an uninstall program.
    internal static List<Product> Installed(IEnumerable<string> families)
    {
        var found=new List<Product>();
        foreach(string family in families)
        {
            var code=new StringBuilder(39);
            for(int i=0;MsiEnumRelatedProductsW(family,0,i,code)==0;i++)
            {
                string id=code.ToString();
                found.Add(new(id,Info(id,"ProductName"),Info(id,"VersionString"),Info(id,"AssignmentType")=="1"));
            }
        }
        return found;
    }
}

internal class ToolWindow : Form
{
    protected static readonly Color Panel=Shelf.Lit,Accent=Shelf.Purple,Soft=Shelf.Muted;
    protected ToolWindow(string title,int height)
    {
        Text="Lantern  •  "+title;
        Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Font=new Font("Segoe UI",10);
        BackColor=Shelf.Back;ForeColor=Color.White;DoubleBuffered=true;
        StartPosition=FormStartPosition.CenterScreen;
        FormBorderStyle=FormBorderStyle.FixedSingle;MaximizeBox=false;
        AutoScaleDimensions=new(96,96);AutoScaleMode=AutoScaleMode.Dpi;
        ClientSize=new(560,height);
        HandleCreated+=(_,_)=>Shelf.DarkTitle(this);
    }
    protected Label Note(string text,int y,int height,Color color)
    {
        var label=new Label{Text=text,UseMnemonic=false,ForeColor=color,Bounds=new(24,y,512,height)};
        Controls.Add(label);
        return label;
    }
    protected Label Heading(string text,string icon,bool danger=false)
    {
        Controls.Add(new IconTile(icon,danger?Shelf.Rose:Accent,danger?Shelf.DarkRed:Shelf.DarkPurple){Bounds=new(24,20,44,44)});
        var label=Note(text,27,32,Color.White);
        label.Left=81;label.Width=455;
        label.Font=new Font("Segoe UI",14.5f,FontStyle.Bold);
        return label;
    }
    protected Button Make(string text,int x,int y,int width,bool primary)
    {
        var b=new SoftButton{Text=text,UseMnemonic=false,BackColor=primary?Accent:Panel,ForeColor=primary?Shelf.Ink:Color.White,Bounds=new(x,y,width,36)};
        if(primary)b.Font=new Font(Font,FontStyle.Bold);
        if(text=="Cancel"){b.Quiet=true;b.ForeColor=Soft;}
        Controls.Add(b);
        return b;
    }
    internal void Picture(string file)
    {
        using var shot=new Bitmap(Width,Height);
        DrawToBitmap(shot,new Rectangle(Point.Empty,shot.Size));
        shot.Save(file);
    }
}

// Shows that something is going on, for as long as it is visible.
internal sealed class WorkBar : Control
{
    readonly System.Windows.Forms.Timer timer=new(){Interval=30};
    int at;
    internal WorkBar()
    {
        DoubleBuffered=true;TabStop=false;
        timer.Tick+=(_,_)=>{at=(at+2)%140;Invalidate();};
        VisibleChanged+=(_,_)=>timer.Enabled=Visible;
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Shelf.Fill(e.Graphics,new RectangleF(0,0,Width-1,Height-1),Height/2f,Shelf.Empty);
        float from=Math.Max(0,(at-40)*Width/100f),to=Math.Min(Width-1,at*Width/100f);
        if(to-from>Height)Shelf.Fill(e.Graphics,new RectangleF(from,0,to-from,Height-1),Height/2f,Shelf.Purple);
    }
    protected override void Dispose(bool disposing){if(disposing)timer.Dispose();base.Dispose(disposing);}
}
