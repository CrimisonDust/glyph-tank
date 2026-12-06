// Glyph Tank screensaver for Windows.
//
// A Windows screensaver is a program named *.scr. Windows starts it with /s to run, /p <window> to draw
// the little preview in Screen Saver Settings, and /c to show its settings.
//
// To run, this opens screensaver.html (installed next to this file) in Microsoft Edge, one fullscreen window
// per monitor, each with its own throwaway profile. The page loads the newest game from GitHub, or the
// installed copy when offline, and starts the close-up camera on a fresh tank. Any key, click, scroll or
// mouse movement closes it: this program watches input for the whole session (Edge never sees the
// keypress that closes it) and ends every Edge process it started.
//
// Build: build.ps1 (uses the C# compiler that comes with Windows, nothing to download).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("Glyph Tank")]
[assembly: System.Reflection.AssemblyProduct("Glyph Tank screensaver")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]

static class Program
{
    public const string RegKey = @"Software\Glyph Tank Screensaver";
    public const string RemotePage = "https://crimisondust.github.io/glyph-tank/screensaver.html";

    [STAThread]
    static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        string mode = "/c";
        IntPtr parent = IntPtr.Zero;
        int testSeconds = 0;
        if (args.Length > 0)
        {
            string a = args[0].Trim().ToLowerInvariant();
            mode = a.Length >= 2 ? a.Substring(0, 2) : a;
            string num = a.Length > 3 && a[2] == ':' ? a.Substring(3) : args.Length > 1 ? args[1] : "";
            long h;
            if (long.TryParse(num, out h)) parent = new IntPtr(h);
            for (int i = 1; i < args.Length; i++)
                if (args[i].StartsWith("/test:", StringComparison.OrdinalIgnoreCase)) int.TryParse(args[i].Substring(6), out testSeconds);
        }
        if (mode == "/s") Saver.Run(testSeconds);
        else if (mode == "/p" && parent != IntPtr.Zero) Application.Run(new PreviewForm(parent));
        else if (mode == "/p") { }
        else Application.Run(new SettingsForm());
    }

    public static bool Setting(string name)
    {
        try
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RegKey))
                return k != null && Convert.ToInt32(k.GetValue(name, 0)) != 0;
        }
        catch { return false; }
    }

    public static int Number(string name)
    {
        try
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RegKey))
                return k == null ? 0 : Convert.ToInt32(k.GetValue(name, 0));
        }
        catch { return 0; }
    }

    public static void SetSetting(string name, bool on)
    {
        using (var k = Registry.CurrentUser.CreateSubKey(RegKey)) k.SetValue(name, on ? 1 : 0, RegistryValueKind.DWord);
    }
}

static class Saver
{
    static readonly List<Form> covers = new List<Form>();
    static readonly List<Process> edges = new List<Process>();
    static readonly List<string> profiles = new List<string>();
    static readonly Dictionary<int, bool> placed = new Dictionary<int, bool>();
    static IntPtr job, kbHook, mouseHook;
    static Native.HookProc kbProc, mouseProc;   // kept here so they aren't garbage collected
    static Point? mouseStart;
    static int startTick;
    static bool quitting;
    static readonly string logPath = Path.Combine(Path.GetTempPath(), "GlyphTankSaver.log");
    public static void Log(string m) { try { File.AppendAllText(logPath, DateTime.Now.ToString("HH:mm:ss.fff") + " " + m + "\r\n"); } catch { } }

