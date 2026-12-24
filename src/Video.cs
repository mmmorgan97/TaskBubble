using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using SD = System.Drawing;
using WF = System.Windows.Forms;

namespace TaskBubble
{
    // Where on the screen something keeps moving. Fed with tiny pictures (192 x 108), it remembers only which parts changed.
    public class Motion
    {
        public const int W = 64, H = 36, Sub = 3;
        const int Keep = 30;                       // pictures a part is remembered for after it last moved: heads turn, the wall behind them does not
        int[] was;
        readonly int[] past = new int[W * H], hot = new int[W * H];
        int tick;

        public void Clear() { was = null; tick = 0; Array.Clear(past, 0, past.Length); Array.Clear(hot, 0, hot.Length); }

        // ours: parts covered by the bubbles themselves
        public void Add(int[] shot, bool[] ours)
        {
            tick++;
            if (was != null)
                for (int c = 0; c < W * H; c++)
                {
                    if (ours != null && ours[c]) continue;
                    int x = c % W * Sub, y = c / W * Sub; bool moved = false;
                    for (int j = 0; j < Sub && !moved; j++) for (int i = 0; i < Sub && !moved; i++)
                        {
                            int k = (y + j) * W * Sub + x + i, a = shot[k], b = was[k];
                            moved = Math.Abs((a >> 16 & 255) - (b >> 16 & 255)) + Math.Abs((a >> 8 & 255) - (b >> 8 & 255)) + Math.Abs((a & 255) - (b & 255)) > 24;
                        }
                    past[c] = (past[c] << 1 | (moved ? 1 : 0)) & 63;
                    int n = 0; for (int q = past[c]; q > 0; q &= q - 1) n++;
                    if (n >= 4) hot[c] = tick;
                }
            was = shot;
        }

        // in parts of the screen; a blinking cursor, a clock or a small animation is not a video
        public List<Int32Rect> Found()
        {
            var on = new bool[W * H]; for (int c = 0; c < on.Length; c++) on[c] = hot[c] > 0 && tick - hot[c] <= Keep;
            var res = new List<Int32Rect>(); var todo = new Stack<int>();
            for (int s = 0; s < on.Length; s++)
            {
                if (!on[s]) continue;
                int l = W, t = H, r = -1, b = -1, n = 0;
                on[s] = false; todo.Push(s);
                while (todo.Count > 0)
                {
                    int c = todo.Pop(), x = c % W, y = c / W;
                    n++; l = Math.Min(l, x); r = Math.Max(r, x); t = Math.Min(t, y); b = Math.Max(b, y);
                    for (int j = Math.Max(0, y - 2); j <= Math.Min(H - 1, y + 2); j++) for (int i = Math.Max(0, x - 2); i <= Math.Min(W - 1, x + 2); i++)
                            if (on[j * W + i]) { on[j * W + i] = false; todo.Push(j * W + i); }
                }
                int w = r - l + 1, h = b - t + 1;
                if (w >= 8 && h >= 5 && n * 4 >= w * h) res.Add(new Int32Rect(l, t, w, h));
            }
            return res;
        }
    }

