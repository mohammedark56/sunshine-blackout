// SunshineBlackout: turns every PC screen black while someone is connected with Moonlight (Sunshine)
// or with Chrome Remote Desktop.
//
// - Moonlight is detected from Sunshine's UDP ports (47998 video, 48000 audio). Sunshine opens them
//   only while a client is connected, so a plain disconnect also brings the screens back.
// - Chrome Remote Desktop is detected from its remoting_desktop.exe process. Its service starts that
//   process in this Windows session when a client connects, and ends it when the client disconnects.
// - The black covers are excluded from screen capture, so the phone still sees the real desktop.
//   If Windows refuses that exclusion, the cover is not shown at all.
// - Windows draws taskbar previews, notifications and Start above any normal window, so each monitor
//   is also switched off with the DDC/CI power command. Windows still sees the display and its HDMI
//   sound output. The covers give instant black and stay as a fallback.
// - Covers let mouse and keyboard through.
// - A keyboard shortcut brings the screens back, or blacks them again, until everyone has disconnected
//   or someone new connects. Each user chooses their own with "SunshineBlackout.exe --set-shortcut".
//   It is kept in shortcut.txt on that PC. There is no built-in one, because a shortcut that everybody
//   can look up would let anyone at the PC bring the screens back.
// - The virtual screen (Virtual Display Driver) is for when no real monitor is connected. Whenever a
//   real one is active too, the virtual one is turned off so it is never a hidden extra desktop.
// - "SunshineBlackout.exe --wake" switches the monitors back on if they ever stay off.
//
// Build: csc /target:winexe /platform:x64 /r:System.Windows.Forms.dll /r:System.Drawing.dll SunshineBlackout.cs
// Testing only: SunshineBlackout.exe --ports 57998,58000 --process some-test-program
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
                    if (!File.Exists(Flag)) File.WriteAllText(Flag, "monitors switched off by SunshineBlackout");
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