    public static void Run(int testSeconds)
    {
        bool fresh;
        using (var mutex = new Mutex(true, "GlyphTankScreensaver", out fresh))
        {
            if (!fresh) return;
            try { File.Delete(logPath); } catch { }
            Log("start, test " + testSeconds);
            string tempRoot = Path.Combine(Path.GetTempPath(), "GlyphTankSaver");
            CleanOldProfiles(tempRoot);
            startTick = Environment.TickCount;

            // a black cover on every monitor straight away, while Edge starts
            foreach (Screen s in Screen.AllScreens)
            {
                var f = new Form
                {
                    FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, Bounds = s.Bounds,
                    BackColor = Color.FromArgb(4, 9, 13), ShowInTaskbar = false, TopMost = true, Cursor = BlankCursor(),
                };
                covers.Add(f);
                f.Show();
            }

            kbProc = KeyboardHook; mouseProc = MouseHook;
            IntPtr mod = Native.GetModuleHandle(null);
            kbHook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, kbProc, mod, 0);
            mouseHook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, mouseProc, mod, 0);

            string edge = FindEdge();
            if (edge == null) { ShowNote("Glyph Tank needs Microsoft Edge to run.\n\nMove the mouse to close."); }
            else StartEdges(edge, tempRoot);

            var poll = new System.Windows.Forms.Timer { Interval = 200 };
            poll.Tick += (o, e) => Poll();
            poll.Start();
            // Testing aid: when Windows starts it, the screensaver runs on a desktop of its own that other programs can't
            // see or send input to. With DebugSeconds set (in the settings key), it takes its own screenshots at
            // 8 and 30 seconds (%TEMP%\GlyphTankSaver-8.png, -30.png) and closes itself after that many seconds.
            int debug = Program.Number("DebugSeconds");
            if (debug > 0)
            {
                if (testSeconds <= 0) testSeconds = debug;
                foreach (int at in new[] { 8, 30 })
                {
                    if (at >= testSeconds) continue;
                    int when = at;
                    var shot = new System.Windows.Forms.Timer { Interval = when * 1000 };
                    shot.Tick += (o, e) => { shot.Stop(); Screenshot(Path.Combine(Path.GetTempPath(), "GlyphTankSaver-" + when + ".png")); };
                    shot.Start();
                }
            }
            if (testSeconds > 0)
            {
                var t = new System.Windows.Forms.Timer { Interval = testSeconds * 1000 };
                t.Tick += (o, e) => Quit();
                t.Start();
            }