    // Which programs are playing sound now.
    public static class Sound
    {
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class Devices { }
        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDevices { [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out ICollection all); }
        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ICollection { [PreserveSig] int GetCount(out int n); [PreserveSig] int Item(int i, out IDevice d); }
        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDevice { [PreserveSig] int Activate(ref Guid iid, int context, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o); }
        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IManager { [PreserveSig] int A(); [PreserveSig] int B(); [PreserveSig] int GetSessionEnumerator(out ISessions s); }
        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ISessions { [PreserveSig] int GetCount(out int n); [PreserveSig] int GetSession(int i, [MarshalAs(UnmanagedType.IUnknown)] out object s); }
        [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ISession
        {
            [PreserveSig] int GetState(out int state);
            [PreserveSig] int C1(); [PreserveSig] int C2(); [PreserveSig] int C3(); [PreserveSig] int C4(); [PreserveSig] int C5(); [PreserveSig] int C6(); [PreserveSig] int C7(); [PreserveSig] int C8();
            [PreserveSig] int C9(); [PreserveSig] int C10();
            [PreserveSig] int GetProcessId(out uint pid);
        }

        static void Free(object o) { if (o != null) Marshal.ReleaseComObject(o); }

        public static string Name(uint pid)
        {
            if (pid == 0) return "";
            try { using (var p = System.Diagnostics.Process.GetProcessById((int)pid)) return p.ProcessName; } catch (Exception) { return ""; }
        }

        public static HashSet<string> Players()
        {
            var res = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            object en = new Devices(); ICollection all = null;
            try
            {
                int n; if (((IDevices)en).EnumAudioEndpoints(0, 1, out all) != 0 || all.GetCount(out n) != 0) return res;
                for (int i = 0; i < n; i++)
                {
                    IDevice d = null; object m = null; ISessions ss = null;
                    try
                    {
                        Guid iid = typeof(IManager).GUID; int k;
                        if (all.Item(i, out d) != 0 || d.Activate(ref iid, 23, IntPtr.Zero, out m) != 0 || ((IManager)m).GetSessionEnumerator(out ss) != 0 || ss.GetCount(out k) != 0) continue;
                        for (int j = 0; j < k; j++)
                        {
                            object s = null;
                            try
                            {
                                int state; uint pid; if (ss.GetSession(j, out s) != 0) continue;
                                var c = s as ISession;
                                if (c != null && c.GetState(out state) == 0 && state == 1 && c.GetProcessId(out pid) >= 0) { string name = Name(pid); if (name != "") res.Add(name); }
                            }
                            finally { Free(s); }
                        }
                    }
                    finally { Free(ss); Free(m); Free(d); }
                }
            }
            finally { Free(all); Free(en); }
            return res;
        }
    }

    // Looks for a playing video, but only while some program asks Windows to keep the screen on, as players and browsers do.
    // The pictures stay in memory and are compared, never saved.
    public class Videos
    {
        [DllImport("powrprof.dll")] static extern int CallNtPowerInformation(int level, IntPtr input, int inSize, out uint output, int outSize);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool StretchBlt(IntPtr d, int x, int y, int w, int h, IntPtr s, int sx, int sy, int sw, int sh, uint rop);
        [DllImport("gdi32.dll")] static extern int SetStretchBltMode(IntPtr d, int mode);

        [StructLayout(LayoutKind.Sequential)] struct PT { public int X, Y; }
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(PT p);
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, int what);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

        // the programs whose windows lie there
        public static HashSet<string> Under(Rect r)
        {
            var res = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var pids = new HashSet<uint>();
            foreach (double fx in new[] { 0.5, 0.25, 0.75 }) foreach (double fy in new[] { 0.5, 0.25, 0.75 })
                {
                    IntPtr h = WindowFromPoint(new PT { X = (int)(r.X + r.Width * fx), Y = (int)(r.Y + r.Height * fy) });
                    foreach (IntPtr w in new[] { h, h == IntPtr.Zero ? h : GetAncestor(h, 2) }) { uint pid; if (w != IntPtr.Zero && GetWindowThreadProcessId(w, out pid) != 0 && pids.Add(pid)) res.Add(Sound.Name(pid)); }
                }
            return res;
        }

        // moving pictures alone are not enough: an animation in a chat window looks the same. The program under them must be playing sound too.
        public Func<HashSet<string>> Players = Sound.Players;

        readonly Action<List<Rect>> tell;
        volatile bool stop;
        public volatile bool On;
        readonly object gate = new object();
        SD.Rectangle screen; List<Rect> ours = new List<Rect>();
        string told = "";

        public Videos(Action<List<Rect>> tell)
        {
            this.tell = tell;
            new Thread(Loop) { IsBackground = true, Priority = ThreadPriority.BelowNormal }.Start();
        }

        public void Stop() { stop = true; }

