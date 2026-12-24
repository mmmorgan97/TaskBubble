using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using SD = System.Drawing;

namespace TaskBubble
{
    // What the bubble keeps away from: the mouse itself, the place it last clicked or scrolled, and the place where text is being typed.
    // Windows only says that something was pressed and when; which key it was is never asked.
    public class Desk
    {
        public class Spot
        {
            public double X, Y, RX, RY, Until = -1;
            // 0 in the middle, 1 at the edge
            public double At(double x, double y, double less) { double a = (x - X) / (RX - less), b = (y - Y) / (RY - less); return Math.Sqrt(a * a + b * b); }
        }

        const double Stay = 20;                    // seconds a place is left free after the last touch
        readonly double S;
        readonly Spot live = new Spot(), mouse = new Spot(), text = new Spot();
        public bool Pinned;                        // Ctrl held: stay where you are. Caught that way, it stays until the mouse leaves it
        bool held, spent, carries;                 // spent: this press of Ctrl ended in a throw / carries: a file, perhaps on its way to the bubble
        double ctrlFor, ctrlAt = -9, last = -1, keyAt = -9, askedAt = -9;
        bool wasDown, mine, maybe, fleeing;
        uint stamp; SD.Point was;
        Rect? found; readonly object gate = new object(); int asking;
        public Func<Rect?> Caret = FindCaret;

        public Desk(double scale) { S = scale; }

        public void Clear() { live.Until = mouse.Until = text.Until = -1; Pinned = held = false; ctrlFor = 0; fleeing = false; }
        public void Release() { held = Pinned = false; ctrlFor = 0; spent = true; live.Until = -1; }
        public bool Working(double now) { return mouse.Until > now || text.Until > now; }
        public IEnumerable<Spot> Spots(double now) { return new[] { live, mouse, text }.Where(p => p.Until > now); }

        // over: the mouse is on one of our own windows, or carries a file; on: it is on a bubble; files: it is in a file manager
        public void Feed(double now, SD.Point cur, bool down, bool ctrl, uint input, Func<bool> over, Func<bool> on, Func<bool> files)
        {
            double dt = last < 0 ? 0 : Math.Min(0.1, now - last); last = now;
            bool moved = cur != was; was = cur;

            if (!ctrl) spent = false;
            ctrlFor = ctrl && !spent ? ctrlFor + dt : 0;
            held = (held || Pinned) && on(); Pinned = ctrlFor > 0.08 || held;
            if (down && !wasDown) carries = files(); else if (!down) carries = false;
            if (Pinned || ctrl || carries) live.Until = -1; else { Mark(live, now, cur.X, cur.Y, 200, 200); live.Until = now + 0.4; }
            if (ctrl) ctrlAt = now;
            if (down && !wasDown) mine = over();
            else if (!down && wasDown) { if (!mine && !over()) Mark(mouse, now, cur.X, cur.Y, 200, 200); maybe = false; }
            else if (!down && now - ctrlAt > 0.3)
            {
                // something was pressed and the mouse did not move: a key or the wheel
                bool fresh = input != stamp;
                if (moved) maybe = false;
                else if (fresh || maybe)
                {
                    if (maybe)
                    {
                        if (now - keyAt < 1.5) { if (!over()) Mark(mouse, now, cur.X, cur.Y, 200, 200); Ask(now); }
                        keyAt = now;
                    }
                    maybe = fresh;
                }
            }
            stamp = input; wasDown = down;

            Rect? c; lock (gate) { c = found; found = null; }
            if (c != null) Mark(text, now, c.Value.X + c.Value.Width / 2, c.Value.Y + c.Value.Height / 2, 380, 160);
        }

        void Mark(Spot p, double now, double x, double y, double rx, double ry) { p.X = x; p.Y = y; p.RX = rx * S; p.RY = ry * S; p.Until = now + Stay; }

        // some programs answer slowly, so never on the thread that draws
        void Ask(double now)
        {
            if (now - askedAt < 1 || Interlocked.Exchange(ref asking, 1) == 1) return;
            askedAt = now;
            ThreadPool.QueueUserWorkItem(delegate { try { var r = Caret(); if (r != null) lock (gate) found = r; } catch (Exception) { } finally { asking = 0; } });
        }