// The keyboard shortcut this user chose
class Shortcut
{
    public static readonly string FilePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "shortcut.txt");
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

    public static Shortcut Load()
    {
        if (!File.Exists(FilePath)) return null;
        Keys all = Keys.None;
        foreach (string part in File.ReadAllText(FilePath).Split('+').Select(p => p.Trim()))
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

    public void Save() { File.WriteAllText(FilePath, ToString()); }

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

// The window where the user presses the shortcut they want
class ShortcutWindow : Form
{
    const string Rule = "Hold at least two of Ctrl, Alt and Shift, then press a letter, a number or F1 to F11.";
    readonly Label shown = new Label(), hint = new Label();
    readonly Button save = new Button(), cancel = new Button();
    Shortcut chosen;
    public bool Saved;

    public ShortcutWindow()
    {
        Text = "SunshineBlackout shortcut";
        Font = new Font("Segoe UI", 10f);
        ClientSize = new Size(480, 270);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;

        var title = new Label { Text = "Press the shortcut you want to use", Font = new Font("Segoe UI", 14f, FontStyle.Bold), Bounds = new Rectangle(20, 16, 440, 32) };
        var why = new Label { Text = "It brings this PC's screens back while you're connected. Keep it to yourself: anyone at the PC who knows it can use it too.", Bounds = new Rectangle(21, 50, 438, 44) };
        shown.Bounds = new Rectangle(22, 102, 436, 52);
        shown.TextAlign = ContentAlignment.MiddleCenter;
        shown.BorderStyle = BorderStyle.FixedSingle;
        shown.BackColor = Color.White;
        shown.Font = new Font("Segoe UI", 16f, FontStyle.Bold);
        hint.Bounds = new Rectangle(21, 162, 438, 44);
        hint.Text = Rule;
        save.Text = "Save";
        save.Bounds = new Rectangle(256, 218, 96, 34);
        save.Enabled = false;
        save.Click += delegate { SaveChosen(); };
        cancel.Text = "Cancel";
        cancel.Bounds = new Rectangle(362, 218, 96, 34);
        cancel.Click += delegate { Close(); };
        Controls.AddRange(new Control[] { title, why, shown, hint, save, cancel });
        Shown += delegate { Activate(); };
    }

    protected override bool ProcessCmdKey(ref Message m, Keys pressed)
    {
        if (pressed == Keys.Escape) Close();
        else if (pressed == Keys.Enter && chosen != null) SaveChosen();
        else if (pressed == (Keys.Alt | Keys.F4)) return base.ProcessCmdKey(ref m, pressed);
        else Choose(pressed);
        return true;
    }

    void Choose(Keys pressed)
    {
        Keys key = pressed & Keys.KeyCode;
        bool onlyHeld = key == Keys.ControlKey || key == Keys.ShiftKey || key == Keys.Menu;
        chosen = onlyHeld ? null : Shortcut.From(pressed);
        shown.Text = Shortcut.Describe(onlyHeld ? pressed & Keys.Modifiers : pressed).Replace("+", " + ");
        string problem = onlyHeld ? "" : chosen == null ? Rule : "";
        if (chosen != null)
        {
            if (chosen.Register(Handle)) Native.UnregisterHotKey(Handle, 1);
            else { chosen = null; problem = "Another program already uses these keys. Try different ones."; }
        }
        hint.ForeColor = problem == "" ? SystemColors.ControlText : Color.Firebrick;
        hint.Text = problem != "" ? problem : chosen != null ? "Click Save or press Enter to use this shortcut." : Rule;
        save.Enabled = chosen != null;
    }

    void SaveChosen()
    {
        try { chosen.Save(); Saved = true; Close(); }
        catch (Exception ex) { hint.ForeColor = Color.Firebrick; hint.Text = "It could not be saved: " + ex.Message; }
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
        Text = "SunshineBlackout cover";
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
    const int Moonlight = 1, Chrome = 2;

    readonly int[] ports;
    readonly string chromeProcess;
    readonly int session;
    readonly Stopwatch sinceChrome = new Stopwatch(); // time since the Chrome process was last seen
    readonly string logFile;
    readonly List<Cover> covers = new List<Cover>();
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    bool paused, rebuild;
    Shortcut shortcut;
    bool shortcutOn;
    DateTime shortcutSaved;
    string shortcutState = "";
    int viewers, ticks; // viewers: who is connected now, Moonlight and Chrome added together

    public Controller(int[] ports, string chromeProcess)
    {
        this.ports = ports;
        this.chromeProcess = chromeProcess;
        using (var me = Process.GetCurrentProcess()) session = me.SessionId;
        logFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "blackout.log");
        ShowInTaskbar = false;
        Log("started, ports " + string.Join(",", ports) + ", process " + chromeProcess);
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

    bool IsStreaming()
    {
        var open = new HashSet<int>(IPGlobalProperties.GetIPGlobalProperties().GetActiveUdpListeners().Select(p => p.Port));
        return ports.All(open.Contains);
    }

    bool IsChromeConnected()
    {
        var all = Process.GetProcessesByName(chromeProcess);
        try { if (all.Any(p => p.SessionId == session)) sinceChrome.Restart(); }
        finally { foreach (var p in all) p.Dispose(); }
        // Chrome may restart the process during a connection, so wait before saying it has ended
        return sinceChrome.IsRunning && sinceChrome.ElapsedMilliseconds < 3000;
    }

    static string Names(int v)
    {
        return v == 0 ? "nobody" : v == Moonlight ? "Moonlight" : v == Chrome ? "Chrome Remote Desktop" : "Moonlight and Chrome Remote Desktop";
    }

    void Check()
    {
        bool everyTwoSeconds = ticks++ % 4 == 0;
        if (everyTwoSeconds) UpdateShortcut();
        if (everyTwoSeconds && ports[0] == 47998) // not in test mode
        {
            try { VirtualScreen.Check(Log); }
            catch (Exception ex) { Log("virtual screen: " + ex.Message); }
        }

        int now;
        try { now = (IsStreaming() ? Moonlight : 0) + (IsChromeConnected() ? Chrome : 0); }
        catch (Exception ex) { Log("check failed: " + ex.Message); now = 0; } // when unsure, show the screens

        if (now != viewers)
        {
            bool black = viewers != 0 && !paused, joined = (now & ~viewers) != 0;
            viewers = now;
            Log("connected: " + Names(now));
            if (now == 0) { paused = false; Apply(false); }
            else if (joined && !black) { paused = false; Apply(true); }
        }
        else if (viewers != 0 && !paused)
        {
            if (rebuild) ShowCovers();
            foreach (var c in covers) c.KeepOnTop();
        }
    }

    // Picks up a newly chosen shortcut without a restart. The keys themselves are never written to the log.
    void UpdateShortcut()
    {
        string state;
        try
        {
            DateTime saved = File.GetLastWriteTimeUtc(Shortcut.FilePath);
            if (saved == shortcutSaved && (shortcut == null || shortcutOn)) return;
            Shortcut next = Shortcut.Load();
            if (shortcutOn) Native.UnregisterHotKey(Handle, 1);
            shortcut = next;
            shortcutSaved = saved;
            shortcutOn = shortcut != null && shortcut.Register(Handle);
            state = shortcutOn ? "shortcut ready" : shortcut != null ? "another program uses the shortcut, will keep trying"
                : "no shortcut chosen, choose one with --set-shortcut";
            if (shortcutOn) state += " (saved " + saved.ToLocalTime().ToString("HH:mm:ss") + ")";
        }
        catch (Exception ex) { state = "shortcut: " + ex.Message; }
        if (state != shortcutState) Log(state);
        shortcutState = state;
    }

    void Apply(bool black)
    {
        if (black) ShowCovers(); else HideCovers();
        MonitorPower.Set(black);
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
        int[] ports = { 47998, 48000 };
        if (args.Length == 1 && args[0] == "--wake") { MonitorPower.Wake(() => false); return 0; }
        if (args.Length == 1 && args[0] == "--set-shortcut")
        {
            Application.EnableVisualStyles();
            using (var w = new ShortcutWindow()) { Application.Run(w); return w.Saved ? 0 : 1; }
        }
        string chromeProcess = "remoting_desktop";
        for (int i = 0; i + 1 < args.Length; i += 2)
        {
            if (args[i] == "--ports") ports = args[i + 1].Split(',').Select(int.Parse).ToArray();
            if (args[i] == "--process") chromeProcess = args[i + 1];
        }

        bool first;
        using (new Mutex(true, "Local\\SunshineBlackout-" + ports[0], out first))
        {
            if (!first) return 0; // already running
            Native.SetProcessDpiAwarenessContext(new IntPtr(-4)); // exact pixels on every monitor
            Application.EnableVisualStyles();
            Application.Run(new Controller(ports, chromeProcess));
        }
        return 0;
    }
}
