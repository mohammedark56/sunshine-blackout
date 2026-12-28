// Remote Blackout: turns every screen of this PC black while you are connected to it from somewhere else.
//
// - Works with Moonlight (Sunshine), Chrome Remote Desktop, AnyDesk, TeamViewer and RustDesk. The user ticks
//   the ones they want in the settings window: "RemoteBlackout.exe --settings". See RemoteApps for how each
//   one shows that somebody is connected.
// - The black covers are excluded from screen capture, so the remote side still sees the real desktop.
//   If Windows refuses that exclusion, the cover is not shown at all.
// - Windows draws taskbar previews, notifications and Start above any normal window, so each monitor
//   is also switched off with the DDC/CI power command. Windows still sees the display and its HDMI
//   sound output. The covers give instant black and stay as a fallback.
// - Covers let mouse and keyboard through.
// - If the user wants it, Windows is locked when they disconnect, before the screens come back.
// - A keyboard shortcut brings the screens back, or blacks them again, until everyone has disconnected
//   or someone new connects. Each user chooses their own. There is no built-in one, because a shortcut
//   that everybody can look up would let anyone at the PC bring the screens back.
// - The virtual screen (Virtual Display Driver) is for when no real monitor is connected. Whenever a
//   real one is active too, the virtual one is turned off so it is never a hidden extra desktop.
// - "RemoteBlackout.exe --wake" switches the monitors back on if they ever stay off.
//
// Build: build.ps1. Testing only: --test NAME starts a separate copy that leaves Windows unlocked and the
// monitors on, and
// --moonlight 57998,58000 / --chrome / --teamviewer / --rustdesk PROCESS / --anydesk FOLDER replace what it looks for.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

static class Native
{
    public const uint ExcludeFromCapture = 0x11;
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr c);
    [DllImport("user32.dll")] public static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] public static extern bool SetWindowDisplayAffinity(IntPtr h, uint a);
    [DllImport("user32.dll")] public static extern bool GetWindowDisplayAffinity(IntPtr h, out uint a);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hgt, uint flags);
    [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);
    [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool LockWorkStation();
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(IntPtr h, int what, IntPtr buffer, int size, out int needed);

    // Empty when Windows does not let this user see it
    public static string CommandLine(int pid)
    {
        IntPtr h = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (h == IntPtr.Zero) return "";
        IntPtr b = IntPtr.Zero;
        try
        {
            int size;
            NtQueryInformationProcess(h, 60, IntPtr.Zero, 0, out size); // ProcessCommandLineInformation
            if (size <= 0) return "";
            b = Marshal.AllocHGlobal(size);
            if (NtQueryInformationProcess(h, 60, b, size, out size) != 0) return "";
            return Marshal.PtrToStringUni(Marshal.ReadIntPtr(b, IntPtr.Size), (ushort)Marshal.ReadInt16(b) / 2); // UNICODE_STRING
        }
        finally { Marshal.FreeHGlobal(b); CloseHandle(h); }
    }
}

// What is running now, in every Windows session and in this one
class Running
{
    public readonly HashSet<int> All = new HashSet<int>();
    readonly Dictionary<int, string> mine = new Dictionary<int, string>();

    public Running(int session)
    {
        foreach (var p in Process.GetProcesses())
            using (p) { All.Add(p.Id); if (p.SessionId == session) mine[p.Id] = p.ProcessName; }
    }

    public IEnumerable<int> Named(string name)
    {
        return mine.Where(m => m.Value.Equals(name, StringComparison.OrdinalIgnoreCase)).Select(m => m.Key);
    }
}

// One remote app the user can tick, and how to tell that somebody is connected with it right now
class RemoteApp
{
    public readonly string Id, Name, Note;
    readonly Func<Running, bool> connected;
    readonly Stopwatch since = new Stopwatch(); // time since a connection was last seen

    public RemoteApp(string id, string name, string note, Func<Running, bool> connected)
    {
        Id = id; Name = name; Note = note; this.connected = connected;
    }

    // Apps may drop out for a moment during a connection, so wait before saying it has ended
    public bool IsConnected(Running running)
    {
        if (connected(running)) since.Restart();
        return since.IsRunning && since.ElapsedMilliseconds < 3000;
    }

    public void Forget() { since.Reset(); }
}