            Application.Run();
            Log("loop ended");
            Cleanup();
            Log("cleaned up");
        }
    }

    static void StartEdges(string edge, string tempRoot)
    {
        string html = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "screensaver.html");
        string page = File.Exists(html) ? new Uri(html).AbsoluteUri : Program.RemotePage;
        var q = new List<string>();
        if (Program.Setting("Names")) q.Add("names=1");
        if (Program.Setting("Night")) q.Add("night=1");
        if (q.Count > 0) page += "?" + string.Join("&", q.ToArray());

        job = Native.CreateJobObject(IntPtr.Zero, null);
        var info = new Native.JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        info.BasicLimitInformation.LimitFlags = Native.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
        int len = Marshal.SizeOf(info);
        IntPtr p = Marshal.AllocHGlobal(len);
        Marshal.StructureToPtr(info, p, false);
        Native.SetInformationJobObject(job, 9, p, (uint)len);
        Marshal.FreeHGlobal(p);

        Screen[] screens = Screen.AllScreens;
        for (int i = 0; i < screens.Length; i++)
        {
            Rectangle b = screens[i].Bounds;
            string profile = Path.Combine(tempRoot, Process.GetCurrentProcess().Id + "-" + i);
            profiles.Add(profile);
            string argv = string.Join(" ", new[] {
                "--user-data-dir=\"" + profile + "\"",
                "--no-first-run", "--no-default-browser-check", "--disable-sync", "--mute-audio",
                "--allow-file-access-from-files", "--disable-session-crashed-bubble", "--hide-crash-restore-bubble",
                // keep drawing every window: on the screensaver desktop Edge thinks the ones without focus are covered up
                "--disable-features=Translate,msEdgeTranslate,msImplicitSignin,msEdgeSidebar,CalculateNativeWinOcclusion",
                "--disable-backgrounding-occluded-windows", "--disable-renderer-backgrounding", "--disable-background-timer-throttling",
                "--disable-background-networking",
                "--window-position=" + b.X + "," + b.Y, "--window-size=" + b.Width + "," + b.Height,
                "--kiosk", "--edge-kiosk-type=fullscreen",
                "\"" + page + "\"" });
            try
            {
                var proc = Process.Start(new ProcessStartInfo(edge, argv) { UseShellExecute = false });
                bool inJob = Native.AssignProcessToJobObject(job, proc.Handle);
                Log("edge " + i + " pid " + proc.Id + " in job: " + inJob);
                edges.Add(proc);
            }
            catch (Exception ex) { ShowNote("Glyph Tank could not start Edge.\n" + ex.Message); }
        }
    }

    // Once an Edge window is up on a monitor, put it on top and lift that monitor's black cover.
    static void Poll()
    {
        if (quitting) return;
        if (edges.Count > 0 && edges.TrueForAll(pr => { try { return pr.HasExited; } catch { return true; } })) { Quit(); return; }
        for (int i = 0; i < edges.Count && i < covers.Count; i++)
        {
            if (placed.ContainsKey(i)) continue;
            int pid; try { pid = edges[i].Id; } catch { continue; }
            Rectangle want = covers[i].Bounds;
            IntPtr found = IntPtr.Zero;
            Native.EnumWindows((h, l) =>
            {
                uint wp; Native.GetWindowThreadProcessId(h, out wp);
                if (wp != pid || !Native.IsWindowVisible(h)) return true;
                Native.RECT r; Native.GetWindowRect(h, out r);
                if (r.Right - r.Left >= want.Width && r.Bottom - r.Top >= want.Height) { found = h; return false; }
                return true;
            }, IntPtr.Zero);
            if (found == IntPtr.Zero) continue;
            placed[i] = true;
            { Native.RECT fr; Native.GetWindowRect(found, out fr); Log("window up on monitor " + i + " at " + fr.Left + "," + fr.Top + " " + (fr.Right - fr.Left) + "x" + (fr.Bottom - fr.Top)); }
            Native.SetWindowPos(found, Native.HWND_TOPMOST, want.X, want.Y, want.Width, want.Height, Native.SWP_SHOWWINDOW);
            if (i == 0) Native.SetForegroundWindow(found);
            Form cover = covers[i];
            var lift = new System.Windows.Forms.Timer { Interval = 2500 };   // give the page a moment to draw first
            lift.Tick += (o, e) => { lift.Stop(); if (!quitting) cover.Hide(); };
            lift.Start();
        }
    }

    static IntPtr KeyboardHook(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && Armed()) { Quit(); return (IntPtr)1; }   // swallow the key that wakes it
        return Native.CallNextHookEx(kbHook, code, wParam, lParam);
    }

    static IntPtr MouseHook(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            int msg = wParam.ToInt32();
            var m = (Native.MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Native.MSLLHOOKSTRUCT));
            if (msg == Native.WM_MOUSEMOVE)
            {
                if (mouseStart == null || !Armed()) mouseStart = new Point(m.x, m.y);
                else if (Math.Abs(m.x - mouseStart.Value.X) + Math.Abs(m.y - mouseStart.Value.Y) > 12) Quit();
            }
            else if (Armed()) { Quit(); return (IntPtr)1; }   // a click or scroll: close, and don't pass the click on
        }
        return Native.CallNextHookEx(mouseHook, code, wParam, lParam);
    }

    // input in the first second is ignored (the end of whatever started the screensaver)
    static bool Armed() { return Environment.TickCount - startTick > 1000; }

    static void Quit()
    {
        if (quitting) return;
        quitting = true;
        Log("quit");
        // let the hook return first, then close
        var t = new System.Windows.Forms.Timer { Interval = 1 };
        t.Tick += (o, e) => { t.Stop(); Log("exit thread"); Application.ExitThread(); };
        t.Start();
    }

    static void Cleanup()
    {
        if (kbHook != IntPtr.Zero) Native.UnhookWindowsHookEx(kbHook);
        if (mouseHook != IntPtr.Zero) Native.UnhookWindowsHookEx(mouseHook);
        if (job != IntPtr.Zero) Log("job ended: " + Native.TerminateJobObject(job, 0));
        // and in case Edge left the job: end each Edge and everything it started
        foreach (var p in edges)
        {
            try
            {
                if (p.HasExited) continue;
                var tk = Process.Start(new ProcessStartInfo("taskkill.exe", "/F /T /PID " + p.Id) { UseShellExecute = false, CreateNoWindow = true });
                tk.WaitForExit(5000);
            }
            catch { }
        }
        foreach (var p in edges) { try { p.WaitForExit(3000); } catch { } }
        Log("edges closed");
        foreach (var f in covers) { try { f.Close(); } catch { } }
        foreach (var dir in profiles) DeleteDir(dir);
        if (job != IntPtr.Zero) Native.CloseHandle(job);
    }

    static void CleanOldProfiles(string root)
    {
        try { if (Directory.Exists(root)) foreach (var d in Directory.GetDirectories(root)) DeleteDir(d); } catch { }
    }

    static void DeleteDir(string dir)
    {
        for (int i = 0; i < 5; i++)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); return; }
            catch { Thread.Sleep(300); }
        }
    }

    static void Screenshot(string file)
    {
        try
        {
            Rectangle v = SystemInformation.VirtualScreen;
            using (var bmp = new Bitmap(v.Width, v.Height))
            {
                using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(v.X, v.Y, 0, 0, v.Size);
                using (var small = new Bitmap(bmp, v.Width / 2, v.Height / 2)) small.Save(file, System.Drawing.Imaging.ImageFormat.Png);
            }
            Log("screenshot " + file);
        }
        catch (Exception ex) { Log("screenshot failed: " + ex.Message); }
    }

    static void ShowNote(string text)
    {
        if (covers.Count == 0) return;
        var l = new Label { Text = text, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = Color.FromArgb(60, 107, 107), Font = new Font("Consolas", 12f) };
        covers[0].Controls.Add(l);
    }

    static string FindEdge()
    {
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using (var k = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\msedge.exe"))
                {
                    var v = k == null ? null : k.GetValue("") as string;
                    if (!string.IsNullOrEmpty(v) && File.Exists(v.Trim('"'))) return v.Trim('"');
                }
            }
            catch { }
        }
        foreach (var env in new[] { "ProgramFiles(x86)", "ProgramFiles", "LOCALAPPDATA" })
        {
            string root = Environment.GetEnvironmentVariable(env);
            if (string.IsNullOrEmpty(root)) continue;
            string p = Path.Combine(root, @"Microsoft\Edge\Application\msedge.exe");
            if (File.Exists(p)) return p;
        }
        return null;
    }

    static Cursor BlankCursor()
    {
        using (var bmp = new Bitmap(16, 16))
        {
            bmp.MakeTransparent();
            return new Cursor(bmp.GetHicon());
        }
    }
}

