namespace Lantern;

// Stage for Remote Deploy. An installer is copied to a PC first and waits there. It opens only
// when the Controller asks for it during remote control, as the user signed in on that PC.
internal sealed record StagedItem(string Id,string Name,long Size,DateTime Added);
internal sealed record StageAsk(string Action,string Id="");
internal sealed record StageReply(string Note="",StagedItem[]? Items=null);

internal static class Staging
{
    internal const string List="list",Open="open",Remove="remove";
    // Marks an offer that the PC already holds, byte for byte.
    internal const long Present=1;
    internal const int MaxItems=50;
    internal static bool Allowed(string name)=>Path.GetExtension(name).ToLowerInvariant() is ".exe" or ".msi" or ".msix" or ".msixbundle";
}
