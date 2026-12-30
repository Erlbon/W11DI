# Undo an install run

W11DI keeps a record of each install run, and a copy of the third-party drivers that the devices used before. With these, it
can put the old drivers back. This page tells what it saves, how to undo, and what undo cannot do.

## What W11DI saves

Each run has its own folder, `C:\ProgramData\W11DI\runs\<time>`:

- `run.json`: the packages that the run installed, and the driver of each device before and after.
- `backup`: a copy of each third-party driver package that these devices used before the run.

W11DI makes these copies before it installs the first driver. If it cannot copy a driver, it skips each package that would
change a device with that driver.

W11DI does **not** save:

- Windows' own drivers. Windows keeps them itself.
- Settings, files, or programs that came with a driver.
- What a maker's own installer changed (**Run the maker's installer...**). Undo does not cover that at all.
- The whole PC. It makes no restore point and no disk image.
- The driver of a device that is not a core device, and that a package fits only by a general type (a generic ID). W11DI does
  not list such a device.

Only administrators can change these folders. W11DI does not undo a run from `C:\ProgramData\W11DI\runs` if a file in it
belongs to another user.

W11DI never deletes the run folders. If you delete a run folder, you cannot undo that run.

## Undo the newest run

> [!WARNING]
> Save your work and close your programs first. Undo changes drivers again, so the screen, the network or a USB device can
> stop for a moment. W11DI can undo each run one time only, also when a step fails.

- **In the window:** press **Undo last run...**, read the list, and press **Undo it**.
- **In an administrator prompt:** run `.\W11DI.exe -Undo`. It asks no question.

Then restart Windows, also if W11DI does not ask for it. After the restart, look at the devices in Device Manager.

Each undo takes the newest run that changed a driver and is not undone yet. If you undo again, W11DI undoes the run before that one. To choose a
run, use `-Run <run folder>`. If the install run had `-RunsDir <folder>`, give `-Undo` the same `-RunsDir`. The window looks
only in `C:\ProgramData\W11DI\runs`.

## What undo does

1. It removes the driver packages that the run added, the newest first. It leaves a package that another program, such as
   Windows Update, added at the same time.
2. It adds the saved driver packages again.
3. It tells Windows to look for changed devices.
4. It checks each device that changed from one driver to another. If Windows kept the new driver, it puts the old one back
   by force. If the device got another driver after the run, for example from Windows Update, it keeps that one.
5. It says which devices did not go back. The list is also in `run.json`, under `UndoNotes`.

## When undo does not help

- **Windows does not start.** See [the next section](#if-windows-does-not-start).
- **You cannot use the PC**, for example because the USB keyboard and mouse stopped. Try another USB port, a built-in or PS/2
  keyboard, or Remote Desktop if it was on before.
- **The PC stopped during an install.** `run.json` has the package as `started`. Undo looks in Windows for what it added, and
  removes that. Check the devices of this package in Device Manager afterwards.
- **The record is damaged.** W11DI says which `run.json` it cannot read, and does nothing. It does not take an older run
  instead. Put the drivers back by hand, as below. To undo an older run after that, use `-Run <run folder>`.
- **The device had no driver before.** Undo removes the package that the run added, so the device can be without a driver
  again. If the package was in Windows before the run, undo leaves it, and the device keeps the new driver.
- **The driver changed only after a restart.** W11DI records the driver directly after the install. It can miss such a
  device in its check.
- **A step failed.** W11DI marks the run as undone all the same. Put the driver back by hand, as below.

To put one driver back by hand while Windows works:

1. Open Device Manager.
2. Right-click the device and choose **Update driver**.
3. Choose **Browse my computer for drivers**.
4. Choose the run's `backup` folder. Make sure that **Include subfolders** is ticked.

If Windows says that the best driver is already installed, open the properties of the device. On the **Driver** tab, press
**Roll Back Driver**.

## If Windows does not start

W11DI cannot run outside Windows, so `-Undo` cannot help until Windows starts. We did not test the steps below with W11DI.
Have the BitLocker recovery key ready if the disk is encrypted.

1. Start the Windows recovery menu. It comes by itself after some failed starts, or from a Windows 11 USB stick.
2. Choose **Troubleshoot**, then **Advanced options**.
3. Choose **System Restore** if you made a restore point before the run. Otherwise continue.
4. Choose **Startup Settings**, then **Restart**, and start in Safe Mode.
5. If Safe Mode starts, sign in and run `W11DI.exe -Undo` in an administrator prompt.

If Safe Mode does not start, choose **Command Prompt** in **Advanced options**. The drive letter of Windows can be different
there. These commands use `C:`. Read which packages the run added, under `NewPublishedNames`. If a package has the result
`started`, its new names are missing there: they are the ones that `dism` lists and `StoreBefore` does not.

```bat
dir C:\ProgramData\W11DI\runs
type C:\ProgramData\W11DI\runs\<time>\run.json
dism /Image:C:\ /Get-Drivers
```

> [!WARNING]
> Remove only a package that the run added. If you remove another driver that the PC needs to start, Windows cannot start at
> all. The command asks no question.

```bat
dism /Image:C:\ /Remove-Driver /Driver:oem50.inf
```

Use the name from `run.json` in place of `oem50.inf`. Then restart the PC. If Windows still does not start, use your backup
of the PC.