// The small moving picture in Screen Saver Settings: a fish swimming across the little screen.
class PreviewForm : Form
{
    readonly IntPtr parent;
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 50 };
    float x, t;

    public PreviewForm(IntPtr parentHandle)
    {
        parent = parentHandle;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        BackColor = Color.FromArgb(11, 38, 52);
        DoubleBuffered = true;
        StartPosition = FormStartPosition.Manual;
        timer.Tick += (o, e) =>
        {
            if (!Native.IsWindow(parent)) { Close(); return; }
            t += 0.05f; x += 1.2f; if (x > ClientSize.Width + 60) x = -60;
            Invalidate();
        };
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.SetParent(Handle, parent);
        Native.SetWindowLong(Handle, -16, unchecked((int)(Native.WS_CHILD | Native.WS_VISIBLE)));
        Native.RECT r; Native.GetClientRect(parent, out r);
        Bounds = new Rectangle(0, 0, r.Right, r.Bottom);
        x = r.Right * 0.2f;
        timer.Start();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
        int h = ClientSize.Height;
        using (var sand = new SolidBrush(Color.FromArgb(70, 56, 38))) g.FillRectangle(sand, 0, h - h / 8, ClientSize.Width, h / 8);
        using (var f = new Font("Consolas", Math.Max(7f, h / 9f), FontStyle.Bold))
        using (var fish = new SolidBrush(Color.FromArgb(255, 77, 109)))
        using (var bub = new SolidBrush(Color.FromArgb(120, 170, 200)))
        {
            float y = h * 0.42f + (float)Math.Sin(t * 2) * h * 0.05f;
            g.DrawString("><(((°>", f, fish, x - 50, y);
            g.DrawString("°", f, bub, x + 25, y - h * 0.18f - (t * 20 % (h * 0.3f)));
        }
    }
}

