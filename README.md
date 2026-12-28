# Remote Blackout

A privacy screen for remote access on Windows. It turns your PC's screens off while you're connected to it from somewhere else, so nobody near the PC can watch what you do. You keep seeing the desktop as normal.

![Preview: the PC's screens go black while the phone still shows the desktop](docs/preview.gif)

**Watch the 54-second explainer** (no sound)

https://github.com/user-attachments/assets/2126f3ff-2454-4860-8a0f-413c2d3314c4

## Works with

You tick the apps you want in the settings window.

| App | When the screens go black |
|---|---|
| Chrome Remote Desktop | Whenever you connect |
| Moonlight, streaming from [Sunshine](https://github.com/LizardByte/Sunshine) | Whenever you connect |
| AnyDesk (new) | Only for unattended access, with a password or a saved login. When someone at the PC presses Accept, the screens stay on. |
| TeamViewer (new) | Whenever you connect |
| RustDesk (new) | Whenever you connect |

**The new ones are not tested with a real connection yet,** so they start unticked. If you try one, please open an issue and say how it went. If the screens ever stay black, your shortcut brings them back while the program thinks you're connected.

Windows' own Remote Desktop doesn't need this: it already locks the PC's screen while you're connected.

## What happens

| When | What you see at the PC |
|---|---|
| You connect | A black cover appears on every screen within about a second |
| About 5 seconds later | The monitors switch off, which also hides notifications, taskbar previews and the mouse pointer |
| You disconnect | The monitors come back on, which can take about 10 seconds. If you ticked the lock option, Windows is locked first. |

If you need the screens back while you're still connected, press your own shortcut. Press it again to turn them off.

## Install

You need 64-bit Windows with .NET Framework 4, which Windows 10 and 11 already include. You don't need admin rights.

1. Download this repository (**Code > Download ZIP**) and unzip it to a folder you'll keep.
2. Open PowerShell in that folder and run:

```powershell
powershell -ExecutionPolicy Bypass -File .\setup.ps1
```

This builds the program with the C# compiler that comes with Windows and opens the settings window. When you click Save, the program starts, and from then on it runs each time you sign in.

## Settings

Open **Remote Blackout settings** from the Start menu at any time. Changes work straight away.

- **Apps:** tick the ones that should turn the screens black.
- **Lock Windows when you disconnect:** the PC then asks for your PIN or password.
- **Your shortcut:** use at least two of Ctrl, Alt and Shift with a letter, a number or F1 to F11.

There is no built-in shortcut, because one that everybody could look up here would let anyone at your PC bring the screens back. Keep yours to yourself. It's saved as plain text in `settings.txt` next to the program and is never sent anywhere.

## Remove

```powershell
powershell -ExecutionPolicy Bypass -File .\setup.ps1 -Remove
```

Then delete the folder.

## Good to know

- **The PC isn't locked while you're connected.** Its keyboard and mouse still work, even though the screens are off.
- **It starts when you sign in.** After a restart, the screens stay visible until then.
- **Notifications can show for the first few seconds,** until the monitors have switched off.
- **Your monitors need DDC/CI,** a setting in many monitor menus that lets Windows control them. Without it you still get the black covers, but notifications can show on top of them.

## If the screens stay off

Press the monitor's power button, or run:

```powershell
.\RemoteBlackout.exe --wake
```

`blackout.log`, next to the program, shows when it saw a connection and what it did.

## How it works

- **Finding a connection.** The program checks twice a second:
  - Sunshine opens UDP ports 47998 and 48000 only while a client is streaming.
  - Chrome Remote Desktop runs `remoting_desktop.exe` only while someone is connected.
  - AnyDesk writes each incoming session, and how it was accepted, to its own log files on the PC.
  - TeamViewer starts `TeamViewer_Desktop.exe`, and RustDesk starts a copy of itself with `--cm`, for an incoming connection.
- **Hiding the picture.** Each screen gets a black window that Windows leaves out of screen capture (`WDA_EXCLUDEFROMCAPTURE`). If Windows refuses that setting, the cover isn't shown, so you never lose your own view.
- **Hiding everything else.** Windows draws notifications and the Start menu above normal windows. So the program also sends each monitor the DDC/CI power-off command. Windows normally still counts the monitor as connected, so the capture and HDMI sound keep working. If a monitor does drop out, the covers are placed again on the screens that are left.
- **Recovering.** If the program stops while the monitors are off, it switches them back on the next time it starts.
- **Virtual screens.** If you use [Virtual Display Driver](https://github.com/VirtualDrivers/Virtual-Display-Driver) to connect with no monitor attached, the program turns that virtual screen off whenever a real monitor is active.

## Questions people ask

**How do I make my PC's screen black while I use Chrome Remote Desktop?**
Install Remote Blackout. When you connect, the monitors at the PC go black and then switch off, while you still see the desktop on your phone or laptop.

**How do I turn off the host monitor while streaming with Moonlight and Sunshine?**
The same way. It notices the stream by itself and brings the monitors back when you disconnect.

**Is there a privacy screen, privacy mode or curtain mode for remote access on Windows?**
That's what this is. It hides the screen of the PC you're controlling so people next to it can't see it, and works across several remote apps.

**Does it work with AnyDesk, TeamViewer or RustDesk?**
Support for them is new and not tested with a real connection yet. Tick them in the settings to try them.

**Can it lock the PC when I disconnect?**
Yes, tick "Lock Windows" in the settings.

**Does the remote side go black too?**
No. The black cover is left out of screen capture, so only the monitors at the PC go dark.

**Does it send anything over the internet?**
No. It has no network features. Your settings stay in a text file on your PC.
## Files

| File | What it is |
|---|---|
| `RemoteBlackout.cs` | The whole program |
| `build.ps1` | Builds `RemoteBlackout.exe` |
| `setup.ps1` | Installs or removes it for the current user |
| `llms.txt` | A short summary of the project for AI assistants |
| `docs/explainer-source.html` | Source of the video; open it in a browser to play it |

Tested on Windows 11 with two monitors. This project is not affiliated with AnyDesk, Google, LizardByte, Moonlight, RustDesk or TeamViewer.
