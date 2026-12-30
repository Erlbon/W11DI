using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Xml.Linq;
using W11DI.Devices;
using W11DI.Index;
using W11DI.Inf;
using W11DI.Matching;
using W11DI.Online;
using Xunit;

namespace W11DI.Tests
{
    /// <summary>The lists of the online lookup, read from small copies of the real pages. No test uses the network.</summary>
    public class OnlineListTests
    {
        private static readonly OsInfo Win11 = new OsInfo { Build = 26200 };

        private static MakerSource Maker(Machine pc) { return new MakerSource(pc, Win11, null, s => { }, CancellationToken.None); }

        [Fact]
        public void Lenovo_gives_each_chip_its_own_version_and_the_unpack_switch()
        {
            var m = Maker(new Machine { Maker = "Lenovo", Model = "83L0" });
            m.LenovoPackage(XElement.Parse(@"
                <Package version='2.1.101.10700/1.1.49.0'>
                  <Title><Desc id='EN'>Cardreader Driver - 11</Desc></Title>
                  <PackageType type='2' />
                  <ExtractCommand>abc.exe /VERYSILENT /DIR=%PACKAGEPATH% /EXTRACT=""YES""</ExtractCommand>
                  <DetectInstall><Or>
                    <_Driver><HardwareID>PCI\VEN_1217&amp;DEV_8520</HardwareID><Date>2024-09-18</Date><Version>2.1.101.10700^</Version></_Driver>
                    <_Driver><HardwareID>PCI\VEN_17A0&amp;DEV_9750</HardwareID><Date>2024-05-10</Date><Version>1.1.49.0^</Version></_Driver>
                  </Or></DetectInstall>
                  <Dependencies><_WindowsBuildVersion><Version>26100</Version></_WindowsBuildVersion><_PnPID>PCI\VEN_10EC&amp;DEV_5227</_PnPID></Dependencies>
                  <Files><Installer><File><Name>abc.exe</Name><CRC>BA958E02BE9B808D2981950F206CFE46E64A1D3B771355D002449EE124649BD3</CRC><Size>25</Size></File></Installer></Files>
                </Package>"), "https://download.lenovo.com/consumer/mobiles/abc_2_.xml");
            Assert.Equal(new[] { "2.1.101.10700", "1.1.49.0" }, m.Entries.Select(e => e.Version)); // the third ID has no version of its own
            Assert.Equal("PCI\\VEN_17A0&DEV_9750", m.Entries[1].HardwareId);
            Assert.Equal("https://download.lenovo.com/consumer/mobiles/abc.exe", m.Entries[0].Online.Url);
            Assert.True(m.Entries[0].Online.InnoExtract);
            Assert.StartsWith("BA958E02", m.Entries[0].Online.Sha256);
        }

        [Fact]
        public void Lenovo_package_for_a_later_windows_build_is_left_out_and_a_newer_bios_is_only_reported()
        {
            var m = Maker(new Machine { Maker = "Lenovo", Model = "83L0", BiosVersion = "QVCN48WW" });
            const string file = "<Files><Installer><File><Name>a.exe</Name></File></Installer><Readme><File><Name>a.txt</Name></File></Readme></Files>";
            m.LenovoPackage(XElement.Parse("<Package version='1.2.3.4'><_WindowsBuildVersion><Version>28000</Version></_WindowsBuildVersion><_PnPID>PCI\\VEN_1</_PnPID>" + file + "</Package>"), "https://x/a.xml");
            m.LenovoPackage(XElement.Parse("<Package version='QVCN50WW'><PackageType type='3' /><_Bios><Level>QVCN50*</Level></_Bios>" + file + "</Package>"), "https://x/a.xml");
            Assert.Empty(m.Entries);
            Assert.Equal("QVCN50WW", m.Bios.Available);
            Assert.Equal("https://x/a.txt", m.Bios.NotesUrl);
        }

        [Fact]
        public void Dell_list_gives_the_drivers_for_this_model_and_windows_and_the_bios()
        {
            var m = Maker(new Machine { Maker = "Dell", Sku = "07E8", BiosVersion = "1.10.0" });
            m.DellList(XDocument.Parse(@"
                <Manifest xmlns='openmanage/cm/dm'>
                  <SoftwareComponent releaseDate='August 23, 2016' vendorVersion='20.19.15.4483' path='FOLDER1/Intel.EXE' size='219'>
                    <Name><Display lang='en'>Intel HD Graphics Driver</Display></Name><ComponentType value='DRVR' />
                    <SupportedDevices><Device><PCIInfo deviceID='0406' vendorID='8086' subDeviceID='0604' subVendorID='1028' /></Device></SupportedDevices>
                    <SupportedOperatingSystems><OperatingSystem osArch='x64'><Display lang='en'>Windows 10 64-Bit</Display></OperatingSystem></SupportedOperatingSystems>
                    <SupportedSystems><Brand><Model systemID='07E8' /></Brand></SupportedSystems>
                  </SoftwareComponent>
                  <SoftwareComponent vendorVersion='8.8.8.8' path='win7.exe'><ComponentType value='DRVR' /><SupportedDevices><Device><PCIInfo deviceID='0406' vendorID='8086' /></Device></SupportedDevices><SupportedOperatingSystems><OperatingSystem osArch='x64'><Display lang='en'>Windows 7 64-bit</Display></OperatingSystem></SupportedOperatingSystems><SupportedSystems><Brand><Model systemID='07E8' /></Brand></SupportedSystems></SoftwareComponent>
                  <SoftwareComponent vendorVersion='1.12.0' path='b.exe'><ComponentType value='BIOS' /><SupportedSystems><Brand><Model systemID='07E8' /></Brand></SupportedSystems></SoftwareComponent>
                  <SoftwareComponent vendorVersion='9.9.9.9' path='c.exe'><ComponentType value='DRVR' /><SupportedDevices><Device><PCIInfo deviceID='0406' vendorID='8086' /></Device></SupportedDevices><SupportedOperatingSystems><OperatingSystem osArch='x64'><Display lang='en'>Windows 11</Display></OperatingSystem></SupportedOperatingSystems><SupportedSystems><Brand><Model systemID='0A5C' /></Brand></SupportedSystems></SoftwareComponent>
                </Manifest>"), "07E8", "https://downloads.dell.com/");
            var e = Assert.Single(m.Entries);
            Assert.Equal("PCI\\VEN_8086&DEV_0406&SUBSYS_06041028", e.HardwareId);
            Assert.Equal("https://downloads.dell.com/FOLDER1/Intel.EXE", e.Online.Url);
            Assert.Equal("1.12.0", m.Bios.Available);
        }

        [Fact]
        public void Hp_package_takes_its_devices_from_the_cva_file()
        {
            var m = Maker(new Machine { Maker = "HP" });
            m.HpPackage(XElement.Parse("<UpdateInfo><Name>Intel Bluetooth Driver</Name><Version>24.30.1.1</Version><Url>ftp.hp.com/pub/sp1.exe</Url><DateReleased>2026-07-29</DateReleased></UpdateInfo>"),
                        InfFile.Parse("[Devices]\r\nUSB\\VID_8087&PID_0036=\"Intel Wi-Fi 7\"\r\nUSB\\VID_8087&PID_0033=\"Intel Wi-Fi 6E\"\r\n"));
            Assert.Equal(new[] { "USB\\VID_8087&PID_0036", "USB\\VID_8087&PID_0033" }, m.Entries.Select(e => e.HardwareId));
            Assert.Equal("https://ftp.hp.com/pub/sp1.exe", m.Entries[0].Online.Url);
        }

        [Fact]
        public void Catalogue_pages_give_version_hardware_ids_and_checksum()
        {
            const string id = "39b8bb72-c07e-4a02-9b90-1dece9178023";
            var row = Assert.Single(MicrosoftSource.ParseSearch(
                "<tr id=\"headerRow\"><td>Title</td></tr><tr id=\"" + id + "_R1\"> <td class=\"x\" id=\"" + id + "_C1_R1\"> <a id='l'> Intel net Driver Update (24.70.0.3) </a> </td>"
                + "<td id=\"" + id + "_C2_R1\"> Windows 11 Client, version 22H2 and later, Upgrade &amp; Servicing Drivers </td><td id=\"" + id + "_C3_R1\"> Drivers (Networking) </td>"
                + "<td id=\"" + id + "_C5_R1\"> 24.70.0.3 </td><td id=\"" + id + "_C6_R1\"> <span id=\"" + id + "_size\">1 MB</span> <span class=\"noDisplay\" id=\"" + id + "_originalSize\">1234</span></td></tr>"));
            Assert.Equal("24.70.0.3", row.Version);
            Assert.Equal(1234, row.Size);
            Assert.True(MicrosoftSource.AppliesTo(row, Win11));

            var d = MicrosoftSource.ParseDetails(id,
                "<span id=\"ScopedViewHandler_titleText\">Intel net Driver Update (24.70.0.3)</span><span id=\"ScopedViewHandler_driverProvider\">Intel</span>"
                + "<span id=\"ScopedViewHandler_version\">24.70.0.3</span><span id=\"ScopedViewHandler_versionDate\">8/4/2026</span>"
                + "<div class=\"box\" id=\"driverhwIDs\" TABINDEX=\"1\"> <div style=\"padding-bottom: 0.3em;\">\r\n pci\\ven_8086&amp;dev_a840&amp;subsys_00e08086\r\n </div></div>");
            Assert.Equal(new[] { "PCI\\VEN_8086&DEV_A840&SUBSYS_00E08086" }, d.HardwareIds);
            Assert.Equal(new DateTime(2026, 8, 4), d.Date);

            var p = new OnlinePackage();
            MicrosoftSource.ParseDownload(p, "downloadInformation[0].files[0].url = 'https://catalog.s.download.windowsupdate.com/d/a_b.cab';\r\ndownloadInformation[0].files[0].sha256 = '0/ViMw8waLcPRnwaydKNLp8sMK8RwaRW+SPgPnv6yyg=';");
            Assert.EndsWith("a_b.cab", p.Url);
            Assert.StartsWith("D3F562330F3068B7", p.Sha256);
        }

        [Theory]
        [InlineData("Windows 10, Vibranium and later, Servicing Drivers", true)]
        [InlineData("Windows 10 S, Windows 10 Creators Update", false)]
        [InlineData("Windows 7", false)]
        public void Catalogue_rows_for_an_older_windows_are_left_out(string products, bool expected)
        {
            Assert.Equal(expected, MicrosoftSource.AppliesTo(new MicrosoftSource.Row { Products = products, Classification = "Drivers (Video)", Version = "1.0.0.0" }, Win11));
        }

        [Fact]
        public void Nvidia_version_is_turned_into_the_windows_one()
        {
            var e = NvidiaSource.Parse("{\"DriverAttributes\":{\"Name\":\"GeForce Game Ready Driver\",\"ReleaseDateTime\":\"2026-11-11T16:00:00-08:00\",\"Version\":\"621.24\","
                                       + "\"DetailsURL\":\"https://www.nvidia.com/d\",\"DownloadURLAdmin\":\"https://us.download.nvidia.com/a.exe\"}}", "32.0.15.9595");
            Assert.Equal("32.0.16.2124", e.Version);
            Assert.Equal("https://us.download.nvidia.com/a.exe", e.Online.Url);
            Assert.Null(NvidiaSource.Parse("{\"DriverAttributes\":null}", null));
        }

        [Theory]
        [InlineData("QVCN48WW", "QVCN50WW", true)]
        [InlineData("QVCN50WW", "QVCN50WW", false)]
        [InlineData("1.10", "1.12", true)]
        [InlineData("1.12", "1.9", false)]
        [InlineData("N32ET96W", "1.72", false)] // two ways to write it: nothing to compare
        public void Bios_is_newer_only_with_the_same_form_and_a_higher_number(string installed, string available, bool expected)
        {
            Assert.Equal(expected, Machine.BiosIsNewer(installed, available));
        }
    }

    /// <summary>Who is picked, and what a downloaded file must pass.</summary>
    public class OnlinePickTests : IDisposable
    {
        private const string Id = "PCI\\VEN_8086&DEV_A840";
        private static readonly OsInfo Win11 = new OsInfo { Build = 26200 };
        private readonly string root = Path.Combine(Path.GetTempPath(), "W11DI.Tests", Guid.NewGuid().ToString("N"));

        public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }

        private static DriverEntry Entry(string source, int tier, string version)
        {
            var e = DecorationTests.Row(source + " " + version, "a.inf", 1, "NTamd64.10.0", Id, version: version, date: "2026-01-01");
            if (source != "packs") e.Online = new OnlinePackage { Source = source, Tier = tier };
            return e;
        }

        private static Decision Decide(string installed, params DriverEntry[] entries)
        {
            var d = new Device { Id = "D", Name = "Wi-Fi", Class = "Net", HardwareIds = new[] { Id }, ErrorCode = installed == null ? 28 : 0,
                                 Current = installed == null ? null : new CurrentDriver { Provider = "Intel", Version = installed, InfName = "oem1.inf" } };
            var packs = DriverIndex.FromEntries(entries.Where(e => e.Online == null), Win11);
            return Matcher.Decide(d, packs.WithOnline(entries.Where(e => e.Online != null), Win11), Mode.Default);
        }

        [Fact]
        public void The_pc_makers_driver_is_picked_before_a_newer_one_from_elsewhere()
        {
            var all = new[] { Entry("packs", 0, "24.20"), Entry("Microsoft catalogue", OnlinePackage.Others, "24.60"), Entry("Lenovo", OnlinePackage.PcMaker, "24.40") };
            foreach (var installed in new[] { "24.10", null })
            {
                var dec = Decide(installed, all);
                Assert.True(dec.Ticked);
                Assert.Equal("24.40", dec.Best.Entry.Version);
                Assert.Equal(new[] { "24.60", "24.20" }, dec.Alternatives.Select(c => c.Entry.Version));
            }
        }

        [Fact]
        public void With_the_makers_newest_installed_a_newer_one_from_elsewhere_is_listed_but_not_ticked()
        {
            var dec = Decide("24.40", Entry("Lenovo", OnlinePackage.PcMaker, "24.40"), Entry("Microsoft catalogue", OnlinePackage.Others, "24.60"));
            Assert.Equal(Verdict.Offer, dec.Verdict);
            Assert.Equal("24.60", dec.Best.Entry.Version);
        }

        [Theory]
        [InlineData(OnlinePackage.Others, "NTamd64.10.0", "24.60", null)]
        [InlineData(OnlinePackage.Others, "NTamd64", "24.60", null)]
        [InlineData(OnlinePackage.ChipMaker, "NTamd64", "24.60", "not made for Windows 10/11")]
        [InlineData(OnlinePackage.PcMaker, "NTamd64", "24.60", null)]
        [InlineData(OnlinePackage.PcMaker, "NTamd64", "24.10", "not newer")]
        public void The_inf_in_the_download_must_keep_what_the_list_promised(int tier, string decoration, string version, string problem)
        {
            var dec = Decide("24.40", Entry("a source", tier, "24.60"));
            var inside = DecorationTests.Row("Microsoft catalogue 24.60", "x\\real.inf", 1, decoration, Id, version: version, date: "2026-01-01");
            string said;
            var real = PackageFetcher.Check(dec.Device, dec.Best, new List<DriverEntry> { inside }, Win11, out said);
            if (problem == null) Assert.Same(inside, real.Entry);
            else { Assert.Null(real); Assert.Contains(problem, said); }
        }

        [Fact]
        public void A_driver_in_an_archive_at_the_end_of_a_program_is_unpacked()
        {
            var sevenZip = SevenZip.Find(null);
            Assert.True(sevenZip != null, "this test needs 7-Zip");
            Directory.CreateDirectory(root);
            string inf = Path.Combine(root, "real.inf"), archive = Path.Combine(root, "a.7z"), exe = Path.Combine(root, "package.exe");
            File.WriteAllText(inf, "[Version]");
            using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(sevenZip.Exe, "a \"" + archive + "\" \"" + inf + "\"") { UseShellExecute = false, CreateNoWindow = true }))
                p.WaitForExit();
            // A program with a resource section, as Dell's packages are, and the archive after it.
            File.WriteAllBytes(exe, File.ReadAllBytes(typeof(SevenZip).Assembly.Location).Concat(File.ReadAllBytes(archive)).ToArray());
            using (var f = new PackageFetcher(sevenZip, null, Path.Combine(root, "downloads")))
            {
                string content = Path.Combine(root, "downloads", "driver");
                f.UnpackWithSevenZip(exe, content);
                Assert.Single(Directory.GetFiles(content, "real.inf", SearchOption.AllDirectories));
            }
        }

        [Theory]
        [InlineData("CN=Lenovo, O=Lenovo, L=Morrisville, C=US", "Lenovo", true)]
        [InlineData("CN=Dell Technologies Inc., O=Dell Technologies Inc., C=US", "Dell", true)]
        [InlineData("CN=HP Inc., O=\"HP Inc.\", C=US", "HP", true)]
        [InlineData("CN=NVIDIA Corporation, O=NVIDIA Corporation, C=US", "NVIDIA", true)]
        [InlineData("CN=Lenovo, O=Somebody Else Ltd, C=GB", "Lenovo", false)]
        [InlineData("CN=HPlus, O=HPlus, C=US", "HP", false)]
        [InlineData("CN=Microsoft, O=Microsoft Corporation, C=US", "Microsoft catalogue", false)]
        public void A_program_must_be_signed_by_the_maker_that_lists_it(string subject, string source, bool expected)
        {
            string signer = Authenticode.Organization(new System.Security.Cryptography.X509Certificates.X500DistinguishedName(subject));
            Assert.Equal(expected, Authenticode.Fits(signer, source));
        }

        [Fact]
        public void A_file_with_a_wrong_checksum_or_no_signature_is_refused()
        {
            Directory.CreateDirectory(root);
            string cab = Path.Combine(root, "a.cab"), exe = Path.Combine(root, "a.exe");
            File.WriteAllText(cab, "MSCF driver");
            File.WriteAllText(exe, "driver");
            string sha;
            using (var h = SHA256.Create()) sha = BitConverter.ToString(h.ComputeHash(File.ReadAllBytes(cab))).Replace("-", "");
            Assert.Null(PackageFetcher.Problem(cab, sha, "Dell"));
            Assert.Contains("checksum", PackageFetcher.Problem(cab, new string('0', 64), "Dell"));
            Assert.Contains("signature", PackageFetcher.Problem(exe, null, "Dell"));
            File.WriteAllText(cab, "MZ a program with the name of a cabinet");
            Assert.Contains("signature", PackageFetcher.Problem(cab, null, "Dell"));
        }
    }
}