// Screen Saver Settings > Settings…
class SettingsForm : Form
{
    public SettingsForm()
    {
        Text = "Glyph Tank screensaver";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Font = new Font("Segoe UI", 9.5f);

        var flow = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Padding = new Padding(16, 14, 16, 10) };
        flow.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(400, 0), Margin = new Padding(0, 0, 0, 12),
            Text = "A fresh tank in the close-up camera, drifting from fish to fish.\n\nIt loads the newest Glyph Tank from GitHub, or the copy installed with it when you're offline. Your own tank and saves are never touched.\n\nMove the mouse or press any key to close it." });
        var names = new CheckBox { AutoSize = true, Text = "Show each fish's name when the camera moves to it", Checked = Program.Setting("Names") };
        var night = new CheckBox { AutoSize = true, Text = "Follow the real clock (the tank goes dark at night)", Checked = Program.Setting("Night") };
        flow.Controls.Add(names); flow.Controls.Add(night);
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Margin = new Padding(0, 14, 0, 0) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Margin = new Padding(8, 14, 0, 0) };
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
        buttons.Controls.Add(ok); buttons.Controls.Add(cancel);
        flow.Controls.Add(buttons);
        Controls.Add(flow);
        AcceptButton = ok; CancelButton = cancel;
        ok.Click += (o, e) => { Program.SetSetting("Names", names.Checked); Program.SetSetting("Night", night.Checked); Close(); };
    }
}

static class Native
{
    public const int WH_KEYBOARD_LL = 13, WH_MOUSE_LL = 14, WM_MOUSEMOVE = 0x0200;
    public const uint WS_CHILD = 0x40000000, WS_VISIBLE = 0x10000000, SWP_SHOWWINDOW = 0x0040;
    public const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;
    public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

    public delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct MSLLHOOKSTRUCT { public int x, y; public uint mouseData, flags, time; public IntPtr extra; }

    [StructLayout(LayoutKind.Sequential)]
    public struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }
    [StructLayout(LayoutKind.Sequential)] public struct IO_COUNTERS { public ulong a, b, c, d, e, f; }
    [StructLayout(LayoutKind.Sequential)]
    public struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("user32.dll", SetLastError = true)] public static extern IntPtr SetWindowsHookEx(int idHook, HookProc fn, IntPtr hMod, uint threadId);
    [DllImport("user32.dll")] public static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")] public static extern IntPtr CallNextHookEx(IntPtr hhk, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandle(string name);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc fn, IntPtr lParam);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr hWnd, out RECT r);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern IntPtr SetParent(IntPtr child, IntPtr parent);
    [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr hWnd, int index, int value);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr CreateJobObject(IntPtr attrs, string name);
    [DllImport("kernel32.dll")] public static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint len);
    [DllImport("kernel32.dll")] public static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll")] public static extern bool TerminateJobObject(IntPtr job, uint exitCode);
    [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
}
