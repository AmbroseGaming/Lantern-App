using System.Security.Cryptography;

namespace Lantern;

// Checks the password that closes the Lantern icon on a PC. Controller makes it from the password
// and sends only this, so the password itself is never sent or stored anywhere.
// An empty one means that no password is needed.
internal sealed record CloseRule(string Salt,string Hash,int Rounds)
{
    internal const int MinimumLength=6,MaximumLength=200;
    internal static readonly CloseRule None=new("","",0);
    internal bool Needed=>Hash!="";
    static string Derive(string password,byte[] salt,int rounds)=>
        Convert.ToHexString(Rfc2898DeriveBytes.Pbkdf2(password.Normalize(),salt,rounds,HashAlgorithmName.SHA256,32));
    internal static CloseRule Make(string password)
    {
        if(password.Length is <MinimumLength or >MaximumLength)throw new InvalidDataException($"Use {MinimumLength} to {MaximumLength} characters.");
        byte[] salt=RandomNumberGenerator.GetBytes(16);
        return new(Convert.ToHexString(salt),Derive(password,salt,600_000),600_000);
    }
    // What a PC accepts. The limits keep a damaged message from tying up the service.
    internal bool Valid=>this==None||Salt is {Length:32}&&Hash is {Length:64}&&Rounds is >=100_000 and <=2_000_000&&(Salt+Hash).All(char.IsAsciiHexDigit);
    internal bool Fits(string password)
    {
        if(!Needed)return true;
        if(password.Length is 0 or >MaximumLength)return false;
        try{return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(Derive(password,Convert.FromHexString(Salt),Rounds)),Convert.FromHexString(Hash));}
        catch(ArgumentException){return false;} // Not valid text
    }
    internal static void Check()
    {
        void Require(bool ok,string what){if(!ok)throw new InvalidOperationException("Close password: "+what);}
        var rule=Make("Pässword 1");
        Require(rule.Valid&&rule.Needed&&rule.Fits("Pässword 1")&&rule.Fits("Pa\u0308ssword 1"),"the right password");
        Require(!rule.Fits("pässword 1")&&!rule.Fits("")&&!rule.Fits(new('x',5000)),"a wrong password");
        Require(rule!=Make("Pässword 1"),"every password gets its own salt");
        Require(None.Valid&&!None.Needed&&None.Fits(""),"no password");
        Require(!(rule with{Rounds=int.MaxValue}).Valid&&!(rule with{Hash="zz"}).Valid&&!(None with{Hash="A"}).Valid,"damaged rules");
        try{Make("short");Require(false,"length");}catch(InvalidDataException){}
    }
}

internal sealed partial class PairLink
{
    internal CloseRule? Closing=>data.Closing;
#if WORKSTATION
    // Null comes from a Controller that never set one, and changes nothing.
    internal bool Follow(CloseRule? next)
    {
        if(next==null||next==(data.Closing??CloseRule.None))return false;
        if(!next.Valid)throw new InvalidDataException("Unusable close password.");
        Store(data with{Closing=next});
        return true;
    }
#else
    // Every later session carries it, so a PC that is off now still gets it.
    internal void SetClosing(string? password)
    {
        if(password==null){Store(data with{Closing=CloseRule.None});return;}
        // The other PCs could otherwise be used to guess the owner password.
        if(Protected&&Unlock(password))throw new InvalidDataException("Choose a different password than your owner password.");
        Store(data with{Closing=CloseRule.Make(password)});
    }
#endif
}
