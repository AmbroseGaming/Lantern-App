using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace Lantern;

// SSH keys that Lantern may hold the only copy of. Nothing that holds one is deleted
// before the owner has the same key in a file somewhere else.
internal static class SavedKeys
{
    internal const string SignIns="ssh-signins.json";
    const int MaxKeyFile=64*1024;
    internal sealed class Entry(string address,string user,bool owned,byte[] box)
    {
        internal string Address=>address;
        internal string User=>user;
        internal bool Owned=>owned;
        internal byte[] Box=>box;
        internal string Id=>Hash(box);
        public override string ToString()=>$"{user} at {address}";
    }
    // Where the same key was seen outside Lantern, by the saved sign-in it belongs to.
    static readonly Dictionary<string,(string Path,string Text)> proofs=[];

    static string Hash(byte[] b){using var h=SHA256.Create();return Convert.ToBase64String(h.ComputeHash(b));}
    // Line ends may differ between two copies of the same key.
    static string Plain(string key)=>string.Join("\n",key.TrimStart('\uFEFF').Split('\n').Select(l=>l.TrimEnd())).Trim();
    static string Hash(string key)=>Hash(Encoding.UTF8.GetBytes(Plain(key)));

    static IEnumerable<string> Stores(string folder)=>Directory.Exists(folder)?Directory.EnumerateFiles(folder,SignIns+"*",SearchOption.AllDirectories):[];
    // Throws InvalidDataException for a file that cannot be read, because it may hold a key as well.
    static List<Entry> Read(string file)
    {
        try
        {
            var found=new List<Entry>();
            if(new JavaScriptSerializer().DeserializeObject(Text(file)) is not Dictionary<string,object?> all)throw new InvalidDataException();
            foreach(var pair in all)
            {
                if(pair.Value is not Dictionary<string,object?> item||item["ByKey"] is not bool byKey||item["Owned"] is not bool owned||item["Box"] is not string box)throw new InvalidDataException();
                if(byKey)found.Add(new(pair.Key,item["User"] as string??"",owned,Convert.FromBase64String(box)));
            }
            return found;
        }
        catch(Exception ex)when(ex is ArgumentException or InvalidOperationException or FormatException or KeyNotFoundException){throw new InvalidDataException();}
    }
    // Checked against the disk each time, because the other file may be gone again.
    static bool Proven(Entry e)
    {
        try{return proofs.TryGetValue(e.Id,out var p)&&Hash(ReadKey(p.Path))==p.Text;}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){return false;}
    }
    internal static List<Entry> Unsaved(string folder)
    {
        var found=new List<Entry>();
        foreach(string file in Stores(folder))
            try{found.AddRange(Read(file).Where(e=>!Proven(e)));}catch(InvalidDataException){}
        return [..found.GroupBy(e=>e.Id).Select(g=>g.First())];
    }
    internal static IEnumerable<string> Damaged(string folder)=>Stores(folder).Where(f=>{try{Read(f);return false;}catch(InvalidDataException){return true;}});

    static string ReadKey(string path)
    {
        if(new FileInfo(path).Length>MaxKeyFile)throw new IOException("That file is too large to be an SSH key.");
        return Text(path);
    }
    // Also reads a log that a running program is still writing.
    static string Text(string path)
    {
        using var input=new StreamReader(new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete));
        return input.ReadToEnd();
    }
    // Lantern's own streaming made these two for itself. They open nothing else.
    static bool Own(string file)=>file.EndsWith(@"\Lantern\Pairing\moonlight\Moonlight Game Streaming Project\Moonlight.ini",StringComparison.OrdinalIgnoreCase)||
        file.EndsWith(@"\Lantern.Agent\stream\key.pem",StringComparison.OrdinalIgnoreCase);
    // InUse is a file that a program keeps to itself. Nobody can tell yet whether it holds a key.
    internal static IEnumerable<(string Path,bool InUse)> KeyFiles(string folder)
    {
        if(!Directory.Exists(folder))yield break;
        foreach(string file in Directory.EnumerateFiles(folder,"*",SearchOption.AllDirectories))
        {
            var info=new FileInfo(file);
            if(info.Length is 0 or >MaxKeyFile||Own(file))continue;
            string? text=null;
            try{text=Text(file);}catch(FileNotFoundException){continue;}catch(IOException){}
            if(text==null)yield return (file,true);
            else if(text.Contains("PRIVATE KEY-----")||text.Contains("PRIVATE KEY ----")||text.StartsWith("PuTTY-User-Key-File-"))yield return (file,false);
        }
    }
    // Whether deleting this file or folder could take somebody's last copy of a key. Anything unclear counts as yes.
    internal static bool Risky(string path)
    {
        try
        {
            if(File.Exists(path))return Path.GetFileName(path).StartsWith(SignIns,StringComparison.OrdinalIgnoreCase)&&Risky(Path.GetDirectoryName(path)!);
            return Directory.Exists(path)&&(Unsaved(path).Count>0||Damaged(path).Any()||KeyFiles(path).Any());
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){return true;}
    }