        // where to go to be out of the way; false: it is not in the way
        public bool Aside(double now, double x, double y, Rect home, double r, bool level, out Point to)
        {
            to = new Point(x, y); var spots = Spots(now).ToList();
            double worst = spots.Count == 0 ? 9 : spots.Min(p => p.At(x, y, 0));
            if (worst >= (fleeing ? 1.04 : 1)) { fleeing = false; return false; }
            var can = new List<Point>();
            foreach (var p in spots)
                if (level)
                {
                    double q = (y - p.Y) / p.RY; if (Math.Abs(q) >= 1) continue;
                    double w = p.RX * (Math.Sqrt(1 - q * q) + 0.08); can.Add(new Point(p.X - w, y)); can.Add(new Point(p.X + w, y));
                }
                else for (int i = 0; i < 32; i++) can.Add(new Point(p.X + p.RX * 1.08 * Math.Cos(i * Math.PI / 16), p.Y + p.RY * 1.08 * Math.Sin(i * Math.PI / 16)));
            can = can.Where(c => c.X >= home.Left + r && c.X <= home.Right - r && (level || c.Y >= home.Top + r && c.Y <= home.Bottom - r) && spots.All(p => p.At(c.X, c.Y, 0) >= 1.03)).ToList();
            if (can.Count == 0) { fleeing = false; return false; }
            double bx = x, by = y;
            to = can.OrderBy(c => (c.X - bx) * (c.X - bx) + (c.Y - by) * (c.Y - by)).First();
            return fleeing = true;
        }

        // ---- asked from Windows
        [StructLayout(LayoutKind.Sequential)] struct LII { public uint Size, Time; }
        [StructLayout(LayoutKind.Sequential)] struct RC { public int L, T, R, B; }
        [StructLayout(LayoutKind.Sequential)] struct PT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] struct GTI { public int Size, Flags; public IntPtr Active, Focus, Capture, Menu, MoveSize, Caret; public RC Box; }
        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LII l);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int k);
        [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint thread, ref GTI g);
        [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr h, ref PT p);
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(PT p);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("oleacc.dll")] static extern int AccessibleObjectFromWindow(IntPtr h, uint id, ref Guid iid, [MarshalAs(UnmanagedType.IDispatch)] out object o);

        public static uint LastInput() { var l = new LII { Size = 8 }; GetLastInputInfo(ref l); return l.Time; }
        public static bool Ctrl() { return GetAsyncKeyState(0x11) < 0; }
        static readonly uint me = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
        public static bool Files(SD.Point c)
        {
            uint pid; IntPtr h = WindowFromPoint(new PT { X = c.X, Y = c.Y });
            return h != IntPtr.Zero && GetWindowThreadProcessId(h, out pid) != 0 && Finder.ShowsFiles(Sound.Name(pid));
        }
        public static bool Ours(SD.Point c) { uint pid; IntPtr h = WindowFromPoint(new PT { X = c.X, Y = c.Y }); return h != IntPtr.Zero && GetWindowThreadProcessId(h, out pid) != 0 && pid == me; }

        // the text cursor of the window in front; programs that do not tell leave only the mouse to go by
        public static Rect? FindCaret()
        {
            var g = new GTI { Size = Marshal.SizeOf(typeof(GTI)) };
            if (!GetGUIThreadInfo(0, ref g)) return null;
            if (g.Caret != IntPtr.Zero && g.Box.B - g.Box.T > 3)
            {
                var p = new PT { X = g.Box.L, Y = g.Box.T };
                if (ClientToScreen(g.Caret, ref p)) return new Rect(p.X, p.Y, Math.Max(1, g.Box.R - g.Box.L), g.Box.B - g.Box.T);
            }
            IntPtr h = g.Focus != IntPtr.Zero ? g.Focus : g.Active;
            uint pid; if (h == IntPtr.Zero || GetWindowThreadProcessId(h, out pid) == 0 || pid == me) return null;
            Guid iid = new Guid("00020400-0000-0000-C000-000000000046"); object o;
            if (AccessibleObjectFromWindow(h, 0xFFFFFFF8, ref iid, out o) != 0 || o == null) return null;
            try
            {
                var a = new object[] { 0, 0, 0, 0, 0 }; var refs = new ParameterModifier(5); for (int i = 0; i < 4; i++) refs[i] = true;
                o.GetType().InvokeMember("accLocation", BindingFlags.InvokeMethod, null, o, a, new[] { refs }, null, null);
                int x = Convert.ToInt32(a[0]), y = Convert.ToInt32(a[1]), w = Convert.ToInt32(a[2]), t = Convert.ToInt32(a[3]);
                return t > 3 && t < 300 && w >= 0 && w < 300 && (x != 0 || y != 0) ? new Rect(x, y, Math.Max(1, w), t) : (Rect?)null;
            }
            finally { Marshal.ReleaseComObject(o); }
        }
    }
}
