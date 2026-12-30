# Developing W11DI

Developer notes: build, test, publish and design. For the use of the program, read the [README](../README.md).

## Build and test

C# on .NET Framework 4.8 (built into every Windows 11), built with the .NET SDK:

```powershell
dotnet build -c Release
dotnet test
```

`src\W11DI` is the engine and the console program. `src\W11DI.Gui` is the window (WPF), which uses `W11DI.exe` as its engine.
The build puts the programs in `bin\Release\net48` below each project.

The hooks are off by default. Turn them on with `git config core.hooksPath .githooks`:

- pre-commit: no control characters, `.ps1` files parse and are ASCII only, and the solution builds.
- pre-push: the tests pass.

## Publish

You need Windows, the .NET SDK and 7-Zip.

```powershell
.\tools\Publish.ps1                                      # -> dist\
.\tools\Publish.ps1 -Target <W11PPI folder>\Deploy\W11DI # straight into W11PPI, which puts it on the stick
```

The folder gets `W11DI.exe`, `W11DI-Gui.exe`, their `.config` files, `7z.exe`, `7z.dll` and the licence texts. The script
replaces files with the same names. `-SevenZipDir <folder>` tells where 7-Zip is.

## W11PPI

W11PPI runs this in its first driver stage:

```powershell
W11DI.exe -Packs <SDI folder>\drivers -Index -Headless -Mode Default -Report C:\Deploy\work\w11di-report.json
```

It uses the exit code, so do not change these switches, the exit codes or the fields of the report. `Publish.ps1` starts
`W11DI.exe -Help` as a test.

A caller with a time limit must give `-StopAfter <minutes>`, well below its own limit. If it kills W11DI, it can stop Windows
in the middle of a driver.

Build the index on the computer that makes the stick. The index is the folder `W11DI-index` next to the packs, with one
`.tsv` file for each pack. W11DI matches it to a pack by the size and a hash of the first and last megabyte. So a copy on a
stick, with other file times, still counts as indexed. `-Force` indexes unchanged packs again.

## Look at the window without a change

`-Packs` starts the window on a folder that it does not remember. `-Snapshot` scans, saves a picture of the window (it
replaces the file) and quits:

```powershell
W11DI-Gui.exe [-Packs <folder>] [-Theme light|dark]
W11DI-Gui.exe -Packs <folder> -Theme dark -Snapshot C:\Temp\shot.png
W11DI-Gui.exe -Online -Snapshot C:\Temp\shot.png   # presses "Look online" first; it downloads no driver
```

With `-Snapshot` the window stays outside the screen.

The window asks for administrator rights at start. To start it without them, set `__COMPAT_LAYER` to `RunAsInvoker`. The scan
works, but **Install** and **Undo last run...** are off:

```powershell
$env:__COMPAT_LAYER = 'RunAsInvoker'; .\W11DI-Gui.exe
```

At the first start the window looks for packs in a `drivers` folder next to the exe, and then in the folder of the exe.

## Why W11DI exists

SDI and SDIO pick by the newest version or date, also on loose matches and drivers never made for Windows 10/11. On one laptop
that put an old vendor driver on the USB3 controller, and the port stopped working.

## Design rules

- **Matching.** For each manufacturer line of an INF, W11DI uses only the most specific target section that applies to this
  Windows, as Windows does. "Made for Windows 10/11" means an `NTamd64.10.0` section or later.
- **Loose matches.** W11DI never offers a working device a driver that matches only a generic ID.
- **Unpacking.** Only the folder of each chosen driver is unpacked. W11DI adds it with `pnputil /add-driver /install`, and makes
  the backup with `pnputil /export-driver`.
- **Side effects.** Windows puts a package on every device it fits, not only the ticked one. So a run also backs up and
  records the devices that a package fits by an exact ID, the devices without a driver, and core devices that it fits by any ID.