static class RemoteApps
{
    public static List<RemoteApp> All(Func<string, string, string> option)
    {
        int[] ports = option("moonlight", "47998,48000").Split(',').Select(int.Parse).ToArray();
        string chrome = option("chrome", "remoting_desktop"), viewer = option("teamviewer", "TeamViewer_Desktop"), rust = option("rustdesk", "rustdesk");
        var anydesk = new AnyDeskSessions(option("anydesk", null));
        var commands = new Dictionary<int, string>();
        return new List<RemoteApp>
        {
            // Sunshine opens its video and audio ports only while a client is streaming
            new RemoteApp("Moonlight", "Moonlight (Sunshine)", null, r =>
            {
                var open = new HashSet<int>(IPGlobalProperties.GetIPGlobalProperties().GetActiveUdpListeners().Select(p => p.Port));
                return ports.All(open.Contains);
            }),
            // Chrome starts this process in the user's session when a client connects and ends it afterwards
            new RemoteApp("ChromeRemoteDesktop", "Chrome Remote Desktop", null, r => r.Named(chrome).Any()),
            new RemoteApp("AnyDesk", "AnyDesk, unattended access only (new)", "Not when someone at this PC presses Accept.", anydesk.Connected),
            // TeamViewer starts this process for an incoming connection
            new RemoteApp("TeamViewer", "TeamViewer (new)", null, r => r.Named(viewer).Any()),
            // RustDesk always runs, but starts one more copy with --cm while somebody is connected
            new RemoteApp("RustDesk", "RustDesk (new)", "New apps are not tested with a real connection yet.", r =>
            {
                var now = r.Named(rust).ToList();
                foreach (int gone in commands.Keys.Except(now).ToList()) commands.Remove(gone);
                foreach (int pid in now) if (!commands.ContainsKey(pid)) commands[pid] = Native.CommandLine(pid);
                return now.Any(pid => commands[pid].Contains("--cm"));
            })
        };
    }
}

// AnyDesk has no process that is only there for a connection somebody made without help, so its logs are read:
// - connection_trace.txt gets a line for each incoming session that says how it was accepted: "User" when
//   someone at this PC pressed Accept, "REJECTED", or otherwise unattended, with a password or a saved login.
// - ad.trace lines from an incoming session are marked "back", followed by the id of its process.
class AnyDeskSessions
{
    class Session { public int Pid; public string How; }

    readonly List<LogTail> traces = new List<LogTail>(), logs = new List<LogTail>();
    readonly List<Session> sessions = new List<Session>();
    readonly Stopwatch sinceWaiting = new Stopwatch();
    string waiting; // how a session was accepted, when that is written before the session itself shows up

    public AnyDeskSessions(string testFolder)
    {
        var folders = testFolder != null ? new[] { testFolder }
            : new[] { Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolder.ApplicationData }.Select(f => Path.Combine(Environment.GetFolderPath(f), "AnyDesk"));
        foreach (string f in folders)
        {
            traces.Add(new LogTail(Path.Combine(f, "connection_trace.txt")));
            logs.Add(new LogTail(Path.Combine(f, "ad.trace")));
            logs.Add(new LogTail(Path.Combine(f, "ad_svc.trace")));
        }
    }

    public bool Connected(Running running)
    {
        foreach (string line in logs.SelectMany(l => l.NewLines()))
        {
            // level, date, time, role, process id, thread id, part - text
            var w = line.Split(new[] { ' ' }, 7, StringSplitOptions.RemoveEmptyEntries);
            int pid;
            if (w.Length < 7 || w[3] != "back" || !int.TryParse(w[4], out pid)) continue;
            var known = sessions.LastOrDefault(s => s.Pid == pid);
            if (w[6].Contains("Session stopped")) sessions.Remove(known);
            else if (known == null && w[6].Contains("Incoming session request"))
            {
                sessions.Add(new Session { Pid = pid, How = sinceWaiting.IsRunning && sinceWaiting.ElapsedMilliseconds < 15000 ? waiting : null });
                waiting = null;
            }
        }
        sessions.RemoveAll(s => !running.All.Contains(s.Pid));

        foreach (string line in traces.SelectMany(t => t.NewLines()))
        {
            var w = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries); // Incoming, date, time, how, who
            if (w.Length < 4 || w[0] != "Incoming") continue;
            if (sessions.Count > 0) sessions.Last().How = w[3];
            else { waiting = w[3]; sinceWaiting.Restart(); }
        }
        return sessions.Any(s => s.How != null && s.How != "User" && s.How != "REJECTED");
    }
}

// Reads the lines another program adds to its log file
class LogTail
{
    readonly string path;
    long at = -1;
    string rest = "";

