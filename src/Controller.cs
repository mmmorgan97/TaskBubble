using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using IOPath = System.IO.Path;
using SD = System.Drawing;
using WF = System.Windows.Forms;

namespace TaskBubble
{
    // ---------------------------------------------------------------- folders
    public static class Shell
    {
        [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")] class OpenDialog { }
        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IItem
        {
            void BindToHandler(IntPtr a, ref Guid b, ref Guid c, out IntPtr d);
            void GetParent(out IItem i);
            void GetDisplayName(uint kind, [MarshalAs(UnmanagedType.LPWStr)] out string name);
        }
        [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDialog
        {
            [PreserveSig] int Show(IntPtr parent);
            void SetFileTypes(uint n, IntPtr f);
            void SetFileTypeIndex(uint i);
            void GetFileTypeIndex(out uint i);
            void Advise(IntPtr p, out uint c);
            void Unadvise(uint c);
            void SetOptions(uint o);
            void GetOptions(out uint o);
            void SetDefaultFolder(IItem i);
            void SetFolder(IItem i);
            void GetFolder(out IItem i);
            void GetCurrentSelection(out IItem i);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string s);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string s);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string s);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string s);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string s);
            void GetResult(out IItem i);
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr bc, ref Guid iid, out IItem item);

        static IDialog NewDialog(string start, bool file)
        {
            var d = (IDialog)new OpenDialog();
            uint o; d.GetOptions(out o);
            d.SetOptions(o | 0x40 | (file ? 0x1000u : 0x20u));   // real paths only; a file that exists, or a folder
            d.SetTitle(file ? Tr.T("اختار ملف التاسك", "Choose the task's file") : Tr.T("اختار فولدر التاسك", "Choose the task's folder"));
            if (!string.IsNullOrEmpty(start) && File.Exists(start)) start = IOPath.GetDirectoryName(start);
            Guid iid = typeof(IItem).GUID; IItem at;
            if (!string.IsNullOrEmpty(start) && SHCreateItemFromParsingName(start, IntPtr.Zero, ref iid, out at) == 0) d.SetFolder(at);
            return d;
        }

        public static bool PickerWorks() { return NewDialog(@"C:\Windows", false) != null && NewDialog(@"C:\Windows\win.ini", true) != null; }

        public static string Pick(IntPtr parent, string start, bool file)
        {
            IDialog d = NewDialog(start, file);
            if (d.Show(parent) != 0) return null;
            IItem r; d.GetResult(out r);
            string p; r.GetDisplayName(0x80058000, out p);
            return p;
        }

        // "Add task" on folders and on files of every type. Current user only, so no admin rights; removed again from the settings.
        public static readonly string[] Verbs = { @"Software\Classes\Directory\shell\TaskBubble", @"Software\Classes\*\shell\TaskBubble" };

        public static string MenuCommand(string exe) { return "\"" + exe + "\" --add \"%1\""; }

        static bool Has(string verb, string exe)
        {
            using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(verb + @"\command"))
                return k != null && (k.GetValue("") as string) == MenuCommand(exe);
        }

        public static bool MenuOn(string exe) { return Verbs.All(v => Has(v, exe)); }

        public static void SetMenu(string exe, bool on)
        {
            foreach (string v in Verbs)
            {
                if (!on) { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(v, false); continue; }
                using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(v))
                {
                    k.SetValue("", Tr.T("إضافة تاسك", "Add task"));
                    k.SetValue("Icon", "\"" + exe + "\"");
                    using (var c = k.CreateSubKey("command")) c.SetValue("", MenuCommand(exe));
                }
            }
        }

        // a shortcut stands for what it points to
        public static string Real(string path)
        {
            if (!path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return path;
            try
            {
                object w = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                object l = w.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, w, new object[] { path });
                string to = l.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, l, null) as string;
                if (!string.IsNullOrEmpty(to) && (File.Exists(to) || Directory.Exists(to))) return to;
            }
            catch (Exception) { }
            return path;
        }

        public static string Clean(string s) { return (s ?? "").Trim().Trim('"').Trim(); }

        // off the UI thread: a disconnected network drive can take seconds to answer
        public static void Open(string path, Action missing)
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    if (File.Exists(path)) path = Controller.Safe(path);       // a program is never started, its folder opens
                    if (Directory.Exists(path) || File.Exists(path)) { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); return; }
                }
                catch (System.ComponentModel.Win32Exception) { }
                missing();
            });
        }
    }

    // ---------------------------------------------------------------- behaviour
    public class Controller
    {
        // sizes in 96-dpi units; S turns them into pixels
        public const double MainD = 100, SmallD = 27, OpenD = 92, HoverD = 122, MainOpenD = 126, PlusD = 28;
        public enum Phase { Air, Fall, Rest }
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);

        public readonly double S;
        public readonly Store Store;
        public readonly Dictionary<string, Bubble> ById = new Dictionary<string, Bubble>();
        public readonly Bubble AddB, EmptyB;
        readonly List<Bubble> dying = new List<Bubble>();
        readonly DispatcherTimer timer;
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly Random rnd = new Random();
        public double AX, AY;                 // centre of the whole group
        double avx, avy, phase, lastTime, hoverFor, awayFor, cursorIdle, calm = 1;
        double sinceThrow = 10, onFloor, offX, offY;
        public Phase Now = Phase.Air;          // natural cycle: float, sink and bounce, lie still, until the cat comes
        double hopped = 9; WF.NotifyIcon tray;
        double airLeft = 9, airAge = 10, pull = 850;
        bool landed, sinking;                  // sinking: out of the air by itself, not thrown
        double sinkAge, sinkSpeed, sway;
        public readonly Cat Cat;
        public readonly Shade Shade;
        readonly List<Spray> sprays = new List<Spray>();
        Sense sense; Videos videos;
        public readonly Desk Desk;
        public List<Rect> Films = new List<Rect>();        // videos playing on the screen
        bool Shy { get { return Store.Shy && Store.Motion == 0 && Films.Count > 0; } }
        public readonly WorkLog Work;
        public string SheetPath { get { return IOPath.Combine(dir, "Work log.xlsx"); } }
        public bool Calm, Hushed;             // resting to save power / hidden while something fills the screen
        bool locked, overruled;
        Bubble lastMain;
        readonly List<double[]> trail = new List<double[]>();     // recent drag positions: time, x, y
        readonly string dir, dataPath;
        public readonly Dictionary<string, FolderWatch> Watches = new Dictionary<string, FolderWatch>();
        public readonly Dictionary<string, TaskLog> Logs = new Dictionary<string, TaskLog>();
        public bool Quiet;                    // self-test: move without drawing
        SD.Point lastCursor;
        public bool Expanded;
        public Bubble Hovered;
        List<Point> slots = new List<Point>();
        readonly List<Bubble> loose = new List<Bubble>();      // the small ones, while closed
        bool plusOnTop;
        List<TaskItem> slotTasks = new List<TaskItem>();
        bool dragging, modal;
        Bubble pressed;
        SD.Point pressAt;
        double grabX, grabY;
        DateTime oleDrag = DateTime.MinValue;
        Card card;

        public Controller(string dataFile)
        {
            using (var g = SD.Graphics.FromHwnd(IntPtr.Zero)) S = g.DpiX / 96.0;
            Store = Store.Load(dataFile);
            dataPath = IOPath.GetFullPath(dataFile);
            dir = IOPath.GetDirectoryName(dataPath);
            Work = WorkLog.Load(IOPath.Combine(dir, "worklog.json"));
            phase = rnd.NextDouble() * 100;
            var wa = WF.Screen.PrimaryScreen.WorkingArea;
            AX = Store.HasPos ? Store.CenterX * S : wa.Right - 220 * S;
            AY = Store.HasPos ? Store.CenterY * S : wa.Top + wa.Height / 2.0;
            KeepInside();
            Desk = new Desk(S); Cat = new Cat(S); Shade = new Shade(S);
            Veil.On = Store.Veil; Tr.En = Store.English;
            AddB = Make("+"); EmptyB = Make(null);
            timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(30) };
            timer.Tick += delegate { Tick(); };
        }

        public void Start()
        {
            Sync();
            lastTime = clock.Elapsed.TotalSeconds;
            lastCursor = WF.Cursor.Position;
            timer.Start();
            var ui = Dispatcher.CurrentDispatcher;
            Microsoft.Win32.SystemEvents.SessionSwitch += delegate(object o, Microsoft.Win32.SessionSwitchEventArgs e)
            {
                if (e.Reason == Microsoft.Win32.SessionSwitchReason.SessionLock) ui.BeginInvoke(new Action(delegate { locked = true; }));
                if (e.Reason == Microsoft.Win32.SessionSwitchReason.SessionUnlock) ui.BeginInvoke(new Action(delegate { locked = false; }));
            };
            sense = new Sense(delegate(Seen s) { ui.BeginInvoke(new Action(delegate { Observe(s, DateTime.UtcNow); })); });
            sense.Titles = Store.Auto || Store.Sheet;
            videos = new Videos(delegate(List<Rect> l) { ui.BeginInvoke(new Action(delegate { Films = l; })); });
            if (Work.Dirty) WriteSheet(false);
            ShowTray();
        }

        public Bubble MainBubble { get { var t = Store.Current(); return t == null ? EmptyB : ById[t.Id]; } }
        TaskItem TaskOf(Bubble b) { return Store.Open.FirstOrDefault(t => t.Id == b.TaskId); }
        IEnumerable<Bubble> All { get { return ById.Values.Concat(new[] { AddB, EmptyB }); } }
        List<TaskItem> Others() { return Store.Open.Where(t => t.Id != Store.CurrentId).OrderByDescending(t => t.LastActive).ToList(); }

        // ---- bubbles follow the task list
        Bubble Make(string id)
        {
            var b = new Bubble(id, MainOpenD * S * 1.06, AX, AY);
            var f = b.Form;
            f.MouseDown += delegate(object s, WF.MouseEventArgs e) { Down(b, e); };
            f.MouseMove += delegate { Move(b); };
            f.MouseUp += delegate(object s, WF.MouseEventArgs e) { Up(b, e); };
            f.DragEnter += delegate(object s, WF.DragEventArgs e) { Over(b, e); };
            f.DragOver += delegate(object s, WF.DragEventArgs e) { Over(b, e); };
            f.DragDrop += delegate(object s, WF.DragEventArgs e)
            {
                var files = e.Data.GetData(WF.DataFormats.FileDrop) as string[];
                if (files != null && files.Length > 0) Drop(b, files[0]);
            };
            return b;
        }

        public void Sync()
        {
            foreach (var t in Store.Open) if (!ById.ContainsKey(t.Id)) ById[t.Id] = Make(t.Id);
            var open = new HashSet<string>(Store.Open.Select(t => t.Id));
            foreach (string id in ById.Keys.Where(k => !open.Contains(k)).ToList())
            {
                ById[id].Bursting = true;
                dying.Add(ById[id]);
                ById.Remove(id);
            }
            SyncWatches();
        }

        // ---- geometry
        // asked for many times in one frame, so Windows is asked once per frame
        public Rect Area()
        {
            if (areaKnown && Math.Abs(AX - areaX) < 200 && Math.Abs(AY - areaY) < 200) return area;
            areaX = AX; areaY = AY; areaKnown = true;
            return area = AskArea();
        }

        Rect area; double areaX, areaY; bool areaKnown;

        Rect AskArea()
        {
            var a = WF.Screen.FromPoint(new SD.Point((int)AX, (int)AY)).WorkingArea;
            return new Rect(a.Left, a.Top, a.Width, a.Height);
        }

        void KeepInside()
        {
            Rect a = Area();
            double r = MainD / 2 * S;
            AX = Math.Max(a.Left + r, Math.Min(a.Right - r, AX));
            AY = Math.Max(a.Top + r, Math.Min(a.Bottom - r, AY));
        }

        // small ones hop off the edges by themselves
        void KeepIn(Bubble b)
        {
            Rect a = Area();
            double r = b.D / 2;
            if (b.X < a.Left + r) { b.X = a.Left + r; b.VX = Math.Abs(b.VX) * 0.6; }
            if (b.X > a.Right - r) { b.X = a.Right - r; b.VX = -Math.Abs(b.VX) * 0.6; }
            if (b.Y < a.Top + r) { b.Y = a.Top + r; b.VY = Math.Abs(b.VY) * 0.6; }
            if (b.Y > a.Bottom - r) { b.Y = a.Bottom - r; b.VY = -Math.Abs(b.VY) * 0.6; }
        }

        // places on rings around the main bubble, inside the screen, opening toward its middle
        public List<Point> Slots(int count)
        {
            Rect a = Area();
            double facing = Math.Atan2(a.Top + a.Height / 2 - AY, a.Left + a.Width / 2 - AX);
            double d = OpenD * S, gap = 12 * S, half = d / 2 + 4 * S;
            var res = new List<Point>();
            for (int ring = 0; ring < 9 && res.Count < count; ring++)
            {
                double r = MainOpenD * S / 2 + d / 2 + 12 * S + ring * (d + gap);
                int n = (int)Math.Floor(Math.PI / Math.Asin((d + gap) / (2 * r)));
                var cand = new List<KeyValuePair<double, Point>>();
                for (int i = 0; i < n; i++)
                {
                    double off = 2 * Math.PI * i / n;
                    if (off > Math.PI) off -= 2 * Math.PI;
                    var p = new Point(AX + r * Math.Cos(facing + off), AY + r * Math.Sin(facing + off));
                    if (p.X - half >= a.Left && p.X + half <= a.Right && p.Y - half >= a.Top && p.Y + half <= a.Bottom)
                        cand.Add(new KeyValuePair<double, Point>(Math.Abs(off), p));
                }
                res.AddRange(cand.OrderBy(k => k.Key).Select(k => k.Value).Take(count - res.Count));
            }
            return res;
        }

        // it and the mouse push each other away; with Ctrl it can be caught
        public bool Repels { get { return Store.Polite && Store.Motion == 0 && Store.Open.Any(); } }

        // ---- one frame
        void Tick()
        {
            double now = clock.Elapsed.TotalSeconds, dt = Math.Min(0.05, now - lastTime);
            lastTime = now;
            bool fast = dragging || Expanded || avx * avx + avy * avy > 3600 * S * S;
            bool off = Hushed || locked;
            var cur = WF.Cursor.Position;
            bool lazy = Calm && Now == Phase.Rest && !Frozen && sprays.Count == 0 && (!Cat.Visible || Cat.State == Cat.Mood.Nap) && Math.Abs(cur.X - AX) + Math.Abs(cur.Y - AY) > 330 * S;
            var want = TimeSpan.FromMilliseconds(off ? 300 : fast ? 15 : lazy ? 100 : 30);      // smooth when it moves, cheap when it rests
            if (timer.Interval != want) timer.Interval = want;
            if (off) return;
            if (Repels) Desk.Feed(now, cur, WF.Control.MouseButtons != WF.MouseButtons.None, Desk.Ctrl(), Desk.LastInput(), delegate { return pressed != null || (DateTime.UtcNow - oleDrag).TotalMilliseconds < 400 || Desk.Ours(cur) || All.Any(b => b.Hit(cur.X, cur.Y, 4 * S)); },
                delegate { return All.Any(b => b.Hit(cur.X, cur.Y, 8 * S)); }, delegate { return Desk.Files(cur); });
            else if (Desk.Pinned) Desk.Clear();
            Frame(now, dt, cur, WF.Control.MouseButtons != WF.MouseButtons.None);
        }

        public void Frame(double now, double dt, SD.Point cur, bool button)
        {
            areaKnown = false;
            double moved = Math.Abs(cur.X - lastCursor.X) + Math.Abs(cur.Y - lastCursor.Y);
            lastCursor = cur;
            cursorIdle = moved > 1 ? 0 : cursorIdle + dt;

            Hover(cur, dt, button);
            Settle();
            MoveAnchor(now, dt, cur);
            bool still = Now == Phase.Rest && !Frozen && !dragging && Store.Motion == 0 && Store.Cat && !tight;
            if (!Store.Cat || Store.Motion != 0 || tight || Shy && (Cat.X < home.Left + 38 * S || Cat.X > home.Right - 38 * S)) Cat.Dismiss();      // it does not sit on the video either
            Cat.Sleepy = Calm;
            Cat.Falling = Now == Phase.Fall && sinking && !Frozen && !dragging && Store.Motion == 0 && Store.Cat && !Calm && !tight;
            Cat.Bounced = landed;
            Cat.Stroke(!button && cursorIdle < 0.4 && Cat.Under(cur.X, cur.Y, Area().Bottom), dt);
            int blow = Cat.Step(dt, AX, AY, MainD / 2 * S, still, home);
            if (blow != 0) Struck(blow);
            if (!Quiet) Cat.Show(Area().Bottom);
            Targets(now);

            Bubble main = MainBubble;
            if (main != lastMain)
            {
                offX = lastMain == null ? 0 : main.X - AX; offY = lastMain == null ? 0 : main.Y - AY;   // glide in from where it was
                if (lastMain != null) lastMain.Squash = 0;
                lastMain = main;
            }
            double fade = Math.Exp(-dt * 8);
            offX *= fade; offY *= fade;
            Rect all = Area();
            Drift(now, dt, main);
            foreach (var b in All)
            {
                if (loose.Contains(b)) b.Step(dt, 0, 0);
                else b.Step(dt, Expanded ? 110 : Now != Phase.Air ? 60 : 34, Expanded ? 0.7 : 0.5);
                if (b == main) {
                    b.X = AX + offX; b.Y = AY + offY; b.VX = avx; b.VY = avy;
                    if (b.D > MainD * S * 1.04)        // opened up: lift it so it does not sink into the taskbar
                    {
                        double m = b.D / 2 + 1;
                        b.X = Math.Max(all.Left + m, Math.Min(all.Right - m, b.X)); b.Y = Math.Max(all.Top + m, Math.Min(all.Bottom - m, b.Y));
                    }
                }
                else KeepIn(b);
                if (Quiet) continue;
                Relabel(b, b == main);
                b.Draw(now);
            }
            if (Expanded && !plusOnTop && !Quiet && AddB.Form.Visible) { main.Form.Below(AddB.Form.Handle); plusOnTop = true; }
            if (!Quiet) Shade.Show(main.X, all.Bottom, all.Bottom - main.Y - main.D / 2, main.D, main.Form.Handle);
            for (int i = sprays.Count - 1; i >= 0; i--)
            {
                sprays[i].Step(dt);
                if (!Quiet && !sprays[i].Gone) sprays[i].Show();
                if (sprays[i].Gone) { sprays[i].Dispose(); sprays.RemoveAt(i); }
            }
            for (int i = dying.Count - 1; i >= 0; i--)
            {
                var b = dying[i];
                b.TX = b.X; b.TY = b.Y; b.TD = b.D;
                b.Step(dt, 30, 1);
                if (!Quiet) b.Draw(now);
                if (b.Gone) { b.Dispose(); dying.RemoveAt(i); }
            }
        }

        public const double HoverWait = 2;         // seconds the mouse stands on it before it opens

        void Hover(SD.Point cur, double dt, bool button)
        {
            bool ole = (DateTime.UtcNow - oleDrag).TotalMilliseconds < 400;
            if (modal || dragging) { awayFor = 0; return; }
            if (sinceThrow < 0.8) { Hovered = null; hoverFor = 0; return; }     // just let go: don't catch it again
            // stay on the same bubble until the mouse really leaves it, so growing ones don't fight
            if (Expanded && AddB.Hit(cur.X, cur.Y, 2 * S)) Hovered = AddB;       // it lies on the big one, so it goes first
            else if (Hovered == null || Hovered == AddB || !Hovered.Hit(cur.X, cur.Y, 4 * S) || (!ById.ContainsValue(Hovered) && Hovered != AddB && Hovered != EmptyB))
            {
                var was = Hovered;
                Hovered = All.Where(b => b.Hit(cur.X, cur.Y, 0)).OrderBy(b => (cur.X - b.X) * (cur.X - b.X) + (cur.Y - b.Y) * (cur.Y - b.Y)).FirstOrDefault();
                if (Expanded && Hovered != null && Hovered != was) Hovered.Energy = Math.Max(Hovered.Energy, 0.6);
            }
            if (!Expanded)
            {
                if (Repels && !Desk.Pinned && !ole) { hoverFor = 0; return; }
                // only when the mouse came to the bubble, not when the bubble floated under a resting mouse
                if (Hovered != null && (cursorIdle < 0.5 || hoverFor > 0) && (!button || ole)) hoverFor += dt; else hoverFor = 0;
                if (hoverFor > (ole ? 0.16 : Repels ? 0.35 : HoverWait)) Expand();          // a file being dragged needs the small ones at once
            }
            else
            {
                double r = 34 * S;
                bool near = ole || All.Any(b => b.Hit(cur.X, cur.Y, r));
                awayFor = near ? 0 : awayFor + dt;
                if (awayFor > 0.5) Collapse();
            }
        }

        const double Springy = 30;       // how hard the skin pushes back (rad/s)

        void DragTo(SD.Point c)
        {
            AX = c.X + grabX; AY = c.Y + grabY;
            trail.Add(new[] { clock.Elapsed.TotalSeconds, AX, AY });
            if (trail.Count > 60) trail.RemoveAt(0);
        }

        // speed of the hand over the last tenth of a second before letting go
        public static Point Fling(List<double[]> t)
        {
            if (t.Count < 2) return new Point();
            var end = t[t.Count - 1];
            var start = t.First(p => end[0] - p[0] <= 0.10);
            double dt = end[0] - start[0];
            return dt < 0.012 ? new Point() : new Point((end[1] - start[1]) / dt, (end[2] - start[2]) / dt);
        }

        public void Throw(double vx, double vy)
        {
            double v = Math.Sqrt(vx * vx + vy * vy), max = 2600 * S, k = v > max ? max / v : 1;
            avx = vx * k; avy = vy * k;
            Now = Phase.Fall; pull = 850; landed = true; sinking = false;        // out of the hand it behaves like a ball
            Desk.Release(); sinceThrow = 0; calm = 1; Hovered = null; hoverFor = 0;
            foreach (var x in All) x.Energy = 1;
        }

        void MoveAnchor(double now, double dt, SD.Point cur)
        {
            Bubble main = MainBubble;
            if (dragging)
            {
                Point v = trail.Count > 1 && clock.Elapsed.TotalSeconds - trail[trail.Count - 1][0] < 0.08 ? Fling(trail) : new Point();
                avx = v.X; avy = v.Y;
                main.Squash *= Math.Exp(-dt * 12);
                return;
            }
            sinceThrow += dt;
            bool frozen = Frozen;
            double dx = AX - cur.X, dy = AY - cur.Y, dist = Math.Sqrt(dx * dx + dy * dy) + 1;
            // someone is coming to grab it: slow motion
            bool coming = (!Repels || Desk.Pinned) && sinceThrow > 1.5 && cursorIdle < 0.4 && dist < (MainD / 2 + 110) * S;
            calm += ((coming ? 0.35 : 1) - calm) * Math.Min(1, dt * 7);

            Rect a = Area();
            double r = MainD / 2 * S, t = now + phase, wx = 0, wy = 0;
            bool free = Store.Motion == 0;
            if (Shy && !tight) a = home;
            airAge += dt;
            // on a video: down to the taskbar and out to its side. Beside it life goes on, as if the screen ended where the video begins.
            double to = AX; bool go = false;
            if (tight && !frozen)
            {
                airLeft = 0;
                to = Math.Max(home.Left + r, Math.Min(home.Right - r, AX)); go = Math.Abs(to - AX) > 2 * S;
                if (go && Now == Phase.Rest) { Now = Phase.Fall; pull = 850; landed = true; sinking = false; }
            }
            // in the way of the work: off to the side
            Point clear = new Point(); bool aside = false, quick = false; hopped += dt;
            if (free && !tight && !frozen && sinceThrow > 1.2)
            {
                bool level = Now != Phase.Air, can = Desk.Aside(now, AX, AY, a, r, level, out clear);
                // the only way out leads past the mouse: up and over it
                if (level && hopped > 1.5 && Desk.Spots(now).Any(p => p.RX < 201 * S && p.At(AX, AY, 0) < 0.95 && (!can || (p.X - AX) * (clear.X - AX) > 0)))
                {
                    hopped = 0; can = false;
                    Lift((a.Left + a.Width / 2 > AX ? 1 : -1) * 60 * S, -520 * S);
                }
                if (!can) { }
                else if (Now == Phase.Air) aside = true;
                else { quick = true; to = clear.X; go = Math.Abs(to - AX) > 2 * S; if (go && Now == Phase.Rest) { Now = Phase.Fall; pull = 850; landed = true; sinking = false; } }
            }
            if (free && Now == Phase.Air && !frozen && (airLeft -= dt) <= 0) 
            {
                // a little different every time: slower or quicker, straighter or swaying, softer or bouncier
                Now = Phase.Fall; landed = false; sinking = true; sinkAge = 0;
                sinkSpeed = 125 + 75 * rnd.NextDouble(); sway = 22 + 40 * rnd.NextDouble(); pull = 230 + 170 * rnd.NextDouble();
            }
            if (Now == Phase.Fall && sinking && !landed && !frozen) sinkAge += dt * calm;
            if (free && Now == Phase.Air)
            {
                // slow changing breeze, with a little rise and fall on top
                wx = (Math.Sin(t * 0.13) + 0.7 * Math.Sin(t * 0.071 + 2.1) + 0.35 * Math.Sin(t * 0.41 + 0.5)) * 24 * S;
                wy = (0.8 * Math.Sin(t * 0.11 + 1.3) + 0.6 * Math.Sin(t * 0.063 + 4) + 0.7 * Math.Sin(t * 0.67)) * 19 * S;
                double edge = r + (SmallD + 100) * S;
                wx += Math.Max(0, 1 - (AX - a.Left) / edge) * 110 * S - Math.Max(0, 1 - (a.Right - AX) / edge) * 110 * S;
                wy += Math.Max(0, 1 - (AY - a.Top) / edge) * 110 * S - Math.Max(0, 1 - (a.Bottom - AY) / edge) * 110 * S;
                if (cursorIdle > 1.2 && dist < r + 60 * S) { wx += dx / dist * 46 * S; wy += dy / dist * 46 * S; }   // a resting mouse: float off politely
            }
            if (free && Now == Phase.Air)
            {
                foreach (var p in Desk.Spots(now))        // and it does not drift back there
                {
                    double at = p.At(AX, AY, 0), ex = AX - p.X, ey = AY - p.Y, el = Math.Sqrt(ex * ex + ey * ey) + 1;
                    if (at < 1.35) { wx += ex / el * (1.35 - at) * 200 * S; wy += ey / el * (1.35 - at) * 200 * S; }
                }
                if (aside)
                {
                    double ex = clear.X - AX, ey = clear.Y - AY, el = Math.Sqrt(ex * ex + ey * ey) + 0.01, v = Math.Min(750 * S, 80 * S + el * 5);
                    wx = ex / el * v; wy = ey / el * v;
                }
            }
            else if (!free) { wx = Math.Cos(t * 0.55) * 4 * S; wy = Math.Cos(t * 0.93) * 8 * S; }

            if (free && Now == Phase.Rest && a.Bottom - r - AY > 6 * S) { Now = Phase.Fall; pull = 850; landed = true; sinking = false; }   // the taskbar moved away

            const int steps = 5;
            double h = dt * (frozen ? 1 : calm) / steps, k = Springy * Springy, damp = 2 * (sinking ? 0.042 : 0.075) * Springy, limit = 0.3 * r;
            double sqx = 0, sqy = 0;
            for (int i = 0; i < steps; i++)
            {
                double fx, fy;
                if (frozen) { fx = -avx * 16; fy = -avy * 16; }
                else if (free && Now == Phase.Fall && sinking && !landed)
                {
                    // light as a real one: it starts down gently and settles, rocking from side to side
                    double ease = Math.Min(1, sinkAge / 2.4); ease = ease * ease * (3 - 2 * ease);
                    double side = Math.Max(0, 1 - (AX - a.Left) / (r + 90 * S)) - Math.Max(0, 1 - (a.Right - AX) / (r + 90 * S));
                    fx = ((Math.Sin(sinkAge * 1.7 + phase) * sway + side * 110) * S - avx) * 1.5;
                    fy = (sinkSpeed * (tight ? 1.7 : 1) * ease * (1 + 0.18 * Math.Sin(sinkAge * 2.6)) * S - avy) * 2.2;
                }
                else if (free && Now != Phase.Air)
                {
                    // sinking out of the air it is held back like a real bubble; after the first touch it bounces freely
                    fx = -avx * 0.22; fy = pull * S - avy * (landed ? tight ? 1.6 : 0.06 : 1.1);      // beside a video it settles without much bouncing
                    if (onFloor > 0.12) fx -= avx * 2.6;
                }
                else { double follow = aside ? 7 : airAge < 3.5 || sinceThrow < 3 ? 0.9 : 1.6; fx = (wx - avx) * follow; fy = (wy - avy) * follow; }

                if (go && quick && Now == Phase.Fall) fx = (Math.Sign(to - AX) * Math.Min(700 * S, 80 * S + Math.Abs(to - AX) * 5) - avx) * 8;
                else if (go && Now == Phase.Fall) fx = (Math.Sign(to - AX) * Math.Min(300 * S, 30 * S + Math.Abs(to - AX) * 2) - avx) * 4;

                // pressing into an edge squeezes the bubble, and the skin pushes it back out
                double left = Math.Max(0, a.Left + r - AX), right = Math.Max(0, AX - (a.Right - r));
                double up = Math.Max(0, a.Top + r - AY), down = Math.Max(0, AY - (a.Bottom - r));
                fx += (left - right) * k; fy += (up - down) * k;
                if (left + right > 0) fx -= avx * damp;
                if (up + down > 0) fy -= avy * damp;
                avx += fx * h; avy += fy * h;
                AX += avx * h; AY += avy * h;
                if (AX < a.Left + r - limit) { AX = a.Left + r - limit; avx = Math.Abs(avx) * 0.75; }
                if (AX > a.Right - r + limit) { AX = a.Right - r + limit; avx = -Math.Abs(avx) * 0.75; }
                if (AY < a.Top + r - limit) { AY = a.Top + r - limit; avy = Math.Abs(avy) * 0.75; }
                if (AY > a.Bottom - r + limit) { AY = a.Bottom - r + limit; avy = -Math.Abs(avy) * 0.75; }
                sqx = Math.Max(left, right) / r; sqy = Math.Max(up, down) / r;

                bool floor = down > 0;
                onFloor = floor ? onFloor + h : 0;
                if (floor && !landed) landed = true;
                if (free && Now == Phase.Fall && onFloor > 0.45 && Math.Abs(avx) < 14 * S) Now = Phase.Rest;
            }
            main.Squash = Math.Max(-0.27, Math.Min(0.27, sqy - sqx));
        }

        // The part of the screen beside the videos where it goes on living: 2. Too small for flying, only for lying on the taskbar: 1. None: 0.
        int Space(Rect a, out Rect room)
        {
            double r = MainD / 2 * S, m = 18 * S, at = AX; room = a;
            foreach (bool wide in new[] { true, false })
            {
                double high = wide ? 330 * S : 2 * r; var free = new List<Point> { new Point(a.Left, a.Right) };       // from, to
                var near = Films.Where(f => f.Bottom > a.Top && f.Top < a.Bottom && f.Right > a.Left && f.Left < a.Right).ToList();
                foreach (var f in near)
                    if (a.Bottom - f.Bottom - m < high) free = free.SelectMany(p => new[] { new Point(p.X, Math.Min(p.Y, f.Left - m)), new Point(Math.Max(p.X, f.Right + m), p.Y) }).Where(p => p.Y > p.X).ToList();
                free = free.Where(p => p.Y - p.X >= (wide ? 460 * S : 2 * r)).ToList();
                if (free.Count == 0) continue;
                var one = free.OrderBy(p => Math.Max(0, Math.Max(p.X + r - at, at - p.Y + r))).First();
                double top = a.Top; foreach (var f in near) if (f.Right + m > one.X && f.Left - m < one.Y && a.Bottom - f.Bottom - m >= high) top = Math.Max(top, f.Bottom + m);
                room = new Rect(one.X, top, one.Y - one.X, a.Bottom - top);
                return wide ? 2 : 1;
            }
            return 0;
        }

        Rect home; bool tight;             // where it may be now / no flying and no cat: a video needs the room, or it is still on its way out of one
        void Settle()
        {
            home = Area(); tight = false;
            if (!Shy || dragging || sinceThrow <= 3) return;
            double r = MainD / 2 * S * 0.68; Rect room; int fit = Space(home, out room);
            if (fit == 0) { tight = true; return; }
            home = room;
            tight = fit == 1 || AX < room.Left + r || AX > room.Right - r || AY < room.Top + r;
        }

        bool Frozen { get { return Expanded || modal || card != null || pressed != null || hoverFor > 0.35 || Desk.Pinned; } }     // a mouse just passing over does not stop it

        void Struck(int dir)
        {
            double a = rnd.NextDouble(), b = rnd.NextDouble();
            if (Cat.Kind == Cat.Trick.Header)
            {
                Lift((a * 2 - 1) * 90 * S, -(350 + 110 * b) * S);
                if (Cat.Again) airLeft = 2.2 + 2 * a;               // juggling: it comes straight back down
            }
            else if (Cat.Kind == Cat.Trick.Leap) Lift(dir * (90 + 190 * a) * S, -(430 + 170 * b) * S);
            else Lift(dir * (130 + 150 * a) * S, -(430 + 150 * b) * S);
        }

        // the cat's paw: up it goes, and then it just floats for a while
        public void Lift(double vx, double vy)
        {
            avx = vx; avy = vy;
            Now = Phase.Air; airAge = 0; airLeft = 14 + 16 * rnd.NextDouble();
            foreach (var x in All) x.Energy = 1;
        }

        void Targets(double now)
        {
            Bubble main = MainBubble;
            loose.Clear();
            foreach (var b in All) { b.TD = 0; b.TX = AX; b.TY = AY; }
            main.TX = AX; main.TY = AY; main.TD = (Expanded && main != EmptyB ? MainOpenD : MainD) * S;

            if (Expanded)
            {
                for (int i = 0; i < slots.Count; i++)
                {
                    Bubble b;
                    if (!ById.TryGetValue(slotTasks[i].Id, out b)) continue;
                    if (b == main) continue;
                    b.TX = slots[i].X; b.TY = slots[i].Y; b.TD = (b == Hovered ? HoverD : OpenD) * S;
                }
                // a small plus on the shoulder of the big one
                double rim = MainOpenD / 2 * S;
                AddB.TX = main.X + rim * 0.74; AddB.TY = main.Y - rim * 0.67; AddB.TD = (Hovered == AddB ? PlusD + 7 : PlusD) * S;
                if (Hovered != null && Hovered != main && Hovered != AddB && Hovered.TD > 0)
                {
                    double grow = (HoverD - OpenD) / 2 * S;
                    Push(Hovered, AX, AY, grow);
                    Rect a = Area();
                    double m = (HoverD / 2 + 4) * S;
                    Hovered.TX = Math.Max(a.Left + m, Math.Min(a.Right - m, Hovered.TX));
                    Hovered.TY = Math.Max(a.Top + m, Math.Min(a.Bottom - m, Hovered.TY));
                    foreach (var b in All)
                    {
                        if (b == Hovered || b == main || b == AddB || b.TD == 0) continue;
                        double dx = b.TX - Hovered.TX, dy = b.TY - Hovered.TY, d = Math.Sqrt(dx * dx + dy * dy), need = (HoverD + OpenD) / 2 * S + 6 * S;
                        if (d < need) Push(b, Hovered.TX, Hovered.TY, need - d);
                    }
                }
                return;
            }

            var others = Others();
            for (int i = 0; i < others.Count; i++)
            {
                var b = ById[others[i].Id];
                b.TD = (SmallD + 3 * Math.Sin(i * 1.9)) * S * (1 + 0.95 * Math.Sin(Math.PI / 2 * b.Pop));
                loose.Add(b);
            }
        }

        // The small ones are not fixed to anything: each drifts on its own breeze, stays roughly in the company of the
        // big one, trails behind when it moves off, and makes room for the others.
        void Drift(double now, double dt, Bubble main)
        {
            Rect a = Area();
            double crowd = Math.Sqrt(loose.Count), k = Math.Min(1, dt * 3);
            foreach (var b in loose)
            {
                if (Desk.Pinned) { double slow = Math.Exp(-dt * 14); b.VX *= slow; b.VY *= slow; continue; }
                double m = b.Mood * 40, dx = b.X - main.X, dy = b.Y - main.Y, dist = Math.Sqrt(dx * dx + dy * dy);
                if (dist < 1) { dx = Math.Cos(m); dy = Math.Sin(m); dist = 1; }
                double ux = dx / dist, uy = dy / dist;
                double near = (MainD * S + b.D) / 2 + 8 * S, far = near + (12 + b.Roam * (38 + 9 * crowd)) * S * (1 + 0.45 * Math.Sin(now * 0.31 + m));
                double round = 30 * S * Math.Sin(now * (0.11 + 0.10 * b.Roam) + m * 1.7);            // this way round for a while, then the other
                double wx = main.VX * 0.4 - uy * round + (Math.Sin(now * 0.57 + m) + 0.6 * Math.Sin(now * 1.13 + m * 2.3)) * 15 * S;
                double wy = main.VY * 0.4 + ux * round + (Math.Sin(now * 0.49 + m * 1.4) + 0.6 * Math.Sin(now * 0.97 + m * 3.1)) * 15 * S;
                double pull = dist > far ? -(dist - far) * 1.5 - Math.Max(0, dist - far - 60 * S) * 2.5 : dist < near ? Math.Min(300 * S, (near - dist) * 13) : 0;
                // the big one lies by the side of the screen and leaves no way past it there: up and out
                double most = (dx < 0 ? main.X - a.Left : a.Right - main.X) - b.D / 2;
                bool boxed = most < near && dy > -Math.Sqrt(Math.Max(0, near * near - most * most)) - 3 * S && dist < near + 40 * S;
                if (boxed) { wx = (dx < 0 ? -40 : 40) * S; wy = -95 * S; }
                else { wx += ux * pull; wy += uy * pull; }
                // in a crowd one can be held in its place by the others: after a few seconds it makes its way round, over the top
                b.HomeX += (dx - b.HomeX) * Math.Min(1, dt / 5); b.HomeY += (dy - b.HomeY) * Math.Min(1, dt / 5);
                bool still = Math.Abs(dx - b.HomeX) + Math.Abs(dy - b.HomeY) < 14 * S;
                b.Bored = Math.Max(0, Math.Min(9, b.Bored + (still ? dt : -1.5 * dt)));
                if (b.Bored > 4 && !boxed)
                {
                    double side = (uy > -0.8 ? dx > 0 : a.Right - main.X < main.X - a.Left) ? 1 : -1, go = Math.Min(30, (b.Bored - 4) * 10) * S;
                    wx += uy * side * go; wy -= ux * side * go;
                }
                foreach (var o in loose)
                {
                    if (o == b) continue;
                    double ox = b.X - o.X, oy = b.Y - o.Y, od = Math.Sqrt(ox * ox + oy * oy) + 0.01, room = (b.D + o.D) / 2 + 12 * S;
                    if (od < room) { double off = (room - od) * 6 + Math.Max(0, room - 10 * S - od) * 14; wx += ox / od * off; wy += oy / od * off; }     // firmer once they touch
                }
                if (!boxed && dist < near + 10 * S && b.Y + b.D / 2 > a.Bottom - 26 * S) { wx += (dx < 0 ? -1 : 1) * (70 * S + 9 * Math.Max(0, near - 8 * S - dist)); wy -= 55 * S; }      // never wedged between the big one and the taskbar
                bool film = false;
                if (Shy) foreach (var f in Films)
                {
                    double g = b.D / 2 + 20 * S, l = b.X - (f.Left - g), q = f.Right + g - b.X, t = b.Y - (f.Top - g), u = f.Bottom + g - b.Y;
                    if (l <= 0 || q <= 0 || t <= 0 || u <= 0) continue;
                    film = true;
                    // out on the side where the big one is
                    if (main.X < f.Left) wx = -Math.Min(260 * S, 40 * S + l * 8); else if (main.X > f.Right) wx = Math.Min(260 * S, 40 * S + q * 8);
                    else if (main.Y > f.Bottom) wy = Math.Min(260 * S, 40 * S + u * 8);
                }
                foreach (var p in Desk.Spots(now))
                {
                    double at = p.At(b.X, b.Y, 40 * S), ex = b.X - p.X, ey = b.Y - p.Y, el = Math.Sqrt(ex * ex + ey * ey) + 1;
                    if (at < 1) { film = true; wx = wx * 0.4 + ex / el * (60 + 520 * (1 - at)) * S; wy = wy * 0.4 + ey / el * (60 + 520 * (1 - at)) * S; }
                }
                double e = b.D / 2 + 16 * S;                                                          // light: it hardly touches the edges
                wx += Math.Max(0, a.Left + e - b.X) * 4 - Math.Max(0, b.X - (a.Right - e)) * 4;
                wy += Math.Max(0, a.Top + e - b.Y) * 4 - Math.Max(0, b.Y - (a.Bottom - e)) * 4;
                double kk = film || boxed || dist < near ? Math.Min(1, dt * 9) : k;
                b.VX += (wx - b.VX) * kk; b.VY += (wy - b.VY) * kk;
            }
        }

        // ---- folder history
        string LogFile(string id) { return IOPath.Combine(dir, "history", id + ".json"); }

        void SyncWatches()
        {
            foreach (string id in Watches.Keys.ToList())
            {
                var t = Store.Open.FirstOrDefault(x => x.Id == id);
                if (t != null && Watches[id].Target == t.Folder) continue;
                Watches[id].Dispose(); Watches.Remove(id);
            }
            foreach (var t in Store.Open)
            {
                if (string.IsNullOrEmpty(t.Folder) || Watches.ContainsKey(t.Id)) continue;
                TaskLog log;
                if (!Logs.TryGetValue(t.Id, out log)) Logs[t.Id] = log = TaskLog.Load(LogFile(t.Id));
                bool same = string.Equals(log.Folder, t.Folder, StringComparison.OrdinalIgnoreCase);
                DateTime since = same ? log.SeenUntil : DateTime.UtcNow.AddDays(-3);     // a new folder starts with its last three days
                if (!same) { log.Folder = t.Folder; log.Items.Clear(); log.Save(); }
                string id = t.Id;
                var ui = Dispatcher.CurrentDispatcher;
                FolderWatch w = null;
                w = new FolderWatch(t.Folder, since, dataPath, delegate(List<LogEntry> l, bool scan) { ui.BeginInvoke(new Action(delegate { Found(id, w, l, scan); })); },
                    delegate(string to) { ui.BeginInvoke(new Action(delegate { Moved(id, w, to); })); });
                Watches[t.Id] = w;
            }
        }

        // the task's one file has a new name: the task goes with it
        void Moved(string id, FolderWatch from, string to)
        {
            FolderWatch w; var t = Store.Tasks.FirstOrDefault(x => x.Id == id);
            if (t == null || !Watches.TryGetValue(id, out w) || w != from) return;
            if (t.Title == IOPath.GetFileNameWithoutExtension(t.Folder)) t.Title = IOPath.GetFileNameWithoutExtension(to);
            if (string.Equals(t.LastFile, t.Folder, StringComparison.OrdinalIgnoreCase)) t.LastFile = to;
            t.Folder = Logs[id].Folder = to;
            Logs[id].Save(); Store.Save();
            SyncWatches();
        }

        // one file, not a folder (known from the watch, so a network drive is never waited for)
        bool IsFile(TaskItem t)
        {
            FolderWatch w;
            return !string.IsNullOrEmpty(t.Folder) && Watches.TryGetValue(t.Id, out w) && w.Only != null;
        }

        void Found(string id, FolderWatch from, List<LogEntry> l, bool scan)
        {
            FolderWatch w;
            if (!Watches.TryGetValue(id, out w) || w != from) return;
            var log = Logs[id];
            // the catch-up scan may meet things already written down
            if (scan) l = l.Where(e => !log.Items.Any(x => string.Equals(x.Path, e.Path, StringComparison.OrdinalIgnoreCase) && x.Kind != "del" && Math.Abs((x.At - e.At).TotalSeconds) < 6)).ToList();
            if (l.Count == 0) return;
            log.Merge(l);
            Bubble b;
            if (ById.TryGetValue(id, out b)) b.Energy = Math.Max(b.Energy, 0.8);      // a small shiver
        }

        bool Touched(TaskItem t) { var e = Latest(t); return e != null && t.Added != null && e.At > t.Added; }
        LogEntry Latest(TaskItem t) { TaskLog l; return Logs.TryGetValue(t.Id, out l) ? l.Last : null; }
        DateTime LastUsed(TaskItem t) { var e = Latest(t); return e != null && e.At > t.LastActive ? e.At : t.LastActive; }

        public string LastChange(TaskItem t, bool roomy)
        {
            var e = Latest(t);
            if (e == null) return "";
            if (IsFile(t)) return HistoryCard.What(e) + " " + Ar.Ago(e.At);         // its name is known already
            string f = HistoryCard.FileOf(e), ext = IOPath.GetExtension(f);
            if (!roomy)
            {
                if (e.Kind != "many") f = IOPath.GetFileNameWithoutExtension(f);
                if (f.Length > 15) f = f.Substring(0, 14) + "…";
            }
            else if (f.Length > 20 && ext.Length < 7) f = f.Substring(0, 19 - ext.Length) + "…" + ext;
            return "\u202A" + f + "\u202C";      // file names read left to right, as in Explorer
        }

        public void Stop()
        {
            if (sense != null) sense.Stop();
            if (videos != null) videos.Stop();
            if (tray != null) { tray.Visible = false; tray.Dispose(); tray = null; }
            foreach (var w in Watches.Values) w.Dispose();
            foreach (string id in Watches.Keys) Logs[id].Save();
            Watches.Clear();
        }

        static void Push(Bubble b, double fx, double fy, double by)
        {
            double dx = b.TX - fx, dy = b.TY - fy, d = Math.Sqrt(dx * dx + dy * dy) + 0.001;
            b.TX += dx / d * by; b.TY += dy / d * by;
        }

        void Relabel(Bubble b, bool main)
        {
            var t = b == AddB || b == EmptyB ? null : TaskOf(b);
            string title, sub; double d; bool icons = false, alert = false;
            b.Film.Alert = 0;
            if (b == EmptyB) { title = Tr.T("ضيف أول تاسك", "Add your first task"); sub = Tr.T("اضغط هنا", "Click here"); d = MainD; if (!main) { b.Label = null; return; } }
            else if (b == AddB) { title = "+"; sub = null; d = Hovered == AddB ? PlusD + 7 : PlusD; if (!Expanded) return; }
            else if (main)
            {
                title = t.Title; d = Expanded ? MainOpenD : MainD;
                string more = !string.IsNullOrEmpty(t.Note) ? t.Note : LastChange(t, Expanded);
                sub = Ar.Worked(t.Secs, Touched(t)) + (more == "" ? "" : "\n" + more);
                icons = Expanded;
            }
            else
            {
                DateTime used = LastUsed(t);
                alert = Ar.Stale(used);
                if (alert) b.Film.Alert = 0.55f;
                if (!Expanded) return;           // small ones carry no words; the old label fades with size
                title = t.Title;
                sub = Ar.Worked(t.Secs, Touched(t));
                icons = b == Hovered;
                d = icons ? HoverD : OpenD;
                if (icons && !string.IsNullOrEmpty(t.Note)) sub += "\n" + t.Note;
                else if (icons && alert) sub += "\n" + Tr.T("منسي ", "Forgotten · ") + Ar.Ago(used);
            }
            bool folder = t != null && !string.IsNullOrEmpty(t.Folder), notes = t != null && !string.IsNullOrEmpty(t.Notes), logged = t != null && Logs.ContainsKey(t.Id) && Logs[t.Id].Last != null;
            bool file = t != null && IsFile(t);
            string key = file + "|" + d + "|" + title + "|" + sub + "|" + alert + icons + folder + notes + logged;
            if (b.Label == null || b.Label.Key != key) b.Label = Label.Make(key, d, S, title, sub, alert, icons, folder, notes, logged, file);
        }

        public void Expand()
        {
            if (Expanded || dragging || Store.Current() == null) return;
            slotTasks = Others();
            slots = Slots(slotTasks.Count);
            plusOnTop = false;
            Expanded = true;
            hoverFor = awayFor = 0;
        }

        public void Collapse() { Expanded = false; hoverFor = awayFor = 0; }

        // ---- mouse
        void Down(Bubble b, WF.MouseEventArgs e)
        {
            if (e.Button != WF.MouseButtons.Left) return;
            if (e.Clicks == 2 && b == MainBubble && b != EmptyB && Icon(b, WF.Cursor.Position) == 0) { pressed = null; Edit(TaskOf(b), false); return; }
            pressed = b; pressAt = WF.Cursor.Position;
            trail.Clear();
            grabX = AX - pressAt.X; grabY = AY - pressAt.Y;
        }

        void Move(Bubble b)
        {
            if (pressed != b) return;
            var c = WF.Cursor.Position;
            if (!dragging && b == MainBubble && Math.Abs(c.X - pressAt.X) + Math.Abs(c.Y - pressAt.Y) > 6)
            {
                dragging = true; Collapse(); CloseCard();
            }
            if (dragging) { DragTo(c); b.Energy = Math.Max(b.Energy, 0.5); }
        }

        void Up(Bubble b, WF.MouseEventArgs e)
        {
            if (e.Button == WF.MouseButtons.Right) { Menu(b); return; }
            bool click = pressed == b && !dragging;
            pressed = null;
            if (dragging)
            {
                DragTo(WF.Cursor.Position);
                dragging = false;
                Point v = Fling(trail);
                Throw(v.X, v.Y);
                SavePos();
                return;
            }
            if (click) Click(b, Icon(b, WF.Cursor.Position));
        }

        // 0 none, 1 folder, 2 notes, 3 what changed
        int Icon(Bubble b, SD.Point p)
        {
            if (b.Label == null || !b.Label.HasIcons) return 0;
            for (int i = 0; i < 3; i++)
            {
                Point at = Label.IconAt(b.Label.D, i);
                double dx = p.X - b.X - at.X, dy = p.Y - b.Y - at.Y;
                if (dx * dx + dy * dy < 14 * 14 * S * S) return i + 1;
            }
            return 0;
        }

        public void Click(Bubble b, int icon)
        {
            if (b == EmptyB || b == AddB) { OpenAdd(); return; }
            var t = TaskOf(b);
            if (t == null) return;
            if (icon == 1) OpenFolder(t);
            else if (icon == 2) Edit(t, true);
            else if (icon == 3) ShowHistory(t);
            else if (b != MainBubble) { if (Expanded) SwitchTo(t); else Expand(); }
        }

        void Over(Bubble b, WF.DragEventArgs e)
        {
            bool ok = e.Data.GetDataPresent(WF.DataFormats.FileDrop) && b != AddB && b != EmptyB;
            e.Effect = ok ? (e.AllowedEffect & WF.DragDropEffects.Link) != 0 ? WF.DragDropEffects.Link : WF.DragDropEffects.Copy : WF.DragDropEffects.None;
            oleDrag = DateTime.UtcNow;
        }

        // only the path is remembered; the file itself is never moved or copied
        public void Drop(Bubble b, string path)
        {
            var t = TaskOf(b);
            if (t == null) return;
            t.Folder = Shell.Real(path);
            b.Energy = 1;
            Store.Save();
            SyncWatches();
        }

        // ---- actions
        public void SwitchTo(TaskItem t)
        {
            var old = Store.Current();
            if (old != null) old.LastActive = DateTime.UtcNow;
            t.LastActive = DateTime.UtcNow;
            heldKey = matchKey;                    // the user's own choice stands while the same file stays open
            Store.CurrentId = t.Id;
            Store.Save();
            Collapse();
            foreach (var b in All) b.Energy = 1;
            if (old != null && old != t && Store.AskNote)
                ShowCard(new NoteCard(old, delegate(string v) { old.Note = v; Store.Save(); }));
        }

        public void Finish(TaskItem t)
        {
            Bubble b;
            if (ById.TryGetValue(t.Id, out b) && b.D >= 5) sprays.Add(new Spray(b.X, b.Y, b.D / 2, S));
            t.DoneAt = DateTime.UtcNow;
            if (Store.Sheet) Work.Finish(t);
            Removed();
            WriteSheet(false);
        }

        // ---- what the user is doing, told every two seconds
        DateTime lookAt = DateTime.MinValue, savedAt = DateTime.MinValue, waitingSince;
        double away, matchFor, apart; int looks;       // apart: seconds since its window was last in front
        string matchKey, heldKey, waiting;
        const double AwayAfter = 15 * 60;

        public void Observe(Seen s, DateTime now)
        {
            double gap = lookAt == DateTime.MinValue ? 0 : Math.Max(0, (now - lookAt).TotalSeconds), step = Math.Min(5, gap);
            lookAt = now; looks++;
            Calm = Store.Calm && s.Battery || s.Idle > 300;
            Rect spot; bool full = s.Full && Store.Cinema || Shy && Space(Area(), out spot) == 0;       // a video over nearly everything is as good as full screen
            if (!full) overruled = false;
            Hush(full && !overruled);
            if (videos != null)
            {
                videos.On = Store.Shy && Store.Motion == 0 && !locked && !s.Full;
                videos.Look(WF.Screen.FromPoint(new SD.Point((int)AX, (int)AY)).Bounds, Hushed ? new List<Rect>() : All.Where(b => b.D > 4).Select(b => new Rect(b.X - b.D * 0.7, b.Y - b.D * 0.7, b.D * 1.4, b.D * 1.4)).ToList());
            }

            // time without a touch waits: short, it was reading; longer, nobody was working and none of it counts
            if (held > 0)
            {
                if (locked || gap > 120 || s.Idle >= ReadFor) held = 0;
                else if (s.Idle < 30) { var h = Store.Tasks.FirstOrDefault(x => x.Id == heldId); if (h != null) Count(h, held, now); held = 0; }
            }

            Match m = null;
            bool own = s.Exe == "TaskBubble";
            if ((Store.Auto || Store.Sheet) && !locked && !own) m = Finder.Find(s, Watches, Store.CurrentId);
            if (m == null) { if (!own && (apart += step) > 10) { matchKey = null; matchFor = 0; } }     // a dialog or a notification passes; it does not start the count again
            else if (s.Idle < ReadFor) Working(m, step, s.Idle, now);

            // away: no keyboard or mouse, or the computer slept. Watching a film is not away.
            away = s.Full || Films.Count > 0 ? 0 : Math.Max(away, Math.Max(s.Idle, gap > 120 ? gap : 0));
            bool here = s.Idle < 20 && !locked;
            if (here)
            {
                bool atWork = m != null && m.TaskId == Store.CurrentId;
                if (looks == 3 && (Store.LastSeen == null || (now - Store.LastSeen.Value).TotalSeconds > AwayAfter)) Back(Tr.T("أهلاً بيك", "Welcome back"), now);
                else if (looks > 3 && away >= AwayAfter && !atWork) Back(Tr.T("رجعت بعد ", "Back after ") + Ar.Span(away), now);
                else if (waiting != null) { if (atWork || (now - waitingSince).TotalMinutes > 5) waiting = null; else Back(waiting, waitingSince); }
                away = 0;
                if (looks >= 3) Store.LastSeen = now;
            }
            if (here && looks >= 3 && (now - savedAt).TotalSeconds > 120) { savedAt = now; Store.Save(); }
            if ((now - loggedAt).TotalSeconds > 120) { loggedAt = now; if (looks > 3) { Work.Save(); if (Work.Dirty && (now - sheetAt).TotalSeconds > 280) WriteSheet(false); } }
        }

        // ---- hours of work, and the Excel file they go to
        const double ReadFor = 180;
        double held; string heldId;
        DateTime loggedAt = DateTime.MinValue, sheetAt = DateTime.MinValue;
        readonly object writing = new object();
        volatile bool busy;

        void Count(TaskItem t, double secs, DateTime now)
        {
            t.Worked(secs, now);
            if (Store.Sheet) Work.Add(t, secs, now);
        }

        // Open in Excel it cannot be changed; what is missing is added once it is closed.
        public void WriteSheet(bool now)
        {
            if (!Store.Sheet) return;
            if (now || sense == null)
            {
                var copy = Work.Copy(); bool ok;
                lock (writing) ok = Sheet.Write(SheetPath, copy);
                if (ok) { Work.Written(copy); sheetAt = DateTime.UtcNow; }
                Work.Save();
                return;
            }
            if (busy) return;
            busy = true;
            Work.Save();
            var ui = Dispatcher.CurrentDispatcher; var c = Work.Copy();
            ThreadPool.QueueUserWorkItem(delegate
            {
                bool ok = false;
                try { lock (writing) ok = Sheet.Write(SheetPath, c); }
                catch (Exception) { }
                busy = false;
                if (ok) ui.BeginInvoke(new Action(delegate { Work.Written(c); Work.Save(); sheetAt = DateTime.UtcNow; }));
            });
        }

        void Working(Match m, double step, double idle, DateTime now)
        {
            var t = Store.Open.FirstOrDefault(x => x.Id == m.TaskId);
            if (t == null) return;
            apart = 0;
            if (idle < 30) Count(t, step, now); else { if (heldId != t.Id) held = 0; heldId = t.Id; held += step; }
            t.LastActive = now;
            if (m.File != null) { t.LastFile = m.File; t.LastFileAt = now; }
            if (m.Key != matchKey) { matchKey = m.Key; matchFor = 0; if (m.Key != heldKey) heldKey = null; }
            else matchFor += step;
            // a few steady seconds, so passing through a window changes nothing
            if (!Store.Auto || t.Id == Store.CurrentId || matchFor < 5 || m.Key == heldKey || Frozen || dragging) return;
            Store.CurrentId = t.Id;
            Store.Save();
            foreach (var b in All) b.Energy = 1;
        }

        void Hush(bool on)
        {
            if (on == Hushed) return;
            Hushed = on;
            if (on) { Collapse(); HideAll(); } else foreach (var b in All) b.Energy = 1;
        }

        // the file to carry on with: the one last open, or the last one changed
        public string Unfinished(TaskItem t, out string when)
        {
            TaskLog l; LogEntry e = Logs.TryGetValue(t.Id, out l) ? l.Items.LastOrDefault(x => x.Kind == "new" || x.Kind == "mod" || x.Kind == "ren") : null;
            if (!string.IsNullOrEmpty(t.LastFile) && t.LastFileAt != null && (e == null || t.LastFileAt.Value.AddMinutes(10) >= e.At)) { when = Tr.T("آخر ملف كان مفتوح · ", "Last file you had open · ") + Ar.Ago(t.LastFileAt.Value); return t.LastFile; }
            if (e != null) { when = HistoryCard.What(e) + " " + Ar.Ago(e.At); return e.Path; }
            when = null;
            return null;
        }

        static readonly string[] programs = { ".exe", ".bat", ".cmd", ".com", ".ps1", ".vbs", ".js", ".wsf", ".msi", ".scr", ".lnk", ".reg", ".hta" };

        // documents open; for anything that would run, only its folder does
        public static string Safe(string path) { return programs.Contains((IOPath.GetExtension(path) ?? "").ToLowerInvariant()) ? IOPath.GetDirectoryName(path) : path; }

        void Back(string hello, DateTime since)
        {
            var t = Store.Current();
            if (!Store.Resume || t == null) { waiting = null; return; }
            if (Hushed || Frozen || dragging || Shy) { if (waiting == null) waitingSince = since; waiting = hello; return; }      // busy: a little later
            waiting = null;
            string when, file = Unfinished(t, out when), open = file != null ? Safe(file) : string.IsNullOrEmpty(t.Folder) ? null : t.Folder;
            TaskItem old = null;
            string day = DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            if (Store.NudgeDay != day) old = Others().Where(x => Ar.Stale(LastUsed(x))).OrderBy(x => LastUsed(x)).FirstOrDefault();
            if (old != null) Store.NudgeDay = day;
            ShowCard(new ResumeCard(hello, t, t.Note, file == null ? null : IOPath.GetFileName(file), when, t.Today() >= 60 ? Ar.Span(t.Today()) : null,
                open == null ? (Action)null : delegate { OpenPath(open); }, old, old == null ? null : Ar.Ago(LastUsed(old)), delegate { SwitchTo(old); }));
        }

        void Delete(TaskItem t)
        {
            modal = true;
            var r = MessageBox.Show(Tr.T("تمسح «", "Delete “") + t.Title + Tr.T("» نهائي؟", "” for good?"), Tr.T("مسح تاسك", "Delete task"), MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.No, Tr.Box);
            modal = false;
            if (r != MessageBoxResult.Yes) return;
            Store.Tasks.Remove(t);
            Removed();
            string h = LogFile(t.Id);
            Logs.Remove(t.Id);
            if (File.Exists(h)) File.Delete(h);      // its history goes with it
        }

        void Removed()
        {
            if (Store.Current() == null)
            {
                var next = Store.Open.OrderByDescending(x => x.LastActive).FirstOrDefault();
                Store.CurrentId = next == null ? null : next.Id;
            }
            Store.Save();
            Collapse();
            Sync();
        }

        public void AddTasks(string[] titles)
        {
            foreach (string s in titles) Store.Add(s);
            Store.Save();
            var had = new HashSet<string>(ById.Keys);
            Sync();
            foreach (var b in ById) if (!had.Contains(b.Key)) b.Value.Pop = 1;
        }

        // ---- folders sent from the Windows right-click menu wait here as small text files
        public static void Send(string dir, string folder)
        {
            string box = IOPath.Combine(dir, "inbox"), name = IOPath.Combine(box, DateTime.UtcNow.Ticks + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(box);
            File.WriteAllText(name + ".tmp", folder, new System.Text.UTF8Encoding(false));
            File.Move(name + ".tmp", name + ".txt");
        }

        public void TakeInbox()
        {
            string box = IOPath.Combine(dir, "inbox");
            if (!Directory.Exists(box)) return;
            var got = new List<string>();
            foreach (string f in Directory.GetFiles(box, "*.txt").OrderBy(x => x, StringComparer.Ordinal))
            {
                try { got.Add(File.ReadAllText(f, System.Text.Encoding.UTF8)); File.Delete(f); }
                catch (IOException) { }
            }
            if (got.Count > 0) AddFolders(got);
        }

        static string Bare(string p) { return Shell.Clean(p).TrimEnd('\\'); }

        public void AddFolders(List<string> folders)
        {
            var added = new List<TaskItem>(); TaskItem known = null;
            foreach (string raw in folders)
            {
                string path = Shell.Real(Shell.Clean(raw)), bare = Bare(path);
                if (bare.Length == 0) continue;
                var same = Store.Open.FirstOrDefault(x => string.Equals(Bare(x.Folder), bare, StringComparison.OrdinalIgnoreCase));
                if (same != null) { known = same; continue; }
                string name = File.Exists(bare) ? IOPath.GetFileNameWithoutExtension(bare) : IOPath.GetFileName(bare);
                var t = Store.Add(string.IsNullOrEmpty(name) ? path : name);
                t.Folder = bare.EndsWith(":") ? bare + "\\" : bare;
                added.Add(t);
            }
            Store.Save();
            Sync();
            Collapse();
            // no card, no question: its bubble swells for a moment. One that was there already does the same.
            foreach (var x in added) { ById[x.Id].Energy = 1; ById[x.Id].Pop = 1; }
            if (known != null) { ById[known.Id].Energy = 1; ById[known.Id].Pop = 1; }
        }

        void OpenFolder(TaskItem t)
        {
            if (string.IsNullOrEmpty(t.Folder)) { PickFor(t, false); return; }
            OpenPath(t.Folder);
        }

        void OpenPath(string path)
        {
            var ui = Dispatcher.CurrentDispatcher;
            Shell.Open(path, delegate
            {
                ui.BeginInvoke(new Action(delegate
                {
                    modal = true;
                    MessageBox.Show(Tr.T("مش لاقي المكان ده أو مش عارف أفتحه:\n", "Cannot find or open this:\n") + path, Tr.T("الفولدر", "Folder"), MessageBoxButton.OK, MessageBoxImage.Warning,
                        MessageBoxResult.OK, Tr.Box);
                    modal = false;
                }));
            });
        }

        void PickFor(TaskItem t, bool file)
        {
            modal = true;
            try
            {
                IntPtr h = MainBubble.Form.Handle;
                SetForegroundWindow(h);
                string p = Shell.Pick(h, t.Folder, file);
                if (p != null) { t.Folder = p; Store.Save(); SyncWatches(); }
            }
            finally { modal = false; }
        }

        void OpenAdd() { Collapse(); ShowCard(new AddCard(AddTasks)); }
        public void Edit(TaskItem t, bool notes) { Collapse(); ShowCard(new EditCard(t, notes, delegate { Store.Save(); SyncWatches(); })); }

        void ShowHistory(TaskItem t)
        {
            if (string.IsNullOrEmpty(t.Folder)) { PickFor(t, false); return; }
            SyncWatches();
            Collapse();
            ShowCard(new HistoryCard(t, Logs[t.Id], Watches[t.Id].Watching, delegate(string p) { OpenPath(p); }));
        }

        void CloseCard() { if (card != null) { var c = card; card = null; c.Close(); } }

        void ShowCard(Card c, Point? from = null)
        {
            CloseCard();
            card = c;
            c.Closed += delegate { if (card == c) card = null; };
            Rect a = Area();
            if (from != null) { var w = WF.Screen.FromPoint(new SD.Point((int)from.Value.X, (int)from.Value.Y)).WorkingArea; a = new Rect(w.Left, w.Top, w.Width, w.Height); }
            c.Left = a.Left / S; c.Top = a.Top / S;
            c.SizeChanged += delegate
            {
                double half = MainD / 2 + (Store.Open.Count() > 1 ? SmallD + 20 : 12), x = AX / S, y = AY / S;
                double left = a.Left / S + 8, right = a.Right / S - 8, top = a.Top / S + 8, bottom = a.Bottom / S - 8;
                double w = c.ActualWidth, h = c.ActualHeight, cx = x - w / 2, cy;
                if (from != null) { x = from.Value.X / S; y = Math.Min(bottom, from.Value.Y / S); cx = x - w / 2; half = 6; }
                if (y + half + h <= bottom) cy = y + half;
                else if (y - half - h >= top) cy = y - half - h;
                else { cy = y - h / 2; cx = x + half + w <= right ? x + half : x - half - w; }   // no room above or below: beside it
                c.Left = Math.Max(left, Math.Min(right - w, cx));
                c.Top = Math.Max(top, Math.Min(bottom - h, cy));
            };
            c.Show();
        }

        void SavePos()
        {
            Store.HasPos = true; Store.CenterX = AX / S; Store.CenterY = AY / S;
            Store.Save();
        }

        // ---- menu
        public List<MenuEntry> BuildMenu(TaskItem t, bool main)
        {
            var m = new List<MenuEntry>();
            Action<string, Action> add = delegate(string s, Action a) { m.Add(new MenuEntry(s, a, false)); };
            Action line = delegate { if (m.Count > 0) m.Add(new MenuEntry(null, null, false)); };
            if (t != null)
            {
                bool has = !string.IsNullOrEmpty(t.Folder), one = IsFile(t);
                if (has) { add(one ? Tr.T("افتح الملف", "Open file") : Tr.T("افتح الفولدر", "Open folder"), delegate { OpenFolder(t); }); add(one ? Tr.T("تحديثات الملف", "Its changes") : Tr.T("تحديثات الفولدر", "What changed in it"), delegate { ShowHistory(t); }); }
                add(has ? Tr.T("اربط بفولدر تاني…", "Link another folder…") : Tr.T("اربط بفولدر…", "Link a folder…"), delegate { PickFor(t, false); });
                add(has ? Tr.T("اربط بملف تاني…", "Link another file…") : Tr.T("اربط بملف…", "Link a file…"), delegate { PickFor(t, true); });
                add(Tr.T("ملاحظات وتعديل…", "Notes and details…"), delegate { Edit(t, true); });
                add(Tr.T("خلصت التاسك ده", "Done with this task"), delegate { Finish(t); });
                add(Tr.T("امسح", "Delete"), delegate { Delete(t); });
            }
            if (!main) return m;
            line();
            add(Tr.T("ضيف تاسك", "Add a task"), OpenAdd);
            var last = Store.Tasks.Where(x => x.DoneAt != null).OrderByDescending(x => x.DoneAt).FirstOrDefault();
            if (last != null)
                add(Tr.T("رجّع آخر تاسك خلصته", "Bring back last finished"), delegate
                { last.DoneAt = null; Work.Reopen(last); WriteSheet(false); if (Store.Current() == null) Store.CurrentId = last.Id; Store.Save(); Sync(); });
            line();
            string when, file = t == null ? null : Unfinished(t, out when);
            if (file != null) add(Tr.T("كمّل من آخر ملف", "Open the last file"), delegate { OpenPath(Safe(file)); });
            add(Tr.T("شغلك النهاردة", "Your day"), delegate { ShowCard(new DayCard(Store.Open, Store.CurrentId, SwitchTo, Work.On(DateTime.UtcNow))); });
            if (Store.Sheet) add(Tr.T("شيت الشغل (إكسيل)", "Work log (Excel)"), delegate { WriteSheet(true); OpenPath(SheetPath); });
            add(Tr.T("الإعدادات…", "Settings…"), delegate { ShowCard(new MenuCard(Tr.T("الإعدادات", "Settings"), BuildSettings())); });
            line();
            add(Tr.T("اقفل", "Quit"), delegate { Quit(); Application.Current.Shutdown(); });
            return m;
        }

        public void Quit() { SavePos(); if (Work.Dirty) WriteSheet(true); Work.Save(); Stop(); }

        public void ToggleLanguage()
        {
            Tr.En = Store.English = !Store.English;
            Store.Save(); TrayText();
            string exe = Assembly.GetExecutingAssembly().Location;
            if (Shell.MenuOn(exe)) Shell.SetMenu(exe, true);            // its name in the Windows menu too
            if (File.Exists(SheetPath)) WriteSheet(false);              // and the headings of the sheet
            ShowCard(new MenuCard(Tr.T("الإعدادات", "Settings"), BuildSettings()));
        }

        public List<MenuEntry> BuildSettings()
        {
            var m = new List<MenuEntry>();
            m.Add(new MenuEntry(Tr.En ? "اللغة: العربية" : "Language: English", ToggleLanguage, false));
            m.Add(new MenuEntry(null, null, false));
            Action line = delegate { m.Add(new MenuEntry(null, null, false)); };
            m.Add(new MenuEntry(Tr.T("تعرف التاسك من الملف المفتوح", "Follow the file I open"), delegate { Store.Auto = !Store.Auto; if (sense != null) sense.Titles = Store.Auto || Store.Sheet; Store.Save(); }, Store.Auto));
            m.Add(new MenuEntry(Tr.T("سجّل شغلي في شيت إكسيل", "Log my work in Excel"), delegate { Store.Sheet = !Store.Sheet; if (sense != null) sense.Titles = Store.Auto || Store.Sheet; Store.Save(); }, Store.Sheet));
            m.Add(new MenuEntry(Tr.T("تفكرني بشغلي لما أرجع", "Remind me when I'm back"), delegate { Store.Resume = !Store.Resume; Store.Save(); }, Store.Resume));
            m.Add(new MenuEntry(Tr.T("اسألني وقفت فين لما أبدّل", "Ask where I stopped"), delegate { Store.AskNote = !Store.AskNote; Store.Save(); }, Store.AskNote));
            line();
            m.Add(new MenuEntry(Tr.T("تطير وتتنطط", "Float and bounce"), delegate { Store.Motion = Store.Motion == 0 ? 2 : 0; if (Store.Motion == 0) Lift(0, -60 * S); Store.Save(); }, Store.Motion == 0));
            m.Add(new MenuEntry(Tr.T("القطة تلعب معاها", "Cat plays with it"), delegate { Store.Cat = !Store.Cat; Store.Save(); }, Store.Cat));
            line();
            m.Add(new MenuEntry(Tr.T("تهدى على البطارية", "Rest on battery"), delegate { Store.Calm = !Store.Calm; Store.Save(); }, Store.Calm));
            m.Add(new MenuEntry(Tr.T("تستخبى في ملء الشاشة", "Hide in full screen"), delegate { Store.Cinema = !Store.Cinema; Store.Save(); }, Store.Cinema));
            m.Add(new MenuEntry(Tr.T("تبعد عن الماوس (Ctrl يمسكها)", "Avoid the mouse (Ctrl holds)"), delegate { Store.Polite = !Store.Polite; Desk.Clear(); Store.Save(); }, Store.Polite));
            m.Add(new MenuEntry(Tr.T("تبعد عن الفيديو", "Keep off videos"), delegate { Store.Shy = !Store.Shy; Store.Save(); }, Store.Shy));
            m.Add(new MenuEntry(Tr.T("ما تظهرش في مشاركة الشاشة", "Hide from screen sharing"), delegate { Store.Veil = !Store.Veil; Veil.Set(Store.Veil); Store.Save(); }, Store.Veil));
            line();
            m.Add(new MenuEntry(Tr.T("تشتغل مع تشغيل الجهاز", "Start with Windows"), ToggleAutostart, AutostartOn()));
            string exe = Assembly.GetExecutingAssembly().Location;
            bool inWindows = Shell.MenuOn(exe);
            m.Add(new MenuEntry(Tr.T("«إضافة تاسك» في كليك يمين", "“Add task” on right-click"), delegate { Store.ShellMenu = !inWindows; Shell.SetMenu(exe, !inWindows); Store.Save(); }, inWindows));
            return m;
        }

        public void Menu(Bubble b)
        {
            pressed = null;
            if (b == AddB) return;
            var t = TaskOf(b);
            var items = BuildMenu(t, b == MainBubble);
            Collapse();
            SetForegroundWindow(b.Form.Handle);     // so the menu closes when you click anywhere else
            ShowCard(new MenuCard(t == null ? null : t.Title, items));
        }

        // ---- the icon next to the clock: the same menu, without having to catch the bubble
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern uint ExtractIconEx(string file, int index, IntPtr[] large, IntPtr[] small, uint n);

        void ShowTray()
        {
            string exe = Assembly.GetExecutingAssembly().Location; var h = new IntPtr[1];
            var icon = ExtractIconEx(exe, 0, null, h, 1) > 0 && h[0] != IntPtr.Zero ? SD.Icon.FromHandle(h[0]) : SD.SystemIcons.Application;
            tray = new WF.NotifyIcon { Icon = icon, Visible = true };
            tray.MouseUp += delegate { TrayMenu(new Point(WF.Cursor.Position.X, WF.Cursor.Position.Y)); };
            TrayText();
        }

        void TrayText() { if (tray != null) tray.Text = Tr.T("TaskBubble · دوس Ctrl عشان تمسك الفقاعة", "TaskBubble · hold Ctrl to catch the bubble"); }

        // the main task's menu, with the other tasks in it
        public List<MenuEntry> BuildTray()
        {
            var t = Store.Current(); var items = BuildMenu(t, true); int at = items.FindIndex(x => x.Text == null);
            var more = Others().Take(8).Select(o => new MenuEntry(Tr.T("انقل على: ", "Switch to: ") + o.Title, delegate { SwitchTo(o); }, false)).ToList();
            if (more.Count > 0) { more.Insert(0, new MenuEntry(null, null, false)); items.InsertRange(Math.Max(0, at), more); }
            return items;
        }

        public void TrayMenu(Point at)
        {
            pressed = null; var t = Store.Current();
            Collapse();
            SetForegroundWindow(MainBubble.Form.Handle);
            ShowCard(new MenuCard(t == null ? null : t.Title, BuildTray()), at);
        }

        void HideAll()
        {
            foreach (var b in All) b.Form.Hide();
            foreach (var x in sprays) x.Dispose();
            sprays.Clear();
            Cat.Hide(); Shade.Hide();
        }

        public void Wake() { Hushed = false; overruled = true; foreach (var b in All) b.Energy = 1; }

        // ---- start with Windows (only when the user ticks it)
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        static string RunValue() { return "\"" + Assembly.GetExecutingAssembly().Location + "\""; }

        static bool AutostartOn()
        {
            using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey))
                return k != null && (k.GetValue("TaskBubble") as string) == RunValue();
        }

        static void ToggleAutostart()
        {
            bool on = AutostartOn();
            using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on) k.DeleteValue("TaskBubble", false);
                else k.SetValue("TaskBubble", RunValue());
            }
        }
    }

    public static class Program
    {
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

        [STAThread]
        public static int Main(string[] args)
        {
            SetProcessDPIAware();
#if SELFTEST
            return SelfTest.Run(args[0], args[1]);
#else
            string dir = IOPath.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            string exe = Assembly.GetExecutingAssembly().Location;
            if (args.Length > 1 && args[0] == "--add") Controller.Send(dir, args[1]);
            bool first;
            // one per folder, so a test copy never disturbs the real one
            using (var wake = new EventWaitHandle(false, EventResetMode.AutoReset, "TaskBubble." + dir.ToLowerInvariant().Replace('\\', '/'), out first))
            {
                if (!first) { wake.Set(); return 0; }   // already running: just bring it back
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                string log = IOPath.Combine(dir, "errors.log");
                Action<Exception> note = delegate(Exception e)
                { try { if (!File.Exists(log) || new FileInfo(log).Length < 200000) File.AppendAllText(log, DateTime.Now + "\r\n" + e + "\r\n\r\n"); } catch (IOException) { } };
                app.DispatcherUnhandledException += delegate(object s, DispatcherUnhandledExceptionEventArgs e) { note(e.Exception); e.Handled = true; };
                WF.Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e) { note(e.Exception); };
                var c = new Controller(IOPath.Combine(dir, "tasks.json"));
                c.Start();
                app.SessionEnding += delegate { c.Quit(); };
                try { if (c.Store.ShellMenu && !Shell.MenuOn(exe)) Shell.SetMenu(exe, true); }
                catch (Exception e) { note(e); }
                app.Dispatcher.BeginInvoke(new Action(c.TakeInbox));
                var th = new Thread(delegate() { while (wake.WaitOne()) app.Dispatcher.BeginInvoke(new Action(delegate { c.Wake(); c.TakeInbox(); })); });
                th.IsBackground = true;
                th.Start();
                app.Run();
            }
            return 0;
#endif
        }
    }
}
