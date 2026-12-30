using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using W11DI.Devices;
using W11DI.Index;
using W11DI.Inf;
using W11DI.Install;
using W11DI.Matching;
using W11DI.Online;
using W11DI.Selection;

namespace W11DI.Gui
{
    /// <summary>
    /// The W11DI window. All picking rules come from the engine (Matcher.Decide, SelectionRules); this class only scans,
    /// shows, and hands the ticked rows to the same Installer the headless run uses.
    /// </summary>
    public partial class MainWindow : Window
    {
        private readonly string snapshotFile;
        private readonly string forcedTheme;
        private string packs;
        private OsInfo os;
        private DriverIndex packIndex;   // the packs alone
        private OnlineResult online;     // the last "Look online"; null until the button is pressed
        private DriverIndex index;       // both: what the list is decided from
        private List<Device> devices = new List<Device>();
        private List<RowViewModel> rows = new List<RowViewModel>();
        private bool busy;
        private bool changingDrivers;    // the window must stay open: see OnClosing
        private string lastRunDir;

        private readonly string packsArg;
        private readonly bool lookOnlineFirst;
        private readonly DispatcherTimer waitTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        private readonly Stopwatch waitClock = new Stopwatch();
        private CancellationTokenSource cancel;

        public MainWindow(string snapshotFile, string forcedTheme, string packsArg, bool lookOnlineFirst)
        {
            this.lookOnlineFirst = lookOnlineFirst;
            this.snapshotFile = snapshotFile;
            this.forcedTheme = forcedTheme;
            this.packsArg = packsArg;
            InitializeComponent();
            SourceInitialized += (s, e) =>
            {
                bool dark = forcedTheme != null ? forcedTheme.Equals("dark", StringComparison.OrdinalIgnoreCase) : ThemeManager.SystemPrefersDark();
                SetTheme(dark);
            };
            Loaded += async (s, e) => await StartAsync();
            DetailPane.Visibility = Visibility.Collapsed;
            waitTimer.Tick += (s, e) => TxtWaitTime.Text = Clock(waitClock.Elapsed);
            if (snapshotFile != null)
            {
                // The picture is drawn from the window itself, so nobody has to see the window.
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = -20000; ShowActivated = false; ShowInTaskbar = false;
            }
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            base.OnClosing(e);
            if (!changingDrivers) return;
            e.Cancel = true;
            Log("W11DI is changing drivers now. Close the window when it is done.");
        }

        // ---------- start, scan, decide ----------

        private async Task StartAsync()
        {
            os = OsInfo.Current();
            Log("W11DI " + typeof(Matcher).Assembly.GetName().Version.ToString(3) + " | " + os
                + (PnpUtilStore.IsElevated() ? "" : " | NOT run as administrator: you can look, but Install and Undo are off"));
            packs = PacksLocator.HasPacks(packsArg) ? Path.GetFullPath(packsArg)
                  : PacksLocator.Resolve(GuiSettings.LoadPacks(), AppDomain.CurrentDomain.BaseDirectory);
            await LoadAsync();
            if (snapshotFile != null && lookOnlineFirst) await LookOnlineAsync();
            if (snapshotFile != null) SaveSnapshotAndClose();
        }

        /// <summary>Reads the index and the devices, then decides every device. Nothing is changed on the machine.</summary>
        private async Task LoadAsync()
        {
            ShowPacks();
            rows = new List<RowViewModel>();
            index = null;
            SetBusy(true, packs == null ? "Scanning devices..." : "Scanning devices and reading the index...");
            try
            {
                string p = packs;
                var found = online;
                await Task.Run(() =>
                {
                    packIndex = p == null ? DriverIndex.FromEntries(new DriverEntry[0], os) : DriverIndex.LoadFolder(p, os);
                    devices = DeviceScanner.Scan();
                    index = found == null ? packIndex : packIndex.WithOnline(found.Entries, os);
                });
                Decide();
                Log("Scanned: " + devices.Count + " devices, " + index.PackCount + " packs in the index, "
                    + index.EntryCount.ToString("N0", CultureInfo.CurrentCulture) + " hardware IDs that apply.");
            }
            catch (Exception ex)
            {
                Log("Scan failed: " + ex.Message);
                ApplyFilter("The scan failed: " + ex.Message);
            }
            finally
            {
                SetBusy(false, null);
            }
        }

