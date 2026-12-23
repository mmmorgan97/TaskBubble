using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace TaskBubble
{
    // Droplets thrown out when a finished task bursts.
    public class Spray : IDisposable
    {
        class Drop { public double X, Y, VX, VY, R, Life, Max; public float Cr, Cg, Cb; }
        static readonly Random rnd = new Random();
        readonly List<Drop> drops = new List<Drop>();
        readonly double x, y, s;
        readonly int box;
        public readonly int[] Px;
        public int Box { get { return box; } }
        public int Left { get { return (int)x - box / 2; } }
        public int Top { get { return (int)y - box / 2; } }
        GlassForm form;

        public Spray(double x, double y, double radius, double scale)
        {
            this.x = x; this.y = y; s = scale;
            box = (int)(radius * 2 + 190 * scale);
            Px = new int[box * box];
            for (int i = 0; i < 64; i++)
            {
                double a = 2 * Math.PI * (i + rnd.NextDouble()) / 64, v = (60 + 190 * rnd.NextDouble()) * s;
                float[] c = rnd.Next(3) == 0 ? new[] { 1f, 0.86f, 0.72f } : rnd.Next(2) == 0 ? new[] { 0.74f, 0.88f, 1f } : new[] { 0.94f, 0.80f, 1f };
                drops.Add(new Drop { X = box / 2.0 + radius * Math.Cos(a), Y = box / 2.0 + radius * Math.Sin(a), VX = v * Math.Cos(a), VY = v * Math.Sin(a) - 50 * s,
                    R = (1.2 + 4.2 * rnd.NextDouble() * rnd.NextDouble()) * s, Max = 0.35 + 0.45 * rnd.NextDouble(), Cr = c[0], Cg = c[1], Cb = c[2] });
            }
        }

        public bool Gone { get { return drops.Count == 0; } }

        public void Step(double dt)
        {
            foreach (var d in drops) { d.Life += dt; d.VY += 520 * s * dt; d.VX *= 1 - 1.8 * dt; d.X += d.VX * dt; d.Y += d.VY * dt; }
            drops.RemoveAll(d => d.Life > d.Max);
        }

        public void Picture()
        {
            Array.Clear(Px, 0, Px.Length);
            foreach (var d in drops)
            {
                double fade = Math.Min(1, (d.Max - d.Life) / d.Max * 2);
                int x0 = (int)(d.X - d.R - 1), y0 = (int)(d.Y - d.R - 1), n = (int)(2 * d.R + 3);
                for (int yy = Math.Max(0, y0); yy <= y0 + n && yy < box; yy++)
                    for (int xx = Math.Max(0, x0); xx <= x0 + n && xx < box; xx++)
                    {
                        double r = Math.Sqrt((xx + 0.5 - d.X) * (xx + 0.5 - d.X) + (yy + 0.5 - d.Y) * (yy + 0.5 - d.Y)), cov = d.R + 0.5 - r;
                        if (cov <= 0) continue;
                        double rim = r / d.R, a = Math.Min(1, cov) * fade * (0.55 + 0.42 * rim * rim), dark = 1 - 0.35 * rim * rim;
                        int o = (int)(a * 255);
                        if (o <= (int)((uint)Px[yy * box + xx] >> 24)) continue;
                        Px[yy * box + xx] = (o << 24) | ((int)(d.Cr * dark * o) << 16) | ((int)(d.Cg * dark * o) << 8) | (int)(d.Cb * o);
                    }
            }
        }

        public void Show()
        {
            if (form == null) form = new GlassForm(box, true);
            Picture();
            form.Present(Px, box, box, Left, Top);
            if (!form.Visible) { form.Show(); form.Present(Px, box, box, Left, Top); }
        }

        public void Dispose() { if (form != null) { form.Close(); form.Dispose(); form = null; } }
    }

    // The soft shadow the bubble drops on the taskbar as it comes down.
    public class Shade
    {
        public const int MaxW = 220, MaxH = 13;
        readonly double s;
        public readonly int W, H;
        public readonly int[] Px;
        public int Left, Top;
        double lastA = -1, lastWide;
        GlassForm form;

        public Shade(double scale) { s = scale; W = (int)(MaxW * s); H = (int)(MaxH * s); Px = new int[W * H]; }

        // height: gap between the bubble's bottom and the floor
        public bool Picture(double height, double d)
        {
            double far = Math.Max(0, Math.Min(1, height / (280 * s))), a = 0.42 * (1 - far) * (1 - far), wide = Math.Min(W, d * (0.80 + 0.55 * far));
            if (Math.Abs(a - lastA) < 0.012 && Math.Abs(wide - lastWide) < 2) return false;
            lastA = a; lastWide = wide;
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    double u = (x + 0.5 - W / 2.0) / (wide / 2), v = (H - y - 0.5) / H, q = 1 - u * u - v * v;
                    int o = q <= 0 ? 0 : (int)(a * q * Math.Sqrt(q) * 255);
                    Px[y * W + x] = (o << 24) | (o * 26 / 255 << 16) | (o * 30 / 255 << 8) | (o * 70 / 255);
                }
            return true;
        }

        public void Show(double x, double floor, double height, double d, IntPtr under)
        {
            if (height > 270 * s) { Hide(); return; }
            bool fresh = Picture(height, d);
            int l = (int)Math.Round(x - W / 2.0), t = (int)floor - H;
            if (form == null) { form = new GlassForm(W, true); fresh = true; }
            if (fresh || !form.Visible) form.Present(Px, W, H, l, t); else if (l != Left || t != Top) form.MoveTo(l, t);
            Left = l; Top = t;
            if (!form.Visible) { form.Show(); form.Present(Px, W, H, l, t); form.Below(under); }
        }

        public void Hide() { if (form != null && form.Visible) form.Hide(); }
    }

    // ---------------------------------------------------------------- back to work
    public class ResumeCard : Card
    {
        public ResumeCard(string hello, TaskItem t, string stopped, string file, string when, string today, Action go, TaskItem forgotten, string since, Action goForgotten) : base(Tr.En ? 370 : 330, false)
        {
            Label(hello, 12.5, true);
            var h = Label(Tr.T("كنت في «", "You were on “") + t.Title + Tr.T("»", "”"), 16, false);
            h.FontWeight = FontWeights.Bold; h.MaxHeight = 46; h.TextTrimming = TextTrimming.CharacterEllipsis;
            if (!string.IsNullOrEmpty(stopped)) Label(Tr.T("وقفت عند: ", "Stopped at: ") + stopped, 13.5, false);
            if (!string.IsNullOrEmpty(file))
            {
                var f = Label(file, 13.5, false);
                f.FlowDirection = FlowDirection.LeftToRight; f.TextAlignment = Tr.Near; f.TextWrapping = TextWrapping.NoWrap; f.TextTrimming = TextTrimming.CharacterEllipsis;
                f.Margin = new Thickness(0, 4, 0, 0);
                Label(when, 12, true).Margin = new Thickness(0, 0, 0, 4);
            }
            if (!string.IsNullOrEmpty(today)) Label(Tr.T("اشتغلت عليه النهاردة ", "Worked on it today: ") + today, 12, true);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            if (go != null) row.Children.Add(Glass.Pill(Tr.T("كمّل شغلك", "Carry on"), true, delegate { Close(); go(); }));
            var c = Glass.Pill(Tr.T("تمام", "OK"), false, Close); c.Margin = new Thickness(go != null ? 8 : 0, 0, 0, 0);
            row.Children.Add(c);
            Body.Children.Add(row);
            if (forgotten != null)
            {
                Body.Children.Add(new Border { Height = 1, Margin = new Thickness(0, 12, 0, 6), Background = new SolidColorBrush(Color.FromArgb(80, 255, 255, 255)) });
                var line = new DockPanel();
                var b = Glass.Pill(Tr.T("روحله", "Go to it"), false, delegate { Close(); goForgotten(); });
                DockPanel.SetDock(b, Dock.Right);
                line.Children.Add(b);
                line.Children.Add(new TextBlock { Text = Tr.T("منسي ", "Forgotten · ") + since + ": " + forgotten.Title, FontSize = 12.5, Foreground = new SolidColorBrush(Color.FromRgb(255, 214, 140)), Effect = Glass.Shadow(), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
                Body.Children.Add(line);
            }
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(16) };
            timer.Tick += delegate { if (!IsMouseOver) Close(); };
            timer.Start();
            Closed += delegate { timer.Stop(); };
        }
    }

    // ---------------------------------------------------------------- today at a glance
    public class DayCard : Card
    {
        public DayCard(IEnumerable<TaskItem> tasks, string currentId, Action<TaskItem> go, double all = 0) : base(360, true)
        {
            var list = tasks.OrderByDescending(t => t.Today()).ThenByDescending(t => t.LastActive).ToList();
            Label(Tr.T("النهاردة", "Today"), 17, false).FontWeight = FontWeights.Bold;
            int own = list.Sum(t => t.Today()), sum = Math.Max(own, (int)all);      // all: finished tasks too
            Label(sum < 60 ? Tr.T("لسه ما اتسجلش وقت. بيتحسب لما تفتح ملفات من فولدر التاسك.", "No time yet. It counts while files from a task's folder are open.") : Tr.T("المجموع ", "Total ") + Ar.Span(sum) + (sum - own < 60 ? "" : Tr.T("، منهم ", ", of it ") + Ar.Span(sum - own) + Tr.T(" لمهام مش في القايمة", " on tasks no longer listed")), 12.5, true);
            int max = Math.Max(1, list.Count == 0 ? 1 : list.Max(t => t.Today()));
            var rows = new StackPanel();
            foreach (var x in list.Take(40))
            {
                TaskItem t = x;
                var p = new StackPanel();
                var top = new DockPanel();
                var time = new TextBlock { Text = t.Today() < 60 ? "—" : Ar.Span(t.Today()), FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(214, 226, 250)), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(time, Dock.Right);
                top.Children.Add(time);
                top.Children.Add(new TextBlock { Text = t.Title, FontSize = 14, FontWeight = t.Id == currentId ? FontWeights.Bold : FontWeights.Normal, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis });
                top.Effect = Glass.Shadow();
                p.Children.Add(top);
                if (t.Today() >= 60)
                    p.Children.Add(new Border { Height = 4, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, Width = Math.Max(6, 290.0 * t.Today() / max), Margin = new Thickness(0, 4, 0, 0),
                        Background = new LinearGradientBrush(Color.FromArgb(230, 150, 215, 255), Color.FromArgb(230, 235, 180, 255), 0) });
                var r = Glass.Row(p, delegate { Close(); go(t); });
                r.Padding = new Thickness(8, 6, 8, 7);
                rows.Children.Add(r);
            }
            Body.Children.Add(new ScrollViewer { Content = rows, MaxHeight = 340, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(-6, 4, -6, 0) });
            var close = Glass.Pill(Tr.T("اقفل", "Close"), false, Close);
            close.HorizontalAlignment = HorizontalAlignment.Left; close.Margin = new Thickness(0, 10, 0, 0);
            Body.Children.Add(close);
            Loaded += delegate { Activate(); };
        }
    }
}
