using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using W11DI.Matching;

namespace W11DI.Report
{
    [DataContract]
    public sealed class ReportRoot
    {
        [DataMember(Order = 1)] public string Tool = "W11DI";
        [DataMember(Order = 2)] public string ToolVersion;
        [DataMember(Order = 3)] public string Generated;
        [DataMember(Order = 4)] public string Windows;
        [DataMember(Order = 5)] public string Mode;
        [DataMember(Order = 6)] public bool DryRun;
        [DataMember(Order = 7)] public string Packs;
        [DataMember(Order = 8)] public int IndexedIds;
        [DataMember(Order = 9)] public int Ticked;
        [DataMember(Order = 10)] public int Warnings;
        [DataMember(Order = 11)] public List<ReportDevice> Devices = new List<ReportDevice>();
        [DataMember(Order = 12, EmitDefaultValue = false)] public string RunFolder;
    }

    [DataContract]
    public sealed class ReportDevice
    {
        [DataMember(Order = 1)] public string Name;
        [DataMember(Order = 2)] public string DeviceId;
        [DataMember(Order = 3)] public string Class;
        [DataMember(Order = 4)] public bool CoreDevice;
        [DataMember(Order = 5)] public int ProblemCode;
        [DataMember(Order = 6)] public ReportDriver Current;
        [DataMember(Order = 7)] public string Verdict;
        [DataMember(Order = 8)] public bool Ticked;
        [DataMember(Order = 9)] public string Reason;
        [DataMember(Order = 10)] public ReportDriver Suggested;
        [DataMember(Order = 11)] public List<ReportDriver> Alternatives = new List<ReportDriver>();
        [DataMember(Order = 12, EmitDefaultValue = false)] public string Result;
    }

    [DataContract]
    public sealed class ReportDriver
    {
        [DataMember(Order = 1)] public string Provider;
        [DataMember(Order = 2)] public string Version;
        [DataMember(Order = 3)] public string Date;
        [DataMember(Order = 4)] public string Inf;
        [DataMember(Order = 5, EmitDefaultValue = false)] public string Pack;
        [DataMember(Order = 6, EmitDefaultValue = false)] public string Description;
        [DataMember(Order = 7, EmitDefaultValue = false)] public string MatchedId;
        [DataMember(Order = 8, EmitDefaultValue = false)] public bool Exact;
        [DataMember(Order = 9, EmitDefaultValue = false)] public bool ForWindows10Plus;
        [DataMember(Order = 10, EmitDefaultValue = false)] public string TargetDecoration;
    }

    public static class ReportWriter
    {
        public static ReportDevice ToReport(Decision d)
        {
            var r = new ReportDevice
            {
                Name = d.Device.Name, DeviceId = d.Device.Id, Class = d.Device.Class, CoreDevice = d.Core,
                ProblemCode = d.Device.ErrorCode, Verdict = d.Verdict.ToString().ToLowerInvariant(),
                Ticked = d.Ticked, Reason = d.Reason,
            };
            var c = d.Device.Current;
            if (c != null)
                r.Current = new ReportDriver { Provider = c.Provider, Version = c.Version, Date = DateText(c.Date), Inf = c.InfName };
            if (d.Best != null) r.Suggested = FromCandidate(d.Best);
            foreach (var a in d.Alternatives) r.Alternatives.Add(FromCandidate(a));
            return r;
        }

        private static ReportDriver FromCandidate(Candidate c)
        {
            var e = c.Entry;
            return new ReportDriver
            {
                Provider = e.Provider, Version = e.Version, Date = e.DateText, Inf = e.InfPath, Pack = e.Pack,
                Description = e.Description, MatchedId = c.MatchedId, Exact = c.Exact, ForWindows10Plus = e.ForWin10Plus,
                TargetDecoration = e.Decoration,
            };
        }

        private static string DateText(DateTime d)
        {
            return d == DateTime.MinValue ? "" : d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        public static void Write(ReportRoot root, string path)
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var ser = new DataContractJsonSerializer(typeof(ReportRoot));
            using (var fs = File.Create(path))
            using (var w = JsonReaderWriterFactory.CreateJsonWriter(fs, new UTF8Encoding(false), true, true, "  "))
            {
                ser.WriteObject(w, root);
                w.Flush();
            }
        }
    }
}