    public LogTail(string path) { this.path = path; }

    public List<string> NewLines()
    {
        var lines = new List<string>();
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists) { at = 0; return lines; }
            if (at < 0) at = Math.Max(0, file.Length - 65536) & ~1; // first time: also what was just written
            if (file.Length < at) { at = 0; rest = ""; } // a new file was started
            if (file.Length == at) return lines;
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                f.Seek(at, SeekOrigin.Begin);
                var b = new byte[Math.Min(f.Length - at, 1 << 20)];
                int n = f.Read(b, 0, b.Length);
                at += n;
                // Some of these files use two bytes for each character
                rest += (n > 1 && Array.IndexOf(b, (byte)0, 0, n) >= 0 ? System.Text.Encoding.Unicode : System.Text.Encoding.UTF8).GetString(b, 0, n);
            }
            var parts = rest.Split('\n');
            rest = parts[parts.Length - 1];
            lines.AddRange(parts.Take(parts.Length - 1).Select(p => p.Trim('\r', '\uFEFF', ' ')));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return lines;
    }
}
// The keyboard shortcut this user chose
class Shortcut
{
    static readonly Keys[] Held = { Keys.Control, Keys.Alt, Keys.Shift };

    readonly Keys keys;
    Shortcut(Keys keys) { this.keys = keys; }

    // Two or more of Ctrl, Alt and Shift with a letter, a number or F1 to F11, so it can never replace
    // something common such as Ctrl+C. Returns null for anything else.
    public static Shortcut From(Keys pressed)
    {
        Keys key = pressed & Keys.KeyCode;
        bool usable = (key >= Keys.A && key <= Keys.Z) || (key >= Keys.D0 && key <= Keys.D9) || (key >= Keys.F1 && key <= Keys.F11);
        return usable && Held.Count(h => (pressed & h) != 0) >= 2 ? new Shortcut(pressed) : null;
    }

    public static Shortcut Parse(string text)
    {
        Keys all = Keys.None;
        foreach (string part in text.Split('+').Select(p => p.Trim()))
        {
            Keys k;
            if (part.Equals("Ctrl", StringComparison.OrdinalIgnoreCase)) k = Keys.Control;
            else if (part.Length == 1 && part[0] >= '0' && part[0] <= '9') k = Keys.D0 + (part[0] - '0');
            else if (!Enum.TryParse(part, true, out k)) return null;
            if ((k & Keys.KeyCode) != 0 && (all & Keys.KeyCode) != 0) return null; // only one main key
            all |= k;
        }
        return From(all);
    }

    public bool Register(IntPtr window)
    {
        uint mods = 0x4000; // no repeat while held
        if ((keys & Keys.Alt) != 0) mods |= 1;
        if ((keys & Keys.Control) != 0) mods |= 2;
        if ((keys & Keys.Shift) != 0) mods |= 4;
        return Native.RegisterHotKey(window, 1, mods, (uint)(keys & Keys.KeyCode));
    }

    public static string Describe(Keys k)
    {
        var parts = Held.Where(h => (k & h) != 0).Select(h => h == Keys.Control ? "Ctrl" : h.ToString()).ToList();
        Keys key = k & Keys.KeyCode;
        if (key != Keys.None) parts.Add(key >= Keys.D0 && key <= Keys.D9 ? ((int)(key - Keys.D0)).ToString() : key.ToString());
        return string.Join("+", parts);
    }

    public override string ToString() { return Describe(keys); }
}

// What the user chose, kept as plain text in settings.txt next to the program
class Settings
{
    public static readonly string FilePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.txt");

    public Shortcut Shortcut;
    public bool Lock;
    // Apps that are not ticked. These start that way until they are confirmed with a real connection.
    public HashSet<string> Off = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "AnyDesk", "TeamViewer", "RustDesk" };

    public static Settings Load()
    {
        var s = new Settings();
        if (!File.Exists(FilePath)) return s;
        foreach (string line in File.ReadAllLines(FilePath))
        {
            int at = line.IndexOf('=');
            if (at < 0) continue;
            string value = line.Substring(at + 1).Trim();
            switch (line.Substring(0, at).Trim().ToLowerInvariant())
            {
                case "shortcut": s.Shortcut = Shortcut.Parse(value); break;
                case "lock when disconnected": s.Lock = value.Equals("yes", StringComparison.OrdinalIgnoreCase); break;
                case "do not use with": s.Off.Clear(); s.Off.UnionWith(value.Split(',').Select(v => v.Trim()).Where(v => v != "")); break;
            }
        }
        return s;
    }

    public void Save()
    {
        // Written in full first, so the running tool never reads half a file
        string next = FilePath + ".new";
        File.WriteAllLines(next, new[] { "shortcut = " + Shortcut, "lock when disconnected = " + (Lock ? "yes" : "no"), "do not use with = " + string.Join(", ", Off) });
        if (File.Exists(FilePath)) File.Replace(next, FilePath, null); else File.Move(next, FilePath);
    }
}

