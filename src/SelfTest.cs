#if SELFTEST
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SD = System.Drawing;

namespace TaskBubble
{
    // Built only by build.ps1 -Test. Each part has its own data folder, never the real tasks.json,
    // and the parts do not depend on each other, so they can run side by side.
    // Frames and the mouse are simulated: the real cursor is not touched.
    static class SelfTest
    {
        static StreamWriter log;
        static int fails;
        static string Folder = "";      // a scratch folder given to the first task
        static double now = 5;
        static readonly SD.Point Away = new SD.Point(-5000, -5000);

        static void Check(string name, bool ok) { if (!ok) fails++; log.WriteLine((ok ? "PASS " : "FAIL ") + name); log.Flush(); }

        static void Run(Controller c, double sec, SD.Point cur)
        {
            for (double t = 0; t < sec; t += 0.03) { now += 0.03; c.Frame(now, 0.03, cur, false); }
        }

        static void Wait(int ms)
        {
            var f = new DispatcherFrame();
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            t.Tick += delegate { t.Stop(); f.Continue = false; };
            t.Start();
            Dispatcher.PushFrame(f);
        }

        static SD.Point At(Bubble b) { return new SD.Point((int)b.X, (int)b.Y); }

        static uint Back(int kind, int x, int y)
        {
            if (kind == 0) return (y % 26 < 9 && (x * 7 + y / 26 * 131) % 97 > 17) ? 0xFF55585Eu : 0xFFFFFFFFu;     // page of text
            if (kind == 1) return 0xFF1C1E26u;
            if (kind == 3) { double u = Math.Min(1, (x + y * 1.3) / 1100.0); return 0xFF000000u | (uint)(38 + 62 * u) << 16 | (uint)(52 + 40 * u) << 8 | (uint)(92 + 58 * u); }     // plain, for the readme
            double n = 0.5 + 0.25 * Math.Sin(x * 0.05 + 2 * Math.Sin(y * 0.031)) + 0.25 * Math.Sin(y * 0.043 + 2 * Math.Sin(x * 0.027));
            return 0xFF000000u | (uint)(30 + 70 * n) << 16 | (uint)(50 + 100 * n) << 8 | (uint)(25 + 45 * n);
        }