        private void Decide()
        {
            rows = new List<RowViewModel>();
            if (index.PackCount == 0 && !index.HasOnline)
            {
                ApplyFilter(packs == null
                    ? "No pack folder yet. Press \"Change...\" and pick any .7z pack in the folder with the SDI/SDIO driver packs, or press \"Look online\"."
                    : "No index next to these packs yet. Press \"Build index\" (it reads every pack once; this can take more than 10 minutes), or press \"Look online\".");
                return;
            }
            var mode = ChkMissingMode.IsChecked == true ? Mode.Missing : Mode.Default;
            foreach (var d in devices)
            {
                var choice = new Choice(Matcher.Decide(d, index, mode));
                if (choice.Chosen != null && choice.Chosen.Entry.Online != null && choice.Chosen.Entry.Online.CannotUnpack) choice.Ticked = false;
                var row = new RowViewModel(choice, index.HasOnline);
                row.TickChanged += r => UpdateSummary();
                rows.Add(row);
            }
            // Order: things to look at first (core warnings, ticked, offered), then the rest by name.
            rows = rows.OrderBy(r => Rank(r)).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
            ApplyFilter(null);
        }

        private static int Rank(RowViewModel r)
        {
            var v = r.Choice.Decision.Verdict;
            if (r.IsMissing) return 0;
            if (v == Verdict.Warn) return 1;
            if (v == Verdict.Install) return 2;
            if (v == Verdict.Offer) return 3;
            return 4;
        }

        private ListFilter CurrentFilter
        {
            get { return RbAll.IsChecked == true ? ListFilter.All : RbMissing.IsChecked == true ? ListFilter.Missing : ListFilter.Suggested; }
        }

        private void ApplyFilter(string emptyMessage)
        {
            if (LstRows == null) return;
            var decisions = rows.Select(r => r.Choice.Decision).ToList();
            RbSuggested.Content = "With a suggestion or warning (" + SelectionRules.Count(decisions, ListFilter.Suggested) + ")";
            RbMissing.Content = "Missing drivers (" + SelectionRules.Count(decisions, ListFilter.Missing) + ")";
            RbAll.Content = "All devices (" + decisions.Count + ")";

            var selected = LstRows.SelectedItem as RowViewModel;
            var f = CurrentFilter;
            var shown = rows.Where(r => SelectionRules.Shows(r.Choice.Decision, f)).ToList();
            LstRows.ItemsSource = shown;
            if (selected != null && shown.Contains(selected)) LstRows.SelectedItem = selected;

            string empty = emptyMessage;
            if (empty == null && shown.Count == 0)
                empty = f == ListFilter.Suggested ? "Nothing to suggest: every device has its driver, and there is nothing newer " + index.Where + " that W11DI would offer."
                      : f == ListFilter.Missing ? "No device is missing a driver." : "No devices.";
            TxtListEmpty.Text = empty ?? "";
            TxtListEmpty.Visibility = string.IsNullOrEmpty(empty) ? Visibility.Collapsed : Visibility.Visible;
            TxtScanInfo.Text = index == null ? "" : devices.Count + " devices  |  " + index.PackCount + " packs  |  " + os;
            UpdateSummary();
        }

        private void UpdateSummary()
        {
            var choices = rows.Select(r => r.Choice).ToList();
            int ticked = SelectionRules.ToRun(choices).Count;
            int core = SelectionRules.TickedCore(choices).Count;
            int warnings = rows.Count(r => r.Choice.Decision.Verdict == Verdict.Warn);
            TxtSummary.Text = ticked + " ticked to install" + (core > 0 ? " (" + core + " core device" + (core == 1 ? "" : "s") + ", asks first)" : "")
                              + "  |  " + warnings + " core-device warning" + (warnings == 1 ? "" : "s");
            BtnInstall.IsEnabled = !busy && ticked > 0 && PnpUtilStore.IsElevated();
            BtnInstall.Content = ticked > 0 ? "Install " + ticked : "Install";
        }

        private void ShowPacks()
        {
            TxtPacks.Text = packs ?? "";
            var st = packs == null ? null : IndexStatus.Check(packs);
            TxtIndex.Text = st == null ? "no folder" : st.Text;
            PillIndex.Tag = st == null ? "muted" : st.Ok ? "ok" : "warn";
            PillIndex.ToolTip = st == null || st.NotIndexed.Count == 0 ? null : "Not indexed or changed since:\n" + string.Join("\n", st.NotIndexed);
            BtnBuildIndex.Style = st != null && !st.Ok && st.Packs > 0 ? (Style)FindResource("Primary") : (Style)FindResource(typeof(Button));
            BtnBuildIndex.Margin = new Thickness(0, 2, 8, 2);
        }

