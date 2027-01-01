namespace Lantern;

// The public half of Lantern's release key. New-ReleaseKey.ps1 writes this file. The private
// half stays on the PC that builds releases and is never part of the program or of Git.
internal static class ReleaseKey
{
    internal const string Public="1D11B6D28112748F4EBF2842004D55F1AD11C22E40B1D63DA39761B3D607E1143E36B8F3D4551A695EA3EC006061D2F37298B4B0436B78088999E352BBC9C0D1";
}
