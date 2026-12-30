# W11DI - Windows 11 driver installer

W11DI finds and installs drivers for Windows 11 from the driver packs of Snappy Driver Installer (SDI and SDIO), and online
from Microsoft, NVIDIA and the maker of the PC. It is careful: it picks only drivers that match the device exactly, and it
does not replace a working driver of a core device.
It has a window (`W11DI-Gui.exe`) and a console program (`W11DI.exe`).

It does not run SDI or SDIO. It installs through `pnputil`, the driver tool in Windows.

W11DI is made by one person. It is not made, approved or supported by Microsoft, NVIDIA, Dell, HP, Lenovo or the makers of SDI
and SDIO. It comes with no warranty.

## Status (30 December 2026)

**Pre-release.** Use it only on a PC that you can install again.

- **Tested with real drivers:** install and undo on one PC (29 November), and install, undo and the online lookup in a
  Windows 11 virtual machine (27 December).
- **Not tested with real drivers:** the changes of 30 December. They changed which drivers W11DI ticks, how it installs and
  undoes, and how it checks downloads. Only the automatic tests ran on them.
- **Never tested:** NVIDIA's own driver, and an online lookup on a Dell or HP PC.

## Download

There is no release yet. Build the program on a Windows PC: see [docs/DEVELOPING.md](docs/DEVELOPING.md#publish).
The build puts the programs in the folder `dist`. Keep all the files of that folder together.

## What it can do

- Fill in missing drivers, and upgrade drivers of devices that are not core devices.
- Look for drivers online, when you press **Look online** in the window.
- Show each device with its driver, the drivers that W11DI found, and the reason for each choice.
- Do a dry run, which installs nothing.
- Save a copy of the third-party drivers in use before it installs, and undo an install run.
- Run without a window and write a report (JSON), for scripts and for [W11PPI](https://github.com/Erlbon/w11ppi) (the program that sets up a new PC).

## What you need

- Windows 11, 64-bit. .NET Framework 4.8 is a part of it.
- A folder with SDI or SDIO driver packs (`.7z` files), or an internet connection. The console program uses only packs.
- 7-Zip (`7z.exe`), to unpack the drivers. The `dist` folder has a copy. W11DI also finds an installed 7-Zip or NanaZip.
- Administrator rights to install and to undo.

## Before you install

> [!WARNING]
> Do a dry run and read the list before you install. A wrong driver on a USB, storage or chipset device can stop a USB
> port, or stop the PC from starting.
>
> - Make a restore point or a full backup of the PC first. W11DI does not make one.
> - W11DI saves a copy of the third-party drivers in use. It does not copy Windows' own drivers, settings or files.
> - Undo works only while Windows starts and you can use the PC. If a USB controller stops, a USB keyboard and mouse
>   can stop too.
>
> Read [Undo an install run](docs/undo.md) first. It also tells what to do when Windows does not start.

Windows puts a driver package on every device that it fits, not only on the device that you ticked. So one tick can change
more than one device.

## First steps: the window

1. Start `W11DI-Gui.exe`, and let it run as administrator.
2. Press **Change...** and pick any `.7z` pack in your pack folder. W11DI remembers the folder.
3. Press **Build index** if the window says that there is no index. This took about 12 minutes for 24 packs.
4. Select a device to see its driver now, the reason, and the drivers to choose from.
5. Check the ticks. Remove the tick from each device that you do not want to change.
6. Read [the warning](#before-you-install), then press **Install**.
7. If a question comes, read its list of devices. Then press **Install** or **Cancel**.
8. Restart Windows if W11DI tells you to.

The question in step 7 comes only when the run changes a core device, or a device that you did not tick. If not, the
install starts immediately.

**Undo last run...** undoes the newest run that changed a driver. It first shows what it removes, and asks.

The window does not close while W11DI changes drivers. Only one W11DI at a time can change drivers.

## Look online

**Look online** works with a pack folder and without one. It asks:

- Windows Update and the Microsoft Update Catalogue
- NVIDIA, for its graphics cards
- the maker of the PC: Dell, HP or Lenovo

W11DI sends nothing before you press the button. Then the hardware IDs of your devices go to Microsoft and NVIDIA, and the
model of the PC goes to its maker. A lookup can take 5 minutes or more, because Microsoft limits the searches. **Stop** keeps
what W11DI found until then.

Each driver has a label with its source. The driver of the PC maker is picked first, then NVIDIA's for its own cards, then
the best of the others. If the maker's newest driver is installed, a newer one from another source is listed but not ticked.

W11DI downloads a driver only when you press **Install**, and only for the ticked devices. It checks each file and reads the
driver in it. A program must be signed by the company that lists it: Dell, HP, Lenovo or NVIDIA. If the driver is not made for Windows 10 or 11, or does not fit the device, W11DI does not install it, and the
row tells why. For drivers from the PC maker and from Microsoft, their own lists decide if a driver is made for Windows 10
or 11. The downloads are deleted after the run.

> [!WARNING]
> If W11DI cannot unpack a driver, you can press **Run the maker's installer...**. W11DI makes no backup for it and cannot
> undo it. Make a restore point first.

If the maker has a newer BIOS, a line above the list says so. W11DI does not download or install a BIOS.

## First steps: the console

Use an administrator prompt for `-Headless` and `-Undo`. First build the index, then do a dry run:

```powershell
.\W11DI.exe -Packs D:\Drivers -Index
.\W11DI.exe -Packs D:\Drivers -DryRun -Report C:\Temp\w11di.json
```

> [!WARNING]
> Read the dry run before you use `-Headless`. It installs all the ticked drivers and asks no question. The risks are in
> [Before you install](#before-you-install).

```powershell
.\W11DI.exe -Packs D:\Drivers -Headless -Report C:\Temp\w11di.json
```

> [!WARNING]
> Read [Undo an install run](docs/undo.md) before you use `-Undo`. It starts immediately and asks no question. If you run
> it again, it undoes the run before that one.

```powershell
.\W11DI.exe -Undo
```

`-Undo` has no dry run: W11DI refuses `-Undo` together with `-DryRun`. It also refuses a switch that needs a value and has
none, such as `-Device` with an empty variable.

`-StopAfter <minutes>` makes a `-Headless` run start no other driver package after that time. It never stops in the middle of
a package. Do not stop W11DI from outside while it installs.

`.\W11DI.exe -Help` lists all the switches. `-Report` replaces the file if it exists.

| Exit code | Meaning |
|---|---|
| 0 | Done. Read the output: W11DI can also have held back or skipped a driver. |
| 1 | Some drivers failed or were not reached before `-StopAfter`, or some undo steps failed. A restart can also be needed. |
| 2 | W11DI could not run. |
| 3010 | Done, and a restart is needed. |

## How it picks drivers

- **Missing driver:** ticked when the match is exact and the driver is made for Windows 10 or 11. Weaker matches are listed,
  but not ticked. Exact means that the driver names this maker's device, not only a general type of device.
- **Upgrade:** ticked on the same terms, but only for a device that is not a core device. `-Mode Missing`, or **Missing
  drivers only (never tick upgrades)** in the window, turns this off.
- **Core device with a working driver:** never ticked. A newer driver is listed with a warning.
- **Core device without a driver:** ticked like other missing drivers, also with `-Headless`.
- **Driver without a catalog file (unsigned):** hidden. W11DI checks only that the file is there. Windows checks the
  signature when it installs.

Core devices are USB and USB-C, storage controllers (also SD and eMMC), disks, volumes, chipset and system devices, firmware,
processors, security devices (TPM), batteries, keyboards, mice, touchpads and other input devices (HID). Windows often gives
a device without a driver no class. Then the class of the new driver decides.

With `-Headless`, W11DI also holds back a driver package that fits a core device outside the run, also when it fits only by a
general type of device.

With `-Device <device ID>`, W11DI ticks at most that one device. The same driver package can also change other devices. W11DI backs
these up too, and holds the package back when one of them is a core device.

## Help and contact

Questions, bugs and ideas: [open an issue](https://github.com/Erlbon/W11DI/issues).
For a security problem, read the [security page](https://github.com/Erlbon/.github/blob/main/SECURITY.md).

To build, test or change W11DI, read [docs/DEVELOPING.md](docs/DEVELOPING.md).

## Licence

W11DI is free software under the [GNU GPL, version 3](LICENSE). 7-Zip has its own licence, which is in the `dist` folder.
The online lookup has code from [DDD](https://github.com/Taoism/DDD), under the [MIT licence](THIRD-PARTY-NOTICES.txt).
