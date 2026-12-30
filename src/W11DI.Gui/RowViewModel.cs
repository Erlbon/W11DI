using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using W11DI.Index;
using W11DI.Matching;
using W11DI.Online;
using W11DI.Selection;

namespace W11DI.Gui
{
    /// <summary>One device row. The rules live in <see cref="Choice"/> (engine, tested); this only adds what the window binds to.</summary>
    public sealed class RowViewModel : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        public readonly Choice Choice;
        private readonly List<CandidateViewModel> candidates = new List<CandidateViewModel>();
        public List<CandidateViewModel> Candidates { get { return candidates; } }   // a property: WPF does not bind to fields
        private string status = "";
        private string statusKind = "";

        private readonly bool showSource;

        /// <param name="showSource">After an online lookup each driver says where it comes from.</param>
        public RowViewModel(Choice choice, bool showSource)
        {
            Choice = choice;
            this.showSource = showSource;
            var all = choice.Candidates;
            for (int i = 0; i < all.Count; i++) Candidates.Add(new CandidateViewModel(this, all[i], i == 0));
        }

        private Decision D { get { return Choice.Decision; } }

        public string Name { get { return D.Device.Name; } }
        public string DeviceClass { get { return string.IsNullOrEmpty(D.Device.Class) ? "-" : D.Device.Class; } }
        public string DeviceId { get { return D.Device.Id; } }
        public string Reason { get { return D.Reason; } }
        public bool CanTick { get { return Choice.CanTick; } }
        public bool IsCore { get { return D.Core; } }
        public bool IsMissing { get { return D.Device.MissingDriver; } }

        public bool Ticked
        {
            get { return Choice.Ticked; }
            set
            {
                if (!Choice.CanTick || Choice.Ticked == value) return;
                Choice.Ticked = value;
                Raise("Ticked"); Raise("HandNote");
                var h = TickChanged; if (h != null) h(this);
            }
        }

        public event Action<RowViewModel> TickChanged;

        /// <summary>The short label after the name.</summary>
        public string Tag
        {
            get
            {
                if (D.Device.MissingDriver) return D.Best == null ? "missing, nothing found" : "missing driver";
                switch (D.Verdict)
                {
                    case Verdict.Warn: return "core device";
                    case Verdict.Install: return "upgrade";
                    case Verdict.Offer: return "offered";
                    default: return "";
                }
            }
        }

        /// <summary>warn, ok, accent or none: picks the label colour.</summary>
        public string TagKind
        {
            get
            {
                if (D.Verdict == Verdict.Warn) return "warn";
                if (D.Device.MissingDriver) return D.Best == null ? "muted" : "ok";
                return D.Verdict == Verdict.None ? "none" : "accent";
            }
        }

        public string Source { get { return SourceOf(Choice.Chosen); } }
        public string SourceKind { get { return SourceKindOf(Choice.Chosen); } }

        internal string SourceOf(Candidate c) { return c == null ? "" : c.Entry.Online == null ? "packs" : c.Entry.Online.Source; }
        internal string SourceKindOf(Candidate c) { return c == null || !showSource ? "none" : c.Entry.Online == null ? "muted" : "accent"; }

        public bool NeedsMakersInstaller
        {
            get { return Choice.Chosen != null && Choice.Chosen.Entry.Online != null && Choice.Chosen.Entry.Online.CannotUnpack; }
        }

        public void RaiseNeedsMakersInstaller() { Raise("NeedsMakersInstaller"); }

        public string NowText
        {
            get
            {
                if (D.Device.MissingDriver) return "no driver (problem " + D.Device.ErrorCode + ")";
                var c = D.Device.Current;
                return c == null ? "-" : (c.Version ?? "?") + Date(c.Date);
            }
        }

        public string DriverLine
        {
            get
            {
                var chosen = Choice.Chosen;
                if (chosen == null) return NowText;
                return NowText + "  →  " + chosen.Entry.Version + Date(chosen.Entry.Date);
            }
        }

        public string CurrentDetail
        {
            get
            {
                var c = D.Device.Current;
                if (c == null) return D.Device.MissingDriver ? NowText : "none reported";
                return (c.Provider ?? "?") + " " + (c.Version ?? "?") + Date(c.Date) + "  (" + (c.InfName ?? "?") + ")";
            }
        }