// The box that shows the keys the user presses in it
class ShortcutBox : TextBox
{
    public const string Rule = "Hold at least two of Ctrl, Alt and Shift, then press a letter, a number or F1 to F11.";
    public Shortcut Chosen;
    public event Action<string, bool> Message = delegate { }; // text, is a problem

    public ShortcutBox()
    {
        ReadOnly = true;
        ShortcutsEnabled = false;
        TextAlign = HorizontalAlignment.Center;
        BackColor = Color.White;
        Cursor = Cursors.Hand;
    }

    protected override bool ProcessCmdKey(ref Message m, Keys pressed)
    {
        Keys key = pressed & Keys.KeyCode;
        if (key == Keys.Tab || key == Keys.Enter || key == Keys.Escape || pressed == (Keys.Alt | Keys.F4)) return base.ProcessCmdKey(ref m, pressed);
        Choose(pressed);
        return true;
    }

    void Choose(Keys pressed)
    {
        Keys key = pressed & Keys.KeyCode;
        bool onlyHeld = key == Keys.ControlKey || key == Keys.ShiftKey || key == Keys.Menu;
        Chosen = onlyHeld ? null : Shortcut.From(pressed);
        Text = Shortcut.Describe(onlyHeld ? pressed & Keys.Modifiers : pressed).Replace("+", " + ");
        if (onlyHeld) Message(Rule, false);
        else if (Chosen == null) Message(Rule, true);
        else if (Chosen.Register(Handle)) { Native.UnregisterHotKey(Handle, 1); Message("Press Save to use this shortcut.", false); }
        else { Chosen = null; Message("Another program already uses these keys. Try different ones.", true); }
    }
}

class SettingsWindow : Form
{
    readonly Settings settings = Settings.Load();
    readonly List<CheckBox> apps = new List<CheckBox>();
    readonly CheckBox lockBox = new CheckBox();
    readonly ShortcutBox keys = new ShortcutBox();
    readonly Label hint = new Label();
    public bool Saved;

    public SettingsWindow(List<RemoteApp> all)
    {
        Text = "Remote Blackout settings";
        Font = new Font("Segoe UI", 10f);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        var page = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(22, 14, 22, 16) };
        Heading(page, "Black out this PC's screens when you connect with");
        foreach (var a in all)
        {
            var c = new CheckBox { Text = a.Name, Tag = a.Id, Checked = !settings.Off.Contains(a.Id), AutoSize = true, Margin = new Padding(4, 3, 0, 0) };
            apps.Add(c);
            page.Controls.Add(c);
            if (a.Note != null) page.Controls.Add(new Label { Text = a.Note, AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(21, 0, 0, 2) });
        }

        Heading(page, "When you disconnect");
        lockBox.Text = "Lock Windows, so the PC asks for your PIN or password";
        lockBox.Checked = settings.Lock;
        lockBox.AutoSize = true;
        lockBox.Margin = new Padding(4, 3, 0, 0);
        page.Controls.Add(lockBox);

        Heading(page, "Your shortcut to bring the screens back");
        page.Controls.Add(new Label { Text = "Keep it to yourself: anyone at the PC who knows it can use it too.", AutoSize = true, MaximumSize = new Size(430, 0), Margin = new Padding(3, 0, 0, 6) });
        keys.Width = 430;
        keys.Font = new Font("Segoe UI", 13f, FontStyle.Bold);
        keys.Margin = new Padding(4, 0, 0, 6);
        keys.Text = settings.Shortcut == null ? "Click here, then press your keys" : "Click here to change your shortcut";
        page.Controls.Add(keys);
        hint.AutoSize = false;
        hint.Size = new Size(430, 42);
        hint.Text = settings.Shortcut == null ? ShortcutBox.Rule : "You already have one. It stays the same unless you press new keys.";
        page.Controls.Add(hint);
        keys.Message += (text, problem) => { hint.Text = text; hint.ForeColor = problem ? Color.Firebrick : SystemColors.ControlText; };

