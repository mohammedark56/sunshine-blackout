# SunshineBlackout

Turns your PC's screens off while you're connected to it from somewhere else, so nobody near the PC can watch what you do. You keep seeing the desktop as normal.

It works with:

- **Moonlight**, streaming from [Sunshine](https://github.com/LizardByte/Sunshine)
- **Chrome Remote Desktop**

![Preview: the PC's screens go black while the phone still shows the desktop](docs/preview.gif)

**Watch the 48-second explainer** (no sound)


https://github.com/user-attachments/assets/5313aaf3-240f-41fa-b340-38956ae0b784


## What happens

| When | What you see at the PC |
|---|---|
| You connect | A black cover appears on every screen within about a second |
| About 5 seconds later | The monitors switch off, which also hides notifications, taskbar previews and the mouse pointer |
| You disconnect | The monitors come back on, which can take about 10 seconds |

If you need the screens back while you're still connected, press your own shortcut. Press it again to turn them off.

## Install

You need 64-bit Windows with .NET Framework 4, which Windows 10 and 11 already include. You don't need admin rights.

1. Download this repository (**Code > Download ZIP**) and unzip it to a folder you'll keep.
2. Open PowerShell in that folder and run:

```powershell
powershell -ExecutionPolicy Bypass -File .\setup.ps1
```

This builds the program with the C# compiler that comes with Windows and asks you to press the shortcut you want to use. Then it starts the program and adds it to your Startup folder, so it runs each time you sign in.

## Your shortcut

There is no built-in shortcut, because one that everybody could look up here would let anyone at your PC bring the screens back. Choose your own and keep it to yourself.

To change it at any time, run this and press the new keys. It works straight away, with no restart:

```powershell
.\SunshineBlackout.exe --set-shortcut
```

Use at least two of Ctrl, Alt and Shift with a letter, a number or F1 to F11. It's saved as plain text in `shortcut.txt` next to the program and is never sent anywhere. If you forget it, open that file or choose a new one.

## Remove

```powershell
powershell -ExecutionPolicy Bypass -File .\setup.ps1 -Remove
```

Then delete the folder.

## Good to know

- **The PC isn't locked.** Its keyboard and mouse still work, and your desktop is visible again after you disconnect. Press **Win+L** before you disconnect if other people can reach it.
- **It starts when you sign in.** After a restart, the screens stay visible until then.
- **Notifications can show for the first few seconds,** until the monitors have switched off.
- **Your monitors need DDC/CI,** a setting in many monitor menus that lets Windows control them. Without it you still get the black covers, but notifications can show on top of them.

## If the screens stay off

Press the monitor's power button, or run:

```powershell
.\SunshineBlackout.exe --wake
```

`blackout.log`, next to the program, shows when it saw a connection and what it did.

## How it works

- **Finding a connection.** Sunshine opens UDP ports 47998 and 48000 only while a client is streaming. Chrome Remote Desktop runs `remoting_desktop.exe` only while someone is connected. The program checks for both twice a second.
- **Hiding the picture.** Each screen gets a black window that Windows leaves out of screen capture (`WDA_EXCLUDEFROMCAPTURE`). If Windows refuses that setting, the cover isn't shown, so you never lose your own view.
- **Hiding everything else.** Windows draws notifications and the Start menu above normal windows. So the program also sends each monitor the DDC/CI power-off command. Windows normally still counts the monitor as connected, so the capture and HDMI sound keep working. If a monitor does drop out, the covers are placed again on the screens that are left.
- **Recovering.** If the program stops while the monitors are off, it switches them back on the next time it starts.
- **Virtual screens.** If you use [Virtual Display Driver](https://github.com/VirtualDrivers/Virtual-Display-Driver) to connect with no monitor attached, the program turns that virtual screen off whenever a real monitor is active.

## Files

| File | What it is |
|---|---|
| `SunshineBlackout.cs` | The whole program |
| `build.ps1` | Builds `SunshineBlackout.exe` |
| `setup.ps1` | Installs or removes it for the current user |
| `docs/explainer-source.html` | Source of the video; open it in a browser to play it |

Tested on Windows 11 with two monitors. This project is not affiliated with Sunshine, Moonlight or Google.