        // what the screen would show in a w*h window around the group
        static BitmapSource Shot(Controller c, int w, int h, int kind)
        {
            var px = new int[w * h];
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) px[y * w + x] = (int)Back(kind, x, y);
            int ox = (int)c.AX - w / 2, oy = (int)c.AY - h / 2;
            foreach (var b in c.ById.Values.Concat(new[] { c.AddB, c.EmptyB }).Where(b => b.D >= 5).OrderBy(b => b.D))
                for (int y = 0; y < b.Box; y++)
                    for (int x = 0; x < b.Box; x++)
                    {
                        int X = b.Left - ox + x, Y = b.Top - oy + y;
                        if (X < 0 || Y < 0 || X >= w || Y >= h) continue;
                        uint s = (uint)b.Px[y * b.Box + x], d = (uint)px[Y * w + X], ia = 255 - (s >> 24), o = 0;
                        for (int k = 0; k < 24; k += 8) o |= Math.Min(255, ((s >> k) & 255) + ((d >> k) & 255) * ia / 255) << k;
                        px[Y * w + X] = (int)(0xFF000000u | o);
                    }
            return BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4);
        }

        static void Sheet(string file, int cols, List<BitmapSource> pics)
        {
            int w = pics[0].PixelWidth, h = pics[0].PixelHeight, rows = (pics.Count + cols - 1) / cols;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen()) for (int i = 0; i < pics.Count; i++) dc.DrawImage(pics[i], new Rect(i % cols * w, i / cols * h, w, h));
            var r = new RenderTargetBitmap(cols * w, rows * h, 96, 96, PixelFormats.Pbgra32);
            r.Render(dv);
            var e = new PngBitmapEncoder();
            e.Frames.Add(BitmapFrame.Create(r));
            using (var s = File.Create(file)) e.Save(s);
        }

        static Controller Sample(string data)
        {
            var c = new Controller(data);
            c.AddTasks(new[] { "تقرير الربع التالت", "مراجعة جداول الميزانية قبل ما تتبعت للعميل", "رد على ملاحظات العميل", "Excel sheet الموظفين", "أرشفة صور الموقع", "خطاب المكتب" });
            var t = c.Store.Tasks;
            t[2].LastActive = DateTime.UtcNow.AddDays(-5.1);
            t[3].LastActive = DateTime.UtcNow.AddHours(-2.1);
            t[0].Note = "ناقص جدول 4"; t[0].Folder = Folder;
            t[4].Note = "صور يوم 12"; t[4].Notes = "x";
            t[0].Secs = 8040; t[1].Secs = 47 * 60; t[2].Secs = 31 * 3600 + 300; t[4].Secs = 7200;
            return c;
        }

        static void Logic(string data, string dir)
        {
            var c = new Controller(data);
            c.Sync(); Run(c, 1, Away);
            Check("starts empty with one big bubble", c.MainBubble == c.EmptyB && c.EmptyB.D > 100);
            c = Sample(data); c.Store.Polite = false;          // the way it is when it may be pointed at
            Run(c, 2, Away);
            var first = c.MainBubble;
            Check("current is big, others small", first.D > 93 * c.S && c.ById.Values.Where(b => b != first).All(b => b.D > 20 * c.S && b.D < 45 * c.S));
            Check("closed: add bubble hidden", c.AddB.D < 5);

            Run(c, 0.1, new SD.Point(At(first).X - 3, At(first).Y)); Run(c, 1.5, At(first));
            Check("passing over it or stopping for a moment does nothing", !c.Expanded && first.D < 104 * c.S && c.ById.Values.Where(b => b != first).All(b => b.D < 45 * c.S));
            Run(c, 1.6, At(first));
            Check("mouse on the big one for two seconds opens all", c.Expanded && c.ById.Values.All(b => b.D > 80 * c.S) && c.AddB.D > 22 * c.S && c.AddB.D < 40 * c.S);
            Run(c, 0.4, At(c.AddB)); Check("the small plus can be pointed at", c.Hovered == c.AddB); Run(c, 0.4, At(first));
            var target = c.ById[c.Store.Tasks[4].Id];
            Run(c, 1, At(target));
            Check("the one under the mouse grows most", c.Hovered == target && target.D > 118 * c.S);
            Check("grown one does not cover the big one", Math.Sqrt(Math.Pow(target.X - first.X, 2) + Math.Pow(target.Y - first.Y, 2)) > (target.D + first.D) / 2 * 0.97);
            Run(c, 2, Away);
            Check("closes when the mouse leaves", !c.Expanded && target.D < 45 * c.S);

            Run(c, 0.1, new SD.Point(At(first).X - 3, At(first).Y)); Run(c, 2.4, At(first));
            c.Click(target, 0);
            Run(c, 2, Away);
            Check("click makes it the big one", c.MainBubble == target && target.D > 93 * c.S && first.D < 45 * c.S);
            Check("switch is saved", Store.Load(data).CurrentId == target.TaskId);

            c.Drop(target, @"D:\شغل £\ملف !@.xlsx");
            Check("dropped path is saved exactly", Store.Load(data).Current().Folder == @"D:\شغل £\ملف !@.xlsx");

            var done = c.Store.Current();
            c.Finish(done); Run(c, 1.5, Away);
            Check("finished one bursts and next takes over", !c.ById.ContainsKey(done.Id) && c.MainBubble != target && c.MainBubble.D > 93 * c.S);
            c.BuildMenu(c.Store.Current(), true).First(x => x.Text == "رجّع آخر تاسك خلصته").Act(); Run(c, 1, Away);
            Check("undo brings it back", c.ById.ContainsKey(done.Id));

            File.WriteAllText(data, "{\"Tasks\":[{\"Id\":\"q\",\"Title\":\"قديم\",\"Note\":\"n\",\"Hue\":10,\"LastActive\":\"\\/Date(1766500000000)\\/\",\"DoneAt\":null}],\"CurrentId\":\"q\",\"HasPos\":false,\"CenterX\":0,\"CenterY\":0,\"Wander\":false,\"AskNote\":true}");
            var old = Store.Load(data);
            Check("version 1 file loads, bouncing on", old.Current().Title == "قديم" && old.Current().Note == "n" && old.Motion == 0);
            File.WriteAllText(data, "{broken");
            Check("unreadable file is backed up", Store.Load(data).Tasks.Count == 0 && Directory.GetFiles(dir, "tasks.json.bad-*").Length == 1);
        }

        static bool Inside(Controller c, double slack)
        {
            Rect a = c.Area();
            return c.ById.Values.All(b => b.X - b.D / 2 >= a.Left - slack && b.X + b.D / 2 <= a.Right + slack && b.Y - b.D / 2 >= a.Top - slack && b.Y + b.D / 2 <= a.Bottom + slack);
        }

        // twelve minutes of the natural cycle; nothing is drawn, only positions are checked
        static void Cycle(string data)
        {
            var c = Sample(data);
            c.Quiet = true;
            Rect a = c.Area();
            double slack = 0.31 * Controller.MainD / 2 * c.S, floor = a.Bottom - Controller.MainD / 2 * c.S;
            var was = c.Now; var mood = c.Cat.State;
            int lifts = 0, falls = 0, rests = 0, bounces = 0, allB = 0, few = 99, blows = 0; double vy = 0, top = 1e9, lowTop = 0, minX = 1e9, maxX = -1e9, air = 0, down = 0, rest = 0, jump = 0, away = 0;
            bool inside = true, catIn = true, catGap = true; string moods; var seenMoods = new Dictionary<Cat.Mood, double>();
            for (int i = 0; i < 36000; i++)
            {
                double x = c.AX, y = c.AY;
                now += 0.02; c.Frame(now, 0.02, Away, false);
                double dy = c.AY - y;
                jump = Math.Max(jump, Math.Sqrt((c.AX - x) * (c.AX - x) + dy * dy));
                if (c.Now == Controller.Phase.Air) { air += 0.02; top = Math.Min(top, c.AY); } else if (c.Now == Controller.Phase.Fall) down += 0.02; else rest += 0.02;
                if (c.Now == Controller.Phase.Fall && vy > 0.3 && dy < 0 && c.AY > floor - 25 * c.S) bounces++;
                if (dy != 0) vy = dy;
                if (c.Now != was)
                {
                    if (c.Now == Controller.Phase.Fall) { falls++; if (lifts > 0) lowTop = Math.Max(lowTop, top); }
                    if (c.Now == Controller.Phase.Rest) { rests++; few = Math.Min(few, bounces); allB += bounces; bounces = 0; }
                    if (c.Now == Controller.Phase.Air) { lifts++; top = 1e9; bounces = 0; }
                    was = c.Now;
                }
                double had; seenMoods.TryGetValue(c.Cat.State, out had); seenMoods[c.Cat.State] = had + 0.02;
                if (c.Cat.State != mood)
                {
                    mood = c.Cat.State;
                    if (mood == Cat.Mood.Swat) { double g = Math.Abs(c.Cat.X - c.AX) - Controller.MainD / 2 * c.S; if (g < 20 * c.S || g > 60 * c.S) catGap = false; }
                }
                if (c.Cat.Visible && (c.Cat.X < a.Left + 40 * c.S || c.Cat.X > a.Right - 40 * c.S)) catIn = false;
                minX = Math.Min(minX, c.AX); maxX = Math.Max(maxX, c.AX);
                if (!Inside(c, slack)) { inside = false; away++; }
            }
            blows = c.Cat.Hits.Sum(); moods = string.Join(" ", seenMoods.OrderByDescending(x => x.Value).Select(x => x.Key + ":" + x.Value.ToString("0") + "s"));
            log.WriteLine("INFO still paw " + c.Cat.Hits[0] + ", leap " + c.Cat.Hits[1] + ", header " + c.Cat.Hits[2] + ", between bounces " + c.Cat.Hits[3] + "; the cat: " + moods);
            log.WriteLine(string.Format("INFO {0} lifts, {1} rests, {2} blows; air {3:0}s, bouncing {4:0}s, resting {5:0}s; bounces fewest {6} average {12:0.0}; lowest peak {7:0} of floor {8:0}; x {9:0}-{10:0}; biggest step {11:0.0}px", lifts, rests, blows, air, down, rest, few, lowTop, floor, minX, maxX, jump, allB / (double)Math.Max(1, rests)));
            Check("goes round and round by itself", lifts >= 12 && rests >= 3);
            Check("every trick is played", c.Cat.Hits.All(x => x >= 2));
            Check("the cat makes every take-off", blows == lifts);
            Check("bounces several times before it stops", allB / (double)Math.Max(1, rests) >= 4 && few >= 1);     // few when it only sank from a hand above the floor
            Check("rises well off the taskbar", lowTop < floor - 250 * c.S);
            Check("mostly in the air", air > down && air > rest);
            Check("everything stays on the screen", inside && catIn);
            Check("the cat stands at paw's length", catGap);
            Check("no jumps", jump < 14);

            c.Store.Cat = false; Run(c, 90, Away);
            Check("without the cat it stays down", c.Now == Controller.Phase.Rest && !c.Cat.Visible);
            c.Store.Cat = true;
            for (int i = 0; i < 2000 && c.Cat.State != Cat.Mood.Walk; i++) Run(c, 0.02, Away);
            c.Throw(0, -900 * c.S); Run(c, 0.3, Away);
            Check("taken away from the cat: it sits and watches", c.Cat.State == Cat.Mood.Watch);
            c.Store.Motion = 2; Run(c, 3, Away);
            Check("told to stay: the cat goes home", !c.Cat.Visible);
        }

        static void Throwing(string data)
        {
            var hand = new List<double[]>();
            for (int i = 0; i <= 20; i++) hand.Add(new[] { i * 0.01, i < 10 ? 0 : (i - 10) * 12.0, i < 10 ? 0 : (i - 10) * -9.0 });
            var v = Controller.Fling(hand);
            Check("throw speed is the last hand speed", Math.Abs(v.X - 1200) < 60 && Math.Abs(v.Y + 900) < 60);
            foreach (int way in new[] { 0, 2 })
            {
                var c = Sample(Path.Combine(Path.GetDirectoryName(data), "t" + way + ".json"));
                c.Quiet = true; c.Store.Motion = way;
                Rect a = c.Area();
                c.AX = a.Left + a.Width / 2; c.AY = a.Top + a.Height * 0.6;
                double x0 = c.AX, y0 = c.AY;
                c.Throw(1500 * c.S, -700 * c.S);
                Run(c, 0.4, Away);
                Check("way " + way + ": flies where it was thrown", c.AX - x0 > 300 * c.S && c.AY < y0 - 80 * c.S);
                bool left = false, inside = true; double px = c.AX;
                for (int i = 0; i < 200; i++) { Run(c, 0.02, Away); if (c.AX < px - 0.5) left = true; px = c.AX; if (!Inside(c, 0.31 * Controller.MainD / 2 * c.S)) inside = false; }
                Check("way " + way + ": bounces back off the side", left && inside);
                c.Throw(90000, 90000); inside = true;
                for (int i = 0; i < 200; i++) { Run(c, 0.03, Away); if (!Inside(c, 0.31 * Controller.MainD / 2 * c.S)) inside = false; }
                Check("way " + way + ": a wild throw stays on screen", inside);
            }
            var d = Sample(Path.Combine(Path.GetDirectoryName(data), "drop.json")); d.Quiet = true;
            d.AX = d.Area().Width / 2; d.AY = 300; double y1 = d.AY;
            d.Throw(0, 0); Run(d, 0.5, new SD.Point((int)d.AX, (int)d.AY));
            Check("let go without speed: it falls", d.AY - y1 > 60 * d.S);
        }

        static void Home(string data)
        {
            var c = Sample(data);
            c.Quiet = true; c.Lift(0, 0);
            Run(c, 3, Away);
            // a mouse resting where the bubble floats must not open it
            var rest = new SD.Point((int)(c.AX - 260 * c.S), (int)c.AY);
            Run(c, 2, rest);
            c.AX = rest.X + 60 * c.S; Run(c, 0.6, rest);
            Check("floating under a resting mouse does not open it", !c.Expanded);
            c.Store.Motion = 2;
            c.AX = c.Area().Width / 2; c.AY = c.Area().Height / 2; Run(c, 5, Away);
            double hx = c.AX, hy = c.AY; Run(c, 30, Away);
            Check("told to stay, it stays", Math.Abs(c.AX - hx) < 40 && Math.Abs(c.AY - hy) < 40);
            // caught in the middle of a jump
            c.Store.Polite = false;
            c.Store.Motion = 0; c.AY -= 200 * c.S; c.Throw(0, 0); Run(c, 1.0, Away);
            for (int i = 0; i < 80; i++) Run(c, 0.03, new SD.Point((int)c.AX + i % 2 * 2, (int)c.AY));
            Check("caught before it came to rest", c.Now == Controller.Phase.Fall);
            Check("a moving mouse can catch it while bouncing", c.Expanded);
            double fy = c.AY; Run(c, 1, new SD.Point((int)c.AX, (int)c.AY));
            Check("held still while open", Math.Abs(c.AY - fy) < 3);
        }

        static void Watching(string data, string dir)
        {
            string f = Path.Combine(dir, "مشروع £ !@"), sub = Path.Combine(f, "فرعي");
            if (Directory.Exists(f)) Directory.Delete(f, true);
            Directory.CreateDirectory(sub);
            string a = Path.Combine(f, "قديم.txt"), doc = Path.Combine(f, "تقرير.docx"), gone = Path.Combine(f, "gone.txt");
            File.WriteAllText(a, "1"); File.WriteAllText(doc, "1"); File.WriteAllText(gone, "1");
            foreach (string p in new[] { a, doc, gone }) { File.SetCreationTimeUtc(p, DateTime.UtcNow.AddDays(-30)); File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddDays(-20)); }
            string recent = Path.Combine(f, "امبارح.xlsx"); File.WriteAllText(recent, "1");
            File.SetCreationTimeUtc(recent, DateTime.UtcNow.AddDays(-9)); File.SetLastWriteTimeUtc(recent, DateTime.UtcNow.AddDays(-1.1));

            var c = new Controller(data); c.Quiet = true;
            c.AddTasks(new[] { "مشروع" });
            var t = c.Store.Current();
            c.Drop(c.ById[t.Id], f);
            Wait(1500);
            var l = c.Logs[t.Id];
            Check("new folder starts with recent files only", l.Items.Count == 1 && l.Last.Path == recent && l.Last.Kind == "mod");

            File.AppendAllText(a, "2");
            File.WriteAllText(Path.Combine(sub, "جديد.pdf"), "x");
            File.Delete(gone);
            File.Move(recent, Path.Combine(f, "بعد.xlsx"));
            // the way Word saves
            string tmp = Path.Combine(f, "~WRD0001.tmp"), bak = Path.Combine(f, "~WRL0002.tmp");
            File.WriteAllText(Path.Combine(f, "~$قرير.docx"), "lock");
            File.WriteAllText(tmp, "new text"); File.Move(doc, bak); File.Move(tmp, doc); File.Delete(bak);
            Wait(4200);
            Func<string, string> kind = delegate(string n) { var e = l.Items.LastOrDefault(x => Path.GetFileName(x.Path) == n); return e == null ? "-" : e.Kind; };
            log.WriteLine("INFO " + string.Join(", ", l.Items.Select(x => x.Kind + ":" + Path.GetFileName(x.Path))));
            Check("edit is noted", kind("قديم.txt") == "mod");
            Check("new file in a subfolder is noted", kind("جديد.pdf") == "new");
            Check("delete is noted", kind("gone.txt") == "del");
            Check("rename keeps the old name", kind("بعد.xlsx") == "ren" && l.Items.Last(x => x.Kind == "ren").Old == recent);
            Check("Word-style save is one edit", kind("تقرير.docx") == "mod");
            Check("temporary files stay out", !l.Items.Any(x => Path.GetFileName(x.Path).StartsWith("~")));
            int n0 = l.Items.Count;
            File.AppendAllText(a, "3"); Wait(3200);
            Check("saving again updates the same line", l.Items.Count == n0 && l.Last.Path == a);
            string quick = Path.Combine(f, "سريع.txt"); File.WriteAllText(quick, "1"); Wait(2900); File.Delete(quick); Wait(3000);
            Check("deleting right after creating is noted", kind("سريع.txt") == "del");
            File.AppendAllText(a, "4"); Wait(3000);
            Check("last change is shown in the bubble", c.LastChange(t, true).Contains("قديم.txt"));

            c.Stop(); Wait(1200);
            File.AppendAllText(doc, "z"); 
            File.WriteAllText(Path.Combine(f, "وانا قافل.txt"), "q");
            var again = new Controller(data); again.Quiet = true; again.Sync(); Wait(1500);
            var l2 = again.Logs[t.Id];
            Check("changes made while closed are caught", l2.Items.Any(x => Path.GetFileName(x.Path) == "وانا قافل.txt" && x.Kind == "new"));
            Check("history survives a restart", l2.Items.Any(x => x.Kind == "del"));
            again.Stop();

        }

        // a folder that contains the program's own data must not feed on itself
        static void OwnFiles(string dir)
        {
            var self = new Controller(Path.Combine(dir, "self.json")); self.Quiet = true;
            self.AddTasks(new[] { "x" }); self.Drop(self.MainBubble, Path.GetDirectoryName(dir)); Wait(1500);
            self.Store.Save(); Wait(3200);
            Check("own files are not reported", !self.Logs[self.Store.Current().Id].Items.Any(x => x.Path.StartsWith(Path.Combine(dir, "self.json")) || x.Path.StartsWith(Path.Combine(dir, "history"))));
            self.Stop();
        }

        static void Geometry(string data)
        {
            var c = new Controller(data);
            Rect a = c.Area();
            double m = Controller.MainD / 2 * c.S;
            foreach (var p in new[] { new Point(a.Left + m, a.Top + m), new Point(a.Right - m, a.Top + m), new Point(a.Left + m, a.Bottom - m), new Point(a.Right - m, a.Bottom - m), new Point(a.Width / 2, a.Height / 2), new Point(a.Right - m, a.Height / 2) })
            {
                c.AX = p.X; c.AY = p.Y;
                var s = c.Slots(16);
                bool ok = s.Count == 16;
                double h = Controller.OpenD * c.S / 2;
                for (int i = 0; i < s.Count; i++)
                {
                    if (s[i].X - h < a.Left || s[i].X + h > a.Right || s[i].Y - h < a.Top || s[i].Y + h > a.Bottom) ok = false;
                    if ((s[i] - p).Length < (Controller.OpenD + Controller.MainOpenD) / 2 * c.S) ok = false;
                    for (int j = 0; j < i; j++) if ((s[i] - s[j]).Length < h * 2) ok = false;
                }
                Check("16 bubbles fit at " + (int)p.X + "," + (int)p.Y, ok);
            }
            Check("folder picker can be created", Shell.PickerWorks());
            Check("path clean up", Shell.Clean(" \"Z:\\أ ب\" ") == "Z:\\أ ب");
            Check("arabic counts", Ar.Ago(DateTime.UtcNow.AddMinutes(-2.5)) == "من دقيقتين" && Ar.Ago(DateTime.UtcNow.AddDays(-5.1)) == "من 5 أيام" && Ar.Ago(DateTime.UtcNow.AddHours(-12.1)) == "من 12 ساعة");
        }

        static void Find(DependencyObject o, List<System.Windows.Controls.Button> into)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++)
            {
                var k = VisualTreeHelper.GetChild(o, i); var b = k as System.Windows.Controls.Button;
                if (b != null) into.Add(b); else Find(k, into);
            }
        }

        static void Cards(string data, string dir)
        {
            var c = Sample(data);
            Run(c, 1, Away);
            var old = c.Store.Current();
            c.SwitchTo(c.Store.Tasks[1]); Wait(300);
            Check("asks where you stopped", Application.Current.Windows.OfType<NoteCard>().Any());
            Wait(9500);
            Check("note card leaves by itself", !Application.Current.Windows.OfType<NoteCard>().Any() || Application.Current.Windows.OfType<NoteCard>().First().IsMouseOver);
            int hit = 0;
            var menu = new MenuCard("x", new List<MenuEntry> { new MenuEntry("a", delegate { hit++; }, false), new MenuEntry(null, null, false), new MenuEntry("b", delegate { hit += 10; }, true) });
            menu.Show(); Wait(200);
            var buttons = new List<System.Windows.Controls.Button>(); Find(menu, buttons);
            buttons[1].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); Wait(100);
            Check("menu item closes the menu and acts once", hit == 10 && !menu.IsVisible);
            c.Edit(old, true); Wait(400);
            var e = Application.Current.Windows.OfType<EditCard>().First();
            e.NotesBox.Text = "سطر أول\r\nسطر تاني"; e.FolderBox.Text = "\"D:\\مشروع\""; e.Save(); Wait(200);
            var t = Store.Load(data).Tasks.First(x => x.Id == old.Id);
            Check("notes and folder are saved", t.Notes == "سطر أول\r\nسطر تاني" && t.Folder == "D:\\مشروع");
        }

        static void Page(string file, Window w)       // a card as it looks over a page of text
        {
            int W = (int)w.ActualWidth, H = (int)w.ActualHeight;
            var pics = new List<BitmapSource>();
            foreach (int kind in new[] { 0, 2 })
            {
                var px = new int[W * H];
                for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) px[y * W + x] = (int)Back(kind, x, y);
                var dv = new DrawingVisual();
                var top = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32); top.Render(w);
                using (var dc = dv.RenderOpen()) { dc.DrawImage(BitmapSource.Create(W, H, 96, 96, PixelFormats.Bgra32, null, px, W * 4), new Rect(0, 0, W, H)); dc.DrawImage(top, new Rect(0, 0, W, H)); }
                var r = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32); r.Render(dv);
                pics.Add(r);
            }
            Sheet(file, 2, pics);
        }

        static void CatLook(string dir)
        {
            var area = new Rect(0, 0, 3000, 600);
            var pics = new List<BitmapSource>();
            var want = new[] { Cat.Mood.Peek, Cat.Mood.Climb, Cat.Mood.Walk, Cat.Mood.Walk, Cat.Mood.Crouch, Cat.Mood.Swat, Cat.Mood.Swat, Cat.Mood.Watch, Cat.Mood.Watch };
            var at = new[] { 0.9, 0.1, 0.15, 0.4, 0.8, 0.10, 0.2, 1.0, 2.0 };
            var cat = new Cat(2); int k = 0; double inMood = 0; var mood = cat.State; double by = 544;
            for (int i = 0; i < 4000 && k < want.Length; i++)
            {
                if (cat.Step(0.01, 1400, by, 112, by > 540, area) != 0) by = 200;
                if (cat.State != mood) { mood = cat.State; inMood = 0; }
                inMood += 0.01;
                if (mood == want[k] && inMood >= at[k])
                {
                    cat.Picture(600);
                    var px = new int[cat.PxW * cat.PxH];
                    for (int j = 0; j < px.Length; j++)
                    {
                        uint s = (uint)cat.Px[j], d = Back(k % 3 == 1 ? 1 : k % 3, j % cat.PxW, j / cat.PxW), ia = 255 - (s >> 24), o = 0;
                        for (int q = 0; q < 24; q += 8) o |= Math.Min(255, ((s >> q) & 255) + ((d >> q) & 255) * ia / 255) << q;
                        px[j] = (int)(0xFF000000u | o);
                    }
                    pics.Add(BitmapSource.Create(cat.PxW, cat.PxH, 96, 96, PixelFormats.Bgra32, null, px, cat.PxW * 4));
                    k++;
                }
            }
            // walking and running, moment by moment
            var strip = new List<BitmapSource>();
            foreach (var m in new[] { Cat.Mood.Walk, Cat.Mood.Run })
                for (int tries = 0, got = 0; tries < 300 && got < 6; tries++)
                {
                    var w = new Cat(1); double y = -700; int n = 0; if (got > 0) break;
                    for (int i = 0; i < 6000 && got < 6; i++)
                    {
                        y = Math.Min(480, y + 3.2); w.Falling = m == Cat.Mood.Run && i < 1200; w.Bounced = y >= 480;
                        if (w.Step(0.01, 1400, m == Cat.Mood.Run ? y : 540, 100, m == Cat.Mood.Walk, area) != 0) break;
                        if (w.State != m) { n = 0; continue; }
                        if (++n < 12 || (n - 12) % (m == Cat.Mood.Run ? 4 : 6) != 0) continue;
                        w.Picture(600); var px = new int[w.PxW * w.PxH]; for (int j = 0; j < px.Length; j++) px[j] = unchecked((int)0xFFF2F2F2);
                        Mix(px, w.PxW, w.PxH, w.Px, w.PxW, w.PxH, 0, 0); strip.Add(BitmapSource.Create(w.PxW, w.PxH, 96, 96, PixelFormats.Bgra32, null, px, w.PxW * 4)); got++;
                    }
                }
            if (strip.Count > 0) Sheet(Path.Combine(dir, "steps.png"), 6, strip);
            // the tricks, with a bubble coming down over it
            foreach (var m in new[] { Cat.Mood.Run, Cat.Mood.Wait, Cat.Mood.Leap, Cat.Mood.Butt, Cat.Mood.Wash, Cat.Mood.Follow })
            {
                double[] times = m == Cat.Mood.Leap ? new[] { 0.12, 0.2, 0.34 } : m == Cat.Mood.Run ? new[] { 0.1, 0.16, 0.22 } : m == Cat.Mood.Butt ? new[] { 0.1 } : new[] { 1.0 };
                foreach (double wanted in times)
                {
                    bool got = false;
                    for (int tries = 0; tries < 600 && !got; tries++)
                    {
                        cat = new Cat(2); double y = -700, inM = 0;
                        for (int i = 0; i < 9000 && !got; i++)
                        {
                            y += 3.2; if (y > 480) y = 480; if (i % 3000 == 0) y = -700; cat.Falling = i % 3000 < 1200; cat.Bounced = y >= 480;
                            if (cat.Step(0.01, 1400, y, 112, false, area) != 0) y = -900;
                            inM = cat.State == m ? inM + 0.01 : 0;
                            got = inM >= wanted;
                        }
                    }
                    if (!got) { Check("pose " + m, false); continue; }
                    cat.Picture(600); var px = new int[cat.PxW * cat.PxH];
                    for (int j = 0; j < px.Length; j++) px[j] = (int)Back(pics.Count % 3, j % cat.PxW, j / cat.PxW);
                    Mix(px, cat.PxW, cat.PxH, cat.Px, cat.PxW, cat.PxH, 0, 0);
                    pics.Add(BitmapSource.Create(cat.PxW, cat.PxH, 96, 96, PixelFormats.Bgra32, null, px, cat.PxW * 4));
                }
            }
            // asleep, stretching, stroked: once looking right, once left
            foreach (double from in new[] { 1400.0, 1700.0 })
            {
                cat = new Cat(2); by = 544; cat.Sleepy = true;
                foreach (var m in new[] { Cat.Mood.Nap, Cat.Mood.Stretch, Cat.Mood.Purr })
                {
                    if (m == Cat.Mood.Stretch) cat.Sleepy = false;
                    for (int i = 0; i < 4000 && cat.State != m; i++) { cat.Stroke(m == Cat.Mood.Purr, 0.01); cat.Step(0.01, from, by, 112, true, area); }
                    for (int i = 0; i < (m == Cat.Mood.Nap ? 330 : 75); i++) { cat.Stroke(m == Cat.Mood.Purr, 0.01); cat.Step(0.01, from, by, 112, true, area); }
                    if (cat.State != m) { Check("pose " + m, false); continue; }
                    cat.Picture(600); var px = new int[cat.PxW * cat.PxH];
                    for (int j = 0; j < px.Length; j++) px[j] = (int)Back(pics.Count % 3, j % cat.PxW, j / cat.PxW);
                    Mix(px, cat.PxW, cat.PxH, cat.Px, cat.PxW, cat.PxH, 0, 0);
                    pics.Add(BitmapSource.Create(cat.PxW, cat.PxH, 96, 96, PixelFormats.Bgra32, null, px, cat.PxW * 4));
                }
            }
            Sheet(Path.Combine(dir, "cat.png"), 3, pics);
            Check("all poses were reached", k == want.Length);
        }

        // cost of some simulated normal life: same frame timing as the real program, real drawing
        static void Speed(string data, string dir, int count)
        {
            var c = new Controller(data);
            var names = new string[count];
            for (int i = 0; i < count; i++) names[i] = "تاسك رقم " + (i + 1);
            c.AddTasks(names);
            foreach (var t in c.Store.Tasks) { t.Folder = Path.Combine(dir, "f" + t.Id); Directory.CreateDirectory(t.Folder); }
            c.Sync(); Wait(800);
            var me = System.Diagnostics.Process.GetCurrentProcess();
            foreach (bool open in new[] { false, true })
            {
                if (open) { c.Store.Motion = 2; c.AX = c.Area().Width / 2; c.AY = c.Area().Height / 2; Run(c, 1, Away); Run(c, 0.1, new SD.Point((int)c.AX - 3, (int)c.AY)); }
                double life = open ? 5 : 40, spent = 0, dt = 0.0312; int frames = 0;
                var p = new SD.Point((int)c.AX, (int)c.AY);
                double start = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime.TotalSeconds;
                while (spent < life)
                {
                    double x = c.AX, y = c.AY;
                    now += dt; spent += dt; frames++;
                    c.Frame(now, dt, open ? p : Away, false);
                    double v = Math.Sqrt((c.AX - x) * (c.AX - x) + (c.AY - y) * (c.AY - y)) / dt;
                    dt = open || v > 60 * c.S ? 0.0156 : 0.0312;
                }
                double used = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime.TotalSeconds - start;
                log.WriteLine(string.Format("INFO {0} tasks, {1}: {2:0.00}% of the machine, {3:0.0} frames/s", count, open ? "mouse on it (all open)" : "normal", used / life / Environment.ProcessorCount * 100, frames / life));
            }
            c.Store.Motion = 0; c.Calm = true; c.AY = c.Area().Bottom - 60 * c.S; Run(c, 1, Away);
            for (int i = 0; i < 4000 && c.Cat.State != Cat.Mood.Nap; i++) Run(c, 0.03, Away);
            double t0 = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime.TotalSeconds;
            for (int i = 0; i < 300; i++) { now += 0.1; c.Frame(now, 0.05, Away, false); }
            log.WriteLine(string.Format("INFO {0} tasks, calm (battery): {1:0.00}% of the machine", count, (System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime.TotalSeconds - t0) / 30 / Environment.ProcessorCount * 100));
            me.Refresh();
            log.WriteLine("INFO " + count + " tasks: " + System.Diagnostics.Process.GetCurrentProcess().PrivateMemorySize64 / 1048576 + " MB");
            c.Stop();
        }

        static void FromWindows(string data, string dir)
        {
            var c = new Controller(data); c.Quiet = true;
            c.AddTasks(new[] { "أساسي" });
            var main = c.Store.Current();
            string a = Path.Combine(dir, "مشروع £ 'س' & 1!@"), b = Path.Combine(dir, "تاني");
            Directory.CreateDirectory(a); Directory.CreateDirectory(b);
            Controller.Send(dir, a); c.TakeInbox(); Wait(200);
            var t = c.Store.Open.FirstOrDefault(x => x.Folder == a);
            Check("folder becomes a task named after it", t != null && t.Title == Path.GetFileName(a) && c.ById.ContainsKey(t.Id));
            Check("the current task is not changed", c.Store.Current() == main);
            Check("no card, no question", !Application.Current.Windows.OfType<Card>().Any());
            Run(c, 0.7, Away); double swell = c.ById[t.Id].D; Run(c, 3, Away);
            Check("its bubble swells for a moment instead", swell > 40 * c.S && c.ById[t.Id].D < 34 * c.S);
            Check("saved, and its folder is watched", Store.Load(data).Open.Any(x => x.Folder == a) && c.Watches.ContainsKey(t.Id));
            Controller.Send(dir, a + "\\"); c.TakeInbox();
            Check("same folder twice is one task", c.Store.Open.Count() == 2);
            for (int i = 0; i < 5; i++) { Directory.CreateDirectory(b + i); Controller.Send(dir, b + i); }
            c.TakeInbox();
            Check("several at once are all added, in order", c.Store.Open.Count() == 7 && c.Store.Tasks[2].Title == "تاني0" && c.Store.Tasks[6].Title == "تاني4");
            Check("nothing is left waiting", Directory.GetFiles(Path.Combine(dir, "inbox")).Length == 0);
            c.Edit(main, true); Wait(200);
            var e = Application.Current.Windows.OfType<EditCard>().First(); e.NotesBox.Text = "بكتب";
            Controller.Send(dir, b); c.TakeInbox(); Wait(200);
            Check("adding does not close a card being typed in", e.IsVisible && e.NotesBox.Text == "بكتب" && c.Store.Open.Count() == 8);
            Controller.Send(dir, "D:\\"); c.TakeInbox();
            Check("a whole drive keeps its slash", c.Store.Tasks.Last().Folder == "D:\\" && c.Store.Tasks.Last().Title.StartsWith("D:"));
            Check("command line for Windows", Shell.MenuCommand(@"E:\a b\x.exe") == "\"E:\\a b\\x.exe\" --add \"%1\"");
            c.Stop();
        }

        // it keeps clear of the place where the work is, waits when it is wanted, and stays put with Ctrl
        static void AtWork(string data)
        {
            var c = Sample(data); c.Quiet = true; var a = c.Area(); double S = c.S, R = Controller.MainD / 2 * S; uint stamp = 1; Rect? caret = null; bool files = false;
            c.Desk.Caret = delegate { return caret; };
            Action<SD.Point, bool, bool, bool> step = delegate(SD.Point m, bool down, bool ctrl, bool key) { if (key) stamp++; now += 0.03; c.Desk.Feed(now, m, down, ctrl, stamp, delegate { return c.ById.Values.Any(b => b.Hit(m.X, m.Y, 4 * S)); }, delegate { return c.ById.Values.Any(b => b.Hit(m.X, m.Y, 8 * S)); }, delegate { return files; }); c.Frame(now, 0.03, m, down); };
            Action<SD.Point> click = delegate(SD.Point m) { stamp++; step(m, true, false, false); step(m, true, false, false); step(m, false, false, false); };
            Func<SD.Point, double> gap = delegate(SD.Point m) { return c.ById.Values.Min(b => Math.Sqrt(Math.Pow(b.X - m.X, 2) + Math.Pow(b.Y - m.Y, 2)) - b.D / 2); };
            var mid = new SD.Point((int)(a.Left + a.Width / 2), (int)(a.Top + a.Height / 2)); double worst;

            // floating right where the user clicks
            c.Store.Cat = false; Run(c, 3, Away); c.AX = mid.X + 90 * S; c.AY = mid.Y - 60 * S; c.Lift(0, 0); Run(c, 3.5, Away); c.AX = mid.X + 90 * S; c.AY = mid.Y - 60 * S;
            foreach (var b in c.ById.Values) { b.X = c.AX; b.Y = c.AY; }
            var hand = new SD.Point(mid.X, mid.Y); click(hand); double took = 0; while (took < 10 && gap(hand) < 90 * S) { step(hand, false, false, false); took += 0.03; }
            log.WriteLine("INFO out of the way of a click after " + took.ToString("0.0") + " s"); Check("floating where the work is, it moves aside", took < 3);
            worst = 1e9; double flew = 0; c.Store.Cat = true; for (int i = 0; i < 4000; i++) { if (i % 200 == 0) click(hand); step(hand, false, false, false); worst = Math.Min(worst, gap(hand)); flew = Math.Max(flew, a.Bottom - c.AY); }
            log.WriteLine("INFO two minutes of work in the middle: nearest " + worst.ToString("0") + "px, flew " + flew.ToString("0") + "px high"); Check("two minutes of work: never in front of it, and it goes on playing", worst > 40 * S && flew > 250 * S);

            // typing at the bottom of the screen, as in a chat
            c.Desk.Clear(); c.Store.Cat = false; int n = 0; while (n++ < 6000 && c.Now != Controller.Phase.Rest) Run(c, 0.03, Away);
            caret = new Rect(c.AX - 30, a.Bottom - 80 * S, 1, 20); var line = new SD.Point((int)c.AX - 30, (int)(a.Bottom - 70 * S)); var far = new SD.Point((int)a.Left + 5, (int)a.Top + 5);
            for (int i = 0; i < 500; i++) { step(far, false, false, i % 6 == 0); if (i % 50 == 0) Wait(5); }
            log.WriteLine("INFO typing next to it on the taskbar: " + gap(line).ToString("0") + "px away"); Check("typing at the bottom: it rolls away from the text", gap(line) > 150 * S && Math.Abs(c.AX - line.X) > 300 * S);
            caret = null;

            // moving the mouse about is not work, neither is the mouse resting
            c.Desk.Clear(); for (int i = 0; i < 200; i++) step(new SD.Point(300 + i * 3, 300 + i % 40), false, false, true); for (int i = 0; i < 60; i++) step(new SD.Point(900, 339), false, false, false);
            Check("moving the mouse is not work", !c.Desk.Working(now));

            // chased by the mouse, all over the screen and into the corners
            Action<double> put = delegate(double h) { c.Desk.Clear(); c.AX = mid.X; c.AY = h; c.Lift(0, 0); for (int i = 0; i < 130; i++) step(far, false, false, false); };
            put(mid.Y); c.Store.Cat = true; double tx = mid.X - 500 * S, ty = mid.Y; int touch = 0, near = 0, all2 = 0; bool opened = false; var rn = new Random(7); double gx = tx, gy = ty;
            for (int i = 0; i < 8000; i++)
            {
                if (i % 60 == 0) { bool hunt = rn.NextDouble() < 0.6; gx = hunt ? c.AX : a.Left + rn.NextDouble() * a.Width; gy = hunt ? c.AY : a.Top + rn.NextDouble() * a.Height; }
                double dx = gx - tx, dy = gy - ty, d = Math.Sqrt(dx * dx + dy * dy) + 0.01, v = Math.Min(d, 450 * S * 0.03); tx += dx / d * v; ty += dy / d * v;
                var m = new SD.Point((int)tx, (int)ty); step(m, false, false, false); all2++; if (c.MainBubble.Hit(tx, ty, 0)) touch++; if (gap(m) < 25 * S) near++; opened |= c.Expanded;
            }
            log.WriteLine("INFO chased for four minutes: under the mouse " + (100.0 * touch / all2).ToString("0.0") + "% of the time, any bubble within 25px " + (100.0 * near / all2).ToString("0.0") + "%");
            Check("it and the mouse push each other away", touch < all2 * 0.02 && near < all2 * 0.06 && !opened);
            // the mouse lies still in the corner where the bubble rests
            c.Store.Cat = false; c.Desk.Clear(); c.AX = a.Right - R - 5; c.AY = a.Bottom - 2 * R; c.Throw(0, 0); Run(c, 5, Away); var corner = new SD.Point((int)(c.AX - 70 * S), (int)(a.Bottom - 30 * S)); double took2 = 0; for (int i = 0; i < 400; i++) { step(corner, false, false, false); if (gap(corner) < 80 * S) took2 = i * 0.03; }
            log.WriteLine("INFO cornered on the taskbar: free after " + took2.ToString("0.0") + " s"); Check("cornered, it gets out over the mouse", took2 < 5);

            // Ctrl, then the mouse goes for it
            int caught = 0, still = 0, stays = 0, thrown = 0; c.Store.Cat = true;
            for (int q = 0; q < 12; q++)
            {
                put(mid.Y); double ang = q * Math.PI / 6, x = c.AX + 330 * S * Math.Cos(ang), y = c.AY + 330 * S * Math.Sin(ang);
                for (int i = 0; i < 8; i++) step(new SD.Point((int)x, (int)y), false, true, i == 0);
                for (int i = 0; i < 60; i++) { double dx = c.AX - x, dy = c.AY - y, d = Math.Sqrt(dx * dx + dy * dy); if (d < 6) break; double v = Math.Min(d, 700 * S * 0.03); x += dx / d * v; y += dy / d * v; step(new SD.Point((int)x, (int)y), false, true, false); }
                var m = new SD.Point((int)x, (int)y); if (c.MainBubble.Hit(x, y, 0)) caught++;
                step(m, false, true, false); if (!c.Expanded) for (int i = 0; i < 4; i++) step(m, false, false, false); if (c.MainBubble.Hit(x, y, 0)) stays++;       // Ctrl let go on it
                for (int i = 0; i < 25; i++) step(m, false, false, false); if (c.Expanded) still++;
                c.Collapse(); c.Throw(900 * S, -500 * S); double fx = c.AX; for (int i = 0; i < 20; i++) step(m, false, true, false); if (Math.Abs(c.AX - fx) > 150 * S) thrown++;      // Ctrl still down
            }
            log.WriteLine("INFO with Ctrl, 12 times: reached " + caught + ", stayed after letting go " + stays + ", opened " + still + ", flew when thrown " + thrown); Check("Ctrl, and it can be caught, opened and thrown", caught == 12 && stays == 12 && still == 12 && thrown == 12);

            // a file on its way to it
            put(mid.Y); c.Store.Cat = false; files = true; double cx = c.AX - 400 * S, cy = c.AY; for (int i = 0; i < 40; i++) { double dx = c.AX - cx, dy = c.AY - cy, d = Math.Sqrt(dx * dx + dy * dy); if (d > 5) { double v = Math.Min(d, 700 * S * 0.03); cx += dx / d * v; cy += dy / d * v; } step(new SD.Point((int)cx, (int)cy), true, false, false); }
            Check("a file being dragged reaches it", c.MainBubble.Hit(cx, cy, 0)); files = false; step(far, false, false, false);

            // the icon next to the clock
            c.TrayMenu(new Point(a.Right - 150, a.Bottom + 20)); Wait(400); var tm = Application.Current.Windows.OfType<MenuCard>().FirstOrDefault();
            Check("its menu opens next to the icon, inside the screen", tm != null && (tm.Left + tm.ActualWidth) * S <= a.Right && (tm.Top + tm.ActualHeight) * S <= a.Bottom && (tm.Top + tm.ActualHeight) * S > a.Bottom - 40 * S && (tm.Left + tm.ActualWidth) * S > a.Right - 160 * S && tm.Top * S >= a.Top);
            foreach (Card k in Application.Current.Windows.OfType<Card>().ToList()) k.Close();
            var list = c.BuildTray(); Check("the tray menu has the main task's entries, the other tasks and the settings", list.Count(k => k.Text != null && k.Text.StartsWith("انقل على: ")) == Math.Min(8, c.Store.Open.Count() - 1) && list.Any(k => k.Text == "الإعدادات…") && list.Any(k => k.Text == "ضيف تاسك") && list.Last().Text == "اقفل");
            var other = c.Store.Open.First(k => k != c.Store.Current()); c.Store.AskNote = false; list.First(k => k.Text == "انقل على: " + other.Title).Act(); Check("and switches", c.Store.Current() == other);

            // Ctrl
            put(mid.Y); c.Desk.Clear(); var at2 = new SD.Point((int)(c.AX + 100 * S), (int)c.AY); for (int i = 0; i < 12; i++) step(at2, false, true, true); double px = c.AX, py = c.AY; step(at2, true, true, true); step(at2, false, true, true); for (int i = 0; i < 100; i++) step(at2, false, true, true);
            Check("Ctrl held: it stays exactly there, even next to a click", Math.Abs(c.AX - px) < 8 * S && Math.Abs(c.AY - py) < 8 * S);
            var aside2 = new SD.Point((int)(c.AX + 170 * S), (int)c.AY); step(aside2, false, false, false); step(aside2, false, false, false); Check("let go beside it, it lives on", !c.Desk.Pinned);

            // over it, a file or a click on it is not work elsewhere
            c.Desk.Clear(); var on = new SD.Point((int)c.MainBubble.X, (int)c.MainBubble.Y); step(on, true, false, true); step(on, true, false, true); step(on, false, false, false); Check("a click on the bubble itself is not work", !c.Desk.Working(now));
            c.Desk.Clear(); click(new SD.Point((int)c.AX + 60, (int)c.AY + 60)); for (int i = 0; i < 700; i++) step(far, false, false, false); Check("the place is free again after a while", !c.Desk.Working(now));
            c.Stop();
        }

        // a video in a window: found by what keeps moving, and left alone
        static void OnFilm(string data)
        {
            const int W = Motion.W * Motion.Sub, H = Motion.H * Motion.Sub; var rnd = new Random(5); var m = new Motion();
            Action<int, Action<int[], int>> play = delegate(int n, Action<int[], int> draw) { for (int i = 0; i < n; i++) { var px = new int[W * H]; for (int k = 0; k < px.Length; k++) px[k] = 0xF0F0F0; draw(px, i); m.Add(px, null); } };
            Action<int[], int, int, int, int, Func<int, int, int>> box = delegate(int[] px, int x, int y, int w, int h, Func<int, int, int> f) { for (int j = y; j < y + h; j++) for (int i = x; i < x + w; i++) px[j * W + i] = f(i, j); };
            play(8, delegate(int[] px, int i) { box(px, 30, 24, 90, 51, delegate { return rnd.Next(0xFFFFFF); }); });
            var f1 = m.Found(); log.WriteLine("INFO film found at " + string.Join(" ", f1));
            Check("a playing video is found where it is", f1.Count == 1 && f1[0].X == 10 && f1[0].Y == 8 && f1[0].Width == 30 && f1[0].Height == 17);
            m.Clear(); play(40, delegate(int[] px, int i) { if (i % 2 == 0) box(px, 50, 50, 1, 4, delegate { return 0; }); box(px, 180, 100, 9, 6, delegate { return rnd.Next(0xFFFFFF); }); box(px, 20, 30, i, 3, delegate { return 0; }); });
            Check("a cursor, a clock and typing are not", m.Found().Count == 0);
            m.Clear(); play(12, delegate(int[] px, int i) { if (i > 3 && i < 6) box(px, 0, 0, W, H, delegate { return rnd.Next(0xFFFFFF); }); }); Check("switching windows is not", m.Found().Count == 0);
            m.Clear(); play(60, delegate(int[] px, int i) { box(px, 30, 24, 90, 51, delegate(int p, int q) { return i / 15 * 0x202020 + (p * 7 + q * 3) % 40; }); box(px, 60, 33, 27, 36, delegate { return rnd.Next(0xFFFFFF); }); });
            var f2 = m.Found(); Check("someone talking in front of a still wall is", f2.Count == 1 && f2[0].X <= 20 && f2[0].X + f2[0].Width >= 29);
            play(40, delegate(int[] px, int i) { }); Check("and is forgotten once it is gone", m.Found().Count == 0);
            var scr = new SD.Rectangle(0, 0, 1920, 1080); var cov = Videos.Cover(scr, new List<Rect> { new Rect(300, 300, 200, 200) }); m.Clear();
            for (int i = 0; i < 12; i++) { var px = new int[W * H]; for (int y = 31; y < 49; y++) for (int x = 31; x < 49; x++) px[y * W + x] = rnd.Next(0xFFFFFF); m.Add(px, cov); }
            Check("the bubbles themselves are not", m.Found().Count == 0);

            var c = Sample(data); c.Quiet = true; var a = c.Area(); double S = c.S, R = Controller.MainD / 2 * S;
            Func<double> cover = delegate { double most = 0; foreach (var b in c.ById.Values) foreach (var f in c.Films) { double dx = Math.Max(0, Math.Max(f.Left - b.X, b.X - f.Right)), dy = Math.Max(0, Math.Max(f.Top - b.Y, b.Y - f.Bottom)); if (dx * dx + dy * dy < b.D * b.D / 4) most = Math.Max(most, b.D / 2 - Math.Sqrt(dx * dx + dy * dy)); } return most; };
            Action<double> sec = delegate(double n) { for (double t = 0; t < n; t += 2) { Run(c, 2, Away); c.Observe(new Seen { Title = "film", Exe = "vlc" }, at0 = at0.AddSeconds(2)); } };
            at0 = DateTime.UtcNow;
            foreach (string where in new[] { "left", "right", "high", "middle" })
            {
                var film = where == "left" ? new Rect(a.Left, a.Top + 80, a.Width * 0.7, a.Height - 100) : where == "right" ? new Rect(a.Left + a.Width * 0.35, a.Top + 60, a.Width * 0.65, a.Height - 60) : where == "high" ? new Rect(a.Left, a.Top, a.Width, a.Height - 2 * R - 60 * S) : new Rect(a.Left + a.Width * 0.25, a.Top + 60, a.Width * 0.5, a.Height - 60);
                c.Films = new List<Rect>(); c.AX = film.Left + film.Width / 2; c.AY = film.Top + film.Height / 2; c.Lift(0, 0); Run(c, 4, Away);
                c.Films = new List<Rect> { film }; double took = 0, clear = -1; while (took < 30 && (clear < 0 || took - clear < 4)) { Run(c, 0.1, Away); took += 0.1; if (cover() > 0) clear = -1; else if (clear < 0) clear = took; }
                double worst = 0, first = -1, up2 = 0, paws = 0; for (int i = 0; i < 2400; i++) { Run(c, 0.1, Away); if (i % 20 == 0) c.Observe(new Seen { Title = "film", Exe = "vlc" }, at0 = at0.AddSeconds(2)); worst = Math.Max(worst, cover()); up2 = Math.Max(up2, a.Bottom - c.AY);
                    if (c.Cat.Visible) { if (first < 0) first = i / 10.0; if (c.Cat.X + 38 * S > film.Left && c.Cat.X - 38 * S < film.Right && film.Bottom > a.Bottom - 60 * S) paws++; } }
                log.WriteLine(string.Format("INFO video {0}: off it after {1:0.0} s, then four minutes: at most {2:0.0}px over it, first cat after {3:0} s, flew {4:0}px high, cat over it {5}", where, clear, worst, first, up2, paws));
                Check(where + ": it leaves the video and does not come back", clear > 0 && clear < 8 && worst < 5 * S && !c.Hushed);
                Check(where + (where == "high" ? ": too little room to fly, it lies still" : ": beside it the cat comes and it flies"), where == "high" ? first < 0 && up2 < 2 * R + 60 * S : first >= 0 && first < 60 && up2 > 250 * S && paws == 0);
            }
            c.AX = c.Films[0].Left + c.Films[0].Width / 2; c.AY = a.Top + a.Height / 2; c.Throw(0, 0); Run(c, 2.4, Away); bool stayed = Math.Abs(c.AX - c.Films[0].Left - c.Films[0].Width / 2) < 40 * S; Run(c, 12, Away);
            Check("put there by hand it is given a moment, then moves aside", stayed && cover() < 5 * S);
            c.Films = new List<Rect> { new Rect(a.Left, a.Top, a.Width, a.Height) }; c.Observe(new Seen(), at0 = at0.AddSeconds(2)); bool hid = c.Hushed;
            c.Wake(); c.Observe(new Seen(), at0 = at0.AddSeconds(2)); bool called = !c.Hushed; c.Films = new List<Rect>(); c.Observe(new Seen(), at0 = at0.AddSeconds(2));
            c.Films = new List<Rect> { new Rect(a.Left, a.Top, a.Width, a.Height) }; c.Observe(new Seen(), at0 = at0.AddSeconds(2)); bool again = c.Hushed; c.Films = new List<Rect>(); c.Observe(new Seen(), at0 = at0.AddSeconds(2));
            Check("a video over everything hides it, and it returns", hid && called && again && !c.Hushed);
            c.Store.Shy = false; c.Films = new List<Rect> { new Rect(a.Left, a.Top, a.Width, a.Height) }; c.Observe(new Seen(), at0 = at0.AddSeconds(2)); Check("switched off, nothing changes", !c.Hushed); c.Store.Shy = true;
            c.Films = new List<Rect>(); double up = 0; c.Now = Controller.Phase.Rest; for (int i = 0; i < 90; i++) { Run(c, 1, Away); up = Math.Max(up, a.Bottom - c.AY); } Check("afterwards the cat and the floating go on", up > 200 * S);
            c.Stop();
        }
        static DateTime at0;

        // a real window with moving pictures, for a few seconds
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint f);
        static void LiveFilm(bool silent)
        {
            var names = Sound.Players(); var clockS = System.Diagnostics.Stopwatch.StartNew(); for (int i = 0; i < 20; i++) Sound.Players(); log.WriteLine("INFO playing sound: " + string.Join(", ", names) + "; asking takes " + (clockS.Elapsed.TotalMilliseconds / 20).ToString("0.0") + " ms");
            List<Rect> got = null; var v = new Videos(delegate(List<Rect> l) { got = l; });
            string me = System.Diagnostics.Process.GetCurrentProcess().ProcessName; v.Players = delegate { return new HashSet<string>(StringComparer.OrdinalIgnoreCase) { silent ? "someone else" : me }; }; var sc = System.Windows.Forms.Screen.PrimaryScreen.Bounds; v.Look(sc, new List<Rect>()); v.On = true;
            const int w = 480, h = 270; var bmp = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgr32, null); var rnd = new Random();
            var win = new Window { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowActivated = false, ShowInTaskbar = false, Topmost = true, Width = w, Height = h, Left = silent ? 800 : 200, Top = 150, Content = new System.Windows.Controls.Image { Source = bmp } };
            win.Show(); var px = new int[w * h]; var clock = System.Diagnostics.Stopwatch.StartNew(); double seen = 0;
            Wait(3000); bool before = got != null && got.Count > 0; bool awake = Videos.Playing();
            SetThreadExecutionState(0x80000002); clock.Restart();
            while (clock.Elapsed.TotalSeconds < 9) { int sh = rnd.Next(); for (int i = 0; i < px.Length; i++) px[i] = ((i % w / 40 + i / w / 40 + sh) * 7919 & 255) * 0x010101; bmp.WritePixels(new Int32Rect(0, 0, w, h), px, w * 4, 0); Wait(60); if (seen == 0 && got != null && got.Count > 0) seen = clock.Elapsed.TotalSeconds; }
            SetThreadExecutionState(0x80000000); win.Close(); v.Stop();
            log.WriteLine("INFO screen kept on by something else: " + awake + "; found after " + seen.ToString("0.0") + " s at " + (got == null ? "-" : string.Join(" ", got)) + ", really 200,150,480,270");
            if (silent) { Check("a window that moves without a sound is not a video", got == null || got.Count == 0); return; }
            Check("a real moving window is found", got != null && got.Any(f => Math.Abs(f.X - 200) < 32 && Math.Abs(f.Y - 150) < 32 && Math.Abs(f.Width - 480) < 64 && Math.Abs(f.Height - 270) < 64) && seen < 5 && !before);
        }

        // work done through Claude: the window shows a conversation's name
        static void Talking(string data, string dir)
        {
            dir = Path.GetFullPath(dir); string root = Path.Combine(dir, "projects"), a = Path.Combine(dir, "## A ! تقرير"), b = Path.Combine(dir, "B"), sub = Path.Combine(a, "نهائي");
            foreach (string d in new[] { root + "\\one", root + "\\two", a, b, sub }) Directory.CreateDirectory(d);
            var js = new System.Web.Script.Serialization.JavaScriptSerializer();
            Func<string, string, string> talk = delegate(string t, string cwd) { return "{\"type\":\"user\",\"message\":{\"text\":\"" + new string('x', 300000) + " \\\"cwd\\\":\\\"C:\\\\no\\\"\",\"input\":{\"cwd\":\"C:\\\\no\"}},\"cwd\":" + js.Serialize(cwd) + ",\"sessionId\":\"s\"}\n{\"type\":\"custom-title\",\"customTitle\":" + js.Serialize(t) + ",\"sessionId\":\"s\"}\n"; };
            string f1 = root + "\\one\\1.jsonl", f2 = root + "\\two\\2.jsonl", f3 = root + "\\two\\3.jsonl";
            File.WriteAllText(f1, talk("old name", a) + talk("مراجعة \"تقرير\" 2026", sub)); File.WriteAllText(f2, talk("something else", Path.GetTempPath())); File.WriteAllText(f3, talk("letters", b) + talk("letters", dir));
            var c = new Controller(data); c.Quiet = true; c.Store.Cat = false; c.AddFolders(new List<string> { a, b }); Wait(500);
            TaskItem A = c.Store.Tasks[0], B = c.Store.Tasks[1]; var at = DateTime.UtcNow; var talks = new Talks(root);
            Action<string, string, double, double> look = delegate(string title, string exe, double sec, double idle) { for (double q = 0; q < sec; q += 2) { at = at.AddSeconds(2); var s = new Seen { Title = title, Exe = exe, Idle = idle < 0 ? q : idle }; talks.Fill(s); c.Observe(s, at); } };
            string front = "مراجعة \"تقرير\" 2026 — Claude";
            look(front, "claude", 600, 0); Check("ten minutes in a conversation about the task are ten minutes", Math.Abs(A.Secs - 600) < 3 && B.Secs == 0);
            double was = A.Secs; look("something else — Claude", "claude", 600, 0); look("Claude", "claude", 60, 0); look("old name — Claude", "claude", 60, 0); look(front, "firefox", 60, 0);
            Check("other conversations, old names and browsers do not count", A.Secs == was && B.Secs == 0);
            look(front, "claude", 1200, -1); look(front, "claude", 2, 0); Check("leaving it to work alone does not count", A.Secs - was <= 34);
            foreach (Card k in Application.Current.Windows.OfType<Card>().ToList()) k.Close();      // "back after 20 minutes"
            look("letters — Claude", "claude", 60, 0); Check("a conversation that moved elsewhere counts for where it began, and its task becomes the main one", Math.Abs(B.Secs - 60) < 3 && c.Store.Current() == B);
            File.AppendAllText(f1, talk("renamed", a)); talks = new Talks(root); was = A.Secs; look("renamed — Claude", "claude", 20, 0); Check("a new name is found", Math.Abs(A.Secs - was - 20) < 3);
            using (new FileStream(f1, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite)) { talks = new Talks(root); was = A.Secs; look("renamed — Claude", "claude", 20, 0); Check("while Claude is writing to it", A.Secs > was); }
            var none = new Seen { Title = front, Exe = "claude" }; new Talks(Path.Combine(dir, "not there")).Fill(none); Check("without Claude Code nothing happens", none.Folder == null);
            c.Stop();
        }

        // a task that is one file
        static void OneFile(string data, string dir)
        {
            dir = Path.GetFullPath(dir); string sub = Path.Combine(dir, "folder"); Directory.CreateDirectory(sub);
            var c = new Controller(data); c.Quiet = true; c.AddFolders(new List<string> { sub }); var t = c.Store.Tasks[0];
            // one file, of any type
            string f1 = Path.Combine(dir, "خطة العمل v2.rvt"), f2 = Path.Combine(dir, "Budget.xlsx"), f3 = Path.Combine(dir, "clip & notes.xyz");
            foreach (string f in new[] { f1, f2, f3 }) File.WriteAllText(f, "x");
            foreach (string f in new[] { f1, f2, f3, f2 }) Controller.Send(dir, f);
            int had = c.Store.Tasks.Count; c.TakeInbox(); Wait(1200);
            var one = c.Store.Tasks.Skip(had).ToList();
            Check("files of any type become tasks, each once, without the extension", one.Count == 3 && one[0].Title == "خطة العمل v2" && one[1].Folder == f2 && one[2].Title == "clip & notes" && one.All(x => c.Watches[x.Id].Only != null));
            Func<string, string, string> whose = delegate(string title, string exe) { var m = Finder.Find(new Seen { Title = title, Exe = exe }, c.Watches, null); return m == null ? "-" : one.FindIndex(x => x.Id == m.TaskId).ToString(); };
            Check("time counts for a file of any type", whose("Autodesk Revit 2025 - [خطة العمل v2 - Floor Plan]", "Revit") == "0" && whose("Budget - Excel", "EXCEL") == "1" && whose("clip & notes.xyz - App", "app") == "2" && whose("Budget.xlsx — Firefox", "firefox") == "1");
            Check("something else with that name does not count", whose("Budget - Word", "WINWORD") == "-" && whose("Budget - Message (HTML)", "OUTLOOK") == "-" && whose("Budget - Google Search — Firefox", "firefox") == "-" && whose("Budget.docx - Word", "WINWORD") == "-");
            File.AppendAllText(f1, "y"); File.WriteAllText(Path.Combine(dir, "next to it.txt"), "x"); Wait(3600);
            Check("a change in it is noted, its neighbours are not", c.Logs[one[0].Id].Last != null && c.Logs[one[0].Id].Last.Kind == "mod" && c.Logs[one[0].Id].Items.All(x => x.Path == f1) && c.LastChange(one[0], false).StartsWith("اتعدّل"));
            // saved the way some programs do it: the old one is renamed, a new one is written
            File.Move(f2, f2 + ".bak"); File.WriteAllText(f2, "new"); Wait(3600);
            Check("saving through a second file is not a rename", one[1].Folder == f2 && c.Logs[one[1].Id].Last.Kind != "del");
            string f4 = Path.Combine(dir, "خطة نهائية.rvt"); File.Move(f1, f4); Wait(3600);
            Check("renamed: the task goes with it", one[0].Folder == f4 && one[0].Title == "خطة نهائية" && c.Watches[one[0].Id].Target == f4 && c.Logs[one[0].Id].Last.Kind == "ren" && Store.Load(data).Tasks.Any(x => x.Folder == f4));
            DateTime then = c.Logs[one[0].Id].Last.At; Wait(1200); File.AppendAllText(f4, "z"); Wait(3600);
            Check("and is still followed", c.Logs[one[0].Id].Last.At > then.AddSeconds(1) && c.Logs[one[0].Id].Last.Path == f4);
            Check("its menu speaks of a file", c.BuildMenu(one[0], false).Any(x => x.Text == "افتح الملف") && c.BuildMenu(t, false).Any(x => x.Text == "افتح الفولدر") && c.BuildMenu(t, false).Any(x => x.Text == "اربط بملف تاني…"));
            Check("both folders and files get the entry", Shell.Verbs.Length == 2 && Shell.Verbs.Any(v => v.Contains(@"\*\")) && Shell.Verbs.Any(v => v.Contains("Directory")));
            // a shortcut to a file is that file
            string lnk = Path.Combine(dir, "to it.lnk"); object w = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            object l = w.GetType().InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, w, new object[] { lnk });
            l.GetType().InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, l, new object[] { f3 }); l.GetType().InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, l, null);
            int n = c.Store.Tasks.Count; c.AddFolders(new List<string> { lnk }); Check("a shortcut stands for its file", Shell.Real(lnk) == f3 && c.Store.Tasks.Count == n);
            File.Delete(f3); Wait(3600); Check("deleted: noted, the task stays", c.Logs[one[2].Id].Last.Kind == "del" && c.Store.Open.Contains(one[2]));
            c.Stop();
        }

        static void Icon(string dir)       // the program's icon, made of the same film
        {
            int[] sizes = { 16, 20, 24, 32, 48, 256 };
            var pngs = new List<byte[]>(); var show = new List<BitmapSource>();
            foreach (int n in sizes)
            {
                int big = n < 64 ? n * 4 : n; var px = new int[big * big]; var sum = new int[big * big];
                var f = new FilmState { Cx = big / 2f, Cy = big / 2f, R = big * 0.47f, Seed = 0.37f, Time = 12 };
                Film.Render(px, big, f);
                for (int i = 0; i < 3; i++) Film.Over(sum, big, px, big, big, big / 2, big / 2, 1);     // denser, so it shows at 16 px
                BitmapSource s = BitmapSource.Create(big, big, 96, 96, PixelFormats.Pbgra32, null, sum, big * 4);
                if (big != n) s = new TransformedBitmap(s, new ScaleTransform((double)n / big, (double)n / big));
                var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(s));
                using (var m = new MemoryStream()) { e.Save(m); pngs.Add(m.ToArray()); }
            }
            using (var w = new BinaryWriter(File.Create(Path.Combine(dir, "bubble.ico"))))
            {
                w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
                int at = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++) { w.Write((byte)(sizes[i] & 255)); w.Write((byte)(sizes[i] & 255)); w.Write((short)0); w.Write((short)1); w.Write((short)32); w.Write(pngs[i].Length); w.Write(at); at += pngs[i].Length; }
                foreach (var p in pngs) w.Write(p);
            }
            Check("icon written", true);
        }

        // between two pictures only the window moves, and it stays where the bubble is
        static void Thirty(string data)
        {
            var c = Sample(data);
            Run(c, 1, Away);
            c.AY = c.Area().Top + 200; c.Throw(600 * c.S, 0);
            int before = c.MainBubble.Pictures; double worst = 0; int frames = 0;
            for (double t = 0; t < 3; t += 0.0156)
            {
                now += 0.0156; c.Frame(now, 0.0156, Away, false); frames++;
                var b = c.MainBubble; worst = Math.Max(worst, Math.Max(Math.Abs(b.Left + b.Box / 2.0 - b.X), Math.Abs(b.Top + b.Box / 2.0 - b.Y)));
            }
            int made = c.MainBubble.Pictures - before;
            log.WriteLine("INFO " + frames / 3 + " moves/s, " + made / 3 + " pictures/s, window off by at most " + worst.ToString("0.0") + "px");
            Check("moves about 60 times a second, repaints about 30", frames > 180 && made >= 90 && made < 130);
            Check("the window follows the bubble", worst <= 1.6);
        }

        static void Time(string name, int n, Action a)
        {
            a(); var me = System.Diagnostics.Process.GetCurrentProcess(); me.Refresh();
            var u = me.UserProcessorTime; var k = me.PrivilegedProcessorTime; var w = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < n; i++) a();
            w.Stop(); me.Refresh();
            log.WriteLine(string.Format("INFO {0}: {1:0.000} ms each (cpu {2:0.000} own code + {3:0.000} Windows)", name, w.Elapsed.TotalMilliseconds / n, (me.UserProcessorTime - u).TotalMilliseconds / n, (me.PrivilegedProcessorTime - k).TotalMilliseconds / n));
        }

        // where one frame's time goes
        static void Profile(string data)
        {
            var c = Sample(data);
            Run(c, 2, Away);
            var b = c.MainBubble; var sm = c.ById[c.Store.Tasks[1].Id];
            Time("film big", 1500, delegate { Film.Render(b.Px, b.Box, b.Film); });
            Time("film small", 8000, delegate { Film.Render(sm.Px, sm.Box, sm.Film); });
            Time("text over film", 3000, delegate { Film.Over(b.Px, b.Box, b.Label.Px, b.Label.W, b.Label.W, b.Box / 2, b.Box / 2, 1); });
            Time("show big", 1500, delegate { b.Form.Present(b.Px, b.Box, b.Left, b.Top); });
            Time("show small", 1500, delegate { sm.Form.Present(sm.Px, sm.Box, sm.Left, sm.Top); });
            int q = 0; Time("move small", 1500, delegate { q ^= 1; sm.Form.MoveTo(sm.Left + q, sm.Top); });
            Time("show small, moving", 1500, delegate { q ^= 1; sm.Form.Present(sm.Px, sm.Box, sm.Left + q, sm.Top); });
            Time("screen area", 5000, delegate { c.Area(); });
            c.Quiet = true; Time("whole frame, no drawing", 3000, delegate { now += 0.03; c.Frame(now, 0.03, Away, false); });
            c.Quiet = false; Time("whole frame", 1000, delegate { now += 0.03; c.Frame(now, 0.03, Away, false); });
            Time("cursor position", 5000, delegate { var x = System.Windows.Forms.Cursor.Position; var y = System.Windows.Forms.Control.MouseButtons; });
        }

        // watches with known files, without waiting for the disk
        static void Senses(string data, string dir)
        {
            var c = new Controller(data); c.Quiet = true;
            c.AddTasks(new[] { "الأول", "التاني", "التالت" });
            string a = Path.Combine(dir, "مشروع أ"), b = Path.Combine(dir, "مشروع ب"), sub = Path.Combine(b, "جداول");
            foreach (string d in new[] { a, sub }) Directory.CreateDirectory(d);
            foreach (string f in new[] { Path.Combine(a, "خطاب - نهائي.docx"), Path.Combine(a, "same.xlsx"), Path.Combine(b, "same.xlsx"), Path.Combine(sub, "قياسات Q3 (v2).xlsx"), Path.Combine(b, "setup.exe") }) File.WriteAllText(f, "x");
            var T = c.Store.Tasks; T[0].Folder = a; T[1].Folder = b;
            c.Sync(); Wait(2500);
            Func<string, string, string> who = delegate(string title, string exe) { var m = Finder.Find(new Seen { Title = title, Exe = exe }, c.Watches, c.Store.CurrentId); return m == null ? "-" : T.FindIndex(x => x.Id == m.TaskId) + (m.File == null ? "" : ":" + Path.GetFileName(m.File)); };
            Check("Word title without extension, dash inside the name", who("خطاب - نهائي - Word", "WINWORD") == "0:خطاب - نهائي.docx");
            Check("Excel in a subfolder, brackets, unsaved mark", who("قياسات Q3 (v2).xlsx  -  Read-Only - Excel", "EXCEL") == "1:قياسات Q3 (v2).xlsx");
            Check("starred editor title and hidden direction marks", who("*\u200Fقياسات Q3 (v2).xlsx\u200F - Notepad", "notepad") == "1:قياسات Q3 (v2).xlsx");
            Check("full path in the title", who(Path.Combine(sub, "new one.txt") + " - Notepad++", "notepad++").StartsWith("1:"));
            Check("same name in two tasks: the current one wins", who("same.xlsx - Excel", "EXCEL") == "0:same.xlsx");
            c.Store.CurrentId = T[2].Id;
            Check("same name in two tasks, neither current: no guess", who("same.xlsx - Excel", "EXCEL") == "-");
            Check("web page with a similar name is not a file", who("خطاب - نهائي - Google Search — Firefox", "firefox") == "-" && who("خطاب - نهائي.docx — Firefox", "firefox") == "0:خطاب - نهائي.docx");
            Check("other windows mean nothing", who("Inbox - Outlook", "OUTLOOK") == "-" && who("", "x") == "-" && who("Program Manager", "explorer") == "-");
            Check("RustyFiles shows a task's folder", who("مشروع ب - rustyfiles", "rustyfiles") == "1" && who("جداول - rustyfiles", "rustyfiles") == "-" && who("مشروع ب - Google Search", "firefox") == "-");
            Check("signs that no file name can hold do no harm", who("a | b \"c\" <d> - Firefox", "firefox") == "-" && who("خطاب - نهائي.docx | \"My\" Editor", "x") == "0:خطاب - نهائي.docx" && who("what? *new* | x", "x") == "-");
            Check("Explorer folder inside a task", Finder.Find(new Seen { Folder = sub }, c.Watches, null).TaskId == T[1].Id && Finder.Find(new Seen { Folder = dir }, c.Watches, null) == null && Finder.Find(new Seen { Folder = a + " 2" }, c.Watches, null) == null);
            T[2].Folder = sub; c.Sync(); Wait(300);
            Check("a folder inside another: the nearer one", Finder.Find(new Seen { Folder = sub }, c.Watches, null).TaskId == T[2].Id);
            T[2].Folder = ""; c.Sync();
            File.WriteAllText(Path.Combine(a, "لسه جديد.xlsx"), "x"); Wait(4000);
            Check("a file made just now is known", who("لسه جديد - Excel", "EXCEL") == "0:لسه جديد.xlsx");

            // following the work
            c.Store.CurrentId = T[2].Id; c.Store.LastSeen = DateTime.UtcNow;
            var at = DateTime.UtcNow.Date.AddHours(9); if (at > DateTime.UtcNow) at = at.AddDays(-1);
            string word = "خطاب - نهائي - Word", excel = "قياسات Q3 (v2).xlsx - Excel";
            Action<string, double, double> look = delegate(string title, double sec, double idle) { for (double s = 0; s < sec; s += 2) { at = at.AddSeconds(2); c.Observe(new Seen { Title = title, Exe = "app", Idle = idle }, at); } };
            look("Inbox - Outlook", 10, 0);
            look(word, 4, 0); Check("a glance does not switch", c.Store.CurrentId == T[2].Id);
            look(word, 8, 0); Check("staying on its file does", c.Store.CurrentId == T[0].Id && T[0].LastFile.EndsWith("خطاب - نهائي.docx"));
            double was = T[0].DaySecs;
            look(word, 600, 0); Check("ten minutes of work are ten minutes", Math.Abs(T[0].DaySecs - was - 600) < 3);
            was = T[0].DaySecs;
            look(word, 100, 500); look("Inbox - Outlook", 100, 0); Check("nobody there, or another window: not counted", T[0].DaySecs == was);
            look(excel, 4, 0); c.SwitchTo(T[2]); look(excel, 60, 0);
            Check("own choice is respected while the same file is open", c.Store.CurrentId == T[2].Id);
            look(word, 10, 0); Check("never while a card is open", c.Store.CurrentId == T[2].Id);
            foreach (Card k in Application.Current.Windows.OfType<Card>().ToList()) k.Close();
            look(word, 10, 0); look(excel, 10, 0);
            Check("and after another file it follows again", c.Store.CurrentId == T[1].Id);
            c.Store.Auto = false; look(word, 20, 0); Check("switched off: stays", c.Store.CurrentId == T[1].Id); c.Store.Auto = true;
            Check("saved and read back", Store.Load(data).Tasks[0].LastFile == T[0].LastFile);

            // a dialog or a notification takes the front for a moment while the file is being opened
            c.Store.CurrentId = T[2].Id; look("Inbox - Outlook", 60, 0);
            look(word, 4, 0); look("Save As", 2, 0); look(word, 4, 0);
            Check("a short interruption does not start the count again", c.Store.CurrentId == T[0].Id);
            c.Store.CurrentId = T[2].Id; look("Inbox - Outlook", 60, 0);
            for (int i = 0; i < 6; i++) { look(word, 2, 0); look("Inbox - Outlook", 40, 0); }
            Check("glances far apart do not add up", c.Store.CurrentId == T[2].Id);
            look(excel, 10, 0);

            // coming back
            foreach (Card k in Application.Current.Windows.OfType<Card>().ToList()) k.Close();
            Func<int> cards = delegate { return Application.Current.Windows.OfType<ResumeCard>().Count(); };
            T[2].LastActive = DateTime.UtcNow.AddDays(-6); c.Logs.Remove(T[2].Id);
            look("Inbox - Outlook", 4, 600); look("Inbox - Outlook", 4, 0); Check("ten minutes away: silence", cards() == 0);
            look("Inbox - Outlook", 4, 1800); Check("no card while still away", cards() == 0);
            look("Inbox - Outlook", 4, 0); Wait(200); Check("half an hour away: one card", cards() == 1);
            Check("it mentions a forgotten task once a day", c.Store.NudgeDay != null);
            foreach (Card k in Application.Current.Windows.OfType<Card>().ToList()) k.Close();
            look(excel, 4, 1800); look(excel, 6, 0); Check("already back on its file: no card", cards() == 0);
            look("x", 4, 0); at = at.AddHours(9); look("x", 4, 0); Wait(100); Check("after the computer slept: a card", cards() == 1);
            foreach (Card k in Application.Current.Windows.OfType<Card>().ToList()) k.Close();
            for (int i = 0; i < 5; i++) { at = at.AddSeconds(2); c.Observe(new Seen { Full = true, Idle = 3000 }, at); }
            Check("full screen hides it", c.Hushed);
            look("x", 4, 0); Check("and it returns, a film is not absence", !c.Hushed && cards() == 0);
            c.Observe(new Seen { Full = true }, at = at.AddSeconds(2)); c.Wake(); c.Observe(new Seen { Full = true }, at = at.AddSeconds(2));
            Check("called back by hand it stays", !c.Hushed);
            string when; T[1].LastFile = Path.Combine(b, "setup.exe"); T[1].LastFileAt = DateTime.UtcNow.AddMinutes(1);
            Check("a program is never started, its folder opens", Controller.Safe(c.Unfinished(T[1], out when)) == b && Controller.Safe(T[0].LastFile) == T[0].LastFile);

            // battery
            c.Observe(new Seen { Battery = true }, at = at.AddSeconds(2));
            c.Expanded = false; Run(c, 90, Away); int up = 0;
            for (int i = 0; i < 200; i++) { Run(c, 0.3, Away); if (c.Now == Controller.Phase.Air) up++; }
            Check("on battery it lies still and the cat sleeps by it", up == 0 && c.Cat.State == Cat.Mood.Nap);
            c.Observe(new Seen(), at = at.AddSeconds(2)); bool flew = false;
            for (int i = 0; i < 100 && !flew; i++) { Run(c, 0.3, Away); flew = c.Now == Controller.Phase.Air; }
            Check("plugged in again they play", flew);
            c.Observe(new Seen { Battery = true }, at = at.AddSeconds(2)); Run(c, 90, Away);
            for (int i = 0; i < 60; i++) Run(c, 0.03, new SD.Point((int)(c.Cat.X + i % 10 * 2), (int)(c.Area().Bottom - 25 * c.S)));
            Check("stroking wakes it and it purrs", c.Cat.State == Cat.Mood.Purr);
            Run(c, 12, Away); Check("then it goes back to sleep", c.Cat.State != Cat.Mood.Purr);
            Check("lengths of time", Ar.Span(20) == "أقل من دقيقة" && Ar.Span(125) == "دقيقتين" && Ar.Span(3600) == "ساعة" && Ar.Span(2 * 3600 + 11 * 60) == "ساعتين و 11 دقيقة" && Ar.Span(300) == "5 دقايق");

            // the real look at the screen, on its own thread as in the program
            Seen seen = null; var eye = new Sense(delegate(Seen s) { seen = s; }); Wait(1200); eye.Stop();
            Check("reads the real screen", seen != null && seen.Idle >= 0);
            c.Stop();
        }

        static void Mix(int[] px, int w, int h, int[] src, int sw, int sh, int l, int t)
        {
            for (int y = 0; y < sh; y++) for (int x = 0; x < sw; x++)
                {
                    int X = l + x, Y = t + y; if (X < 0 || Y < 0 || X >= w || Y >= h) continue;
                    uint s = (uint)src[y * sw + x], d = (uint)px[Y * w + X], ia = 255 - (s >> 24), o = 0;
                    for (int k = 0; k < 24; k += 8) o |= Math.Min(255, ((s >> k) & 255) + ((d >> k) & 255) * ia / 255) << k;
                    px[Y * w + X] = (int)(0xFF000000u | o);
                }
        }

        static void Extras(string data, string dir)
        {
            var pics = new List<BitmapSource>(); const int W = 320, H = 260;
            var f = new FilmState { Seed = 0.4f, Time = 9 }; var film = new int[160 * 160];
            for (int i = 0; i < 6; i++)
            {
                var px = new int[W * H]; int kind = i % 3;
                for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) px[y * W + x] = (int)Back(kind, x, y);
                if (i < 3)          // shadow: touching, a little up, high
                {
                    int up = new[] { 0, 45, 130 }[i]; var sh = new Shade(1); sh.Picture(up, 112);
                    Mix(px, W, H, sh.Px, sh.W, sh.H, W / 2 - sh.W / 2, H - sh.H);
                    f.Cx = f.Cy = 80; f.R = 56; Film.Render(film, 160, f); Mix(px, W, H, film, 160, 160, W / 2 - 80, H - 56 - up - 80);
                }
                else
                {
                    var sp = new Spray(W / 2, H / 2, 56, 1); for (double t = 0; t < 0.06 + 0.13 * (i - 3); t += 0.015) sp.Step(0.015);
                    sp.Picture(); Mix(px, W, H, sp.Px, sp.Box, sp.Box, sp.Left, sp.Top);
                }
                pics.Add(BitmapSource.Create(W, H, 96, 96, PixelFormats.Bgra32, null, px, W * 4));
            }
            Sheet(Path.Combine(dir, "extras.png"), 3, pics);
            var one = new Spray(0, 0, 56, 1); double life = 0; while (!one.Gone && life < 3) { one.Step(0.03); life += 0.03; }
            Check("the spray ends within a second", life < 1);

            var c = Sample(data); var T = c.Store.Tasks;
            double[] mins = { 134, 47, 12, 3, 0, 0 }; for (int i = 0; i < 6; i++) T[i].Worked(mins[i] * 60, DateTime.UtcNow);
            var show = new Window[] {
                new ResumeCard("رجعت بعد " + Ar.Span(2900), T[0], T[0].Note, "جداول الميزانية Q3.xlsx", "آخر ملف كان مفتوح · من 48 دقيقة", Ar.Span(134 * 60), delegate { }, T[2], "من 5 أيام", delegate { }),
                new ResumeCard("أهلاً بيك", T[5], "", null, null, null, null, null, null, null), new DayCard(T, T[0].Id, null), new DayCard(new TaskItem[0], null, null), new MenuCard(T[0].Title, c.BuildMenu(T[0], true)), new MenuCard("الإعدادات", c.BuildSettings()) };
            string[] names = { "resume", "resume2", "day", "day0", "menu", "settings" };
            for (int i = 0; i < show.Length; i++) { show[i].Show(); Wait(250); Page(Path.Combine(dir, names[i] + ".png"), show[i]); if (show[i].IsVisible) show[i].Close(); }

            // the spray, shadow and hiding with real windows
            Run(c, 1, Away); int before = System.Windows.Forms.Application.OpenForms.Count;
            var done = c.Store.Current(); c.Finish(done); Run(c, 0.1, Away);
            int during = System.Windows.Forms.Application.OpenForms.Count; Run(c, 2, Away);
            log.WriteLine("INFO windows " + before + " / " + during + " / " + System.Windows.Forms.Application.OpenForms.Count);
            Check("the spray window comes and goes", during > before - 1 && System.Windows.Forms.Application.OpenForms.Count < during);
            c.Observe(new Seen { Full = true }, DateTime.UtcNow);
            Check("nothing visible in full screen", System.Windows.Forms.Application.OpenForms.Cast<System.Windows.Forms.Form>().All(x => !x.Visible));
            c.Observe(new Seen(), DateTime.UtcNow); Run(c, 0.2, Away);
            Check("all back afterwards", c.MainBubble.Form.Visible);
            uint how; GetWindowDisplayAffinity(c.MainBubble.Form.Handle, out how); Check("left out of screen sharing", how == 0x11);
            Veil.Set(false); GetWindowDisplayAffinity(c.MainBubble.Form.Handle, out how); Check("unless switched off", how == 0);
            c.Stop();
        }
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetWindowDisplayAffinity(IntPtr h, out uint mode);

        // how it comes down by itself: measured, on many descents
        // the moment of each blow, as it would look on the screen
        static void Tricks(string data, string dir)
        {
            var c = Sample(data); c.Quiet = true; var pics = new List<BitmapSource>(); const int W = 420, H = 330;
            var seen = new HashSet<Cat.Trick>(); int had = 0;
            for (int i = 0; i < 90000 && seen.Count < 4; i++)
            {
                now += 0.0156; c.Frame(now, 0.0156, Away, false);
                if (c.Cat.Hits.Sum() == had) continue;
                had = c.Cat.Hits.Sum();
                if (!seen.Add(c.Cat.Kind)) continue;
                double floor = c.Area().Bottom; int l = (int)(c.AX - W / 2), t = (int)floor - H;
                var px = new int[W * H]; int kind = pics.Count % 3;
                for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) px[y * W + x] = (int)Back(kind, x, y);
                foreach (var b in c.ById.Values) { b.Draw(now); Mix(px, W, H, b.Px, b.Box, b.Box, b.Left - l, b.Top - t); }
                c.Cat.Picture(floor); Mix(px, W, H, c.Cat.Px, c.Cat.PxW, c.Cat.PxH, c.Cat.Left - l, c.Cat.Top - t);
                pics.Add(BitmapSource.Create(W, H, 96, 96, PixelFormats.Bgra32, null, px, W * 4)); log.WriteLine("INFO picture " + pics.Count + ": " + c.Cat.Kind);
            }
            Sheet(Path.Combine(dir, "tricks.png"), 2, pics);
            Check("all four tricks seen", seen.Count == 4);
        }

        // the pictures in the readme
        static void Readme(string data, string dir)
        {
            Tr.En = true; File.WriteAllText(data, "{\"Tasks\":[],\"English\":true,\"ShellMenu\":false}");
            Folder = Path.Combine(dir, "files"); Directory.CreateDirectory(Folder);
            var c = Sample(data); var T = c.Store.Tasks; c.Sync(); c.Store.Current().Note = "table 4 is missing";
            string[] titles = { "Quarterly report", "Review the budget", "Reply to client", "Staff sheet", "Archive photos", "Office letter" };
            for (int i = 0; i < 6; i++) T[i].Title = titles[i];
            T[3].Secs = 3900; T[5].Secs = 1500; T[4].Note = "sorted up to May";
            const int W = 460, H = 400; var pics = new List<BitmapSource>(); int had = 0; c.Quiet = true;
            for (int i = 0; i < 90000 && pics.Count == 0; i++)
            {
                now += 0.0156; c.Frame(now, 0.0156, Away, false);
                if (c.Cat.Hits.Sum() == had) continue;
                had = c.Cat.Hits.Sum(); if (c.Cat.Kind != Cat.Trick.Leap) continue;
                c.Quiet = false; now += 0.001; c.Frame(now, 0.001, Away, false);
                double floor = c.Area().Bottom; int l = (int)(c.AX - W / 2), t = (int)floor - H + 40;
                var px = new int[W * H]; for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) px[y * W + x] = y >= H - 40 ? unchecked((int)0xFF20232E) : (int)Back(3, x, y);
                foreach (var b in c.ById.Values) Mix(px, W, H, b.Px, b.Box, b.Box, b.Left - l, b.Top - t);
                c.Cat.Picture(floor); Mix(px, W, H, c.Cat.Px, c.Cat.PxW, c.Cat.PxH, c.Cat.Left - l, c.Cat.Top - t);
                pics.Add(BitmapSource.Create(W, H, 96, 96, PixelFormats.Bgra32, null, px, W * 4));
            }
            var a = c.Area(); c.Store.Motion = 2; c.Store.Cat = false; c.AX = a.Width / 2; c.AY = a.Height / 2; Run(c, 3, Away);
            Run(c, 0.1, new SD.Point((int)c.AX - 3, (int)c.AY)); Run(c, 1.5, new SD.Point((int)c.AX, (int)c.AY)); Run(c, 1, At(c.ById[T[4].Id]));
            pics.Add(Shot(c, W, H, 3)); Sheet(Path.Combine(dir, "readme.png"), 2, pics); c.Stop();
        }

        // the small ones around the big one: how freely they move
        static void Swarm(string data, string dir, bool corner = false)
        {
            var pics = new List<BitmapSource>();
            foreach (int count in new[] { 3, 6, 15 })
            {
                File.Delete(data);
                var c = new Controller(data); c.Quiet = true; c.Store.Cat = false; 
                c.AddTasks(Enumerable.Range(1, count).Select(x => "t" + x).ToArray());
                for (int i = 0; i < 6000 && c.Now != Controller.Phase.Rest; i++) Run(c, 0.03, Away);
                if (corner) { double half = Controller.MainD / 2 * c.S; c.AX = count == 6 ? c.Area().Left + half + 2 : c.Area().Right - half - (count == 3 ? 2 : 16 * c.S); foreach (var q in c.ById.Values) { q.X = c.AX + (count == 6 ? -20 : 20); q.Y = c.Area().Bottom - 14 * c.S; } }
                Run(c, 5, Away);
                var main = c.MainBubble; var small = c.ById.Values.Where(b => b != main).ToList(); const int W = 460, H = 330;
                var min = small.ToDictionary(b => b, b => new Point(1e9, 1e9)); var max = small.ToDictionary(b => b, b => new Point(-1e9, -1e9));
                double cover = 0, bump = 0, away = 0, quick = 0, sum = 0; int frames = 0;
                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen())
                {
                    dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, W, H));
                    double fl = c.Area().Bottom, ox = c.AX - W / 2, oy = fl - H;
                    for (double t = 0; t < 40; t += 0.03, frames++)
                    {
                        Run(c, 0.02, Away);
                        for (int i = 0; i < small.Count; i++)
                        {
                            var b = small[i]; var p = new Point(b.X - main.X, b.Y - main.Y);
                            min[b] = new Point(Math.Min(min[b].X, p.X), Math.Min(min[b].Y, p.Y)); max[b] = new Point(Math.Max(max[b].X, p.X), Math.Max(max[b].Y, p.Y));
                            double d = Math.Sqrt(p.X * p.X + p.Y * p.Y), v = Math.Sqrt(b.VX * b.VX + b.VY * b.VY);
                            cover = Math.Max(cover, (main.D + b.D) / 2 - d); away = Math.Max(away, d); quick = Math.Max(quick, v); sum += v / small.Count;
                            for (int j = 0; j < i; j++) bump = Math.Max(bump, (b.D + small[j].D) / 2 - Math.Sqrt(Math.Pow(b.X - small[j].X, 2) + Math.Pow(b.Y - small[j].Y, 2)));
                            var col = Color.FromRgb((byte)(i * 97 % 200), (byte)(i * 57 % 180), (byte)(120 + i * 41 % 130));
                            dc.DrawEllipse(new SolidColorBrush(col), null, new Point(b.X - ox, b.Y - oy), 1, 1);
                            if (t + 0.03 >= 40) dc.DrawEllipse(null, new Pen(new SolidColorBrush(col), 2), new Point(b.X - ox, b.Y - oy), b.D / 2, b.D / 2);
                        }
                    }
                    dc.DrawEllipse(null, new Pen(Brushes.Gray, 2), new Point(main.X - ox, main.Y - oy), main.D / 2, main.D / 2);
                }
                var r = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32); r.Render(dv); pics.Add(r);
                double least = small.Min(b => Math.Sqrt(Math.Pow(max[b].X - min[b].X, 2) + Math.Pow(max[b].Y - min[b].Y, 2)));
                log.WriteLine(string.Format("INFO {0} tasks, big one lying still: each wanders over at least {1:0}px, speed {2:0} average {3:0} most, farthest {4:0}px, overlap with the big one {5:0.0}px, with each other {6:0.0}px", count, least, sum / frames, quick, away, cover, bump));
                log.WriteLine(string.Format("INFO {0}: the big one lay {1:0}px from the nearer side of the screen", count, Math.Min(main.X - c.Area().Left, c.Area().Right - main.X)));
                Check(count + ": none is stuck in one place", least > 45 * c.S);
                Check(count + ": calm, near, and not over each other", sum / frames < 60 * c.S && away < 260 * c.S && cover < 3 && bump < 8);
                c.AY -= 300; c.Throw(1500 * c.S, -500 * c.S); double lag = 0; for (int i = 0; i < 60; i++) { Run(c, 0.02, Away); lag = Math.Max(lag, small.Max(b => Math.Sqrt(Math.Pow(b.X - main.X, 2) + Math.Pow(b.Y - main.Y, 2)))); }
                Run(c, 5, Away); double back = small.Max(b => Math.Sqrt(Math.Pow(b.X - main.X, 2) + Math.Pow(b.Y - main.Y, 2)));
                log.WriteLine(string.Format("INFO thrown: they trail up to {0:0}px behind, {1:0}px five seconds later", lag, back));
                Check(count + ": they follow a throw and catch up", lag < 700 * c.S && back < 300 * c.S && Inside(c, 0.31 * Controller.MainD / 2 * c.S));
            }
            Sheet(Path.Combine(dir, "swarm.png"), 3, pics);
        }

        // hours of work and the Excel file. Two halves, so the file can be changed in Excel in between.
        static void Hours(string data, string dir, bool second)
        {
            string a = Path.Combine(dir, "تقرير"), b = Path.Combine(dir, "B & C");
            foreach (string f in new[] { a, b }) Directory.CreateDirectory(f);
            File.WriteAllText(Path.Combine(a, "one report.xlsx"), "x"); File.WriteAllText(Path.Combine(b, "two letter.docx"), "x");
            Controller c; var at = DateTime.UtcNow.Date.AddDays(-2).AddHours(9);
            Action<string, double, double> look = null;
            if (!second)
            {
                c = new Controller(data); c.AddFolders(new List<string> { a, b }); c.Store.Cat = false; Wait(500);
                look = delegate(string title, double sec, double idle) { for (double q = 0; q < sec; q += 2) { at = at.AddSeconds(2); c.Observe(new Seen { Title = title, Exe = "app", Idle = idle < 0 ? q : idle }, at); } };
                TaskItem A = c.Store.Tasks[0], B = c.Store.Tasks[1]; B.Title = "B & C <2>";
                look("Inbox - Outlook", 3600, 0); Check("other windows are not work", A.Secs == 0 && B.Secs == 0 && c.Work.Days.Count == 0);
                look("one report - Excel", 3600, 0); Check("an hour on its file is an hour", Math.Abs(A.Secs - 3600) < 3);
                look("one report - Excel", 120, -1); look("one report - Excel", 2, 0); Check("two minutes of reading count", Math.Abs(A.Secs - 3722) < 6);
                double was = A.Secs; look("one report - Excel", 1200, -1); look("one report - Excel", 2, 0);
                log.WriteLine("INFO left the computer for 20 minutes with the file open: counted " + (A.Secs - was) + " s"); Check("leaving the computer with the file open does not count, not even its first minutes", A.Secs - was <= 34);
                Check("the first work on it is its start", A.Started != null && Math.Abs((A.Started.Value - DateTime.UtcNow.Date.AddDays(-2).AddHours(10)).TotalSeconds) < 5);
                c.Store.Auto = false; string cur = c.Store.CurrentId; look("two letter - Word", 1800, 0); Check("hours are counted when following is off, and nothing switches", Math.Abs(B.Secs - 1800) < 3 && c.Store.CurrentId == cur); c.Store.Auto = true;
                at = at.AddDays(1); look("x", 10, 0); look("two letter - Word", 5400, 0);
                Check("hours really worked, never days", Ar.Worked(0) == "لسه ما بدأتش" && Ar.Worked(0, true) == "مفيش وقت لسه" && Ar.Worked(20) == "أقل من دقيقة" && Ar.Worked(660) == "11 دقيقة" && Ar.Worked(7200) == "ساعتين" && Ar.Worked(8040) == "2 س و 14 د" && Ar.Worked(30 * 3600) == "30 ساعة");
                Run(c, 1, Away); string was2 = c.MainBubble.Label.Key; c.Store.Current().Secs += 600; Run(c, 1, Away); Check("the bubble shows the time worked, and it moves on", was2.Contains(Ar.Worked(c.Store.Current().Secs - 600)) && c.MainBubble.Label.Key.Contains(Ar.Worked(c.Store.Current().Secs))); c.Store.Current().Secs -= 600;
                Check("each day has its own hours", c.Work.Days.Count == 2 && Math.Abs(c.Work.Days[1].Total() - 5400) < 3 && Math.Abs(c.Work.Days[0].Total() - 5554) < 40);
                Check("the sheet appeared by itself", File.Exists(c.SheetPath));
                c.Finish(A); Check("written", !c.Work.Dirty);
                using (new FileStream(c.SheetPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                { c.Finish(B); Check("open in Excel: waits, nothing lost", c.Work.Dirty && WorkLog.Load(Path.Combine(dir, "worklog.json")).Dirty); }
                c.WriteSheet(true); Check("closed: added", !c.Work.Dirty && Directory.GetFiles(dir, "Work log*").Length == 1);
                foreach (Card k in Application.Current.Windows.OfType<Card>().ToList()) k.Close(); c.Stop();
                return;
            }
            c = new Controller(data); c.Store.Cat = false; int files = Directory.GetFiles(dir, "Work log*").Length;
            var back = c.Store.Tasks[1]; back.DoneAt = null; c.Work.Reopen(back); c.WriteSheet(true);
            c.AddTasks(new[] { "تالت = 3+4" }); var t = c.Store.Tasks[2]; c.Sync();
            t.Worked(4000, DateTime.UtcNow); c.Work.Add(t, 4000, DateTime.UtcNow); c.Finish(t);
            c.ToggleLanguage(); Wait(200);
            Check("no second file was needed", Directory.GetFiles(dir, "Work log*").Length == files && !c.Work.Dirty);
            // something else under that name
            string spare = Path.Combine(dir, "other"); Directory.CreateDirectory(spare); File.WriteAllText(Path.Combine(spare, "Work log.xlsx"), "not a sheet");
            Check("a file it cannot read is kept, and a new one made", TaskBubble.Sheet.Write(Path.Combine(spare, "Work log.xlsx"), c.Work) && Directory.GetFiles(spare).Length == 2 && Directory.GetFiles(spare).Any(f => File.ReadAllText(f) == "not a sheet"));
            // ten years of days
            var big = new WorkLog(); for (int i = 0; i < 3650; i++) big.Days.Add(new DayRow { Day = DateTime.Today.AddDays(-i).ToString("yyyy-MM-dd"), Dirty = true, Parts = new List<DayPart> { new DayPart { Id = "a", Title = "task", Secs = 9000 } } });
            for (int i = 0; i < 1500; i++) big.Done.Add(new DoneRow { Id = "d" + i, Title = "t" + i, Folder = "E:\\x", Started = DateTime.UtcNow, Ended = DateTime.UtcNow, Secs = 5000, Dirty = true });
            string bigFile = Path.Combine(spare, "big.xlsx"); var sw = System.Diagnostics.Stopwatch.StartNew(); TaskBubble.Sheet.Write(bigFile, big); long first = sw.ElapsedMilliseconds;
            foreach (var d in big.Days.Skip(1)) d.Dirty = false; foreach (var d in big.Done) d.Dirty = false; sw.Restart(); TaskBubble.Sheet.Write(bigFile, big);
            log.WriteLine("INFO ten years of days and 1500 tasks: made in " + first + " ms, one more update " + sw.ElapsedMilliseconds + " ms, " + new FileInfo(bigFile).Length / 1024 + " KB");
            foreach (Card k in Application.Current.Windows.OfType<Card>().ToList()) k.Close(); c.Stop();
        }

        // walking: paws on the ground must not slide, paws in the air must go the way the cat goes
        static void Steps(string data)
        {
            var c = Sample(data); c.Quiet = true; var cat = c.Cat;
            var slide = new Dictionary<string, double[]>(); double[] px = null, pu = null; double x0 = 0; int d0 = 0; Cat.Mood m0 = Cat.Mood.Hidden;
            for (int i = 0; i < 24000 || i < 120000 && !(slide.ContainsKey("Walk") && slide.ContainsKey("Run")); i++)
            {
                now += 0.01; c.Frame(now, 0.01, Away, false);
                bool legs = cat.State == Cat.Mood.Walk || cat.State == Cat.Mood.Run || cat.State == Cat.Mood.Wait || cat.State == Cat.Mood.Follow;
                if (!legs) { px = null; continue; }
                cat.Picture(1000); double go = cat.X - x0;
                if (px != null && m0 == cat.State && d0 == cat.Dir && Math.Abs(go) > 0.3 * c.S)
                {
                    string k = cat.State + (go * cat.Dir < 0 ? " backwards" : ""); double[] s; if (!slide.TryGetValue(k, out s)) slide[k] = s = new double[5];
                    s[0] += Math.Abs(go);
                    for (int f = 0; f < 4; f++)
                    {
                        double q = cat.FootX[f] - px[f];
                        if (Math.Abs(q) > Math.Abs(go) * 6) continue;
                        if (cat.FootUp[f] <= 0.01 && pu[f] <= 0.01) { s[1] += Math.Abs(go); s[2] += Math.Abs(q); }
                        if (cat.FootUp[f] > 1 && pu[f] > 1) { s[3]++; if (q * go > 0 && Math.Abs(q) > Math.Abs(go)) s[4]++; }
                    }
                }
                px = (double[])cat.FootX.Clone(); pu = (double[])cat.FootUp.Clone(); x0 = cat.X; d0 = cat.Dir; m0 = cat.State;
            }
            foreach (var k in slide)
            {
                double sl = k.Value[2] / Math.Max(1, k.Value[1]) * 100, fw = k.Value[4] / Math.Max(1, k.Value[3]) * 100;
                log.WriteLine(string.Format("INFO {0}: {1:0} px; paws on the ground slide {2:0}% of the way; paws in the air swing ahead {3:0}% of the time", k.Key, k.Value[0], sl, fw));
                if (k.Value[0] > 150) Check(k.Key + ": legs go the way the cat goes", sl < 25 && fw > 85);
            }
            Check("it walked and ran", slide.ContainsKey("Walk") && slide.ContainsKey("Run"));
        }

        static void English(string data, string dir)
        {
            Tr.En = true; File.WriteAllText(data, "{\"Tasks\":[],\"English\":true,\"ShellMenu\":false}");
            Folder = Path.Combine(dir, "files"); Directory.CreateDirectory(Folder);
            var c = Sample(data); var T = c.Store.Tasks; c.Sync();
            string[] titles = { "Q3 quarterly report", "Review the budget tables before the meeting", "Reply to client comments", "ملف الموظفين", "Archive site photos", "Office letter" };
            for (int i = 0; i < 6; i++) T[i].Title = titles[i];
            T[0].Note = ""; T[4].Note = "photos of the 12th"; T[0].Worked(8040, DateTime.UtcNow); T[1].Worked(47 * 60, DateTime.UtcNow);
            var l = c.Logs[T[0].Id];
            l.Merge(new[] { new LogEntry { At = DateTime.UtcNow.AddHours(-3.2), Kind = "ren", Path = Path.Combine(Folder, "Draft 2.docx"), Old = Path.Combine(Folder, "a.docx") }, new LogEntry { At = DateTime.UtcNow.AddHours(-1.2), Kind = "new", Path = Path.Combine(Folder, "جداول الميزانية.xlsx") }, new LogEntry { At = DateTime.UtcNow.AddMinutes(-5.2), Kind = "mod", Path = Path.Combine(Folder, "Tables Q3.xlsx") } });
            var a = c.Area(); c.Store.Motion = 2; c.AX = a.Width / 2; c.AY = a.Height / 2; Run(c, 2, Away);
            var pics = new List<BitmapSource> { Shot(c, 540, 540, 0) };
            Run(c, 0.1, new SD.Point((int)c.AX - 3, (int)c.AY)); Run(c, 1, new SD.Point((int)c.AX, (int)c.AY)); Run(c, 1, At(c.ById[T[4].Id]));
            pics.Add(Shot(c, 540, 540, 0)); Sheet(Path.Combine(dir, "bubbles.png"), 2, pics);
            var show = new Window[] { new MenuCard(T[0].Title, c.BuildMenu(T[0], true)), new MenuCard("Settings", c.BuildSettings()), new HistoryCard(T[0], l, true, null), new EditCard(T[0], true, null), new NoteCard(T[0], null), new AddCard(null), new DayCard(T, T[0].Id, null),
                new ResumeCard("Back after " + Ar.Span(2900), T[0], "table 4 missing", "جداول الميزانية Q3.xlsx", "Last file you had open · " + Ar.Ago(DateTime.UtcNow.AddMinutes(-48.1)), Ar.Span(8040), delegate { }, T[2], "5 days ago", delegate { }) };
            string[] names = { "menu", "settings", "history", "edit", "note", "add", "day", "resume" };
            bool clean = true;
            for (int i = 0; i < show.Length; i++)
            {
                show[i].Show(); Wait(250);
                var words = new List<string>(); Words(show[i], words);
                foreach (string w in words.Where(w => w.Any(ch => ch >= '\u0600' && ch <= '\u06ff') && w != "اللغة: العربية" && !w.Contains("الموظفين") && !w.Contains("جداول"))) { clean = false; log.WriteLine("INFO Arabic left in " + names[i] + ": " + w); }
                Page(Path.Combine(dir, names[i] + ".png"), show[i]); if (show[i].IsVisible) show[i].Close();
            }
            Check("no Arabic left in the English cards", clean);
            Check("English lengths of time", Ar.Span(8040) == "2 h 14 min" && Ar.Ago(DateTime.UtcNow.AddHours(-1.1)) == "1 hour ago" && Ar.Ago(DateTime.UtcNow.AddDays(-5.1)) == "5 days ago");
            c.ToggleLanguage(); Wait(200);
            Check("back to Arabic at once, saved", !Tr.En && !Store.Load(data).English && Application.Current.Windows.OfType<MenuCard>().Any(x => x.FlowDirection == FlowDirection.RightToLeft));
            Run(c, 1, Away); c.Stop();
        }

        static void Words(DependencyObject o, List<string> into)
        {
            var t = o as System.Windows.Controls.TextBlock; if (t != null) into.Add(t.Text);
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) Words(VisualTreeHelper.GetChild(o, i), into);
        }

        static void Sinking(string data)
        {
            var c = Sample(data); c.Quiet = true; c.Store.Cat = false;
            double top = 0, longest = 0, least = 99, jerk = 0, sum = 0; int n = 0;
            for (int k = 0; k < 40; k++)
            {
                c.AX = 500 + k * 20; c.AY = 380; c.Lift(0, -60 * c.S);
                double t = 0, v0 = 0, y; bool down = false;
                for (int i = 0; i < 6000 && c.Now != Controller.Phase.Rest; i++)
                {
                    y = c.AY; now += 0.0156; c.Frame(now, 0.0156, Away, false);
                    if (c.Now != Controller.Phase.Fall) { v0 = (c.AY - y) / 0.0156; continue; }
                    double v = (c.AY - y) / 0.0156;
                    if (c.AY > c.Area().Bottom - Controller.MainD / 2 * c.S - 1) down = true;
                    if (!down) { t += 0.0156; top = Math.Max(top, v); jerk = Math.Max(jerk, Math.Abs(v - v0) / 0.0156); }
                    v0 = v;
                }
                longest = Math.Max(longest, t); least = Math.Min(least, t); sum += t; n++;
            }
            log.WriteLine(string.Format("INFO coming down: fastest {0:0} px/s, hardest pull {1:0} px/s2, takes {2:0.0}-{3:0.0}s, average {4:0.0}s", top, jerk, least, longest, sum / n));
            Check("settles gently", top < 260 * c.S && jerk < 330 * c.S && least > 2);
        }

        static void Looks(string data, string dir)
        {
            Folder = Path.Combine(dir, "files"); Directory.CreateDirectory(Folder);
            var c = Sample(data);
            c.Store.Tasks[0].Note = ""; c.Sync();
            var l = c.Logs[c.Store.Tasks[0].Id];
            l.Merge(new[] {
                new LogEntry { At = DateTime.UtcNow.AddDays(-1.2), Kind = "ren", Path = Path.Combine(Folder, "مسودة 2.docx"), Old = Path.Combine(Folder, "مسودة.docx") },
                new LogEntry { At = DateTime.UtcNow.AddHours(-5.2), Kind = "del", Path = Path.Combine(Folder, "صورة قديمة.jpg") },
                new LogEntry { At = DateTime.UtcNow.AddHours(-3.2), Kind = "new", Path = Path.Combine(Folder, "Site photos Q3.zip") },
                new LogEntry { At = DateTime.UtcNow.AddMinutes(-5.2), Kind = "mod", Path = Path.Combine(Folder, "جداول الميزانية.xlsx") } });
            Run(c, 4, Away);
            var pics = new List<BitmapSource>();
            for (int k = 0; k < 4; k++) { Run(c, 0.4, Away); pics.Add(Shot(c, 260, 260, k == 3 ? 0 : k)); }
            var a = c.Area(); c.AX = a.Right - Controller.MainD / 2 * c.S; c.Throw(400 * c.S, 0); Run(c, 0.09, Away); pics.Add(Shot(c, 260, 260, 2));
            c.AY = a.Bottom - Controller.MainD / 2 * c.S; c.AX = a.Width / 2; c.Throw(0, 600 * c.S); Run(c, 0.06, Away); pics.Add(Shot(c, 260, 260, 0));
            Sheet(Path.Combine(dir, "closed.png"), 3, pics);
            c.Store.Motion = 2; c.AX = a.Width / 2; c.AY = a.Height / 2; Run(c, 2, Away);
            Run(c, 0.1, new SD.Point((int)c.AX - 3, (int)c.AY)); Run(c, 1, new SD.Point((int)c.AX, (int)c.AY));
            Run(c, 1, At(c.ById[c.Store.Tasks[4].Id]));
            Sheet(Path.Combine(dir, "open.png"), 2, new List<BitmapSource> { Shot(c, 540, 540, 0), Shot(c, 540, 540, 2) });
            var t = c.Store.Tasks[0];
            var cards = new Window[] { new MenuCard(t.Title, c.BuildMenu(t, true)), new HistoryCard(t, l, true, null), new EditCard(t, true, null), new NoteCard(t, null) };
            string[] names = { "menu", "history", "edit", "note" };
            for (int i = 0; i < cards.Length; i++) { cards[i].Show(); Wait(250); Page(Path.Combine(dir, names[i] + ".png"), cards[i]); if (cards[i].IsVisible) cards[i].Close(); }
            c.Stop();
            Check("pictures written", true);
        }

        public static int Run(string part, string dir)
        {
            Directory.CreateDirectory(dir);
            log = new StreamWriter(Path.Combine(dir, "result.txt"));
            new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            string data = Path.Combine(dir, "tasks.json");
            if (part != "hours2") foreach (string f in Directory.GetFiles(dir, "tasks.json*")) File.Delete(f);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                if (part == "logic") Logic(data, dir);
                else if (part == "cycle") Cycle(data);
                else if (part == "cat") CatLook(dir);
                else if (part == "home") Home(data);
                else if (part == "windows") FromWindows(data, dir);
                else if (part == "icon") Icon(dir);
                else if (part == "sink") Sinking(data);
                else if (part == "tricks") Tricks(data, dir);
                else if (part == "swarm") Swarm(data, dir);
                else if (part == "corner") Swarm(data, dir, true);
                else if (part == "hours" || part == "hours2") Hours(data, dir, part == "hours2");
                else if (part == "steps") Steps(data);
                else if (part == "readme") Readme(data, dir);
                else if (part == "onefile") OneFile(data, dir);
                else if (part == "talking") Talking(data, dir);
                else if (part == "film") OnFilm(data);
                else if (part == "desk") AtWork(data);
                else if (part == "livefilm") LiveFilm(false);
                else if (part == "silentfilm") LiveFilm(true);
                else if (part == "sound") { var w = new System.Media.SoundPlayer(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Media", "Alarm01.wav")); string who = System.Diagnostics.Process.GetCurrentProcess().ProcessName; bool was = Sound.Players().Contains(who); w.Play(); Wait(700); bool now2 = Sound.Players().Contains(who); w.Stop(); log.WriteLine("INFO others playing: " + string.Join(", ", Sound.Players())); Check("a program playing a sound is known by name", !was && now2); }
                else if (part == "look") { var k = new Talks(Talks.Place()); var w = System.Diagnostics.Stopwatch.StartNew(); foreach (string q in File.ReadAllLines(Path.Combine(dir, "titles.txt"))) { var s = new Seen { Title = q, Exe = "claude" }; w.Restart(); k.Fill(s); log.WriteLine(w.ElapsedMilliseconds + " ms | " + q + " | now " + s.Folder + " | home " + s.Home); } }
                else if (part == "english") English(data, dir);
                else if (part == "senses") Senses(data, dir);
                else if (part == "extras") Extras(data, dir);
                else if (part == "thirty") Thirty(data);
                else if (part == "profile") Profile(data);
                else if (part.StartsWith("speed")) Speed(data, dir, int.Parse(part.Substring(5)));
                else if (part == "throw") Throwing(data);
                else if (part == "watch") Watching(data, dir);
                else if (part == "ownfiles") OwnFiles(dir);
                else if (part == "geometry") Geometry(data);
                else if (part == "cards") Cards(data, dir);
                else if (part == "looks") Looks(data, dir);
            }
            catch (Exception e) { fails++; log.WriteLine("CRASH " + e); }
            log.WriteLine("fails: " + fails + "  (" + sw.ElapsedMilliseconds / 1000.0 + "s)");
            log.Close();
            return fails;
        }
    }
}
#endif
