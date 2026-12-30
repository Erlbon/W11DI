using System;
using System.IO;
using System.Linq;
using System.Text;
using W11DI.Index;
using W11DI.Inf;
using Xunit;

namespace W11DI.Tests
{
    public class InfTests
    {
        internal const string SampleInf = @"
; a comment line
[Version]
Signature = ""$WINDOWS NT$""
Class     = Net
ClassGuid = {4d36e972-e325-11ce-bfc1-08002be10318}
Provider  = %Vendor%
DriverVer = 05/12/2023,10.68.512.2023 ; trailing comment
CatalogFile = rt640x64.cat

[Manufacturer]
%Vendor% = Realtek, NTamd64.10.0, NTamd64.6.1, NTx86

[Realtek.NTamd64.10.0]
%Desc8168% = RTL8168.ndi, PCI\VEN_10EC&DEV_8168, \
             PCI\VEN_10EC&DEV_8168&REV_15
%Desc8125% = RTL8125.ndi, pci\ven_10ec&dev_8125

[Realtek.NTamd64.6.1]
%Desc8168% = RTL8168.ndi, PCI\VEN_10EC&DEV_8168

[Realtek.NTx86]
%Desc8168% = RTL8168.ndi, PCI\VEN_10EC&DEV_8168

[Strings]
Vendor   = ""Realtek""
Desc8168 = ""Realtek PCIe GbE Family Controller; with a semicolon""
Desc8125 = ""Realtek 2.5GbE """"Gaming"""" 100%% sure""
";

        [Fact]
        public void Parses_version_values_and_strips_comments()
        {
            var inf = InfFile.Parse(SampleInf);
            Assert.Equal("Net", inf.GetValue("Version", "Class"));
            Assert.Equal("05/12/2023,10.68.512.2023", inf.GetValue("Version", "DriverVer"));
            Assert.Equal("Realtek", inf.Expand(inf.GetValue("Version", "Provider")));
        }

        [Fact]
        public void Semicolon_inside_quotes_is_not_a_comment_and_doubled_quotes_unescape()
        {
            var inf = InfFile.Parse(SampleInf);
            Assert.Equal("Realtek PCIe GbE Family Controller; with a semicolon", inf.Expand("%Desc8168%"));
            Assert.Equal("Realtek 2.5GbE \"Gaming\" 100%% sure", inf.Expand("%Desc8125%"));
            Assert.Equal("50% off", inf.Expand("50%% off"));
            Assert.Equal("%Unknown%", inf.Expand("%Unknown%"));
        }

        [Fact]
        public void Continuation_line_joins_ids()
        {
            var inf = InfFile.Parse(SampleInf);
            var line = inf.Section("Realtek.NTamd64.10.0")[0];
            Assert.Equal(3, line.Values.Count);
            Assert.Equal(@"PCI\VEN_10EC&DEV_8168&REV_15", line.Values[2]);
        }

        [Fact]
        public void Reader_keeps_64_bit_sections_only_and_upper_cases_ids()
        {
            var inf = InfFile.Parse(SampleInf);
            var rows = InfReader.Read("DP_LAN", @"Realtek\rt640x64.inf", inf, name => name == "rt640x64.cat");
            Assert.DoesNotContain(rows, r => r.Decoration == "NTx86");
            Assert.Contains(rows, r => r.HardwareId == @"PCI\VEN_10EC&DEV_8125" && r.Decoration == "NTamd64.10.0");
            var r8168 = rows.First(r => r.HardwareId == @"PCI\VEN_10EC&DEV_8168" && r.Decoration == "NTamd64.10.0");
            Assert.Equal(0, r8168.IdIndex);
            Assert.Equal(new DateTime(2023, 5, 12), r8168.Date);
            Assert.Equal("10.68.512.2023", r8168.Version);
            Assert.True(r8168.Signed);
            Assert.Equal("Realtek", r8168.Provider);
            Assert.Equal(1, rows.First(r => r.HardwareId.EndsWith("REV_15")).IdIndex);
        }

        [Fact]
        public void Missing_catalog_file_means_unsigned()
        {
            var rows = InfReader.Read("P", "x.inf", InfFile.Parse(SampleInf), name => false);
            Assert.All(rows, r => Assert.False(r.Signed));
        }

        [Fact]
        public void Decodes_utf16_with_and_without_bom()
        {
            var withBom = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("[Version]\r\nClass=USB\r\n")).ToArray();
            var noBom = Encoding.Unicode.GetBytes("[Version]\r\nClass=HDC\r\n");
            Assert.Equal("USB", InfFile.Parse(InfFile.Decode(withBom)).GetValue("Version", "Class"));
            Assert.Equal("HDC", InfFile.Parse(InfFile.Decode(noBom)).GetValue("Version", "Class"));
        }

        [Theory]
        [InlineData("1.2.3", "1.2.10", -1)]
        [InlineData("10.0", "10.0.0.0", 0)]
        [InlineData("2.0.0.60", "2.0.0.48", 1)]
        public void Versions_compare_numerically(string a, string b, int expected)
        {
            Assert.Equal(expected, Math.Sign(InfReader.CompareVersions(a, b)));
        }

        [Fact]
        public void Indexes_an_extracted_folder_and_round_trips_through_the_store()
        {
            string root = Path.Combine(Path.GetTempPath(), "W11DI.Tests", Guid.NewGuid().ToString("N"));
            try
            {
                string extracted = Path.Combine(root, "x", "Realtek");
                Directory.CreateDirectory(extracted);
                File.WriteAllText(Path.Combine(extracted, "rt640x64.inf"), SampleInf, Encoding.Unicode);
                File.WriteAllText(Path.Combine(extracted, "rt640x64.cat"), "cat");
                int infs, failed;
                var rows = PackIndexer.IndexExtracted("DP_LAN_1", Path.Combine(root, "x"), out infs, out failed);
                Assert.Equal(1, infs);
                Assert.Equal(0, failed);
                Assert.All(rows, r => Assert.Equal(@"Realtek\rt640x64.inf", r.InfPath));

                string pack = Path.Combine(root, "DP_LAN_1.7z");
                File.WriteAllText(pack, "not really a pack");
                Assert.False(IndexStore.IsCurrent(pack));
                IndexStore.Write(pack, rows);
                Assert.True(IndexStore.IsCurrent(pack));
                var back = IndexStore.Read(IndexStore.IndexFileFor(pack));
                Assert.Equal(rows.Count, back.Count);
                Assert.Equal(rows[0].HardwareId, back[0].HardwareId);
                Assert.Equal(rows[0].Date, back[0].Date);
                Assert.Equal("DP_LAN_1", back[0].Pack);

                // A copy with a different file time (a stick) still matches; changed content does not.
                File.SetLastWriteTimeUtc(pack, new DateTime(2001, 1, 1, 0, 0, 1, DateTimeKind.Utc));
                Assert.True(IndexStore.IsCurrent(pack));
                File.AppendAllText(pack, " changed");
                Assert.False(IndexStore.IsCurrent(pack));
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }
    }
}