        var save = new Button { Text = "Save", Size = new Size(96, 34) };
        var cancel = new Button { Text = "Cancel", Size = new Size(96, 34) };
        save.Click += delegate { SaveAll(); };
        cancel.Click += delegate { Close(); };
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Size = new Size(436, 42), Margin = new Padding(0, 6, 0, 0) };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(save);
        page.Controls.Add(buttons);
        Controls.Add(page);
        AcceptButton = save;
        CancelButton = cancel;
        Shown += delegate { Activate(); if (settings.Shortcut == null) keys.Focus(); };
    }

    static void Heading(Control page, string text)
    {
        page.Controls.Add(new Label { Text = text, AutoSize = true, Font = new Font("Segoe UI", 11.5f, FontStyle.Bold), Margin = new Padding(1, 12, 0, 4) });
    }

    void SaveAll()
    {
        settings.Off = new HashSet<string>(apps.Where(c => !c.Checked).Select(c => (string)c.Tag));
        settings.Lock = lockBox.Checked;
        if (keys.Chosen != null) settings.Shortcut = keys.Chosen;
        try { settings.Save(); Saved = true; Close(); }
        catch (Exception ex) { hint.ForeColor = Color.Firebrick; hint.Text = "It could not be saved: " + ex.Message; }
    }
}

// Switches monitors off and on over DDC/CI, on its own thread because monitors answer slowly.
static class MonitorPower
{
    const byte PowerMode = 0xD6;
    const uint On = 1, Off = 4;

    delegate bool MonitorCallback(IntPtr m, IntPtr dc, IntPtr rect, IntPtr data);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PhysicalMonitor { public IntPtr Handle; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Name; }
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorCallback cb, IntPtr data);
    [DllImport("dxva2.dll")] static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr m, out uint n);
    [DllImport("dxva2.dll")] static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr m, uint n, [Out] PhysicalMonitor[] a);
    [DllImport("dxva2.dll")] static extern bool DestroyPhysicalMonitor(IntPtr h);
    [DllImport("dxva2.dll")] static extern bool SetVCPFeature(IntPtr h, byte code, uint value);
    [DllImport("dxva2.dll")] static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr h, byte code, IntPtr type, out uint now, out uint max);

    // Present while monitors are switched off, so a crash or a restart can still wake them
    static readonly string Flag = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "monitors-off.flag");
    static readonly AutoResetEvent changed = new AutoResetEvent(false);
    static volatile bool wantOff;
    static Action<string> log = delegate { };

    public static void Start(Action<string> logger)
    {
        log = logger;
        new Thread(Loop) { IsBackground = true, Name = "monitor power" }.Start();
    }

    public static void Set(bool off) { wantOff = off; changed.Set(); }

    // Look again now, for example because a monitor was plugged in
    public static void Recheck() { changed.Set(); }

    static void ForEach(Action<IntPtr> action)
    {
        var list = new List<IntPtr>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (m, dc, rect, data) =>
        {
            uint n;
            if (GetNumberOfPhysicalMonitorsFromHMONITOR(m, out n) && n > 0)
            {
                var a = new PhysicalMonitor[n];
                if (GetPhysicalMonitorsFromHMONITOR(m, n, a)) list.AddRange(a.Select(x => x.Handle));
            }
            return true;
        }, IntPtr.Zero);
        foreach (var h in list) { try { action(h); } finally { DestroyPhysicalMonitor(h); } }
    }

    static uint Read(IntPtr h)
    {
        uint now, max;
        return GetVCPFeatureAndVCPFeatureReply(h, PowerMode, IntPtr.Zero, out now, out max) ? now : 0; // 0 = no answer
    }

    static void Loop()
    {
        int lastOff = -1;
        while (true)
        {
            try
            {
                if (wantOff)
                {
                    if (!File.Exists(Flag)) File.WriteAllText(Flag, "monitors switched off by Remote Blackout");
                    int off = 0;
                    ForEach(h => { if (Read(h) == Off) off++; else if (wantOff) SetVCPFeature(h, PowerMode, Off); });
                    if (off != lastOff) { log("monitors confirmed off: " + off); lastOff = off; }
                    changed.WaitOne(4000); // look again, in case a monitor woke up by itself
                }
                else
                {
                    lastOff = -1;
                    if (File.Exists(Flag)) Wake(() => wantOff);
                    if (!wantOff) changed.WaitOne();
                }
            }
            catch (Exception ex) { log("monitor power: " + ex.Message); Thread.Sleep(1000); }
        }
    }

    // Repeats the "on" command until every monitor that can answer says it is on
    public static void Wake(Func<bool> cancelled)
    {
        int total = 0, on = 0, notOn = 0;
        for (int i = 0; i < 15 && !cancelled(); i++)
        {
            ForEach(h => SetVCPFeature(h, PowerMode, On));
            Thread.Sleep(1200);
            total = 0; on = 0; notOn = 0;
            ForEach(h => { total++; uint p = Read(h); if (p == On) on++; else if (p != 0) notOn++; });
            if (total > 0 && on == total) break;
        }
        if (cancelled()) return;
        // Keep the flag if the monitor is unplugged, so it is woken when it comes back
        if (on > 0 && notOn == 0) File.Delete(Flag);
        log("monitors confirmed on: " + on + " of " + total);
    }

    // Best effort without waiting, for shutdown and sign-out
    public static void WakeNow()
    {
        wantOff = false;
        if (File.Exists(Flag)) ForEach(h => SetVCPFeature(h, PowerMode, On));
    }
}