- **Live drivers.** The driver before and after comes from the device tree, not from WMI, which can lag.
- **Undo.** The steps are in [undo.md](undo.md). Where Windows kept the new driver, undo forces the old one back by hardware ID.
- **What a run added.** W11DI writes the names in the driver store and a hash of the package's INFs to `run.json` before it
  starts `pnputil`. A new name counts as the run's own only if its INF has one of these hashes. Windows copies an INF
  unchanged.
- **The folder `C:\ProgramData\W11DI`.** Undo believes the run records, and W11DI starts programs from the downloads. So
  `AdminFolder` gives only administrators the right to write there, and refuses files that another user made.
- **Reasons.** Every suggestion says why.
- **Online finds.** Each source gives index rows (`DriverEntry` with `Online` set), so the same rules pick from packs and
  online finds. A list only promises: after the download, W11DI reads the INF in the file and judges that one.
- **Drivers from PC makers and Microsoft.** Many of their INFs say only `NTamd64`, also Intel's chipset INFs in the Update
  Catalogue. The list that names the Windows version counts as "made for Windows 10/11" instead. Lenovo and HP have a list for
  each Windows version. Dell has one list for all, down to Windows 7, so W11DI reads the Windows versions of each package. In
  the catalogue it reads the products and the architecture.
- **Downloads.** They go to `C:\ProgramData\W11DI\downloads`, in a folder that only administrators can use, because W11DI
  starts Lenovo's packages there to unpack them. The checksum (when the source publishes one; Lenovo's must
  have one) and the signature of a program are checked first. The company in the signature must be the source. Only a file
  with the content of a cabinet needs no signature, because Windows cannot start it. W11DI asks if the certificate was
  withdrawn; no answer counts as "no". Dell, HP and NVIDIA packages are unpacked with 7-Zip, and are not
  started.
- **Update Catalogue.** It has no interface for programs, so W11DI reads its web pages. If Microsoft changes them,
  `MicrosoftSource.cs` must follow. It also refuses quick searches, so a lookup of many devices has long pauses.
- **NVIDIA versions.** NVIDIA's 621.24 is 32.0.16.2124 in Windows. W11DI works out the start of the number from the installed
  driver.

The lookup in `src\W11DI\Online` is ported from [DDD](https://github.com/Taoism/DDD) (MIT, commit ba9ae57).

The side effects, and the devices that kept the new driver after an undo, were found in a live test on 2026-11-29.

## Decisions

From 2026-11-28:

- The program is called W11DI, and it is written in C# on .NET Framework 4.8.
- It reads any folder of 7z driver packs. It downloads nothing (since 2026-12-27 this holds only for the console program).
- It installs missing drivers, and upgrades for devices that are not core devices.
- For a core device with a working driver it only warns. A headless run also holds back a package that would change a core
  device outside the run.
- Each run saves the old drivers (export), and the last run can be undone.
- The console program works with switches, a JSON report and exit codes.
- The index is stored next to the packs.
- The engine and the dry run came first, and the window second.
- The window is a second exe beside `W11DI.exe`, and it always asks for administrator rights.
- The window shows first the devices with a suggestion or a warning. The other devices are one click away.
- **Install** asks one time for all the core devices together. Rows and the log show the progress.
- **Build index** is a button with progress, and the window remembers the last pack folder.

From 2026-12-27, for the online lookup in the window:

- **Look online** is a button in the top row. Its finds join the one list, with a label for the source.
- It asks Windows Update, the Update Catalogue, NVIDIA, and Dell, HP or Lenovo.
- Installer programs are unpacked, and W11DI installs the driver in them. Only a file that it cannot unpack gets the button
  **Run the maker's installer...**, with a warning. It is never ticked.
- Drivers are downloaded when **Install** is pressed, and only the ticked ones.
- The PC maker's driver is picked first, then NVIDIA's, then the best of the others.
- A newer BIOS is shown as information only.
- The downloads are deleted when the run is done.
- The headless run stays offline.
