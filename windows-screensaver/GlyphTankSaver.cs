// Glyph Tank screensaver for Windows.
//
// A Windows screensaver is a program named *.scr. Windows starts it with /s to run, /p <window> to draw
// the little preview in Screen Saver Settings, and /c to show its settings.
//
// To run, this opens screensaver.html (installed next to this file) in Microsoft Edge, one fullscreen window
// per monitor. The page loads the newest game from GitHub, or the installed copy when offline, and starts the
// close-up camera on a fresh tank. Any key, click, scroll or mouse movement closes it: this program watches
// input for the whole session (Edge never sees the keypress that closes it) and ends every Edge process it
// started.
//
// Keeping Windows sign-in safe. The first time Edge starts in a brand-new profile, it checks whether the
// Windows password is blank by trying to sign in with one, and Windows counts that as a wrong password (ten
// lock the account). Edge remembers the answer in the profile's "Local State" file, together with when the
// Windows password last changed, and asks again whenever the password has changed since. So:
// - The screensaver never makes a profile. Each monitor has one kept profile (profiles\screen-1, screen-2, ...),
//   made once by the setup run: "Glyph Tank.scr" /setup, which gives each new profile a "Local State" that
//   already holds the answer (a seed file, /seed:<file>).
// - Before every start it checks each profile's remembered "password last changed" against Windows. If a
//   profile is missing or out of date, that monitor shows a note instead and Edge isn't opened there.
// - The setup run refuses too if the seed itself is out of date.
// - It never reads or changes the registry. Its settings live in settings.ini next to it.
//
// Options for testing: /test:<seconds> closes it by itself after that long, /shots saves screenshots at 8 and
// 30 seconds (%TEMP%\GlyphTankSaver-8.png, -30.png), /profiles:<folder> uses another profiles folder.
//
// Build: install.ps1 (uses the C# compiler that comes with Windows, nothing to download).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("Glyph Tank")]
[assembly: System.Reflection.AssemblyProduct("Glyph Tank screensaver")]
[assembly: System.Reflection.AssemblyVersion("1.1.0.0")]

static class Program
{
    public const string RemotePage = "https://crimisondust.github.io/glyph-tank/screensaver.html";
    public static readonly string Folder = Path.GetDirectoryName(Application.ExecutablePath);
    public static string ProfilesDir = Path.Combine(Folder, "profiles");
    public static string SeedFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @"kirisato-play\guard\edge-seed.json");
    public static int TestSeconds;
    public static bool Shots;

    [STAThread]
    static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        string first = args.Length > 0 ? args[0].Trim().ToLowerInvariant() : "/c";
        IntPtr parent = IntPtr.Zero;
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i].Trim(), low = a.ToLowerInvariant();
            if (low.StartsWith("/test:")) int.TryParse(a.Substring(6), out TestSeconds);
            else if (low == "/shots") Shots = true;
            else if (low.StartsWith("/profiles:")) ProfilesDir = a.Substring(10).Trim('"');
            else if (low.StartsWith("/seed:")) SeedFile = a.Substring(6).Trim('"');
        }
        string num = first.Length > 3 && first[2] == ':' ? first.Substring(3) : args.Length > 1 ? args[1] : "";
        long h;
        if (long.TryParse(num, out h)) parent = new IntPtr(h);

        if (first == "/setup") Saver.Run(true);
        else if (first.StartsWith("/s")) Saver.Run(false);
        else if (first.StartsWith("/p")) { if (parent != IntPtr.Zero) Application.Run(new PreviewForm(parent)); }
        else Application.Run(new SettingsForm());
    }

    // settings.ini: one "name=1" line per setting that's on
    static string SettingsFile { get { return Path.Combine(Folder, "settings.ini"); } }

    public static bool Setting(string name)
    {
        try
        {
            foreach (var line in File.ReadAllLines(SettingsFile))
                if (line.Trim().Equals(name + "=1", StringComparison.OrdinalIgnoreCase)) return true;
        }
        catch { }
        return false;
    }

    public static void SaveSettings(bool names, bool night)
    {
        File.WriteAllText(SettingsFile, "names=" + (names ? 1 : 0) + "\r\nnight=" + (night ? 1 : 0) + "\r\n");
    }
}