#if !WORKSTATION
    // Opens what Lantern saved, in the same way as SshSafe and OwnerLock.
    internal sealed class Opener:IDisposable
    {
        readonly byte[]? data;
        Opener(byte[]? key)=>data=key;
        // Returns null when the password or recovery code does not fit.
        internal static Opener? With(string local,string secret,bool recovery)
        {
            byte[] plain=ProtectedData.Unprotect(File.ReadAllBytes(Path.Combine(local,@"Pairing\Controller.bin")),Encoding.UTF8.GetBytes("Lantern.Pair.v1.Controller"),DataProtectionScope.CurrentUser);
            if(new JavaScriptSerializer().DeserializeObject(Encoding.UTF8.GetString(plain)) is not Dictionary<string,object?> profile)throw new InvalidDataException();
            if(!profile.TryGetValue("Vault",out object? v)||v is not Dictionary<string,object?> vault)return new(null);
            byte[] Part(string name)=>Convert.FromBase64String((string)vault[name]!);
            string text=recovery?new string([..secret.ToUpperInvariant().Where(char.IsLetterOrDigit)]):secret.Normalize();
            using var derive=new Rfc2898DeriveBytes(Encoding.UTF8.GetBytes(text),Part(recovery?"RecoverySalt":"Salt"),600_000,HashAlgorithmName.SHA256);
            return Unseal(derive.GetBytes(32),Part(recovery?"ByRecovery":"ByPassword")) is {} key?new(key):null;
        }
        internal (string Key,string? Phrase) Open(Entry e)
        {
            byte[]? plain=ProtectedData.Unprotect(e.Box,Encoding.UTF8.GetBytes("Lantern.Ssh.v1"),DataProtectionScope.CurrentUser);
            if(e.Owned)plain=data==null?null:Unseal(data,plain);
            if(plain==null||new JavaScriptSerializer().DeserializeObject(Encoding.UTF8.GetString(plain)) is not Dictionary<string,object?> secret||secret["Key"] is not string key)
                throw new InvalidDataException("This key cannot be opened with this Windows account and owner password.");
            return (key,secret.TryGetValue("Phrase",out object? p)?p as string:null);
        }
        public void Dispose(){if(data!=null)Array.Clear(data,0,data.Length);}
    }
    internal static bool AllowTemp;
    // Writes a new file, or accepts one that already holds this key. Never replaces anything.
    internal static void Keep(Entry e,string key,string path,IEnumerable<string> going)
    {
        path=Path.GetFullPath(path);
        if(Role.Inside(path,[..going,..AllowTemp?new string[0]:[Path.GetTempPath()]]))throw new InvalidDataException("That folder is about to be removed or is only temporary. Choose another place.");
        if(File.Exists(path))
        {
            if(Hash(ReadKey(path))!=Hash(key))throw new InvalidDataException("That file is a different one. It was not changed. Choose a new name.");
        }
        else
        {
            using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                byte[] bytes=new UTF8Encoding(false).GetBytes(key);
                output.Write(bytes,0,bytes.Length);
                output.Flush(true);
            }
            if(File.ReadAllText(path)!=key)throw new InvalidDataException("The saved file could not be read back correctly. Choose another place.");
        }
        proofs[e.Id]=(path,Hash(key));
    }

    // AES-GCM, which .NET Framework does not offer itself. The box is nonce, tag and text.
    [StructLayout(LayoutKind.Sequential)]
    struct AuthInfo
    {
        internal int Size,Version;internal IntPtr Nonce;internal int NonceSize;internal IntPtr Data;internal int DataSize;
        internal IntPtr Tag;internal int TagSize;internal IntPtr Mac;internal int MacSize,Aad;internal long Length;internal int Flags;
    }
    [DllImport("bcrypt.dll",CharSet=CharSet.Unicode)] static extern int BCryptOpenAlgorithmProvider(out IntPtr handle,string id,string? provider,int flags);
    [DllImport("bcrypt.dll",CharSet=CharSet.Unicode)] static extern int BCryptSetProperty(IntPtr handle,string name,string value,int size,int flags);
    [DllImport("bcrypt.dll")] static extern int BCryptGenerateSymmetricKey(IntPtr algorithm,out IntPtr key,IntPtr place,int placeSize,byte[] secret,int size,int flags);
    [DllImport("bcrypt.dll")] static extern int BCryptDecrypt(IntPtr key,byte[] input,int size,ref AuthInfo info,IntPtr iv,int ivSize,byte[] output,int outputSize,out int written,int flags);
    [DllImport("bcrypt.dll")] static extern int BCryptDestroyKey(IntPtr key);
    [DllImport("bcrypt.dll")] static extern int BCryptCloseAlgorithmProvider(IntPtr handle,int flags);
    // Returns null when the key does not fit or the box was changed.
    static byte[]? Unseal(byte[] key,byte[] box)
    {
        if(box.Length<=28)throw new InvalidDataException();
        void Must(int status){if(status!=0)throw new CryptographicException(status);}
        IntPtr algorithm=IntPtr.Zero,handle=IntPtr.Zero;
        var head=GCHandle.Alloc(box,GCHandleType.Pinned);
        try
        {
            Must(BCryptOpenAlgorithmProvider(out algorithm,"AES",null,0));
            const string mode="ChainingModeGCM";
            Must(BCryptSetProperty(algorithm,"ChainingMode",mode,(mode.Length+1)*2,0));
            Must(BCryptGenerateSymmetricKey(algorithm,out handle,IntPtr.Zero,0,key,key.Length,0));
            var info=new AuthInfo{Size=Marshal.SizeOf(typeof(AuthInfo)),Version=1,Nonce=head.AddrOfPinnedObject(),NonceSize=12,Tag=head.AddrOfPinnedObject()+12,TagSize=16};
            byte[] text=[..box.Skip(28)],plain=new byte[text.Length];
            int status=BCryptDecrypt(handle,text,text.Length,ref info,IntPtr.Zero,0,plain,plain.Length,out _,0);
            if(status==unchecked((int)0xC000A002))return null;
            Must(status);
            return plain;
        }
        finally
        {
            if(handle!=IntPtr.Zero)BCryptDestroyKey(handle);
            if(algorithm!=IntPtr.Zero)BCryptCloseAlgorithmProvider(algorithm,0);
            head.Free();
        }
    }
#endif
}