        private void SetBusy(bool on, string message)
        {
            busy = on;
            BtnChangePacks.IsEnabled = !on;
            BtnBuildIndex.IsEnabled = !on && packs != null;
            BtnLookOnline.IsEnabled = !on;
            BtnRescan.IsEnabled = !on;
            BtnUndo.IsEnabled = !on && PnpUtilStore.IsElevated();
            LstRows.IsEnabled = !on;
            DetailPane.IsEnabled = !on;
            ChkMissingMode.IsEnabled = !on;
            if (on && message != null) { TxtListEmpty.Text = message; TxtListEmpty.Visibility = Visibility.Visible; }
            UpdateSummary();
        }

        // ---------- events ----------

        private void Filter_Changed(object sender, RoutedEventArgs e) { ApplyFilter(null); }

        private void Mode_Changed(object sender, RoutedEventArgs e)
        {
            if (index != null) Decide();
        }

        private void Rows_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var r = LstRows.SelectedItem as RowViewModel;
            DetailPane.DataContext = r;
            DetailPane.Visibility = r == null ? Visibility.Collapsed : Visibility.Visible;
            TxtNoSelection.Visibility = r == null ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void ChangePacks_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Pick any .7z driver pack in the pack folder",
                Filter = "Driver packs (*.7z)|*.7z",
                InitialDirectory = packs ?? "",
                CheckFileExists = true,
            };
            if (dlg.ShowDialog(this) != true) return;
            packs = Path.GetDirectoryName(dlg.FileName);
            GuiSettings.SavePacks(packs);
            Log("Pack folder: " + packs);
            await LoadAsync();
        }

        private async void Rescan_Click(object sender, RoutedEventArgs e) { await LoadAsync(); }

        private void Theme_Click(object sender, RoutedEventArgs e) { SetTheme(!ThemeManager.IsDark); }

        private void SetTheme(bool dark)
        {
            ThemeManager.Apply(dark, this);
            BtnTheme.Content = dark ? "Switch to light" : "Switch to dark";
        }

        private void LogToggle_Click(object sender, RoutedEventArgs e)
        {
            bool hide = TxtLog.Visibility == Visibility.Visible;
            TxtLog.Visibility = hide ? Visibility.Collapsed : Visibility.Visible;
            BtnLogToggle.Content = hide ? "Show" : "Hide";
        }

        private void OpenRun_Click(object sender, RoutedEventArgs e)
        {
            if (lastRunDir != null && Directory.Exists(lastRunDir)) Process.Start("explorer.exe", "\"" + lastRunDir + "\"");
        }

        // ---------- index ----------

        private async void BuildIndex_Click(object sender, RoutedEventArgs e)
        {
            var sz = SevenZip.Find(null);
            if (sz == null)
            {
                ConfirmWindow.Tell(this, "7-Zip not found", "Building the index needs 7z.exe: next to W11DI-Gui.exe, in Program Files\\7-Zip, or on the PATH.");
                return;
            }
            string p = packs;
            int total = PackIndexer.FindPacks(p).Length, done = 0;
            BarIndex.Maximum = Math.Max(1, total);
            BarIndex.Value = 0;
            TxtIndexProgress.Text = "0 of " + total + " packs";
            PanelIndexProgress.Visibility = Visibility.Visible;
            SetBusy(true, "Building the index...");
            Log("Building the index with " + sz.Exe);
            try
            {
                int n = await Task.Run(() => new PackIndexer(sz, line => Dispatcher.Invoke(() =>
                {
                    Log("  " + line);
                    // PackIndexer writes exactly one line per pack.
                    if (line.StartsWith("up to date", StringComparison.Ordinal) || line.StartsWith("indexed", StringComparison.Ordinal))
                    {
                        done++;
                        BarIndex.Value = done;
                        TxtIndexProgress.Text = done + " of " + total + " packs";
                    }
                })).IndexFolder(p, false));
                Log(n + " pack(s) indexed.");
            }
            catch (Exception ex)
            {
                Log("Index build failed: " + ex.Message);
            }
            finally
            {
                PanelIndexProgress.Visibility = Visibility.Collapsed;
                SetBusy(false, null);
            }
            await LoadAsync();
        }

        // ---------- the wait line ----------

        private void StartWait(string text, bool canCancel)
        {
            if (PanelWait.Visibility != Visibility.Visible)
            {
                waitClock.Restart();
                TxtWaitTime.Text = Clock(TimeSpan.Zero);
                waitTimer.Start();
                Wheel.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.2)) { RepeatBehavior = RepeatBehavior.Forever });
                PanelWait.Visibility = Visibility.Visible;
            }
            TxtWait.Text = text;
            TxtWaitPercent.Text = "";
            BtnCancelWait.Visibility = canCancel ? Visibility.Visible : Visibility.Collapsed;
            BtnCancelWait.IsEnabled = true;
            BtnCancelWait.Content = "Cancel";
        }

        private void StopWait()
        {
            waitTimer.Stop();
            Wheel.BeginAnimation(RotateTransform.AngleProperty, null);
            PanelWait.Visibility = Visibility.Collapsed;
        }

        private void CancelWait_Click(object sender, RoutedEventArgs e)
        {
            BtnCancelWait.IsEnabled = false;
            TxtWait.Text = "Stopping...";
            cancel.Cancel();
        }

        private static string Clock(TimeSpan t) { return (int)t.TotalMinutes + ":" + t.Seconds.ToString("00", CultureInfo.InvariantCulture); }

        // ---------- look online ----------

        private async void LookOnline_Click(object sender, RoutedEventArgs e) { await LookOnlineAsync(); }

        private async Task LookOnlineAsync()
        {
            var sz = SevenZip.Find(null);
            if (sz == null)
            {
                ConfirmWindow.Tell(this, "7-Zip not found", "Looking online needs 7z.exe to unpack the lists and the drivers: put it next to W11DI-Gui.exe or install 7-Zip.");
                return;
            }
            var says = new SortedDictionary<string, string>();
            cancel = new CancellationTokenSource();
            var ct = cancel.Token;
            SetBusy(true, null);
            StartWait("Looking online...", true);
            BtnCancelWait.Content = "Stop";
            Log("Looking online.");
            try
            {
                var devs = devices;
                online = await Task.Run(() => OnlineLookup.Run(devs, os, sz, (source, text) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    says[source] = text;
                    if (!ct.IsCancellationRequested) TxtWait.Text = string.Join("\n", says.Select(x => x.Key + ": " + x.Value));
                })), ct));
                index = await Task.Run(() => packIndex.WithOnline(online.Entries, os));
                Decide();
                Log(online.Entries.Count == 0 ? "Found online: nothing."
                    : "Found online: " + string.Join(", ", online.Entries.GroupBy(x => x.Online.Source).Select(g => g.Key + " " + g.Select(x => x.Online).Distinct().Count()))
                      + ". Not all of it is newer than the installed drivers.");
                foreach (var f in online.Failures) Log("No full answer from " + f);
                TxtNoAnswer.Text = "No full answer from " + string.Join("; ", online.Failures) + ". The list has what was found.";
                TxtNoAnswer.Visibility = online.Failures.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
                ShowBios(online.Bios);
            }
            catch (Exception ex)
            {
                Log("Look online failed: " + ex.Message);
                ConfirmWindow.Tell(this, "Look online failed", ex.Message);
            }
            finally
            {
                StopWait();
                SetBusy(false, null);
            }
        }

        private void ShowBios(NewerBios b)
        {
            PanelBios.Visibility = b == null ? Visibility.Collapsed : Visibility.Visible;
            if (b == null) return;
            TxtBios.Text = "Installed: " + b.Installed + ". " + b.Maker + " has " + b.Available + ".";
            BtnBiosNotes.Tag = b.NotesUrl;
            BtnBiosNotes.Visibility = b.NotesUrl == null ? Visibility.Collapsed : Visibility.Visible;
            BtnBiosPage.Content = b.Maker + "'s page";
            BtnBiosPage.Tag = b.PageUrl;
            BtnBiosPage.Visibility = b.PageUrl == null ? Visibility.Collapsed : Visibility.Visible;
        }

        /// <summary>Opens the web address in the button's Tag, through Explorer so that the browser does not run as administrator.</summary>
        private void Link_Click(object sender, RoutedEventArgs e)
        {
            Uri u;
            if (Uri.TryCreate(((Button)sender).Tag as string, UriKind.Absolute, out u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp))
                Process.Start("explorer.exe", "\"" + u.AbsoluteUri + "\"");
        }

        // ---------- install ----------

        private async void Install_Click(object sender, RoutedEventArgs e)
        {
            if (!PnpUtilStore.IsElevated()) return;
            var toRun = SelectionRules.ToRun(rows.Select(r => r.Choice));
            if (toRun.Count == 0) return;
            var sz = SevenZip.Find(null);
            if (sz == null)
            {
                ConfirmWindow.Tell(this, "7-Zip not found", "Installing unpacks the chosen drivers with 7z.exe: put it next to W11DI-Gui.exe or install 7-Zip.");
                return;
            }
            var byDevice = rows.ToDictionary(r => r.DeviceId, StringComparer.OrdinalIgnoreCase);
            foreach (var d in toRun) byDevice[d.Device.Id].SetStatus("waiting", "muted");
            bool installed = false;
            bool anyOnline = toRun.Any(d => d.Best.Entry.Online != null);
            cancel = new CancellationTokenSource();
            SetBusy(true, null);
            try
            {
                using (var fetcher = anyOnline ? new PackageFetcher(sz, packs) : null)
                {
                    var idx = index;
                    int asked = toRun.Count;
                    if (anyOnline) idx = packIndex.WithOnline(await FetchAsync(fetcher, toRun, byDevice), os);
                    if (toRun.Count == 0)
                    {
                        ConfirmWindow.Tell(this, "Nothing was installed", "None of the downloaded drivers passed the checks. The rows say why.");
                        return;
                    }
                    var devs = devices;
                    Func<DriverEntry, List<Device>> fitting = en => Matcher.DevicesFitting(en, devs, idx);
                    if (!ConfirmRun(toRun, SelectionRules.AlsoChanged(toRun, fitting)))
                    {
                        foreach (var d in toRun) byDevice[d.Device.Id].SetStatus("", "");
                        Log("Install cancelled at the question before installing.");
                        return;
                    }
                    await InstallAsync(toRun, asked - toRun.Count, fetcher ?? (IPackExtractor)new SevenZipExtractor(sz, packs), fitting, byDevice);
                    installed = true;
                }
            }
            catch (Exception) when (cancel.IsCancellationRequested)
            {
                foreach (var d in toRun) byDevice[d.Device.Id].SetStatus("", "");
                Log("Install cancelled while downloading. Nothing was installed.");
            }
            catch (Exception ex)
            {
                Log("Install stopped: " + ex.Message);
                ConfirmWindow.Tell(this, "The install stopped", ex.Message);
            }
            finally
            {
                StopWait();
                SetBusy(false, null);
            }
            if (!installed) return;
            // The old ticks no longer fit: a second Install would only repeat this run.
            await LoadAsync();
            foreach (var r in rows)
                if (byDevice.TryGetValue(r.DeviceId, out var old)) r.SetStatus(old.Status, old.StatusKind);
        }

        /// <summary>
        /// Downloads and checks the online drivers in the run. A driver that fails is taken out of <paramref name="toRun"/> and
        /// its row says why; the others get the driver that is really in the file. Returns what the files hold.
        /// </summary>
        private async Task<List<DriverEntry>> FetchAsync(PackageFetcher fetcher, List<Decision> toRun, Dictionary<string, RowViewModel> byDevice)
        {
            var ct = cancel.Token;
            var all = new List<DriverEntry>();
            var packages = toRun.Where(d => d.Best.Entry.Online != null).GroupBy(d => d.Best.Entry.Pack, StringComparer.OrdinalIgnoreCase).ToList();
            for (int i = 0; i < packages.Count; i++)
            {
                var p = packages[i].First().Best.Entry.Online;
                string name = packages[i].Key;
                var onRows = packages[i].Select(d => byDevice[d.Device.Id]).ToList();
                Action<string, string> set = (text, kind) => { foreach (var r in onRows) r.SetStatus(text, kind); };
                StartWait("Downloading " + (i + 1) + " of " + packages.Count + ": " + p.Title, true);
                Log("Downloading: " + p.Title + " (" + p.Source + ")");
                List<DriverEntry> inside;
                try
                {
                    inside = await Task.Run(() => fetcher.Fetch(name, p, text => Dispatcher.BeginInvoke(new Action(() => { TxtWaitPercent.Text = ""; set(text, "accent"); })),
                                                                Progress(set), ct));
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    string why = "not installed: " + ex.GetBaseException().Message;
                    set(why, "danger");
                    Log("  " + why + "  (" + p.Title + ")");
                    foreach (var r in onRows)
                    {
                        if (p.CannotUnpack) r.Ticked = false;
                        r.RaiseNeedsMakersInstaller();
                    }
                    foreach (var d in packages[i]) toRun.Remove(d);
                    continue;
                }
                all.AddRange(inside);
                foreach (var d in packages[i])
                {
                    string problem;
                    d.Best = PackageFetcher.Check(d.Device, d.Best, inside, os, out problem);
                    byDevice[d.Device.Id].SetStatus(problem == null ? "downloaded, checked" : "not installed: " + problem, problem == null ? "ok" : "danger");
                    if (problem == null)
                    {
                        d.Core = Matcher.IsCore(d.Device, d.Best.Entry); // only the INF tells the class of a PC maker's driver
                        continue;
                    }
                    Log("  not installed: " + problem + "  (" + d.Device.Name + ")");
                    toRun.Remove(d);
                }
            }
            StopWait();
            return all;
        }

        /// <summary>Shows a download on its rows and on the wait line, four times a second.</summary>
        private Action<long, long> Progress(Action<string, string> set)
        {
            var clock = Stopwatch.StartNew();
            long next = 0;
            return (done, total) =>
            {
                if (clock.ElapsedMilliseconds < next && done != total) return;
                next = clock.ElapsedMilliseconds + 250;
                string text = "downloading " + done / 1048576 + (total > 0 ? " of " + CandidateViewModel.Megabytes(total) : " MB") + ", " + Clock(clock.Elapsed);
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    set(text, "accent");
                    TxtWaitPercent.Text = total > 0 ? done * 100 / total + " %" : "";
                }));
            };
        }

        /// <summary>The one question before installing: only for core devices and devices that are not ticked.</summary>
        private bool ConfirmRun(List<Decision> toRun, List<Device> others)
        {
            var core = toRun.Where(d => d.Core).ToList();
            if (core.Count == 0 && others.Count == 0) return true;
            var lines = core.Select(d => d.Device.Name + "   (" + (d.Device.Class.Length > 0 ? d.Device.Class : d.Best.Entry.Class) + ", core device)\n    " + Describe(d.Best)).ToList();
            if (others.Count > 0)
            {
                lines.Add("");
                lines.Add("Not ticked, but the same driver package fits them, so Windows may change them too:");
                lines.AddRange(others.Select(o => "  " + o.Name + "   (" + o.Class + (Matcher.IsCore(o) ? ", core device" : "") + ")"
                                                  + (o.Current == null ? "" : "  now " + o.Current.Version)));
            }
            string heading = core.Count > 0
                ? (core.Count == 1 ? "This run changes the driver of a core device" : "This run changes the drivers of " + core.Count + " core devices")
                : (others.Count == 1 ? "This also changes a device you did not tick" : "This also changes " + others.Count + " devices you did not tick");
            return ConfirmWindow.Ask(this, "W11DI - before installing", heading,
                "Read this list before you install. A wrong driver on a USB, storage or chipset device can stop that device, or stop "
                + "Windows from starting. Windows puts a driver package on every device it fits, so devices that you did not tick can change too."
                + "\n\nW11DI first saves a copy of each third-party driver that these devices use now. It does not copy Windows' own "
                + "drivers, and it does not make a restore point. \"Undo last run\" can put the old drivers back only while Windows "
                + "starts and your keyboard or mouse works.",
                string.Join("\n", lines), "Install");
        }

        private async Task InstallAsync(List<Decision> toRun, int dropped, IPackExtractor extractor, Func<DriverEntry, List<Device>> fitting,
                                        Dictionary<string, RowViewModel> byDevice)
        {
            using var turn = AdminFolder.TakeTurn();
            string runDir = Installer.NewRunDir(Installer.DefaultRunsDir);
            lastRunDir = runDir;
            BtnOpenRun.Visibility = Visibility.Visible;
            Log("Install run: " + toRun.Count + " device(s). Run folder (log and backup): " + runDir);
            StartWait("Installing...", false);
            changingDrivers = true;
            try
            {
                string p = packs ?? "online";
                var installer = new Installer(new PnpUtilStore(), extractor, line => Dispatcher.Invoke(() => Log("  " + line)));
                installer.ItemStarting = item => Dispatcher.Invoke(() =>
                {
                    TxtWait.Text = "Installing: " + string.Join(", ", item.DeviceNames);
                    foreach (var id in item.DeviceIds) byDevice[id].SetStatus("installing...", "accent");
                });
                installer.ItemFinished = item => Dispatcher.Invoke(() =>
                {
                    foreach (var id in item.DeviceIds) byDevice[id].SetStatus(StatusText(item), StatusKind(item));
                });
                var run = await Task.Run(() => installer.Run(toRun, runDir, p, fitting));
                // Devices never reached (their current driver could not be backed up): say why.
                var reached = new HashSet<string>(run.Installs.SelectMany(i => i.DeviceIds), StringComparer.OrdinalIgnoreCase);
                foreach (var d in toRun)
                    if (!reached.Contains(d.Device.Id)) byDevice[d.Device.Id].SetStatus("skipped: no backup", "danger");
                StopWait();
                changingDrivers = false;
                string summary = run.Installs.Count + " driver package(s) handled, " + run.Failed + " failed"
                                 + (dropped > 0 ? ", " + dropped + " device(s) left out after the download" : "")
                                 + (run.RestartNeeded ? ", restart needed" : "") + ".";
                Log(summary + " Undo with \"Undo last run\".");
                ConfirmWindow.Tell(this, run.Failed == 0 ? "Done" : "Done, with failures",
                    summary + (run.RestartNeeded ? " Restart Windows to finish." : "")
                    + "\n\nThe log shows each result. W11DI now scans the devices again.");
            }
            catch (Exception ex)
            {
                StopWait();
                changingDrivers = false;
                Log("Install run stopped: " + ex.Message);
                ConfirmWindow.Tell(this, "The install run stopped", ex.Message + "\n\nThe run folder has what was done so far: " + runDir);
            }
        }

        /// <summary>For a driver that W11DI could not unpack. No backup and no undo, so it asks first.</summary>
        private async void RunMakers_Click(object sender, RoutedEventArgs e)
        {
            if (busy) return;
            var row = (RowViewModel)LstRows.SelectedItem;
            var entry = row.Choice.Chosen.Entry;
            if (!PnpUtilStore.IsElevated()) return;
            if (!ConfirmWindow.Ask(this, "W11DI - the maker's installer", "Run the maker's installer?",
                    "W11DI downloads " + entry.Online.Title + " from " + entry.Online.Source + " again, checks it and starts it. The installer decides itself what it changes."
                    + "\n\nW11DI makes no backup for it, and \"Undo last run\" cannot undo it. Make a restore point first.", null, "Run it")) return;
            cancel = new CancellationTokenSource();
            var ct = cancel.Token;
            SetBusy(true, null);
            StartWait("Downloading: " + entry.Online.Title, true);
            try
            {
                using (AdminFolder.TakeTurn())
                using (var fetcher = new PackageFetcher(SevenZip.Find(null), packs))
                {
                    int code = await Task.Run(() => fetcher.RunMakersInstaller(entry.Online, text => Dispatcher.BeginInvoke(new Action(() =>
                    {
                        changingDrivers = true;
                        StartWait(entry.Online.Title + ": " + text, false);
                        row.SetStatus(text, "accent");
                    })), Progress(row.SetStatus), ct));
                    bool ok = PnpExit.Succeeded(code);
                    row.SetStatus("the maker's installer ended" + (ok ? "" : " (exit " + code + ")"), ok ? "ok" : "danger");
                    Log("The maker's installer ended with exit code " + code + ": " + entry.Online.Title + ". Press \"Scan again\" to see the devices as they are now.");
                }
            }
            catch (Exception ex)
            {
                bool cancelled = ct.IsCancellationRequested;
                row.SetStatus(cancelled ? "" : "not installed: " + ex.GetBaseException().Message, cancelled ? "" : "danger");
                Log(cancelled ? "The maker's installer was cancelled before it started." : "The maker's installer did not run: " + ex.GetBaseException().Message);
            }
            finally
            {
                changingDrivers = false;
                StopWait();
                SetBusy(false, null);
            }
        }

        private static string StatusText(InstallItem item)
        {
            switch (item.Result)
            {
                case "installed": return "installed";
                case "restart": return "installed, restart needed";
                case "added-not-used": return "added, but no device changed";
                default: return "failed (exit " + item.ExitCode + ")";
            }
        }

        private static string StatusKind(InstallItem item)
        {
            return item.Result == "failed" ? "danger" : item.Result == "added-not-used" ? "warn" : "ok";
        }

        private static string Describe(Candidate c)
        {
            if (c == null) return "-";
            return c.Entry.Provider + " " + c.Entry.Version + RowViewModel.Date(c.Entry.Date) + "  " + c.Entry.Pack + "\\" + c.Entry.InfPath;
        }

        // ---------- undo ----------

        private async void Undo_Click(object sender, RoutedEventArgs e)
        {
            if (!PnpUtilStore.IsElevated()) return;
            string runDir;
            RunLog run;
            try
            {
                runDir = Installer.LastRun(Installer.DefaultRunsDir);
                run = runDir == null ? null : Installer.Load(runDir);
            }
            catch (Exception ex)
            {
                ConfirmWindow.Tell(this, "W11DI cannot undo the newest run", ex.Message);
                return;
            }
            if (run == null)
            {
                ConfirmWindow.Tell(this, "Nothing to undo", "No install run was found in " + Installer.DefaultRunsDir + " that changed a driver and has not been undone.");
                return;
            }
            string list = string.Join("\n", run.Installs.Select(i => i.Result.PadRight(15) + i.Pack + "\\" + i.Inf
                                                                     + "\n    " + string.Join(", ", i.DeviceNames)));
            int backups = run.Backups.Count(b => b.Ok);
            int changed = run.Installs.SelectMany(i => i.Devices ?? new List<DeviceChange>()).Where(c => c.Changed)
                             .Select(c => c.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            bool ok = ConfirmWindow.Ask(this, "W11DI - undo", "Undo the run of " + run.Started + "?",
                "W11DI removes the " + run.Installs.Sum(i => i.NewPublishedNames.Count) + " driver package(s) that the run added, and adds the "
                + backups + " backed-up driver package(s) again. Then it checks the " + changed + " device(s) that changed from one driver to "
                + "another. Where Windows kept the new driver, W11DI puts the old one back by force. A device that got another driver "
                + "after this run keeps that one."
                + "\n\nA device that had no driver before the run can be without a driver again. W11DI can undo each run one time only, "
                + "also when a step fails.",
                list, "Undo it");
            if (!ok) return;
            Log("Undoing run " + runDir);
            SetBusy(true, null);
            changingDrivers = true;
            try
            {
                using var turn = AdminFolder.TakeTurn();
                var done = await Task.Run(() => new Installer(new PnpUtilStore(), null, line => Dispatcher.Invoke(() => Log("  " + line))).Undo(runDir));
                int problems = done.UndoNotes.Count(n => n.StartsWith("could not", StringComparison.Ordinal));
                changingDrivers = false;
                Log(problems == 0 ? "Undone." : "Undone with " + problems + " problem(s); see run.json.");
                ConfirmWindow.Tell(this, problems == 0 ? "Undone" : "Undone, with problems",
                    (problems == 0 ? "The run is undone." : problems + " step(s) did not work; the log and run.json say which.")
                    + (done.RestartNeeded ? " Restart Windows to finish." : " A restart may be needed.") + " Press \"Scan again\" to see the devices as they are now.");
            }
            catch (Exception ex)
            {
                changingDrivers = false;
                Log("Undo stopped: " + ex.Message);
                ConfirmWindow.Tell(this, "Undo stopped", ex.Message);
            }
            finally
            {
                SetBusy(false, null);
            }
        }

        // ---------- log, snapshot ----------

        private void Log(string line)
        {
            TxtLog.AppendText(DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "  " + line + Environment.NewLine);
            TxtLog.ScrollToEnd();
        }

        /// <summary>-Snapshot: selects the first row, draws the window into a PNG and closes. Changes nothing.</summary>
        private void SaveSnapshotAndClose()
        {
            if (LstRows.Items.Count > 0) LstRows.SelectedIndex = 0;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    var el = (FrameworkElement)Content;
                    var dpi = VisualTreeHelper.GetDpi(this);
                    var bmp = new RenderTargetBitmap((int)(ActualWidth * dpi.DpiScaleX), (int)(ActualHeight * dpi.DpiScaleY),
                                                     dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                    var vis = new DrawingVisual();
                    using (var dc = vis.RenderOpen())
                    {
                        dc.DrawRectangle(Background, null, new Rect(0, 0, ActualWidth, ActualHeight));
                        dc.DrawRectangle(new VisualBrush(el), null, new Rect(0, 0, ActualWidth, ActualHeight));
                    }
                    bmp.Render(vis);
                    var enc = new PngBitmapEncoder();
                    enc.Frames.Add(BitmapFrame.Create(bmp));
                    using (var fs = File.Create(snapshotFile)) enc.Save(fs);
                }
                finally
                {
                    Close();
                }
            }), DispatcherPriority.ApplicationIdle);
        }
    }

    /// <summary>The window's one remembered setting: the last pack folder. Per user, in LocalAppData.</summary>
    internal static class GuiSettings
    {
        private static string File_
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "W11DI", "gui-packs.txt"); }
        }

        public static string LoadPacks()
        {
            try { return File.Exists(File_) ? File.ReadAllText(File_).Trim() : null; }
            catch (Exception) { return null; }
        }

        public static void SavePacks(string dir)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(File_));
                File.WriteAllText(File_, dir ?? "");
            }
            catch (Exception) { }
        }
    }
}