// Is it safe to start Edge with this profile, without it trying a blank Windows password?
static class EdgeSafety
{
    // Edge's note: is the Windows password blank, and when did it last change (microseconds since 1601)
    static readonly Regex Blank = new Regex("\"os_password_blank\"\\s*:\\s*(true|false)");
    static readonly Regex Changed = new Regex("\"os_password_last_changed\"\\s*:\\s*\"?(\\d+)");

    // When Windows says the password last changed, the same way Edge works it out (now minus its age).
    public static DateTime? WindowsPasswordChanged()
    {
        IntPtr buf;
        if (Native.NetUserGetInfo(null, Environment.UserName, 1, out buf) != 0 || buf == IntPtr.Zero) return null;
        try
        {
            int age = Marshal.ReadInt32(buf, IntPtr.Size * 2);   // USER_INFO_1.usri1_password_age, in seconds
            return DateTime.UtcNow.AddSeconds(-age);
        }
        finally { Native.NetApiBufferFree(buf); }
    }

    // null when the file holds a note that matches Windows today; otherwise why not
    public static string Problem(string localState)
    {
        string text;
        try { text = File.ReadAllText(localState); }
        catch { return "missing"; }
        Match b = Blank.Match(text), c = Changed.Match(text);
        if (!b.Success || !c.Success) return "no password note";
        if (b.Groups[1].Value != "false") return "note says the password is blank";
        DateTime? win = WindowsPasswordChanged();
        if (win == null) return "Windows didn't say when the password changed";
        DateTime noted;
        try { noted = DateTime.FromFileTimeUtc(long.Parse(c.Groups[1].Value) * 10); }
        catch { return "unreadable password note"; }
        double gap = Math.Abs((noted - win.Value).TotalSeconds);
        return gap <= 120 ? null : "the Windows password changed since setup";
    }
}

static class Saver
{
    static readonly List<Form> covers = new List<Form>();
    static readonly Dictionary<int, Process> edges = new Dictionary<int, Process>();
    static readonly Dictionary<int, IntPtr> windows = new Dictionary<int, IntPtr>();
    static IntPtr job, kbHook, mouseHook;
    static Native.HookProc kbProc, mouseProc;   // kept here so they aren't garbage collected
    static Point? mouseStart;
    static int startTick;
    static bool quitting;
    static readonly string logPath = Path.Combine(Path.GetTempPath(), "GlyphTankSaver.log");
    public static void Log(string m) { try { File.AppendAllText(logPath, DateTime.Now.ToString("HH:mm:ss.fff") + " " + m + "\r\n"); } catch { } }

    public static void Run(bool setup)
    {
        bool fresh;
        using (var mutex = new Mutex(true, "GlyphTankScreensaver", out fresh))
        {
            if (!fresh) return;
            try { File.Delete(logPath); } catch { }
            Log((setup ? "setup" : "start") + ", test " + Program.TestSeconds);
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
            if (edge == null) for (int i = 0; i < covers.Count; i++) ShowNote(i, "Glyph Tank needs Microsoft Edge to run.");
            else if (!setup || MakeProfiles()) StartEdges(edge);

            var poll = new System.Windows.Forms.Timer { Interval = 200 };
            poll.Tick += (o, e) => Poll();
            poll.Start();
            if (Program.Shots)
                foreach (int at in new[] { 8, 30 })
                {
                    if (Program.TestSeconds > 0 && at >= Program.TestSeconds) continue;
                    int when = at;
                    var shot = new System.Windows.Forms.Timer { Interval = when * 1000 };
                    shot.Tick += (o, e) => { shot.Stop(); Screenshot(Path.Combine(Path.GetTempPath(), "GlyphTankSaver-" + when + ".png")); };
                    shot.Start();
                }
            if (Program.TestSeconds > 0)
            {
                var t = new System.Windows.Forms.Timer { Interval = Program.TestSeconds * 1000 };
                t.Tick += (o, e) => Quit();
                t.Start();
            }

            Application.Run();
            Log("loop ended");
            Cleanup();
            Log("cleaned up");
        }
    }

