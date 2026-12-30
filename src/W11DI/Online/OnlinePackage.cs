using System.Collections.Generic;
using W11DI.Index;

namespace W11DI.Online
{
    /// <summary>One driver package that a source lists. Nothing of it is downloaded until Install.</summary>
    public sealed class OnlinePackage
    {
        // Who made the driver decides before the version does.
        public const int PcMaker = 0, ChipMaker = 1, Others = 2;

        public string Source;        // the label on the row: Lenovo, NVIDIA, Microsoft catalogue ...
        public int Tier = Others;
        public string Title;
        public string Url;           // null for Microsoft's: looked up by UpdateId when the package is fetched
        public string UpdateId;
        public string Sha256;        // hex, when the source publishes it
        public long Size;            // 0 when unknown
        public string Notes;
        public string NotesUrl;
        public string PageUrl;
        public bool InnoExtract;     // Lenovo: the package unpacks itself with its /EXTRACT switch
        public bool CannotUnpack;    // found out when it was fetched: only the maker's installer can install it
    }

    /// <summary>A BIOS that is newer than the installed one. Shown only; W11DI never fetches it.</summary>
    public sealed class NewerBios
    {
        public string Maker, Installed, Available, NotesUrl, PageUrl;
    }

    public sealed class OnlineResult
    {
        public readonly List<DriverEntry> Entries = new List<DriverEntry>();
        public readonly List<string> Failures = new List<string>();
        public NewerBios Bios;
    }
}