        public string HardwareIds { get { return D.Device.HardwareIds.Length == 0 ? "-" : string.Join("\n", D.Device.HardwareIds); } }
        public string CompatibleIds { get { return D.Device.CompatibleIds.Length == 0 ? "-" : string.Join("\n", D.Device.CompatibleIds); } }
        public bool HasCandidates { get { return Candidates.Count > 0; } }

        public string HandNote
        {
            get
            {
                if (!Choice.ChangedByHand) return "";
                if (Choice.Ticked && D.Core) return "Ticked by hand. Core device: Install will ask you to confirm it.";
                if (Choice.Ticked && !D.Ticked) return "Ticked by hand (W11DI would not have ticked it).";
                if (!Choice.Ticked) return "Unticked by hand.";
                return "Another driver than W11DI's pick.";
            }
        }

        public string Status { get { return status; } }
        public string StatusKind { get { return statusKind; } }

        public void SetStatus(string text, string kind)
        {
            status = text; statusKind = kind;
            Raise("Status"); Raise("StatusKind");
        }

        internal void Pick(CandidateViewModel c)
        {
            Choice.Chosen = c.Candidate;
            foreach (var x in Candidates) x.RaiseChecked();
            Raise("DriverLine"); Raise("HandNote"); Raise("Source"); Raise("SourceKind"); Raise("NeedsMakersInstaller");
        }

        internal static string Date(DateTime d)
        {
            return d == DateTime.MinValue ? "" : "  " + d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        private void Raise(string p)
        {
            var h = PropertyChanged; if (h != null) h(this, new PropertyChangedEventArgs(p));
        }
    }

    public sealed class CandidateViewModel : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        private readonly RowViewModel row;
        public readonly Candidate Candidate;
        private readonly bool best;

        public CandidateViewModel(RowViewModel row, Candidate c, bool best)
        {
            this.row = row; Candidate = c; this.best = best;
        }

        public string GroupName { get { return "cand-" + row.DeviceId; } }

        public string Title
        {
            get
            {
                var e = Candidate.Entry;
                return (e.Online != null ? "" : (e.Provider ?? "?") + " ") + e.Version + RowViewModel.Date(e.Date) + (best ? "   (W11DI's pick)" : "");
            }
        }

        public string Source { get { return row.SourceOf(Candidate); } }
        public string SourceKind { get { return row.SourceKindOf(Candidate); } }
        public string NotesUrl { get { return Candidate.Entry.Online == null ? null : Candidate.Entry.Online.NotesUrl; } }
        public string PageUrl { get { return Candidate.Entry.Online == null ? null : Candidate.Entry.Online.PageUrl; } }
        public bool HasNotes { get { return NotesUrl != null; } }
        public bool HasPage { get { return PageUrl != null; } }

        public string Note
        {
            get
            {
                if (IsMakers(Candidate)) return "made for this model";
                var makers = row.Choice.Candidates.Find(IsMakers);
                return makers != null && InfReader.CompareVersions(Candidate.Entry.Version, makers.Entry.Version) > 0 ? "newer, but not from the maker" : "";
            }
        }

        private static bool IsMakers(Candidate c) { return c.Entry.Online != null && c.Entry.Online.Tier == OnlinePackage.PcMaker; }

        public string Detail
        {
            get
            {
                var e = Candidate.Entry;
                if (e.Online != null)
                    return e.Online.Title + (e.Online.Size == 0 ? "" : "   " + Megabytes(e.Online.Size)) + "\n"
                           + "via " + Candidate.MatchedId + (Candidate.Exact ? " (exact)" : " (loose, generic ID)")
                           + "\nchecked again after the download";
                return e.Pack + "\\" + e.InfPath + (e.InForcedFolder ? "   (SDI 'FORCED' folder)" : "") + "\n"
                       + "via " + Candidate.MatchedId + (Candidate.Exact ? " (exact)" : " (loose, generic ID)")
                       + "   target " + (e.Decoration.Length == 0 ? "-" : e.Decoration)
                       + (e.ForWin10Plus ? "   made for Windows 10/11" : "   not stated for Windows 10/11");
            }
        }

        internal static string Megabytes(long bytes) { return Math.Max(1, (bytes + 524288) / 1048576) + " MB"; }

        public bool IsChecked
        {
            get { return ReferenceEquals(row.Choice.Chosen, Candidate); }
            set { if (value) row.Pick(this); }
        }

        internal void RaiseChecked()
        {
            var h = PropertyChanged; if (h != null) h(this, new PropertyChangedEventArgs("IsChecked"));
        }
    }
}