    static string ProfileOf(int i) { return Path.Combine(Program.ProfilesDir, "screen-" + (i + 1)); }

    // The setup run: give each monitor a kept profile whose "Local State" already holds Edge's password note.
    static bool MakeProfiles()
    {
        string problem = EdgeSafety.Problem(Program.SeedFile);
        if (problem != null)
        {
            Log("setup refused, seed: " + problem);
            for (int i = 0; i < covers.Count; i++)
                ShowNote(i, "Glyph Tank setup stopped: the seed file isn't safe to use (" + problem + ").\n\nNo profile was made and Edge wasn't opened.");
            return false;
        }
        for (int i = 0; i < covers.Count; i++)
        {
            string dir = ProfileOf(i), state = Path.Combine(dir, "Local State");
            if (EdgeSafety.Problem(state) == null) { Log("profile " + (i + 1) + " already fine"); continue; }
            DeleteDir(dir);
            Directory.CreateDirectory(dir);
            File.Copy(Program.SeedFile, state);
            Log("profile " + (i + 1) + " made from the seed");
        }
        return true;
    }

    static void StartEdges(string edge)
    {
        string html = Path.Combine(Program.Folder, "screensaver.html");
        string page = File.Exists(html) ? new Uri(html).AbsoluteUri : Program.RemotePage;
        var q = new List<string>();
        if (Program.Setting("names")) q.Add("names=1");
        if (Program.Setting("night")) q.Add("night=1");
        if (q.Count > 0) page += "?" + string.Join("&", q.ToArray());

        job = Native.CreateJobObject(IntPtr.Zero, null);
        var info = new Native.JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        info.BasicLimitInformation.LimitFlags = Native.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
        int len = Marshal.SizeOf(info);
        IntPtr p = Marshal.AllocHGlobal(len);
        Marshal.StructureToPtr(info, p, false);
        Native.SetInformationJobObject(job, 9, p, (uint)len);
        Marshal.FreeHGlobal(p);

        for (int i = 0; i < covers.Count; i++)
        {
            string profile = ProfileOf(i);
            // never let Edge make or use a profile that would try a blank Windows password
            string problem = EdgeSafety.Problem(Path.Combine(profile, "Local State"));
            if (problem != null)
            {
                Log("screen " + (i + 1) + " refused: " + problem);
                ShowNote(i, problem == "missing"
                    ? "Glyph Tank isn't set up for this screen.\nIt needs its setup run once (see its README)."
                    : "Glyph Tank needs its setup run again:\n" + problem + ".");
                continue;
            }
            Rectangle b = covers[i].Bounds;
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
                Log("edge on screen " + (i + 1) + ", pid " + proc.Id + ", in job: " + inJob);
                edges[i] = proc;
            }
            catch (Exception ex) { ShowNote(i, "Glyph Tank could not start Edge.\n" + ex.Message); }
        }
    }

    // Once an Edge window is up on a monitor, put it on top and lift that monitor's black cover.
    static void Poll()
    {
        if (quitting) return;
        bool any = false, alive = false;
        foreach (var kv in edges) { any = true; try { if (!kv.Value.HasExited) alive = true; } catch { } }
        if (any && !alive) { Quit(); return; }
        foreach (var kv in edges)
        {
            int i = kv.Key;
            if (windows.ContainsKey(i)) continue;
            int pid; try { pid = kv.Value.Id; } catch { continue; }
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
            windows[i] = found;
            Log("window up on screen " + (i + 1));
            Native.SetWindowPos(found, Native.HWND_TOPMOST, want.X, want.Y, want.Width, want.Height, Native.SWP_SHOWWINDOW);
            if (i == 0 || !windows.ContainsKey(0)) Native.SetForegroundWindow(found);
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
        t.Tick += (o, e) => { t.Stop(); Application.ExitThread(); };
        t.Start();
    }

    static void Cleanup()
    {
        if (kbHook != IntPtr.Zero) Native.UnhookWindowsHookEx(kbHook);
        if (mouseHook != IntPtr.Zero) Native.UnhookWindowsHookEx(mouseHook);
        foreach (var f in covers) { try { f.Close(); } catch { } }
        // Close Edge politely first, so it finishes writing its kept profile, then make sure everything has ended.
        foreach (var h in windows.Values) { Native.ShowWindow(h, 0); Native.PostMessage(h, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero); }
        var until = DateTime.Now.AddSeconds(4);
        foreach (var p in edges.Values)
        {
            try { int left = (int)(until - DateTime.Now).TotalMilliseconds; if (left > 0) p.WaitForExit(left); } catch { }
        }
        if (job != IntPtr.Zero) Log("job ended: " + Native.TerminateJobObject(job, 0));
        foreach (var p in edges.Values)   // in case Edge left the job
        {
            try
            {
                if (p.HasExited) continue;
                var tk = Process.Start(new ProcessStartInfo("taskkill.exe", "/F /T /PID " + p.Id) { UseShellExecute = false, CreateNoWindow = true });
                tk.WaitForExit(5000);
            }
            catch { }
        }
        foreach (var p in edges.Values) { try { p.WaitForExit(3000); } catch { } }
        Log("edges closed");
        if (job != IntPtr.Zero) Native.CloseHandle(job);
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

    static void ShowNote(int i, string text)
    {
        if (i >= covers.Count) return;
        var l = new Label { Text = text + "\n\nMove the mouse to close.", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = Color.FromArgb(90, 140, 140), Font = new Font("Consolas", 12f) };
        covers[i].Controls.Clear();
        covers[i].Controls.Add(l);
    }

    static string FindEdge()
    {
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
        var names = new CheckBox { AutoSize = true, Text = "Show each fish's name when the camera moves to it", Checked = Program.Setting("names") };
        var night = new CheckBox { AutoSize = true, Text = "Follow the real clock (the tank goes dark at night)", Checked = Program.Setting("night") };
        flow.Controls.Add(names); flow.Controls.Add(night);
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Margin = new Padding(0, 14, 0, 0) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Margin = new Padding(8, 14, 0, 0) };
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
        buttons.Controls.Add(ok); buttons.Controls.Add(cancel);
        flow.Controls.Add(buttons);
        Controls.Add(flow);
        AcceptButton = ok; CancelButton = cancel;
        ok.Click += (o, e) =>
        {
            try { Program.SaveSettings(names.Checked, night.Checked); }
            catch (Exception ex) { MessageBox.Show("Couldn't save the settings: " + ex.Message, Text); }
            Close();
        };
    }
}

static class Native
{
    public const int WH_KEYBOARD_LL = 13, WH_MOUSE_LL = 14, WM_MOUSEMOVE = 0x0200;
    public const uint WM_CLOSE = 0x0010;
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
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int cmd);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern IntPtr SetParent(IntPtr child, IntPtr parent);
    [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr hWnd, int index, int value);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr CreateJobObject(IntPtr attrs, string name);
    [DllImport("kernel32.dll")] public static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint len);
    [DllImport("kernel32.dll")] public static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll")] public static extern bool TerminateJobObject(IntPtr job, uint exitCode);
    [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
    // only reads how many seconds ago the Windows password last changed; never reads the password itself
    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)] public static extern int NetUserGetInfo(string server, string user, int level, out IntPtr buf);
    [DllImport("netapi32.dll")] public static extern int NetApiBufferFree(IntPtr buf);
}
