using System.Security.Cryptography;
using System.Text;

namespace Lantern;

// A signed Workstation version. The Controller carries one and sends it on request. The other PC
// trusts the signature, not the Controller, so a changed or home-made package is never installed.
internal sealed record Release(string Version,long Length,string Digest,string Signature)
{
    internal string FileName=>$"Lantern-Workstation-{Version}-x64.msi";
    internal static string Text(string version,long length,string digest)=>$"Lantern release v1\nWorkstation\nx64\n{version}\n{length}\n{digest}";
    // The public half of the release key is X followed by Y on P-256, as hexadecimal text.
    internal bool Genuine(string key)
    {
        try
        {
            if(key is not {Length:128}||Updating.Parse(Version) is not {} v||v.ToString(3)!=Version||Length is <1 or >Updating.MaxSize||
                Digest is not {Length:64}||!Digest.All(char.IsAsciiHexDigitUpper)||Signature is not {Length:<=200})return false;
            var point=Convert.FromHexString(key);
            using var ec=ECDsa.Create(new ECParameters{Curve=ECCurve.NamedCurves.nistP256,Q=new(){X=point[..32],Y=point[32..]}});
            return ec.VerifyData(Encoding.UTF8.GetBytes(Text(Version,Length,Digest)),Convert.FromBase64String(Signature),HashAlgorithmName.SHA256);
        }
        catch(Exception ex)when(ex is CryptographicException or FormatException or PlatformNotSupportedException or ArgumentException){return false;}
    }
}
internal sealed record UpdateAsk(string Action,Release? Release=null);
internal sealed record UpdateReply(string State,string Note="",UpdateOutcome? Last=null);
// How the last update on a PC ended. Logged tells the service that it is in the history.
internal sealed record UpdateOutcome(string From,string To,string Result,string Note,DateTime At,bool Logged=false);

internal static class Updating
{
    internal const string Offer="offer",Status="status";
    internal const string Send="send",Current="current",Refused="refused",Installing="installing",Known="known";
    // Results. Kept covers both an update that never took hold and one that was undone.
    internal const string Updated="updated",Kept="kept",Failed="failed";
    internal const long MaxSize=2L*1024*1024*1024;
    internal static string Running=>typeof(Updating).Assembly.GetName().Version!.ToString(3);
    internal const int KeyLength=128;
    // A real point on P-256, written the way that ReleaseKey.cs holds it.
    internal static bool Usable(string? key)
    {
        if(key is not {Length:KeyLength}||!key.All(char.IsAsciiHexDigitUpper))return false;
        try
        {
            var point=Convert.FromHexString(key);
            using var ec=ECDsa.Create(new ECParameters{Curve=ECCurve.NamedCurves.nistP256,Q=new(){X=point[..32],Y=point[32..]}});
            return ec.KeySize==256;
        }
        catch(Exception ex)when(ex is CryptographicException or PlatformNotSupportedException or ArgumentException){return false;}
    }
    internal static Version? Parse(string? text)=>text is {Length:<=20}&&Version.TryParse(text,out var v)&&v.Build>=0&&v.Revision<0?v:null;
    internal static bool Newer(string offered,string installed)=>Parse(offered) is {} a&&Parse(installed) is {} b&&a>b;
}