// Turns the virtual screen off while a real monitor is active. With no real monitor, Windows uses it by itself.
static class VirtualScreen
{
    const int PathSize = 72, ModeSize = 64; // DISPLAYCONFIG_PATH_INFO, DISPLAYCONFIG_MODE_INFO
    const uint ActivePaths = 2;
    const uint Apply = 0x80, Supplied = 0x20, Save = 0x200, AllowChanges = 0x400, FromDatabase = 0xF;
    const string VirtualId = "MTT1337"; // how the virtual monitor identifies itself

    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint np, [Out] byte[] paths, ref uint nm, [Out] byte[] modes, IntPtr topology);
    [DllImport("user32.dll")] static extern int SetDisplayConfig(uint np, byte[] paths, uint nm, byte[] modes, uint flags);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo([In, Out] byte[] packet);

    static string last = "";
    static int emptyChecks;

    static bool IsVirtual(byte[] paths, int i)
    {
        var p = new byte[420]; // DISPLAYCONFIG_TARGET_DEVICE_NAME
        BitConverter.GetBytes(2).CopyTo(p, 0);
        BitConverter.GetBytes(p.Length).CopyTo(p, 4);
        Buffer.BlockCopy(paths, i * PathSize + 20, p, 8, 12); // adapter and target id
        return DisplayConfigGetDeviceInfo(p) == 0
            && System.Text.Encoding.Unicode.GetString(p, 164, 256).IndexOf(VirtualId, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    public static void Check(Action<string> log)
    {
        uint np, nm;
        if (GetDisplayConfigBufferSizes(ActivePaths, out np, out nm) != 0) return;
        var paths = new byte[np * PathSize]; var modes = new byte[nm * ModeSize];
        if (np > 0 && QueryDisplayConfig(ActivePaths, ref np, paths, ref nm, modes, IntPtr.Zero) != 0) return;

        if (np == 0)
        {
            // No screen at all for a few seconds: ask Windows to use whatever is connected
            if (++emptyChecks == 3) Report(log, "no screen active, asked Windows to pick one", SetDisplayConfig(0, null, 0, null, Apply | FromDatabase));
            return;
        }
        emptyChecks = 0;

        var real = Enumerable.Range(0, (int)np).Where(i => !IsVirtual(paths, i)).ToList();
        if (real.Count == np) { last = ""; return; }
        if (real.Count == 0) { Report(log, "no real monitor, using the virtual screen", 0); return; }

        // Keep only the real monitors, and make sure one of them sits at 0,0 so there is a main screen
        var keep = new byte[real.Count * PathSize];
        for (int k = 0; k < real.Count; k++) Buffer.BlockCopy(paths, real[k] * PathSize, keep, k * PathSize, PathSize);
        var at = real.Select(i => (int)BitConverter.ToUInt32(paths, i * PathSize + 12)).Where(m => m >= 0 && m < nm).Distinct().Select(m => m * ModeSize + 28).ToList();
        if (at.Count > 0 && !at.Any(o => BitConverter.ToInt32(modes, o) == 0 && BitConverter.ToInt32(modes, o + 4) == 0))
        {
            int dx = BitConverter.ToInt32(modes, at[0]), dy = BitConverter.ToInt32(modes, at[0] + 4);
            foreach (int o in at)
            {
                BitConverter.GetBytes(BitConverter.ToInt32(modes, o) - dx).CopyTo(modes, o);
                BitConverter.GetBytes(BitConverter.ToInt32(modes, o + 4) - dy).CopyTo(modes, o + 4);
            }
        }
        Report(log, "real monitor connected, virtual screen turned off", SetDisplayConfig((uint)real.Count, keep, nm, modes, Apply | Supplied | Save | AllowChanges));
    }

    static void Report(Action<string> log, string what, int error)
    {
        string s = what + (error == 0 ? "" : " (failed, error " + error + ", will retry)");
        if (s != last) log(s);
        last = s;
    }
}

class Cover : Form
{
    public bool HiddenFromCapture, SafeFromPeek;

    public Cover(Rectangle bounds)
    {
        FormBorderStyle = FormBorderStyle.None;
        BackColor = Color.Black;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Bounds = bounds;
        Text = "Remote Blackout cover";
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    protected override CreateParams CreateParams
    {
        get
        {
            var c = base.CreateParams;
            // no-activate, layered, tool window, click-through, topmost
            c.ExStyle |= 0x08000000 | 0x00080000 | 0x00000080 | 0x00000020 | 0x00000008;
            return c;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        uint a;
        HiddenFromCapture = Native.SetWindowDisplayAffinity(Handle, Native.ExcludeFromCapture)
            && Native.GetWindowDisplayAffinity(Handle, out a) && a == Native.ExcludeFromCapture;
        // Stay black when a taskbar preview is hovered (Peek makes other windows see-through)
        int on = 1;
        SafeFromPeek = Native.DwmSetWindowAttribute(Handle, 12, ref on, 4) == 0; // DWMWA_EXCLUDED_FROM_PEEK
        // A layered window stays invisible until this is set, so it can never flash on the phone
        if (HiddenFromCapture) Native.SetLayeredWindowAttributes(Handle, 0, 255, 2);
    }

    public void KeepOnTop()
    {
        // HWND_TOPMOST, keep size and position, do not activate
        Native.SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
    }
}

class Controller : Form
{
    readonly List<RemoteApp> apps;
    readonly bool testing;
    readonly int session;
    readonly string logFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "blackout.log");
    readonly List<Cover> covers = new List<Cover>();
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    Settings settings = new Settings();
    DateTime settingsSaved;
    string settingsState = "";
    bool shortcutOn, paused, rebuild;
    int viewers, ticks; // viewers: one bit for each app in the list that somebody is connected with

    public Controller(List<RemoteApp> apps, bool testing)
    {
        this.apps = apps;
        this.testing = testing;
        using (var me = Process.GetCurrentProcess()) session = me.SessionId;
        ShowInTaskbar = false;
        IntPtr window = Handle; // the shortcut needs a window, even though it is never shown
        Log("started" + (testing ? " for a test" : ""));
        SystemEvents.DisplaySettingsChanged += delegate { rebuild = true; MonitorPower.Recheck(); };
        SystemEvents.SessionEnding += delegate { timer.Stop(); MonitorPower.WakeNow(); };
        MonitorPower.Start(Log);
        timer.Interval = 500;
        timer.Tick += delegate { Check(); };
        timer.Start();
    }

    protected override void SetVisibleCore(bool value) { base.SetVisibleCore(false); }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0312 && viewers != 0) // WM_HOTKEY
        {
            paused = !paused;
            Log(paused ? "shortcut: screens back" : "shortcut: screens black again");
            Apply(!paused);
        }
        base.WndProc(ref m);
    }

    string Names(int v)
    {
        return v == 0 ? "nobody" : string.Join(" and ", apps.Where((a, i) => (v & (1 << i)) != 0).Select(a => a.Id));
    }

    int FindViewers()
    {
        int found = 0;
        var running = new Running(session);
        for (int i = 0; i < apps.Count; i++)
        {
            if (settings.Off.Contains(apps[i].Id)) apps[i].Forget();
            else if (apps[i].IsConnected(running)) found |= 1 << i;
        }
        return found;
    }

    void Check()
    {
        bool everyTwoSeconds = ticks++ % 4 == 0;
        if (everyTwoSeconds) UpdateSettings();
        if (everyTwoSeconds && !testing)
        {
            try { VirtualScreen.Check(Log); }
            catch (Exception ex) { Log("virtual screen: " + ex.Message); }
        }

        int now;
        try { now = FindViewers(); }
        catch (Exception ex) { Log("check failed: " + ex.Message); now = 0; } // when unsure, show the screens

        if (now != viewers)
        {
            bool black = viewers != 0 && !paused, joined = (now & ~viewers) != 0;
            // Somebody really left, rather than the user taking the tick away
            bool left = apps.Where((a, i) => (viewers & ~now & (1 << i)) != 0).Any(a => !settings.Off.Contains(a.Id));
            viewers = now;
            Log("connected: " + Names(now));
            if (now == 0)
            {
                if (settings.Lock && black && left) LockWindows();
                paused = false;
                Apply(false);
            }
            else if (joined && !black) { paused = false; Apply(true); }
        }
        else if (viewers != 0 && !paused)
        {
            if (rebuild) ShowCovers();
            foreach (var c in covers) c.KeepOnTop();
        }
    }

    void LockWindows()
    {
        bool ok = testing || Native.LockWorkStation();
        Log(testing ? "would lock Windows (test)" : ok ? "Windows locked" : "Windows could not be locked, error " + Marshal.GetLastWin32Error());
        if (ok) Thread.Sleep(1000); // let the lock screen appear before the covers go
    }

    // Picks up new settings without a restart. The shortcut itself is never written to the log.
    void UpdateSettings()
    {
        string state;
        try
        {
            DateTime saved = File.GetLastWriteTimeUtc(Settings.FilePath);
            if (saved == settingsSaved && (settings.Shortcut == null || shortcutOn)) return;
            Settings next = Settings.Load();
            if (shortcutOn) Native.UnregisterHotKey(Handle, 1);
            settings = next;
            settingsSaved = saved;
            shortcutOn = settings.Shortcut != null && settings.Shortcut.Register(Handle);
            state = "settings: " + string.Join(", ", apps.Where(a => !settings.Off.Contains(a.Id)).Select(a => a.Id).DefaultIfEmpty("no apps"))
                + (settings.Lock ? "; lock when disconnected" : "")
                + (shortcutOn ? "; shortcut ready" : settings.Shortcut != null ? "; another program uses the shortcut, will keep trying" : "; no shortcut chosen");
        }
        catch (Exception ex) { state = "settings: " + ex.Message; }
        if (state != settingsState) Log(state);
        settingsState = state;
    }

    void Apply(bool black)
    {
        if (black) ShowCovers(); else HideCovers();
        if (!testing) MonitorPower.Set(black);
    }

    void ShowCovers()
    {
        HideCovers();
        rebuild = false;
        foreach (var s in Screen.AllScreens)
        {
            var c = new Cover(s.Bounds);
            IntPtr h = c.Handle; // create the window first, so the capture check runs before it is shown
            if (h == IntPtr.Zero || !c.HiddenFromCapture)
            {
                Log("cannot hide the cover from capture on " + s.DeviceName + ", left uncovered");
                c.Dispose();
                continue;
            }
            if (!c.SafeFromPeek) Log("taskbar previews may show through on " + s.DeviceName);
            c.Show();
            c.Bounds = s.Bounds;
            c.KeepOnTop();
            covers.Add(c);
        }
        Log("covers on " + covers.Count + " of " + Screen.AllScreens.Length + " screens");
    }

    void HideCovers()
    {
        foreach (var c in covers) { c.Close(); c.Dispose(); }
        if (covers.Count > 0) Log("covers removed");
        covers.Clear();
    }

    void Log(string text)
    {
        lock (covers) try
        {
            if (File.Exists(logFile) && new FileInfo(logFile).Length > 200000) File.Delete(logFile);
            File.AppendAllText(logFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + text + Environment.NewLine);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        var options = new Dictionary<string, string>();
        for (int i = 0; i + 1 < args.Length; i += 2) options[args[i].TrimStart('-')] = args[i + 1];
        Func<string, string, string> option = (name, normal) => options.ContainsKey(name) ? options[name] : normal;

        if (args.Contains("--wake")) { MonitorPower.Wake(() => false); return 0; }
        Application.EnableVisualStyles();
        var apps = RemoteApps.All(option);
        if (args.Contains("--settings"))
            using (var w = new SettingsWindow(apps)) { Application.Run(w); return w.Saved ? 0 : 1; }

        string test = option("test", null);
        bool first;
        using (new Mutex(true, "Local\\RemoteBlackout" + test, out first))
        {
            if (!first) return 0; // already running
            Native.SetProcessDpiAwarenessContext(new IntPtr(-4)); // exact pixels on every monitor
            Application.Run(new Controller(apps, test != null));
        }
        return 0;
    }
}