        // which screen the bubble is on, and what is covered by the bubbles
        public void Look(SD.Rectangle at, List<Rect> bubbles) { lock (gate) { screen = at; ours = bubbles; } }

        public static bool Playing() { uint s; return CallNtPowerInformation(16, IntPtr.Zero, 0, out s, 4) == 0 && (s & 2) != 0; }

        public static int[] Shot(SD.Rectangle r)
        {
            const int w = Motion.W * Motion.Sub, h = Motion.H * Motion.Sub;
            using (var bmp = new SD.Bitmap(w, h, SD.Imaging.PixelFormat.Format32bppRgb))
            {
                using (var g = SD.Graphics.FromImage(bmp))
                {
                    IntPtr d = g.GetHdc(), s = GetDC(IntPtr.Zero);
                    try { SetStretchBltMode(d, 3); if (!StretchBlt(d, 0, 0, w, h, s, r.X, r.Y, r.Width, r.Height, 0x00CC0020)) return null; }
                    finally { ReleaseDC(IntPtr.Zero, s); g.ReleaseHdc(d); }
                }
                var px = new int[w * h];
                var l = bmp.LockBits(new SD.Rectangle(0, 0, w, h), SD.Imaging.ImageLockMode.ReadOnly, SD.Imaging.PixelFormat.Format32bppRgb);
                Marshal.Copy(l.Scan0, px, 0, px.Length); bmp.UnlockBits(l);
                return px;
            }
        }

        public static bool[] Cover(SD.Rectangle s, List<Rect> rs)
        {
            var res = new bool[Motion.W * Motion.H]; double cw = s.Width / (double)Motion.W, ch = s.Height / (double)Motion.H;
            foreach (var r in rs)
                for (int y = Math.Max(0, (int)((r.Top - s.Top) / ch)); y <= Math.Min(Motion.H - 1, (int)((r.Bottom - s.Top) / ch)); y++)
                    for (int x = Math.Max(0, (int)((r.Left - s.Left) / cw)); x <= Math.Min(Motion.W - 1, (int)((r.Right - s.Left) / cw)); x++) res[y * Motion.W + x] = true;
            return res;
        }

        void Say(List<Rect> l)
        {
            string key = string.Join(";", l.Select(r => r.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            if (key == told) return;
            told = key; tell(l);
        }

        HashSet<string> Ask(ref DateTime asked) { asked = DateTime.UtcNow; return Players(); }

        void Loop()
        {
            var m = new Motion(); var none = new List<Rect>(); var at = new SD.Rectangle(); var before = none;
            int quiet = 0, shots = 0; var loud = new HashSet<string>(); var asked = DateTime.MinValue;
            while (!stop)
            {
                int wait = 1500;
                try
                {
                    SD.Rectangle s; List<Rect> o; lock (gate) { s = screen; o = ours; }
                    if (!On || s.Width == 0) { m.Clear(); shots = 0; Say(none); }
                    else if (!Playing() || (loud = (DateTime.UtcNow - asked).TotalSeconds > 2 ? Ask(ref asked) : loud).Count == 0) { shots = 0; if (++quiet > 8) { m.Clear(); Say(none); } }       // a short pause changes nothing
                    else
                    {
                        if (quiet > 8 || s != at) m.Clear();
                        quiet = 0; at = s; shots++;
                        var px = Shot(s);
                        if (px != null) m.Add(px, Cover(s, o.Concat(before).ToList()));
                        before = o;
                        double cw = s.Width / (double)Motion.W, ch = s.Height / (double)Motion.H;
                        var f = m.Found().Select(r => new Rect(s.Left + r.X * cw, s.Top + r.Y * ch, r.Width * cw, r.Height * ch)).Where(r => Under(r).Overlaps(loud)).ToList();
                        Say(f);
                        wait = shots < 60 ? 700 : f.Count > 0 ? 1200 : 2000;      // something may keep the screen on all day
                    }
                }
                catch (Exception) { }
                Thread.Sleep(wait);
            }
        }
    }
}
